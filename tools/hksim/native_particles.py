"""Replay volume births, global pressure and pending reservations through NiParticle."""
from collections import Counter
import json
from pathlib import Path
import struct
import sys

from unicorn import UC_HOOK_CODE, UC_PROT_EXEC, UC_PROT_READ, UC_PROT_WRITE, x86_const as x
from native_nif_float import PE, fixture, prepare


def run(exe, rows):
    pe = PE(exe)
    native, _ = fixture(exe, True, True)
    prepare(native, pe)
    base, u, put = native.base, native.u, native.movement.put
    for page in (0x1a24000, 0x1a60000, 0xfa1000, 0xfa3000, 0xfa9000, 0xf9f000, 0xfb9000, 0xfba000, 0xf05000):
        u.mem_map(base+page, 4096, UC_PROT_READ | UC_PROT_EXEC)
        off = pe.va2off(base+page)
        u.mem_write(base+page, pe.d[off:off+4096])
    assert pe.cstr(base+pe.qword(base+0x17c9280)+2) == "rand"
    assert base+0x1a628d8 in pe.rtti_vftables("NiPSysData")
    assert pe.qword(base+0x1a628d8+41*8) == base+0xfa3e20
    methods = {"Box": 0xfa96e0, "Sphere": 0xfb9e30, "Cylinder": 0xf9f770}
    constructors = {"Box": 0xfa96a0, "Sphere": 0xfb9e00, "Cylinder": 0xf9f740}
    tables = {}
    for name, method in methods.items():
        table = tables[name] = pe.rtti_vftables(f"NiPSys{name}Emitter")[0]
        for slot, function in ((42, 0xfa03b0), (43, 0xfc0620), (45, method)):
            assert pe.qword(table+slot*8) == base+function
    for page in (0x331c000, 0x20cf000):
        u.mem_protect(base+page, 4096, UC_PROT_READ | UC_PROT_WRITE)
    native.call(0xef2ca0, limit=250000)
    arena = 0x1900000
    u.mem_map(arena, 0x10000)
    rand, callback, mod, link, table = [arena+i for i in (0, 16, 32, 64, 128)]
    obj, node, emitter, data, ages = [arena+i for i in (512, 1024, 1536, 1792, 2048)]
    positions, info, color, radius, size, image = [arena+i*4096 for i in range(1, 7)]
    put(base+0x17c9280, "Q", rand)
    put(rand, "B", 0xc3)
    put(callback, "B", 0xc3)
    # F999C0 walks actual modifier links. Observe slot 38 before any
    # downstream modifier alters the newly initialized particle.
    put(table+38*8, "Q", callback)
    put(mod, "Q", table)
    put(link, "16xQ", mod)
    put(obj+0x158, "Q8xQ", data, link)
    counts = Counter()
    indices = []
    consumed = 0

    def draw(uc, address, length, unused):
        nonlocal consumed
        uc.reg_write(x.UC_X86_REG_EAX, step["draws"][consumed])
        consumed += 1

    def published(uc, address, length, unused):
        assert uc.reg_read(x.UC_X86_REG_RCX) == mod
        assert uc.reg_read(x.UC_X86_REG_RDX) == data
        assert uc.reg_read(x.UC_X86_REG_R9) == positions
        indices.append(uc.reg_read(x.UC_X86_REG_R8D))

    def placed(uc, address, length, unused):
        assert address == base+methods[row["shape"]]
        relative = bytes(uc.mem_read(uc.reg_read(x.UC_X86_REG_RDX), 52))
        assert relative == struct.pack("<13i", *row["relative"]), (row["i"], row["relative"], struct.unpack("<13i", relative))
        counts["placements"] += 1

    for method in methods.values():
        u.hook_add(UC_HOOK_CODE, placed, begin=base+method, end=base+method)
    u.hook_add(UC_HOOK_CODE, draw, begin=rand, end=rand)
    u.hook_add(UC_HOOK_CODE, published, begin=callback, end=callback)
    for row in map(json.loads, rows):
        shape = row["shape"]
        counts["schedules"] += 1
        put(obj+0x7c, "13i", *row["system"])
        put(obj+0x188, "f", row["radiusScale"])
        if row["node"]:
            put(node+0x7c, "13i", *row["node"])
        native.call(constructors[shape], emitter)
        assert u.mem_read(emitter, 8) == struct.pack("<Q", tables[shape])
        assert u.mem_read(emitter+48, 4) == struct.pack("<f", .5)
        assert u.mem_read(emitter+108, 4) == struct.pack("<f", 1)
        if row["restored"]:
            put(emitter+48, "f", 0)
        put(emitter+32, "Q", obj)
        put(emitter+52, "15iQ3i", *row["settings"], node if row["node"] else 0, *row["dimensions"])
        flags = row["channels"]
        put(data, "Q10xH", base+0x1a628d8, row["capacity"])
        put(data+48, "4Q", positions, color if flags & 1 else 0, radius if flags & 2 else 0, size if flags & 4 else 0)
        put(data+0x68, "I", row["imageCount"])
        put(data+0x7c, "H2xQ8xQ8xHH", row["active"], image if flags & 8 else 0, info, 0, 0)
        u.mem_write(positions, b"\xcd"*0x6000)
        for step in row["visits"]:
            consumed = 0
            indices.clear()
            for total in step["totals"]:
                native.call(0xf05630, total)
            native.call(0xf055e0, step["limit"])
            assert u.mem_read(base+0x331d858, 4) == bytes(4)
            assert u.mem_read(base+0x20cf0b0, 4) == struct.pack("<f", step["factor"])
            count = len(step["ages"])
            put(ages, f"{count}f", *step["ages"])
            native.call(0xfa03b0, emitter, r8=count, r9=ages, xmm1=step["time"], limit=500000)
            key = shape, row["i"], step["time"]
            assert u.mem_read(emitter+48, 4) == struct.pack("<f", step["remainder"]), key
            assert u.mem_read(data+0xa0, 4) == struct.pack("<HH", step["count"], step["first"]), key
            assert consumed == step["consumed"], (key, consumed, step["consumed"])
            assert indices == [p["index"] for p in step["particles"]], key
            counts["visits"] += 1
            counts["draws"] += consumed
            counts["reduced"] += step["factor"] < 1
            for p in step["particles"]:
                i = p["index"]
                for address, field, fmt in ((positions+12*i, "position", "3i"), (info+32*i, "info", "6i"),
                                            (color+16*i, "color", "4i"), (radius+4*i, "radius", "i"),
                                            (size+4*i, "size", "f"), (image+i, "image", "B")):
                    value = p[field]
                    expected = b"\xcd"*struct.calcsize("<"+fmt) if value is None else struct.pack(
                        "<"+fmt, *(value if isinstance(value, list) else [value]))
                    actual = bytes(u.mem_read(address, len(expected)))
                    assert actual == expected, (key, i, field, expected.hex(), actual.hex())
                assert u.mem_read(info+32*i+24, 8) == bytes.fromhex("0000cdcdffffcdcd")
                counts[shape] += 1
    assert counts["placements"] == sum(counts[shape] for shape in methods) and all(counts[k] for k in methods)
    print(json.dumps(counts))


if __name__ == "__main__":
    run(Path(sys.argv[1]), sys.stdin)
