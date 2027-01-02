"""Synchronous wrapper event pump with a live state machine (1.7.104)."""
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_machine import graph_steps, SM, QUEUE
from native_tracks import Tracks, IDENTITY, CHARACTER, transform


def schedule(native, distance, dt, trigger, cycle, forced, manager=None, fade=None, participant=None):
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1850000
    u.mem_map(arena, 0x9000)
    graph = 0x131000
    wrapper, setup, skeleton, frame, node, viewer, world, pose, stub = (
        arena+i for i in (0, 0x300, 0x400, 0x500, 0x600, 0x800, 0x900, 0xa00, 0xf00))
    first, second, temp, tls = (arena+i for i in (0x1000, 0x2000, 0x3000, 0x6000))
    gs = u.reg_read(x.UC_X86_REG_GS_BASE)
    # The stock AnimationData packer already owns this settings page.
    page = base+0x369a000
    own_page = not any(lo <= page <= hi for lo, hi, _ in u.mem_regions())
    if own_page:
        u.mem_map(page, 4096)
    assert u.mem_read(page+0x278, 4) == bytes(4)
    u.reg_write(x.UC_X86_REG_GS_BASE, tls)
    if manager and manager.get("physical") and manager["physical"].solid:
        put(tls+0x10, "Q", 0x100000)  # CC5310 stack probe
    put(tls+0x58, "Q", tls+0x100)
    put(tls+0x100, "Q", tls+0x200)
    u.mem_write(stub, b"\xc3")
    bones = manager.get("bones", 1) if manager else 1
    assert 1 <= bones <= 4 or bones == 13
    tracks = Tracks(native, [IDENTITY]*bones)
    writers = manager.get("writers") if manager else None
    powered = manager.get("powered") if manager else None

    def output(address):
        tracks.output(address, [IDENTITY]*(2+bones))
        if writers or powered:
            from native_scene_foot import extend_output
            extend_output(native, address, bones)
        if powered:
            from native_drive import extend_powered
            extend_powered(native, address, "rigid" in manager)
    passes, steps, events, discarded, updates = [], [], [], [], []
    deltas = []
    if manager:
        fade = manager.get("fade")
    moving = fade and "references" in fade
    pairs = fade and fade.get("pairs")
    nested = fade and fade.get("nested")
    child_events = []

    def get(at, fmt):
        return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))

    def service(u, at, size, _):
        r = at-base
        if r == 0xacd4b0:
            passes.append([])
        elif r == 0xaf2940:
            event = get(u.reg_read(x.UC_X86_REG_R8), "i")[0]
            if nested and u.reg_read(x.UC_X86_REG_RCX) in children:
                child_events.append((children.index(u.reg_read(x.UC_X86_REG_RCX)), event))
            else:
                passes[-1].append(event)
        elif r == 0xae8210:
            clip = u.reg_read(x.UC_X86_REG_RCX)
            if fade:
                delta = struct.unpack("<f", struct.pack("<I", u.reg_read(x.UC_X86_REG_XMM2) & 0xffffffff))[0]
                if manager:
                    steps.append((clip, delta))
                    return
                deltas.append(delta)
            steps.append((clip-0x13c010)//0x210)
        elif r == 0xacbc60:
            updates.append(struct.unpack("<f", struct.pack("<I", u.reg_read(x.UC_X86_REG_XMM2) & 0xffffffff))[0])
        elif r == 0xbccf69:
            head, _, count = get(QUEUE+12, "III")
            discarded.extend(get(QUEUE+64+24*((head+i) % 128), "i")[0] for i in range(count))
        else:
            if r == 0xbd72c0:
                output(temp)
                # The physics listener supplies stack storage in R9. Its
                # two callers free an unmarked result as a heap allocation.
                caller = get(u.reg_read(x.UC_X86_REG_RSP), "Q")[0]-base
                put(u.reg_read(x.UC_X86_REG_RCX), "QB", temp+16, caller in (0xbcaa18, 0xbcabd9))
            elif r == 0xbda400:
                events.append(get(u.reg_read(x.UC_X86_REG_RDX), "12f"))
                if manager and "actor" in manager:
                    return  # run the real actor sink(s)
            u.reg_write(x.UC_X86_REG_RIP, stub)

    hooks = [u.hook_add(UC_HOOK_CODE, service, begin=base+r, end=base+r) for r in
             (0xacd4b0, 0xaf2940, 0xae8210, 0xacbc60, 0xbccf69, 0xbd72c0, 0xbd9090, 0xbda400)]
    try:
        if fade:
            from native_cadence import ActiveDeadlines
            options = dict(seconds=fade["seconds"], mode=fade["mode"], flags=[fade["flags"]]*4,
                           markers=fade["markers"], direct=dict(start=False, initial=[1]*4) if fade["bound"] else None)
            if pairs:
                options.update(direct=None, tree=dict(groups=[[0, 1], [2, 3]], states=[-1, -2, -1, -2],
                                                      blendFlags=17, rates=True, initial=[.5]*2+[1]*4))
            if nested:
                from native_nested import CHILD
                children = (CHILD, CHILD+arena+0x20000-graph)
                options["nested"] = dict(childFade=True, target=-1, guard=-1, event=3,
                                         wrapper=None, timers=None, seconds=fade["seconds"])
        else:
            options = {}
        cues = [(trigger, 1), (.0625, 6)]
        if participant:
            cues, options = participant.inputs()
        graph_steps(native, cues, [], starts=[0]*4,
                    payloads=manager["payloads"] if manager else None,
                    foot_writers=(writers, (bones-1)//3) if writers else None,
                    powered=(powered, manager.get("forces"), manager.get("rigid")) if powered else None, **options)
        if fade:
            # graph_steps offsets non-marker trigger IDs by the clip index.
            route = (1, 3, 45, 45) if nested else (1, 45, 45, 45) if pairs else (1, 2, 3, 45)
            for i, event in enumerate(route):
                put(0x139000+(i+1)*0x500+80, "i", event)
            if nested:
                put(CHILD+0x4d0, "i", 46)  # forward-only child: 22 -> 32
            if not manager:
                scan = ActiveDeadlines(native, graph, [0x13c010+i*0x210 for i in range(4)])
                hooks.append(scan.hook)
            if moving:
                from native_manager import attach_references
                attach_references(native, wrapper, 0, fade["references"])
        if cycle:
            for i in range(4):
                put(0x139000+(i+1)*0x500+80, "i", 20+i)
            put(0x139a00+24, "I", 1)
        u.mem_write(wrapper+0xc0, bytes(u.mem_read(CHARACTER, 0xa0)))
        put(wrapper+0xe2, "h", -1)
        put(wrapper+0x110, "Q", setup)
        put(setup+0x20, "Q", skeleton)
        character_data = arena+(0xd00 if bones > 4 else 0xb00)
        put(setup+0x40, "Q", character_data)
        put(character_data+0xa8, "f", 1)
        put(skeleton+0x30, "I", bones)
        put(skeleton+0x38, "Q", CHARACTER+0x200)
        for j in range(bones):
            put(CHARACTER+0x200+48*j, "12f", *(manager["rig"][j] if writers else IDENTITY))
        put(wrapper+0x148, "QQ", world, pose)
        put(wrapper+0x160, "Q8xI", arena+0x8000, bones)
        put(wrapper+0x218, "Q", node)
        put(wrapper+0x220, "QQ", first, second)
        put(node+0x78, "f", 1)
        put(node+0xa0, "f", distance)
        put(node+0xf0, "f", 80)
        put(frame+0x18, "Q", viewer)
        put(frame+0x28, "HBBB", 1, 0, 1, 1)
        put(world, "12f", *IDENTITY)
        put(wrapper+0x208, "Q", graph)
        for i in range(4):
            # BCF241 and BCF4C0 write the TLS marker at arena+6968.
            data = arena+0x6a00+0x540*i if bones > 4 else arena+0x3600+0x200*i
            indices = data+96*bones
            put(0x13e100+128*i+0x20, "QII", indices, bones, bones)
            put(indices, f"{bones}h", *range(bones))
            put(0x13e500+128*i+0x18, "I", bones)
            put(0x13e500+128*i+0x38, "QII", data, 2*bones, 2*bones)
            for j in range(2*bones):
                key = manager["rig"][j % bones] if writers and j % bones else transform(i+j//bones+5*(j % bones), 0)
                put(data+48*j, "12f", *key)
        for out in (first, second):
            output(out)
        if participant:
            participant.install(graph, tracks, skeleton)
        native.call(0xbcd150, wrapper)
        if manager:
            from native_manager import run
            yield from run(native, arena, frame, dt, manager, passes, steps, events, updates, child_events)
            return
        for step in range(len(participant.frames) if participant else 40):
            passes.clear()
            steps.clear()
            events.clear()
            updates.clear()
            discarded.clear()
            deltas.clear()
            child_events.clear()
            put(frame, "f", dt)
            put(frame+0x2a, "B", forced and step in (4, 8, 15, 23, 28, 35))
            extra = {}
            if participant:
                participant.begin(step, world, frame)
            if fade:
                if fade["bound"]:
                    extra["rates"] = [(.625, 1, 1.375, .875)[(step//2+i)%4] for i in range(4)]
                    if pairs:
                        extra["rates"] = pair_parameters(step) + extra["rates"]
                    put(0x13f400, f"{len(extra['rates'])}f", *extra["rates"])
                scan.sample()
                extra["horizon"] = scan.samples[-1]
                if moving and not fade["carry"] and step % 3 != 1:
                    track = transform(.75*step, .11*step, step//4 % 3)
                    track[8:11] = [1]*3
                    put(world, "12f", *track)
                    extra["input"] = get(world, "12f")
            native.call(0xbcedb0, wrapper, frame, 0, limit=300000)
            native.call(0xbcf480, wrapper, stub+8, limit=300000)
            state = get(SM+0x80, "i")[0]
            assert len(events) == 1 and not get(QUEUE+20, "I")[0]
            if participant:
                yield participant.read(wrapper, pose, world, state, passes, events[0], updates, discarded)
                continue
            if not moving:
                assert events[0] == (1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0)
            assert len(updates) == bool(steps) and len(steps) <= (4 if fade else 1)
            if fade:
                extra["deltas"] = deltas.copy()
                extra["ages"] = [get(get(0x13b000+40*i, "Q")[0]+0x84, "f")[0] for i in range(get(SM+0xb8, "I")[0])]
                p = get(get(wrapper+0x220, "Q")[0], "Q")[0]
                extra["buffer"] = get(p+get(p+0x34, "h")[0], "12f")
                if moving:
                    extra["roots"] = [get(p+get(p+20+j*16, "h")[0], "12f") for j in range(2)]
                    extra["world"] = get(world, "12f")
                    extra["event"] = events[0]
            if nested:
                extra["child"] = child_state(get, 0)
                extra["childEvents"] = child_events.copy()
            if pairs or nested:
                scan.sample()
                extra["after"] = scan.samples[-1]
            yield dict(state=state, force=bool(get(frame+0x2a, "B")[0]),
                       passes=passes.copy(), steps=steps.copy(), updates=updates.copy(),
                       pose=get(pose, "12f"), discarded=discarded.copy(),
                       local=extra["after"][1][0][1] if pairs or nested else get(0x13c010+state*0x210+0xf0, "f")[0],
                       **extra)
    finally:
        if participant:
            participant.close()
        for hook in hooks:
            u.hook_del(hook)
        u.reg_write(x.UC_X86_REG_GS_BASE, gs)
        if own_page:
            u.mem_unmap(page, 4096)
        u.mem_unmap(arena, 0x9000)


def pump(native):
    for distance in (0, 530, 900):
        for dt in (.03125, 1/30, .055):
            for trigger, cycle, forced in ((.125, False, False), (.35, False, False),
                                            (.125, True, False), (.35, False, True)):
                yield dict(distance=distance, dt=dt, trigger=trigger, cycle=cycle,
                           rows=list(schedule(native, distance, dt, trigger, cycle, forced)))


def pair_parameters(step):
    values = (.25, .6, .75, .4, .5, .25, 1, 0, .5)
    return [values[(step+j) % len(values)] for j in range(2)]


def child_state(get, shift):
    from native_nested import CHILD
    node = CHILD+shift
    if not get(node+0x88, "B")[0]:
        return None
    return [get(node+0x80, "i")[0], get(node+0xf0, "f")[0],
            [get(get(node+0x800+40*j, "Q")[0]+0x84, "f")[0] for j in range(get(node+0xb8, "I")[0])]]


def fading_pump(native, moving=False, pairs=False, nested=False):
    from native_manager import references
    for distance in (0, 530, 900):
        for dt in (.03125, .055):
            for mode in (1, 2, 3):
                for flags in (0, 2):
                    for bound in ((True,) if pairs else (False, True)):
                        for trigger, seconds in ((.125, .21875), (.35, .1875)):
                            fade = dict(seconds=seconds, mode=mode, flags=flags, bound=bound,
                                        markers=[.09375, .625] if flags else [])
                            if moving:
                                fade.update(references=references(4*mode)[int(bound)], carry=trigger == .125)
                            if pairs:
                                fade["pairs"] = True
                            if nested:
                                fade["nested"] = True
                            yield dict(distance=distance, dt=dt, trigger=trigger, cycle=False, fade=fade,
                                       rows=list(schedule(native, distance, dt, trigger, False, True, fade=fade)))
