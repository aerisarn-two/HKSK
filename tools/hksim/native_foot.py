"""AE 56976–56978. Only the external scene query is a fixture."""
from contextlib import contextmanager
import itertools
import hashlib
import json
import math
import random
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x


def cases():
    up = (0, 0, 1)
    for mask, distance, first, second in itertools.product(
            (None, 0, 34, 0x80000003), (0, .001, .001000001, 4),
            (None, (.5, up), (.75, (0, 0, -1))),
            (None, (.5, up), (.5, (0, .6, .8)), (.375, (.6, 0, .8)),
             (.7, (1, 0, 0)), (.1, (0, 0, -1)))):
        yield (0, 0, 0), (distance, 0, 0), up, 2, 2, mask, [first, second]
    rng = random.Random(56978)
    for i in range(512):
        def point():
            return [rng.uniform(-200, 200) for _ in range(3)]
        axis = rng.choice([up, (0, 1, 0), (.6, 0, .8), (-.36, .8, .48)])
        above, below = rng.choice([(16, 12), (70, 38), (70, 95), (0, 1), (1.2, 0)])
        hits = [None if rng.random() < .25 else (rng.random(), rng.choice([axis, up, (.8, .6, 0)]))
                for _ in range(2)]
        yield point(), point(), axis, above, below, 3 if i % 2 else None, hits


@contextmanager
def scene(native):
    arena = 0x926000
    solver, inputs, caster, stub = arena, arena+256, arena+512, arena+768
    calls, hits = [], []
    u, put = native.u, native.movement.put
    u.mem_map(arena, 4096)
    put(caster, "Q", caster+16)
    put(caster+24, "QQ", stub, stub+16)
    for address in (stub, stub+16):
        u.mem_write(address, bytes.fromhex("48 89 d0 c3"))  # return the hkBool pointer

    def read(address, fmt):
        return struct.unpack("<"+fmt, u.mem_read(address, struct.calcsize("<"+fmt)))

    def query(u, address, size, data):
        assert u.reg_read(x.UC_X86_REG_RCX) == caster
        args = u.reg_read(x.UC_X86_REG_RSP)+40
        mask = None
        if address == stub:
            mask, = read(args, "I")
            args += 8
        fraction, direction = read(args, "QQ")
        hit = hits[len(calls)]
        calls.append([read(u.reg_read(reg), "3f") for reg in (x.UC_X86_REG_R8, x.UC_X86_REG_R9)] + [mask])
        put(u.reg_read(x.UC_X86_REG_RDX), "B", hit is not None)
        if hit:
            put(fraction, "f", hit[0])
            put(direction, "4f", *hit[1], 0)

    hooks = [u.hook_add(UC_HOOK_CODE, query, begin=a, end=a) for a in (stub, stub+16)]
    try:
        yield solver, inputs, caster, read, calls, hits
    finally:
        for hook in hooks:
            u.hook_del(hook)
        u.mem_unmap(arena, 4096)


def vectors(native):
    u, put = native.u, native.movement.put
    with scene(native) as (solver, inputs, caster, read, calls, hits):
        primary, secondary, position, normal = [solver+1024+16*i for i in range(4)]
        for a, b, up, above, below, mask, responses in cases():
            calls.clear()
            hits[:] = responses
            put(primary, "4f", *a, 1)
            put(secondary, "4f", *b, 0)  # W deliberately differs
            put(solver+64, "4f", *up, 0)
            put(solver+124, "ff", above, below)
            put(inputs+104, "Q", caster)
            put(inputs+140, "IB", mask or 0, mask is not None)
            put(native.stack+40, "QQ", position, normal)
            native.call(0xa9ec70, solver, inputs, primary, secondary)
            result = [read(position, "3f"), read(normal, "3f")] if u.reg_read(x.UC_X86_REG_AL) else None
            yield [read(primary, "3f"), read(secondary, "3f"), up, above, below, mask, responses, calls.copy(), result]


def schedules():
    for lock, offset, gains, rotation, mask in itertools.product(
            (False, True), ((0, 0, 0), (0, 1.1190062, -4.0387793), (.3, 2, -.4)),
            ((1, 1, 1, 1, 1, 1), (.3, .65, .21, 1, .2, .4), (.009, .8, .2, .4, .25, 0)),
            ((0, 0, 0, 1), (0, 0, .6, .8), (.2, .4, .4, .8)), (None, 34)):
        settings = [lock, offset, gains, mask, (1, 0, 0), -.9998, 1, 0, 6]
        yield settings, rotation, None
        # A non-planar chain with a nontrivial initial hip and knee rotation.
        local = [(1, 2, 22, 0, .6, 0, .8), (.5, 4, -9, .2, .4, .4, .8), (1, -3, -7, 0, 0, 0, 1)]
        yield [lock, offset, gains, mask, (.6, .8, 0), -.9, .66, 12, 6], rotation, [local]*20


