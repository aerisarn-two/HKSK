"""Replay visibility, particle modifier and float extra-data visits."""
import struct
from collections import Counter
from unicorn import UC_HOOK_CODE, UC_PROT_EXEC, UC_PROT_READ, UC_PROT_WRITE, x86_const as x
from native_check import TLS
from native_particles import observe_spawns, record_impact, volume_visits


# Vtable, slot 63 (or the inline extra-data store), target member offset.
SCALARS = {
    "NiPSysEmitterDeclinationCtlr": (0x1a63050, 0xfaded0, 0x3c),
    "NiPSysEmitterInitialRadiusCtlr": (0x1a63550, 0xfae6d0, 0x5c),
    "NiPSysEmitterLifeSpanCtlr": (0x1a637d0, 0xfaead0, 0x64),
    "NiPSysEmitterPlanarAngleCtlr": (0x1a63a50, 0xfaeed0, 0x44),
    "NiPSysEmitterSpeedCtlr": (0x1a63f50, 0xfaf6d0, 0x34),
    "NiPSysGravityStrengthCtlr": (0x1a64b20, 0xfb1310, 0x48),
    "NiPSysInitialRotSpeedCtlr": (0x1a65498, 0xfb26d0, 0x30),
    "NiFloatExtraDataController": (0x1a550c0, None, 0x18)
}


def map_targets(native, pe):
    base, u = native.base, native.u
    for name, table, slot, method in (("NiVisController", 0x1a5c0e0, 39, 0xf8a340),
                                      ("NiPSysModifierActiveCtlr", 0x1a65f80, 39, 0xfc1790),
                                      ("NiPSysModifierActiveCtlr", 0x1a65f80, 63, 0xfb57d0),
                                      ("NiPSysDragModifier", 0x1a62ca8, 40, 0xf9d7b0),
                                      ("NiPSysBombModifier", 0x1a61d98, 40, 0xf9d7b0)):
        assert base+table in pe.rtti_vftables(name) and pe.qword(base+table+8*slot) == base+method
    for name, (table, setter, _) in SCALARS.items():
        assert base+table in pe.rtti_vftables(name)
        assert pe.qword(base+table+30*8) == base+(0xfa0c60 if setter else 0xf97180)
        assert pe.qword(base+table+39*8) == base+(0xfc0a70 if setter else 0xf691a0)
        if setter:
            assert pe.qword(base+table+63*8) == base+setter
    assert pe.cstr(base+pe.qword(base+0x17c8440)+2) == "GetCurrentThreadId"
    assert base+0x1a5f028 in pe.rtti_vftables("NiPSysEmitterCtlr")
    assert base+0x1a60c80 in pe.rtti_vftables("NiPSysUpdateCtlr")
    for slot, method in ((39, 0xfa27f0), (43, 0xef86d0)):
        assert pe.qword(base+0x1a60c80+slot*8) == base+method
    for slot, method in ((30, 0xfa0c60), (39, 0xf9aaf0), (43, 0xef86d0)):
        assert pe.qword(base+0x1a5f028+slot*8) == base+method
    for kind in ("Box", "Cylinder", "Sphere", "Mesh"):
        assert pe.qword(pe.rtti_vftables(f"NiPSys{kind}Emitter")[0]+42*8) == base+0xfa03b0
    for page in (0xee0000, 0xf8a000, 0xfc1000, 0xfb5000, 0xf9d000, 0xfa0000,
                 0xf69000, 0xf97000, 0xeea000, 0x1a63000, 0x1a64000, 0xfad000,
                 0xfae000, 0xfaf000, 0xfb1000, 0xfb2000, 0xfc0000, 0xf9a000, 0x1a5f000,
                 0x1a5c000, 0x1a65000, 0x1a66000, 0x1a62000, 0x1a61000, 0x1a60000, 0xfa2000, 0xf9c000):
        u.mem_map(base+page, 4096, UC_PROT_READ | UC_PROT_EXEC)
        off = pe.va2off(base+page)
        u.mem_write(base+page, pe.d[off:off+4096])


