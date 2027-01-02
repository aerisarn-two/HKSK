"""Replay NIF float/point streams and controller visits through Skyrim's NiAnimation routines."""
import argparse
from collections import Counter
from contextlib import ExitStack
import json
import math
from pathlib import Path
import struct
import sys

from unicorn import UC_HOOK_CODE, UC_PROT_EXEC, UC_PROT_READ, x86_const as x
from native_check import Native, PE, bits
from native_movement import f32
from native_nif_targets import map_targets, target_visits
from native_nif_shader import map_shaders, shader_visits
from native_nif_visits import prepare
from native_nif_transform import map_transforms, transform_visits
from native_particles import begin_budget, lighting_queue, map_life, map_particles, publish_wind, seed_scene


def controller_ids(native):
    """Resolve named NiInterpController inputs using the game's slot tables."""
    u, put, base = native.u, native.movement.put, native.base
    controller, text, stub = 0x1851000, 0x1851200, 0x1851300
    u.mem_write(stub, b"\xc3")
    put(base+0x17c91e8, "Q", stub)

    def compare(uc, address, size, unused):
        a, b = (bytes(uc.mem_read(uc.reg_read(reg), 32)).split(b"\0", 1)[0].lower()
                for reg in (x.UC_X86_REG_RCX, x.UC_X86_REG_RDX))
        uc.reg_write(x.UC_X86_REG_EAX, int(a != b))

    u.hook_add(UC_HOOK_CODE, compare, begin=stub, end=stub)
    for lookup, get, fields, names in (
            (0xffd7f0, 0xffd880, range(0x108, 0x150, 8),
             ("Generation", "Mutation", "Subdivision", "NumBranches", "NumBranchesVar",
              "Length", "LengthVar", "Width", "ArcOffset")),
            (0xf9b7a0, 0xf9b800, (0x48, 0x60), ("BirthRate", "EmitterActive")),
            (0xf62fe0, 0xf63010, (0x48,), ("",))):
        for i, field in enumerate(fields):
            put(controller+field, "Q", text+i+1)
        for i, name in enumerate(names):
            for value in (name, name.lower()):
                u.mem_write(text, value.encode()+b"\0")
                native.call(lookup, controller, text)
                index = u.reg_read(x.UC_X86_REG_AX)
                if lookup == 0xffd7f0 and value != name:
                    assert index == 0xffff
                    continue
                assert index == i
                native.call(get, controller, index)
                assert u.reg_read(x.UC_X86_REG_RAX) == text+i+1


