"""Replay supplied NiVisController and NiPSysModifierActiveCtlr visits."""
import struct
from unicorn import UC_HOOK_CODE, UC_PROT_EXEC, UC_PROT_READ, x86_const as x


def map_targets(native, pe):
    base, u = native.base, native.u
    for name, table, slot, method in (("NiVisController", 0x1a5c0e0, 39, 0xf8a340),
                                      ("NiPSysModifierActiveCtlr", 0x1a65f80, 39, 0xfc1790),
                                      ("NiPSysModifierActiveCtlr", 0x1a65f80, 63, 0xfb57d0),
                                      ("NiPSysDragModifier", 0x1a62ca8, 40, 0xf9d7b0),
                                      ("NiPSysBombModifier", 0x1a61d98, 40, 0xf9d7b0)):
        assert base+table in pe.rtti_vftables(name) and pe.qword(base+table+8*slot) == base+method
    for page in (0xee0000, 0xf8a000, 0xfc1000, 0xfb5000, 0xf9d000, 0xfa0000,
                 0x1a5c000, 0x1a65000, 0x1a66000, 0x1a62000, 0x1a61000):
        u.mem_map(base+page, 4096, UC_PROT_READ | UC_PROT_EXEC)
        off = pe.va2off(base+page)
        u.mem_write(base+page, pe.d[off:off+4096])


def target_visits(native, alloc, blends, targets, cleanup):
    base, u, put = native.base, native.u, native.movement.put
    objects, modifiers, controllers, symbols = {}, {}, {}, {}
    context, cast = alloc(32), alloc(16)
    u.mem_write(cast, b"\x48\x89\xc8\xc3")  # supplied particle-system RTTI
    put(base+0x17c8a50, "Q", cast)

    def fixed(name):
        key = name.lower()
        if key not in symbols:
            symbols[key] = alloc(16)
        return symbols[key]

    for item in targets:
        block, selected = item["object"], item["selected"]
        if block not in objects:
            obj = objects[block] = alloc(384)
            put(obj+0xf4, "I", item["objectFlags"])
            # Execute only the flag normalization tail of NiAVObject::LoadBinary.
            u.reg_write(x.UC_X86_REG_RDI, obj)
            u.reg_write(x.UC_X86_REG_RSP, native.stack)
            u.emu_start(base+0xee064f, base+0xee066b, count=10)
            assert u.reg_read(x.UC_X86_REG_RIP) == base+0xee066b
        obj = objects[block]
        c = alloc(128)
        put(c, "Q", base+(0x1a5c0e0 if selected is None else 0x1a65f80))
        put(c+16, "H", item["flags"])
        put(c+56, "Q8xQ", obj, blends[item["blend"]])
        assert item["controller"] not in controllers
        controllers[item["controller"]] = (c, obj, selected)
        if selected is None:
            continue
        link = obj+0x168
        for m in item["modifiers"]:
            key = m["block"]
            if key not in modifiers:
                ptr = modifiers[key] = alloc(64)
                table = {"NiPSysDragModifier": 0x1a62ca8, "NiPSysBombModifier": 0x1a61d98}.get(m["type"])
                if table is not None:
                    put(ptr, "Q", base+table)
                put(ptr+16, "Q", fixed(m["name"]))
                put(ptr+40, "B", m["active"])
            node = alloc(24)
            put(link, "Q", node)
            put(node+16, "Q", modifiers[key])
            link = node
        put(c+80, "Q", fixed(item["modifierName"]))
        native.call(0xfa0e70, c)
        assert struct.unpack("<Q", u.mem_read(c+88, 8))[0] == modifiers[selected]

    setters = []

    def setter(uc, address, size, unused):
        setters.append(uc.reg_read(x.UC_X86_REG_RCX))
    cleanup.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, setter, begin=base+0xf9d7b0, end=base+0xf9d7b0))

    def visit(step, counts):
        put(context, "fI", step["frame"], 0)
        assert list(controllers) == [r["controller"] for r in step["writes"]]
        for expected in step["writes"]:
            c, obj, selected = controllers[expected["controller"]]
            setters.clear()
            native.call(0xf8a340 if selected is None else 0xfc1790, c, context)
            flags = struct.unpack("<I", u.mem_read(obj+0xf4, 4))[0]
            update = struct.unpack("<I", u.mem_read(context+4, 4))[0]
            assert (flags, update) == (expected["flags"], expected["update"]), (step["frame"], expected)
            assert setters == ([modifiers[selected]] if expected["setter"] else [])
            if selected is not None:
                assert u.mem_read(modifiers[selected]+40, 1)[0] == expected["active"]
                counts["modifierVisits"] += 1
                counts["setters"] += len(setters)
            else:
                counts["visibilityVisits"] += 1
                counts["hidden"] += flags & 1
        counts["becameVisibleFrames"] += int(bool(u.mem_read(context+5, 1)[0] & 0x10))
    return visit
