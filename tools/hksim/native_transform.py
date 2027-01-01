"""BSTransformDeltaEvent and the bIsSynced branch of Actor movement, 1.7.104."""
import math
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_movement import bits
from native_tracks import IDENTITY, Tracks, transform as track


def synced(native, publish=False, managed=False, selection=False, embedded=False, feedback=False, actions=False,
           prepared=False, scheduled=False, ordinary=False, physical=None, ragdoll=False, gates=False, feet=False,
            registration=False, powered=False):
    """Supply graph query services and event transforms. Execute the whole
    6B1AB0 sink, then 67C380 through the call to Actor slot +640."""
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1840000
    u.mem_map(arena, 0x5000)
    actor, process, middle, high, controller, graph, cell, event, stubs, strings, player = (
        arena+i for i in (0, 0x400, 0x600, 0xa00, 0x1000, 0x1500, 0x1600, 0x1700, 0x2000, 0x2400, 0x3000))
    if physical:
        controller = physical.controller
    put(actor, "Q", base+0x191b548)
    put(actor+0x1a, "B", 0x3e)
    put(actor+0x38, "Q", graph)
    put(actor+0x60, "QQ", cell, cell)
    put(actor+0xd0, "Q", base+0x191c0d0)
    put(actor+0xf8, "Q", process)
    put(actor+0x148, "Q", arena+0x1800)
    put(arena+0x1808, "Q", actor)  # 792040: no registered flight movement handler
    put(process+8, "QQ", middle, high)
    put(middle+0x250, "Q", controller)
    put(cell+0x44, "B", 7)
    put(cell+0x28, "B", 16)
    put(strings+0x578, "Q", base+0x1804388)
    put(graph+0x10, "Q", stubs+16)  # no secondary graph-manager work
    put(graph+0x90, "Q", stubs+1)
    u.mem_write(stubs, b"\xc3"*16+b"\x31\xc0\xc3")
    saved = [(base+at, bytes(u.mem_read(base+at, 8))) for at in
             (0x3230778, 0x17c8e38, 0x17c8e70, 0x17c8e68, 0x17c8440)]
    put(base+0x3230778, "Q", player)
    for j, at in enumerate((0x17c8e38, 0x17c8e70, 0x17c8e68)):
        put(base+at, "Q", stubs+2+j)

    def floats(at, count):
        return struct.unpack(f"<{count}f", u.mem_read(at, 4*count))

    def flags():
        return struct.unpack("<I", u.mem_read(controller+0x218, 4))[0]

    queries = []
    delivered = []
    schedule = None
    wrapper, world, output, sinks = (arena+i for i in (0x4000, 0x4300, 0x4400, 0x4600))
    setup, pose, alternate = (arena+i for i in (0x4700, 0x4800, 0x4900))
    if publish:
        tracks = Tracks(native, [IDENTITY])
        put(wrapper+0x10, "Q8xI", sinks, 1)
        put(sinks, "Q", actor+0xd0)
        put(wrapper+0x148, "Q", world)
        put(wrapper+0x110, "Q", setup)
        put(wrapper+0x150, "Q", pose)
        put(wrapper+0x220, "QQ", output, alternate)
        tracks.output(alternate, [IDENTITY]*3)
        put(base+0x17c8440, "Q", stubs+32)
        u.mem_write(stubs+32, b"\xb8\x03\0\0\0\xc3")  # fixed thread ID

    def publish_world(i, step, j):
        # BCC7E0, zero or one requested pose bone. Change only track 1 between
        # passes, restoring the previous character transform and actor sink.
        t = i*8+step+j
        v = (math.sin(.31*t), math.cos(.72*t), math.sin(.49*t), math.cos(.22*t))
        length = math.sqrt(sum(x*x for x in v))
        current = [i*.5+step, j*3-.15*i, step*.34, 0, *(x/length for x in v), 1, 1, 1, 0]
        if t % 11 == 0:
            current = floats(world, 12)
        previous = floats(world, 12)
        prior = bytes(u.mem_read(high+0x418, 24))
        old_flags = flags()
        delivered.clear()
        bone = track(1, .2, 1)
        for extracted in (IDENTITY, track(12, .7, t % 3)):
            put(world, "12f", *previous)
            u.mem_write(high+0x418, prior)
            put(controller+0x218, "I", old_flags)
            tracks.output(output, [current, extracted, bone])
            u.mem_write(pose, bytes(48))
            native.call(0xbcc7e0, wrapper, i % 2)
            assert bytes(u.mem_read(pose, 48)) == (struct.pack("<12f", *bone) if i % 2 else bytes(48))
            assert not any(u.mem_read(wrapper+0x58, 9))
        assert len(delivered) == 2 and delivered[0] == delivered[1] and delivered[0][12] == 1
        return dict(previous=previous, current=floats(output+80, 12), character=floats(world, 12),
                    transform=delivered[0][:12])

    def service(u, at, size, _):
        if at == base+0x6b61c0:
            assert u.reg_read(x.UC_X86_REG_RCX) == actor+0x38 and u.reg_read(x.UC_X86_REG_RDX) == strings+0x578
            queries.append(at)
        elif at == base+0x6b1ab0:
            assert u.reg_read(x.UC_X86_REG_RCX) == actor+0xd0
            source = u.reg_read(x.UC_X86_REG_R8)
            data = floats(u.reg_read(x.UC_X86_REG_RDX), 13)
            if managed:
                delivered.append((source, data[:12]))
            else:
                assert source == wrapper+0x10
                delivered.append(data)
        elif at == stubs+1:
            assert u.reg_read(x.UC_X86_REG_RCX) == actor+0x38 and u.reg_read(x.UC_X86_REG_RDX) == strings+0x578
            put(u.reg_read(x.UC_X86_REG_R8), "B", 1)
            queries.append(at)
            u.reg_write(x.UC_X86_REG_RAX, 1)
        elif at == stubs+2:
            a, b = [struct.unpack("<f", struct.pack("<I", u.reg_read(r) & 0xffffffff))[0]
                    for r in (x.UC_X86_REG_XMM0, x.UC_X86_REG_XMM1)]
            u.reg_write(x.UC_X86_REG_XMM0, bits(math.atan2(a, b)))
        elif at in (stubs+3, stubs+4):
            v, = struct.unpack("<d", struct.pack("<Q", u.reg_read(x.UC_X86_REG_XMM0) & (2**64-1)))
            u.reg_write(x.UC_X86_REG_RAX, int(math.isnan(v) if at == stubs+3 else math.isfinite(v)))
        else:
            u.reg_write(x.UC_X86_REG_RAX, strings if at == base+0x1544f0 else 0)
            u.reg_write(x.UC_X86_REG_RIP, stubs)

    hooks = [u.hook_add(UC_HOOK_CODE, service, begin=at, end=at) for at in
             [*(stubs+j for j in range(1, 5)), base+0x1544f0, base+0x6abb10,
              base+0xce3250, base+0xce3510, base+0x1573e0]]
    if not (selection or embedded or ragdoll):
        # Isolated synchronized branch, irrespective of actor policy.
        hooks.append(u.hook_add(UC_HOOK_CODE, service, begin=base+0x687c20, end=base+0x687c20))
    try:
        if ragdoll and managed:
            yield from ragdoll_manager(native, actor, process, middle, high, stubs, gates or feet or registration or powered,
                                        feet, registration or powered, powered)
            return
        if ragdoll:
            yield from ragdoll_events(native, actor, process, middle, high, event, stubs)
            return
        if publish or managed:
            hooks.append(u.hook_add(UC_HOOK_CODE, service, begin=base+0x6b1ab0, end=base+0x6b1ab0))
        if publish:
            # BCAE00: world and nonempty ragdoll chain skip publication.
            put(wrapper+0x238, "Q", setup)
            put(wrapper+0xf0, "Q", setup)
            put(setup+0x88, "Q", setup)
            put(setup+0x10, "Q", setup)
            put(setup, "Q", setup)
            put(world, "12f", *IDENTITY)
            tracks.output(output, [track(2, .5), IDENTITY, IDENTITY])
            native.call(0xbcc7e0, wrapper, 0)
            assert not delivered and floats(world, 12) == tuple(IDENTITY)
            put(wrapper+0x238, "Q", 0)
            put(wrapper+0xf0, "Q", 0)
        u.ctl_remove_cache(base+0x67c380, base+0x67d150)
        if selection:
            from native_selection import routes
            yield from routes(native, actor, process, middle, high, controller, strings)
            return
        if embedded:
            from native_manager import references
            assert managed
            put(actor+0x38, "Q", base+0x191bec0)
            put(middle+0x1b0, "Q", graph)
            put(strings+0x578, "Q", strings+0x680)
            put(strings+0x670, "I", 0x7fff)
            u.mem_write(strings+0x680, b"bIsSynced\0")
            if actions:
                from native_actions import layouts
                action_layouts = list(layouts())
                if prepared:
                    from native_movt import layouts as movement_layouts
                    profiles = list(movement_layouts(True))
            if not feedback:
                hooks.append(u.hook_add(UC_HOOK_CODE, service, begin=base+0x6b61c0, end=base+0x6b61c0))
        for i in range(0, 252, 9 if managed else 1):
            interval = .0625 if physical and i//9 % 3 == 2 else .03125
            if managed:
                from native_pump import schedule as graph_schedule
                config = dict(actor=actor, first=i % 2, mask=i % 4, mute=False, jobs=bool(i % 2),
                              shared=False, limits=[100, 100], payloads=None)
                if embedded:
                    config.update(references=references(4+i % 12), carry=i % 4 < 2,
                                  loop=i % 4 in (1, 2))
                    put(graph, "QI4xI", graph+64, 1, 0)
                    if feedback:
                        config.update(feedback=(middle, high, strings), seed=i//9, carry=True)
                        if actions:
                            layout = action_layouts[i//9 % len(action_layouts)]
                            config.update(actions=layout["actions"], notify=layout["notify"])
                            if prepared:
                                profile = profiles[i//9 % len(profiles)]
                                config.update(profile, prepared=True, jobs=True, scheduled=scheduled, ordinary=ordinary,
                                              physical=physical)
                                if physical and physical.feet:
                                    from native_scene_foot import live_config
                                    config.update(live_config(i//9, True), feet=i//9)
                                    if physical.solid:
                                        # Match the synthetic rig to the proxy's +C0 offset.
                                        for hip in config["rig"][1::3]:
                                            hip[2] = 38
                config["interval"] = interval
                schedule = graph_schedule(native, 900, interval, .35, False, False, config)
            put(world, "12f", *IDENTITY)
            put(actor+0x48, "3f", (-1.4, .4, 1.5, 0)[i%4], .23, (0, .87, 5.98)[i//4 % 3])
            put(controller+0x24c, "ff", -.4, .1)
            put(high+0x418, "6f", -.5, .25, .75, .125, -.2, .4)
            put(middle+0xb0, "6f", 0, 0, 0, 0, .375, 0)
            put(middle+0x2a8, "f", 11)
            put(controller+0x218, "I", 0)
            sit, fly = i//7 % 9, i % 7
            if ordinary:
                fly = 5 if i % 2 else 0
            if prepared and i < 99:
                sit = 0
            life = (sit+fly) % 9 if i >= 126 else 0
            knock = (1, 2, 3, 4, 5, 7)[i % 6] if i >= 189 else 0
            state = sit << 14 | fly << 18 | life << 21 | knock << 25
            if physical:
                state &= ~0x3c000  # standing
            put(actor+0xc8, "I", state)
            for step in range(40 if managed else 8):
                dt = interval if managed else (1/30, .117, .55)[(step+i) % 3]
                no_sim = not ordinary and (step % 8 in (1, 2, 5)) != (i//63 % 2 == 1)
                blocked = step % 8 == 4 or (step == 0 and i % 2 == 0)
                veto = (i+step) % 7 == 0
                pending = flags() & 64 if scheduled else 0
                if physical:
                    physical.prepare(step)
                else:
                    put(controller+0x218, "I", (int(no_sim) << 17) | pending)
                put(process+0x137, "B", blocked)
                put(controller+0x31d, "B", veto)
                put(controller+0x314, "I", 1)
                angles, tilt = floats(actor+0x48, 3), floats(controller+0x24c, 2)
                before = floats(high+0x418, 6)
                previous = (*floats(middle+0xb0, 6), floats(middle+0x2a8, 1)[0])
                events = []
                extra = {}
                if managed:
                    delivered.clear()
                    sources = config["sources"] = (step//2+i) % 4
                    row = next(schedule)
                    assert delivered == [(0x1850010+0x10000*k, event)
                                         for k, event in enumerate(row["events"]) if sources & (1 << k)]
                    extra = dict(sources=sources, inputs=row["inputs"], selected=row["selected"],
                                 mask=row["mask"], updates=row["updates"])
                    if feedback:
                        extra.update(feedback=row["feedback"], muted=row["muted"])
                        if prepared:
                            extra.update(movt=row["movt"], requested=row["requested"])
                            if row["feedback"]["ran"]:
                                extra.update({key: row[key] for key in ("counts", "poses", "worlds")})
                                if physical and physical.feet:
                                    extra.update({key: row[key] for key in ("locals", "feet", "eye")})
                            if not step:
                                extra.update(profile=profile, tags=profile["tags"])
                                if physical and physical.feet:
                                    extra.update({key: config[key] for key in ("writers", "bones", "rig", "narrow")})
                        if actions:
                            extra.update(action=row["action"])
                            if row["feedback"]["ran"]:
                                extra.update({key: row[key] for key in ("pending", "states", "passes", "sent")})
                            if not step:
                                extra.update(actions=config["actions"], notify=config["notify"])
                        if step == 0:
                            extra.update(references=config["references"], attached=i % 2)
                    elif embedded:
                        if step == 0:
                            # Attach the real getter to one live wrapper. Name
                            # table and word addresses persist across graph jobs.
                            w = 0x1850000+(i % 2)*0x10000
                            project, behavior = struct.unpack("<QQ", u.mem_read(w+0x200, 16))
                            slots, = struct.unpack("<Q", u.mem_read(behavior+0xd8, 8))
                            values, = struct.unpack("<Q", u.mem_read(slots+16, 8))
                            put(graph+0x28, "Q", w)
                            put(project+0x7c, "I", 1)
                            put(project+0x88, "Q", graph+128)
                            put(project+0x98, "Q", graph+96)
                            put(graph+96, "Qi4xQ", strings+0x680, 1, graph+128)
                            put(slots+24, "I", 2)
                            extra.update(references=config["references"], attached=i % 2)
                        # The manager update has completed. Toggle its attached
                        # slot with the actor's independent manager handle null.
                        active = step % 7 != 3
                        put(values+4, "i", active)
                        extra.update(active=active, muted=row["muted"])
                for j in range(0 if managed else (1, 1, 0, 2, 1, 1, 1, 0)[step]):
                    if publish:
                        events.append(dict(publish_world(i, step, j), stored=floats(high+0x418, 6), flags=flags()))
                        continue
                    k = (step+i+j) % 6
                    xyz = ((0, 0, 0), (1e-6, 0, 0), (0, 0, -.2), (-.75, 4, .5),
                           (1, -3, .7), (0, 1.01e-6, 0))[k]
                    rx, ry, rz = ((0, 0, .25), (.27, -.5, -.8), (-.4, .6, .13))[k % 3]
                    native.call(0xedf900, event, xmm1=rz, xmm2=rx, xmm3=ry)
                    put(event+0x24, "4f", *xyz, 1)
                    native.call(0x6b1ab0, actor+0xd0, event)
                    events.append(dict(transform=floats(event, 12), stored=floats(high+0x418, 6), flags=flags()))
                if scheduled:
                    if ordinary:
                        extra["post"] = row["feedback"]["update"]["post"]
                    if physical:
                        extra["physics"] = physical.snapshot()
                    yield dict(**extra, start=step == 0, angles=angles, tilt=tilt, dt=dt, noSim=no_sim, blocked=blocked,
                               veto=veto, state=state, before=before, previous=previous, pendingTilt=bool(pending),
                               stored=floats(high+0x418, 6), flags=flags(), final=floats(actor+0x48, 3),
                               finalTilt=floats(controller+0x24c, 2), displacement=row["feedback"]["update"]["displacement"],
                               process=(*floats(middle+0xb0, 6), floats(middle+0x2a8, 1)[0]))
                    continue
                queries.clear()
                u.reg_write(x.UC_X86_REG_RSP, native.stack)
                u.reg_write(x.UC_X86_REG_RCX, actor)
                u.reg_write(x.UC_X86_REG_XMM1, bits(dt))
                u.emu_start(base+0x67c380, base+0x67d142, count=50000)
                assert u.reg_read(x.UC_X86_REG_RIP) == base+0x67d142
                if embedded and not feedback:
                    assert queries in ([], [base+0x6b61c0])
                    extra["queried"] = bool(queries)
                elif not feedback:
                    assert queries == [stubs+1]
                assert u.reg_read(x.UC_X86_REG_RCX) == actor
                yield dict(**extra, start=step == 0, angles=angles, tilt=tilt, dt=dt, noSim=no_sim, blocked=blocked,
                           veto=veto, state=state, before=before, previous=previous, events=events,
                           stored=floats(high+0x418, 6), flags=flags(), final=floats(actor+0x48, 3),
                           finalTilt=floats(controller+0x24c, 2), displacement=floats(u.reg_read(x.UC_X86_REG_R8), 3),
                            process=(*floats(middle+0xb0, 6), floats(middle+0x2a8, 1)[0]))
            if managed:
                schedule.close()
    finally:
        if schedule is not None:
            schedule.close()
        u.ctl_remove_cache(base+0x67c380, base+0x67d150)
        for hook in hooks:
            u.hook_del(hook)
        for at, value in saved:
            u.mem_write(at, value)
        u.mem_unmap(arena, 0x5000)


def ragdoll_events(native, actor, process, middle, high, event, stubs):
    """6B1D94: any wrapper's ragdoll predicate, then the selected character."""
    from contextlib import ExitStack
    from native_proxy import proxy_scene
    from native_stride import attach_world
    u, base, put = native.u, native.base, native.movement.put
    manager, array = actor+0x3100, actor+0x3200
    wrappers = [actor+0x3400+i*0x400 for i in range(2)]
    put(actor+0x38, "Q", base+0x191bec0)
    put(manager+8, "I", 17)
    put(base+0x17c8440, "Q", stubs+32)
    u.mem_write(stubs+32, b"\xb8\x03\0\0\0\xc3")
    with proxy_scene(native, True) as scene, ExitStack() as stack:
        c, p, phantom, get = scene.controller, scene.proxy, scene.phantom, scene.read
        put(c+0xc0, "4f", .125, -.25, .375, 0)
        put(scene.table+0x138, "Q", stubs+16)
        for j in range(2):
            put(scene.body+j*0x400+32, "Q", scene.arena+0x5500+j*256)

        def watch(u, at, size, _):
            rcx = u.reg_read(x.UC_X86_REG_RCX)
            if at == base+0xbd3660:
                row["visits"].append(wrappers.index(rcx))
            elif at == base+0xbd3000:
                row["read"] = wrappers.index(rcx)
            elif at == base+0xb6f9f0:
                row["stores"].append(get(u.reg_read(x.UC_X86_REG_RDX), "3f4x3f"))
            else:
                row["writes"].append(at-base)
        for r in (0xbd3660, 0xbd3000, 0xb6f9f0, 0x1098800, 0x2f0e20, 0x2f0ef0):
            scene.hooks.append(u.hook_add(UC_HOOK_CODE, watch, begin=base+r, end=base+r))
        for i in range(1024):
            row = dict(visits=[], read=None, stores=[], writes=[])
            if not i%32:
                stack.close()
                basis = ((1,0,0,0,1,0,0,0,1), (0,1,0,-1,0,0,0,0,1),
                         (.6,.8,0,-.64,.48,.6,.48,-.36,.8))[i//32%3]
                put(phantom+0xf0, "3f4x3f4x3f4x3f4x", *basis, 0, 0, 1.25)
                row["initial"] = get(phantom+0xf0, "3f4x3f4x3f4x3f")
                spec, bodies, _ = attach_world(native, scene, stack, i//32, .05, .125, 1.5)
                row["world"] = spec
            selected, mask = i%2, i//2%4
            available, controlled = i%17 != 0, i%7 != 3
            null = i//8%2 if i%13 == 4 else -1
            inline = i%11 == 3
            count = 1 if inline else 2
            if inline:
                selected = 0
            put(manager+0x40, "I4xQI", 0x80000001 if inline else 2, array, count)
            put(manager+0xb0, "I", selected)
            put(middle+0x1a8, "Q", manager if available else 0)
            put(middle+0x250, "Q", c if controlled else 0)
            characters = []
            for j, w in enumerate(wrappers[:count]):
                put((manager+0x48 if inline else array)+8*j, "Q", 0 if j == null else w)
                put(w, "Q", base+0x1a07d78)
                put(w+0xf0, "Q", w+0x200)
                put(w+0x288, "Q", w+0x300 if mask & (1 << j) else 0)
                put(w+0x148, "Q", w+0x180)
                t = i+23*j
                q = (math.sin(.31*t), math.cos(.72*t), math.sin(.49*t), math.cos(.22*t))
                put(w+0x180, "12f", (t%7-3)*14, (t%9-4)*8, (35,75,105,165)[t%4], 0,
                    *q, .875, 1, 1.25, 0)
                characters.append(None if null == j else get(w+0x180, "12f"))
            life, knock = (0,1,2,3,4,5,6,7,8)[i//8%9], (0,1,6,7)[i//72%4]
            flag4, flag31 = i//17%2, i%19 == 3
            blocked = i%5 == 2
            flags = 129 | ((i%3 == 2) << 17)
            put(actor+0xc8, "II", life << 21 | knock << 25, flag4 << 4)
            put(actor+0xe8, "I", flag31 << 31)
            put(actor+0x48, "6f", .125, .25, 1.5, 12, 21, 33)
            put(process+0x137, "B", blocked)
            put(high+0x418, "6f", -.5, .25, .75, .125, -.2, .4)
            put(c+0x218, "I", flags)
            put(c+0x24c, "ff", -.4, .1)
            put(c+0x240, "ff", 77, 9)
            put(p+0x60, "8f", 7, 8, 9, 0, 4, 5, 6, 0)
            put(p+0x28, "I", 1)
            native.call(0xedf900, event, xmm1=(i%9-4)*.35, xmm2=(i%5-2)*.27, xmm3=-.5)
            put(event+0x24, "4f", -.75, 4, .5*(i%7-3), 1)
            native.call(0x6b1ab0, actor+0xd0, event, limit=200000)
            assert get(manager+8, "I") == (17,)
            visits = []
            if available:
                for j, character in enumerate(characters):
                    if character:
                        visits.append(j)
                        if mask & (1 << j):
                            break
            assert row["visits"] == visits
            ptr, n = get(phantom+0x1a0, "QI")
            order = [bodies.index(get(ptr+16*j+8, "Q")[0]-32) for j in range(n)]
            yield dict(**row, selected=selected, mask=mask, available=available, characters=characters,
                       controlled=controlled, life=life, knock=knock, flag4=bool(flag4), flag31=flag31,
                       blocked=blocked, flags=flags, after=get(c+0x218, "I")[0], event=get(event, "12f"),
                       actor=get(actor+0x48, "6f"), tilt=get(c+0x24c, "ff"), stored=get(high+0x418, "6f"),
                       phantom=get(phantom+0x120, "3f"), order=order, velocity=get(p+0x60, "3f"),
                       previous=get(p+0x70, "3f"), contacts=get(p+0x28, "I")[0], fall=get(c+0x240, "ff"))


def ragdoll_manager(native, actor, process, middle, high, stubs, gates, feet, registration, powered):
    """Observe the selected character inside each live transform subscriber."""
    from contextlib import closing
    from native_manager import references, schedule
    from native_proxy import proxy_scene
    u, base, put = native.u, native.base, native.movement.put
    put(actor+0x38, "Q", base+0x191bec0)
    with proxy_scene(native, True) as scene:
        c, phantom, get = scene.controller, scene.phantom, scene.read
        put(c+0xc0, "4f", .125, -.25, .375, 0)
        put(scene.table+0x138, "Q", stubs+16)
        put(middle+0x250, "Q", c)

        def watch(u, at, size, _):
            if at == base+0xbd3000:
                wrapper = u.reg_read(x.UC_X86_REG_RCX)
                deliveries[-1]["read"] = get(get(wrapper+0x148, "Q")[0], "12f")
            elif at == base+0x6b1ab0:
                slot = (u.reg_read(x.UC_X86_REG_R8)-0x1850010)//0x10000
                deliveries.append(dict(slot=slot, event=get(u.reg_read(x.UC_X86_REG_RDX), "12f")))
            else:
                deliveries[-1].update(actor=get(actor+0x48, "6f"), tilt=get(c+0x24c, "ff"),
                                      phantom=get(phantom+0x120, "3f"), stored=get(high+0x418, "6f"),
                                      flags=get(c+0x218, "I")[0])
        for r in (0x6b1ab0, 0xbd3000, 0x6b1f8f):
            scene.hooks.append(u.hook_add(UC_HOOK_CODE, watch, begin=base+r, end=base+r))
        guarded = powered in ("guarded","guardedContinuous")
        rebased = guarded or powered == "rebased"
        grouped = rebased or powered == "grouped"
        filtering = powered == "filterRetry"
        retry = filtering or powered == "retry"
        pressure = retry or powered == "pressure"
        failed_moves = powered == "failedMoves"
        shared_moves = powered == "sharedMoves"
        queued_moves = failed_moves or powered == "queuedMoves"
        sleeping = grouped or pressure or queued_moves or shared_moves or powered in ("sleeping","sleepingSupport","sleepingInternal","sleepingBridge","sleepingPair","sleepingSeparate","movedSleep")
        reports = powered == "reports"
        moving = powered == "moving"
        limited = moving or powered == "limited"
        callbacks = limited or powered == "callbacks"
        storage = powered == "constraintStorage"
        separate = grouped or powered in ("separate","sleepingSeparate")
        sleeping_pair = powered == "sleepingPair"
        warm = separate or sleeping_pair or powered in ("warm","sleepingBridge")
        mixed = storage or warm or powered in ("mixedContacts","joinedMixed","sleepingInternal")
        joined = warm or powered in ("joined","joinedMixed")
        internal = joined or mixed or powered == "internal"
        impacts = internal or powered == "impacts"
        responses = powered == "responses"
        edits = responses or powered == "edits"
        gsk = powered == "gskSupport"
        moved = queued_moves or shared_moves or powered in ("movedRigs","movedSleep")
        continuous_sweep = moved or gsk or pressure or powered in ("continuousLinks","continuousSupport","guardedContinuous")
        capsules = moved or gsk or pressure or impacts or edits or powered in ("capsules","sleepingSupport","continuousSupport")
        articulated = capsules or powered == "articulated"
        cluster = articulated or powered == "cluster"
        discover = cluster or powered == "discovery"
        body_links = powered in ("links","continuousLinks") or discover
        sweep = powered == "sweep" or body_links
        refit = powered == "refit" or sweep
        growing = powered == "growing"
        changing = powered == "changing" or growing or refit
        patches = powered == "patches" or callbacks or changing
        if reports or patches or sleeping:
            powered = "joint"
        for k in range(12 if reports or patches else 24):
            config = dict(actor=actor, middle=middle, first=k%2, mask=k%4, mute=False, jobs=bool(k%2),
                          shared=False, limits=[100, 100], payloads=None, references=references(4+k%12),
                          carry=bool(k & 2), loop=bool(k & 1))
            if gates:
                config.update(bones=4, mute=True)
            if registration:
                config.update(registration=k, loop=False)
            if powered:
                config.update(powered=[(k+i)%5 for i in range(4)])
                if powered in ("motors", "hinges", "rigid", "release", "timed", "free", "joint"):
                    config.update(forces=[(0, 7.3, 21, 40)[(k+i)%4] for i in range(4)])
                    config["hinges"] = powered != "motors"
                if powered in ("rigid", "release", "timed", "free", "joint"):
                    config["rigid"] = [dict(kind="rigid", indices=None,
                        values=[.17, .05*i, .4, .3, .11, 1.4, 1.8, .2, 1, .5, .03, .1, (.125, 0, .04, .5)[i]])
                        if k%3 == 0 or (k+i)%2 == 0 else None for i in range(4)]
                if powered in ("release", "timed", "free", "joint"):
                    config.update(release=(.03125, .0625, .25, .5)[k%4], mute=False,
                                  timed=powered != "release", integrate=powered in ("free", "joint"))
                    if powered == "joint":
                        config["joint"] = True
                        config["sleeping"] = sleeping
                        config["sleepingPair"] = sleeping_pair
                        config["grouped"] = grouped
                        config["rebased"] = rebased
                        if guarded: config["guarded"] = True
                        if pressure: config["pressure"] = True
                        if retry: config["retry"] = True
                        if filtering: config["filtering"] = True
                        config["reports"] = reports
                        config["patches"] = patches
                        config["callbacks"] = callbacks
                        config["limited"] = limited
                        config["moving"] = moving
                        config["changing"] = changing
                        config["growing"] = growing
                        config["refit"] = refit
                        config["sweep"] = sweep
                        config["continuousSweep"] = continuous_sweep
                        if gsk: config["gsk"] = True
                        if moved: config["moved"] = True
                        if queued_moves: config["queuedMoves"] = True
                        if failed_moves: config["failedMoves"] = True
                        if shared_moves: config["sharedMoves"] = True
                        config["bodyLinks"] = body_links
                        config["discovery"] = discover
                        config["cluster"] = cluster
                        config["articulated"] = articulated
                        config["capsules"] = capsules
                        config["impacts"] = impacts
                        config["internal"] = internal
                        config["joined"] = joined
                        config["warm"] = warm
                        config["separate"] = separate
                        config["mixedContacts"] = mixed
                        config["constraintStorage"] = storage
                        config["edits"] = edits
                        config["responses"] = responses
                    config["rigid"][1] = "release"
                    config["rigid"][3] = "release"
                    # Longer than the first active interval. With a retained
                    # cache C9 keeps +BC running across the release.
                    if config["rigid"][0]:
                        config["rigid"][0]["values"][-1] = 1.25
                    config["forces"] = [7.3]*4
            elif feet or registration and k%4 >= 2:
                from native_scene_foot import live_config
                config.update(live_config(k, True), feet=k, boxes=True)
            put(actor+0x48, "6f", .125, .25, 1.5, 12, 21, 33)
            put(high+0x418, "6f", -.5, .25, .75, .125, -.2, .4)
            put(c+0x24c, "ff", -.4, .1)
            put(c+0x218, "I", 129)
            put(phantom+0x120, "4f", 0, 0, 1.25, 0)
            with closing(schedule(native, 900, .03125, .35, False, False, config)) as frames:
                for step in range(40):
                    deliveries = []
                    sources = config["sources"] = (step+k)%4 if step%5 == 0 else 3
                    ragdolls = config["ragdolls"] = (step//3+k)%4
                    if gates:
                        # Exercise each missing link separately and keep the
                        # complete chain across both updates and buffer reuse.
                        links = [[j != (step//2+3*i+k) % 10 for j in range(5)] for i in range(2)]
                        if "release" in config:
                            links = [[True]*5 for _ in range(2)]
                        config["gates"] = links
                        ragdolls = config["ragdolls"] = sum(1 << i for i, g in enumerate(links) if g[1] and g[2])
                    life, blocked = (3 if step%7 else 0), step%5 == 2
                    put(actor+0xc8, "I", life << 21)
                    put(process+0x137, "B", blocked)
                    flags = get(c+0x218, "I")[0] & ~0x20000 | ((step%3 == 2) << 17)
                    put(c+0x218, "I", flags)
                    row = next(frames)
                    extra = dict(references=config["references"]) if not step else {}
                    if gates:
                        extra.update(bones=config["bones"], gates=links, **{key: row[key] for key in
                            ("limit", "distance", "force", "eye", "registration", "writes", "weights", "resets",
                             "counts", "requested", "locals", "bufferLocals", "roots", "events")})
                    if "writers" in config:
                        if not step:
                            extra.update({key: config[key] for key in ("writers", "rig", "narrow")})
                        extra.update(feet=row["feet"], passes=row["passes"])
                    slots = [i for i in range(2) if sources & (1 << i) and not (gates and all(links[i]))]
                    if registration:
                        if powered and not step:
                            extra.update(powered=config["powered"])
                            if "forces" in config:
                                extra.update(forces=config["forces"])
                            if "rigid" in config:
                                extra.update(rigid=config["rigid"])
                            if "release" in config:
                                extra.update(release=config["release"])
                        extra.update(bodies=row["bodies"], post=row["post"])
                        slots.extend(i for addr, i in row["post"]["calls"] if addr == 0xac8b80 and sources & (1 << i))
                    assert [d["slot"] for d in deliveries] == slots
                    yield dict(**extra, sources=sources, ragdolls=ragdolls, life=life, blocked=blocked,
                               flags=flags, deliveries=deliveries, **{key: row[key] for key in
                               ("inputs", "selected", "mask", "muted", "worlds", "updates")})


def interpolated(native, scaled=False):
    """BCC7E0 with two populated generator outputs. Supply the temporary
    output pool, thread identity and an observing event sink."""
    u, base, put = native.u, native.base, native.movement.put
    wrapper = 0x1840000
    u.mem_map(wrapper, 0x4000)
    world, setup, pose, sinks, stub, older, newer, temp = (
        wrapper+i for i in (0x300, 0x400, 0x500, 0x800, 0x900, 0x1000, 0x2000, 0x3000))
    tracks = Tracks(native, [IDENTITY]*7)
    put(wrapper+0x10, "Q8xI", sinks, 1)
    put(sinks, "QQQQ", sinks+8, sinks+16, 0, stub)
    put(wrapper+0x110, "Q", setup)
    put(wrapper+0x148, "QQ", world, pose)
    put(wrapper+0x220, "QQ", newer, older)
    saved = bytes(u.mem_read(base+0x17c8440, 8))
    put(base+0x17c8440, "Q", stub+3)
    u.mem_write(stub, b"\x31\xc0\xc3\xb8\x03\0\0\0\xc3")
    events, calls = [], []

    def floats(at, count):
        return struct.unpack(f"<{count}f", u.mem_read(at, 4*count))

    def service(u, at, size, _):
        dst = u.reg_read(x.UC_X86_REG_RCX)
        if at == stub:
            assert dst == sinks+8
            events.append(floats(u.reg_read(x.UC_X86_REG_RDX), 12))
            return
        if at == base+0xbd72c0:
            calls.append("acquire")
            put(dst, "QB", temp+16, 0)
        else:
            calls.append("release")
        u.reg_write(x.UC_X86_REG_RIP, stub+2)

    hooks = [u.hook_add(UC_HOOK_CODE, service, begin=at, end=at)
             for at in (stub, base+0xbd72c0, base+0xbd9090)]
    try:
        offsets = [(-.03, .03), (.017, -.055), (-.09, .001), (0, -.2), (-.12, 0),
                   (-1e-10, .1), (.05, -1.5), (-.1, -.02), (0, 0), (.02, .03)]
        for i in range(48):
            put(world, "12f", *IDENTITY)
            put(wrapper+0x230, "ff", .25, .6)
            for step, pair in enumerate(offsets):
                requested = (7, 3, 1, 0)[(i+step) % 4]
                sizes = (7, 7) if i < 16 else ((2, 5), (7, 4), (7, 7), (6, 7))[i % 4]
                enabled = (i % 12 != 4, i % 12 != 8)
                for j, address in enumerate((older, newer)):
                    k = i+step+j
                    data = [track(k*.5+b, k*(.17+b*.04), (k+b) % 3, (-1)**k) for b in range(9)]
                    scale = (.5, .875, 1.25, 2, .99999994)[k % 5] if scaled else 1
                    data[0][8:11] = [scale]*3
                    if i % 5 == 0:
                        data[1][8:11] = [1e-5]*3
                    tracks.output(address, data)
                    put(address+16+0x32, "h", sizes[j])
                    put(address+16+0x38, "f", int(enabled[j]))
                    put(address+16+160+48*sizes[j], "I", 2**(sizes[j]+1)-1)
                tracks.output(temp, [IDENTITY]*9)
                put(wrapper+0x1e8, "ff", *pair)
                u.mem_write(pose, bytes(48*7))
                calls.clear()
                events.clear()
                native.call(0xbcc7e0, wrapper, requested)
                assert len(events) == 1 and calls in ([], ["acquire", "release"])
                yield dict(start=step == 0, requested=requested, offsets=floats(wrapper+0x1e8, 2),
                           weights=floats(wrapper+0x230, 2), enabled=enabled,
                           older=tracks.result(older)["tracks"][:sizes[0]+2],
                           newer=tracks.result(newer)["tracks"][:sizes[1]+2], blended=bool(calls),
                           roots=[floats(temp+80+48*j, 12) for j in range(2)] if calls else None,
                           local=[floats(pose+48*j, 12) for j in range(7)],
                           character=floats(world, 12), event=events[0])
    finally:
        for hook in hooks:
            u.hook_del(hook)
        u.mem_write(base+0x17c8440, saved)
        u.mem_unmap(wrapper, 0x4000)
