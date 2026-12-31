"""Actor graph callback → selected iState → MOVT → MovementTypeChange."""
import struct
from unicorn import UC_HOOK_CODE, UC_HOOK_MEM_WRITE
from unicorn import x86_const as x
from native_machine import STATES
from native_movement import bits
from native_pump import schedule


class MovementTypes:
    def __init__(self, native, arena, manager, wrappers, frame, config, feedback=None, actions=None):
        self.native, self.wrappers, self.manager = native, wrappers, manager
        self.seed = config["movt"]
        u, base, put = native.u, native.base, native.movement.put
        (self.actor, self.process, middle, high, race, self.mover, self.receiver, self.stub, self.message,
         forms, registry, overrides) = (arena+j for j in
            (0, 0x400, 0x800, 0xc00, 0x1200, 0x1800, 0x1a00, 0x1c00, 0x1e00, 0x2000, 0x2800, 0x3000))
        self.feedback = feedback
        if feedback:
            self.actor, self.process, middle, high, race = (
                feedback.actor, actions.process, feedback.middle, feedback.high, actions.race)
            self.mover, = self.get(self.actor+0x150)
            u.mem_write(high+0xf0, bytes(64))
        self.current = high+0xf0
        self.saved = [(base+r, bytes(u.mem_read(base+r, size))) for r, size in (
            (0x326fb40, 8), (0x3350a40, 8), (0x209a294, 36), (0x21a4280, 16))]
        assert bytes(u.mem_read(base+0x1a06360, 7)) == b"iState\0"
        assert bytes(u.mem_read(base+0x1ac3de0, 26)) == b"IMovementMessageInterface\0"
        put(base+0x326fb40, "Q", base+0x1a06360)
        put(base+0x3350a40, "Q", base+0x1ac3de0)
        if self.get(base+0x369ac98, "I")[0] != 2:
            self.saved.append((base+0x369ac98, bytes(u.mem_read(base+0x369ac98, 4))))
            put(base+0x369ac98, "I", 2)
        put(base+0x21a4280, "I", 0)  # unresolved handle; use cached +200
        if not feedback:
            put(frame+8, "QQ", base+0x6b2320, self.actor)
        put(self.actor+0x38, "Q", base+0x191bec0)
        put(self.actor+0xb8, "Q", self.receiver+64)
        put(self.actor+0xf8, "Q", self.process)
        put(self.actor+0x150, "Q", self.mover)
        put(self.actor+0x1f8, "Q", race)
        put(self.process+8, "QQ", middle, high)
        put(middle+0x1a8, "Q", manager)
        put(manager+8, "I", 17)
        put(self.mover, "Q", base+0x192f0e8)
        put(self.mover+0x48, "I4xQ", 2, arena+0x3600)
        put(arena+0x3610, "QQ", base+0x1ac3de0, self.receiver)
        put(self.receiver, "Q", self.receiver+32)
        put(self.receiver+48, "Q", self.stub+1)
        put(self.receiver+72, "Q", self.stub+2)
        u.mem_write(self.stub, b"\xc3"*3)
        self.names = {0: None}
        keys = []
        for j, name in enumerate(config["names"]):
            key = arena+0x3810+64*j
            put(key-16, "I", 0x7fff)
            u.mem_write(key, name.encode()+b"\0")
            self.names[key] = name
            keys.append(key)
        self.words = []
        self.tagged = "tags" in config
        for j, w in enumerate(wrappers):
            project, graph = self.get(w+0x200, "QQ")
            slots, = self.get(graph+0xd8)
            index = 14 if feedback else 1
            self.words.append(self.get(slots+16)[0]+4*index)
            table = arena+0x4000+j*256
            if feedback:
                # Prepend both keys to the shared channel/action bucket.
                assert self.get(slots+24, "I")[0] == index
                put(slots+24, "I", index+2)
                put(table+24, "Qi4xQ", base+0x18043a8, index+1, self.get(project+0x98)[0])
                put(config["feedback"][2]+0x588, "Q", base+0x18043a8)
            else:
                put(slots+24, "I", 2)
                put(project+0x7c, "I", 1)
                put(project+0x88, "Q", table+24)
            put(project+0x98, "Q", table)
            put(table, "Qi4xQ", base+0x1a06360 if config["exposed"][j] else keys[0], index, table+24)
            order = config["order"][j]
            put(project+0xe8, "Q8xI", table+64, len(order))
            put(table+64, f"{len(order)}Q", *(keys[k] for k in order))
            if self.tagged:
                # Direct C44D70 rewrite result: initial state is untagged.
                # Run the actual listener vtables on entry/exit in the pump.
                storage = arena+0x4400+512*j
                put(graph+0x30, "Q", w)
                put(w+0x1c0, "I4xQ", 4, storage)
                put(self.words[-1], "i", 0)
                for i, value in enumerate(config["tags"][j]):
                    if value is None:
                        continue
                    state, = self.get(STATES+graph-0x131000+i*8)
                    ptr = storage+128+64*i
                    put(state+0x30, "QII", ptr, 1, 1)
                    put(ptr, "QQ8xii", ptr+8, base+0x1a12bc8, value, 2)
        put(base+0x209a294, "I", 1)
        put(base+0x209a2a0, "Q", registry+256)
        put(base+0x209a2b0, "Q", registry)
        for j, values in enumerate(config["types"]):
            form = forms+256*j
            put(form+0x20, "Q14f", keys[j], *values)
            tail = registry+24*(j+1) if j+1 < len(config["types"]) else registry+256
            put(registry+24*j, "QQQ", keys[j], form, tail)
        put(race+0x448, "Q8xI", overrides, len(config["overrides"]))
        for j, (index, values) in enumerate(config["overrides"]):
            put(overrides+56*j, "Q11f", forms+256*index, *values)
        self.hooks = [u.hook_add(UC_HOOK_CODE, self.observe, begin=a, end=a) for a in
                      (self.stub+1, self.stub+2, *(base+r for r in
                       (0xbcedb0, 0x6b2320, 0xbccea0, 0xbd0560, 0x702560, 0x6b5355, 0x1573e0, 0xce3250, 0xce3510,
                        0xeb2360)))]
        if self.tagged:
            for ptr in self.words:
                self.hooks.append(u.hook_add(UC_HOOK_MEM_WRITE, self.write, begin=ptr, end=ptr+3))

    def write(self, u, access, at, size, value, _):
        assert size == 4
        self.writes.append([self.words.index(at), value])

    def get(self, at, fmt="Q"):
        return struct.unpack("<"+fmt, self.native.u.mem_read(at, struct.calcsize("<"+fmt)))

    def profile(self, ptr):
        key, *values = self.get(ptr, "Q14f")
        return [self.names[key], values]

    def observe(self, u, at, size, _):
        base = self.native.base
        r = at-base
        rcx, rdx = (u.reg_read(reg) for reg in (x.UC_X86_REG_RCX, x.UC_X86_REG_RDX))
        if r == 0xbcedb0:
            self.slot = self.wrappers.index(rcx)
            if self.slot == 0:
                self.immediate = len(self.writes)
        elif r == 0x6b2320:
            assert rcx == self.actor
            self.calls.append(self.slot)
        elif r == 0xbccea0:
            assert (self.slot in self.calls) == (self.get(rcx+0x243, "B")[0] == 0)
        elif r == 0xbd0560:
            self.reads.append(self.wrappers.index(rcx))
            if self.tagged:
                self.sampled.append(self.get(self.words[self.reads[-1]], "i")[0])
        elif r == 0x702560:
            assert rcx == self.process
            self.stores.append(self.slot)
        elif r == 0x6b5355:
            assert rdx == 0x90
            u.reg_write(x.UC_X86_REG_RAX, self.message)
            u.reg_write(x.UC_X86_REG_RIP, at+size)
        elif at == self.stub+1:
            msg, = self.get(rdx)
            assert rcx == self.receiver and msg == self.message and self.get(msg)[0] == base+0x19310a0
            self.sent.append([self.slot, self.profile(msg+16), self.profile(msg+80)])
            self.native.movement.put(msg+8, "I", 3)  # observer retains one reference
        elif at == self.stub+2:
            assert rcx == self.actor+0xb8 and rdx == 30
            u.reg_write(x.UC_X86_REG_XMM0, bits(self.speed))
        else:
            u.reg_write(x.UC_X86_REG_RAX, 0)
            u.reg_write(x.UC_X86_REG_RIP, self.stub)

    def prepare(self, step):
        put = self.native.movement.put
        k = step+self.seed
        self.calls, self.reads, self.stores, self.sent = [], [], [], []
        self.writes, self.sampled = [], []
        if self.tagged:
            states = [self.get(ptr, "i")[0] for ptr in self.words]
        else:
            states = [(0, 0, 1, 2, -1, 3, 5, 1, 0, 2, 1)[(k+3*j) % 11] for j in range(2)]
            for ptr, state in zip(self.words, states):
                put(ptr, "i", state)
        listener = k % 7 != 5
        blocked = bool(self.get(self.process+0x137, "B")[0]) if self.feedback else k % 9 == 2
        scale = self.feedback.scale if self.feedback else (73, 100, 145)[k % 3]
        self.speed = (100, 0, -85.25, 117.5, 50)[k % 5]
        load, mode = (0, 12.5, 90, 150, 200)[k//2 % 5], k % 8
        status = 7 if k % 4 == 2 else 1
        put(self.actor+0x98, "H", scale)
        put(self.actor+0xcc, "I", mode << 5)
        put(self.actor+0x200, "f", load)
        put(self.process+0x137, "B", blocked)
        put(self.current-0xf0+0x2d8, "h", status)
        put(self.mover+0x100, "I", 2 if listener else 1)
        return dict(states=states, blocked=blocked, listener=listener, scale=scale, speed=self.speed,
                    load=load, mode=mode, status=status)

    def snapshot(self):
        assert self.get(self.manager+8, "I")[0] == 17
        data = dict(calls=self.calls, reads=self.reads, stores=self.stores, sent=self.sent, current=self.profile(self.current))
        if self.tagged:
            data.update(writes=self.writes, sampled=self.sampled, after=[self.get(ptr, "i")[0] for ptr in self.words])
            if self.feedback:
                # Direct air actions can change tags even if no wrapper ran.
                data["immediate"] = self.immediate if self.feedback.ran else len(self.writes)
        return data

    def close(self):
        for hook in self.hooks:
            self.native.u.hook_del(hook)
        for ptr, data in self.saved:
            self.native.u.mem_write(ptr, data)


def layouts(tagged):
    for seed in range(24):
        types = [[(i+1)*17.75+j*3.125 for j in range(14)] for i in range(3)]
        overrides = [[i, [12.4+3.1*j+(j % 2)*35+i*6 for j in range(11)]] for i in (1, 2, 1)]
        overrides[-1][1][0] = 777
        config = dict(movt=seed, names=["Walk", "Run", "Swim", "Unknown"], types=types, overrides=overrides,
                      order=[[0, 1, 2, 3], [2, 0, 3, 1]], exposed=[seed % 8 != 3, seed % 8 != 5],
                      payloads=None, first=seed % 3, mask=seed % 4, limits=[100, 100],
                      shared=False, mute=seed % 2 == 0, jobs=False)
        if tagged:
            config.update(tags=[[None, 1, 3, 2], [None, 3, 2, 1]], exposed=[True, True])
        yield config


def movement_types(native, tagged=False):
    for config in layouts(tagged):
        rows = list(schedule(native, 900, .03125, .35, False, False, config))
        if tagged:
            assert rows == list(schedule(native, 900, .03125, .35, False, False, config | dict(jobs=True)))
        yield dict(**config, rows=rows)
