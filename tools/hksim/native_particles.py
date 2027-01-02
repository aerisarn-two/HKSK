"""Replay volume births, global pressure and pending reservations through NiParticle."""
from collections import Counter
import ctypes
import json
from pathlib import Path
import struct
import sys

from unicorn import UC_HOOK_CODE, UC_PROT_EXEC, UC_PROT_READ, UC_PROT_WRITE, x86_const as x
from native_check import PE, TLS, bits

METHODS = {"Box": 0xfa96e0, "Sphere": 0xfb9e30, "Cylinder": 0xf9f770}
CONSTRUCTORS = {"Box": 0xfa96a0, "Sphere": 0xfb9e00, "Cylinder": 0xf9f740}


def map_particles(native, pe):
    base, u = native.base, native.u
    for page in (0x1a24000, 0xfa1000, 0xfa3000, 0xfa9000, 0xf9f000, 0xfb9000, 0xfba000, 0xf05000):
        u.mem_map(base+page, 4096, UC_PROT_READ | UC_PROT_EXEC)
        off = pe.va2off(base+page)
        u.mem_write(base+page, pe.d[off:off+4096])
    assert pe.cstr(base+pe.qword(base+0x17c9280)+2) == "rand"
    assert base+0x1a628d8 in pe.rtti_vftables("NiPSysData")
    assert pe.qword(base+0x1a628d8+41*8) == base+0xfa3e20
    tables = {}
    for name, method in METHODS.items():
        table = tables[name] = pe.rtti_vftables(f"NiPSys{name}Emitter")[0]
        for slot, function in ((42, 0xfa03b0), (43, 0xfc0620), (45, method)):
            assert pe.qword(table+slot*8) == base+function
    for page in (0x331c000, 0x20cf000):
        u.mem_protect(base+page, 4096, UC_PROT_READ | UC_PROT_WRITE)
    native.call(0xef2ca0, limit=250000)
    return tables


def bind_rotation(put, ptr, data, settings, storage):
    angle, speed, axis = storage
    put(ptr+48, "7iBB", *settings["values"], settings["randomAxis"], settings["randomSign"])
    put(data+0x50, "QQ", angle if settings["spin"] else 0, axis if settings["axis"] else 0)
    put(data+0x98, "Q", speed if settings["spin"] else 0)


def bind_inheritance(put, ptr, origin, settings):
    # FBFEC0 starts with zero vectors and +FLT_MAX time.
    put(ptr+48, "Q24xI3i", origin, 0x7f7fffff, *settings)


def check_inheritance(u, ptr, step, counts, key):
    state = step.get("inheritance")
    assert (state is not None) == bool(ptr)
    if ptr:
        assert u.mem_read(ptr+56, 28) == struct.pack("<7i", *state), (key, state)
        counts["inheritStates"] += 1
        counts["movingSources"] += any(v & 0x7fffffff for v in state[3:6])


COLLIDERS = {
    1: ("NiPSysSphericalCollider", 0x1a67010, 0xfba5f0, 0xfba870, 0xfba980),
    8: ("NiPSysPlanarCollider", 0x1a66278, 0xfb5ff0, 0xfb67c0, 0xfb68d0)
}


def bind_spawn(native, caller, settings, ptr, death=False):
    put = native.movement.put
    put(ptr, "Q40xH2xf", native.base+0x1a66c20, settings["generations"], settings["probability"])
    put(caller+(48 if death else 20), "B", 1)
    put(caller+(56 if death else 24), "Q", ptr)


def observe_spawns(native, events, counts, cleanup=None):
    def observe(uc, pc, length, unused):
        if pc == native.base+0xfb9820:
            ret, = struct.unpack("<Q", uc.mem_read(uc.reg_read(x.UC_X86_REG_RSP), 8))
            assert ret-native.base in (0xfa68ac, 0xfc1faa)
            counts["deathCallbacks" if ret-native.base == 0xfa68ac else "impactCallbacks"] += 1
            clocks = [struct.unpack("<i", struct.pack("<I", uc.reg_read(reg) & 0xffffffff))[0]
                      for reg in (x.UC_X86_REG_XMM1, x.UC_X86_REG_XMM2)]
            events.append(dict(particle=uc.reg_read(x.UC_X86_REG_R9W), draws=0, clocks=clocks))
        else:
            events[-1]["draws"] += 1
            counts["spawnDraws"] += 1
            counts["spawnPassed"] += pc == native.base+0xfb987c
    for rva in (0xfb9820, 0xfb9850, 0xfb987c):
        pc = native.base+rva
        hook = native.u.hook_add(UC_HOOK_CODE, observe, begin=pc, end=pc)
        if cleanup:
            cleanup.callback(native.u.hook_del, hook)


def bind_colliders(native, manager, rows, alloc, owner=None):
    put = native.movement.put
    result, link = {}, manager+48
    for i, row in enumerate(rows):
        values = row["values"]
        name, table, *_ = COLLIDERS[len(values)]
        ptr = alloc(320)
        put(ptr, "Q312x", native.base+table)
        if owner:
            origin = owner({"object": row["origin"], "objectFlags": row["flags"]})
        else:
            origin = alloc(256)
            put(origin+0x7c, "13i", *row["world"])
        put(ptr+16, "ixB", row["bounce"], row["die"])
        if row.get("spawn"):
            bind_spawn(native, ptr, row["spawn"], alloc(96))
        put(ptr+48, "Q8xQ", manager, origin)
        put(ptr+72, f"{len(values)}i", *values)
        if len(values) == 1:
            # FBA549 invalidates both transforms before the first active pass.
            put(ptr+0x84, "4I", *([0xff7fffff]*4))
            put(ptr+0xb8, "4I", *([0xff7fffff]*4))
        put(link, "Q", ptr)
        result[ptr] = i, name
        link = ptr+56
    put(link, "Q", 0)
    return result


def record_impact(uc, address, length, hits):
    # FC1F30 observes the winning candidate after velocity response,
    # before position publication and optional death/tail replacement.
    ptr = uc.reg_read(x.UC_X86_REG_RCX)
    data = uc.reg_read(x.UC_X86_REG_R8)
    index = uc.reg_read(x.UC_X86_REG_R9W)
    info, = struct.unpack("<Q", uc.mem_read(data+0x90, 8))
    hits.append((ptr, index, list(struct.unpack("<4i", uc.mem_read(ptr+32, 16))),
                 list(struct.unpack("<3i", uc.mem_read(info+32*index, 12)))))


def check_collision_words(actual, expected, counts, key):
    # Opposite-sign indefinite NaNs: Unicorn MULSS/SUBSS selected the
    # second NaN at FBA725/FBA8F6, x86-64 selected the first. Account for
    # that sign separately; all other words (including zeros) stay exact.
    assert len(actual) == len(expected)
    for a, b in zip(actual, expected):
        if a != b:
            assert {a, b} == {-4194304, 2143289344}, (key, actual, expected)
            counts["collisionNanSigns"] += 1


def check_impacts(nodes, hits, step, counts, key):
    expected = step.get("impacts") or []
    assert len(hits) == len(expected), (key, len(hits), len(expected), hits[:2], expected[:2])
    for (ptr, index, point, velocity), row in zip(hits, expected):
        slot, kind = nodes[ptr]
        assert (index, slot) == (row["particle"], row["collider"]), (key, index, slot, row)
        check_collision_words(point+velocity, row["hit"]+row["velocity"], counts, (key, index, slot))
        counts["nonfiniteImpacts"] += any(v & 0x7f800000 == 0x7f800000 for v in point+velocity)
        counts[kind] += 1
        counts["laterCollider"] += slot > 0
        counts["impactDeath"] += row["die"]


def bind_force(put, ptr, origin, kind, settings):
    if kind == "Wind":
        put(ptr+48, "i", *settings)
        return
    if kind == "Recycle":
        put(ptr+48, "6iQ", *settings, origin)
        return
    if kind == "Bomb":
        put(ptr+48, "Q5i2I", origin, *settings["values"], settings["decay"], settings["symmetry"])
        return
    if kind == "Drag":
        put(ptr+48, "Q6i", origin, *settings)
        return
    assert kind == "Gravity"
    values = settings["values"]
    put(ptr+48, "Q5iI2iB", origin, *values[:5], settings["type"], *values[5:], settings["worldAligned"])


