"""Animation graph update horizons and wrapper scheduling (Skyrim SE 1.7.104)."""
import struct
import itertools
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_tracks import Tracks, IDENTITY, transform


def clips(native, graph, controls):
    """Supply active records with direct clip instances and live controls."""
    put = native.movement.put
    table, records = graph+0x200, graph+0x300
    put(graph+0x98, "Q", table)
    put(table, "QI", records, len(controls))
    for i, c in enumerate(controls):
        clip = graph+0x600+0x500*i
        control, binding, anim, triggers = (clip+n for n in (0x120, 0x200, 0x280, 0x300))
        put(records+0x90*i+0x50, "Q", clip)
        put(clip, "Q", native.base+0x19e3418)
        put(clip+0x50, "Q", triggers)
        put(clip+0x64, "ff", c["speed"], c["enforced"])
        put(clip+0x72, "B", c["mode"])
        put(clip+0x88, "Q", control)
        put(clip+0x106, "B", c["parity"])
        put(control+0x10, "f", c["local"])
        put(control+0x38, "Q", binding)
        put(control+0x9c, "ff", c["head"], c["tail"])
        put(binding+0x18, "Q", anim)
        put(anim+0x14, "f", c["duration"])
        put(triggers+0x10, "QI", triggers+0x20, len(c["triggers"]))
        for j, (time, relative, once) in enumerate(c["triggers"]):
            put(triggers+0x20*(1+j), "f20xBB", time, relative, once)


