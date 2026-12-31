"""AE 58510 selector with two cloned pose matchers and real temporary clip graphs."""
import random
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_blender import bind_reals
from native_mapper import candidate_groups, sample
from native_tracks import CHARACTER, CONTEXT, IDENTITY, NODE, OUTPUT
from native_tree import selector_binding, selector_node


def handoff(tracks, graph, root, sm, table, state, bones, alarm, source_count, target_count):
    """Two wrappers, one child pointer. Switch drive and start a timer
    on 70. Its alarm (13) enters get-up through a cut, also playable externally."""
    native, put = tracks.native, tracks.put
    a = root+9216
    first, second, group, free, matching, inner, idle, powered, timer, getup = [
        a+256*i for i in range(10)]
    for node, tag in ((first, 0x19de798), (second, 0x19de798), (group, 0x19e0e00),
                      (free, 0x19e0040), (matching, 0x19e0040), (inner, 0x19e0e00),
                      (idle, 0x19e17e8), (powered, 0x19e17e8), (timer, 0x19e1ef0), (getup, 0x19e0830)):
        put(node, "Q", native.base+tag)
        put(node+40, "B", 1)
        put(node+66, "B5xB", 2, 1)
        if node not in (first, second, timer, getup):
            put(node+48, "Q", 1)
        native.call(0xace570, graph, node)
    put(first+72, "QQ", group, root)
    put(second+72, "QQ", getup, root)
    for node, x, y in ((group, free, matching), (inner, powered, timer)):
        put(node+80, "QIIQQ", node+96, 2, 2, x, y)
    put(free+80, "QiiB", idle, -1, 70, 1)
    put(matching+80, "QiiB", inner, 70, -1, 0)
    for node, force, mode in ((idle, 0, 4), (powered, 200, 2)):
        put(node+80, "5f", force, .8, 1, 2, 1)
        put(node+120, "3hb", *bones, mode)
    put(timer+80, "f4xi", alarm, 13)
    put(getup+80, "6f3h", 0, 0, 1, 0, 1, .25, *bones)
    put(sm+152, "II", 2, 2)
    put(table+8, "I", 2)
    put(table+48, "QQ", 1, 1)
    put(table+200, "Q", state+128)
    put(state+80, "QQ", a+2560, first)
    put(state+128+88, "Q", second)
    put(state+128+104, "ifB", 1, 1, 1)
    put(a+2576, "QII", a+2592, 1, 1)
    put(a+2592, "ii8xii", -1, -1, -1, -1)
    put(a+2640, "iiiihh", 13, 1, -1, -1, 0, 256)
    put(CHARACTER+96, "Q", a+2816)
    put(a+2832, "4f", 0, 0, 1, 0)
    job = a+3072
    put(job+16, "Q", job+128)
    put(job+192, "QQQ", graph, CONTEXT, job+256)
    put(native.stack+40, "3Q", 0, 21, 0)
    native.call(0xad8310, job+256, source_count, target_count, 0)
    return job, timer, getup


def mask_registries(native, reg):
    """Supply the CRT-initialized bone weight and blender descriptor classes."""
    u, put, base = native.u, native.movement.put, native.base
    def registry(ptr, obj, cls):
        put(base+ptr, "Q", obj)
        put(obj, "Q", obj)
        put(obj+32, "QQ", obj+64, obj+80)
        u.mem_write(obj+64, b"\x48\xb8"+struct.pack("<Q", base+cls)+b"\xc3")
        u.mem_write(obj+80, b"\x48\x89\xc8\xc3")
    registry(0x3270910, reg, 0x325bf70)
    registry(0x3260f70, reg+128, 0x325cd10)


