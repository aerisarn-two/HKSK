"""hkbRotateCharacterModifier: accumulated update angle and world-track generation."""
import itertools
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_damping import DampingProbe, JOB
from native_machine import graph_steps
from native_tracks import CHARACTER, CONTEXT, IDENTITY, NODE, OUTPUT, REFERENCE, Tracks, transform


def vectors(native):
    axes = [(0, 0, 1), (.36, -.48, .8), (0, 0, 0), (.001, -.001, 0), (.00101, 0, 0)]
    for axis, up, pivot, rate in itertools.product(
            axes, ((0, 0, 1), (0, 1, 0)),
            (IDENTITY, transform(2, .65, 0), transform(-1, -1.7, 1, -1)), (-230, 0, 90, 720)):
        t = Tracks(native, [IDENTITY])
        put, read = t.put, native.u.mem_read
        put(CHARACTER+0x140, "Q", 0x13b000)
        put(0x13b030, "4f", *up, 0)
        put(REFERENCE-48, "12f", *pivot)
        put(NODE+96, "4ff", *axis, 0, 123)
        rows = []
        for i, (delta, multiplier, generate) in enumerate((
                (1/30, 1, True), (.125, 1, False), (.01, -.25, False), (.2, .5, True),
                (0, 1, True), (.25, -1, False), (.125, 2, True), (.3, 0, True))):
            reset = i in (0, 6)
            if reset:
                native.call(0xb172a0, NODE, CONTEXT)
                assert read(NODE+112, 4) == bytes(4)
            put(NODE+80, "ff", rate, multiplier)
            native.call(0xb172b0, NODE, CONTEXT, xmm2=delta)
            pending, = struct.unpack("<f", read(NODE+112, 4))
            child = transform(.25*i, -.35*i, i % 3)
            result = None
            if generate:
                t.output(OUTPUT, [child, transform(3, -.75), transform(1, .125)])
                before = read(OUTPUT, 240)
                native.call(0xb17330, NODE, CONTEXT, OUTPUT)
                result = t.result()["tracks"][0]
                assert read(NODE+112, 4) == bytes(4)
                assert before[:80] == read(OUTPUT, 80) and before[128:] == read(OUTPUT+128, 112)
            rows.append((reset, delta, multiplier, pending, child, result))
        yield dict(axis=axis, up=up, pivot=pivot, rate=rate, rows=rows)


class TurnProbe(DampingProbe):
    vtable, flags = 0x19e1aa8, 0

    def fields(self, put, node, spec, i):
        put(node+80, "8f", 90, 1, 0, 0, *spec["turn"][i], 0)
        fields = [(0, "degreesPerSecond")]
        if spec["dynamic"]:
            fields.append((1, "speedMultiplier"))
        if spec["enableLeaf"]:
            fields.insert(0, (4, "enable"))
        return fields

    def __init__(self, native, graph, states, spec, clips):
        super().__init__(native, graph, states, spec, clips)
        native.movement.put(CHARACTER+0x140, "Q", JOB+512)
        native.movement.put(JOB+560, "4f", 0, 0, 1, 0)
        at = native.base+0xb29250
        self.hooks.append(native.u.hook_add(UC_HOOK_CODE, self.turn, begin=at, end=at))

    def turn(self, u, address, size, data):
        node = u.reg_read(x.UC_X86_REG_RCX)
        self.samples.append((self.names[node], struct.unpack("<f", u.mem_read(node+112, 4))[0]))

    def snapshot(self):
        samples = super().snapshot()[0]
        tracks = list(struct.iter_unpack("<12f", self.native.u.mem_read(JOB+336, 144)))
        return [samples, tracks if self.offset >= 0 else None]


def machines(native):
    """58510 and 65198: update-only frames, enable edges, cuts and interrupted fades."""
    native.u.mem_map(JOB, 4096)
    try:
        Tracks(native, [IDENTITY]).output(JOB+256, [IDENTITY]*3)
        for fade, clone, gated, enabled, dynamic, dt in itertools.product(
                (0, .25), (False, True), (False, True), (False, True), (False, True), (.0625, 1/30)):
            spec = dict(turn=[[0, 0, 1], [1, 0, 0], [0, 0, 0], [0, -1, 0]],
                        clone=clone, dynamic=dynamic, enableLeaf=enabled)
            if gated:
                spec["gate"] = [7, 8, True]
            events = {1: [1], 4: [8], 5: [7], 7: [1], 9: [1], 18: [1]}
            frames = [(events.get(i, []), dt, [(90, -180, 0, 135)[i % 4], (-.5, 1, 2)[i % 3],
                       int(i not in (2, 8, 9, 14)), -1 if i in (3, 6, 7, 12, 13, 16) else 0])
                      for i in range(24)]
            yield graph_steps(native, [], frames, [0, .2, .125, .25], seconds=fade, modifiers=spec)
    finally:
        native.u.mem_unmap(JOB, 4096)
