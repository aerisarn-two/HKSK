"""Use the embedded dragon curves and the separate shipped AnimationData blocks."""
import math
import struct

from native_movement import BLOCKS, BUCKETS, CLIPS, DATA, f32
from native_tracks import Tracks, CONTEXT, IDENTITY, OUTPUT
from reference_audit import audit, inspect, members, payload, reference_samples


def remap(native, slots, keys):
    """32585 rewrites the clip table in place; preserve file order and repeated indices."""
    table, pointer, indices, buckets, clips = 0x700000, 0x700100, 0x701000, 0x702000, 0x712000
    assert len(keys) <= 2048 and len(slots) <= 2700
    put = native.movement.put
    put(table + 12, "I24xQ", len(slots), buckets)
    put(pointer, "QQQ8xI", pointer + 8, 0, indices, len(keys))
    put(indices, f"{len(keys)}h", *keys)
    for i, slot in enumerate(slots):
        put(buckets + 24*i, "QQQ", i + 1, clips + 8*i, 1)
        put(clips + 8*i + 4, "h", slot)
    native.call(0x540780, table, pointer, limit=1000 + len(slots)*(64 + len(keys)*16))
    return [idx for idx, in struct.iter_unpack("<4xh2x", native.u.mem_read(clips, 8*len(slots)))]


def packer(native):
    """Run 32584 with two preallocated buffers in place of the engine heap."""
    u, put = native.u, native.movement.put
    u.mem_map(native.base + 0x369a000, 4096)
    put(native.base + 0x369ac98, "I", 2)
    u.mem_map(native.base + 0xcde000, 4096)
    # Both float buffers fit in 2048 bytes. The stub returns the next buffer.
    u.mem_write(native.base + 0xcde250, bytes.fromhex("48 b8") + struct.pack("<Q", 0x718000) +
                bytes.fromhex("48 81 fa 00 08 00 00 77 0e 48 8b 08 48 81 00 00 08 00 00 48 89 c8 c3 cc"))
    u.mem_map(0x718000, 0x3000)
    def pack(curve):
        put(0x718000, "QQ", DATA, BLOCKS)
        for i, field in enumerate(("xyz", "wxyz")):
            values = curve[field]
            times = curve[field + "Times"]
            if len(values) == 1 and values[0] == ([1, 0, 0, 0] if i else [0, 0, 0]):
                values = []
            addr = 0x719000 + i*4096
            put(addr, "8xQ8xI", addr + 64, len(values))
            for j, v in enumerate(values):
                put(addr + 64 + (16 + 4*i)*j, f"{4+i}f", times[j], *v)
        put(native.stack + 40, "QQ", 0x719000, 0x71a000)
        native.call(0x540550, 0x718008, 0, 1, xmm3=curve["duration"])
    return pack


def cache_blocks(lines):
    """Independently parse the clip keys and movement order for the native loader."""
    i = 1 + int(lines[0])
    for name in lines[1:i]:
        end = i + 1 + int(lines[i])
        block = lines[i+1:end]
        i = end
        j = 2 + int(block[1]) if int(block[0]) else 1
        if block[j] != "1":
            continue
        j += 1
        slots = []
        while j < len(block):
            slots.append((block[j], int(block[j+1])))
            j += 6 + int(block[j+5])
            if j < len(block) and not block[j]:
                j += 1
        i += 1 + int(lines[i])
        movements = {}
        j = end + 1
        while j < i:
            slot, nt = int(lines[j]), int(lines[j+2])
            nr = int(lines[j+3+nt])
            xyz = [list(map(float, s.split())) for s in lines[j+3:j+3+nt]]
            rot = [list(map(float, s.split())) for s in lines[j+4+nt:j+4+nt+nr]]
            duration = f32(float(lines[j+1]))
            movements[slot] = dict(origin=True, duration=duration, xyzTimes=[k[0] for k in xyz], xyz=[k[1:] for k in xyz],
                                    wxyzTimes=[k[0] for k in rot], wxyz=[[k[4], *k[1:4]] for k in rot])
            j += 4 + nt + nr
            if j < i and not lines[j]:
                j += 1
        yield name, block, slots, movements