def fixture(exe, writes=False, shaders=False, allocator=None):
    pe, native = PE(exe), Native(exe)
    u, base, put = native.u, native.base, native.movement.put
    if writes:
        map_targets(native, pe)
    if shaders:
        map_shaders(native, pe)
    for name, table, slot, method in (("NiControllerManager", 0x1a51d70, 39, 0xf4fe10),
                                      ("NiPosData", 0x1a54250, 24, 0xf714c0),
                                      ("NiPoint3Interpolator", 0x1a5aa88, 39, 0xf84cf0),
                                      ("NiBlendPoint3Interpolator", 0x1a568a0, 39, 0xf73dc0),
                                      ("NiBoolData", 0x1a56de8, 24, 0xf74e40),
                                      ("NiBoolInterpolator", 0x1a56fe0, 42, 0xf75b20),
                                      ("NiBoolTimelineInterpolator", 0x1a57288, 42, 0xf76330),
                                      ("NiBlendBoolInterpolator", 0x1a563d0, 42, 0xf72c00),
                                      ("NiFloatData", 0x181fa18, 24, 0xf60960),
                                      ("NiFloatInterpolator", 0x1a53598, 41, 0xf616a0)):
        assert base+table in pe.rtti_vftables(name) and pe.qword(base+table+8*slot) == base+method
    for page in (0xe6000, 0xe7000, 0x2a8000, 0xedc000, 0xf4f000, 0x1a51000, 0xf60000, 0xf6e000,
                 0xf6f000, 0xf71000, 0xf73000, 0xf84000, 0xf95000, 0x1a5a000,
                 0xf74000, 0xf76000, 0xf8f000, 0xf91000,
                 0xffd000, 0xf9b000, 0xf62000, 0xf63000, 0xeac000, 0x1a71000, 0x1a5e000,
                 0xf8d000, 0xf8e000, 0xf90000, 0xf92000, 0xf93000, 0xf94000, 0xf98000):
        u.mem_map(base+page, 4096, UC_PROT_READ | UC_PROT_EXEC)
        off = pe.va2off(base+page)
        u.mem_write(base+page, pe.d[off:off+4096])
    u.mem_map(base+0x331d000, 0x3000)
    u.mem_map(base+0x369a000, 4096)
    put(base+0x369ac98, "I", 2)
    native.call(0xe6d80)
    assert u.mem_read(base+0x331e158, 8) == struct.pack("<Q", base+0xf920c0)
    for ctor, mode, method in ((0xe6be0, 1, 0xf912d0), (0xe67e0, 2, 0xf8ef40),
                               (0xe7220, 3, 0xf953c0), (0xe6fc0, 5, 0xf934a0)):
        native.call(ctor)
        assert u.mem_read(base+0x331e070+mode*8, 8) == struct.pack("<Q", base+method)
    for ctor, mode, method in ((0xe6b20, 1, 0xf90ca0), (0xe6720, 2, 0xf8e240),
                               (0xe7160, 3, 0xf94550), (0xe6f00, 5, 0xf92dc0)):
        native.call(ctor)
        assert u.mem_read(base+0x331e040+mode*8, 8) == struct.pack("<Q", base+method)

    arena = 0x1850000
    u.mem_map(arena, 0x30000)
    controller_ids(native)
    stream, reader, stub, source, heap = (arena+i for i in (0, 0x400, 0x500, 0x10000, 0x20000))
    put(stream+0x298, "Q", reader)
    put(reader+16, "Q", stub)
    # NiBinaryStream::Read receives 1 or 4 in r8d. The game advances +8.
    u.mem_write(stub, bytes.fromhex("4c8b4918 8b4108 4183f801 7408 418b0401 8902 eb06 418a0401 8802 4489c0 c3"))
    put(reader+24, "Q", source)
    u.mem_write(stub+32, b"\xff\xe0")  # indirect constructor dispatch
    put(base+0x17c93f8, "Q", stub+32)
    u.mem_map(base+0xcde000, 4096)
    u.mem_write(base+0xcde250, b"\xc3")

    def allocate(uc, address, size, unused):
        length = uc.reg_read(x.UC_X86_REG_RDX)
        assert 0 < length <= 0x10000
        target = allocator if allocator is not None else heap
        uc.reg_write(x.UC_X86_REG_RAX, target(length) if callable(target) else target)

    u.hook_add(UC_HOOK_CODE, allocate, begin=base+0xcde250, end=base+0xcde250)

    transform_loader = None

    def load(row, node, data, storage):
        nonlocal heap, transform_loader
        heap = storage
        if "words" in row or "positions" in row:
            if transform_loader is None:
                transform_loader = map_transforms(native, pe)
            return transform_loader(row, node, data, storage)
        put(reader+24, "Q", source)
        mode, keys = row["mode"], row["keys"]
        boolean = mode in ("Step", "Timeline")
        point = isinstance(row["pose"], list)
        if boolean:
            raw = struct.pack("<II", len(keys), 5) + b"".join(
                struct.pack("<fB", k["time"], k["value"]) for k in keys) if keys else bytes(4)
        else:
            assert mode in (0, 1, 2, 3, 5) and bool(mode) == bool(keys)
            words = [len(keys), mode] + [v for k in keys for v in k] if keys else [0]
            raw = struct.pack(f"<{len(words)}i", *words)
        stride = 8 if boolean else 76 if point else 28
        assert len(raw) <= 0x10000 and 8+stride*len(keys) <= 0x10000
        u.mem_write(source, raw)
        put(reader+8, "I", 0)
        put(data, "Q32x", base+(0x1a56de8 if boolean else 0x1a54250 if point else 0x181fa18))
        native.call(0xf74e40 if boolean else 0xf714c0 if point else 0xf60960, data, stream, limit=500000)
        assert struct.unpack("<I", u.mem_read(reader+8, 4))[0] == len(raw)
        assert struct.unpack("<I", u.mem_read(data+16, 4))[0] == len(keys)
        if point:
            put(node, "QI4xI4x3i4xQI", base+0x1a5aa88, 1, 0xff7fffff, *row["pose"], data if keys else 0, 0)
        elif boolean:
            table = 0x1a57288 if mode == "Timeline" else 0x1a56fe0
            put(node, "QI4xI4xB7xQ16x", base+table, 1, 0xff7fffff,
                2 if row["pose"] is None else row["pose"], data if keys else 0)
        else:
            put(node, "QI4xI4xi4xQI", base+0x1a53598, 1, 0xff7fffff, row["pose"], data if keys else 0, 0)
    return native, load