def bank(directory, legs):
    """Keep local keys as float32 inputs. AE 56999 composes the model pose."""
    data = json.loads((directory / "bank.json").read_bytes())
    names, parents = data["bones"], data["parents"]
    chains = []
    for leg in json.loads(legs.read_bytes()):
        ankle = names.index(leg["ankle"])
        chain = []
        while ankle >= 0:
            if ankle >= len(names) or parents[ankle] >= ankle:
                raise ValueError(leg)
            chain.insert(0, ankle)
            ankle = parents[ankle]
        if ankle != -1 or not 3 <= len(chain) <= 24:
            raise ValueError(leg)
        settings = [True, leg["end"], (.35, .9, .4, 1, .35, .5), 34, leg["axis"],
                    math.cos(math.radians(179)), 1, leg["limit"], leg["planted"]]
        chains.append((settings, chain))
    for name, entry in data["clips"].items():
        if any(c in name for c in "/\\:"):
            raise ValueError(name)
        content = (directory / "clips" / (name+".json")).read_bytes()
        if hashlib.sha256(content).hexdigest() != entry["sha256"]:
            raise ValueError(name)
        frames = json.loads(content)["frames"]
        for settings, chain in chains:
            yield settings, (0, 0, 0, 1), [[frame[j] for j in chain] for frame in frames]


def targets(native, cases=None):
    u, put = native.u, native.movement.put
    with scene(native) as (solver, inputs, caster, read, calls, hits):
        setup, output, pose, rig, parents, flags, model = [solver+i for i in
            (1024, 1280, 1536, 1792, 2048, 2112, 2304)]
        local = solver+0x1000
        u.mem_map(local, 4096)
        joint = []

        def capture(u, address, size, data):
            arg = u.reg_read(x.UC_X86_REG_RDX)
            joint.append(read(arg+64, "3f"))

        site = native.base+0xaa0a10
        hook = u.hook_add(UC_HOOK_CODE, capture, begin=site, end=site)
        try:
            for settings, rotation, frames in schedules() if cases is None else cases:
                lock, offset, gains, mask, axis, low, high, limit, plant = settings
                count = len(frames[0]) if frames else 3
                put(rig+24, "Qii", parents, count, count)
                put(rig+48, "i", count)
                put(parents, f"{count}h", *range(-1, count-1))
                put(pose, "QQiiQiiQii", rig, local, count, count, model, count, count, flags, count, count)
                up = (0, 0, 1)
                native.call(0xa9dc60, setup)
                put(setup, "Q3h", rig, count-3, count-2, count-1)
                put(setup+16, "4f", *axis, 0)
                put(setup+32, "4f", *offset, 0)
                put(setup+48, "4f", *up, 0)
                put(setup+64, "4f", *up, 0)
                put(setup+80, "9fB", 0, plant, 16, 18, -3, low, high, 16, 12, lock)
                native.call(0xa9dd40, solver, setup)
                native.call(0xa9dce0, inputs)
                put(inputs+104, "Q6f", caster, *gains)
                put(inputs+136, "f", limit)
                put(inputs+140, "IB", mask or 0, mask is not None)
                rows = []
                heights = [8, 6, 5, 4, 5, 5, 6, 8, 12, 16, 18, 8, 5, 5, 6, 7, 8, 6, 5, 5]
                for step in range(len(frames) if frames is not None else len(heights)):
                    i = step % len(heights)
                    enabled = i not in (0, 14, 15)
                    put(inputs+96, "B", enabled)
                    world = (3+i*.3, -5+i*.2, 2+i*.05, 0, *rotation, 1, 1, 1, 0)
                    frame = frames[step] if frames else [(1, 2, 22, 0, 0, 0, 1), (0, 4, -9, 0, 0, 0, 1),
                                                        (0, -4+i*.125, heights[i]-13, .2, .4, .4, .8)]
                    put(pose+56, "BB", 1, 0)
                    put(flags, f"{count}I", *([2]*count))
                    for j, bone in enumerate(frame):
                        put(local+j*48, "12f", *bone[:3], 0, *bone[3:], 1, 1, 1, 0)
                    native.call(0xaa0650, pose, count-1)
                    foot = model+(count-1)*48
                    ankle = read(foot, "12f")
                    put(inputs, "24f", *ankle, *world)
                    calls.clear()
                    joint.clear()
                    hits[:] = [(.5, up), None]
                    if i in (3, 7, 10, 17):
                        hits[:] = [(.61, (0, .6, .8)), (.32, (.6, 0, .8))]
                    if i in (4, 11, 12):
                        hits[:] = [None, None]
                    if i in (5, 9, 18):
                        hits[:] = [(1, up), None]
                    if i in (2, 8):
                        hits[:] = [(0, up), None]
                    if i == 13:
                        hits[:] = [(.5, (0, 0, -1)), None]
                    if i == 16:
                        hits[:] = [(.4, (.02, 0, -.99979998)), None]
                    before = [read(foot+48*j, "12f") for j in (-2, -1, 0)]
                    native.call(0xa9ddf0, solver, inputs, output, pose)
                    rows.append([world, ankle, enabled, hits.copy(), calls.copy(), joint.copy(),
                                 read(output, "3f4xfB"), read(solver+144, "2f"),
                                 read(solver+176, "fB"), read(solver+192, "3f4x3f4x3f"),
                                 read(foot+16, "4f"), before, frame[-1][:3],
                                 [read(foot+48*j, "12f") for j in (-2, -1, 0)]])
                yield [*settings, rows]
        finally:
            u.hook_del(hook)
            u.mem_unmap(local, 4096)


