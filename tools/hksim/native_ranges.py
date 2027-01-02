"""hkbEventsFromRangeModifier in the live graph scheduler."""
import itertools
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_machine import graph_steps
from native_speed import ScalarProbe


class RangeProbe(ScalarProbe):
    kinds = [4, 4, 4, 4, 0]
    initial_words = ("ffffi", 0, .2, 0, .25, 1)
    vtable, flags = 0x19e01d0, 0

    def fields(self, put, node, spec, i):
        ranges = node+128
        entries = node+512
        put(node+0x50, "ffQ", *spec["saved"], ranges)
        put(node+0x60, "QII", node+112, 0, 4)
        put(ranges+16, "QII", entries, len(spec["ranges"]), len(spec["ranges"]))
        for j, (upper, event, mode) in enumerate(spec["ranges"]):
            put(entries+32*j, "f4xi12xb", upper, event+4*i if event >= 0 else event, mode)
            self.event_slots.append(entries+32*j+8)
        fields = [(0, "inputValue")] if spec["input"] else []
        if spec["lower"]:
            fields.append((1, "lowerBound"))
        if spec["enableLeaf"]:
            fields.append((4, "enable"))
        return fields

    def __init__(self, native, graph, states, spec, clips):
        self.event_slots = []
        super().__init__(native, graph, states, spec, clips)

        def observe(u, address, size, data):
            if address == native.base+0xb09fc0:
                # Inject only the incoming heap bytes. The constructor,
                # activation and all binding copies run as shipped.
                native.movement.put(u.reg_read(x.UC_X86_REG_RCX)+80, "ff", *spec["scratch"])
                return
            node = u.reg_read(x.UC_X86_REG_RSI)
            ptr, count = struct.unpack("<QI", u.mem_read(node+96, 12))
            assert count == len(spec["ranges"])
            history = bytes(u.mem_read(ptr, count))
            assert sum(history) <= 1
            slot = history.find(b"\1")
            if address == native.base+0xb0a13a:
                self.samples.append([self.names[node], *struct.unpack("<ff", u.mem_read(node+80, 8)), slot])
            else:
                self.samples[-1].append(slot)

        for rva in (0xb09fc0, 0xb0a13a, 0xb0a2b5):
            at = native.base+rva
            self.hooks.append(native.u.hook_add(UC_HOOK_CODE, observe, begin=at, end=at))


def vectors(native):
    for gate, enabled, fade, clone, inputs, layout in itertools.product(
            (None, True, False), (False, True), (0, .25), (True, False),
            ((True, True), (True, False), (False, True)), range(3)):
        upper = ([1, 2, 3, 4], [1, 1, 2, 3], [2, 1, 3, 3.5])[layout]
        spec = dict(ranges=[[v, -1 if layout == 1 and i == 2 else 60+i, (i+layout) % 2]
                            for i, v in enumerate(upper)],
                    saved=[2.5, .5], scratch=[1.5, -.5], input=inputs[0], lower=inputs[1],
                    strings=[None, "", "same", "other"]*4, enableLeaf=enabled, clone=clone)
        if gate is not None:
            spec["gate"] = [7, 8, gate]
        events = {0: [7], 2: [8, 7], 6: [1, 7], 8: [1, 7], 12: [8], 13: [7], 16: [1, 7], 22: [1, 7]}
        values = [-1, -.5, .5, 1, 1, 1+2**-23, 1.5, 2, 2, 2.25, 3, 3, 3.25, 4, 4, 5]
        frames = [(events.get(i, []), [1/30, 0, .0625, .125][i % 4],
                   [values[i % len(values)], [-.5, .5, 2, 0][i//4 % 4], 0, int(i not in (4, 11, 12, 18))])
                  for i in range(32)]
        yield graph_steps(native, [(0, 12), (.125, 18)], frames, [0, .2, .125, .25],
                          seconds=fade, modifiers=spec)