def publish_wind(native, wind, counts):
    native.call(0xfd8dd0, xmm0=wind["speed"], xmm1=wind["angle"])
    assert native.u.mem_read(native.base+0x332de10, 12) == struct.pack("<3i", *wind["vector"]), wind
    counts["windPublications"] += 1


def bind_math(native, stub, slot, name, registers):
    put = native.movement.put
    put(native.base+slot, "Q", stub)
    put(stub, "B", 0xc3)
    function = getattr(ctypes.CDLL(None), name)
    function.argtypes, function.restype = [ctypes.c_float]*len(registers), ctypes.c_float

    def invoke(uc, address, size, unused):
        args = [struct.unpack("<f", struct.pack("<I", uc.reg_read(r) & 0xffffffff))[0] for r in registers]
        uc.reg_write(x.UC_X86_REG_XMM0, bits(function(*args)))
    return native.u.hook_add(UC_HOOK_CODE, invoke, begin=stub, end=stub)


def bind_strips(native, data, modifier, settings, alloc):
    # FBD5CB expands Max Point Count by three *after* computing duration.
    put = native.movement.put
    points = settings["maxPoints"]
    capacity, = struct.unpack("<H", native.u.mem_read(data+0x12, 2))
    headers = alloc(capacity*40)
    duration = points * struct.unpack("<f", struct.pack("<f", 1/60))[0]
    put(data, "Q", native.base+0x1a675c0)
    put(data+0xa8, "Q8xfH", headers, duration, points+3)
    put(modifier+48, "f", settings["updateDelta"])
    for i in range(capacity):
        put(headers+40*i, "Q8xiiiI8x", alloc((points+3)*184), points+3, -1, 0, 0xff7fffff)


def check_strips(u, data, step, counts, key):
    if step.get("strips") is None:
        return
    headers, = struct.unpack("<Q", u.mem_read(data+0xa8, 8))
    assert len(step["strips"]) == len(step["active"])
    for i, strip in enumerate(step["strips"]):
        ptr, count, peak, capacity, first, tip, last, append = struct.unpack("<Q7i", u.mem_read(headers+40*i, 36))
        assert (count, peak, first, tip, last, append) == (len(strip["points"]), strip["peak"], strip["first"],
            strip["next"], *strip["clock"]), (key, i, count, peak, first, tip, last, append, strip["clock"])
        counts["stripRows"] += 1
        counts["wrappedStrips"] += count > 0 and first > tip
        age, span = struct.unpack("<2f", struct.pack("<2i", *step["active"][i]["info"][3:5]))
        counts["expiredStrips"] += age > span
        for j, p in enumerate(strip["points"]):
            raw = u.mem_read(ptr+184*((first+j) % capacity), 184)
            for name, offset in (("position", 0), ("axes", 108), ("section", 12), ("original", 60),
                                 ("color", 156), ("values", 172)):
                if p[name] is None:
                    continue
                words = list(struct.unpack_from(f"<{len(p[name])}i", raw, offset))
                assert words == p[name], (key, i, j, name, words, p[name])
            counts["stripPoints"] += 1
            counts["orientedSections"] += p["section"] is not None
            counts["clippedSections"] += p["original"] is not None and p["section"] != p["original"]


def bind_expf(native, stub):
    return bind_math(native, stub, 0x17c8e30, "expf", (x.UC_X86_REG_XMM0,))


def check_rotation(u, storage, p, key):
    angle, speed, axis = storage
    i = p["index"]
    if p.get("spin") is not None:
        words = u.mem_read(angle+4*i, 4) + u.mem_read(speed+4*i, 4)
        assert words == struct.pack("<2i", *p["spin"]), (key, i, p["spin"], struct.unpack("<2i", words))
    if p.get("axis") is not None:
        assert u.mem_read(axis+12*i, 12) == struct.pack("<3i", *p["axis"]), (key, i, "axis")


def check_particle(u, arrays, p, key, collision_counts=None):
    positions, info, color, radius, size, image = arrays
    i = p["index"]
    for address, field, fmt in ((positions+12*i, "position", "3i"), (info+32*i, "info", "6i"),
                                (color+16*i, "color", "4i"), (radius+4*i, "radius", "i"),
                                (size+4*i, "size", "f"), (image+i, "image", "B")):
        value = p[field]
        expected = b"\xcd"*struct.calcsize("<"+fmt) if value is None else struct.pack(
            "<"+fmt, *(value if isinstance(value, list) else [value]))
        actual = bytes(u.mem_read(address, len(expected)))
        if actual != expected and collision_counts is not None and field in ("position", "info"):
            assert actual[12:] == expected[12:], (key, i, field, expected.hex(), actual.hex())
            check_collision_words(struct.unpack("<3i", actual[:12]), struct.unpack("<3i", expected[:12]),
                                  collision_counts, (key, i, field))
            continue
        assert actual == expected, (key, i, field, expected.hex(), actual.hex())
    assert u.mem_read(info+32*i+24, 4) == bytes.fromhex("0000cdcd")
    atlas = p.get("atlas")
    # FA03B0 resets the step but leaves the old count in a reused row.
    cursor = struct.pack("<hH", atlas["step"], atlas["count"]) if atlas else b"\xff\xff"
    assert u.mem_read(info+32*i+28, len(cursor)) == cursor, (key, i, atlas)


def bind_mesh(native, alloc, emitter, mesh, owner):
    put = native.movement.put
    entries = mesh["entries"]
    links = alloc(len(entries)*8)
    put(emitter+0x78, "QHHH", links, len(entries), len(entries), len(entries))
    put(emitter+0xa0, "II3i", mesh["velocity"], mesh["mode"], *mesh["axis"])
    for i, item in enumerate(entries):
        geom = owner({"object": item["origin"], "objectFlags": item["flags"]})
        put(links+i*8, "Q", geom)
        words = item["data"]
        assert len(words) == 6*item["vertices"] + 3*item["triangles"]
        stream = alloc(4+2*len(words))
        put(stream, f"I{len(words)}H", len(words), *words)
        put(geom+0x140, "Q", stream)
        put(geom+0x158, "HH", item["triangles"], item["vertices"])


def lighting_queue(native, alloc, cleanup, report, objects, counts):
    """SE's installed F99750 callback through reference acquisition."""
    base, u, put = native.base, native.u, native.movement.put
    manager = alloc(512)
    thread = alloc(16)
    u.mem_write(thread, b"\xb8\x01\x00\x00\x00\xc3")
    for rva in (0x17c8440, 0x20d68b0, 0x331f118):
        cleanup.callback(u.mem_write, base+rva, bytes(u.mem_read(base+rva, 8)))
    put(base+0x17c8440, "Q", thread)
    put(base+0x20d68b0, "Q", manager)
    u.emu_start(base+0x14eaeed, base+0x14eaefb, count=3)
    assert u.mem_read(base+0x331f118, 8) == struct.pack("<Q", base+0x14ec060)
    cleanup.callback(u.mem_write, base+0xcde6a0, bytes(u.mem_read(base+0xcde6a0, 1)))
    put(base+0xcde6a0, "B", 0xc3)
    systems = {e["controller"]: e["object"] for e in report["emitters"]}
    refs = Counter()
    for source in report["volumeSource"]:
        if not source.get("simulation"):
            continue
        index = systems[source["controller"]]
        obj = objects[index]
        refs[obj], = struct.unpack("<I", u.mem_read(obj+8, 4))
        shader, = struct.unpack("<Q", u.mem_read(obj+0x128, 8))
        flags = source["simulation"]["shader"]
        assert bool(shader) == (flags is not None)
        if shader:
            put(shader+56, "Q", flags)
    expected = []

    def observe(uc, pc, length, unused):
        if pc == base+0x14ec060:
            counts["postUpdates"] += 1
        elif pc == base+0x222820:
            assert uc.reg_read(x.UC_X86_REG_RCX) == manager+0x1c8
            assert uc.mem_read(TLS+0x80+0x768, 4) == struct.pack("<I", 32)
            counts["lightingAppends"] += 1
        else:
            # CE0CD0/CE0D50 return from the allocator. Supply fresh
            # storage, retaining the native capacity and pointer copies.
            uc.reg_write(x.UC_X86_REG_RAX, alloc(uc.reg_read(x.UC_X86_REG_EDX)))
            counts["lightingAllocations"] += 1
    for rva in (0x14ec060, 0x222820, 0xce0d22, 0xce0e1d):
        pc = base+rva
        cleanup.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, observe, begin=pc, end=pc))
    tls = bytes(u.mem_read(TLS+0x80+0x768, 4))

    def check(frame):
        step = report["lightingTrace"][frame]
        for index in step["queued"]:
            obj = objects[index]
            expected.append(obj)
            refs[obj] += 1
        ptr, capacity, size = struct.unpack("<QI4xI", u.mem_read(manager+0x1c8, 20))
        assert (capacity, size) == (step["capacity"], len(expected)), (frame, capacity, size, step)
        if size:
            assert u.mem_read(ptr, size*8) == struct.pack(f"<{size}Q", *expected), frame
        for obj, count in refs.items():
            assert u.mem_read(obj+8, 4) == struct.pack("<I", count), (frame, obj, count)
        assert u.mem_read(manager+0x1f8, 8) == bytes(8)
        assert u.mem_read(TLS+0x80+0x768, 4) == tls
        assert counts["postUpdates"] == counts["particleUpdates"]
        counts["lightingFrames"] += bool(step["queued"])
    return check