def dragon(native, archive, caster, read, calls, hits):
    """Saved dragon modifiers with the complete animation rig and controlled ray responses."""
    from native_tracks import Tracks, IDENTITY, CHARACTER, CONTEXT, OUTPUT
    from native_machine import STUB, HEAP
    from reference_audit import inspect, members, payload
    with archive.open("rb") as stream:
        files = dict(members(stream))
        folder = "meshes/actors/dragon/"
        rig = payload(stream, *files[folder+"character assets/skeleton.hkx"])
        graph = payload(stream, *files[folder+"behaviors/dragonbehavior.hkx"])
    base, objects, links = inspect(rig)
    sk = next(k for k, v in objects.items() if v == "hkaSkeleton")
    size, = struct.unpack_from("<i", rig, base+sk+32)
    assert size == 84
    parents = struct.unpack_from(f"<{size}h", rig, base+links[sk+24])
    reference = [struct.unpack_from("<12f", rig, base+links[sk+56]+48*i) for i in range(size)]
    base, objects, links = inspect(graph)
    nodes = [k for k, v in objects.items() if v == "hkbFootIkModifier"]
    assert len(nodes) == 2
    for k in nodes:
        start = base+k
        count, = struct.unpack_from("<i", graph, start+136)
        settings = struct.unpack_from("<12f", graph, start+80)
        distances = struct.unpack_from("<3f", graph, start+144)
        mask, = struct.unpack_from("<I", graph, start+196)
        tracked, lock, character = struct.unpack_from("<3B", graph, start+212)
        leg_base = base+links[k+128]
        fields = [struct.unpack_from("<8fi12x8f3h", graph, leg_base+160*j+64) for j in range(count)]
        assert not tracked and character and all(f[8] == -1 for f in fields)
        limits = [f[16] for f in fields]
        t = Tracks(native, [IDENTITY])
        put = t.put
        node, skeleton = 0x13b000, CHARACTER+0x140
        legs = node+512
        put(STUB+32, "Q", HEAP+0x8000)
        put(skeleton+24, "Qii", node+1536, size, size)
        put(node+1536, f"{size}h", *parents)
        put(skeleton+48, "i", size)
        put(skeleton+56, "Qii", node+4096, size, size)
        for i, transform in enumerate(reference):
            put(node+4096+48*i, "12f", *transform)
        put(CHARACTER+0x60, "Q", node+2048)
        put(node+2064, "4f", 0, 0, 1, 0)
        put(CHARACTER+0x70, "Q", caster)
        put(CHARACTER+0x140, "Q", node+2304)
        put(node+2304+48, "4f", 0, 0, 1, 0)
        put(node, "Q", native.base+0x19e0558)
        native.u.mem_write(node+80, graph[start+80:start+216])
        put(node+128, "Qii", legs, count, count)
        native.u.mem_write(legs, graph[leg_base:leg_base+160*count])
        native.call(0xb0aee0, node, CONTEXT)
        rows = []
        for i in range(16):
            local = [list(b) for b in reference]
            if i >= 8:
                # Exercise model scale propagation and non-reference orientations.
                for f in fields:
                    local[f[17]][8:11] = (1.2, .8, .91)
                    local[f[18]][4:8] = (0, .6, 0, .8)
            world = [i*.5, -1, .25, *IDENTITY[3:]]
            t.output(OUTPUT, [world, IDENTITY, IDENTITY])
            put(OUTPUT+16, "I", 160+size*48+16)
            put(OUTPUT+64, "hh", size, size)
            for j, b in enumerate(local):
                put(OUTPUT+176+48*j, "12f", *b)
            native.u.mem_write(OUTPUT+176+48*size, b"\xff"*16)
            hits[:] = [None if (i+j)%5 == 3 else (.25, (0, .6, .8)) for j in range(count)]
            calls.clear()
            native.call(0xb0b0a0, node, CONTEXT, xmm2=1/30)
            native.call(0xb0b670, node, CONTEXT, OUTPUT, limit=500000)
            rows.append([world, local, 0, hits.copy(), calls.copy(), read(node+156, "f")[0],
                         [read(legs+136+j*160, "f10xBB") for j in range(count)],
                         [read(OUTPUT+80+48*j, "12f") for j in range(size+2)], 1/30, limits, None, []])
        yield [count, bool(lock), settings, reference, rows, False, [], parents, distances, mask, fields]


