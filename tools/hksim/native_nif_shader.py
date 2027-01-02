"""Verify shader controller dispatch, write addresses and stored bytes on supplied materials."""
import ctypes
import struct
from unicorn import UC_HOOK_CODE, UC_HOOK_MEM_WRITE, UC_PROT_EXEC, UC_PROT_READ, x86_const as x
from native_check import bits


CONTROLLERS = {
    "BSEffectShaderPropertyFloatController": (0x1b4d5f0, 0x157bed0),
    "BSEffectShaderPropertyColorController": (0x1b4d888, 0x157c540),
    "BSLightingShaderPropertyFloatController": (0x1b4cdb0, 0x157ac20),
    "BSLightingShaderPropertyColorController": (0x1b4d330, 0x157b890),
    "BSNiAlphaPropertyTestRefController": (0x1b4db20, 0x157ca50),
}


def map_shaders(native, pe):
    base, u = native.base, native.u
    for name, (table, method) in CONTROLLERS.items():
        assert base+table in pe.rtti_vftables(name) and pe.qword(base+table+8*39) == base+method
    assert base+0x1b40608 in pe.rtti_vftables("BSEffectShaderProperty")
    assert pe.qword(base+0x1b40608+8*49) == base+0x152adf0
    assert pe.cstr(base+pe.qword(base+0x17c8eb0)+2) == "cosf"
    for page in (0x157a000, 0x157b000, 0x157c000, 0x152a000, 0x1b40000, 0x1b4c000, 0x1b4d000):
        u.mem_map(base+page, 4096, UC_PROT_READ | UC_PROT_EXEC)
        off = pe.va2off(base+page)
        u.mem_write(base+page, pe.d[off:off+4096])
    u.mem_map(base+0x3698000, 4096)
    u.mem_map(base+0x20d6000, 4096)
    for init in (0x157ad60, 0x157b9c0, 0x157c030, 0x157c690):
        native.call(init)


def destination(prop, field, bank):
    material = prop+256
    uv = {"UOffset": 0xc, "VOffset": 0x10, "UScale": 0x1c, "VScale": 0x20}
    if field in uv:
        return material+uv[field]+bank*8, "f"
    if field == "AlphaTestReference":
        return prop+0x32, "B"
    if field == "EmissiveMultiple":
        return prop+0xf8, "f"
    if field == "EmissiveColor":
        return prop+512, "3f"
    if field in ("BaseColor", "SpecularColor"):
        return material+(0x48 if field == "BaseColor" else 0x38), "3f"
    offsets = {"BaseColorScale": 0x6c, "EffectAlpha": 0x54, "FalloffStartAngle": 0x38,
               "FalloffStopAngle": 0x3c, "FalloffStartOpacity": 0x40, "FalloffStopOpacity": 0x44,
               "LightingAlpha": 0x80, "RefractionStrength": 0x84, "Glossiness": 0x88,
               "SpecularStrength": 0x8c, "EnvironmentMapScale": 0xb0}
    return material+offsets[field], "f"


def shader_visits(native, alloc, blends, targets, cleanup):
    base, u, put = native.base, native.u, native.movement.put
    stub = alloc(16)
    put(stub, "B", 0xc3)
    put(base+0x17c8eb0, "Q", stub)
    cosf = ctypes.CDLL(None).cosf
    cosf.argtypes, cosf.restype = [ctypes.c_float], ctypes.c_float

    def cosine(uc, address, size, unused):
        arg, = struct.unpack("<f", struct.pack("<I", uc.reg_read(x.UC_X86_REG_XMM0) & 0xffffffff))
        uc.reg_write(x.UC_X86_REG_XMM0, bits(cosf(arg)))
    cleanup.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, cosine, begin=stub, end=stub))
    properties, controllers, touched = {}, {}, []
    for t in targets:
        ident = t["property"]
        if ident is not None and ident not in properties:
            p = properties[ident] = alloc(528)
            u.mem_write(p, b"\xcd"*528)
            if t["type"].startswith("BSEffect"):
                put(p, "Q", base+0x1b40608)
            put(p+0x78, "Q", p+256)
            put(p+0xf0, "Q", p+512)
    for t in targets:
        table, method = CONTROLLERS[t["type"]]
        prop = properties.get(t["property"], 0)
        assert prop or t["type"] == "BSNiAlphaPropertyTestRefController"
        c = alloc(96)
        put(c, "Q8xH", base+table, t["flags"])
        put(c+56, "Q8xQI", prop, blends[t["blend"]], t["selector"])
        controllers[t["controller"]] = c, method, prop, t["field"]

    def written(uc, access, address, size, value, unused):
        touched.extend(range(address, address+size))
    if properties:
        cleanup.callback(u.hook_del, u.hook_add(UC_HOOK_MEM_WRITE, written,
                         begin=min(properties.values()), end=max(properties.values())+527))

    def visit(step, counts, order):
        frame = step["frame"]
        bank = {"First": 0, "Second": 1}[step["bank"]]
        # Supply both select words; identical effective banks need not have
        # identical source words. The game performs the XOR and word scaling.
        put(base+0x20d69d0, "II", frame & 1, (frame & 1) ^ bank)
        rows = iter(step["writes"])
        for index in order:
            if index not in controllers:
                continue
            c, method, prop, field = controllers[index]
            touched.clear()
            yield c, method
            if not prop:
                assert not touched
                counts["absentAlpha"] += 1
                continue
            row = next(rows)
            assert index == row["controller"]
            address, fmt = destination(prop, field, bank)
            size = struct.calcsize("<"+fmt)
            expected = list(range(address, address+size)) if row["written"] else []
            assert sorted(touched) == expected, (frame, index, field, touched, expected)
            value = row["value"]
            data = b"\xcd"*size if value is None else struct.pack("<"+fmt, *(value if fmt == "3f" else [value]))
            assert u.mem_read(address, size) == data, (frame, index, field, value, u.mem_read(address, size).hex())
            counts["shaderWrites" if row["written"] else "shaderHolds"] += 1
        assert next(rows, None) is None
    return {index: info[0] for index, info in controllers.items()}, visit
