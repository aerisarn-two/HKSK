"""BE534A listener installation and live BSIStateManagerModifier clones."""
import struct
import itertools
from unicorn import x86_const as x
from native_blender import bind_reals
from native_machine import SM, graph_steps
from native_modifiers import Probe


class Manager(Probe):
    def __init__(self, native, graph, clips, child, ids):
        put, u = native.movement.put, native.u
        wrapper, manager, rows, arena = 0x13a910, 0x13aa20, 0x13ab00, 0x13f300
        put(0x138558+128, "Q", wrapper)
        put(0x138558+256, "Q", clips[4])
        put(wrapper, "Q", native.base+0x19de798)
        put(wrapper+40, "B", 1)
        put(wrapper+72, "QQ", manager, child)
        put(manager, "Q", native.base+0x1a03168)
        put(manager+72, "B", 1)
        put(manager+80, "i4xQii", 13, rows, len(ids), len(ids))
        put(manager+104, "QI4xQ", native.base+0x1a000a0, 0x1ffff, manager)
        for i, key in enumerate(ids):
            put(rows+16*i, "Qii", child, key, -30-i)
        # Enter the native row loop after the class check. It looks up IDs
        # and appends the original listener to every resolved descriptor.
        u.reg_write(x.UC_X86_REG_RSP, native.stack-0x88)
        u.reg_write(x.UC_X86_REG_RDI, manager)
        u.reg_write(x.UC_X86_REG_RSI, 0)
        u.emu_start(native.base+0xbe534a, native.base+0xbe53f4, count=5000)
        assert u.reg_read(x.UC_X86_REG_RIP) == native.base+0xbe53f4
        for i, key in enumerate((22, 32)):
            assert struct.unpack("<i", u.mem_read(child+0x238+512*i,4))[0] == ids.count(key)
        words, count = bind_reals(put, graph, [manager], [[80]+[88]*len(ids)], arena)
        put(arena+1024+36, "B", 1)
        for i in range(count):
            put(arena+512+6*i+4, "B", 3)
            offset, kind, output = native.modifier_roles["iStateToSetAs" if i else "iStateVar"]
            put(arena+1088+40*i+16, "iiiibBBBB", 89 if i else offset+1,
                16*(i-1)+offset+1 if i else 0, 0, i, -1, 0, kind, 3, output)
        put(words, "i", -7)
        super().__init__(native, words, [], [], output_only=True)
        self.clone_nodes(graph, {SM, child, wrapper, *clips}, {manager: "state"}, 3, dynamic_skip=True)

    def begin(self, values):
        super().begin()
        self.native.movement.put(self.words+4, f"{len(values)}i", *values)

    def snapshot(self):
        return [struct.unpack("<i",self.native.u.mem_read(self.words,4))[0], self.writes.copy()]


def vectors(native):
    for ids, fade, double in itertools.product(([22,32], [32,22], [22,22], [32,32], [22,67]), (False,True), (False,True)):
        events = [[], [1], [], [2], [], [2,2] if double else [2], [2], [], [], [], [1], [], []]
        if not fade:
            events += [[1],[],[],[1],[],[],[1],[],[],[2],[]]
        frames = [(e,.0625,[100+10*j+i for j in range(len(ids))]) for i,e in enumerate(events)]
        result = graph_steps(native, [], frames, starts=[0]*5, seconds=.125,
                             nested=dict(childFade=fade, stateManager=ids))
        yield dict(ids=ids, fade=fade, frames=frames, rows=[r[-2] for r in result["rows"]])