def leg_events(native, legs, count, writer):
    """Keep distinct properties per leg, even when two legs send the same ID."""
    from native_machine import NotificationProbe, QUEUE
    labels = ("front", "", "rear", None)
    event, stride, offset = (30, 48, 16) if writer else (71, 160, 96)
    props = [(event+j%2, labels[j]) for j in range(count)]
    probe = NotificationProbe(native, props)
    probe.write_slots([legs+j*stride+offset for j in range(count)], storage=0x13f000)

    def read():
        length, = struct.unpack("<i", native.u.mem_read(QUEUE+20, 4))
        assert 0 <= length <= count
        return [(struct.unpack("<i", native.u.mem_read(at, 4))[0], probe.read(at))
                for at in range(QUEUE+64, QUEUE+64+24*length, 24)]
    return read


def writers(native):
    """Clone, activate, update and generate a track-11 writer with changing driver feedback."""
    from native_tracks import Tracks, IDENTITY, CHARACTER, CONTEXT, OUTPUT, NODE, INPUTS
    from native_machine import STUB, QUEUE
    from native_blender import bind_reals
    from native_properties import install
    native.u.mem_map(0x920000, 0x2000)
    for bound, count in itertools.product((False, True), (0, 2, 4)):
        t = Tracks(native, [IDENTITY])
        put, u = t.put, t.u
        source, legs, graph, driver = 0x138010, 0x138400, 0x131000, 0x13a000
        def read(p, fmt):
            return struct.unpack("<"+fmt, u.mem_read(p, struct.calcsize("<"+fmt)))
        put(STUB+32, "Q", native.machine_scratch)
        put(source, "Q", native.base+0x19e03e8)
        put(source+66, "B5xB", 2, 1)
        gains = [(j+1)*.063 for j in range(12)]
        put(source+80, "12fQii", *gains, legs, count, count)
        read_events = leg_events(native, legs, count, True)
        if bound:
            put(source+16, "Q", 0x139400)
        native.call(0xb0a6a0, source, CONTEXT)
        node = u.reg_read(x.UC_X86_REG_RAX)
        assert (node != source) == bound and read(node+80, "12f") == read(source+80, "12f")
        data, n = read(node+128, "Qi")
        assert n == (0 if bound else count)
        t.graph([node])
        put(graph+0x88, "Q", graph+0x600)
        put(CONTEXT+8, "Q", graph)
        put(CONTEXT+24, "Q", QUEUE)
        put(QUEUE, "QI", QUEUE+64, 32)
        put(NODE+72, "Q", node)
        put(INPUTS, "Q", OUTPUT)
        put(node+0x28, "B", 1)
        if bound:
            words, _ = bind_reals(put, graph, [node], [[80, 104, 112, 124]])
            # Last field uses a behavior-local property at index 0, mapped to character index 1.
            put(0x139400+64+3*40+28, "ibB", 0, -1, 1)
            install(native, graph, dict(local=["ankle"], localTypes=[4],
                    character=[["other", "ankle"], [0, 0x3f200000], [4, 4]]))
        rows = []
        for i, size in enumerate((2, 4, 1, 0, -1, 5, 2, -1, 4, -1)):
            # Finish with simultaneous misses and then lose the driver.
            feedback = [[i, j, -j, 1, i*.25+j, int(i != 8 and j%2 == 1), int(i%2 == 0)] for j in range(size)]
            put(CHARACTER+64, "Q", driver if size >= 0 else 0)
            put(driver+16, "Qii", driver+64, max(size, 0), 5)
            for j, leg in enumerate(feedback):
                put(driver+64+48*j, "4f24xfBB", *leg)
            values = [i*.1, .6, .05*i] if bound else []
            if bound:
                put(words, "3f", *values)
            if i == 0:
                native.call(0xb0a710, node, CONTEXT)
            put(QUEUE+12, "3i", 0, 0, 0)
            native.call(0xb0a750, node, CONTEXT, xmm2=1/30)
            events = read_events()
            p = OUTPUT+16
            put(OUTPUT, "Q", p)
            put(p, "II", 512, 12)
            put(p+192, "4hf", 12, 12, 256, 4, 0)
            native.offset(0)
            native.call(0xb03d40, NODE, CONTEXT, INPUTS, OUTPUT)
            assert read(p+200, "f") == (1,)
            if bound:
                assert [read(p+256+4*j, "f")[0] for j in (0, 6, 8)] == list(read(words, "3f"))
                assert read(p+256+44, "f") == (.625,)
            rows.append([feedback if size >= 0 else None, values, events, read(p+256, "12f"),
                         [read(data+48*j, "4f16xfBB") for j in range(n)]])
        yield [bound, count, gains, rows]
    native.u.mem_unmap(0x920000, 0x2000)