def face_groups(native, arena, graph, clips, groups, weights):
    """Wolf layout: four descriptor pairs, one shared second clip. The
    two registry lookups return the CRT-initialized PE classes; path lookup,
    property remapping, variant lookup and pointer copies run in Skyrim."""
    put, base = native.movement.put, native.base
    candidate_groups(native, arena, [clips[i] for i in (0, 1, 2, 1, 3, 1, 4, 1)], groups)
    a = arena+0x1a000
    mask = a+1280
    mask_registries(native, a+1024)
    n = len(weights)
    assert 0 < n <= 50
    put(mask+48, f"QII{n}f", mask+64, n, n, *weights)
    # Local slot 0 -> character word 15 -> variant 1, with unrelated slot 0.
    put(arena+512+128, "Q", a)
    put(a+16, "QII", a+64, 16, 16)
    put(a+48, "QII", a+160, 2, 2)
    put(a+64+15*4, "i", 1)
    put(a+168, "Q", mask)
    put(graph+0x630, "QII", a+256, 1, 1)
    put(a+260, "B", 5)
    put(graph+0xd0, "Q", a+320)
    put(a+336, "QIIi", a+352, 1, 1, 15)
    for i in range(4):
        node = arena+0x4000*(i+1)+0x3010
        desc, bindings = node+512, node+1024
        put(desc+16, "Q", bindings)
        put(bindings+16, "QIIi", bindings+64, 1, 1, -1)
        put(bindings+64, "Q", base+0x19d35c8)  # boneWeights
        put(bindings+64+28, "ibB", 0, -1, 1)
    return mask


