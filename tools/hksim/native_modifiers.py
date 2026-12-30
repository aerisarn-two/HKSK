"""State-local hkbModifierGenerator fixtures for the 58510 graph scheduler."""
import itertools
import struct
from unicorn import UC_HOOK_CODE, UC_HOOK_MEM_WRITE
from unicorn import x86_const as x
from native_machine import SM, graph_steps


def member_roles(native, pe):
    """59474 after path lookup. Supply the actual hkClassMember, observe both direction flags."""
    u, base, put = native.u, native.base, native.movement.put
    fields = [(0x19fba70 + 80*i, f"bIsActive{i}", 0x50 + 2*i, 1, 1) for i in range(5)]
    fields += [(0x19cb2b0, "alarmTimeSeconds", 0x50, 11, 0),
               (0x19fcd50, "alarmTimeSeconds", 0x50, 11, 0),
               (0x19fcda0, "resetAlarm", 0x68, 1, 0)]
    roles = {}
    stack, group, record = native.stack - 0x48, 0x134000, 0x134080
    for rva, name, offset, kind, output in fields:
        member = base + rva
        if (pe.cstr(pe.qword(member)) != name or u.mem_read(member + 24, 1)[0] != kind or
                int.from_bytes(u.mem_read(member + 30, 2), "little") != offset):
            raise ValueError(name)
        put(stack + 0x30, "Q", member)
        put(stack + 0x58, "B", kind)
        put(group + 36, "B", 0)
        put(record + 36, "B", 255)
        for reg, value in [(x.UC_X86_REG_RSP, stack), (x.UC_X86_REG_RBX, record), (x.UC_X86_REG_RSI, group)]:
            u.reg_write(reg, value)
        u.emu_start(base + 0xaffbec, base + 0xaffc1f, count=500)
        if (u.reg_read(x.UC_X86_REG_RIP) != base + 0xaffc1f or
                any(u.mem_read(p + 36, 1)[0] != output for p in (group, record))):
            raise ValueError(f"Unexpected binding direction: {name}")
        roles[name] = (offset, kind, u.mem_read(record + 36, 1)[0])
    return roles


class Probe:
    def __init__(self, native, words, timers):
        self.native, self.words, self.timers = native, words, timers
        self.updates, self.writes = [], []
        self.hooks = [native.u.hook_add(UC_HOOK_CODE, self.observe, begin=native.base+a, end=native.base+a)
                      for a in (0xb18fa0, 0xbbbd30)]
        if words:
            self.hooks.append(native.u.hook_add(UC_HOOK_MEM_WRITE, self.write, begin=words, end=words+3))

    def write(self, u, access, address, size, value, data):
        assert address == self.words and size == 4
        self.writes.append(value)

    def observe(self, u, address, size, data):
        node = u.reg_read(x.UC_X86_REG_RCX)
        delta, = struct.unpack("<f", struct.pack("<I", u.reg_read(x.UC_X86_REG_XMM2) & 0xffffffff))
        self.updates.append((self.timers.index(node), delta, u.mem_read(node + 0x68, 1)[0]
                             if address == self.native.base + 0xbbbd30 else 0))

    def begin(self, value):
        self.updates.clear()
        self.writes.clear()
        if self.words:
            self.native.movement.put(self.words, "I", value)

    def snapshot(self):
        read = self.native.u.mem_read
        elapsed = [struct.unpack("<f", read(t + (0x6c if self.words and i else 0x68), 4))[0]
                   for i, t in enumerate(self.timers)]
        word = struct.unpack("<I", read(self.words, 4))[0] if self.words else None
        return [self.updates.copy(), elapsed, word, self.writes.copy()]

    def close(self):
        for hook in self.hooks:
            self.native.u.hook_del(hook)