def outputs(native):
    """Vary allocator contents independently of the authored error and graph quad."""
    from native_tracks import Tracks, IDENTITY, CHARACTER, CONTEXT, OUTPUT, NODE, INPUTS
    from native_machine import STUB, QUEUE
    from native_blender import bind_reals
    for seed in range(16):
        t = Tracks(native, [IDENTITY])
        put, u = t.put, t.u
        source, graph, driver, quad = 0x138010, 0x131000, 0x13a000, 0x139800
        scratch = [(seed-5)*.25, -seed-1, 23+seed, seed*.125]
        saved = [9, 8, 7, 6]
        put(STUB+32, "Q", native.machine_scratch)
        put(native.machine_scratch+144, "4f", *scratch)
        put(source, "Q8xQ", native.base+0x19e03e8, 0x139400)
        put(source+66, "B5xB", 2, 1)
        put(source+144, "4f", *saved)
        native.call(0xb0a6a0, source, CONTEXT)
        node = u.reg_read(x.UC_X86_REG_RAX)
        assert node == native.machine_scratch
        t.graph([node])
        put(graph+0x88, "Q", graph+0x600)
        put(CONTEXT+8, "Q", graph)
        put(CONTEXT+24, "Q", QUEUE)
        put(NODE+72, "Q", node)
        put(INPUTS, "Q", OUTPUT)
        put(node+0x28, "B", 1)
        offset, kind, output = native.modifier_roles["errorOutTranslation"]
        words, _ = bind_reals(put, graph, [node], [[offset]])
        put(0x139000+32, "QII", quad, 2, 2)
        put(0x139200+4, "B", 7)  # VECTOR4
        put(0x139400+36, "B", output)
        put(0x139400+64+34, "BBB", kind, 7, output)
        put(words, "i", 1)
        def reset():
            put(quad+16, "4f", -1, -2, -3, -4)
        def read():
            return struct.unpack("<4f", u.mem_read(quad+16,16))
        reset()
        native.call(0xadba30, node, CONTEXT)
        native.call(0xb0a710, node, CONTEXT)
        native.call(0xadba30, node, CONTEXT, 1)
        initial = read()
        rows = []
        for i in range(6):
            put(CHARACTER+64, "Q", driver if i%2 else 0)
            put(driver+16, "Qii", driver+64, 1, 1)
            put(driver+64, "4f24xfBB", 1, 2, 3, 1, seed+i+.5, 1, 1)
            reset()
            native.call(0xb0a750, node, CONTEXT, xmm2=1/30)
            native.call(0xadba30, node, CONTEXT, 1)
            update = read()
            reset()
            # Second graph step includes generation. Disturb the destination
            # again to prove AEF0C8 republishes the member independently.
            native.call(0xb0a750, node, CONTEXT, xmm2=1/30)
            native.call(0xadba30, node, CONTEXT, 1)
            reset()
            p = OUTPUT+16
            put(OUTPUT, "Q", p)
            put(p, "II", 512, 12)
            put(p+192, "4hf", 12, 12, 256, 4, 0)
            native.offset(0)
            native.call(0xb03d40, NODE, CONTEXT, INPUTS, OUTPUT)
            rows.append([update, read()])
        yield dict(scratch=scratch, saved=saved, initial=initial, firstError=seed+.5, rows=rows)


def transitions(native):
    """Real 58472 outputs through successive 59952 effects and a separate 59309 output."""
    from native_tracks import Tracks, IDENTITY, CONTEXT, OUTPUT, NODE, INPUTS
    from native_machine import STUB
    from native_ragdoll import sample, transition
    empty = sample(native, 3, [dict(kind="key", indices=[], enable=False)], raw=True)
    def decode(blob):
        size, count, start, stride, fraction = struct.unpack_from("<4hf", blob, 192)
        assert (size, count, stride) == (12, 12, 4)
        return [fraction, struct.unpack_from("<12f", blob, start)] if fraction else None
    def wrap(blob, gains):
        t = Tracks(native, [IDENTITY])
        put, node = t.put, 0x138010
        t.graph([node])
        put(STUB+32, "Q", native.machine_scratch)
        put(native.stack+40, "3Q", 0, 21, 0)
        native.call(0xad8310, OUTPUT, 3, 3, 0)
        put(INPUTS, "Q", OUTPUT+16)
        put(OUTPUT+16, "Q", OUTPUT+32)
        native.u.mem_write(OUTPUT+32, blob)
        put(NODE+72, "Q", node)
        put(node, "Q", native.base+0x19e03e8)
        put(node+66, "B5xB", 2, int(gains is not None))
        if gains:
            put(node+80, "12f", *gains)
        native.offset(0)
        native.call(0xb03d40, NODE, CONTEXT, INPUTS, OUTPUT)
        base, = struct.unpack("<Q", native.u.mem_read(OUTPUT, 8))
        return bytes(native.u.mem_read(base, len(blob)))
    bank = [empty] + [wrap(empty, [(i+1)*.192+j*.033 for j in range(12)]) for i in range(3)]
    for a, b, weight in itertools.product(range(4), range(4), (0, .0001, .1, .25, .6, .99, 1)):
        data, steps = bank[a], []
        for j, w in ((b, weight), ((b+1)%4, .333), (a, .75)):
            data, _ = transition(native, 3, data, bank[j], w)
            inherited = wrap(data, None)
            assert decode(inherited) == decode(data)
            data = inherited
            steps.append([decode(bank[j]), w, decode(data)])
        yield [decode(bank[a]), steps]


