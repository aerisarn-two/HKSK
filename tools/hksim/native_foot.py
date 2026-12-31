"""AE 56978. Only the external scene query is a fixture."""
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


def vectors(native):
    arena = 0x926000
    solver, inputs, caster, stub = arena, arena+256, arena+512, arena+768
    primary, secondary, position, normal = [arena+1024+16*i for i in range(4)]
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
        for a, b, up, above, below, mask, hits in cases():
            calls = []
            put(primary, "4f", *a, 1)
            put(secondary, "4f", *b, 0)  # W deliberately differs
            put(solver+64, "4f", *up, 0)
            put(solver+124, "ff", above, below)
            put(inputs+104, "Q", caster)
            put(inputs+140, "IB", mask or 0, mask is not None)
            put(native.stack+40, "QQ", position, normal)
            native.call(0xa9ec70, solver, inputs, primary, secondary)
            result = [read(position, "3f"), read(normal, "3f")] if u.reg_read(x.UC_X86_REG_AL) else None
            yield [read(primary, "3f"), read(secondary, "3f"), up, above, below, mask, hits, calls, result]
    finally:
        for hook in hooks:
            u.hook_del(hook)
        u.mem_unmap(arena, 4096)
