"""BC0680: twelve Actor channels, persistent samples and per-wrapper word writes."""
import math
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_movement import bits


CHANNELS = (
    ("Speed", "MVActorSpeed", 0x6c0890),
    ("TargetSpeed", "MVActorTargetSpeed", 0x6c08e0),
    ("Pitch", "MVActorPitch", 0x6c07a0),
    ("Roll", "MVActorRoll", 0x6c0840),
    ("Direction", "MVActorDirection", 0x6c0700),
    ("TurnDelta", "MVActorTurnDelta", 0x6c0980),
    ("PitchDelta", "MVActorPitchDelta", 0x6c07f0),
    ("weaponSpeedMult", "MVActorWeaponSpeed", 0x6c09d0),
    ("leftWeaponSpeedMult", "MVActorLeftWeaponSpeed", 0x6c0750),
    ("iWantBlock", "HVActorWantBlock", 0x6c06c0),
    ("bHeadTracking", "_NVActorLookAt", 0x6c0a20),
    ("TimeDelta", "MVActorTimeDelta", 0x6c0930),
)


class ChannelProbe:
    def __init__(self, native, arena, manager, wrappers, frame, config):
        self.u, self.base, self.put = u, base, put = native.u, native.base, native.movement.put
        self.arena, self.manager, self.config = arena, manager, config
        self.actor, self.process, self.middle, self.high, self.stub = (
            arena+i for i in (0x1000, 0x1400, 0x1600, 0x1a00, 0x2200))
        self.saved = [(base+r, bytes(u.mem_read(base+r, 8))) for r in
                      (0x3275608, 0x31a5720, 0x20ccac8, 0x17c8e58)]
        put(base+0x31a5720, "Q", arena+0x2300)
        put(base+0x17c8e58, "Q", self.stub)
        put(self.actor+0xc0, "Q", base+0x191c018)
        put(self.actor+0xb8, "Q", self.stub+64)
        put(self.stub+72, "Q", self.stub+1)
        put(self.actor+0xf8, "Q", self.process)
        put(self.process+8, "QQ", self.middle, self.high)
        put(self.high+0x400, "I4xQ", 16, arena+0x2100)
        u.mem_write(self.stub, b"\xc3"*3)
        put(frame+0x20, "Q", self.stub+32)
        put(self.stub+32, "QQQ", self.stub+40, 0, self.stub+2)
        put(manager+0x10, "Q8xI", arena+0x800, len(config["order"]))
        put(manager+0x28, "Q", arena+0x900)
        for i, (name, _, _) in enumerate(CHANNELS):
            node, key = arena+64*i, arena+0x400+64*i
            u.mem_write(key, name.encode()+b"\0")
            put(node, "QI4xQ", base+0x191c240+32*i, 1, key)
            if i in (0, 4, 5):
                put(node+32, "ffQ", config["initial"][(0, 4, 5).index(i)], config["scale"], self.actor)
            else:
                put(node+32, "Q", self.actor)
        for j, i in enumerate(config["order"]):
            put(arena+0x800+8*j, "Q", arena+64*i)
        self.words = []
        for j, w in enumerate(wrappers):
            project, graph = self.get(w+0x200, "QQ")
            table = arena+0x3000+j*0x400
            layout = config["layouts"][j]
            put(project+0x7c, "I", 1)
            put(project+0x88, "Q", table+512)
            put(project+0x98, "Q", table)
            slots = self.get(graph+0xd8)[0]
            words = self.get(slots+16)[0]
            put(slots+24, "I", 14)
            self.words.append(words+4)  # slot zero belongs to the machine
            for k, i in enumerate(layout):
                tail = table+24*(k+1) if k+1 < len(layout) else table+512
                put(table+24*k, "Qi4xQ", arena+0x400+64*i, k+1, tail)
            put(words+4, "13i", *([-77]*13))
        self.hooks = [u.hook_add(UC_HOOK_CODE, self.observe, begin=a, end=a) for a in
                      (self.stub, self.stub+1, self.stub+2, base+0xbcedb0)]

    def get(self, at, fmt="Q"):
        return struct.unpack("<"+fmt, self.u.mem_read(at, struct.calcsize("<"+fmt)))

    def observe(self, u, at, size, _):
        if at == self.stub:
            a, b = [struct.unpack("<f", struct.pack("<I", u.reg_read(r) & 0xffffffff))[0]
                    for r in (x.UC_X86_REG_XMM0, x.UC_X86_REG_XMM1)]
            u.reg_write(x.UC_X86_REG_XMM0, bits(math.fmod(a, b)))
        elif at == self.stub+1:
            hand = (0x55, 0x84).index(u.reg_read(x.UC_X86_REG_RDX))
            u.reg_write(x.UC_X86_REG_XMM0, bits(self.inputs["hands"][hand][2]))
        elif at == self.stub+2:
            assert self.before is None
            self.before = [self.get(w, "13i") for w in self.words]
            if self.inputs["override"]:
                self.put(self.words[1], "i", -33)
        else:
            assert self.before is not None
            self.scheduled += 1

    def prepare(self, step):
        self.before, self.scheduled = None, 0
        k = step+self.config["seed"]
        put, arena = self.put, self.arena
        tau = 2*math.pi
        heading = (0, tau/4, tau/2, .75*tau, tau, -tau, 1.32, -1.32, 3*tau, -3*tau, -9, 9)[k % 12]
        rate = (0, -.01, -.017453294, .05, -.05, .017453292, .012)[k % 7]
        speed = (0, 5, 4.99999, 6, 5.00001, 2, 0, 103.5)[k % 8]
        put(self.middle+0xb0, "6f", math.sin(k), math.cos(k), heading, k*.01, -.2, rate)
        put(self.middle+0x2a8, "ff", speed, 13+k)
        put(self.high+0x410, "I", 0)
        frozen, inhibit = k % 9 in (2, 3), k % 5 == 0
        put(self.high+0x46d, "BB", frozen, inhibit)
        put(self.actor+0xcc, "I", (k % 2)*256)
        put(self.middle+0x326, "B", k % 3)
        hands = []
        for j, slot in enumerate((0x260, 0x220)):
            weapon = arena+0x2600+0x300*j
            mode = (k+3*j) % 10
            av = (-1, 0, .001, .00101, .7, 1.21)[(k//3+j) % 6]
            put(self.middle+slot, "Q", weapon-16)
            put(weapon-16, "Q", weapon)
            put(weapon+0x1a, "B", 0x29 if mode else 0)
            put(weapon+0x19d, "B", mode)
            put(weapon+0x170, "f", .91+j*.23)
            hands.append((mode, self.get(weapon+0x170, "f")[0], av))
        put(self.base+0x3275608, "f", (.03125, .055, .1)[k % 3])
        put(self.base+0x20ccac8, "ff", 1.125, (.25, 1, 1.25)[k % 3])
        blocked = [i for i in (0, 4, 5, 9) if (k//(i+1)) % 4 == 1]
        put(self.manager+0x38, "I", len(blocked))
        for j, i in enumerate(blocked):
            put(arena+0x900+8*j, "Q", arena+64*i)
        self.inputs = dict(process=(*self.get(self.middle+0xb0, "6f"), *self.get(self.middle+0x2a8, "ff")),
                           frozen=frozen, inhibit=inhibit, block=k % 2, head=k % 3 != 0,
                           time=(*self.get(self.base+0x3275608, "f"), *self.get(self.base+0x20ccac8, "ff")),
                           hands=hands, blocked=blocked, override=k % 5 == 0)

    def snapshot(self, updates):
        assert self.scheduled == 2
        return dict(**self.inputs, before=self.before, after=[self.get(w, "13i") for w in self.words],
                    history=[self.get(self.arena+64*i+32, "f")[0] for i in (0, 4, 5)],
                    values=[self.get(self.arena+64*i+24, "i")[0] for i in self.config["order"]],
                    actions=self.get(self.arena+0x2100, f"{self.get(self.high+0x410, 'I')[0]}i"),
                    updates=updates.copy())

    def close(self):
        for hook in self.hooks:
            self.u.hook_del(hook)
        for at, value in self.saved:
            self.u.mem_write(at, value)


def channels(native):
    from native_pump import schedule
    for i in range(12):
        order = [(j+i) % 12 for j in range(12)]
        if i % 2:
            order.reverse()
        cfg = dict(seed=i*7, initial=[4+i, .3, -2], scale=(.73, 1, 1.45)[i % 3],
                   order=order, layouts=[list(range(12)), order[::2]])
        config = dict(payloads=None, first=i % 3, mask=i % 4, shared=False, mute=False, jobs=i % 2 == 1,
                      limits=[100, 100], channels=cfg)
        yield dict(**cfg, rows=list(schedule(native, 900, .03125, .35, False, False, config)))


def bindings(native):
    """BC0B20 with fresh empty registries. Supply temporary arrays and
    interned strings, execute filtering, initializers and Actor getters."""
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1850000
    u.mem_map(arena, 0x10000)
    manager, offered, actor, process, middle, cache, strings, stub, temp = (
        arena+j for j in (0, 0x400, 0x800, 0xc00, 0xe00, 0x1400, 0x1800, 0x2000, 0x2200))
    wrappers = [arena+0x3000, arena+0x5000]
    saved = bytes(u.mem_read(base+0x17c8440, 8))
    put(base+0x17c8440, "Q", stub+16)
    u.mem_write(stub, b"\xc3")
    u.mem_write(stub+16, b"\xb8\x03\0\0\0\xc3")
    put(manager+0x40, "I4xQI", 2, manager+0x100, 2)
    put(manager+0x100, "QQ", *wrappers)
    put(actor+0x38, "Q", base+0x191bec0)
    put(actor+0xf8, "Q", process)
    put(process+8, "Q", middle)
    put(middle+0x1b0, "Q", cache)
    keys, nodes = [], []
    for i, (name, _, _) in enumerate(CHANNELS):
        key, node = arena+0x7010+i*64, arena+0x8000+i*64
        keys.append(key)
        nodes.append(node)
        put(key-16, "I", 0x7fff)
        u.mem_write(key, name.encode()+b"\0")
        put(node, "QI4xQ", base+0x191c240+32*i, 1, key)
        put(node+(40 if i in (0, 4, 5) else 32), "Q", actor)
    put(strings+0x508, "QQQ", keys[0], keys[5], keys[4])

    def get(at, fmt="Q"):
        return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))

    def service(u, at, size, _):
        r = at-base
        if r == 0xce09f0:
            assert u.reg_read(x.UC_X86_REG_R8) == 2
            put(get(u.reg_read(x.UC_X86_REG_RDX)+8)[0]+8, "QI", temp, 2)
            u.reg_write(x.UC_X86_REG_RAX, 1)
        elif r == 0xce0c10:
            # Supply the backing storage for BCFA30's list of project keys.
            index = (u.reg_read(x.UC_X86_REG_RCX)-temp-24)//32
            assert index in (0, 1)
            put(temp+index*32+8, "QI", temp+128+index*128, 16)
            u.reg_write(x.UC_X86_REG_RAX, 1)
        elif r == 0x1544f0:
            u.reg_write(x.UC_X86_REG_RAX, strings)
        u.reg_write(x.UC_X86_REG_RIP, stub)

    hooks = [u.hook_add(UC_HOOK_CODE, service, begin=base+r, end=base+r)
             for r in (0xce09f0, 0xce0c10, 0xeb1100, 0xce11f0, 0x1544f0)]
    try:
        for k in range(128):
            attached = (k//8) % 2
            scale = (0, 73, 100, 145)[k//4 % 4]
            put(actor+0x98, "H", scale)
            put(cache, "QI4xI", cache+64, (0, 1, 4, 4)[k % 4], 0)
            put(cache+0x28, "Q", wrappers[attached])
            put(manager+0x10, "QI4xI", manager+0x180, 16, 0)
            order = [(j+k) % 12 for j in range(12)]
            if k % 5 == 0:
                order = order[::2]
            put(offered+8, "Q8xI", offered+64, len(order))
            put(offered+64, f"{len(order)}Q", *(nodes[i] for i in order))
            for i, node in enumerate(nodes):
                put(node+8, "I", 1)
                if i in (0, 4, 5):
                    put(node+32, "ff", 0, 1)
            layouts = []
            for j, w in enumerate(wrappers):
                project, graph, slots, table = (w+a for a in (0x300, 0x500, 0x700, 0x800))
                put(w+0x200, "QQ", project, graph)
                put(graph+0xd8, "Q", slots)
                put(slots+16, "QI", slots+64, 12)
                put(project+0x88, "Q", table+512)
                put(project+0x98, "Q", table)
                layout = {}
                for i in range(12):
                    if ((k*11+i*7+j*3) % 13) < (k//16+j*2):
                        layout[i] = (1+i+k)*.125*(1 if j == 0 else -1)
                layouts.append(layout)
                # Put the keys in their native CE25F0 buckets. Handle hash
                # collisions via the next pointer in each occupied entry.
                u.mem_write(table, bytes(512))
                put(project+0x7c, "II", 16, 16-len(layout))
                buckets = {}
                for i in layout:
                    native.call(0xce25f0, arena+0x9000, keys[i])
                    buckets.setdefault(get(arena+0x9000, "I")[0] & 15, []).append(i)
                free = iter(i for i in range(16) if i not in buckets)
                for bucket, group in buckets.items():
                    for n, i in enumerate(group):
                        tail = next(free) if n+1 < len(group) else None
                        put(table+24*bucket, "Qi4xQ", keys[i], i, table+512 if tail is None else table+24*tail)
                        put(slots+64+4*i, "f", layout[i])
                        bucket = tail
            native.call(0xbc0b20, manager, offered)
            assert u.reg_read(x.UC_X86_REG_RAX) & 255 == 1
            bound = [nodes.index(ptr) for ptr in get(manager+0x180, f"{get(manager+32, 'I')[0]}Q")]
            assert all(get(node+8, "I")[0] == 1+(i in bound) for i, node in enumerate(nodes))
            yield dict(order=order, layouts=layouts, attached=attached, capacity=get(cache+8, "I")[0],
                       scale=scale, bound=bound, history=[get(nodes[i]+32, "f")[0] for i in (0, 4, 5)],
                       divisor=get(nodes[0]+36, "f")[0])
    finally:
        for hook in hooks:
            u.hook_del(hook)
        u.mem_write(base+0x17c8440, saved)
        u.mem_unmap(arena, 0x10000)