def bound_modifiers(native):
    """Clone a complete modifier, then change setup and live words independently."""
    from native_tracks import Tracks, IDENTITY, CHARACTER, CONTEXT, OUTPUT
    from native_machine import STUB
    from native_blender import bind_reals
    with scene(native) as (_, _, caster, read, calls, hits):
        for count, phase, lock in itertools.product((2, 4), range(4), (False, True)):
            pose = [IDENTITY] + [[*p, *IDENTITY[3:]] for j in range(count) for p in
                                 ((j*5, -5 if j < 2 else 5, 22), (0, 4, -9), (0, -4, -7))]
            t = Tracks(native, pose)
            put = t.put
            source, legs, graph, quad = 0x13b000, 0x13b200, 0x131000, 0x13a000
            size = len(pose)
            put(STUB+32, "Q", native.machine_scratch)
            put(CHARACTER+0x158, "Qii", source+1536, size, size)
            put(source+1536, f"{size}h", -1, *(p for j in range(count) for p in (0, 3*j+1, 3*j+2)))
            put(CHARACTER+0x170, "i", size)
            put(CHARACTER+0x60, "Q", source+2048)
            put(source+2064, "4f", 0, 0, 1, 0)
            put(CHARACTER+0x70, "Q", caster)
            put(CHARACTER+0x140, "Q", source+2304)
            put(source+2304+48, "4f", 0, 0, 1, 0)
            put(source, "Q", native.base+0x19e0558)
            put(source+72, "B", 1)
            gains = [.35, .75, .3, 1, .5, .15, .1, .25, 0, 0, 12, 1]
            put(source+80, "12fQii3f", *gains, legs, count, count, 16, 12, 0)
            put(source+160, "8f", 1, 2, 3, 4, 0, 0, .6, .8)
            put(source+196, "I3f4B", 34, 0, 0, 1, 0, lock, 1, 0)
            for j in range(count):
                leg = legs+j*160
                put(leg+48, "12fi", 0, 0, 0, 1, 1, 0, 0, 0, 0, 1, -4, 0, -1)
                put(leg+112, "8f3h", 10, 16, 60, -10, 179, 0, 0, 65, 1+j*3, 2+j*3, 3+j*3)
            native.call(0xb0b620, source, CONTEXT)
            node = native.u.reg_read(x.UC_X86_REG_RAX)
            assert node != source and read(node+136, "i")[0] == count
            t.graph([node])
            put(graph+0x88, "Q", graph+0x600)
            put(CONTEXT+8, "Q", graph)
            put(node+40, "B", 1)
            names = ["gains/worldFromModelFeedbackGain", "gains/alignWorldFromModelGain",
                     "gains/ankleOrientationGain", "raycastDistanceUp", "raycastDistanceDown"]
            if count == 2:
                names.extend("gains/"+field for field in (
                    "onOffGain", "groundAscendingGain", "groundDescendingGain", "footPlantedGain",
                    "footRaisedGain", "footUnlockGain", "errorUpDownBias", "hipOrientationGain", "maxKneeAngleDifference"))
            names.extend(f"legs:{j}/{field}" for j in range(count) for field in
                         ("footPlantedAnkleHeightMS", "footRaisedAnkleHeightMS", "maxAnkleHeightMS", "minAnkleHeightMS"))
            names.extend(["errorOut", "errorOutTranslation", "alignWithGroundRotation"])
            words, n = bind_reals(put, graph, [node], [[0]*len(names)])
            put(0x139000+32, "QII", quad, 3, 3)
            put(0x139400+36, "B", 1)
            for j, path in enumerate(names):
                field = path.split("/")[-1]
                offset, kind, output = native.modifier_roles[("foot/" if j >= n-2 else "")+field]
                element = 0
                if path.startswith("gains/"):
                    offset += 80
                if path.startswith("legs:"):
                    element = offset+1+int(path[5])*160
                    offset = 128
                var = {11: 4, 12: 7, 13: 8}[kind]
                put(0x139400+64+40*j+16, "iiiibBBBB", offset+1, element, 0, j, -1, 0, kind, var, output)
                put(0x139200+6*j+4, "B", var)
            vector_slot = 1 if phase >= 2 else 2
            put(words+4*(n-2), "ii", vector_slot, 1)
            reverse = phase % 2 != 0
            if reverse:
                address = 0x139400+64+40*(n-2)
                pair = bytes(native.u.mem_read(address, 80))
                native.u.mem_write(address, pair[40:]+pair[:40])

            def publish():
                put(quad+16, "8f", *([-99]*8))
                native.call(0xadba30, node, CONTEXT, 1)
                return [read(words+4*(n-3), "f")[0], read(quad+16*vector_slot, "4f"), read(quad+16, "4f")]

            native.call(0xb0aee0, node, CONTEXT)
            clone_legs = read(node+128, "Q")[0]
            assert clone_legs != legs
            initial = publish()
            rows = []
            for i in range(16):
                put(CONTEXT+8, "Q", graph)  # ACDF9E clears the previous job's graph.
                k = (phase+i)%4
                values = [k*.125, .2 if count == 4 else 0, k*.25, 10+k, 17-k]
                if count == 2:
                    values.extend([.35+.1*k, .75, .3, 1, .25+.2*k, .15, .25*k, .1*k, 12+k])
                for j in range(count):
                    height = 4+(k+j)%4
                    values.extend([height, height+7, 40+k, -5-j])
                put(words, f"{len(values)}f", *values)
                native.call(0xadba30, node, CONTEXT)
                native.call(0xb0b0a0, node, CONTEXT, xmm2=.03125)
                prior = publish()
                calls.clear()
                hits[:] = [h for j in range(count) for h in
                           (None if (i+j)%5 == 2 else (.25+(j%2)*.4, (0, .6, .8)), None)]
                t.output(OUTPUT, [IDENTITY, IDENTITY, *pose])
                native.call(0xadba30, node, CONTEXT)
                native.call(0xb0b670, node, CONTEXT, OUTPUT, limit=200000)
                world = t.result()["tracks"][0]
                outputs = publish()
                put(0x13d000+72, "QQ", CONTEXT, OUTPUT)
                native.call(0xacdd80, 0, 0x13d000)
                rows.append([values, prior, outputs, calls.copy(), hits.copy(), t.result()["tracks"],
                             [read(clone_legs+136+j*160, "f10xBB") for j in range(count)], world])
            yield dict(count=count, lock=lock, gains=gains, pose=pose, names=names, initial=initial,
                       vectorSlot=vector_slot, reverse=reverse, rows=rows)


