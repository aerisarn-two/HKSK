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
