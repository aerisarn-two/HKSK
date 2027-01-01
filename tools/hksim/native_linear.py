"""1.7.104 cached hkpIterativeLinearCastAgent with native closest-point queries."""
import math
import random
import struct
from contextlib import ExitStack
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x


def sphere_world(native, scene, stack, seed, origin, surfaces):
    """Attach the sphere proxy and two to four oriented boxes. Use the
    native sphere-box linear cast slot for every cached agent."""
    from native_stride import attach_cache
    spec, a, world, inputs, agent = attach_cache(native, scene, stack, seed)
    base, put = native.base, native.movement.put
    read, phantom = scene.read, scene.phantom
    spec.update(epsilon=(.001, .01, .05)[seed%3], iterations=(1, 4, 8)[seed//3%3])
    put(inputs+0x90, "Q", inputs+0x100)
    put(inputs+0x100, "fi", spec["epsilon"], spec["iterations"])
    put(agent+8+0x20, "QQ", base+0xc86a90, base+0xcc1d30)
    for j in range(-1, len(surfaces)):
        if j == -1:
            obj, shape, frame = phantom, scene.arena+0x2a00, phantom+0xf0
            native.call(0xb3a8f0, shape, xmm1=.25)
        else:
            obj, shape = scene.body+0x400*j, scene.arena+0x4800+j*0x100
            frame = obj+0x170
            normal, distance, _, layer, _ = surfaces[j]
            nx, ny, nz = normal
            if ny == 0:
                x_axis, y_axis = (nz, 0, -nx), (0, 1, 0)
            else:
                x_axis, y_axis = (1, 0, 0), (0, nz, -ny)
            half = (1, 1, .475) if seed%3 == 0 else (.21, .3, .475)
            center = tuple(p-n*(distance+.75) for p, n in zip(origin, normal))
            put(frame, "16f", *x_axis, 0, *y_axis, 0, *normal, 0, *center, 0)
            put(a+0x400, "4f", *half, 0)
            native.call(0xb36fe0, shape, a+0x400, xmm2=.025)
            assert read(shape+0x18, "I") == (4,)
            put(obj+0x49, "b", -36)
            spec["shapes"].append((layer, read(frame, "3f4x3f4x3f4x3f"), (*half, .025)))
        put(obj+32, "QI4xQ", shape, 0xffffffff, frame)
        native.call(0xb3a9c0 if j == -1 else 0xb37190, shape, frame, 0, a+0x200, xmm2=spec["tolerance"]*.5)
        put(a+0x3000, "Qii", a+0x3010, 0, 64)
        native.call(0xc08250, a, obj+0x44, a+0x200, a+0x3000)
    native.call(0xb57710, world, phantom, 1, limit=200000)
    return spec


def linear_casts(native, pair="sphereBox"):
    """Run the instance cast and capture each intermediate transform."""
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1e50000
    agent, a, b, sphere, box, fa, fb, inputs, config, sweep, start = (
        arena+j*256 for j in range(11))
    closest, table = {"sphereBox": (0xc86a90, 0x1a1a708), "capsules": (0xc84390, 0x1a1a570),
                      "sphereCapsule": (0xc81c70, 0x1a1a370)}[pair]
    rng = random.Random(closest)

    def read(at, fmt):
        return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))

    def watch(u, at, size, _):
        if at == base+closest:
            body = u.reg_read(x.UC_X86_REG_RDX)
            query = u.reg_read(x.UC_X86_REG_R9)
            assert read(query+12, "I") == (1,)
            samples.append([read(read(body+16, "Q")[0]+48, "3f"), read(query+16, "f")[0], None])
        elif at == base+0xc9491f:
            p = u.reg_read(x.UC_X86_REG_RSP)+0x50
            samples[-1].append((u.reg_read(x.UC_X86_REG_EAX), read(p, "3f4x3f4xf")))
        elif at == base+0xc81d6e:
            p = u.reg_read(x.UC_X86_REG_RSP)+0x20
            samples[-1].append((u.reg_read(x.UC_X86_REG_EAX), read(p, "3f")))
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
        for r in (closest, 0xb3b650, 0xc9491f, 0xc81d6e):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, watch, begin=base+r, end=base+r))
        put(agent, "Q", base+table)
        put(a, "Q8xQ", sphere, fa)
        put(b, "Q8xQ", box, fb)
        put(box, "Q16xI", base+0x19e6e00, 4)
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

            geometry = dict(half=half, radius=radius, convex=convex)
            moving = identity
            if pair != "sphereBox":
                # Coincident, parallel, antiparallel, near-parallel and
                # crossed shafts, then oblique frames and endpoint contacts.
                axis = ((0,.5,0), (0,-.5,0), (.5,0,0), (.0001,.5,0),
                        (.001,.5,0), (0,0,.5), (.31,-.42,.51), (.5,.5,.5))[i//16%8]
                other = (0,.5,0) if i//128%2 == 0 else axis
                moving = basis if i%16 < 8 else (identity if i%2 else basis)
                if mode <= 2:
                    local = ((0,0,0), (0,.25,0), (0,1,0))[mode]
                    end = (.125, 0, -.5)
                radius_b = (.125, .25, .375)[i//13%3]
                if 4 <= mode < 8:
                    local = (radius+radius_b+gap, 0, 0)
                    end = (local[0]-(extra, gap, gap*2, 1)[i//16%4], 0, 0)
                geometry = {}
                for key, shape, direction, r in (("a", sphere, axis, radius), ("b", box, other, radius_b)):
                    if key == "a" and pair == "sphereCapsule":
                        native.call(0xb3a8f0, shape, xmm1=r)
                        geometry["radius"] = r
                        continue
                    put(arena+0xc00, "8f", *direction, 0, *(-v for v in direction), 0)
                    native.call(0xb3b6e0, shape, arena+0xc00, arena+0xc10, xmm3=r)
                    geometry[key] = read(shape+48, "3f4x4f")
                geometry["moving"] = tuple(v for j,v in enumerate(moving) if j%4 != 3)
            else:
                put(sphere+32, "f", radius)
                put(box+32, "f12x3f", convex, *half)
            put(fa, "16f", *moving, *world(local), 0)
            put(fb, "16f", *basis, *origin, 0)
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
            yield dict(frame=read(fb, "3f4x3f4x3f4x3f"), **geometry,
                       tolerance=tolerance, path=path, extra=extra, length=read(inputs+0x74, "f")[0],
                       collect=collect, epsilon=epsilon, iterations=iterations, early=early,
                       samples=samples, emitted=emitted)
