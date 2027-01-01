"""BSInterpValueModifier: 63244 -> 63349, with graph-word feedback and mapped dt."""
import itertools
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_machine import graph_steps
from native_modifiers import scalar_settings
from native_speed import ScalarProbe


class StepProbe(ScalarProbe):
    kinds = [4, 4, 4, 4, 0]
    initial_words = ("ffffi", 0, .2, 0, .25, 1)
    vtable, flags = 0x1a04478, 2

    def fields(self, put, node, spec, i):
        put(node+0x30, "Q", 2)
        put(node+0x50, "f", spec["timeStep"]+i)
        return [(3, "timeStep"), (4, "enable")][:2 if spec["enableLeaf"] else 1]

    def __init__(self, native, graph, states, spec, clips):
        super().__init__(native, graph, states, spec, clips)
        at = native.base+0xbb80d5
        self.hooks.append(native.u.hook_add(UC_HOOK_CODE, self.observe_sample, begin=at, end=at))

    def observe_sample(self, u, address, size, data):
        node = u.reg_read(x.UC_X86_REG_RCX)
        self.samples.append([self.names[node], *struct.unpack("<I", u.mem_read(node+0x50, 4))])


def time_steps(native):
    for gate, enabled, fade, clone in itertools.product((None, True, False), (False, True), (0, .25), (True, False)):
        spec = dict(timeStep=-.125, enableLeaf=enabled, clone=clone)
        if gate is not None:
            spec["gate"] = [7, 8, gate]
        events = {0: [7], 2: [8, 7], 4: [1, 7], 6: [1, 7], 10: [8], 11: [7], 14: [1, 7]}
        frames = [(events.get(i, []), [1/30, 1/60, .0625, .012][i%4],
                   [0, 0, 0, int(i not in (1, 5, 9, 10))]) for i in range(20)]
        yield graph_steps(native, [(0, 12), (.125, 18)], frames, [0, .2, .125, .25],
                          seconds=fade, modifiers=spec)


class InterpProbe(ScalarProbe):
    kinds = [4, 4, 4, 4, 0]
    initial_words = ("ffffi", 0, .2, 0, .25, 1)
    vtable, flags = 0x1a04548, 2

    def fields(self, put, node, spec, i):
        put(node+0x30, "Q", 2)
        put(node+0x50, "4f", *spec["interp"])
        fields = [(3 if spec["feedback"] else 0, "source"), (1, "target"), (3, "result")]
        if spec["dynamic"]:
            fields.append((2, "gain"))
        if spec["enableLeaf"]:
            fields.append((4, "enable"))
        return fields

    def __init__(self, native, graph, states, spec, clips):
        super().__init__(native, graph, states, spec, clips)
        at = native.base+0xbb8360
        self.hooks.append(native.u.hook_add(UC_HOOK_CODE, self.observe_sample, begin=at, end=at))

    def observe_sample(self, u, address, size, data):
        node = u.reg_read(x.UC_X86_REG_RBX)
        self.samples.append([self.names[node], *struct.unpack("<5i", u.mem_read(node+0x50, 20))])


def stock_settings(archive):
    for path, fields, data, node in scalar_settings(archive, "BSInterpValueModifier"):
        flags, enabled, *values = struct.unpack_from("<Q16xB7x4f", data, node+48)
        assert flags == 2 and enabled == 1
        assert list(fields) in (["source", "target", "result"], ["source", "target", "result", "gain"])
        assert fields["source"] == fields["result"] and len(set(fields.values())) == len(fields)-1
        yield dict(interp=values, feedback=True, enableLeaf=False, dynamic="gain" in fields,
                   clone=True, stock=path)


def vectors(native, archive):
    def run(spec, fade):
        events = {0: [7], 2: [8, 7], 4: [1, 7], 6: [1, 7], 10: [8], 11: [7], 14: [1, 7]}
        frames = [(events.get(i, []), [1/30, 1/60, .0625, .012][i%4],
                   [i*.375-4, (i%7)*3.125-5.75, [-1, 0, .1, .3, 1, 1.5, 3][i%7],
                    int(i not in (1, 5, 9, 10))]) for i in range(20)]
        return graph_steps(native, [(0, 12), (.125, 18)], frames, [0, .2, .125, .25],
                           seconds=fade, modifiers=spec)
    for gate, enabled, fade, dynamic, feedback, clone in itertools.product(
            (None, True, False), (False, True), (0, .25), (False, True), (False, True), (False, True)):
        spec = dict(interp=[0, 0, -.125, .3], enableLeaf=enabled, clone=clone, dynamic=dynamic, feedback=feedback)
        if gate is not None:
            spec["gate"] = [7, 8, gate]
        yield run(spec, fade)
    for fade, blend, dynamic, feedback in itertools.product((0, .25), (16, 17), (False, True), (False, True)):
        spec = dict(interp=[0, 0, 0, .25], enableLeaf=False, clone=True, dynamic=dynamic, feedback=feedback)
        tree = dict(groups=[[0, 1], [2, 3]], states=[-1, -2, 4, 5], blendFlags=blend, initial=[.25, .25])
        frames = [([1] if i == 4 else [], 1/30, [.125, 1 if i < 10 else 0, .125*(1+i%3), 1])
                  for i in range(16)]
        yield graph_steps(native, [], frames, [0, .2, .125, .25, 0, 0], seconds=fade, tree=tree, modifiers=spec)
    if archive:
        settings = list(stock_settings(archive))
        assert len(settings) == 36
        for spec in settings:
            yield run(spec, .25)
