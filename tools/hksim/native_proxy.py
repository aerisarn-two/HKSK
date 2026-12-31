"""Character proxy collision and support on the 1.7.104 image."""
import itertools
import math
import random
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x


ZERO = (0, 0, 0)
UP = (0, 0, 1)


def planes():
    """Normal, offset, surface velocity, static/up/down/dynamic friction, priority."""
    normals = [UP, (1, 0, 0), (0, 1, 0), (.6, 0, .8), (0, -.8, .6), (-.8, 0, .6)]
    friction = [(0, 0, 0, 1), (.5, 0, 0, .25), (.25, 1, .5, 0), (0, .25, 1, .8)]
    for dt, minimum, velocity in itertools.product((.0001, .000101, .125), (0, .125), (UP, (3, -4, -2))):
        yield ZERO, velocity, dt, minimum, 10, []
    for normal, velocity, speed, coeff in itertools.product(normals, ((1, 0, -2), (-1, -3, -2),
            (-4, -1, 2), (0, 0, -1)), (ZERO, (.125, 1.5, 2)), friction):
        for offset in (-.1, 0, .0625, .25):
            yield ZERO, velocity, .125, .125, 10, [(*normal, offset, *speed, *coeff, 1)]
    for count, speed, limit in itertools.product((2, 3, 4), (0, 1), (.25, 20)):
        contacts = [(*n, 0, *(speed*j for j in n), 0, 0, 0, 1, i)
                    for i, n in enumerate(normals[:count])]
        if count == 4:
            contacts[-1] = (0, 0, -1, .01, 0, 0, -2, 0, 0, 0, 1, 3)
        yield ZERO, (-1, -2, -3), .125, .125, limit, contacts
    rng = random.Random(64909)
    def vector():
        return tuple(rng.uniform(-3, 3) for _ in range(3))
    for i in range(1800):
        rows = []
        for j in range(2 + i % 5):
            v = vector()
            n = tuple(a/math.hypot(*v) for a in v) if i % 3 else rng.choice(normals)
            rows.append((*n, rng.choice((0, 0, .025, -.01)), *vector(),
                         *rng.choice(friction), rng.randrange(3)))
        yield (ZERO if i % 2 else tuple(a*.01 for a in vector())), vector(), .1, \
            rng.choice((0, .03, .1, .1)), rng.choice((1, 20)), rows


def simplex(native):
    u, put = native.u, native.movement.put
    arg, out, constraints, hits = 0x1801000, 0x1801100, 0x1801200, 0x1801600
    u.mem_map(arg, 4096)
    counts = []
    def active(u, address, size, _):
        counts.append(u.reg_read(x.UC_X86_REG_R8))
    hook = u.hook_add(UC_HOOK_CODE, active, begin=native.base+0xc2d256, end=native.base+0xc2d256)
    try:
        for position, velocity, dt, minimum, limit, rows in planes():
            counts.clear()
            put(arg, "18fQi", *position, 0, *velocity, 0, limit, limit, limit, 0, *UP, 0,
                dt, minimum, constraints, len(rows))
            for i, row in enumerate(rows):
                put(constraints+64*i, "12fi", *row[:7], 0, *row[7:])
            put(out+40, "Q", hits)
            native.call(0xc2cf30, arg, out, limit=500000)
            values = struct.unpack("<9f", u.mem_read(out, 36))
            contacts = list(struct.iter_unpack("<B3xffi", u.mem_read(hits, 16*len(rows)))) if rows else []
            yield dict(position=position, velocity=velocity, dt=dt, minimum=minimum, limit=limit,
                       planes=rows, result=values[:3]+values[4:7]+values[8:], contacts=contacts, counts=counts.copy())
    finally:
        u.hook_del(hook)
        u.mem_unmap(arg, 4096)
