"""Replay alternating 553FC0 and 67C380 calls on the same actor and projects."""
import math
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_channels import CHANNELS
from native_movement import bits
from native_selection import install_mover


class Feedback:
    def __init__(self, native, arena, manager, wrappers, frame, config):
        self.native, self.actor, self.frame = native, config["actor"], frame
        self.manager, self.seed = manager, config["seed"]
        self.middle, high, strings = config["feedback"]
        self.high = high
        self.prepared = config.get("prepared", False)
        self.jobs = None
        self.physical = config.get("physical")
        self.interval = config.get("interval", .03125)
        u, base, put = native.u, native.base, native.movement.put
        self.stub, cache, self.actions = arena+0x1000, arena+0x1100, arena+0x1200
        install_mover(native, self.actor, arena+0x1400, arena+0x1800, arena+0x1b00, self.stub)
        u.mem_write(self.stub, b"\xc3"*3)
        self.saved = bytes(u.mem_read(base+0x17c8e58, 8))
        put(base+0x17c8e58, "Q", self.stub+1)
        put(manager+8, "I", 17)
        put(high+0x400, "I4xQ", 16, self.actions)
        put(self.middle+0x1b0, "Q", cache)
        self.capacity = (1, 3)[self.seed//2 % 2]
        put(cache, "QI4xI", cache+64, self.capacity, 0)
        put(cache+0x28, "Q", wrappers[self.seed % 2])
        put(self.actor+0xc0, "Q", base+0x191c018)
        self.scale = (73, 100, 145)[self.seed//4 % 3]
        put(self.actor+0x98, "H", self.scale)
        order = (0, 2, 3, 4, 5, 6)
        put(manager+0x10, "Q8xI", arena+0x800, len(order))
        names = [CHANNELS[i][0] for i in order]+["bIsSynced", "bSpeedSynced"]
        for j, name in enumerate(names):
            key = arena+0x410+64*j
            put(key-16, "I", 0x7fff)
            u.mem_write(key, name.encode()+b"\0")
            if j in (0, 6, 7):
                put(strings+{0: 0x508, 6: 0x578, 7: 0x580}[j], "Q", key)
            if j < len(order):
                i, node = order[j], arena+64*j
                put(arena+0x800+8*j, "Q", node)
                put(node, "QI4xQ", base+0x191c240+32*i, 1, key)
                if i in (0, 4, 5):
                    put(node+32, "ffQ", 0, self.scale*struct.unpack("<f", struct.pack("<f", .01))[0], self.actor)
                else:
                    put(node+32, "Q", self.actor)
        self.words = []
        for j, w in enumerate(wrappers):
            put(w, "Q", base+0x1a07d78)
            project, graph = self.get(w+0x200, "QQ")
            table = arena+0x2000+512*j
            put(project+0x7c, "I", 1)
            put(project+0x88, "Q", table+256)
            put(project+0x98, "Q", table)
            slots = self.get(graph+0xd8)[0]
            put(slots+24, "I", 9)
            words = self.get(slots+16)[0]+4
            self.words.append(words)
            put(words, "8i", *([0]*8))
            for k in range(8):
                tail = table+24*(k+1) if k < 7 else table+256
                put(table+24*k, "Qi4xQ", arena+0x410+64*k, k+1, tail)
        self.hooks = [u.hook_add(UC_HOOK_CODE, self.observe, begin=a, end=a) for a in
                      (self.stub, self.stub+1, base+0x6b1160, base+0x6b60b0, base+0xbc0680)]
        if self.prepared:
            self.viewer, self.root = arena+0x3000, arena+0x3200
            self.settings = [(base+r, bytes(u.mem_read(base+r, 8))) for r in
                             (0x20b6c10, 0x20b6b98, 0x32432cc, 0x31df3d0, 0x31df3d8)]
            put(base+0x31df3d0, "QI", 0, 0)  # no secondary equipment graphs
            put(base+0x32432cc, "fI", .06666667, 0)
            for r in (0x671bf0, 0x65c480, 0x553fc0, 0x2fdf4b, 0xbd3350):
                self.hooks.append(u.hook_add(UC_HOOK_CODE, self.update, begin=base+r, end=base+r))
            if config.get("scheduled"):
                from native_jobs import ActorJobs
                self.jobs = ActorJobs(self, arena+0x3400, config["ordinary"])

    def get(self, at, fmt="Q"):
        return struct.unpack("<"+fmt, self.native.u.mem_read(at, struct.calcsize("<"+fmt)))

    def observe(self, u, at, size, _):
        if at == self.stub:
            self.observed.append(self.get(self.middle+0x2a8, "f")[0])
            self.native.movement.put(u.reg_read(x.UC_X86_REG_RDX)+0x98, "7f", *self.command)
        elif at == self.stub+1:
            a, b = [struct.unpack("<f", struct.pack("<I", u.reg_read(r) & 0xffffffff))[0]
                    for r in (x.UC_X86_REG_XMM0, x.UC_X86_REG_XMM1)]
            u.reg_write(x.UC_X86_REG_XMM0, bits(math.fmod(a, b)))
        else:
            self.trace.append(at-self.native.base)

    def update(self, u, at, size, _):
        r = at-self.native.base
        if r == 0x553fc0:
            frame = u.reg_read(x.UC_X86_REG_RDX)
            assert self.get(frame+8, "4Q") == (
                self.native.base+0x6b2320, self.actor, self.viewer+0xa0, self.actor+0xe0)
            self.data.update(result=self.get(frame+0x28, "H5B"), after=self.get(self.actor+0x204, "I")[0])
            self.trace.clear()  # prediction queried the manager before the gate
        elif r == 0x2fdf4b:
            self.ran = bool(u.reg_read(x.UC_X86_REG_RAX) & 255)
        elif r == 0xbd3350:
            # The movement worker may also use BD3350 on a full actor
            # cache. Count only the three selected-wrapper prediction sites.
            caller = self.get(u.reg_read(x.UC_X86_REG_RSP))[0]-self.native.base
            if caller in (0x6b14a1, 0x6b14c1, 0x6b14e1):
                self.data["reads"] += 1
        else:
            u.reg_write(x.UC_X86_REG_RAX, self.viewer if r == 0x65c480 else 0)
            u.reg_write(x.UC_X86_REG_RIP, self.stub+2)

    def prepare(self, k, actions, enabled):
        base, put = self.native.base, self.native.movement.put
        flags = (int(enabled) << 8) | ((k % 7 in (1, 2)) << 17) | ((k % 5 == 3) << 23)
        distant, jobs, predict = k % 5 in (0, 1), k % 4 != 2, k % 11 != 0
        put(self.actor+0x204, "I", flags)
        put(actions.npc, "Q", base+0x185ec20)
        height = (1, .83, 1.12)[self.seed % 3]
        race = (1.07, .91)
        put(actions.npc+0x1f8, "f", height)
        put(actions.race+0xf8, "ff", *race)
        put(actions.frame+128+0x68, "Q", self.root)
        put(self.root+0xf4, "I", distant << 20)
        put(base+0x20b6c10, "B", jobs)
        put(base+0x20b6b98, "B", predict)
        disable = [(k+j*3) % 7 == 2 for j in range(2)]
        for w, flag in zip(self.words, disable):
            put(w+56, "I", flag)
        self.data = dict(flags=flags, distant=distant, jobs=jobs, predict=predict, disable=disable, reads=0,
                         height=height, race=race)
        self.ran = None
        if self.jobs:
            if self.physical:
                self.physical.attach(self, actions)
            self.data["displacement"] = self.jobs.run(k)
        else:
            self.native.call(0x2fdeb0, self.actor, xmm1=.03125, limit=1200000)
        assert self.ran is not None
        return bool(self.data["result"][1]), self.ran

    def run(self, step, actions=None):
        k = step+self.seed
        put = self.native.movement.put
        enabled, force, available = k % 5 != 2, k % 7 in (1, 2), k % 9 != 4
        sync, speed_sync, frozen = k % 6 in (0, 1), k % 4 != 0, k % 8 == 3
        put(self.actor+0x204, "I", 256 if enabled else 0)
        put(self.frame+0x2a, "B", force)
        put(self.middle+0x1a8, "Q", self.manager if available else 0)
        put(self.high+0x46d, "B", frozen)
        if not actions:
            put(self.high+0x410, "I", 0)  # isolated sampler
        put(self.words[self.seed % 2]+24, "ii", sync, speed_sync)
        self.command = ((.24, -.1, -2.6, 0, .35, -.15, -.4), (-.7, .33, .85, 5, -.8, .2, .001),
                        (.125, 0, 0, 47.8, 0, 0, .02), (0, 0, 2.71, 3, -.25, -.1, .2))[k % 4]
        if self.physical and k % 4 == 2:
            self.command = (.125, 0, 0, 90, 0, 0, .02)
        self.trace, self.observed = [], []
        if self.prepared:
            force, ran = self.prepare(k, actions, enabled)
        else:
            self.native.call(0x553fc0, self.actor+0x38, self.frame, limit=1200000)
            ran = bool(self.native.u.reg_read(x.UC_X86_REG_RAX) & 255)
        gate = ([] if force else [0x6b1160]) + ([0x6b60b0] if force or enabled else []) + (
            [0xbc0680] if ran else [])
        # A subscribed transform sink can independently query the manager
        # again (6B7C40) and visit both wrappers' ragdoll predicates.
        assert self.trace[:len(gate)] == gate and all(r == 0x6b60b0 for r in self.trace[len(gate):])
        assert self.get(self.manager+8, "I")[0] == 17
        values = self.get(self.words[0], "6i")
        assert values == self.get(self.words[1], "6i")
        if actions and ran:
            assert actions.sample == values
        return dict(enabled=enabled, force=force, available=available, ran=ran, frozen=frozen, capacity=self.capacity,
                    speedSync=speed_sync, active=sync, scale=self.scale, command=self.command, values=values,
                    actions=(actions.queued or ()) if actions else self.get(self.actions, f"{self.get(self.high+0x410, 'I')[0]}i"),
                    observed=self.observed, **({"update": self.data} if self.prepared else {}))

    def close(self):
        if self.jobs:
            self.jobs.close()
        if self.prepared:
            for at, data in self.settings:
                self.native.u.mem_write(at, data)
        for hook in self.hooks:
            self.native.u.hook_del(hook)
        self.native.u.mem_write(self.native.base+0x17c8e58, self.saved)
