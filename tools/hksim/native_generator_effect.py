"""hkbGeneratorTransitionEffect in a live state machine (ADAE70, C41730)."""
import itertools
import json
from pathlib import Path
import struct
import sys

from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_check import Native
from native_blender import bind_reals
from native_machine import CLONES, SM, TreePoseJob, allocator, graph_steps, resolved_effects
from native_tree import selector_binding, selector_node


class EffectJob(TreePoseJob):
    generator_effect = True

    def __init__(self, graph, states, tracks, config):
        super().__init__(tracks.native, graph, tracks)
        self.collect = config.get("visit", True)
        self.visit_order = config.get("before", False)
        self.clips = states.copy()
        if "destination" in config:
            states[1] = self.clips[config["destination"]]
        transition = self.clips[config["transition"]]
        if config.get("selector"):
            transition = 0x13b710
            selector_node(self.native, transition, self.clips[2:])
            tracks.put(SM+0x7c, "i", -1)
            self.word, _ = bind_reals(tracks.put, graph, [transition], [[0x58]], 0x13f300)
            selector_binding(tracks.put, 0x13f300, 0, 4)
        if config.get("delay"):
            tracks.put(0x139500+32+66, "H", 16)  # FLAG_DELAY_STATE_CHANGE
        template = 0x13bc00
        tracks.put(template, "Q", self.native.base+0x19e2fa0)
        tracks.put(template+0x50, "QffB", transition,
                   config["in"], config["out"], config["align"])
        self.hooks = []
        for rva in (0xb1c8a0, 0xb1cae0, 0xb1cdd0, 0xb1c9b0, 0xb1cff0, 0xb1cac0,
                    0xb1cdb0, 0xae9230, 0xacdfe0, 0xbe1c00):
            at = self.native.base+rva
            self.hooks.append(self.native.u.hook_add(UC_HOOK_CODE, self.observe, begin=at, end=at))

    def begin(self, choice=None):
        if choice is not None and not isinstance(choice, list):
            self.native.movement.put(self.word, "f", choice)
        self.operations = []
        self.visits = []

    def observe(self, u, address, size, data):
        rva = address-self.native.base
        if rva == 0xbe1c00:
            if not self.visit_order or self.before is not None:
                self.visits.append(self.clips.index(u.reg_read(x.UC_X86_REG_R9)))
            return
        if rva in (0xae9230, 0xacdfe0):
            echo = rva == 0xae9230
            target = u.reg_read(x.UC_X86_REG_RCX if echo else x.UC_X86_REG_RDX)
            seconds = u.reg_read(x.UC_X86_REG_XMM1 if echo else x.UC_X86_REG_XMM2)
            index = self.clips.index(target) if target in self.clips else None
            self.operations.append(["echo" if echo else "seek", index, seconds & 0xffffffff])
            return
        node = u.reg_read(x.UC_X86_REG_RCX)
        assert node == CLONES[0]
        name = {0xb1c8a0:"activate", 0xb1cae0:"children", 0xb1cdd0:"sync", 0xb1c9b0:"update",
                0xb1cff0:"done", 0xb1cac0:"retire", 0xb1cdb0:"generate"}[rva]
        self.operations.append([name, *struct.unpack("<4I6B", u.mem_read(node+0x78, 22))])

    def snapshot(self):
        value = super().snapshot()
        assert len(self.visits) == len(set(self.visits))
        return [value, self.visits, self.operations]

    def close(self):
        for hook in self.hooks:
            self.native.u.hook_del(hook)
        super().close()


class BoundJob(EffectJob):
    """Pre-resolved members; ADBA30 and the actual effect clone perform all copies."""
    def __init__(self, graph, states, tracks, config):
        super().__init__(graph, states, tracks, config)
        arena = 0x13f300
        tracks.put(SM+0x7c, "i", -1)
        self.word, count = bind_reals(tracks.put, graph, [0x13bc00, *self.clips[:3]],
                                      [[0x58, 0x5c, 0x60], *[[0x64, 0x60]]*3], arena)
        assert count == 9
        tracks.put(arena+512+6*2+4, "B", 0)  # BOOL
        tracks.put(arena+1024+64+40*2+34, "BB", self.native.modifier_roles["enable"][1], 0)
        self.hooks.append(resolved_effects(self.native))
        self.begin(config["initial"])

    def begin(self, values):
        super().begin()
        self.native.movement.put(self.word, "ffI6f", *values)

    def snapshot(self):
        result = super().snapshot()
        if any(o[0] == "generate" for o in self.operations):
            result.append(struct.unpack("<ffB", self.native.u.mem_read(CLONES[0]+0x58, 9)))
        return result