def begin_budget(native, step, counts):
    base, u = native.base, native.u
    if step["external"]:
        native.call(0xf05630, step["external"])
    assert u.mem_read(base+0x331d858, 4) == struct.pack("<I", step["before"])
    if step["limit"] is not None:
        native.call(0xf055e0, step["limit"])
        assert u.mem_read(base+0x331d858, 4) == bytes(4)
        counts["budgetResets"] += 1
    assert u.mem_read(base+0x20cf0b0, 4) == struct.pack("<f", step["factor"])
    counts["reducedFrames"] += step["factor"] < 1
    counts["budgetFrames"] += 1


def volume_visits(native, alloc, cleanup, volumes, targets, owner):
    """Keep live modifier fields and NiAVObjects, including supported particle chains."""
    base, u, put = native.base, native.u, native.movement.put
    assert u.mem_read(base+0x20cf0b0, 4) == struct.pack("<f", 1)
    put(base+0x331d858, "I", 0)
    cleanup.callback(put, base+0x20cf0b0, "f", 1)
    slots = {}
    chains = {}
    for row in volumes:
        index = row["controller"]
        obj, emitter = targets[index]
        origin = 0 if row["origin"] is None else owner({"object": row["origin"], "objectFlags": row["originFlags"]})
        # The controller resolved the modifier by name before this call.
        # Preserve its linked header while installing the constructor defaults.
        header = bytes(u.mem_read(emitter+8, 40))
        mesh = row.get("mesh")
        native.call(0xfb3780 if mesh else CONSTRUCTORS[row["shape"]], emitter)
        u.mem_write(emitter+8, header)
        put(emitter+32, "Q", obj)
        if mesh:
            put(emitter+52, "15i", *row["settings"])
            bind_mesh(native, alloc, emitter, mesh, owner)
        else:
            put(emitter+52, "15iQ3i", *row["settings"], origin, *row["dimensions"])
        data, capacity, flags = alloc(256), row["capacity"], row["channels"]
        arrays = []
        for width in (12, 32, 16, 4, 4, 1):
            arrays.append(alloc(width*capacity))
            u.mem_write(arrays[-1], b"\xcd"*(width*capacity))
        positions, info, color, radius, size, image = arrays
        put(obj+0x158, "Q", data)
        put(obj+0x188, "f", 1)
        put(data, "Q10xH", base+0x1a628d8, capacity)
        put(data+48, "4Q", positions, color if flags & 1 else 0, radius, size)
        put(data+0x68, "I", row["imageCount"])
        put(data+0x7c, "H2xQ8xQ", row["active"], image if flags & 8 else 0, info)
        slots[index] = row, obj, emitter, data, arrays
        if row.get("simulation"):
            chains[index] = SceneLife(native, alloc, obj, data, emitter, arrays, row["simulation"], owner)

    if chains:
        cleanup.callback(u.hook_del, bind_expf(native, alloc(16)))
    if any((row.get("simulation") or {}).get("strip") for row in volumes):
        slot = 0x17c8de8
        cleanup.callback(u.mem_write, base+slot, bytes(u.mem_read(base+slot, 8)))
        cleanup.callback(u.hook_del, bind_math(native, alloc(16), slot, "acosf", (x.UC_X86_REG_XMM0,)))
    rand = alloc(16)
    put(base+0x17c9280, "Q", rand)
    put(rand, "B", 0xc3)
    current = velocity = None
    changed = 0

    def observe(uc, address, length, unused):
        nonlocal consumed, placed, published, velocity, changed
        if address == rand:
            uc.reg_write(x.UC_X86_REG_EAX, current["draws"][consumed])
            consumed += 1
        elif address == base+0xf999e8:
            assert uc.reg_read(x.UC_X86_REG_RCX) == system
            assert uc.reg_read(x.UC_X86_REG_RDI) == storage[0]
            particle = current["particles"][published]
            assert uc.reg_read(x.UC_X86_REG_ESI) == particle["index"]
            velocity = bytes(uc.mem_read(storage[1]+32*particle["index"], 12))
            published += 1
            # F999C0's epilogue is after the modifier loop; bypass that
            # loop only, retaining the actual caller and allocation state.
            if key[1] not in chains:
                uc.reg_write(x.UC_X86_REG_RBX, 0)
        elif address == base+0xf99a13:
            particle = current["particles"][published-1]
            check_particle(uc, storage, particle, key)
            if key[1] in chains:
                check_rotation(uc, chains[key[1]].rotation, particle, key)
                if chains[key[1]].inheritance:
                    changed += velocity != struct.pack("<3i", *particle["info"][:3])
        elif address == base+0xfb3920:
            assert shape == "Mesh"
            placed += 1
        else:
            assert address == base+METHODS[shape]
            assert uc.mem_read(uc.reg_read(x.UC_X86_REG_RDX), 52) == struct.pack("<13i", *current["relative"]), key
            placed += 1

    for pc in (rand, base+0xf999e8, base+0xf99a13, base+0xfb3920, *(base+m for m in METHODS.values())):
        cleanup.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, observe, begin=pc, end=pc))
    consumed = placed = published = 0
    system = storage = key = shape = None

    def check(index, frame, expected, counts):
        nonlocal current, consumed, placed, published, system, storage, key, shape, changed
        current = expected.get("births")
        assert (current is not None) == (index in slots)
        if current is None:
            yield
            return
        row, system, emitter, data, storage = slots[index]
        shape = row["shape"]
        key = frame, index, shape
        consumed = placed = published = changed = 0
        yield
        assert u.mem_read(emitter+52, 60) == struct.pack("<15i", *current["settings"]), key
        assert u.mem_read(emitter+48, 4) == struct.pack("<f", current["remainder"]), key
        assert u.mem_read(data+0xa0, 4) == struct.pack("<HH", current["count"], current["first"]), key
        assert consumed == len(current["draws"]) and placed == published == len(current["particles"]), key
        prefix = "mesh" if shape == "Mesh" else "volume"
        counts[prefix+"Visits"] += 1
        counts[prefix+"Draws"] += consumed
        counts[prefix+"Calls"] += len(expected["requests"])
        counts[prefix+"Requests"] += sum(len(r["ages"]) for r in expected["requests"])
        counts[prefix+"Changed"] += row["settings"] != current["settings"]
        counts["spinBirths"] += sum(p.get("spin") is not None for p in current["particles"])
        counts["inheritedBirths"] += changed
        counts[shape] += published

    def update(step, counts):
        nonlocal current, consumed
        current, consumed = step, 0
        yield
        assert consumed == len(step.get("draws", [])), key
        counts["forceDraws"] += consumed

    return check, chains, update


