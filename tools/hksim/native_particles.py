"""Replay volume births, global pressure and pending reservations through NiParticle."""
from collections import Counter
import json
from pathlib import Path
import struct
import sys

from unicorn import UC_HOOK_CODE, UC_PROT_EXEC, UC_PROT_READ, UC_PROT_WRITE, x86_const as x
from native_check import PE

METHODS = {"Box": 0xfa96e0, "Sphere": 0xfb9e30, "Cylinder": 0xf9f770}
CONSTRUCTORS = {"Box": 0xfa96a0, "Sphere": 0xfb9e00, "Cylinder": 0xf9f740}


def map_particles(native, pe):
    base, u = native.base, native.u
    for page in (0x1a24000, 0x1a60000, 0xfa1000, 0xfa3000, 0xfa9000, 0xf9f000, 0xfb9000, 0xfba000, 0xf05000):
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


def check_particle(u, arrays, p, key):
    positions, info, color, radius, size, image = arrays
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


def volume_visits(native, alloc, cleanup, volumes, targets, owner):
    """Keep live modifier fields and NiAVObjects. Stop at the first particle initializer."""
    base, u, put = native.base, native.u, native.movement.put
    assert u.mem_read(base+0x20cf0b0, 4) == struct.pack("<f", 1)
    slots = {}
    for row in volumes:
        index = row["controller"]
        obj, emitter = targets[index]
        origin = 0 if row["origin"] is None else owner({"object": row["origin"], "objectFlags": row["originFlags"]})
        # The controller resolved the modifier by name before this call.
        # Preserve its linked header while installing the constructor defaults.
        header = bytes(u.mem_read(emitter+8, 40))
        native.call(CONSTRUCTORS[row["shape"]], emitter)
        u.mem_write(emitter+8, header)
        put(emitter+32, "Q", obj)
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

    rand = alloc(16)
    put(base+0x17c9280, "Q", rand)
    put(rand, "B", 0xc3)
    current = None

    def observe(uc, address, length, unused):
        nonlocal consumed, placed, published
        if address == rand:
            uc.reg_write(x.UC_X86_REG_EAX, current["draws"][consumed])
            consumed += 1
        elif address == base+0xf999e8:
            assert uc.reg_read(x.UC_X86_REG_RCX) == system
            assert uc.reg_read(x.UC_X86_REG_RDI) == storage[0]
            particle = current["particles"][published]
            assert uc.reg_read(x.UC_X86_REG_ESI) == particle["index"]
            check_particle(uc, storage, particle, key)
            published += 1
            # F999C0's epilogue is after the modifier loop; bypass that
            # loop only, retaining the actual caller and allocation state.
            uc.reg_write(x.UC_X86_REG_RBX, 0)
        else:
            assert address == base+METHODS[shape]
            assert uc.mem_read(uc.reg_read(x.UC_X86_REG_RDX), 52) == struct.pack("<13i", *current["relative"]), key
            placed += 1

    for pc in (rand, base+0xf999e8, *(base+m for m in METHODS.values())):
        cleanup.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, observe, begin=pc, end=pc))
    consumed = placed = published = 0
    system = storage = key = shape = None

    def check(index, frame, expected, counts):
        nonlocal current, consumed, placed, published, system, storage, key, shape
        current = expected.get("births")
        assert (current is not None) == (index in slots)
        if current is None:
            yield
            return
        row, system, emitter, data, storage = slots[index]
        shape = row["shape"]
        key = frame, index, shape
        consumed = placed = published = 0
        yield
        assert u.mem_read(emitter+52, 60) == struct.pack("<15i", *current["settings"]), key
        assert u.mem_read(emitter+48, 4) == struct.pack("<f", current["remainder"]), key
        assert u.mem_read(data+0xa0, 4) == struct.pack("<HH", current["count"], current["first"]), key
        assert consumed == len(current["draws"]) and placed == published == len(current["particles"]), key
        counts["volumeVisits"] += 1
        counts["volumeDraws"] += consumed
        counts["volumeCalls"] += len(expected["requests"])
        counts["volumeRequests"] += sum(len(r["ages"]) for r in expected["requests"])
        counts["volumeChanged"] += row["settings"] != current["settings"]
        counts[shape] += published
    return check


def run(exe, rows):
    from native_nif_float import fixture, prepare
    pe = PE(exe)
    native, _ = fixture(exe, True, True)
    prepare(native, pe)
    tables = map_particles(native, pe)
    base, u, put = native.base, native.u, native.movement.put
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
        assert address == base+METHODS[row["shape"]]
        relative = bytes(uc.mem_read(uc.reg_read(x.UC_X86_REG_RDX), 52))
        assert relative == struct.pack("<13i", *row["relative"]), (row["i"], row["relative"], struct.unpack("<13i", relative))
        counts["placements"] += 1

    for method in METHODS.values():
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
                check_particle(u, (positions, info, color, radius, size, image), p, key)
                counts[shape] += 1
    assert counts["placements"] == sum(counts[shape] for shape in METHODS) and all(counts[k] for k in METHODS)
    print(json.dumps(counts))


if __name__ == "__main__":
    run(Path(sys.argv[1]), sys.stdin)
