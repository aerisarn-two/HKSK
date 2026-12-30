"""Two state machines in one 58510 update, including the 59400 lookup table."""
import itertools
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_machine import SM, graph_steps


CHILD = 0x134010


class Probe:
    collect = True

    def __init__(self, native):
        self.native = native
        self.hooks = [native.u.hook_add(UC_HOOK_CODE, self.observe, begin=native.base+a, end=native.base+a)
                      for a in (0xaf2340, 0xaf2940, 0xaf2690, 0xaf2950, 0xaf7339)]

    def begin(self):
        self.events, self.steps, self.lifecycle, self.indices = [], [], [], []

    def observe(self, u, address, size, data):
        rva = address - self.native.base
        if rva == 0xaf7339:
            assert u.reg_read(x.UC_X86_REG_RSI) == CHILD
            self.indices.append(u.reg_read(x.UC_X86_REG_EAX))
            return
        node = u.reg_read(x.UC_X86_REG_RCX)
        assert node in (SM, CHILD)
        if rva == 0xaf2940:
            event, = struct.unpack("<i", u.mem_read(u.reg_read(x.UC_X86_REG_R8), 4))
            self.events.append([node == CHILD, event])
        elif rva == 0xaf2690:
            delta, = struct.unpack("<f", struct.pack("<I", u.reg_read(x.UC_X86_REG_XMM2) & 0xffffffff))
            self.steps.append([node == CHILD, delta])
        else:
            assert node == CHILD
            self.lifecycle.append(rva == 0xaf2340)

    def snapshot(self):
        read = self.native.u.mem_read
        state = None
        if read(CHILD + 0x88, 1)[0]:
            count, = struct.unpack("<i", read(CHILD + 0xb8, 4))
            effects = []
            for j in range(count):
                effect, target = struct.unpack("<Q24xi", read(CHILD + 0x800 + j*40, 36))
                effects.append([target, struct.unpack("<f", read(effect + 0x84, 4))[0]])
            state = [struct.unpack("<i", read(CHILD + 0x80, 4))[0],
                     *struct.unpack("<f4xi", read(CHILD + 0xf0, 12)), effects]
        return [state, self.events, self.steps, self.lifecycle, self.indices]

    def close(self):
        for hook in self.hooks:
            self.native.u.hook_del(hook)


def install(native, graph, clips, spec):
    put, u = native.movement.put, native.u
    u.mem_write(0x134000, bytes(4096))
    put(SM + 0x7c, "i", -1)
    put(CHILD, "Q", native.base + 0x19e37f0)
    put(CHILD + 0x28, "B", 1)
    put(CHILD + 0x48, "i", 98)
    put(CHILD + 0x68, "7i", 22, -1, -1, -1, -1, -1, -1)
    put(CHILD + 0x85, "B", 3)
    put(CHILD + 0xfc, "i", -1)
    put(CHILD + 0x90, "QII", CHILD + 0x110, 2, 2)
    put(CHILD + 0xa8, "Q", CHILD + 0x130)
    put(CHILD + 0x130, "QII", CHILD + 0x150, 2, 7)
    u.mem_write(CHILD + 0x150, b"\xff"*128)
    for i in range(4):
        put(CHILD + 0xb0 + i*16, "QII", CHILD + 0x800 + i*128, 0, 3)
    for i, key in enumerate((22, 32)):
        state = CHILD + 0x200 + i*0x200
        put(CHILD + 0x110 + i*8, "Q", state)
        put(CHILD + 0x150 + 16*(key >> 4), "QQ", key, i)
        put(state + 0x50, "QQ", state + 0x80, clips[1+i])
        put(state + 0x68, "ifB", key, 1, True)
        put(state + 0x90, "QII", state + 0xa0, 1, 1)
        put(state + 0xd0, "iiiihh", 2, 32 if not i else 22, -1, -1, 0, 0)
        if spec["childFade"]:
            put(state + 0xc0, "Q", 0x13bf00)
        for side in range(2):
            events = state + 0x100 + 64*side
            put(state + 0x40 + 8*side, "Q", events)
            put(events + 16, "QII", events + 32, 1, 1)
            put(events + 32, "i", 60 + i + 2*side)
    # Graph+0xb0: two 48-byte machine descriptors, pointer->descriptor
    # map and a parent-state-index -> nested-descriptor-index array.
    table = CHILD + 0x600
    put(graph + 0xb0, "Q", table)
    put(table + 16, "QII", table + 0x60, 2, 2)
    put(table + 0x30, "QII", table + 0xd0, 2, 7)
    u.mem_write(table + 0xd0, b"\xff"*128)
    for i, node in enumerate((SM, CHILD)):
        put(table + 0xd0 + i*16, "QQ", node, i)
        put(table + 0x60 + i*48, "Q", node)
    put(table + 0x80, "Q", table + 0x150)
    put(table + 0x150, "QII4i", table + 0x160, 4, 4, -1, 1, -1, -1)
    put(0x138558 + 128, "Q", CHILD)
    put(0x138558 + 256, "Q", clips[3])
    for i, (event, target, source, dest) in enumerate((
            (1, 1, -1, spec["target"]), (spec["event"], 2, spec["guard"], -1), (3, 0, -1, -1))):
        edge = 0x139000 + (i+1)*0x500 + 32
        flags = (0x1000 if source >= 0 else 0) | (0x2000 if dest >= 0 else 0)
        put(edge + 48, "iiiihh", event, target, source, dest, 0, flags)
        if not spec["seconds"]:
            put(edge + 32, "Q", 0)
    put(0x139a18, "I", 1)
    return Probe(native)


def scenario(native, target=32, guard=22, event=2, seconds=0, mode=1, dt=.1, sequence=None,
             child_fade=False, cues=None):
    spec = dict(target=target, guard=guard, event=event, seconds=seconds, childFade=child_fade)
    sequence = sequence or [[], [1], [2], [], [], [], [3], [], [], [], [1, 2], [], [], []]
    return graph_steps(native, cues or [(0, 5), (.175, 10)], [(events, dt) for events in sequence],
                       [0, .125, .2, .25], seconds=seconds, mode=mode, flags=[0]*4,
                       sync=[(1, 1, []), (1.2, .75, []), (1.375, 1.3, []), (2, 1, [])], nested=spec)


def vectors(native):
    # Non-contiguous child IDs deliberately differ from their array indices.
    for target, guard, dt, (seconds, mode, fade) in itertools.product(
            (-1, 22, 32), (-1, 22, 32), (1/30, .1, .125),
            [(0, 1, False)] + [(.25, m, f) for m in (1, 2, 3) for f in (False, True)]):
        wait = [[]] * (int(seconds / dt) + 2)
        sequence = [[], [1], [2]] + wait + [[3]] + wait + [[1, 2]] + wait
        yield scenario(native, target, guard, 2, seconds, mode, dt, sequence, fade)
    for target, mode, dt in itertools.product((22, 32), (1, 2, 3), (1/30, .1)):
        # A fading child can change its own state after its parent left.
        yield scenario(native, target, -1, 4, .25, mode, dt, [[1], [4], [2], [2]] + [[]]*9)
        # Trigger the parent from the second pass; its entry notifications
        # and those of the newly activated child wait until the next pass.
        yield scenario(native, target, -1, 4, .25, mode, dt, [[], [2], [], [4]] + [[]]*10,
                       True, [(0, 1), (.175, 10)])