def replay(native, poses, frames, mapper, bones, clip_cues, duration=1, owner=False, controls=None, alarm=None,
           starts=None, groups=None, face=None, crop=None, bindings=None, annotations=None):
    assert len(poses) == len(clip_cues) == 6 and len(bones) == 3 and bones[0] == 0
    def run(tracks, graph, root, rag, bones, clips, arena):
        u, put = native.u, native.movement.put

        def read(p, fmt):
            return struct.unpack("<"+fmt, u.mem_read(p, struct.calcsize("<"+fmt)))

        other = root+512
        selector_node(native, root, [NODE, other])
        put(root+0x42, "B", 2)
        native.call(0xace570, graph, root)
        words, _ = bind_reals(put, graph, [root], [[0x58]], root+1024)
        selector_binding(put, root+1024, 0, 3)
        u.mem_write(other, bytes(u.mem_read(NODE, 240)))
        if face:
            assert alarm is None
            registers = [native.base+p for p in (0x3270910, 0x3260f70)]
            saved = [read(p, "Q")[0] for p in registers]
            mask = face_groups(native, arena, graph, clips, groups, face)
            job = root+12288
            put(job+16, "Q", job+128)
            put(job+192, "QQQ", graph, CONTEXT, job+256)
            put(native.stack+40, "3Q", 0, 21, 0)
            native.call(0xad8310, job+256, len(mapper[0]), len(mapper[2]), 0)
            data, = read(job+256, "Q")
            fresh = bytes(u.mem_read(data, read(data, "I")[0]))
        elif groups:
            # Keep the new blenders outside both the selector and the matcher clones.
            candidate_groups(native, arena, clips, groups)
        for i, matcher in enumerate((NODE, other)):
            count = 2 if groups else 2+2*i
            put(matcher+40, "B", 1)
            put(matcher+96, "QII", arena+8192+16*i, count, count)
            put(matcher+176, "fff", 8 if i else 1, .2, .06 if i else .2)
            if bindings:
                # Both saved wolf matchers use the same timing and event IDs.
                put(matcher+176, "4fii", 1, .2, .2, 0, 66, 64)
            for j in range(count):
                desc, = read(arena+8192+16*i+8*j, "Q")
                put(desc, "Q", native.base+0x19de0e8)  # B01269 hkbBlenderGeneratorChild
                put(desc+40, "B", 1)
        for j in range(len(clips)):
            if bindings and j < len(bindings):
                put(0x13e100-384+64*j+16, "Q", bindings[j])
                if annotations:
                    from native_annotations import install
                    install(put, j, annotations[j])
            if j == 1 and crop:
                put(clips[j]+88, "ff", *crop)
            if controls:
                rate, world = controls[j]
                put(clips[j]+100, "f", rate)
                put(read(arena+8192+8*j, "Q")[0]+68, "f", world)
            put(0x13e500+128*j+20, "f", duration)
            array = 0x13e800+256*j
            triggers = clip_cues[j]
            assert len(triggers) <= 6
            put(array+24, "II", len(triggers), len(triggers))
            for k, (t, event, *relative) in enumerate(triggers):
                put(array+64+32*k, "f4xI", t, event)
                if relative:
                    put(array+64+32*k+24, "B", relative[0])
        queue = arena+12288
        if owner:
            # One active state, no notifications. Let AF10B0 activate the
            # selector and clone both matcher and clip nodes beneath it.
            sm, table, state = root+8208, root+8704, root+8960
            put(sm, "Q", native.base+0x19e37f0)
            put(sm+40, "B", 1)
            put(sm+72, "i", -1)
            put(sm+104, "7i", 0, -1, -1, -1, -1, -1, -1)
            put(sm+133, "B", 3)
            put(sm+144, "QII", table+192, 1, 1)
            put(sm+168, "Q", table)
            put(sm+252, "i", -1)
            put(table, "QII", table+32, 1, 7)
            u.mem_write(table+32, b"\xff"*128)
            put(table+32, "QQ", 0, 0)
            put(table+192, "Q", state)
            put(state+88, "Q", root)
            put(state+104, "ifB", 0, 1, 1)
            put(graph+128, "Q", sm)
            put(0x132050, "QQ", sm, sm)
            u.mem_write(graph+0x300, b"\xff"*128)
            put(graph+0x300+16*((sm >> 4) & 7), "QQ", sm, 0)
            native.call(0xace570, graph, sm)
            put(CONTEXT+24, "Q", queue)
            if alarm is not None:
                job, timer, getup = handoff(tracks, graph, root, sm, table, state, bones, alarm,
                                            len(mapper[0]), len(mapper[2]))
                data, = read(job+256, "Q")
                fresh = bytes(u.mem_read(data, read(data, "I")[0]))
                previous = None
        put(rag+16, "Q", root+3072)
        for j, index in enumerate(bones):
            body = root+4096+1024*j
            put(arena+3328+4*index, "i", j)
            put(root+3072+8*j, "Q", body)
            put(body+0x170, "16f", 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0)

        events, seeks, updates, rows = [], [], [], []
        def observe(u, addr, size, data):
            if data == "candidate":
                p = u.reg_read(x.UC_X86_REG_RDX)
                mapped.append([read(p+j*48, "12f") for j in range(len(mapper[2]))])
                return
            if data == "mask":
                node = u.reg_read(x.UC_X86_REG_RCX)
                if read(node, "Q")[0] == native.base+0x19de110:
                    current, = read(CHARACTER+88, "Q")
                    second, = read(read(node+96, "Q")[0]+8, "Q")
                    assert read(second+56, "Q")[0] == (mask if current == graph else 0)
                return
            if data == "event":
                events.append(read(u.reg_read(x.UC_X86_REG_R8), "i")[0])
                return
            node = u.reg_read(x.UC_X86_REG_RCX)
            clip, = read(node+112, "h")
            value = u.reg_read(x.UC_X86_REG_XMM1 if data == "seek" else x.UC_X86_REG_XMM2)
            (seeks if data == "seek" else updates).append((clip, value & 0xffffffff))

        hooks = []
        mapped = []
        if bindings:
            at = native.base+0xb0473b
            hooks.append(u.hook_add(UC_HOOK_CODE, observe, "candidate", begin=at, end=at))
        if face:
            at = native.base+0xb018b0
            hooks.append(u.hook_add(UC_HOOK_CODE, observe, "mask", begin=at, end=at))
        for rva, action in ((0xacfc70, "event"), (0xae8210, "update"), (0xae90a0, "seek")):
            at = native.base+rva
            hooks.append(u.hook_add(UC_HOOK_CODE, observe, action, begin=at, end=at))
        for i, (word, inputs, dt, points, velocity) in enumerate(frames):
            put(words, "i", word)
            for j, p in enumerate(points):
                put(root+4096+1024*j+0x1a0, "4f", *p, 0)
            put(root+4096+0x230, "4f", *velocity, 0)
            events.clear()
            updates.clear()
            seeks.clear()
            if not i:
                if owner:
                    native.call(0xaf2340, sm, CONTEXT)
                else:
                    native.call(0xadba30, root, CONTEXT)
                    native.call(0xb034e0, root, CONTEXT)
                native.call(0xb29f40, graph, CONTEXT, limit=1500000 if bindings else 500000)
                put(CONTEXT+8, "Q", 0)
            else:
                for event in inputs:
                    tail, count = read(queue+16, "II")
                    put(queue+64+24*(tail%128), "i20x", event)
                    put(queue+16, "II", tail%128+1, count+1)
                native.call(0xadae70, rdx=CONTEXT, r8=CHARACTER, xmm0=dt, limit=1500000 if bindings else 500000)
            records, count = read(read(graph+152, "Q")[0], "QI")
            if owner:
                count -= 1
                assert read(records+144*count+88, "Q") == (sm,)
                if alarm is not None:
                    count = next(j+1 for j in range(count) if read(records+144*j+88, "Q") == (root,))
            assert read(records+144*(count-1)+88, "Q") == (root,)
            clocks = []
            for j in range(count-2):
                clip, = read(records+144*j+88, "Q")
                if read(clip, "Q")[0] == native.base+0x19de110:
                    continue
                assert read(clip, "Q")[0] == native.base+0x19e3418
                clocks.append([*read(clip+112, "h"), *read(clip+240, "ff")])
            matcher, = read(records+144*(count-2)+88, "Q")
            assert matcher not in (NODE, other) and read(matcher, "Q")[0] == native.base+0x19de8b0
            children, length = read(matcher+96, "QI")
            weights = [read(read(children+8*j, "Q")[0]+64, "f")[0] for j in range(length)]
            put(CONTEXT+8, "Q", graph)
            def visit(pose, motion):
                entries = tracks.visit(sm if owner else root, .025, 0x134000, pose, motion)
                return [read(OUTPUT+264+32*k, "4f") for k in range(entries)]
            playing = visit(1, 1)
            parent = ((0, 0), (0, 1), (1, 0), (.1, .8), (.75, .125))[i%5]
            inherited = visit(*parent)
            put(CONTEXT+8, "Q", 0)
            rows.append([*read(root+89, "b"), *read(matcher+208, "B3xiiffB"), weights,
                         clocks, updates.copy(), seeks.copy(), events.copy(), playing])
            if face:
                u.mem_write(data, fresh)
                native.call(0xc41730, rdx=job, limit=500000)
                pose = data+read(data+52, "h")[0]
                rows[-1].append([read(pose+48*j, "12f" if bindings else "3f") for j in range(len(mapper[0]))])
            if alarm is not None and i:
                # The output is caller-owned. Never carry a stale track into
                # the next generation job after its writer has retired.
                u.mem_write(data, fresh)
                native.call(0xc41730, rdx=job, limit=500000)
                def track(index):
                    start, fraction = read(data+16*(index+1)+4, "h2xf")
                    return data+start if fraction else None
                drive, mode = track(6), track(7)
                current, = read(sm+128, "i")
                if previous is not None and current != previous[0] and rows[-2][0] == rows[-1][0]:
                    assert previous[1] == matcher
                previous = current, matcher
                rows[-1].append([*read(sm+128, "i"), *read(timer+104, "f"), *read(getup+112, "ffB"),
                                 read(drive, "f")[0] if drive else None, read(mode+6, "b")[0] if mode else None,
                                 read(track(0), "12f")])
            rows[-1].append([*parent, inherited])
        for hook in hooks:
            u.hook_del(hook)
        if face:
            for p, value in zip(registers, saved):
                put(p, "Q", value)
        return (mapped, rows) if bindings else rows
    return sample(native, *mapper, activation=(True, poses, bones), schedule=run, starts=starts)["activation"]