def wrap(native, graph, states, spec):
    from native_blender import bind_reals
    put = native.movement.put
    put(SM + 0x7c, "i", -1)
    wrappers, timers, fields = [], [], []
    for i, state in enumerate(states):
        root = 0x134010 + i*0x400
        group, timer, latch = root+0x100, root+0x200, root+0x300
        wrappers.append(root)
        timers.append(timer)
        for node, table in [(root, 0x19de798), (group, 0x19e0e00), (latch, 0x1a04618),
                            (timer, 0x1a04df8 if i else 0x19e1ef0)]:
            native.u.mem_write(node, bytes(128))
            put(node, "Q", native.base + table)
            put(node + 0x28, "B", 1)
            put(node + 0x48, "B", 1)
        put(timer + 0x50, "f4xi", spec["alarm"], spec["event"] if i == 0 else 60+i)
        if spec.get("single"):
            put(root + 0x48, "QQ", timer, state)
            put(timer, "Q", native.base + 0x19e1ef0)
            if spec["bound"]:
                # Read the same REAL as the first blender's blendParameter.
                native.u.mem_write(group, bytes(128))
                native.u.mem_write(latch, bytes(128))
                put(timer + 16, "Q", group)
                put(group + 16, "QIIi", latch, 1, 1, -1)
                offset, kind, output = native.modifier_roles["alarmTimeSeconds"]
                put(latch + 16, "iiiibBBBB", offset+1, 0, 0, 0, -1, 0, kind, 4, output)
            continue
        put(root + 0x48, "QQ", group, state)
        put(group + 0x50, "QII", group + 96, 2, 2)
        put(group + 96, "QQ", *([timer, latch] if spec["reverse"] else [latch, timer]))
        slot = spec.get("slot", 0)
        put(latch + 0x51 + 2*slot, "B", i % 2 if not spec.get("same") else 0)
        fields.append((latch, *native.modifier_roles[f"bIsActive{slot}"]))
        if i:
            fields.append((timer, *native.modifier_roles["resetAlarm"]))
    if not fields:
        return wrappers, Probe(native, None, timers)
    arena = 0x13f300
    words, _ = bind_reals(put, graph, [f[0] for f in fields], [[f[1]] for f in fields], arena)
    put(words, "I", 0)
    put(arena + 512 + 4, "B", 0)  # BOOL
    for j, (_, _, kind, output) in enumerate(fields):
        bindings = arena + 1024 + j*256
        put(bindings + 0x24, "B", output)
        put(bindings + 64 + 0x1c, "ibBBBB", 0, -1, 0, kind, 0, output)
    return wrappers, Probe(native, words, timers)


def vectors(native):
    shapes = [(1.25, 1, [(0, .15), (1, .6)]), (2, 1.25, [(0, .15), (1, .6)]),
              (1.5, .875, [(0, .15), (1, .6)]), (2, 2, [(0, .15), (1, .6)])]
    for index, (fade, dt, mode, reverse, alarm) in enumerate(itertools.product(
            (None, 0, 2), (1/30, .125), (0, 2, 3), (False, True), (0, .025, .125, .23))):
        spec = dict(alarm=alarm, event=60, reverse=reverse, slot=index % 5)
        frames = [([1] if i in (1, 4, 7) else [], dt, i % 2) for i in range(20)]
        yield graph_steps(native, [(0, 5), (.125, 10)], frames, [0, .2, .125, .25],
                          seconds=0 if fade is None else .28, flags=[fade or 0]*4, mode=mode,
                          sync=shapes, modifiers=spec)
    for alarm, reverse in itertools.product((0, .125, .25), (False, True)):
        # A timer alone generates the event that changes state in pass two.
        spec = dict(alarm=alarm, event=1, reverse=reverse, slot=4)
        frames = [([], .125, i % 2) for i in range(10)]
        yield graph_steps(native, [(.125, 10)], frames, [0]*4, seconds=.25, modifiers=spec)
    # Both active owners publish true. Retirement still clears the word for one frame.
    spec = dict(alarm=.125, event=60, reverse=False, slot=0, same=True)
    case = graph_steps(native, [], [([1], .125, 1), ([], .125, 1), ([], .125, 0)],
                       [0]*4, seconds=.25, modifiers=spec)
    assert [r[13][3] for r in case["rows"]] == [[1, 1, 1], [1, 1, 0], [1]]
    yield case
    for blend, dt, mode, bound, schedule in itertools.product(
            (16, 17), (1/30, .1), (1, 2, 3), (False, True), ((2, 4), (3, 12), ())):
        tree = dict(groups=[[1, 2]], states=[0, -1, 3, 0], blendFlags=blend, initial=[.5])
        spec = dict(single=True, bound=bound, alarm=.125, event=60 if schedule else 1)
        control = [.5, .25, 0, .6, .125, 1, .1, 0, .75]
        frames = [([1] if i in schedule else [], dt, [control[i % len(control)]]) for i in range(20)]
        for flag in ([0, 2] if blend == 17 else [0]):
            yield graph_steps(native, [(0, 5), (.08, 10)], frames, [0, .2, .125, .25],
                              seconds=.2, flags=[flag]*4, mode=mode, sync=shapes, tree=tree, modifiers=spec)
