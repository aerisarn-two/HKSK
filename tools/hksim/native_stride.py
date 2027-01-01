"""Uninterrupted 1064D20 quadruped frames through the actor's move-finish sink."""
import random
import struct
from contextlib import ExitStack, nullcontext
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_actor import actor_frame
from native_machine import STUB
from native_proxy import UP, ZERO, proxy_scene, with_materials


def stride(native, jumping=False, actor_call=False, impulses=False, attached=False, solid=False, penetrating=False):
    if actor_call and not jumping:
        raise ValueError("Actor replay needs the attached controller and jump state manager")
    with proxy_scene(native, True) as scene, ExitStack() as shared, (
            actor_frame(native, scene.arena+0x400, scene.controller) if actor_call else nullcontext()) as step:
        dispatch = None
        if penetrating and not solid:
            raise ValueError("Core penetration requires the solid stride fixture")
        if solid:
            from native_linear import dispatcher
            from native_collector import history_heap
            assert attached and jumping and not actor_call and not impulses
            dispatch = dispatcher(native, shared)
            shared.enter_context(history_heap(native, scene))
            # Keep proxy_scene's GS:[58] TLS; CC5310 also probes GS:[10].
            native.movement.put(scene.arena+0x10, "Q", 0x100000)
        yield from with_materials(native, run(native, scene, jumping, step, impulses, attached=attached,
                                              dispatch=dispatch, penetrating=penetrating))


