"""59575/59576/59577 with a prepared AE pose utility and synthetic rigid bodies."""
import itertools
import random
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_machine import QUEUE, STUB, graph_nodes
from native_tracks import CHARACTER, CONTEXT, IDENTITY, NODE, OUTPUT, Tracks


UTIL, POSE, RAG = 0x138000, 0x139000, 0x13a000
CHILDREN, STATES = UTIL+1024, UTIL+1152


def scenario(native, settings, up, candidates, frames, graph=False):
    t = Tracks(native, [IDENTITY])
    put = t.put
    t.graph([NODE])
    n = len(candidates)
    assert 1 <= n <= 6
    rot, speed, minimum, no_error, full_error, play, match, bones, pelvis = settings
    size = 1 + max(*bones, pelvis)
    assert 3 <= size <= 64

    def read(address, fmt):
        return struct.unpack("<"+fmt, native.u.mem_read(address, struct.calcsize("<"+fmt)))

    # B04498 takes the up vector from character setup. B0473B receives
    # already mapped model-space ragdoll bones, one set per child.
    put(UTIL+256, "4f", *up, 0)
    put(native.stack+40, "Q", UTIL+256)
    native.call(0xbf5460, UTIL, *bones)
    put(UTIL, "QII", UTIL+512, 0, n)
    for i, points in enumerate(candidates):
        for bone, point in zip(bones, points):
            put(POSE+48*bone, "12f", *point, *IDENTITY[3:])
        native.call(0xbf5550, UTIL, POSE)
        assert read(UTIL+8, "I") == (i+1,)
    keys = [read(UTIL+512+32*i, "4f") for i in range(n)]

    # Keep 64153, 58300 and the pelvis speed read live. Unrelated bones
    # use reference transforms. All three measured bones have real slots.
    put(CHARACTER+48, "Q", RAG+256)
    put(RAG+256+136, "Q", RAG)
    put(RAG+64, "Q", RAG+512)
    put(RAG+512+48, "I", size)
    put(RAG+512+56, "Q", POSE)
    put(RAG+512+24, "Q", RAG+640)
    put(RAG+640, f"{size}h", -1, *([0]*(size-1)))
    put(RAG+48, "Q", RAG+768)
    put(RAG+16, "Q", RAG+1024)
    ids = list(dict.fromkeys([*bones, *([pelvis] if pelvis >= 0 else [])]))
    for i in range(size):
        put(POSE+48*i, "12f", *IDENTITY)
        put(RAG+768+4*i, "i", ids.index(i) if i in ids else -1)
    bodies = [RAG+2048+1024*i for i in range(len(ids))]
    for i, body in enumerate(bodies):
        put(RAG+1024+8*i, "Q", body)
        put(body+0x170, "16f", 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0)
    put(NODE, "Q", native.base+0x19de8b0)
    put(NODE+0x58, "hh", -1, 0)
    put(NODE+0x60, "QIIQII", CHILDREN, n, n, STATES, 0, n)
    for i in range(n):
        put(CHILDREN+8*i, "Q", OUTPUT+128*i)
    put(NODE+160, "8fii4h", *rot, speed, minimum, no_error, full_error, play, match, *bones, pelvis)
    put(NODE+232, "Q", UTIL)
    clips = [0x13c010+0x210*i for i in range(n)]
    hooks, log = [], []
    if graph:
        put(STUB+32, "Q", native.machine_scratch)
        put(CHARACTER+0x80, "Q", QUEUE)
        put(QUEUE, "QI", QUEUE+64, 128)
        graph_nodes(native, 0x131000, [NODE], clips, [0]*n, False, [(1, 1, [])]*n, [], True)
        for j, clip in enumerate(clips):
            put(OUTPUT+128*j+48, "Q8xff", clip, 1, 1)

        def capture(u, addr, length, data):
            log.append((clips.index(u.reg_read(x.UC_X86_REG_RCX)), data,
                        u.reg_read(x.UC_X86_REG_XMM1 if data else x.UC_X86_REG_XMM2) & 0xffffffff))

        for j, rva in enumerate((0xae8210, 0xae90a0)):
            at = native.base+rva
            hooks.append(native.u.hook_add(UC_HOOK_CODE, capture, j, begin=at, end=at))
    rows = []
    for i, (events, dt, points, velocity) in enumerate(frames):
        put(CHARACTER+48, "Q", RAG+256 if points is not None else 0)
        for body, point in zip(bodies, points or []):
            put(body+0x1a0, "4f", *point, 0)
        if pelvis >= 0:
            put(bodies[ids.index(pelvis)]+0x230, "4f", *velocity, 100)
        log.clear()
        if not graph:
            for event in events:
                put(UTIL+128, "i", event)
                native.call(0xb048e0, NODE, CONTEXT, UTIL+128)
            native.call(0xb048a0 if i else 0xb04330, NODE, CONTEXT, xmm2=dt)
        elif not i:
            put(CONTEXT+8, "Q", 0x131000)
            native.call(0xb04330, NODE, CONTEXT)
            native.call(0xb29f40, 0x131000, CONTEXT)
            put(CONTEXT+8, "Q", 0)
        else:
            for event in events:
                tail, count = read(QUEUE+16, "II")
                put(QUEUE+64+24*(tail%128), "i20x", event)
                put(QUEUE+16, "II", tail%128+1, count+1)
            native.call(0xadae70, rdx=CONTEXT, r8=CHARACTER, xmm0=dt, limit=150000)
        rows.append([*read(NODE+208, "B3xiiffB"),
                     [read(OUTPUT+128*j+64, "f")[0] for j in range(n)],
                     list(native.u.mem_read(STATES, 2*n)[::2])])
        if graph:
            array, = read(0x131098, "Q")
            records, count = read(array, "QI")
            clocks = []
            for j in range(count-1):
                record = records+144*j
                clip, = read(record+0x58, "Q")
                clocks.append([clips.index(clip), *read(clip+0xf0, "ff"), *read(record+0x40, "ff")])
            rows[-1].extend([log.copy(), clocks])
    for hook in hooks:
        native.u.hook_del(hook)
    return dict(settings=settings, up=up, candidates=candidates, keys=keys, frames=frames, rows=rows)