def run(exe, rows):
    native, load = fixture(exe)
    u, put = native.u, native.movement.put
    data, node, output, heap = 0x1850600, 0x1850700, 0x1850800, 0x1870000
    counts, modes, paths = Counter(), Counter(), set()
    for line in rows:
        row = json.loads(line)
        mode = row["mode"]
        point = isinstance(row["pose"], list)
        control = row["path"] == "<control>"
        if not control:
            paths.add(row["path"])
            modes[mode] += 1
            counts["keys"] += len(row["keys"])
        counts["controls" if control else "curves"] += 1
        load(row, node, data, heap)
        for sample in row["samples"]:
            time, = struct.unpack("<f", struct.pack("<i", sample["time"]))
            put(output, "I", 0xdeadbeef)
            native.call(0xf84cf0 if point else 0xf616a0, node, r9=output, xmm1=time)
            valid = bool(u.reg_read(x.UC_X86_REG_AL))
            if point:
                last, *value, index = struct.unpack("<i4x3i12xI", u.mem_read(node+16, 36))
            else:
                last, value, index = struct.unpack("<i4xi12xI", u.mem_read(node+16, 28))
            got = valid, last, value, index
            expected = tuple(sample[k] for k in ("valid", "last", "value", "index"))
            assert got == expected, (row["path"], row["block"], mode, time, got, expected)
            if valid:
                expected_bytes = struct.pack("<3i", *value) if point else struct.pack("<i", value)
                assert u.mem_read(output, len(expected_bytes)) == expected_bytes
            counts["controlSamples" if control else "samples"] += 1
            if not valid and not control:
                counts["unset"] += 1
    assert paths and counts["controls"] == 5
    print(json.dumps(dict(scenes=len(paths), counts=counts, modes=modes)))