def map_appearance(native, pe):
    base, u = native.base, native.u
    for page in (0x1a73000, 0x157d000, 0x1003000, 0x1007000):
        u.mem_map(base+page, 4096, UC_PROT_READ | UC_PROT_EXEC)
        off = pe.va2off(base+page)
        u.mem_write(base+page, pe.d[off:off+4096])
    for name, method in (("BSPSysSimpleColorModifier", 0x157d420), ("BSPSysScaleModifier", 0x1003bd0)):
        table = pe.rtti_vftables(name)[0]
        assert pe.qword(table+37*8) == base+method


def appearance(exe, rows):
    from native_nif_float import fixture, prepare
    pe = PE(exe)
    n, _ = fixture(exe, True, True)
    prepare(n, pe)
    map_appearance(n, pe)
    u, put = n.u, n.movement.put
    for page in (0xfab000, 0xfa1000):
        off = pe.va2off(n.base+page)
        u.mem_map(n.base+page, 4096, UC_PROT_READ | UC_PROT_EXEC)
        u.mem_write(n.base+page, pe.d[off:off+4096])
    arena = 0x1900000
    u.mem_map(arena, 0x400000)
    data, obj, mod, scale, samples, records, output = (arena+i for i in
        (0, 256, 768, 1024, 4096, 0x100000, 0x300000))
    put(obj+0x158, "Q", data)
    put(data, "Q", pe.rtti_vftables("NiPSysData")[0])
    put(data+0x90, "Q", records)
    counts = Counter()
    paths = set()
    for row in map(json.loads, rows):
        paths.add(row["path"])
        name, settings, age = row["name"], row["settings"], row["age"]
        color = name == "BSPSysSimpleColorModifier"
        count = len(age)
        assert 0 < count <= 65535 and len(settings) <= 65535
        put(data+0x12, "H", count)
        put(data+0x7c, "H", count)
        put(data+0x38, "Q8xQ", output if color else 0, 0 if color else output)
        put(mod, "Q", pe.rtti_vftables(name)[0])
        put(mod+32, "QB", obj, 1)
        if color:
            put(mod+48, "18i", *settings)
            n.call(0x157d6e0, mod, obj)
            assert u.mem_read(mod+120, 1)[0] == 0
        else:
            assert name == "BSPSysScaleModifier"
            put(mod+48, "Q", scale)
            put(scale+16, "QI", samples, len(settings))
            put(samples, f"{len(settings)}i", *settings)
            counts["scaleKeys"] += len(settings)
        u.mem_write(records, b"".join(struct.pack("<12xif12x", a, 1) for a in age))
        width = 4 if color else 1
        u.mem_write(output, b"\xcd"*(4*width*count))
        n.call(0x157d420 if color else 0x1003bd0, mod, r8=data, limit=5000000)
        assert u.reg_read(x.UC_X86_REG_AL)
        actual = struct.unpack(f"<{width*count}i", u.mem_read(output, width*count*4))
        for i, (a, b) in enumerate(zip(actual, row["expected"], strict=True)):
            assert a == b, (row["path"], row["block"], name, i//width, i%width, a, b)
        counts["colors" if color else "scales"] += 1
        counts["colorSamples" if color else "sizeSamples"] += count
    assert counts["colors"] and counts["scales"]
    print(json.dumps(dict(scenes=len(paths), **counts)))


MODIFIERS = {
    "AgeDeath": ("NiPSysAgeDeathModifier", 0x1a61ba0, 0xfa67f0),
    "Lod": ("BSPSysLODModifier", 0x1b4dfb0, 0x157e280),
    "Position": ("NiPSysPositionModifier", 0x1a66460, 0xfb74c0),
    "Spawn": ("NiPSysSpawnModifier", 0x1a66c20, 0xfb9810),
    "BoundUpdate": ("NiPSysBoundUpdateModifier", 0x1a62008, 0xfa80d0),
    "SimpleColor": ("BSPSysSimpleColorModifier", 0x1b4ddb8, 0x157d420),
    "Scale": ("BSPSysScaleModifier", 0x1a73438, 0x1003bd0),
    "Rotation": ("NiPSysRotationModifier", 0x1a66a20, 0xfb8c80),
    "SubTexture": ("BSPSysSubTexModifier", 0x1a731c8, 0x1003440),
    "Gravity": ("NiPSysGravityModifier", 0x1a5f2e8, 0xf9c7e0),
    "Drag": ("NiPSysDragModifier", 0x1a62ca8, 0xfacbf0),
    "Bomb": ("NiPSysBombModifier", 0x1a61d98, 0xfa71b0),
    "InheritVelocity": ("BSPSysInheritVelocityModifier", 0x1a679c8, 0xfbffa0),
    "Recycle": ("BSPSysRecycleBoundModifier", 0x1a677f8, 0xfbf350),
    "Wind": ("BSWindModifier", 0x1a6b2d8, 0xfd8e40),
    "ColliderManager": ("NiPSysColliderManager", 0x1a62418, 0xfa9e10),
    "StripUpdate": ("BSPSysStripUpdateModifier", 0x1a72fa8, 0x1002be0)
}


def map_scene_random(native, pe):
    base, u = native.base, native.u
    assert pe.cstr(base+pe.qword(base+0x17c9270)+2) == "srand"
    u.mem_map(base+0xce4000, 4096, UC_PROT_READ | UC_PROT_EXEC)
    off = pe.va2off(base+0xce4000)
    u.mem_write(base+0xce4000, pe.d[off:off+4096])
    u.mem_protect(base+0x219e000, 4096, UC_PROT_READ | UC_PROT_WRITE)
    u.mem_map(base+0x219f000, 4096, UC_PROT_READ | UC_PROT_WRITE)


def seed_scene(native, seed, stub):
    base, put = native.base, native.movement.put
    put(stub, "B", 0xc3)  # CRT output is supplied independently
    put(base+0x17c9270, "Q", stub)
    native.call(0xce4460, base+0x219e810, seed)
    assert native.u.mem_read(base+0x219f1d4, 5) == struct.pack("<IB", 623, 1)


def scene_random(exe, rows):
    from native_nif_float import fixture
    n, _ = fixture(exe, True, True)
    map_scene_random(n, PE(exe))
    stub = 0x1900000
    n.u.mem_map(stub, 4096)
    counts = Counter()
    for row in map(json.loads, rows):
        seed_scene(n, row["seed"], stub)
        for i, word in enumerate(row["words"]):
            n.call(0xce44e0, n.base+0x219e810, 0xffffffff)
            actual = n.u.reg_read(x.UC_X86_REG_EAX)
            assert actual == word, (row["seed"], i, actual, word)
            counts["words"] += 1
        counts["seeds"] += 1
    assert counts["words"]
    print(json.dumps(counts))


def check_scene_cursor(native, step, key):
    if step.get("sceneDraws") is not None:
        cursor = (step["sceneDraws"] + 623) % 624
        assert native.u.mem_read(native.base+0x219f1d4, 4) == struct.pack("<I", cursor), (key, cursor)


def map_life(native, pe):
    base, u = native.base, native.u
    map_appearance(native, pe)
    map_scene_random(native, pe)
    for page in (0xf14000, 0xf15000, 0xfab000, 0xfa6000, 0xfb7000, 0xfa8000,
                 0x157e000, 0x14e7000, 0x1b2e000, 0x1b4e000, 0x1b4000, 0xfb8000, 0x2b6000, 0xfac000,
                 0xfa7000, 0xfbf000, 0x1a67000, 0x1a6b000, 0xfd8000, 0xfb5000, 0xfb6000, 0xfc1000,
                 0x20ce000, 0xef7000, 0xfbd000, 0xfbe000, 0x1002000, 0x1a72000, 0x1815000, 0x18d5000,
                 0xfb3000, 0xfb4000, 0x909000, 0x1895000, 0xedc000,
                 0x14ea000, 0x14ec000, 0x150e000, 0x222000):
        if not any(a <= base+page <= b for a, b, _ in u.mem_regions()):
            u.mem_map(base+page, 4096, UC_PROT_READ | UC_PROT_EXEC)
            off = pe.va2off(base+page)
            u.mem_write(base+page, pe.d[off:off+4096])
    if not any(a <= base+0x332d000 <= b for a, b, _ in u.mem_regions()):
        u.mem_map(base+0x332d000, 4096, UC_PROT_READ | UC_PROT_WRITE)
    assert pe.qword(base+0x1a628d8+42*8) == base+0xfab490
    assert pe.qword(base+0x1a66c20+42*8) == base+0xfb9820
    assert base+0x1a65d98 in pe.rtti_vftables("NiPSysMeshEmitter")
    assert pe.qword(base+0x1a65d98+42*8) == base+0xfa03b0
    assert pe.qword(base+0x1a65d98+43*8) == base+0xfb3860
    # Supply the two allocations only. F05990 builds the full sqrt table
    # via EDC130. The initial one-element constructor array is replaced
    # by the linked mesh array before any emission.
    heap = 0x2d00000
    u.mem_map(heap, 4096)

    def allocate(uc, address, size, unused):
        table = address == base+0xedc13e
        assert uc.reg_read(x.UC_X86_REG_ECX) == (1024 if table else 1)
        uc.reg_write(x.UC_X86_REG_RAX, heap if table else heap+1024)
        uc.reg_write(x.UC_X86_REG_RIP, address+size)

    for pc in (base+0xedc13e, base+0xfb37d3):
        u.hook_add(UC_HOOK_CODE, allocate, begin=pc, end=pc)
    native.call(0xf05990)
    assert u.mem_read(base+0x331d980, 8) == struct.pack("<Q", heap)
    assert pe.qword(base+0x1a628d8+39*8) == base+0xfab3c0
    assert base+0x1a675c0 in pe.rtti_vftables("BSStripPSysData")
    assert pe.qword(base+0x1a675c0+39*8) == base+0xfbd9e0
    assert pe.qword(base+0x1a72fa8+38*8) == base+0x1002c80
    assert pe.cstr(base+pe.qword(base+0x17c8de8)+2) == "acosf"
    assert pe.qword(base+0x1a66a20+38*8) == base+0xfb8d60
    assert pe.qword(base+0x1a679c8+38*8) == base+0xfc0050
    assert pe.qword(base+0x1a679c8+39*8) == base+0xfc0100
    assert pe.cstr(base+pe.qword(base+0x17c8e30)+2) == "expf"
    assert pe.cstr(base+pe.qword(base+0x17c8e58)+2) == "fmodf"
    for name, table, method in MODIFIERS.values():
        assert base+table in pe.rtti_vftables(name) and pe.qword(base+table+37*8) == base+method
    for name, table, *methods in COLLIDERS.values():
        assert base+table in pe.rtti_vftables(name)
        assert all(pe.qword(base+table+i*8) == base+m for i, m in enumerate(methods, 37))


class SceneLife:
    def __init__(self, native, alloc, obj, data, emitter, arrays, source, owner):
        base, u, put = native.base, native.u, native.movement.put
        self.native, self.obj, self.data, self.arrays = native, obj, data, arrays
        self.table, self.view = alloc(512), alloc(384)
        put(self.view+0xf4, "I", 1 << 15)
        put(obj+0x180, "3f", 1, 1, 1)
        self.nodes = []
        self.rotation = (0, 0, 0)
        self.inheritance = None
        self.gravity = {}
        self.drag = set()
        self.bomb = set()
        self.recycle = set()
        self.wind = set()
        self.colliders = {}
        self.bound = None
        fields = iter(source.get("forces", source.get("gravity", [])))
        link = obj+0x168
        for kind in source["order"]:
            link, = struct.unpack("<Q", u.mem_read(link, 8))
            ptr, = struct.unpack("<Q", u.mem_read(link+16, 8))
            if kind == "Emitter":
                assert ptr == emitter
            else:
                put(ptr, "Q", base+MODIFIERS[kind][1])
            put(ptr+32, "QB", obj, source["active"][len(self.nodes)] if "active" in source else 1)
            self.nodes.append(ptr)
            if kind == "AgeDeath" and source.get("deathSpawn"):
                bind_spawn(native, ptr, source["deathSpawn"], alloc(96), True)
            if kind == "BoundUpdate":
                self.bound = ptr
                skip = source["skip"]
                assert skip >= 0
                put(ptr+48, "hH4xQ", skip, 0, alloc(16*max(1, skip)))
            elif kind == "Lod":
                put(ptr+48, "4i", *source["lod"])
            elif kind == "SimpleColor":
                put(ptr+48, "18i", *source["colors"])
                native.call(0x157d6e0, ptr, obj)
            elif kind == "Rotation":
                capacity, = struct.unpack("<H", u.mem_read(data+0x12, 2))
                self.rotation = tuple(alloc(width*capacity) for width in (4, 4, 12))
                bind_rotation(put, ptr, data, source["rotation"], self.rotation)
            elif kind == "SubTexture":
                put(ptr+48, "7i", *source["atlas"])
            elif kind == "ColliderManager":
                self.colliders = bind_colliders(native, ptr, source["colliders"], alloc, owner)
            elif kind == "StripUpdate":
                bind_strips(native, data, ptr, source["strip"], alloc)
            elif kind == "InheritVelocity":
                self.inheritance = ptr
                origin = 0 if source["inheritObject"] is None else owner(
                    {"object": source["inheritObject"], "objectFlags": source["inheritFlags"]})
                bind_inheritance(put, ptr, origin, source["inheritance"])
            elif kind in ("Gravity", "Drag", "Bomb", "Recycle", "Wind"):
                field = next(fields)
                origin = 0 if field["origin"] < 0 else owner({"object": field["origin"], "objectFlags": field["flags"]})
                put(ptr+40, "B", field.get("active", True))
                bind_force(put, ptr, origin, kind, field["settings"])
                if kind == "Gravity":
                    self.gravity[ptr] = field["settings"]["values"][4]
                elif kind == "Drag":
                    self.drag.add(ptr)
                elif kind == "Bomb":
                    self.bomb.add(ptr)
                elif kind == "Recycle":
                    self.recycle.add(ptr)
                else:
                    self.wind.add(ptr)
            elif kind == "Scale":
                samples = source["scales"]
                scale, values = alloc(32), alloc(4*len(samples))
                put(ptr+48, "Q", scale)
                put(scale+16, "QI", values, len(samples))
                put(values, f"{len(samples)}i", *samples)
        assert not any(u.mem_read(link, 8))
        assert next(fields, None) is None

    def bind(self, step):
        # EE0930 uses the per-family thunk table. Override only slot 57
        # on this object, leaving other systems at the clock boundary.
        n = self.native
        table, = struct.unpack("<Q", n.u.mem_read(self.obj, 8))
        if table != self.table:
            n.u.mem_write(self.table, bytes(n.u.mem_read(table, 512)))
            n.movement.put(self.table+57*8, "Q", n.base+0xf99510)
            n.movement.put(self.obj, "Q", self.table)
        prop, = struct.unpack("<Q", n.u.mem_read(self.obj+0x128, 8))
        if "view" in step:
            view = step["view"]
            assert bool(prop) == (view is not None)
            if view:
                n.movement.put(self.view+0xf4, "I", int(view["ignoreDistance"]) << 15)
                n.movement.put(self.view+0x144, "f", view["distance"])
        if prop:
            n.movement.put(prop+96, "Q", self.view)

    def verify(self, step, calls, hits, counts, key):
        u, data = self.native.u, self.data
        scales = bytes(u.mem_read(self.obj+0x180, 12))
        expected = struct.pack("<3i", *step["scales"]) if "scales" in step else struct.pack("<3f", 1, 1, 1)
        assert scales == expected, (key, scales, expected)
        counts["lodEmission"] += scales[:4] != struct.pack("<f", 1)
        counts["lodRadius"] += scales[8:] != struct.pack("<f", 1)
        check_scene_cursor(self.native, step, key)
        check_inheritance(u, self.inheritance, step, counts, key)
        check_impacts(self.colliders, hits, step, counts, key)
        check_strips(u, data, step, counts, key)
        skipped = step.get("skipped", [])
        if calls:
            assert skipped == [i for i, p in enumerate(self.nodes) if not u.mem_read(p+40, 1)[0]], key
        enabled = [p for i, p in enumerate(self.nodes) if i not in skipped]
        assert calls == enabled[:step["visited"]], (key, calls, enabled)
        counts["dragVisits"] += sum(ptr in self.drag for ptr in calls)
        counts["bombVisits"] += sum(ptr in self.bomb for ptr in calls)
        counts["recycleVisits"] += sum(ptr in self.recycle for ptr in calls)
        counts["windVisits"] += sum(ptr in self.wind for ptr in calls)
        counts["disabledFields"] += len(skipped)
        for ptr in calls:
            if ptr in self.gravity:
                counts["gravityVisits"] += 1
                counts["gravityChanged"] += u.mem_read(ptr+72, 4) != struct.pack("<i", self.gravity[ptr])
        assert u.mem_read(self.obj+0x110, 16) == struct.pack("<4i", *step["bound"]), key
        assert u.mem_read(data+0x14, 16) == struct.pack("<4i", *step["dataBound"]), key
        if self.bound is not None:
            skip, cursor, cache = struct.unpack("<hH4xQ", u.mem_read(self.bound+48, 16))
            assert (cursor, skip) == (step["cursor"], step["updateSkip"]), key
            for i, sphere in enumerate(step["history"]):
                assert u.mem_read(cache+i*16, 16) == struct.pack("<4i", *sphere), (key, i)
        assert u.mem_read(data+0x7c, 2) == struct.pack("<H", len(step["active"])), key
        assert u.mem_read(data+0xa0, 4) == struct.pack("<HH", step["pending"], step["first"]), key
        for particle in step["active"]:
            check_particle(u, self.arrays, particle, key)
            check_rotation(u, self.rotation, particle, key)
            counts["liveSpins"] += particle.get("spin") is not None
            counts["liveAtlas"] += particle.get("atlas") is not None
        counts["liveActive"] += len(step["active"])
        counts["liveModifiers"] += len(calls)
        counts["liveVisits"] += 1
        counts["liveBounds"] += step["bound"][3] != 0


class Life:
    """F99510 with ordinary NiPSysData and a supplied linked modifier order."""
    def __init__(self, native, pe, arena, obj, data, emitter, counts):
        self.native, self.obj, self.data, self.emitter, self.counts = native, obj, data, emitter, counts
        self.arena = arena
        self.rotation = tuple(arena+i*4096 for i in (3, 4, 5))
        base, u, put = native.base, native.u, native.movement.put
        map_life(native, pe)
        bind_expf(native, arena+0x1900)
        bind_math(native, arena+0x1920, 0x17c8de8, "acosf", (x.UC_X86_REG_XMM0,))
        bind_math(native, arena+0x1910, 0x17c8e58, "fmodf", (x.UC_X86_REG_XMM0, x.UC_X86_REG_XMM1))
        self.parent, self.prop, self.view = arena+0x1000, arena+0x1200, arena+0x1300
        self.rate, self.controller, self.context = arena+0x1500, arena+0x1600, arena+0x1700
        put(obj, "Q", pe.rtti_vftables("NiParticleSystem")[0])
        u.reg_write(x.UC_X86_REG_GS_BASE, TLS)
        put(self.parent, "Q", pe.rtti_vftables("BSFadeNode")[0])
        put(obj+48, "Q", self.parent)
        put(self.prop+96, "Q", self.view)
        # FA8F20 frees the initially null bound cache before allocating.
        put(base+0xcde6a0, "B", 0xc3)
        self.calls = []
        self.hits = []
        self.spawns = []
        observe_spawns(native, self.spawns, counts)
        u.hook_add(UC_HOOK_CODE, record_impact, self.hits, begin=base+0xfc1f30, end=base+0xfc1f30)

        def watch(uc, address, length, unused):
            if address == base+0xf996df:
                self.calls.append(uc.reg_read(x.UC_X86_REG_RCX))
            elif address == base+0xfab3c0:
                counts["retired"] += 1
                active, = struct.unpack("<H", uc.mem_read(data+0x7c, 2))
                counts["tailCopies"] += uc.reg_read(x.UC_X86_REG_DX) != active-1
            elif address == base+0xf99571:
                counts["resets"] += 1
            else:
                counts["initializers"] += 1
        for pc in (0xf996df, 0xfab3c0, 0xf99571, 0xf99a08):
            u.hook_add(UC_HOOK_CODE, watch, begin=base+pc, end=base+pc)

    def boundaries(self, groups, positions, info):
        n, put = self.native, self.native.movement.put
        manager = self.arena+0x2000
        put(manager+32, "Q", self.obj)
        put(self.obj+0x18c, "f", 1)
        put(self.data+0x7c, "H", 1)
        counts = Counter()
        for i, group in enumerate(groups):
            cursor = manager+256

            def alloc(size):
                nonlocal cursor
                cursor += size
                assert cursor <= self.arena+0x3000
                return cursor-size

            nodes = bind_colliders(n, manager, group["colliders"], alloc)
            for j, ray in enumerate(group["rays"]):
                px, pz, speed, end = ray["input"]
                put(positions, "i4xi", px, pz)
                put(info, "8xi8xf", speed, -1)
                self.hits.clear()
                n.call(0xfa9e10, manager, r8=self.data, r9=positions,
                       xmm1=struct.unpack("<f", struct.pack("<i", end))[0])
                check_impacts(nodes, self.hits, ray, counts, (i, j))
                stamp = ray["impacts"][0]["hit"][3] if ray["impacts"] else bits(1.)
                assert n.u.mem_read(info+20, 4) == struct.pack("<i", stamp), (i, j)
                self.counts["boundaryRays"] += 1
                self.counts["boundaryHits"] += len(self.hits)
        put(self.data+0x7c, "H", 0)

    def start(self, row):
        n, obj = self.native, self.obj
        put = n.movement.put
        self.nodes = []
        self.inheritance = None
        self.colliders = {}
        put(n.base+0x331d858, "I", 0)
        put(obj+0x180, "3fI", 1, 1, 1, 0xff7fffff)
        put(obj+0x110, "16x")
        put(self.data+0x14, "16x")
        put(self.data+0x50, "16x")
        if row.get("sceneSeed") is not None:
            seed_scene(n, row["sceneSeed"], self.arena+0x1800)
        self.clocked = row["clocked"]
        if self.clocked:
            put(TLS+0x80+0x9cc, "I16x", 0xffffffff)
            put(obj+24, "Q", self.rate)
            put(self.rate, "Q8xH", n.base+0x1a5f028, 104 if row["loop"] else 108)
            put(self.rate+56, "QQ16xQ", obj, self.controller, self.emitter)
            put(self.controller, "Q8xH2x2f8xII4xI", n.base+0x1a60c80, 76, row["frequency"], row["phase"],
                0xff7fffff, 0xff7fffff, 0xff7fffff)
            put(self.controller+56, "QQ", obj, 0)
        else:
            put(obj+24, "Q", 0)
        n.u.mem_write(self.arena, bytes(0x1000))
        link = obj+0x168
        fields = iter(row.get("forces", row.get("gravity", [])))
        for i, kind in enumerate(row["modifiers"]):
            node = self.arena+i*256
            ptr = self.emitter if kind == "Emitter" else node+32
            if kind != "Emitter":
                put(ptr, "Q", n.base+MODIFIERS[kind][1])
            put(ptr+32, "QB", obj, 1)
            if kind == "AgeDeath" and row.get("deathSpawn"):
                bind_spawn(n, ptr, row["deathSpawn"], self.arena+0x1c00, True)
            if kind == "BoundUpdate":
                self.bound = ptr
                n.call(0xfa8f20, ptr, row["skip"] & 0xffff)
            elif kind == "Lod":
                put(ptr+48, "4i", *row["lod"])
            elif kind == "Rotation":
                bind_rotation(put, ptr, self.data, row["rotation"], self.rotation)
            elif kind == "SubTexture":
                put(ptr+48, "7i", *row["atlas"])
            elif kind == "ColliderManager":
                cursor = self.arena+0x6000

                def alloc(size):
                    nonlocal cursor
                    cursor += size
                    assert cursor <= self.arena+0x9000
                    return cursor-size

                self.colliders = bind_colliders(n, ptr, row["colliders"], alloc)
            elif kind == "StripUpdate":
                cursor = self.arena+0x9000

                def alloc(size):
                    nonlocal cursor
                    cursor += size
                    assert cursor <= self.arena+0x89000
                    return cursor-size

                bind_strips(n, self.data, ptr, row["strip"], alloc)
            elif kind == "InheritVelocity":
                self.inheritance = ptr
                self.source = self.arena+0x1a00 if row["linked"] else 0
                bind_inheritance(put, ptr, self.source, row["inheritance"])
            elif kind in ("Gravity", "Drag", "Bomb", "Recycle", "Wind"):
                field = next(fields)
                origin = 0
                if field["world"] is not None:
                    origin = self.arena+0x2000+i*256
                    put(origin+0x48, "26i", *field["local"], *field["world"])
                bind_force(put, ptr, origin, kind, field["settings"])
            put(link, "Q", node)
            put(node+16, "Q", ptr)
            link = node
            self.nodes.append(ptr)

    def update(self, step, arrays, key):
        n, obj, data, counts = self.native, self.obj, self.data, self.counts
        u, put = n.u, n.movement.put
        if step.get("retire") is not None:
            table, = struct.unpack("<Q", u.mem_read(data, 8))
            method, = struct.unpack("<Q", u.mem_read(table+39*8, 8))
            for index in step["retire"]:
                n.call(method-n.base, data, index)
                counts["explicitRetire"] += 1
            active, = struct.unpack("<H", u.mem_read(data+0x7c, 2))
            pending, first = struct.unpack("<HH", u.mem_read(data+0xa0, 4))
            if first > active and pending:
                if step["published"]:
                    gap = first-active
                    counts["shortGap" if gap < pending else "equalGap" if gap == pending else "longGap"] += 1
                    counts["admittedFromTail"] += min(gap, pending)
                else:
                    counts["heldGap"] += 1
        view = step["view"]
        if step.get("wind"):
            publish_wind(n, step["wind"], counts)
        if self.inheritance and self.source:
            put(self.source+0xa0, "3i", *step["source"])
        put(obj+0x128, "Q", self.prop if view else 0)
        if view:
            put(self.view+0xf4, "I", int(view["ignoreDistance"]) << 15)
            put(self.view+0x144, "f", view["distance"])
        put(obj+0x190, "B", step["reset"])
        put(self.parent+0xf4, "I", 0)
        put(self.parent+0x109, "B", 0)
        self.calls.clear()
        self.hits.clear()
        self.spawns.clear()
        if self.clocked:
            put(self.context, "fI", step["time"], 1)
            put(self.controller+16, "H", 68 | (step["enabled"] << 3) | (step["force"] << 7))
            n.call(0xfa27f0, self.controller, self.context, limit=500000)
            assert u.mem_read(self.controller+36, 16) == struct.pack("<4i", *step["clock"]), (key, step["clock"])
            counts["published" if step["published"] else "held"] += 1
            counts["heldPending"] += step["pending"]
        else:
            n.call(0xf99510, obj, xmm1=step["time"], limit=500000)
        assert self.calls == self.nodes[:step["visited"]], (key, self.calls)
        assert self.spawns == (step.get("spawns") or []), (key, self.spawns[:3], (step.get("spawns") or [])[:3])
        check_impacts(self.colliders, self.hits, step, counts, key)
        check_strips(u, data, step, counts, key)
        check_scene_cursor(n, step, key)
        check_inheritance(u, self.inheritance, step, counts, key)
        assert u.mem_read(obj+0x180, 17) == struct.pack("<3ifB", *step["scales"], step["systemTime"],
                                                     step["reset"] and not step["published"]), key
        changed = step["changed"]
        assert u.mem_read(self.parent+0xf4, 4) == struct.pack("<I", changed << 22), key
        assert u.mem_read(self.parent+0x109, 1)[0] == changed << 5, key
        assert u.mem_read(obj+0x110, 16) == struct.pack("<4i", *step["bound"]), (key, step["bound"], struct.unpack("<4i", u.mem_read(obj+0x110, 16)))
        assert u.mem_read(data+0x14, 16) == struct.pack("<4i", *step["dataBound"]), key
        skip, cursor, cache = struct.unpack("<hH4xQ", u.mem_read(self.bound+48, 16))
        assert (cursor, skip) == (step["cursor"], step["updateSkip"]) and max(skip, 1) == len(step["history"]), key
        for i, sphere in enumerate(step["history"]):
            assert u.mem_read(cache+i*16, 16) == struct.pack("<4i", *sphere), (key, i, sphere)
        active = len(step["active"])
        assert u.mem_read(data+0x7c, 2) == struct.pack("<H", active), key
        assert u.mem_read(n.base+0x331d858, 4) == struct.pack("<I", active if step["published"] else 0), key
        assert u.mem_read(data+0xa0, 4) == struct.pack("<HH", step["pending"], step["first"]), key
        for particle in step["active"]:
            check_particle(u, arrays, particle, key, counts if self.colliders else None)
            check_rotation(u, self.rotation, particle, key)
            counts["spins"] += particle.get("spin") is not None
            counts["axes"] += particle.get("axis") is not None
            counts["atlas"] += particle.get("atlas") is not None
        counts["active"] += active
        counts["boundChanges"] += changed
        counts["rotating"] += cursor != 0
        counts["modifiers"] += len(self.calls)
        counts["shortCircuits"] += step["published"] and len(self.calls) < len(self.nodes)


def mesh_children(exe, rows):
    """Linked NiMeshPSysData slots, with real BSTriShape downward passes."""
    from native_nif_float import fixture, prepare
    pe = PE(exe)
    n, _ = fixture(exe, True, True)
    prepare(n, pe)
    map_particles(n, pe)
    map_life(n, pe)
    base, u, put = n.base, n.u, n.movement.put
    table = pe.rtti_vftables("NiMeshPSysData")[0]
    update = pe.rtti_vftables("NiPSysMeshUpdateModifier")[0]
    shape = pe.rtti_vftables("BSTriShape")[0]
    assert pe.qword(table+42*8) == base+0xfa3690 and pe.qword(table+16) == base+0xfa4070
    assert pe.qword(update+37*8) == base+0xfa1be0
    assert pe.qword(shape+44*8) == base+0xefc6e0
    page = base+0xfa4000
    if not any(a <= page <= b for a, b, _ in u.mem_regions()):
        u.mem_map(page, 4096, UC_PROT_READ | UC_PROT_EXEC)
        off = pe.va2off(page)
        u.mem_write(page, pe.d[off:off+4096])
    arena = 0x1900000
    u.mem_map(arena, 0x20000)
    obj, node, data, bound, mod = (arena+i*512 for i in range(5))
    links, pos, info, radius, size, angles, axes, children = (arena+i*4096 for i in range(1, 9))
    put(base+0xcde6a0, "B", 0xc3)
    counts = Counter()
    calls = []

    def visit(uc, pc, length, unused):
        context = uc.reg_read(x.UC_X86_REG_RDX)
        assert uc.reg_read(x.UC_X86_REG_R8D) == 0
        calls.append((uc.reg_read(x.UC_X86_REG_RCX), bytes(uc.mem_read(context, 8))))

    u.hook_add(UC_HOOK_CODE, visit, begin=base+0xefc6e0, end=base+0xefc6e0)
    for row in map(json.loads, rows):
        counts["schedules"] += 1
        capacity = row["capacity"]
        assert capacity <= 128
        u.mem_write(arena, bytes(0x20000))
        put(data, "Q10xH4i", table, capacity, *row["data"])
        put(data+0x30, "Q8x4Q", pos, radius, size, angles if row["angles"] else 0, axes if row["axes"] else 0)
        put(data+0x90, "Q16xQ", info, node)
        put(node+0xe4, "4i", *row["node"])
        put(node+0x118, "Q", links)
        put(bound, "Q24xQ", base+MODIFIERS["BoundUpdate"][1], obj)
        put(mod, "Q24xQ", update, obj)
        n.call(0xfa8f20, bound, row["skip"] & 0xffff)
        for i in range(capacity):
            child = children+512*i
            put(links+8*i, "Q", child)
            put(child, "Q", shape)
            put(child+48, "Q", node)
            put(child+0x48, "13i", *row["initial"])
            put(child+0xf4, "I", 3)
        for frame, step in enumerate(row["frames"]):
            key = row["skip"], row["angles"], row["axes"], frame
            count = len(step["rows"])
            put(node+0x7c, "13i", *step["parent"])
            put(data+0x7c, "H", 0)
            put(data+0xa0, "HH", count, 0)
            for i, p in enumerate(step["rows"]):
                put(children+512*i+0x110, "4i", *step["model"])
                put(pos+12*i, "3i", *p["position"])
                put(info+32*i, "6i", *p["info"])
                put(size+4*i, "f", p["size"])
                put(radius+4*i, "i", p["radius"])
                if row["angles"]:
                    put(angles+4*i, "i", p["spin"][0])
                if row["axes"]:
                    put(axes+12*i, "3i", *p["axis"])
            n.call(0xfa3690, data)
            calls.clear()
            n.call(0xfa1be0, mod, r8=data, r9=pos, limit=500000)
            assert len(calls) == count == len(step["outputs"])
            for i, output in enumerate(step["outputs"]):
                child = children+i*512
                assert calls[i] == (child, struct.pack("<fI", output["age"], output["flags"])), (key, i)
                assert bool(u.mem_read(child+0xf4, 1)[0] & 1) != output["visible"]
                for field, offset in (("local", 0x48), ("world", 0x7c), ("sphere", 0xe4)):
                    words = output[field]
                    actual = list(struct.unpack(f"<{len(words)}i", u.mem_read(child+offset, len(words)*4)))
                    assert actual == words, (key, i, field, actual, words)
                counts["children"] += 1
                counts["axisAngle"] += row["angles"] and row["axes"]
            n.call(0xfa80d0, bound, r8=data, r9=pos, limit=200000)
            skip, cursor, cache = struct.unpack("<hH4xQ", u.mem_read(bound+48, 16))
            assert (skip, cursor) == (step["updateSkip"], step["cursor"]), key
            for i, sphere in enumerate(step["history"]):
                assert u.mem_read(cache+16*i, 16) == struct.pack("<4i", *sphere), (key, "cache", i)
            for ptr, field in ((obj+0x110, "system"), (data+0x14, "data"), (node+0xe4, "node")):
                assert u.mem_read(ptr, 16) == struct.pack("<4i", *step[field]), (key, field)
            counts["frames"] += 1
            counts["differentSpheres"] += step["system"] != step["node"]
            counts["empty"] += count == 0
    assert counts["children"]
    print(json.dumps(counts))


def mesh_samples(exe, rows):
    from native_nif_float import fixture, prepare
    pe = PE(exe)
    n, _ = fixture(exe, True, True)
    prepare(n, pe)
    map_particles(n, pe)
    map_life(n, pe)
    base, u, put = n.base, n.u, n.movement.put
    arena = 0x1900000
    u.mem_map(arena, 0x10000)
    obj, emitter, result = arena+256, arena+768, arena+1024
    put(base+0x17c9280, "Q", arena)
    put(arena, "B", 0xc3)
    counts = Counter()

    def draw(uc, address, size, unused):
        nonlocal consumed
        uc.reg_write(x.UC_X86_REG_EAX, sample["draws"][consumed])
        consumed += 1

    def alloc(size):
        nonlocal cursor
        cursor += size
        assert cursor <= arena+0x10000
        return cursor-size

    u.hook_add(UC_HOOK_CODE, draw, begin=arena, end=arena)
    for row in map(json.loads, rows):
        cursor = arena+2048
        mesh = row["mesh"]
        pointers = {}
        for entry in mesh["entries"]:
            ptr = pointers[entry["origin"]] = alloc(512)
            put(ptr+0x7c, "13i", *entry["world"])
        n.call(0xfb3780, emitter)
        put(obj+0x7c, "13i", *row["system"])
        put(emitter+32, "Q", obj)
        put(emitter+52, "ff", row["speed"], row["variation"])
        bind_mesh(n, alloc, emitter, mesh, lambda item: pointers[item["object"]])
        counts["schedules"] += 1
        for j, sample in enumerate(row["samples"]):
            consumed = 0
            put(result, "12x3i", *sample["input"])
            n.call(0xfb3860, emitter, result, result+12)
            actual = list(struct.unpack("<6i", u.mem_read(result, 24)))
            assert consumed == len(sample["draws"]) and actual == sample["output"], (
                mesh["mode"], mesh["velocity"], row["i"], j, consumed, actual, sample)
            counts["placements"] += 1
            counts["draws"] += consumed
    assert counts["placements"]
    print(json.dumps(counts))


def run(exe, rows):
    from native_nif_float import fixture, prepare
    pe = PE(exe)
    native, _ = fixture(exe, True, True)
    prepare(native, pe)
    tables = map_particles(native, pe)
    base, u, put = native.base, native.u, native.movement.put
    arena = 0x1900000
    u.mem_map(arena, 0x90000)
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
    life = None

    def draw(uc, address, length, unused):
        nonlocal consumed
        uc.reg_write(x.UC_X86_REG_EAX, step["draws"][consumed])
        consumed += 1

    def published(uc, address, length, unused):
        if address == callback:
            assert uc.reg_read(x.UC_X86_REG_RCX) == mod
            assert uc.reg_read(x.UC_X86_REG_RDX) == data
            assert uc.reg_read(x.UC_X86_REG_R9) == positions
            indices.append(uc.reg_read(x.UC_X86_REG_R8D))
        else:
            assert uc.reg_read(x.UC_X86_REG_RCX) == obj
            indices.append(uc.reg_read(x.UC_X86_REG_DX))

    def placed(uc, address, length, unused):
        assert address == base+METHODS[row["shape"]]
        relative = bytes(uc.mem_read(uc.reg_read(x.UC_X86_REG_RDX), 52))
        assert relative == struct.pack("<13i", *row["relative"]), (row["i"], row["relative"], struct.unpack("<13i", relative))
        counts["placements"] += 1

    for method in METHODS.values():
        u.hook_add(UC_HOOK_CODE, placed, begin=base+method, end=base+method)
    u.hook_add(UC_HOOK_CODE, draw, begin=rand, end=rand)
    for row in map(json.loads, rows):
        if not counts["schedules"]:
            if "modifiers" in row:
                life = Life(native, pe, arena+0x7000, obj, data, emitter, counts)
            pc = base+0xf999c0 if life else callback
            u.hook_add(UC_HOOK_CODE, published, begin=pc, end=pc)
        assert ("modifiers" in row) == bool(life)
        shape = row["shape"]
        counts["schedules"] += 1
        put(obj+0x7c, "13i", *row["system"])
        put(obj+0x188, "f", row["radiusScale"])
        if row["node"]:
            put(node+0x7c, "13i", *row["node"])
        native.call(CONSTRUCTORS[shape], emitter)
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
        assert 32*row["capacity"] <= 4096
        if life:
            if row.get("boundaries"):
                life.boundaries(row["boundaries"], positions, info)
                u.mem_write(positions, b"\xcd"*0x6000)
            life.start(row)
        for step in row["visits"]:
            consumed = 0
            indices.clear()
            for total in step.get("totals", []):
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
            assert consumed == step.get("birthDraws", step.get("consumed", len(step["draws"]))), (key, consumed)
            assert indices == [p["index"] for p in step["particles"]], key
            counts["visits"] += 1
            counts["draws"] += consumed
            counts["reduced"] += step["factor"] < 1
            for p in step["particles"]:
                check_particle(u, (positions, info, color, radius, size, image), p, key)
                if life:
                    check_rotation(u, life.rotation, p, key)
                counts[shape] += 1
            if life:
                before = consumed
                life.update(step["update"], (positions, info, color, radius, size, image), key)
                assert consumed == len(step["draws"]), (key, consumed)
                counts["forceDraws"] += consumed - before
    assert counts["placements"] == sum(counts[shape] for shape in METHODS) and all(counts[k] for k in METHODS)
    print(json.dumps(counts))


if __name__ == "__main__":
    if not __debug__:
        raise RuntimeError("Run without -O: comparison assertions are required.")
    if sys.argv[2:] == ["--appearance"]:
        appearance(Path(sys.argv[1]), sys.stdin)
    elif sys.argv[2:] == ["--mesh"]:
        mesh_samples(Path(sys.argv[1]), sys.stdin)
    elif sys.argv[2:] == ["--children"]:
        mesh_children(Path(sys.argv[1]), sys.stdin)
    elif sys.argv[2:] == ["--scene-random"]:
        scene_random(Path(sys.argv[1]), sys.stdin)
    else:
        run(Path(sys.argv[1]), sys.stdin)