def stock(archive):
    from reference_audit import inspect, members, payload
    with archive.open("rb") as stream:
        for path, entry in list(members(stream)):
            if not path.endswith(".hkx"):
                continue
            data = payload(stream, *entry)
            if b"hkbPoseMatchingGenerator" not in data:
                continue
            base, objects, links = inspect(data)
            for node, tag in objects.items():
                if tag == "hkbPoseMatchingGenerator":
                    a = struct.unpack_from("<8fii4hb", data, base+node+160)
                    assert not a[14] and node+16 not in links
                    assert struct.unpack_from("<hh", data, base+node+88) == (-1, 0)
                    yield [a[:4], *a[4:10], a[10:13], a[13]], struct.unpack_from("<i", data, base+node+104)[0]


def vectors(native, archive):
    rng = random.Random(64165)
    def point():
        return [rng.randrange(-80, 81)/8 for _ in range(3)]

    def run(settings, count, up, graph=False):
        candidates = [[point(), point(), point()] for _ in range(count)]
        play, match = settings[5:7]
        frames = []
        for i in range(36):
            points = candidates[min((i+4)//6, count-1)] if i < 20 else [point(), point(), point()]
            velocity = [0, 0, 0] if i in (0, 4, 5, 6, 7) else [.2, 0, 0] if i in (8, 9) else point()
            events = {11: [play], 15: [match], 25: [play, match], 27: [match, play], 30: [match]}
            frames.append(([e for e in events.get(i, []) if e >= 0],
                           0 if i == 0 else .0625 if i < 20 else 1/30, points, velocity))
        return scenario(native, settings, up, candidates, frames, graph)

    for count, rate, up, rotation, pelvis in itertools.product(
            (2, 4), (1, 8), ((0, 0, 1), (0, 1, 0), (1, 0, 0)),
            ((0, 0, 0, 1), (0, 0, 1, 0), (.6, 0, 0, .8)), (0, -1)):
        yield run([rotation, rate, .2 if pelvis == 0 else 0, .125, 0, 13, 11, [0, 2, 1], pelvis], count, up, True)
    # Tied diagonals, missing/collinear axes, duplicate candidates, equal
    # event IDs and temporary loss of the driver during a weight change.
    zero = (0, 0, 0)
    axes = [zero, (1, 0, 0), (0, 1, 0), (0, 0, 1), (-1, 0, 0), (0, -1, 0), (0, 0, -1)]
    for up in (axes[3], (.6, 0, .8)):
        for axis in axes:
            poses = [(zero, axis, other) for other in axes]
            frames = [([], 0, poses[2], zero)]
            for pose in poses:
                frames.extend([([], .05, p, axes[2]) for p in (pose, pose, None)])
            frames.append(([13], .05, poses[1], zero))
            yield scenario(native, [(0, 0, 0, 1), 2, .2, 0, 0, 13, 13, [0, 1, 2], 0],
                           up, [*poses[:5], poses[1]], frames)
    if archive:
        saved = list(stock(archive))
        assert len(saved) == 96
        for settings, count in saved:
            yield run(settings, count, (0, 0, 1))