def parse_cache(native, lines):
    native.u.mem_map(0x700000, 0x18000)
    pack = packer(native)
    native.movement.load([dict(times=[1], xyz=[[0, 0, 0]], wxyz=[[1, 0, 0, 0]], origin=True)])
    projects = []
    dragon = None
    for name, block, entries, movements in cache_blocks(lines):
        requests = []
        for curve in movements.values():
            duration = curve["duration"]
            pack(curve)
            for time in (f32(.37 * duration), duration):
                result = native.movement.step([[0, time, 1, 1, 0]], 1/30, 100)
                assert result[0]
                requests.append([time, *result[1:]])
        slots = [slot for _, slot in entries]
        projects.append(dict(name=name, dense=remap(native, slots, list(movements)), requests=requests))
        if name == "DragonProject.txt":
            dragon = block, movements
    assert dragon and len(projects) == 49 and sum(len(p["dense"]) for p in projects) == 10597
    return projects, *dragon


def trial(native, duration, samples, clip, curve, dt, enabled):
    fixture = Tracks(native, [IDENTITY])
    fixture.clock(duration, 0, 1, 0, [], samples)
    node, anim = 0x138000, 0x138600
    fixture.graph([node])
    fixture.put(node + 0x50, "Qff", 0, *clip["crop"])  # omit event delivery
    fixture.put(node + 0x73, "B", clip["flags"])
    fixture.put(anim, "Q8xI", native.base + 0x1a0bb88, 5)
    if not enabled:
        fixture.put(anim + 0x20, "Q", 0)
    native.call(0xaeb420, node)
    # One synthetic name key and one dense slot. Keep the entire visitor
    # entry intact; only the project's association changes between runs.
    stationary = dict(curve, xyz=[[0, 0, 0]] * len(curve["xyz"]),
                      wxyz=[[1, 0, 0, 0]] * len(curve["wxyz"]))
    native.movement.load([curve, stationary])
    fixture.put(BUCKETS, "Q", 0)
    rows = []
    for _ in range(math.ceil((duration - sum(clip["crop"])) / dt) + 2):
        native.call(0xae8210, node, CONTEXT, xmm2=dt)
        delta = struct.unpack("<3f4x4f", native.u.mem_read(node + 0xb0, 32))
        assert fixture.visit(node, 0) == 1
        entry = OUTPUT + 0x100
        key, rate, pose, weight, time, mirror = struct.unpack("<QffffB", native.u.mem_read(entry, 25))
        assert (key, rate, pose, weight, mirror) == (0, 1, 1, 1, 0)
        def request(index):
            fixture.put(CLIPS + 4, "h", index)
            return native.movement.consume(entry, 1, dt, 100)
        cached = request(0)
        assert cached[0] == 1
        assert request(1) == [1, 0, 0, 0, 0, 0, 0]
        assert request(-1) == [0, 0, 0, 0, 0, 0, 0]
        if not enabled:
            assert delta == (0, 0, 0, 0, 0, 0, 1)
        rows.append((time, cached[1:], delta))
    return rows


def stock(native, path):
    report = audit([path])
    if report["errors"] or report["counts"]["animations"] != 6126 or len(report["references"]) != 13:
        raise ValueError("Expected the audited Skyrim SE animation packfiles")
    cases = []
    dt = f32(1/30)
    with path.open("rb") as f:
        index = dict(members(f))
        cache = payload(f, *index["meshes/animationdatasinglefile.txt"])
        lines = cache.decode("ascii").splitlines()
        projects, block, movements = parse_cache(native, lines)
        for ref in report["references"]:
            data = payload(f, *index[ref["file"]])
            base, objects, links = inspect(data)
            src, = [k for k, v in objects.items() if v == "hkaSplineCompressedAnimation"]
            dst = links[src + 32]
            duration, samples = reference_samples(data, base, dst, links)
            assert struct.unpack_from("<If", data, base + src + 16) == (5, duration)
            assert struct.unpack_from("<8f", data, base + dst + 16) == (0, 0, 1, 0, 0, 1, 0, 0)
            for clip in ref["directClips"]:
                assert clip["mode"] == 0 and clip["flags"] in (0, 1)
                slot = int(block[block.index(clip["clip"]) + 1])
                curve = movements[slot]
                args = (native, duration, samples, clip, curve, dt)
                rows = trial(*args, True)
                without = trial(*args, False)
                assert [r[:2] for r in rows] == [r[:2] for r in without]
                assert any(any(r[1]) for r in rows) and any(any(r[2][:3]) for r in rows)
                cases.append(dict(clip=clip["clip"], slot=slot, rows=rows, duration=duration,
                                  flags=clip["flags"], crop=clip["crop"], reference=samples))
    assert len(cases) == 15
    print(f"Dragon: {len(cases)} generators, {sum(len(c['rows']) for c in cases)} steps. "
          "Removing embedded motion: identical requests. Zero cache: zero. Missing slot: unavailable.", flush=True)
    return dict(cache=lines, projects=projects, dt=dt, cases=cases)