def run(native, scene, jumping, step, impulses, worker=None, attached=False, dispatch=None, penetrating=False):
    from native_movement import bits
    u, base, put = native.u, native.base, native.movement.put
    c, proxy, phantom, read = scene.controller, scene.proxy, scene.phantom, scene.read
    arena, stub, body, orient = scene.arena, scene.stub, scene.body, scene.orient
    ground, manager, frame, table = (arena+i for i in (0x600, 0x700, 0x800, 0x900))
    actor, loaded, registry = (arena+i for i in (0x400, 0xb00, 0xc00))
    if worker:
        actor = worker.actor
    def impulse():
        return (*read(c+0xa0, "3f"), read(c+0x220, "f")[0])

    saved = [(base+at, bytes(u.mem_read(base+at, 8))) for at in (0x17c8440, 0x31df300, 0x31df418)]
    attachment = ExitStack()
    try:
        # bhkWorld and the phantom wrapper have a null lock target. The
        # controller still obtains the world via its actual +78 dispatch.
        put(scene.world, "Q", table)
        put(arena+0x2b00, "Q", table)
        put(table+0x138, "QQ", stub, stub+96)
        put(table+0x198, "Q", stub+64)
        u.mem_write(stub+96, b"\x31\xc0\xc3")
        put(c+0x1f8, "Q", manager)
        put(manager+0x10, "Q", ground)
        native.call(0x10c82a0, ground)
        if jumping:
            native.call(0x10c8000, ground+0x40)
            native.call(0x10c7c80, ground+0x80)
            put(manager+0x18, "QQ", ground+0x40, ground+0x80)
            if not worker:
                process, high, race = arena+0x5600, arena+0x5700, arena+0x5a00
                put(actor+0xf8, "Q", process)
                put(process+8, "Q", high)
                put(high+0x250, "Q", c)
                put(actor+0x1f8, "Q", race)
        put(c+0x248, "f", 1)
        put(c+0xc0, "4f", .125, -.25, 0, 0)
        put(c+0x234, "f", .375)
        put(proxy+0xb0, "f", 1)
        # One loaded non-player sink, in the same cell throughout.
        put(base+0x17c8440, "Q", stub+112)
        u.mem_write(stub+112, bytes.fromhex("b8 01000000 c3"))
        put(base+0x31df300, "Q", 0)
        put(base+0x31df418, "Q", registry)
        put(c+0x10, "Q8xI", arena+0xe00, 1)
        put(arena+0xe00, "Q", actor+0xd8)
        put(actor, "Q", base+0x191b548)
        put(actor+0xd8, "Q", base+0x191c0e8)
        put(actor+0x1a, "B", 0x3e)
        if not worker:
            put(actor+0x60, "QQ", loaded, loaded)
        put(loaded+0x28, "I", 16)
        put(loaded+0x68, "Q", loaded)
        if step:
            put(loaded, "Q", table)
            put(table+0x28, "Q", stub+128)
            u.mem_write(stub+128, b"\x48\x89\xc8\xc3")  # supplied scene node
            put(high+0x2a8, "f", 1.25)

        def watch(u, at, size, _):
            rva = at-base
            dst = u.reg_read(x.UC_X86_REG_RDX)
            if rva == 0xb661d0:
                near, = read(u.reg_read(x.UC_X86_REG_RSP)+40, "Q")
                casts.append((bool(near), read(dst, "3f"), read(u.reg_read(x.UC_X86_REG_R8), "3f")))
                collectors[:] = [near, u.reg_read(x.UC_X86_REG_R9)]
            elif rva == 0x10dd570:
                kind = collectors.index(u.reg_read(x.UC_X86_REG_RCX))
                hits.append((len(agents)-1, kind, bodies.index(read(dst+56, "Q")[0]-32), read(dst, "3f4x4f")))
            elif rva == 0xcc2a58:
                agent = u.reg_read(x.UC_X86_REG_RBP)
                caches.append((len(agents)-1, read(agent+0x18, "4H4B")))
            elif rva == 0xb669e4:
                agent = u.reg_read(x.UC_X86_REG_RAX)
                index = (u.reg_read(x.UC_X86_REG_RSI)-body-32)//0x400
                assert index in (0, 1) and agent not in live
                live[agent] = index
                lifecycle.append((index, read(agent+0x18, "HH")))
            elif rva == 0xcc3320:
                lifecycle.append((live.pop(u.reg_read(x.UC_X86_REG_RCX)), None))
            elif rva == 0xc97d30:
                assert penetrating
                cores.append((len(caches), None))
            elif rva == 0xc9671b:
                if cores and cores[-1] == (len(caches), None):
                    cores[-1] = (len(caches), read(u.reg_read(x.UC_X86_REG_RBX)+0x120, "3f"))
            elif rva == 0xb6f9f0:
                stores.append(read(dst, "3f4x3f"))
            elif rva == 0x1096bd0:
                rays.append(read(dst, "3f4x3f"))
            elif rva == 0x1096df3:
                box_calls.append(shapes.index(u.reg_read(x.UC_X86_REG_RCX)))
            elif at in (stub+16, stub+144) or rva == 0xcc1d30:
                # Plane oracle: a sphere with radius already included in clearance.
                if attached:
                    assert at == (base+0xcc1d30 if dispatch else stub+144) and dst == phantom+32
                    sweep, near = read(u.reg_read(x.UC_X86_REG_RSP)+40, "QQ")
                    candidate = bodies.index(u.reg_read(x.UC_X86_REG_R8)-32)
                    args = u.reg_read(x.UC_X86_REG_R9)
                    agents.append((len(casts)-1, candidate, read(args+0x10, "f")[0],
                                   read(args+0x60, "3f4x2f")))
                    collect, a, b = casts[-1]
                    assert collect == bool(near) and a == read(phantom+0x120, "3f")
                    if dispatch:
                        assert read(sweep+8, "I") == (0x7f7fffee,)
                        return
                else:
                    a = read(dst, "3f")
                    b = read(u.reg_read(x.UC_X86_REG_R8), "3f")
                    sweep = u.reg_read(x.UC_X86_REG_R9)
                    near, = read(u.reg_read(x.UC_X86_REG_RSP)+40, "Q")
                    casts.append((bool(near), a, b))
                for j, (normal, gap) in enumerate(((UP, clearance+(a[2]-1.25)), ((-1, 0, 0), wall-a[0]))):
                    if attached and candidate != j:
                        continue
                    approach = sum((p-q)*n for p, q, n in zip(a, b, normal))
                    for target, value in ((near, gap if near and gap <= .075 else None),
                                          (sweep, gap/approach if 0 < gap <= approach else None)):
                        if value is None:
                            continue
                        ptr, count = read(target+16, "Qi")
                        assert count < 8
                        point = [p-(gap+.25)*n if target == near else p+(q-p)*value-.25*n
                                 for p, q, n in zip(a, b, normal)]
                        put(ptr+64*count, "8fQi4xQi", *point, 0, *normal, value, phantom+0x20, -1,
                            body+j*0x400+0x20, -1)
                        put(target+24, "I", count+1)
            elif at == stub+64:
                ray = read(dst, "3f4x3f")
                if ray[2]-ray[5] < 2:
                    probes.append(ray)
                    if drop and k < 2:
                        u.reg_write(x.UC_X86_REG_RAX, 0)
                        return
                    put(dst+0x80, "Q", scene.world)
                    put(dst+48, "4f", *UP, 0)
                    put(dst+64, "f", .25)
                    u.reg_write(x.UC_X86_REG_RAX, 1)
                else:
                    f = fractions[len(rays)]
                    rays.append(ray)
                    if f is not None:
                        put(dst+64, "f", f)
                    u.reg_write(x.UC_X86_REG_RAX, int(f is not None))
            elif rva == 0x10c9ca0:
                checks.append(len(steps))
            elif rva == 0x1067e90:
                assert read(dst+48, "Q")[0] == body+0x420
                tests.append(len(steps))
            elif rva == 0x1098c90:
                steps.append(dict(input=read(c+0x90, "3f"), normal=read(c+0x110, "3f"),
                                  flags=read(c+0x218, "I")[0], surface=read(c+0x1a0, "I")[0]))
                if jumping:
                    steps[-1].update(mode=read(c+0x200, "ii"), fall=read(c+0x240, "ff"),
                                     pending=read(c+0x21c, "i")[0])
                if impulses:
                    steps[-1].update(impulse=impulse())
            elif rva == 0x106591f:
                steps[-1].update(position=read(phantom+0x120, "3f"), velocity=read(proxy+0x60, "3f"),
                                 old=read(proxy+0x70, "3f"), flagsAfter=read(c+0x218, "I")[0],
                                 finalNormal=read(c+0x110, "3f"), heights=read(orient+0x50, "4f"),
                                 anchors=[read(orient+16+i*16, "3f") for i in range(4)])
            elif rva == 0x6b21b0:
                events.append(read(dst, "3f"))
            else:
                if rva == 0x2f60c0:
                    put(dst, "I", 42 if worker and worker.feet else 123)
                    u.reg_write(x.UC_X86_REG_RAX, dst)
                elif rva in (0x2f5860, 0x685a30):
                    u.reg_write(x.UC_X86_REG_XMM0, bits(-500 if rva == 0x2f5860 else 100))
                else:
                    u.reg_write(x.UC_X86_REG_RAX, 0)
                u.reg_write(x.UC_X86_REG_RIP, stub+17)
        extra_hooks = (stub+144, base+0xb661d0, base+0xb6f9f0) if attached else ()
        if attached and not worker:
            extra_hooks += (base+0x1096bd0, base+0x1096df3)
        if dispatch:
            extra_hooks += tuple(base+r for r in (0x10dd570, 0xcc1d30, 0xcc2a58,
                                                  0xc97d30, 0xc9671b, 0xb669e4, 0xcc3320))
        for at in (stub+16, stub+64, *extra_hooks, *(base+r for r in (0x10c9ca0, 0x1067e90, 0x1098c90, 0x106591f,
                                                        0x6b21b0, 0x2f60c0, 0xcca610, 0xcc95d0, 0x2f5860, 0x685a30))):
            scene.hooks.append(u.hook_add(UC_HOOK_CODE, watch, begin=at, end=at))

        rng = random.Random(78275)
        def f32(value):
            return struct.unpack("<f", struct.pack("<f", value))[0]
        for i in range(28 if worker else 64 if penetrating else 80 if jumping else 128):
            drop = jumping and i >= (20 if worker else 64)
            clearance = f32(.05 + ((.5, 1, 2, 3)[i % 4] if drop else 0))
            wall = rng.choice((f32(.05), .125, .25, 1))
            if dispatch:
                wall += .625
            if drop:
                wall = 4
            top = rng.choice((1, 1.25, 1.5, 1.75, 2))
            if penetrating:
                # The initial manifold contains only the floor. Introduce
                # the overlapping ledge through the real caching phantom.
                wall = ((-.3, -.125, 0, .125, -.375, -.625, -.45)[i%7] if worker
                        else (-.3, -.375, -.5, -.625)[i%4])
                top = (1.625, 1.75, 1.875, 2)[i//4%4]
            stairs = i // 4 % 2 == 0
            flags = 0x101 | (1 << 20 if i % 7 == 0 else 0) | ((i % 4) << 25)
            if attached:
                flags |= 1 << 18
            put(c+0x218, "Iiffff", flags, 11, 0, .75, .065, 0)
            if impulses:
                put(c+0xa0, "4f", *ZERO, 0)
                put(c+0xd0, "4f", 1, -3, 5, 0)
                put(c+0x268, "I", i % 3)
            if jumping:
                put(c+0x90, "4f", *ZERO, 0)
                put(c+0x200, "ii", 0, 0)
                put(c+0x240, "ff", 0, 0)
                acrobatics = (0, .5, 1, 1.5)[i//8 % 4]
                put(c+0x230, "f", acrobatics)
                put(c+0x31e, "B", 0)
            put(c+0x110, "4f", *UP, 0)
            put(c+0x1a0, "I", 2)
            put(c+0x1c0, "4f", 0, 0, 0, 0)
            put(c+0x70, "4f", 0, -1, 0, 0)
            put(c+0x24c, "3f", 0, 0, .25)
            put(proxy+0x20, "QiiQiiQii", proxy+0x200, int(not drop), 8, proxy+0x500, 0, 8, proxy+0x600, 0, 8)
            put(proxy+0x200, "8fQi4xQi", 0, 0, .95, 0, *UP, .05, phantom+0x20, -1, body+0x20, -1)
            if dispatch:
                put(proxy+0x208, "f", 1.2)
                if i:
                    native.call(0x10dd460, c+0x350)
                    native.call(0x10dd3d0, c+0x350, 0)
            put(proxy+0x60, "8f", *ZERO, 0, *ZERO, 0)
            put(phantom+0xf0, "16f", 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 1.25, 0)
            if worker:
                # Initialize the cached anchors independently for each actor.
                # The first movement job may be blocked and the next may
                # reuse support without calling 10C9CA0 again.
                checks, steps = [], []
                native.call(0x10c9ca0, orient, c)
            for j in range(2):
                ptr, box = body+j*0x400, arena+0x4800+j*0x100
                put(ptr+0x20, "Q", box)
                put(ptr+0x40, "b7xB3xI", -32, 1, 1)
                put(ptr+0x2b8, "Q", ptr+0x300)
                put(ptr+0x310, "QHH", ptr+0x340, 0, 8)
                put(ptr+0x160, "B", 5)
                put(box, "Q8xQI", base+0x19e6e00, box+0x80, 4)
                put(box+0xa0, "I", 899511101 if stairs and j else 3741512247)
                put(box+0x20, "f12x4f", .025, .475, .975, .475, 0)
                put(ptr+0x170, "16f", 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, wall+.75, 0, top-.5, 0)
            if attached:
                attachment.close()
                live, lifecycle = {}, []
                spec, bodies, shapes = attach_world(native, scene, attachment, i, clearance, wall, top, dispatch)
                heap, = read(STUB+32, "Q")
                if worker:
                    # The graph allocator resets its cursor on activation.
                    # Keep the sweep and its initial agents below that cursor.
                    attachment.callback(setattr, native, "machine_scratch", native.machine_scratch)
                    native.machine_scratch = heap
                    worker.spec, worker.shapes = spec, shapes

                    def cache():
                        array, count = read(phantom+0x1a0, "QI")
                        return ([bodies.index(read(array+16*j+8, "Q")[0]-32) for j in range(count)],
                                read(phantom+0x1b0, "B")[0])

                    def save_cache():
                        from native_collector import snapshot
                        order, dirty = cache()
                        worker.row.update(order=order, dirty=dirty, history=snapshot(read, c+0x350, body, 0x400))
                    worker.cache, worker.save_cache = cache, save_cache
            for k in range(40 if worker else 36 if jumping else 10):
                if not worker:
                    put(STUB+32, "Q", heap if attached else native.machine_scratch)
                stores, agents, box_calls = [], [], []
                collectors, hits, caches, cores = [], [], [], []
                casts, steps, checks, rays, tests, events, probes = [], [], [], [], [], [], []
                fractions = [rng.choice((None, .1, .2, .375, .5)) for _ in range(4)]
                if worker:
                    height = (16, 32, 48, 64)[i % 4] if not drop and k == 4 else None
                    if drop and i >= 24 and k == 0:
                        height = 64
                    if height is not None:
                        native.call(0x10645e0, c, xmm1=height)
                    # The worker owns the call and fills the live observer lists.
                    extra = {}
                    if attached:
                        extra.update(stores=stores, agents=agents, hits=hits, caches=caches, lifecycle=lifecycle, cores=cores)
                        if not k:
                            extra["attached"] = spec
                    yield dict(scene=i, frame=k, wall=wall, top=top, stairs=stairs, flags=flags, cached=True, **extra,
                               jump=height, acrobatics=acrobatics, clearance=clearance, miss=drop and k < 2,
                               fractions=fractions, checks=checks, casts=casts, steps=steps, probes=probes,
                               rays=rays, tests=tests, events=events)
                    lifecycle = []
                    continue
                dt = rng.choice((.016, .033, .05, .075))
                move = (ZERO, ZERO, (3, 1, 0), (6, 0, 0), (4, -2, 0), ZERO, (1, 0, 0),
                        (6, 0, 0), (-5, 0, 0), ZERO)[k % 10]
                yaw = 0 if k < 4 else rng.choice((0, .3, -.75, 1.3))
                force = k == 0 or i % 3 == 0
                extra = {}
                if jumping:
                    height = (16, 32, 64, 80)[i//2 % 4] if k == 2 and not drop else None
                    if drop and i >= 72 and k == 0:
                        height = 64  # request without a supporting contact
                    if height is not None:
                        native.call(0x10645e0, c, xmm1=height)
                    if k >= 3:
                        move = (1, 0, 0) if i % 2 else ZERO
                    extra = dict(jump=height, acrobatics=acrobatics, clearance=clearance, miss=drop and k < 2)
                if impulses:
                    # Equal magnitude with opposite sign, shorter and longer
                    # offers, expiry during flight and the 10652CB boundary.
                    speed = (0, .008, .016, 8, 24, 32, 45, 70)[i % 8]
                    offers = {0: (speed, 0, 0, .16), 1: (-speed, 0, 0, .16),
                              2: (5, -12, 0, .125), 3: (0, 1, 0, .5),
                              6: (-12, 5, 2, .08), 14: (7, -4, -1, .06),
                              27: (0, 2, 0, dt), 29: (2, 3, 0, .145)}
                    offer = offers.get(k)
                    if offer:
                        put(arena+0xf00, "3f", *offer[:3])
                        native.call(0x1065f50, c, arena+0xf00, xmm2=offer[3])
                    if k == 1:
                        move = (.05 if i % 2 else .051, 0, 0)
                    if k == 29:
                        move, dt = (4, 2, 0), .075
                    extra.update(offer=offer, initial=impulse())
                put(frame, "8fB", dt, 0, 0, yaw, *move, 1, force)
                if step:
                    clock = (.016, .025, .05, .125)[(i+k) % 4]
                    inputs, calls = step(frame, clock)
                    extra.update(clock=clock, inputs=inputs, calls=calls, outputZ=read(c+0x98, "f")[0])
                else:
                    native.call(0x1064d20, c, frame, limit=1000000)
                if impulses:
                    extra.update(remaining=impulse(), center=read(c+0xd0, "3f"), pushes=read(c+0x268, "I")[0])
                if attached:
                    if dispatch:
                        heap, = read(STUB+32, "Q")
                        extra.update(hits=hits, caches=caches, lifecycle=lifecycle)
                        if penetrating:
                            extra["cores"] = cores
                        lifecycle = []
                    array, count = read(phantom+0x1a0, "QI")
                    order = [bodies.index(read(array+16*j+8, "Q")[0]-32) for j in range(count)]
                    extra.update(stores=stores, agents=agents, boxCalls=box_calls, order=order,
                                 dirty=read(phantom+0x1b0, "B")[0])
                    if not k:
                        extra["attached"] = spec
                assert len(events) == 1
                if jumping:
                    extra.update(impact=bool(read(c+0x218, "I")[0] & 128))
                else:
                    assert read(c+0x200, "i")[0] == 0
                yield dict(scene=i, frame=k, wall=wall, top=top, stairs=stairs, flags=flags, dt=dt, move=move,
                           **extra, yaw=yaw, force=force, fractions=fractions, checks=checks, casts=casts, steps=steps,
                           probes=probes, rays=rays, tests=tests, event=events[0], actor=read(actor+0x54, "3f"),
                           basis=read(phantom+0xf0, "3f4x3f4x3f"), tilt=read(c+0x24c, "3f"),
                            timers=read(c+0x224, "3f"), material=read(c+0x304, "II"))
        if dispatch and not worker:
            native.call(0x10dd460, c+0x350)
    finally:
        attachment.close()
        for at, value in saved:
            u.mem_write(at, value)


def attach_cache(native, scene, stack, seed):
    """Unlocked world, typed listener, actual sweep and persistent cache.
    The fixture supplies the agent factory and lifecycle callbacks."""
    from native_sweep import sweep
    u, base, put = native.u, native.base, native.movement.put
    phantom, read = scene.phantom, scene.read
    bounds = [-8]*3+[8]*3
    grid = [[8]*3, [8]*3, [134209536]*3]
    a = stack.enter_context(sweep(native, bounds, grid))
    world, group, inputs, dispatch, agent, cache = (a+j for j in (0x1000, 0x2000, 0x2800, 0x4000, 0x7000, 0x7800))
    stack.callback(put, base+0x21a3e00, "Q", read(base+0x21a3e00, "Q")[0])
    put(base+0x21a3e00, "Q", group)
    native.call(0x107cbd0, group, limit=120000)
    put(group+0x10, "Q", base+0x1a82618)
    put(world+0x88, "Q", a)
    put(world+0xc8, "QQ", inputs, group)
    put(world+0x418, "II", 64, 64)
    put(world+0xa0, "Q", world+0x500)
    put(world+0x500+8*(2*8+1), "Q", world+0x800)
    put(world+0x800, "Q", base+0x19f4f98)
    tolerance = (.01, .04, 0, .125)[seed%4]
    put(inputs, "Q8xf", dispatch, tolerance)
    for j, vector in enumerate(grid):
        put(inputs+0x30+j*16, "4f", *vector, 0)
    put(dispatch+0xab0, "Q", scene.stub+160)
    u.mem_write(scene.stub+160, b"\x48\xb8"+struct.pack("<Q", agent)+b"\xc3")
    u.mem_write(scene.stub+144, b"\xc3\xc3")
    put(agent, "Q", agent+8)
    put(agent+8+0x28, "Q8xQQ", scene.stub+144, scene.stub+145, scene.stub+145)
    put(phantom, "Q8xQ", base+0x19f4688, world)
    put(phantom+0x49, "b2xI", -36, 0xc001e)
    put(phantom+0x1a0, "QiiB", cache, 0, 64, 0)
    spec = dict(bounds=bounds, grid=grid, tolerance=tolerance, filter=0xc001e, race=0, proxy=True,
                world=False, shapes=[], boxes=True)
    return spec, a, world, inputs, agent


def attach_world(native, scene, stack, seed, clearance, wall, top, dispatch=None):
    """A solid floor and ledge with native agents, or the plane control
    with twelve extra candidates for traversal and orientation queries."""
    base, put = native.base, native.movement.put
    spec, a, world, inputs, _ = attach_cache(native, scene, stack, seed)
    if dispatch:
        spec.update(epsilon=(.001, .01, .05)[seed%3], iterations=(1, 4, 8)[seed//3%3])
        put(inputs+0x90, "Q", inputs+0x100)
        put(inputs+0x100, "fi", spec["epsilon"], spec["iterations"])
        put(inputs, "Q", dispatch)
        put(world+0xd8, "Q", dispatch)
    phantom, read = scene.phantom, scene.read
    capsule = read(phantom+0x20, "Q")[0]
    put(capsule, "Q", base+0x19e7248)
    bodies, shapes = [], []
    for j in range(-1, 2 if dispatch else 14):
        if j == -1:
            obj, shape, transform = phantom, capsule, phantom+0xf0
            put(obj+40, "I", 0xffffffff)
        else:
            obj = scene.body+j*0x400 if j < 2 else a+0x8000+j*0x100
            shape = read(obj+32, "Q")[0] if j < 2 else obj+192
            transform = obj+0x170 if j < 2 else obj+128
            if j == 0:
                center, half = (0, 0, .75-clearance), (6, 6, .475)
            elif j == 1:
                center, half = (wall+.75, 0, top-.5), (.475, .975, .475)
            else:
                center = ((j%4-1.5)*.28, (j//4-1.5)*.39, 1.22+.07*((j+seed)%7))
                half = (.115, .16, .08)
            mask = 1 if j < 2 else 0x90000 | (1, 2, 43, 0x4001)[j%4]
            put(shape, "Q", base+0x19e6e00)
            put(shape+0x18, "I4xf12x3f", 4, .025, *half)
            # 1067DF5 consumes the key copied by the contact collector.
            # Zero routes to a keyed shape, even for an ordinary root box.
            put(obj+32, "QI4xQ", shape, 0xffffffff, transform)
            put(obj+0x40, "b7xBb2xI", -32, 1, -36, mask)
            put(transform, "16f", 1,0,0,0, 0,1,0,0, 0,0,1,0, *center,0)
            bodies.append(obj)
            shapes.append(shape)
            spec["shapes"].append((mask, read(transform, "3f4x3f4x3f4x3f"), (*half, .025)))
        native.call(0xb3b840 if j == -1 else 0xb37190, shape, transform, 0, a+0x200, xmm2=spec["tolerance"]*.5)
        put(a+0x3000, "Qii", a+0x3010, 0, 64)
        native.call(0xc08250, a, obj+0x44, a+0x200, a+0x3000)
    native.call(0xb57710, world, phantom, 1, limit=200000)
    return spec, bodies, shapes