def vectors(native):
    rng = random.Random(59580)
    parents = [-1]*3
    mapper = (parents, [IDENTITY]*3, parents, [IDENTITY]*3, [0]*3,
              [(i, i, IDENTITY) for i in range(3)], [], 0)
    for k in range(24):
        candidates = [[[rng.randrange(-32, 33)/8 for _ in range(3)] for _ in range(3)] for _ in range(6)]
        poses = [[[*p, *IDENTITY[3:]] for p in points] for points in candidates]
        frames = []
        for i in range(52):
            selection = (int(13 <= i < 32 or i >= 45) + k) % 2
            idx = (i // 4) % 4 + 2 if selection else (i // 7) % 2
            events = {2: [13], 8: [11], 13: [13], 20: [13], 27: [11], 32: [11, 13],
                      34: [13], 39: [11], 45: [11], 47: [13]}
            frames.append([selection, events.get(i, []), 0 if i == 0 else (1/30, .0625, .125)[k%3],
                           candidates[idx], [.25 if i % 5 else .125, 0, 0]])
        cues = [(.025, 11 if k % 4 < 2 else 40), (.125, 50)]
        controls = [(.5+j/4, (j%3)*.5) if k >= 12 else (1, 1) for j in range(6)]
        for owner in (False, True):
            triggers = [[(t, e+j) for t, e in cues] for j in range(6)]
            rows = replay(native, poses, frames, mapper, [0, 1, 2], triggers, owner=owner, controls=controls)
            yield dict(frames=frames, rows=rows, candidates=candidates, cues=cues, owner=owner, controls=controls)
            if k % 2:
                starts = [.16666670143604279, 1, .125, .375, .9375, .99]
                rows = replay(native, poses, frames, mapper, [0, 1, 2], triggers, owner=owner, controls=controls, starts=starts)
                yield dict(frames=frames, rows=rows, candidates=candidates, cues=cues, owner=owner, controls=controls,
                           starts=starts)
                groups = [[], [1], [1, .5], [.25, 1]]
                rows = replay(native, poses, frames, mapper, [0, 1, 2], triggers, owner=owner, controls=controls,
                              starts=starts, groups=groups)
                yield dict(frames=frames, rows=rows, candidates=candidates, cues=cues, owner=owner, controls=controls,
                           starts=starts, groups=groups)
                face = ([0, .25, 1], [1, 0, .5], [0, 0, 0])[k%3]
                groups = [[1, 1], [1, 1], [1, .5], [.25, 1]]
                starts = [0, .16666670143604279, .125, .375, .75, .99]
                rows = replay(native, poses, frames, mapper, [0, 1, 2], triggers, owner=owner, controls=controls,
                              starts=starts, groups=groups, face=face)
                yield dict(frames=frames, rows=rows, candidates=candidates, cues=cues, owner=owner, controls=controls,
                           starts=starts, groups=groups, face=face)
                # The actual wolf offset is cropStart (+58), not startTime (+60).
                crop = ([.16666670143604279, 0], [.0625, .15], [.2, .4])[k%3]
                starts = [0, (0, .125, .0625)[k%3], *starts[2:]]
                rows = replay(native, poses, frames, mapper, [0, 1, 2], triggers, owner=owner, controls=controls,
                              starts=starts, groups=groups, face=face, crop=crop)
                yield dict(frames=frames, rows=rows, candidates=candidates, cues=cues, owner=owner, controls=controls,
                           starts=starts, groups=groups, face=face, crop=crop)
        # A cold replacement matcher loses the playing event on the cut.
        # Both event passes, changes of slot, moving targets and varied rates.
        alarm = (.5, .125, 0)[k%3]
        cues = [(.025, 40), (.125, 50)]
        triggers = [[(t, e+j) for t, e in cues] for j in range(6)]
        schedule = {3: [70], 6: [13] if k%4 == 0 else [], 29: [11], 37: [13]}
        frames = [[frame[0], schedule.get(i, []), *frame[2:]] for i, frame in enumerate(frames)]
        rows = replay(native, poses, frames, mapper, [0, 1, 2], triggers, owner=True, controls=controls, alarm=alarm)
        yield dict(frames=frames, rows=rows, candidates=candidates, cues=cues, owner=True, controls=controls, alarm=alarm)