def deadlines(native):
    u = native.u
    graph = 0x1850000
    u.mem_map(graph, 0x2000)

    def control(i):
        triggers = [[], [(.5, False, False)], [(-.1, True, False), (.01, False, False)],
                    [(.85, False, True), (1.7, False, True), (.25, True, False)],
                    [(-.2, False, False), (.12, False, False), (.37, False, False),
                     (-.04, True, False), (.12, False, True), (.6, False, False)]][i % 5]
        return dict(duration=(1, 1.33, .85)[i % 3], head=(0, .13)[i//5 % 2],
                    tail=(0, .04)[i//10 % 2], mode=i//20 % 4, parity=bool(i//80 % 2),
                    speed=(1, -.7, 0, 1.27, -2)[i//160 % 5], enforced=(0, .61, 1.56)[i//800 % 3],
                    local=(0, .12, .5, .76, .25, .6, .18)[i % 7], triggers=triggers)

    try:
        for i in range(3200):
            controls = [control(i)] if i < 2400 else [control((i*37+k*991) % 2400) for k in range(3)]
            clips(native, graph, controls)
            native.call(0xbe03d0, graph)
            value = struct.unpack("<f", struct.pack("<I", u.reg_read(x.UC_X86_REG_XMM0) & 0xffffffff))[0]
            yield dict(controls=controls, deadline=value)
    finally:
        u.mem_unmap(graph, 0x2000)


class ActiveDeadlines:
    """Scan the rebuilt records through Skyrim's lookup, not the pose visitor."""
    def __init__(self, native, graph, clips):
        self.native, self.graph, self.clips = native, graph, clips
        self.samples = []
        self.active = None
        at = native.base+0xbe04bb
        self.hook = native.u.hook_add(UC_HOOK_CODE, self.control, begin=at, end=at)

    def control(self, u, at, size, data):
        if self.active is None:  # BCEDB0 can also call BE03D0 between samples.
            return
        node = u.reg_read(x.UC_X86_REG_RBX)
        control, = struct.unpack("<Q", u.mem_read(node+0x88, 8))
        local, = struct.unpack("<f", u.mem_read(control+0x10, 4))
        rate, = struct.unpack("<f", u.mem_read(node+0x64, 4))
        self.active.append((self.clips.index(node), local, rate))

    def sample(self):
        self.active = []
        self.native.call(0xbe03d0, self.graph)
        bits = self.native.u.reg_read(x.UC_X86_REG_XMM0) & 0xffffffff
        self.samples.append((struct.unpack("<f", struct.pack("<I", bits))[0], self.active))
        self.active = None


def active_deadlines(native):
    from native_machine import graph_steps
    from native_nested import scenario
    for dt, markers, mode, flags in itertools.product((.03125, .1), (0, 2), (1, 2, 3), (0, 2)):
        shapes = [(d, 1, [(i % 2, .125), (1-i % 2, d*.75)][:markers])
                  for i, d in enumerate((1, 1.2, 2, 1.375, .875, 1.5))]
        for delay in (0, 2):
            tree = dict(groups=[[0, 1], [2, 3], [4, 5]], states=[-1, -2, -3, -1], blendFlags=17,
                        rates=True, initial=[.5]*3 + [1]*6)
            frames = []
            for i in range(24):
                params = [[.25, .6, .75, .4, .5, .25, 1, 0, .5][(i+j) % 9] for j in range(3)]
                rates = [[.8, 1, 1.3, .9][(i//2+j) % 4] for j in range(6)]
                frames.append(([1]*[2, 2+delay].count(i), dt, params + rates))
            yield graph_steps(native, [(0, 5), (.08, 12), (.37, 18)], frames, [0, .125, .2, 0, .1, .2],
                              seconds=.35, mode=mode, sync=shapes, flags=[flags]*4, tree=tree, horizons=True)
        for bound in (False, True):
            frames = [([1] if i in (2, 4, 17) else [], dt, [[.5, 1.25, 1.73, 1][(i+j)%4] for j in range(4)])
                      for i in range(32)]
            yield graph_steps(native, [(0, 5), (.08, 12), (.37, 18), (.7, 24)],
                              frames if bound else [f[:2] for f in frames], [0, .125, .2, 0],
                              seconds=.35, mode=mode, sync=shapes[:4], flags=[flags]*4,
                              direct=dict(start=False, initial=[1]*4) if bound else None, horizons=True)
        wait = [[]] * (int(.25/dt) + 2)
        sequence = [[], [1], [2], *wait, [3], *wait, [1, 2], *wait]
        yield scenario(native, -1, -1, 2, .25, mode, dt, sequence, markers=markers, child_fade=True,
                       outer_sync=bool(flags), inner_sync=bool(flags), horizons=True)


def cadence(native, zero=False):
    """Run BCEDB0 and BCF480 on the same pair of buffers. Supply the graph
    update/generate services, temporary pool and transform event observer."""
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1850000
    u.mem_map(arena, 0xa000)
    graph, wrapper, setup, skeleton, frame, node, viewer, world, pose, lod, stub = (
        arena+i for i in (0, 0x2000, 0x2300, 0x2400, 0x2500, 0x2600, 0x2800, 0x2900, 0x2a00, 0x2c00, 0x2f00))
    first, second, temp, tls = (arena+i for i in (0x3000, 0x4000, 0x5000, 0x6000))
    gs = u.reg_read(x.UC_X86_REG_GS_BASE)
    u.mem_map(base+0x369a000, 4096)
    u.reg_write(x.UC_X86_REG_GS_BASE, tls)
    put(tls+0x58, "Q", tls+0x100)
    put(tls+0x100, "Q", tls+0x200)
    u.mem_write(stub, b"\xc3")
    tracks = Tracks(native, [IDENTITY]*7)
    put(graph, "Q", base+0x19c09f0)
    put(graph+0x12c, "B", 1)
    put(wrapper+0x110, "Q", setup)
    put(setup+0x20, "Q", skeleton)
    put(skeleton+0x30, "I", 7)
    put(wrapper+0x148, "QQ", world, pose)
    from native_scene import Scene
    scene = Scene(native, arena+0x8000)
    put(wrapper+0x160, "Q8xI", scene.entries, 7)
    put(wrapper+0x190, "Q8xI", lod, 2)
    put(lod, "fHBxfHBx", 300**2, 5, 1, 675**2, 2, 0)
    put(wrapper+0x208, "Q", graph)
    put(wrapper+0x218, "Q", node)
    put(frame+0x2e, "B", 1)
    updates, generated, events = [], [], []

    def get(at, fmt):
        return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))

    def service(u, at, size, _):
        dst = u.reg_read(x.UC_X86_REG_RCX)
        if at == base+0xacbc60:
            assert dst == graph
            updates.append(struct.unpack("<f", struct.pack("<I", u.reg_read(x.UC_X86_REG_XMM2) & 0xffffffff))[0])
        elif at == base+0xacd1d0:
            out = u.reg_read(x.UC_X86_REG_R8)
            assert dst == graph and out == get(wrapper+0x220, "Q")[0]
            count, = get(out+16+0x32, "H")
            generated.append(count)
            data = [transform((step+1)*.5+b, (step+1)*(.17+b*.04), b % 3) for b in range(9)]
            data[0][8:11] = [1]*3
            tracks.output(out, data)
            put(out+16+0x32, "H", count)
            put(out+16+160+48*count, "I", 2**(count+1)-1)
        elif at == base+0xbd72c0:
            tracks.output(temp, [IDENTITY]*9)
            put(dst, "QB", temp+16, 0)
        elif at == base+0xbda400:
            events.append(get(u.reg_read(x.UC_X86_REG_RDX), "12f"))
        u.reg_write(x.UC_X86_REG_RIP, stub)

    hooks = [u.hook_add(UC_HOOK_CODE, service, begin=base+r, end=base+r) for r in
             (0xacbc60, 0xacd1d0, 0xbd72c0, 0xbd9090, 0xbda400)]
    try:
        for i in range(64):
            scene.reset()
            extra = {}
            if zero:
                # Resolve slot zero as direct, flattened, forwarded or absent.
                index = i//2 % 4
                # Rotate the seven-slot map so the chosen slot is first.
                entries = bytes(u.mem_read(scene.entries, 112))
                u.mem_write(arena+0x7000, entries[16*index:]+entries[:16*index])
                put(wrapper+0x160, "Q", arena+0x7000)
                root = (scene.slots[0]+0x34, scene.slots[1]+0x34, scene.slots[2]+0x34, None)[index]
            put(wrapper+0x220, "QQ", first, second)
            put(world, "12f", *IDENTITY)
            u.mem_write(pose, bytes(48*7))
            for out in (first, second):
                tracks.output(out, [IDENTITY]*9)
            native.call(0xbcd150, wrapper)
            for step in range(24):
                dt = (1/60, .025, 1/30, .055)[(i+step//5) % 4]
                position = ((200, 400, 401, 530, 799, 800, 880, 1200)[(i+step//8) % 8],
                            (0, 120)[i % 2], (0, 300)[i//2 % 2])
                scale = (1, .7, 1.5)[i//4 % 3]
                radius = (80, 120, 0, 60)[i//8 % 4]
                force, allow, distance = step == 11 and i % 2 == 0, step != 18, i % 7 != 0
                has_eye = step != 16
                disabled = step == 21
                limit = 3 if step in (6, 12) else 7
                if zero:
                    limit = 0
                    distance = (step+i) % 8 in (2, 3, 4)
                    center = (15, -12, 35)
                    put(node+0xe4, "3f", *center)
                    offset = (0, 0, radius + ((step+i//8) % 3-1))
                    if root:
                        put(root+0x24, "3f", *(a+b for a, b in zip(center, offset)))
                    extra["root"] = offset if root else None
                controls = [] if i < 32 else [dict(duration=1, head=0, tail=0, mode=1, parity=False,
                    speed=1, enforced=0, local=.1, triggers=[((.11, .22, .29, .41)[i % 4], False, False)])]
                clips(native, graph, controls)
                put(frame, "f", dt)
                put(frame+0x18, "Q", viewer if has_eye else 0)
                put(frame+0x28, "HBBB", limit, force, allow, distance)
                put(wrapper+0x248, "B", disabled)
                put(node+0x78, "f", scale)
                put(node+0xa0, "3f", *position)
                put(node+0xf0, "f", radius)
                updates.clear()
                generated.clear()
                events.clear()
                native.call(0xbcedb0, wrapper, frame, 0)
                request, = get(wrapper+0x240, "H")
                native.call(0xbcf480, wrapper, stub+8)
                assert len(events) == 1 and len(generated) == len(updates) <= 1
                assert not generated or generated == [request]
                current, previous = get(wrapper+0x220, "QQ")
                assert {current, previous} == {first, second}
                yield dict(**extra, start=step == 0, dt=dt, position=position if has_eye else None, scale=scale, radius=radius,
                           force=force, allow=allow, distance=distance, disabled=disabled, limit=limit,
                           controls=controls, updates=updates.copy(), request=request, flags=get(wrapper+0x245, "2B"),
                           offsets=get(wrapper+0x1e8, "ff"),
                           weights=get(wrapper+0x230, "ff"), buffer=int(current == second),
                           sample=tracks.result(current)["tracks"][:request+2] if generated else None,
                           count=get(wrapper+0x240, "H")[0], character=get(world, "12f"), event=events[0],
                           locals=[get(pose+48*b, "12f") for b in range(7)],
                           targets=scene.targets[index:]+scene.targets[:index] if zero else scene.targets, scene=scene.read())
    finally:
        for hook in hooks:
            u.hook_del(hook)
        u.reg_write(x.UC_X86_REG_GS_BASE, gs)
        u.mem_unmap(base+0x369a000, 4096)
        u.mem_unmap(arena, 0xa000)