def bound_vectors(native):
    for (middle, target), enter, align, loop, reentry in itertools.product(
            ((2, 1), (2, 0), (0, 1), (1, 1), (0, 0)), (0, .375), (False, True), (False, True), range(4)):
        initial = [.2, .4, 0, 1, 0, 1, 0, 1, 0]
        config = {"in":.31, "out":.49, "align":not align, "transition":middle,
                  "destination":target, "initial":initial}
        frames = []
        for i in range(24):
            values = [enter if i == 1 else .25, .5 if i == 1 else .125, int(align if i >= 3 else not align),
                      1.25 if i < 4 else 1, .125, 1.5 if i < 7 else .625, .125 if i < 9 else 0,
                      1 if i < 4 else 1.25, 0]
            frames.append(([1] if i == 1 else [], .125, values))
        specs = [(1.25, 1, []), (1.5, 1, []), (1, 1, []), (1.75, 1, [])]
        result = graph_steps(native, [(.0625, 60), (.375, 64)], frames, starts=[0]*4, loop=loop,
                             sync=specs, seconds=1, mode=3, reentry=reentry, trace_modes=True,
                             generator_effect=lambda g, s, t: BoundJob(g, s, t, config))
        assert not result["rows"][-1][9], config
        yield result | {"generator":config}


def composite_vectors(native):
    shapes = [
        [(None, [1, 3])], [(None, [0, 2])],
        [(16, [1, 3])], [(17, [1, 3])], [(17, [1, 1])],
        [(16, [2, 1])], [(17, [0, 3])],
        [(None, [-2, 3]), (17, [1, 2])],
        [(17, [-2, 1]), (None, [3, 0])],
        [(16, [-2, -2]), (None, [3, 1])],
    ]
    for groups, align, loop, mode, reentry in itertools.product(shapes, (False, True), (False, True), range(4), range(4)):
        config = {"in":.25, "out":.5, "align":align, "transition":2}
        tree = dict(states=[0, -1, 2, 3], groups=[ids for _, ids in groups],
                    selectors=[flags is None for flags, _ in groups], blendFlags=0,
                    groupFlags={str(i):flags for i, (flags, _) in enumerate(groups) if flags is not None},
                    initial=[0]*len(groups))
        frames = []
        for i in range(18):
            inputs = [int(i in (4, 5, 9, 10, 14)) if flags is None else .25 if i < 5 else .65
                      for flags, _ in groups]
            frames.append(([1] if i == 1 else [], 0 if i in (1, 7) else .125, inputs))
        specs = [(1.25, 1, []), (1.5, 1, []), (1, 1, []), (1.75, 1, [])]
        result = graph_steps(native, [(.0625, 60), (.375, 64)], frames, starts=[0]*4, loop=loop,
                             sync=specs, tree=tree, seconds=1, mode=mode, reentry=reentry, trace_modes=True,
                             generator_effect=lambda g, s, t: EffectJob(g, s, t, config))
        assert not result["rows"][-1][9], config
        yield result | {"generator":config}


def schedules():
    for (enter, exit), (middle, target), align, loop, mode, reentry in itertools.product(
            ((.25, .25), (0, .5), (.75, .875), (.125, 0), (0, 0), (.17, .41)),
            ((2, 1), (2, 0), (0, 1), (1, 1)), (False, True), (False, True), range(4), range(4)):
        yield {"in":enter, "out":exit, "align":align, "transition":middle, "destination":target}, loop, mode, reentry
    for selector, visit, delay, target, reentry in itertools.product((False, True), (False, True),
                                                                  (False, True), (0, 1), range(4)):
        yield {"in":.25, "out":.5, "align":False, "transition":2, "destination":target,
               "visit":visit, "selector":selector, "delay":delay}, True, 2, reentry
    for (middle, target), rate, loop, reentry in itertools.product(
            ((0, 0), (2, 1), (1, 1), (2, 0)), (1.35, -1.25, 2), (False, True), range(4)):
        yield {"in":.31, "out":.49, "align":True, "transition":middle, "destination":target,
               "before":True, "rate":rate}, loop, 3, reentry


def vectors(native):
    for config, loop, mode, reentry in schedules():
        frames = [([], .125), ([1], 0)] + [([], dt) for dt in [.125, .125, 0, .25, .25, .125, .125, 0] + [.125]*8]
        if config.get("selector"):
            frames = [(events, dt, int(3 <= i < 7)) for i, (events, dt) in enumerate(frames)]
        if config.get("before"):
            frames = [([], .125), ([1], .13)] + [([], .087)]*20
        rate = config.get("rate", 1)
        specs = [(1.25, rate, []), (1.5, rate, []), (1, rate, []), (1.75, 1, [])]
        result = graph_steps(native, [(.0625, 60), (.375, 64)], frames, starts=[0]*4, loop=loop,
                             sync=specs, seconds=1, mode=mode, reentry=reentry, trace_modes=True,
                             generator_effect=lambda g, s, t: EffectJob(g, s, t, config))
        assert not result["rows"][-1][9], config
        if not config.get("visit", True):
            for row in result["rows"]:
                row.insert(13, None)
        yield result | {"generator":config}


if __name__ == "__main__":
    native = Native(Path(sys.argv[1]))
    allocator(native)
    run = bound_vectors if "--bindings" in sys.argv else composite_vectors if "--composite" in sys.argv else vectors
    print(json.dumps(list(run(native)), separators=(",", ":")))
