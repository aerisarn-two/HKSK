"""High-process queue and airborne NPC actions through live named dispatch."""
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_actor import actor_frame
from native_machine import SM
from native_notify import Notify
from native_pump import schedule


class Actions(Notify):
    def __init__(self, native, arena, manager, wrappers, shift, config, feedback=None):
        super().__init__(native, arena, manager, wrappers, shift, config["notify"])
        self.layout = config["actions"]
        u, base, put = native.u, native.base, native.movement.put
        self.actor, self.process, self.middle, self.high, self.controller, self.frame, self.stub = (
            arena+i for i in (0x400, 0x800, 0xa00, 0xe00, 0x1400, 0x1800, 0x19f0))
        self.roots, self.nodes, self.forms = arena+0x2000, arena+0x3000, arena+0x5000
        self.queue = arena+0x1a00
        self.prepared = config.get("prepared")
        if feedback:
            self.actor, self.middle, self.high = feedback.actor, feedback.middle, feedback.high
            self.process, = self.get(self.actor+0xf8, "Q")
            put(self.actor+0x28, "I", 10)
            # Actor slot +3C8 installs the +E0 subobject as the post-channel functor.
            if not self.prepared:
                u.reg_write(x.UC_X86_REG_RSI, self.actor)
                u.reg_write(x.UC_X86_REG_RDI, feedback.frame)
                u.emu_start(base+0x6b63f0, base+0x6b63fb, count=2)
                assert self.get(feedback.frame+32, "Q")[0] == self.actor+0xe0
        self.trampolines = [(base+r, bytes(u.mem_read(base+r, 8))) for r in
                            (0x17c9170, 0x3243f28, 0x21a05f0, 0x31df410, 0x219e540, 0x219e548)]
        put(base+0x219e540, "QQ", 0, 0)  # initialized empty fixed string
        put(base+0x31df410, "Q", arena+0x7400)
        put(base+0x17c9170, "Q", self.stub+1)
        put(base+0x3243f28, "Q", self.stub+8)
        u.mem_write(self.stub+1, b"\xc3")
        self.graph_keys, self.words = {}, []
        for i, (offset, rva) in enumerate(((0x310, 0x1803e70), (0x318, 0x1803e88),
                                          (0x558, 0x1804330), (0x560, 0x1804348), (0x500, 0x1804270))):
            name = bytes(u.mem_read(base+rva, 32)).split(b"\0", 1)[0]
            assert name.decode() == self.layout["words"][i]
            key = arena+0x6010+64*i
            put(key-16, "I4xI", 0x7fff, len(name))
            u.mem_write(key, name+b"\0")
            self.graph_keys[offset] = key
            if feedback:
                put(config["feedback"][2]+offset, "Q", key)
        for i, w in enumerate(wrappers):
            project, graph = self.get(w+0x200, "QQ")
            slots = self.get(graph+0xd8, "Q")[0]
            first = 9 if feedback else 1
            words = self.get(slots+16, "Q")[0]+4*first
            self.words.append(words)
            put(slots+24, "I", first+5)
            put(words, "5i", *([-77]*5))
            table = arena+0x6200+i*256
            put(project+0x7c, "I", 1)
            put(project+0x88, "Q", table+192)
            if feedback:
                old, = self.get(project+0x98, "Q")
                put(old+7*24+16, "Q", table)
            else:
                put(project+0x98, "Q", table)
            layout = self.layout["slots"][i]
            for k, j in enumerate(layout):
                tail = table+24*(k+1) if k+1 < len(layout) else table+192
                put(table+24*k, "Qi4xQ", arena+0x6010+64*j, j+first, tail)
        put(self.actor, "Q", base+0x191b548)
        put(self.actor+0x1a, "B", 0x3e)
        put(self.actor+0x38, "Q", base+0x191bec0)
        put(self.actor+0xe0, "Q", base+0x191c100)
        put(self.actor+0xf8, "Q", self.process)
        self.npc, self.race, registry = arena+0x6500, arena+0x6800, arena+0x7000
        put(self.actor+0x40, "Q", self.npc)
        put(self.npc+0x1a, "B", 0x2b)
        put(self.npc+0x1f8, "f", 1)
        put(self.race+0xf8, "ff", 1, 1)
        put(self.npc+0x130, "Q", arena+0x1b00)  # empty attack map
        put(base+0x21a05f0, "Q", registry)
        put(registry+0x14, "I", 1)
        put(registry+0x20, "Q", registry+192)
        put(registry+0x30, "Q", registry+64)
        for i in range(3):
            key = registry+256+64*i
            put(key-16, "I4xI", 0x7fff, 5)
            u.mem_write(key, f"{i}.hkx\0".encode())
            if i < 2:
                put(registry+64+24*i, "QQQ", key, self.roots+256*i, registry+(88 if not i else 192))
        put(self.process+8, "QQ", self.middle, self.high)
        put(self.high+0x400, "I4xQ", 32, self.queue)
        put(manager+8, "I", 17)
        put(self.frame, "8fB", .03125, 0, 0, 0, 0, 0, 0, 0, 1)
        u.mem_write(self.stub, b"\xc3")
        for j, roots in enumerate(self.layout["roots"]):
            data = self.roots+256*j
            put(data+8, "Q4xI", data+64, len(roots))
            for i, index in enumerate(roots):
                put(data+64+8*i, "Q", self.ptr(index))
        for i, node in enumerate(self.layout["nodes"]):
            ptr = self.ptr(i)
            put(ptr+0x2c, "H", node["delay"])
            if node["name"]:
                put(ptr+0x50, "Q", self.keys[node["name"]])
            if node["children"]:
                put(ptr+0x30, "Q", ptr+0x80)
                put(ptr+0x88, "Q4xI", ptr+0xa0, len(node["children"]))
                for j, index in enumerate(node["children"]):
                    put(ptr+0xa0+8*j, "Q", self.ptr(index))
        self.defaults = base+0x219d180
        self.saved = bytes(u.mem_read(self.defaults, 0xd40))
        u.mem_write(self.defaults, bytes(0xd40))
        self.ids = [57, 58, *range(97, 106)]
        for j, action in enumerate(self.ids):
            put(self.forms+64*j+0x28, "I", j)
        self.hooks = [u.hook_add(UC_HOOK_CODE, self.observe, begin=a, end=a)
                      for a in [self.stub+1, *(base+r for r in (
                          0x4a6e70, 0x17e640, 0x6e2250, 0x10b9f0, 0x553580,
                          0x78db80, 0x554260, 0x6f329f, 0x689d30, 0x689de5))]]
        if feedback:
            for r in (0x6b62e0, 0xbcedb0):
                self.hooks.append(u.hook_add(UC_HOOK_CODE, self.observe, begin=base+r, end=base+r))

    def ptr(self, index):
        return 0 if index < 0 else self.nodes+256*index

    def observe(self, u, at, size, _):
        base, put = self.native.base, self.native.movement.put
        r = at-base
        rcx = u.reg_read(x.UC_X86_REG_RCX)
        result = 0
        if r == 0x6b62e0:
            assert rcx == self.actor+0xe0 and self.queued is None
            count, = self.get(self.high+0x410, "I")
            self.queued = self.get(self.queue, f"{count}i")
            self.sample = self.get(self.words[0]-32, "6i")
            assert self.sample == self.get(self.words[1]-32, "6i")
            return
        if r == 0xbcedb0:
            assert self.queued is not None and not self.get(self.high+0x410, "I")[0]
            return
        if at == self.stub+1:
            assert u.reg_read(x.UC_X86_REG_RDX) == base+0x191e780
            assert bytes(u.mem_read(rcx, 7)).lower() != b"pa_kill"
            u.reg_write(x.UC_X86_REG_RAX, 1)
            return
        if r == 0x78db80:
            table, source, target, action, priority = self.get(rcx, "QQQQI")
            assert (table, source, target, priority) == (base+0x18058f8, self.actor, 0, 2)
            self.calls.append(dict(id=self.ids[(action-self.forms)//64], tested=[], idle=-1, accepted=0,
                                   ack=[], writes=[]))
            if len(self.calls) == 1 and self.append:
                count, = self.get(self.high+0x410, "I")
                put(self.queue+count*4, "I", self.append)
                put(self.high+0x410, "I", count+1)
            return
        if r == 0x554260:
            self.calls[-1]["accepted"] = u.reg_read(x.UC_X86_REG_RAX) & 0xffffffff
            return
        if r in (0x6f329f, 0x689d30, 0x689de5):
            cooling = []
            for j in range(self.get(self.frame+144, "I")[0]):
                ptr = self.get(self.frame+192+j*8, "Q")[0]
                idle, duration = self.get(ptr, "Qf")
                cooling.append(((idle-self.nodes)//256, duration))
            self.calls[-1].update(success=bool(u.reg_read(x.UC_X86_REG_RAX) & 255),
                                  words=[self.get(w, "5i") for w in self.words], delays=cooling,
                                  states=[self.get(SM+d+0x80, "i")[0] for d in (0, self.shift)],
                                   pending=self.pending())
            if self.prepared:
                self.calls[-1]["tags"] = [self.get(w+20, "i")[0] for w in self.words]
            return
        if r == 0x553580:
            key, = self.get(u.reg_read(x.UC_X86_REG_RDX), "Q")
            self.calls[-1]["writes"].append((list(self.graph_keys.values()).index(key),
                                              u.reg_read(x.UC_X86_REG_R8) & 0xffffffff))
            return
        elif r == 0x4a6e70:
            index = (rcx-self.nodes-32)//256
            self.calls[-1]["tested"].append([index, *self.get(self.words[0], "5i")])
            if index not in self.failed:
                return  # native empty condition list
        elif r == 0x17e640:
            put(rcx, "I", 0)
            result = rcx
        elif r == 0x6e2250:
            request = u.reg_read(x.UC_X86_REG_RDX)
            idle = self.get(request+0x48, "Q")[0]
            if idle:
                self.calls[-1]["idle"] = (idle-self.nodes)//256
            self.calls[-1]["ack"].append(bool(u.reg_read(x.UC_X86_REG_R8) & 255))
            return
        elif r == 0x10b9f0:
            assert rcx == 16
            result = self.frame+256+16*self.get(self.frame+144, "I")[0]
        u.reg_write(x.UC_X86_REG_RAX, result)
        u.reg_write(x.UC_X86_REG_RIP, self.stub)

    def prepare(self, step, integrated=False):
        k = step+self.seed
        self.calls = []
        self.append = self.queued = None
        put = self.native.movement.put
        available = k % 7 != 2
        female = k % 2 == 1
        projects = None if k % 23 == 8 else [0, 2 if k % 13 == 3 else 1]
        put(self.npc+0x38, "B", female)
        put(self.npc+0x158, "Q", self.race if projects else 0)
        if projects:
            put(self.race+0x238, "QQ", *(self.race+0x900+64*i for i in projects))
        life = (0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 0, 0, 0)[k % 13]
        knock = (0, 6, 0, 0, 0, 3, 0, 0, 0, 0, 0)[k % 11]
        flag4, flag31 = k % 3 == 2, k % 17 == 0
        if self.seed >= 12:
            life = knock = 0
            flag31 = False
        if integrated:
            state, = self.get(self.actor+0xc8, "I")
            life, knock = state >> 21 & 15, state >> 25 & 7
            flag4 = flag31 = False
            available = True  # callback only runs with a manager
        else:
            put(self.middle+0x1a8, "Q", self.manager if available else 0)
            put(self.actor+0xc8, "II", life << 21 | knock << 25, flag4 << 4)
            put(self.actor+0xe8, "I", flag31 << 31)
        self.failed = [i for i in range(len(self.layout["nodes"])) if (k+3*i) % 8 == 3]
        disabled = [i for i in range(len(self.layout["nodes"])) if (k+5*i) % 9 == 0]
        cooling = [i for i in range(len(self.layout["nodes"])) if (k+7*i) % 11 == 2]
        for i in range(len(self.layout["nodes"])):
            put(self.ptr(i)+16, "I", 32 if i in disabled else 0)
        put(self.actor+0x68, "Q", self.frame+128)
        put(self.frame+128, "I4xQI", 8, self.frame+192, len(cooling))
        put(self.frame+168, "B", 16)  # 2F0EB0: yaw already marked dirty
        for j, index in enumerate(cooling):
            entry = self.frame+256+16*j
            put(self.frame+192+8*j, "Q", entry)
            put(entry, "Qf", self.ptr(index), 1.5)
        missing = []
        for j, action in enumerate(self.ids[2:], 2):
            valid, nonnull = (k+j) % 8 != 0, (k+2*j) % 11 != 0
            put(self.defaults+0xbc0+action, "B", valid)
            put(self.defaults+32+8*action, "Q", self.forms+64*j if nonnull else 0)
            if not (valid and nonnull):
                missing.append(action)
        return dict(available=available, air=None, append=None, missing=missing, disabled=disabled,
                    female=female, projects=projects, life=life, knock=knock, flag4=flag4, flag31=flag31,
                    failed=self.failed, cooling=cooling, calls=self.calls)

    def send(self, step):
        data = self.prepare(step)
        k = step+self.seed
        put = self.native.movement.put
        # Construct 57/58 via the real controller caller. Other frames
        # enqueue numeric channel actions and invoke the Actor +E0 sink.
        air = (57, 58, None, None, None)[k % 5]
        queued = [] if air else [97+k % 9, 97+(k+2) % 9, 97+k % 9]
        self.append = 97+(k+5) % 9 if queued and k % 4 == 1 else None
        velocity = (k % 8-5)*.75
        with actor_frame(self.native, self.actor, self.controller, True, (self.forms, self.forms+64),
                         self.graph_keys) as run:
            if air:
                put(self.controller+0x200, "i", 2)
                put(self.controller+0x98, "f", velocity)
                _, calls = run(self.frame, .03125, output=(2 if air == 57 else 0, -1, 0))
                assert [c[0] for c in calls] == ([] if air == 57 else ["VelocityZ"])
            else:
                for action in queued:
                    put(self.frame+64, "I", action)
                    self.native.call(0x6f3110, self.process, self.frame+64)
                assert self.get(self.queue, "3I") == tuple(queued)
                self.native.call(0x6b62e0, self.actor+0xe0, limit=500000)
        assert self.get(self.high+0x410, "I")[0] == 0
        assert self.get(self.actor+0x28, "I")[0] == 10 and self.get(self.manager+8, "I")[0] == 17
        return data | dict(air=air, queued=queued, append=self.append, velocity=velocity)

    def close(self):
        for hook in self.hooks:
            self.native.u.hook_del(hook)
        self.native.u.mem_write(self.defaults, self.saved)
        for address, value in self.trampolines:
            self.native.u.mem_write(address, value)


def layouts():
    names = ["JumpFall", "JumpLand", "Move", "Unused", "Missing"]
    for seed in range(24):
        nodes = [dict(name=name, children=children) for name, children in
                 (("JumpFall", []), ("JumpLand", []), ("Unused", [3, 5]), ("Move", [4]),
                  ("JumpFall", []), ("JumpLand", []), (None, [-1, 7, 8]), ("Missing", []), ("Move", []))]
        roots = [[0, 1]+[(i+seed+j*3) % 10-1 for i in range(9-j)] for j in range(2)]
        layouts = [dict(JumpFall=1, JumpLand=21, Move=6), dict(JumpLand=1, JumpFall=21, Move=7)]
        if seed % 2:
            layouts[1].update(Move=1, JumpLand=6)
        for i, node in enumerate(nodes):
            node["delay"] = (0, 1, 17, 0)[(i+seed) % 4]
        words = ["iSyncIdleLocomotion", "iSyncTurnState", "iSyncForwardState", "iSyncStrafeState", "VelocityZ"]
        slots = [list(range(5)), [i for i in range(5) if (seed+i) % 3]]
        config = dict(payloads=None, first=seed % 3, mask=seed % 4, limits=[100, 100],
                      shared=False, mute=seed % 4 == 2, jobs=bool(seed & 2),
                      notify=dict(seed=seed, names=names, layouts=layouts),
                      actions=dict(roots=roots, nodes=nodes, words=words, slots=slots))
        yield config


def action_graphs(native):
    for config in layouts():
        yield dict(**config, rows=list(schedule(native, 900, .03125, .35, False, False, config)))