def replay(native, load, traversal, report, cleanup):
    """Supply the open/sample/stop stream; visit real blend slots after each frame."""
    targets = report.get("boolTargets", [])
    scalars = report.get("scalarTargets", [])
    emitters = report.get("emitters", [])
    shaders = report.get("shaderTargets", [])
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1900000
    u.mem_map(arena, 0x1000000)
    cleanup.callback(u.mem_unmap, arena, 0x1000000)
    manager, output, mod = arena, arena+256, arena+272
    put(base+0x17c8e58, "Q", mod)
    put(mod, "B", 0xc3)

    def modulo(uc, address, size, unused):
        a, b = (struct.unpack("<f", struct.pack("<I", uc.reg_read(reg) & 0xffffffff))[0]
                for reg in (x.UC_X86_REG_XMM0, x.UC_X86_REG_XMM1))
        uc.reg_write(x.UC_X86_REG_XMM0, bits(math.fmod(a, b)))
    cleanup.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, modulo, begin=mod, end=mod))
    ptr = arena+4096

    def alloc(size):
        nonlocal ptr
        start = ptr
        ptr += (size+15) & ~15
        assert ptr <= arena+0x1000000
        return start

    controllers = report["sceneSource"]["controllers"]
    bools = report.get("boolStreams", [])
    boolean_targets = {row["blend"] for row in bools}
    points = report.get("pointStreams", [])
    transforms = report.get("transformSource")
    transform_slots = Counter(s["sequence"] for s in transforms["streams"]) if transforms else {}
    sequences = {}
    point_targets = {row["blend"] for row in points}
    streams = report["floatStreams"] + bools + points
    put(manager+96, "QII", alloc(8*len(controllers)), len(controllers), 0)
    blends, sources, names = {}, {}, {}
    for entry in controllers:
        data, c = entry["data"], alloc(256)
        names[entry["name"].upper()] = c
        put(c, "Q", base+0x1a525c8)
        put(c+64, "Ifff", 0 if data["loop"] else 2, data["frequency"], data["start"], data["end"])
        put(c+96, "Q", manager)
        put(c+120, "I", 0xff7fffff)
        attached = [s for s in streams if s["sequence"] == entry["block"]]
        extra = transform_slots.get(entry["block"], 0)
        blocks = alloc(32*(len(attached)+extra))
        sequences[entry["block"]] = c, blocks+32*len(attached), len(attached)
        put(c+24, "I4xQ", len(attached), blocks)
        for i, row in enumerate(attached):
            block, target = row["block"], row["blend"]
            if block not in sources:
                sources[block] = alloc(64)
                stride = 76 if target in point_targets else 28
                load(row, sources[block], alloc(64), alloc(8+stride*len(row["keys"])))
            if target not in blends:
                blend = blends[target] = alloc(96)
                capacity = max(2, sum(s["blend"] == target for s in streams))
                assert capacity < 256
                table = 0x1a568a0 if target in point_targets else 0x1a563d0 if target in boolean_targets else 0x1a54e08
                put(blend, "Q", base+table)
                put(blend+24, "6B2xQ", 1, capacity, 0, 255, 128, 128, alloc(32*capacity))
                put(blend+52, "4I", *([0xff7fffff]*4))
            put(blocks+32*i, "Q8xQBB", sources[block], blends[target], 255, row["priority"])

    counts = Counter()
    context, bind = traversal
    objects = {}
    if any((v.get("simulation") or {}).get(k) for v in report.get("volumeSource") or []
           for k in ("atlas", "inheritance")):
        seed_scene(native, report["sceneSeed"], alloc(16))
        def draw(uc, address, size, unused):
            counts["sceneDraws"] += 1
        pc = base+0xce44e0
        cleanup.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, draw, begin=pc, end=pc))
        expected_draws = max((v["simulation"]["sceneDraws"] for step in report["updateTrace"]
                              for v in step["visits"] if (v.get("simulation") or {}).get("sceneDraws") is not None),
                             default=0)
    else:
        expected_draws = 0
    target_nodes, visit, scalar_visit, emit = target_visits(native, alloc, blends, targets, cleanup, context,
                                                           objects, scalars, emitters, sources, report.get("volumeSource"),
                                                           report.get("updateSource"))
    shader_nodes, shade = shader_visits(native, alloc, blends, shaders, cleanup) if shaders else ({}, None)
    hierarchy = report.get("hierarchy")
    timed = report.get("managerTrace")
    live = target_nodes | shader_nodes
    if scalar_visit:
        assert hierarchy and len(report["scalarTrace"]) == len(report["trace"])
    if emit:
        assert timed and len(report["emitterTrace"]) == len(report["trace"])
    local = None
    if transforms:
        assert hierarchy and len(report["transformTrace"]) == len(report["trace"])
        nodes, local = transform_visits(native, alloc, load, sequences, transforms, hierarchy, objects, cleanup, counts)
        live.update(nodes)
    visits = []
    if timed:
        assert hierarchy and len(timed) == len(report["trace"])
        live[report["sceneSource"]["manager"]] = manager
        put(manager, "Q8xH", base+0x1a51d70, timed[0]["flags"])

        def returned(uc, address, size, unused):
            c = uc.reg_read(x.UC_X86_REG_RBX)
            active = any(uc.mem_read(c+104, 4))
            clock = bytes(uc.mem_read(c+80, 12)) + bytes(uc.mem_read(c+48, 4))
            visits.append((c, active, clock))
            if not active:
                counts["removed"] += 1
                if uc.reg_read(x.UC_X86_REG_EDI)+1 < struct.unpack("<I", uc.mem_read(manager+108, 4))[0]:
                    counts["tailSwaps"] += 1
        cleanup.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, returned, begin=base+0xf4fe68, end=base+0xf4fe68))
    worlds = report.get("worldSource")
    bounds = report.get("boundSource")
    if bounds is not None:
        assert worlds and len(report["boundTrace"]) == len(report["trace"])
        skinned = {b["id"]: len(b["skin"]["bones"]) for b in bounds if b.get("skin")}
    if worlds:
        assert hierarchy and len(report["worldTrace"]) == len(report["trace"])
    if hierarchy:
        assert len(report["sceneTrace"]) == len(report["trace"])
        update = bind(hierarchy, live, objects, worlds, bounds, alloc)
    lights = lighting_queue(native, alloc, cleanup, report, objects, counts) if report.get("lightingTrace") else None
    if shade:
        assert len(report["shaderTrace"]) == len(report["trace"])
    if visit:
        assert len(report["targetTrace"]) == len(report["trace"])
    def targets_at(frame):
        checks = []
        if report.get("budgetTrace"):
            begin_budget(native, report["budgetTrace"][frame], counts)
        if report.get("windTrace"):
            publish_wind(native, report["windTrace"][frame], counts)
        order = report["sceneTrace"][frame]["calls"] if hierarchy else shader_nodes
        if visit:
            assert report["targetTrace"][frame]["frame"] == frame
            checks.append(visit(report["targetTrace"][frame], counts))
        if scalar_visit:
            assert report["scalarTrace"][frame]["frame"] == frame
            checks.append(scalar_visit(report["scalarTrace"][frame], counts))
        if emit:
            assert report["emitterTrace"][frame]["frame"] == frame
            tick = report["updateTrace"][frame] if report.get("updateSource") else None
            checks.append(emit(report["emitterTrace"][frame], counts, tick))
        if shade:
            assert report["shaderTrace"][frame]["frame"] == frame
            checks.append(shade(report["shaderTrace"][frame], counts, order))
        if local:
            checks.append(local(report["transformTrace"][frame], order))
        if hierarchy:
            scene = report["sceneTrace"][frame]
            assert scene["frame"] == frame
            visits.clear()
            world = report["worldTrace"][frame] if worlds else None
            bound = report["boundTrace"][frame] if bounds is not None else None
            entries, dispatched = update(scene, checks, timed[frame]["time"] if timed else None, world, bound)
            if lights:
                lights(frame)
            if report.get("budgetTrace"):
                assert u.mem_read(base+0x331d858, 4) == struct.pack("<I", report["budgetTrace"][frame]["after"]), frame
            if bound:
                assert bound["frame"] == frame
                counts["bounds"] += len(bound["visits"])
                for v in bound["visits"]:
                    counts["nonemptyBounds"] += v["sphere"][3] != 0
                    if v["id"] in skinned:
                        counts["skinBounds"] += 1
                        counts["boneSlots"] += skinned[v["id"]]
            if world:
                assert world["frame"] == frame
                counts["worlds"] += len(world["visits"])
                counts["distinctHistory"] += sum(v["current"] != v["previous"] for v in world["visits"])
            counts["entries"] += len(entries)
            counts["controllerCalls"] += len(dispatched)
            counts["inheritedCull"] += len(scene["culled"])
            if timed:
                tick = timed[frame]
                assert tick["frame"] == frame and tick["flags"] == timed[0]["flags"]
                expected = [(names[v["name"].upper()], v["active"], struct.pack("<4f",
                             *(v["clock"][k] for k in ("time", "accumulated", "local", "weight"))))
                            for v in tick["visits"]]
                assert visits == expected, (frame, visits, expected)
                counts["managerVisits"] += len(visits)
                counts["managerPasses"] += 1
        else:
            if visit:
                assert list(target_nodes) == [r["controller"] for r in report["targetTrace"][frame]["writes"]]
            for check in checks:
                put(context, "fI", frame, 0)
                for c, method in check:
                    native.call(method, c, context)

    for step, expected in zip(report["trace"], report["blendTrace"], strict=True):
        frame = step["frame"]
        assert frame == expected["frame"] == counts["frames"]
        counts["frames"] += 1
        for call in step["calls"]:
            op = call["operation"]
            if op == "Missing":
                assert call["sequence"].upper() not in names
                counts[op] += 1
                continue
            c = names[call["sequence"].upper()]
            if op == "Open":
                put(native.stack+40, "f4xQB", 0, 0, 0)
                native.call(0xf57d50, c, 0, 1, xmm3=1, limit=500000)
                put(c+108, "f", -call["time"])
            elif op == "Sample":
                put(c+48, "f", call["weight"])
                native.call(0xf573e0, c, r8=1, xmm1=call["time"], limit=500000)
                clock = struct.unpack("<3f", u.mem_read(c+80, 12))
                assert clock == tuple(f32(call["clock"][k]) for k in ("time", "accumulated", "local"))
            else:
                assert op == "Stop"
                native.call(0xf57ed0, c, limit=500000)
            counts[op] += 1
        # A supplied scene clock drives a real manager at the head of
        # the root chain. Read diagnostic blend results after that pass.
        if timed:
            targets_at(frame)
        seen = {key: u.mem_read(b+26, 1)[0] for key, b in blends.items()}
        assert {k: v for k, v in seen.items() if v} == {v["block"]: v["inputs"] for v in expected["values"]}
        for item in expected["values"]:
            boolean = item["block"] in boolean_targets
            point = item["block"] in point_targets
            if "dominant" in item:
                # F9AAF0 consumes the winning interpolator directly. Do
                # not advance its key cursor just to report a blend.
                blend = blends[item["block"]]
                native.call(0xf5c720, blend)
                native.call(0xf5c9a0, blend)
                index = u.reg_read(x.UC_X86_REG_AL)
                if index == 255:
                    assert item["dominant"] is None and item["time"] is None
                else:
                    array, = struct.unpack("<Q", u.mem_read(blend+32, 8))
                    slot = array+index*32
                    single = item["inputs"] == 1
                    assert u.mem_read(blend+40 if single else slot, 8) == struct.pack("<Q", sources[item["dominant"]])
                    assert u.mem_read(blend+52 if single else slot+24, 4) == struct.pack("<f", item["time"])
                counts["dominant"] += 1
                counts["multiDominant"] += item["inputs"] > 1
                continue
            native.call(0xf73dc0 if point else 0xf72c00 if boolean else 0xf68a10, blends[item["block"]], r9=output, xmm1=frame)
            valid = bool(u.reg_read(x.UC_X86_REG_AL))
            assert valid == (item["value"] is not None), (frame, item, valid)
            if valid:
                result = struct.pack("<3f", *item["value"]) if point else struct.pack("<B" if boolean else "<f", item["value"])
                assert u.mem_read(output, len(result)) == result, (frame, item)
            if point:
                counts["points"] += 1
                counts["multiPoint"] += item["inputs"] > 1
            if boolean:
                counts["bools"] += 1
                counts["true" if item["value"] else "false" if valid else "unset"] += 1
            counts["blends"] += 1
            counts["multiple"] += item["inputs"] > 1
        if not timed:
            targets_at(frame)
    assert counts["frames"]
    assert counts["sceneDraws"] == expected_draws
    return counts


