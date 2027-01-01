"""1.7.104 cached hkpIterativeLinearCastAgent with native closest-point queries."""
import math
import random
import struct
from contextlib import ExitStack
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x


def sphere_boxes(native):
    """Run CC1D30, C86A90 and B3B650, including each intermediate transform."""
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1e50000
    agent, a, b, sphere, box, fa, fb, inputs, config, sweep, start = (
        arena+j*256 for j in range(11))
    rng = random.Random(0xc86a90)

    def read(at, fmt):
        return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))

    def watch(u, at, size, _):
        if at == base+0xc86a90:
            body = u.reg_read(x.UC_X86_REG_RDX)
            query = u.reg_read(x.UC_X86_REG_R9)
            assert read(query+12, "I") == (1,)
            samples.append([read(read(body+16, "Q")[0]+48, "3f"), read(query+16, "f")[0], None])
        else:
            target = u.reg_read(x.UC_X86_REG_RCX)
            point = u.reg_read(x.UC_X86_REG_RDX)
            value = read(point, "3f4x4f")
            if target in (start, sweep):
                assert read(point+48, "QQ") == (a, b)
                emitted.append([int(target == sweep), value])
            else:
                assert samples[-1][2] is None
                samples[-1][2] = value

    with ExitStack() as stack:
        u.mem_map(arena, 4096)
        stack.callback(u.mem_unmap, arena, 4096)
        for r in (0xc86a90, 0xb3b650):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, watch, begin=base+r, end=base+r))
        put(agent, "Q", base+0x1a1a708)
        put(a, "Q8xQ", sphere, fa)
        put(b, "Q8xQ", box, fb)
        put(box, "Q16xI", base+0x19e6e00, 3)
        put(inputs+0x78, "Q", config)
        identity = (1,0,0,0, 0,1,0,0, 0,0,1,0)
        for i in range(4096):
            basis = (identity, (0,1,0,0, -1,0,0,0, 0,0,1,0),
                     (.6,.8,0,0, -.64,.48,.6,0, .48,-.36,.8,0))[i%3]
            origin = (0,0,0) if i%3 == 0 else (3.25, -5, .375)
            half = (.5, .5, .5) if i%4 == 0 else (.625, .75, .375)
            radius = (.25, .0625, .4)[i//7%3]
            convex = (0, .025, .125)[i//13%3]
            tolerance = (0, .075, .125, .5)[i//11%4]
            extra = (0, .01, .125)[i//17%3]
            early = (1, .5, .875, 1, 0)[i//19%5]
            epsilon = (.001, .01, .125, 0)[i//23%4]
            iterations = (1, 2, 4, 8)[i//29%4]
            collect = i%5 != 3
            mode = i%16
            if mode < 4:
                local = [(0,0,0), half, (-half[0],0,0), (0,half[1],half[2])][mode]
                end = tuple(-v for v in local)
            elif mode < 8:
                gap = (0, tolerance, epsilon, .25)[mode-4]
                local = (half[0]+radius+convex+gap, 0, 0)
                end = (local[0]-(extra, gap, gap*2, 1)[i//16%4], 0, 0)
            else:
                local = tuple(rng.uniform(-1.75, 1.75) for _ in range(3))
                extent = (.35, .875, 1.5, 2)[mode%4]
                end = tuple(rng.uniform(-extent, extent) for _ in range(3))

            def world(v):
                return tuple(origin[j]+sum(basis[4*k+j]*v[k] for k in range(3)) for j in range(3))

            put(fa, "16f", *identity, *world(local), 0)
            put(fb, "16f", *basis, *origin, 0)
            put(sphere+32, "f", radius)
            put(box+32, "f12x3f", convex, *half)
            put(inputs+8, "I4xf", i//5%2, tolerance)
            put(inputs+0x60, "3f", *(y-x for x, y in zip(world(local), world(end))))
            path = read(inputs+0x60, "3f")
            put(inputs+0x70, "ff", extra, math.sqrt(sum(v*v for v in path)))
            put(config, "fi", epsilon, iterations)
            for ptr, limit in ((start, 1e30), (sweep, early)):
                put(ptr, "Qf", base+0x19568f0, limit)
                put(ptr+48, "Q", 0)
            put(native.stack+40, "QQ", sweep, start if collect else 0)
            samples, emitted = [], []
            native.call(0xcc1d30, agent, a, b, inputs, limit=50000)
            yield dict(frame=read(fb, "3f4x3f4x3f4x3f"), half=half, radius=radius, convex=convex,
                       tolerance=tolerance, path=path, extra=extra, length=read(inputs+0x74, "f")[0],
                       collect=collect, epsilon=epsilon, iterations=iterations, early=early,
                       samples=samples, emitted=emitted)