def modifiers(native, archive=None):
    """Run the actual modifier's activate, update and modify slots over dense local poses."""
    from native_tracks import Tracks, IDENTITY, CHARACTER, CONTEXT, OUTPUT
    from native_machine import STUB, HEAP, QUEUE
    with scene(native) as (_, _, caster, read, calls, hits):
        cursor = read(STUB+32, "Q")[0]
        if archive:
            yield from dragon(native, archive, caster, read, calls, hits)
        plane = itertools.product((1, 2, 3, 4), (False, True), (1, .35), (1/60, 1/30, .1),
                                  (0, .45), (False, True), (False, True), (None,))
        narrow = itertools.product((3, 4), (False, True), (1, .35), (1/30,), (.45,), (False, True),
                                   (False, True), ((1, 1, 0), (.35, .7, 0), (1, 1, 5), (0, 0, 2), (.62, .31, 4)))
        partial = itertools.product((1, 2, 3, 4), (False, True), (.35,), (1/30,), (.45,), (True,), (False, True), (None,))
        overflow = itertools.product((1, 2, 3, 4), (False, True), (.35,), (1/30,), (.45,), (False, True),
                                     (True,), (None,))
        for config, sparse, over, additive in itertools.chain(
                ((c, False, False, False) for c in itertools.chain(plane, narrow)),
                ((c, True, False, a) for c in partial for a in (False, True)),
                ((c, False, True, False) for c in overflow)):
            count, lock, gain, dt, feedback, rotated, tracked, line = config
            local = [IDENTITY] + [[*p, *IDENTITY[3:]] for j in range(count) for p in
                                  ((j*5, 0, 22), (0, 4, -9), (0, -4, -7))]
            if rotated:
                local[0] = [*IDENTITY[:4], 0, 0, .6, .8, *IDENTITY[8:]]
                for j in range(count):
                    local[1+j*3][4:8] = [.2, .4, .4, .8]
                    local[2+j*3][4:8] = [0, -.6, 0, .8]
                    local[3+j*3][4:8] = [0, .6, 0, .8]
            if feedback and (count == 4 or count == 3 and gain != 1):
                for j in range(count):
                    local[1+j*3][1] = -5 if j < 2 else 5
            reference = [b.copy() for b in local]
            size = len(local)
            t = Tracks(native, local)
            put = t.put
            put(CONTEXT+24, "Q", QUEUE)
            put(QUEUE, "QI", QUEUE+64, 32)
            put(STUB+32, "Q", HEAP+0x8000)
            node, rig = 0x13b000, CHARACTER+0x140
            legs = node+512
            put(rig+24, "Qii", node+1536, size, size)
            put(node+1536, f"{size}h", -1, *(p for j in range(count) for p in (0, 3*j+1, 3*j+2)))
            put(rig+48, "i", size)
            put(CHARACTER+0x60, "Q", node+2048)
            put(node+2064, "4f", 0, 0, 1, 0)
            put(CHARACTER+0x70, "Q", caster)
            put(CHARACTER+0x140, "Q", node+2304)
            put(node+2304+48, "4f", 0, 0, 1, 0)
            forward, right = ((0, 1, 0), (1, 0, 0)) if count == 3 else ((1, 0, 0), (0, -1, 0))
            put(node+2304+64, "8f", *forward, 0, *right, 0)
            put(node, "Q", native.base+0x19e0558)
            hip = gain if count == 4 else 0
            align = feedback if count >= 3 else 0
            gains = [gain, .75, .3, 1, .5, .15, feedback, .25, align, hip, 12, gain]
            control = [.4, .25, .6, .9, .8, .35, .15, .65, align*.8, hip*.7, 30, .62]
            put(node+0x50, "12fQii3f", *gains, legs, count, count, 16, 12, 0)
            put(node+0xc4, "I", 34)
            put(node+0xc8, "3f4B", *(line or (0, 0, 1)), tracked, lock, not lock, int(line is not None))
            for j in range(count):
                leg = legs+j*160
                put(leg+48, "4f", 0, 0, 0, 1)
                put(leg+64, "8f", 1, 0, 0, 0, 0, 1, -4, 0)
                put(leg+112, "8f3h", 10, 16, 60, -10, 179, 0, 0, 65, 1+j*3, 2+j*3, 3+j*3)
            read_events = leg_events(native, legs, count, False)
            native.call(0xb0aee0, node, CONTEXT)
            rows = []
            for i, offset in enumerate((0, 0, 2, 1, 0, -1, 0, .5, 0, 0, 0, 0, .031, -.64, 0, 0)):
                world = [i*.5, -1, .25, *IDENTITY[3:]]
                if rotated:
                    world[4:8] = (.2, .4, .4, .8) if i >= 8 else (0, 0, .6, .8)
                for j in range(count):
                    local[3+j*3][2] = -7 + (7 if i in (5, 6, 10) else 0)
                    if rotated:
                        local[3+j*3][4:8] = [-.6, 0, 0, .8] if i % 2 else [0, .6, 0, .8]
                        if count == 4 and i >= 12:
                            local[1+j*3][8:11] = (1.13, .86, 1.01)
                            local[3+j*3][8:11] = (.63, .73, 1.27)
                t.output(OUTPUT, [world, IDENTITY, *local], additive)
                if sparse:
                    mask = sum(1 << j for j in range(i%3, size, 3))
                    put(OUTPUT+176+48*size, "I", mask)
                # Move tracks 0–2 beyond the extended header before inserting track 11.
                fraction = (None, .2, .2, .6, .4, 1, 1, 0)[i % 8]
                if over:
                    fraction = (1, 1.25, 1.25, 1.75, 1.5, 1, .9, 0)[i % 8]
                p = OUTPUT + 16
                if fraction is not None:
                    length = 96 + size*48 + 16
                    native.u.mem_write(p+208, bytes(native.u.mem_read(p+64, length)))
                    native.u.mem_write(p+64, bytes(144))
                    put(p, "II", 208+length+48, 12)
                    for j in range(3):
                        put(p+20+j*16, "h", 208+j*48)
                    put(p+192, "hhhhfBB", 1, 1, 208+length, 48, fraction, 0, 0)
                    put(p+208+length, "12f", *control)
                hits[:] = [None if (i+j) % 4 == 2 else (.25+(j%2)*.4, (0, .6, .8)) for j in range(count)]
                hits[:] = [h for hit in hits for h in (hit, None)]
                if line and line[2] and i and i != 12:
                    hits[:0] = [None if i & (1 << j) else (f, (0, 0, 1))
                                for j, f in enumerate((.24, .68))]
                    # The 3/4-point fit reserves 128 bytes before the two
                    # lateral validity bytes. B0E60B leaves them alone on misses.
                    # Compare fresh allocations and reuse within one schedule.
                    if not tracked or i == 1:
                        put(read(native.tls+24, "Q")[0]+128, "BB", 0, 0)
                calls.clear()
                step = dt if i < 12 else (0, .04, .0167, .001)[i-12]
                limits = [65 if i < 12 else (0, 10.1, 180, 45)[(i+j) % 4] for j in range(count)]
                put(QUEUE+12, "3i", 0, 0, 0)
                native.call(0xb0b0a0, node, CONTEXT, xmm2=step)
                events = read_events()
                put(node+0xc0, "f", offset)
                for j, limit in enumerate(limits):
                    put(legs+140+j*160, "f", limit)
                native.call(0xb0b670, node, CONTEXT, OUTPUT)
                assert bool(read(p+60, "B")[0] & 1) == additive
                if sparse:
                    assert read(p+read(p+52, "h")[0]+48*size, "I")[0] == 0xffffffff
                rows.append([world, [list(b) for b in local], offset, hits.copy(), calls.copy(),
                             read(node+156, "f")[0], [read(legs+136+j*160, "f10xBB") for j in range(count)],
                             [read(p+read(p+20,"h")[0]+48*j, "12f") for j in range(size+2)],
                             step, limits, fraction, events, read(node+160, "3f"), read(node+176, "4f"),
                             [read(read(node+216, "Q")[0]+j*32, "3f") for j in range(count)]
                              if read(node+237, "B")[0] else []])
                if sparse:
                    rows[-1].append(mask)
            spec = [count, lock, gains, reference, rows, tracked, control]
            if line:
                spec.append([*line, forward, right, tracked])
            yield spec
        put(STUB+32, "Q", cursor)