def target_visits(native, alloc, blends, targets, cleanup, context, objects, scalars, emitters, sources, volumes, updates):
    base, u, put = native.base, native.u, native.movement.put
    modifiers, controllers, symbols = {}, {}, {}
    cast = alloc(16)
    u.mem_write(cast, b"\x48\x89\xc8\xc3")  # supplied particle-system RTTI
    put(base+0x17c8a50, "Q", cast)
    if scalars:
        u.mem_protect(base+0x331c000, 4096, UC_PROT_READ | UC_PROT_WRITE)
        u.mem_write(cast+8, b"\xb8\x01\x00\x00\x00\xc3")
        put(base+0x17c8440, "Q", cast+8)

    def fixed(name):
        key = name.lower()
        if key not in symbols:
            symbols[key] = alloc(16)
        return symbols[key]

    def owner(item):
        block = item["object"]
        if block not in objects:
            obj = objects[block] = alloc(512)
            put(obj+0xf4, "I", item["objectFlags"])
            # Execute only the flag normalization tail of NiAVObject::LoadBinary.
            u.reg_write(x.UC_X86_REG_RDI, obj)
            u.reg_write(x.UC_X86_REG_RSP, native.stack)
            u.emu_start(base+0xee064f, base+0xee066b, count=10)
            assert u.reg_read(x.UC_X86_REG_RIP) == base+0xee066b
        return objects[block]

    def link_modifiers(obj, items):
        link = obj+0x168
        if any(u.mem_read(link, 8)):
            return
        for m in items:
            key = m["block"]
            if key not in modifiers:
                ptr = modifiers[key] = alloc(192 if m["type"] == "NiPSysMeshEmitter" else 144)
                table = {"NiPSysDragModifier": 0x1a62ca8, "NiPSysBombModifier": 0x1a61d98}.get(m["type"])
                if table is not None:
                    put(ptr, "Q", base+table)
                put(ptr+16, "Q", fixed(m["name"]))
                put(ptr+40, "B", m.get("active", False))
            node = alloc(24)
            put(link, "Q", node)
            put(node+16, "Q", modifiers[key])
            link = node

    for item in targets:
        obj, selected = owner(item), item["selected"]
        c = alloc(128)
        put(c, "Q", base+(0x1a5c0e0 if selected is None else 0x1a65f80))
        put(c+16, "H", item["flags"])
        put(c+56, "Q8xQ", obj, blends[item["blend"]])
        assert item["controller"] not in controllers
        controllers[item["controller"]] = (c, obj, selected)
        if selected is None:
            continue
        link_modifiers(obj, item["modifiers"])
        put(c+80, "Q", fixed(item["modifierName"]))
        native.call(0xfa0e70, c)
        assert struct.unpack("<Q", u.mem_read(c+88, 8))[0] == modifiers[selected]

    scalar_nodes, extras, stores = {}, {}, []
    for item in scalars:
        obj, selected = owner(item), item["selected"]
        table, setter, offset = SCALARS[item["type"]]
        c = alloc(96)
        put(c, "Q8xH", base+table, item["flags"])
        put(c+56, "Q8xQQ", obj, blends[item["blend"]], fixed(item["name"]) if item["name"] else 0)
        if setter:
            link_modifiers(obj, item["items"])
            native.call(0xfa0c60, c)
            field = modifiers[selected]
        else:
            # EEAE90 expects pointer-sorted NiExtraData identities.
            records = []
            for entry in item["items"]:
                key = entry["block"]
                symbol = fixed(entry["name"])
                if key not in extras:
                    extras[key] = alloc(32)
                    put(extras[key]+8, "I4xQ", 1, symbol)
                records.append((symbol, extras[key]))
            array = alloc(8*len(records))
            for i, (_, ptr) in enumerate(sorted(records)):
                put(array+8*i, "Q", ptr)
            put(obj+32, "QH", array, len(records))
            native.call(0xf97180, c)
            field = extras.get(selected, 0)
            assert not any(u.mem_read(base+0x331c618, 8))
        assert u.mem_read(c+88, 8) == struct.pack("<Q", field), item
        dest = field+offset if field else None
        if dest:
            put(dest, "i", item["initial"])
        scalar_nodes[item["controller"]] = (c, 0xfc0a70 if setter else 0xf691a0, dest)

    def store(uc, address, size, offset):
        stores.append(uc.reg_read(x.UC_X86_REG_RAX)+offset)
    for name in {s["type"] for s in scalars}:
        _, setter, offset = SCALARS[name]
        pc = base+(setter+4 if setter else 0xf6926b)
        cleanup.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, store, offset, begin=pc, end=pc))

    def scalar_visit(step, counts):
        for expected in step["visits"]:
            c, method, dest = scalar_nodes[expected["controller"]]
            stores.clear()
            yield c, method
            assert stores == ([dest] if expected["written"] else []), (step["frame"], expected, stores)
            if dest:
                assert u.mem_read(dest, 4) == struct.pack("<i", expected["value"]), (step["frame"], expected)
            counts["scalarWrites" if stores else "scalarHolds"] += 1
            counts["extraVisits"] += method == 0xf691a0

    setters = []

    def setter(uc, address, size, unused):
        setters.append(uc.reg_read(x.UC_X86_REG_RCX))
    cleanup.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, setter, begin=base+0xf9d7b0, end=base+0xf9d7b0))

    def visit(step, counts):
        for expected in step["writes"]:
            c, obj, selected = controllers[expected["controller"]]
            setters.clear()
            yield c, 0xf8a340 if selected is None else 0xfc1790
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
    nodes = {index: info[0] for index, info in (controllers | scalar_nodes).items()}
    if emitters:
        emit = emitter_visits(native, alloc, blends, emitters, cleanup, modifiers,
                              owner, link_modifiers, fixed, nodes, sources, volumes, updates)
    else:
        emit = None
    return nodes, visit if targets else None, scalar_visit if scalars else None, emit


