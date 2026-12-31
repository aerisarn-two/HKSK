"""AE 56976–56978. Only the external scene query is a fixture."""
from contextlib import contextmanager
import itertools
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


def targets(native):
    u, put = native.u, native.movement.put
    with scene(native) as (solver, inputs, caster, read, calls, hits):
        setup, output, pose, rig, parents, flags, model, local = [solver+i for i in
            (1024, 1280, 1536, 1792, 2048, 2112, 2304, 2560)]
        put(rig+24, "Qii", parents, 3, 3)
        put(rig+48, "i", 3)
        put(parents, "3h", -1, 0, 1)
        put(pose, "QQiiQiiQii", rig, local, 3, 3, model, 3, 3, flags, 3, 3)
        joint = []

        def capture(u, address, size, data):
            arg = u.reg_read(x.UC_X86_REG_RDX)
            joint.append(read(arg+64, "3f"))

        site = native.base+0xaa0a10
        hook = u.hook_add(UC_HOOK_CODE, capture, begin=site, end=site)
        try:
            for lock, offset, gains, rotation, mask in itertools.product(
                    (False, True), ((0, 0, 0), (0, 1.1190062, -4.0387793), (.3, 2, -.4)),
                    ((1, 1, 1, 1, 1, 1), (.3, .65, .21, 1, .2, .4), (.009, .8, .2, .4, .25, 0)),
                    ((0, 0, 0, 1), (0, 0, .6, .8), (.2, .4, .4, .8)), (None, 34)):
                up = (0, 0, 1)
                native.call(0xa9dc60, setup)
                put(setup, "Q3h", rig, 0, 1, 2)
                put(setup+16, "4f", 1, 0, 0, 0)
                put(setup+32, "4f", *offset, 0)
                put(setup+48, "4f", *up, 0)
                put(setup+64, "4f", *up, 0)
                put(setup+80, "9fB", 0, 6, 16, 18, -3, -.9998, 1, 16, 12, lock)
                native.call(0xa9dd40, solver, setup)
                native.call(0xa9dce0, inputs)
                put(inputs+104, "Q6f", caster, *gains)
                put(inputs+140, "IB", mask or 0, mask is not None)
                rows = []
                for i, height in enumerate([8, 6, 5, 4, 5, 5, 6, 8, 12, 16, 18, 8, 5, 5, 6, 7, 8, 6, 5, 5]):
                    enabled = i not in (0, 14, 15)
                    put(inputs+96, "B", enabled)
                    world = (3+i*.3, -5+i*.2, 2+i*.05, 0, *rotation, 1, 1, 1, 0)
                    ankle = (1, 2+i*.125, height, 0, .2, .4, .4, .8, 1, 1, 1, 0)
                    put(inputs, "24f", *ankle, *world)
                    put(pose+56, "BB", 1, 1)
                    put(flags, "3I", 0, 0, 0)
                    for j, p in enumerate(((1, 2, 22), (1, 6, 13), ankle[:3])):
                        q = ankle[4:8] if j == 2 else (0, 0, 0, 1)
                        put(model+j*48, "12f", *p, 0, *q, 1, 1, 1, 0)
                        if j:
                            prev = read(model+(j-1)*48, "3f")
                            p = [a-b for a, b in zip(p, prev)]
                        put(local+j*48, "12f", *p, 0, *q, 1, 1, 1, 0)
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
                    native.call(0xa9ddf0, solver, inputs, output, pose)
                    rows.append([world, ankle, enabled, hits.copy(), calls.copy(), joint.copy(),
                                 read(output, "3f4xfB"), read(solver+144, "2f"),
                                 read(solver+176, "fB"), read(solver+192, "3f4x3f4x3f"),
                                 read(model+112, "4f")])
                yield [lock, offset, gains, mask, rows]
        finally:
            u.hook_del(hook)