def compare_controllers(exe, rows):
    native, load = fixture(exe, True, True)
    pe = PE(exe)
    traversal = prepare(native, pe)
    particles = False
    counts, excluded = Counter(), {}
    seen = set()
    for line in rows:
        row = json.loads(line)
        path, report = row["path"], row["report"]
        assert path not in seen
        seen.add(path)
        if row["error"]:
            assert report is None
            excluded[path] = row["error"]
            continue
        try:
            if report.get("volumeSource") and not particles:
                map_particles(native, pe)
                map_life(native, pe)
                particles = True
            with ExitStack() as cleanup:
                scene = replay(native, load, traversal, report, cleanup)
        except Exception as exc:
            raise RuntimeError(path) from exc
        counts.update(scene)
        counts["scenes"] += 1
        counts["withBlends"] += bool(scene["blends"])
    assert counts["scenes"] and counts["blends"]
    print(json.dumps(dict(comparisons=counts, excluded=excluded)))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--replay", action="store_true", help="read a --play-nif report with controller blending enabled")
    mode.add_argument("--controllers", action="store_true", help="read --sample-nif-controllers JSON Lines")
    if not __debug__:
        raise RuntimeError("Run without -O: comparison assertions are required.")
    args = parser.parse_args()
    if args.controllers:
        compare_controllers(args.exe, sys.stdin)
    elif args.replay:
        native, load = fixture(args.exe, True, True)
        with ExitStack() as cleanup:
            pe = PE(args.exe)
            traversal = prepare(native, pe)
            report = json.load(sys.stdin)
            if report.get("volumeSource"):
                map_particles(native, pe)
                map_life(native, pe)
            print(json.dumps(replay(native, load, traversal, report, cleanup)))
    else:
        run(args.exe, sys.stdin)