def emitter_visits(native, alloc, blends, emitters, cleanup, modifiers, owner, link, fixed, nodes, sources, volumes, updates):
    """Run F9AAF0 including dominant selection and F9BCF0; observe slot 42 at its boundary."""
    base, u, put = native.base, native.u, native.movement.put
    limit, = struct.unpack("<H", u.mem_read(base+0x20cf408, 2))
    assert limit == 15
    table, sink = alloc(43*8), alloc(16)
    put(table+42*8, "Q", sink)
    u.mem_write(sink, b"\xc3")
    cleanup.callback(u.reg_write, x.UC_X86_REG_GS_BASE, u.reg_read(x.UC_X86_REG_GS_BASE))
    u.reg_write(x.UC_X86_REG_GS_BASE, TLS)
    put(TLS+0x80+0x9cc, "I16x", 0xffffffff)
    targets = {}
    for item in emitters:
        obj = owner(item)
        link(obj, item["items"])
        dest = modifiers[item["selected"]]
        put(dest, "Q", table)
        put(dest+0x64, "f", item["lifeSpan"])
        c = nodes[item["controller"]] = alloc(144)
        put(c, "Q8xH2x4fII4xI", base+0x1a5f028, item["flags"], item["frequency"], item["phase"],
            item["start"], item["stop"], 0xff7fffff, 0xff7fffff, 0xff7fffff)
        put(c+56, "Q8xQQ8xQ8xI", obj, blends[item["rate"]], fixed(item["name"]), blends[item["gate"]], 0xff7fffff)
        put(c+128, "QI", alloc(limit*4), limit)
        native.call(0xfa0c60, c)
        assert u.mem_read(c+88, 8) == struct.pack("<Q", dest)
        targets[item["controller"]] = obj, dest
    requests = []
    scratch = None
    invalid = False

    def initialize(uc, address, size, unused):
        if scratch is not None:
            put(uc.reg_read(x.UC_X86_REG_RSP)+16, "f4xf", scratch, scratch)

    def sampled(uc, address, size, unused):
        nonlocal invalid
        invalid |= not uc.reg_read(x.UC_X86_REG_AL)

    for pc, hook in ((0xf9aaf0, initialize), (0xf9b086, sampled), (0xf9b0ed, sampled), (0xf9b5a3, sampled)):
        cleanup.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, hook, begin=base+pc, end=base+pc))

    def receive(uc, address, size, unused):
        count = uc.reg_read(x.UC_X86_REG_R8D)
        assert count <= limit
        ages = bytes(uc.mem_read(uc.reg_read(x.UC_X86_REG_R9), count*4))
        requests.append((uc.reg_read(x.UC_X86_REG_RCX), uc.reg_read(x.UC_X86_REG_XMM1) & 0xffffffff, ages))
    cleanup.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, receive, begin=sink, end=sink))
    volume = None
    chains, calls, hits = {}, [], []
    spawns = []
    spawn_counts = Counter()
    if volumes:
        volume, chains, update_draws = volume_visits(native, alloc, cleanup, volumes, targets, owner)
        pc = base+0xfa03b0
        cleanup.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, receive, begin=pc, end=pc))
    if chains:
        observe_spawns(native, spawns, spawn_counts, cleanup)
        def modifier(uc, address, length, unused):
            calls.append(uc.reg_read(x.UC_X86_REG_RCX))
        pc = base+0xf996df
        cleanup.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, modifier, begin=pc, end=pc))
        pc = base+0xfc1f30
        cleanup.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, record_impact, hits, begin=pc, end=pc))

    clocks, published = {}, []
    if updates:
        for update in updates:
            obj, _ = targets[update["emitter"]]
            c = nodes[update["controller"]] = alloc(80)
            put(c, "Q8xH2x2f8xII4xI", base+0x1a60c80, update["flags"], update["frequency"], update["phase"],
                0xff7fffff, 0xff7fffff, 0xff7fffff)
            put(c+56, "Q", obj)
            put(obj+0x18c, "I", 0xff7fffff)
            clocks[update["emitter"]] = update["controller"]
        assert clocks.keys() == targets.keys()

        def publish(uc, address, size, unused):
            published.append((uc.reg_read(x.UC_X86_REG_RCX), uc.reg_read(x.UC_X86_REG_XMM1) & 0xffffffff))
        pc = base+0xf99500
        cleanup.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, publish, begin=pc, end=pc))

    def visit(step, counts, tick):
        nonlocal scratch, invalid
        system = step["system"]
        scratch = system["rateScratch"]
        if clocks:
            assert tick["frame"] == step["frame"] and len(tick["visits"]) == len(step["visits"])
        for ordinal, expected in enumerate(step["visits"]):
            index = expected["controller"]
            c, (obj, dest) = nodes[index], targets[index]
            if index in chains:
                chains[index].bind(tick["visits"][ordinal]["simulation"])
            else:
                put(obj+0x180, "ff", system["scale"], system["previousScale"])
            if clocks:
                assert u.mem_read(obj+0x18c, 4) == struct.pack("<f", expected["systemTime"])
            else:
                put(obj+0x18c, "f", system["time"])
            requests.clear()
            invalid = False
            if volume:
                check = volume(index, step["frame"], expected, counts)
                next(check)
            yield c, 0xf9aaf0
            if volume:
                assert next(check, None) is None
            assert invalid == expected["usedScratch"], (step["frame"], expected, invalid)
            counts["rateScratch"] += invalid
            assert u.mem_read(dest+0x64, 4) == struct.pack("<f", expected["lifeSpan"])
            clock = struct.pack("<3f", expected["lastTime"], expected["accumulated"], expected["scaledTime"])
            assert u.mem_read(c+40, 12) == clock, (step["frame"], expected, struct.unpack("<3f", u.mem_read(c+40, 12)))
            state = struct.pack("<QfiB", sources.get(expected["source"], 0), expected["previous"],
                                expected["fraction"], expected["active"])
            assert u.mem_read(c+104, 17) == state, (step["frame"], expected, struct.unpack("<QfiB", u.mem_read(c+104, 17)))
            wanted = [(dest, r["time"] & 0xffffffff, struct.pack(f"<{len(r['ages'])}i", *r["ages"]))
                      for r in expected["requests"]]
            assert requests == wanted, (step["frame"], expected, requests)
            counts["emitterVisits"] += 1
            counts["emissionCalls"] += len(requests)
            for _, _, ages in requests:
                counts["emptyCalls"] += not ages
                counts["atLimit"] += len(ages) == 4*limit
                counts["particleRequests"] += len(ages)//4
            if clocks:
                update = tick["visits"][ordinal]
                assert update["controller"] == clocks[index]
                ctl = nodes[clocks[index]]
                published.clear()
                calls.clear()
                hits.clear()
                spawns.clear()
                assert (update.get("simulation") is not None) == (index in chains)
                if index in chains:
                    force = update_draws(update["simulation"], counts)
                    next(force)
                yield ctl, 0xfa27f0
                if index in chains:
                    assert next(force, None) is None
                    assert spawns == (update["simulation"].get("spawns") or [])
                    counts.update(spawn_counts)
                    spawn_counts.clear()
                    chains[index].verify(update["simulation"], calls, hits, counts, (step["frame"], index))
                words = struct.pack("<4f", update["startTime"], update["lastTime"], update["accumulated"], update["scaledTime"])
                assert u.mem_read(ctl+36, 16) == words, (step["frame"], update, struct.unpack("<4f", u.mem_read(ctl+36, 16)))
                assert u.mem_read(ctl+28, 8) == bytes(8)  # FA292E clears both temporary limits
                assert u.mem_read(obj+0x18c, 4) == words[-4:]
                assert published == ([(obj, int.from_bytes(words[-4:], "little"))] if update["published"] else [])
                counts["particleUpdates"] += len(published)
                counts["particleHolds"] += not published
    return visit
