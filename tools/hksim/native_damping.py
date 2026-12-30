"""65198 graph generation after 58510 update and its two event passes."""
import itertools
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_machine import STUB, graph_steps
from native_speed import ScalarProbe
from native_tracks import CONTEXT, IDENTITY, Tracks


JOB = 0x9c0000


class DampingProbe(ScalarProbe):
    kinds = [4, 4, 4, 4, 0]
    initial_words = ("ffffi", 0, .2, 0, .25, 1)
    vtable, flags = 0x19df728, 1

    def fields(self, put, node, spec, i):
        put(node+0x30, "Q", spec["userData"])
        put(node+0x50, "fffBB2xff", *spec["damping"], 1, 0, 0, 0 if "stock" in spec else 11)
        fields = [(0, "rawValue"), (3, "dampedValue")]
        if spec["dynamic"]:
            fields.insert(0, (1, "kP"))
        if spec["enableLeaf"]:
            fields.insert(0, (4, "enable"))
        return fields

    def wrap_leaf(self, native, node, spec, i):
        if "reverse" not in spec:
            return node
        # A second filter reads and overwrites the same word. Leave the
        # unbound list itself to B13750, including on a gate reopen.
        put = native.movement.put
        group = JOB+512+768*i
        other = group+128
        native.u.mem_write(group, bytes(768))
        put(other, "Q", native.base+self.vtable)
        put(other+0x30, "Q", 1)
        put(other+0x48, "B", 1)
        put(other+0x50, "fffBB", .5, 0, 0, 1, 0)
        self.bind(native, other, other+192, [(3, "rawValue"), (3, "dampedValue")])
        self.names[other] = f"feedback{i}"
        put(group, "Q", native.base+0x19e0e00)
        put(group+0x28, "B", 1)
        put(group+0x30, "Q", 1)
        put(group+0x48, "B", 1)
        pair = (other, node) if spec["reverse"] else (node, other)
        put(group+0x50, "QIIQQ", group+96, 2, 2, *pair)
        return group

    def __init__(self, native, graph, states, spec, clips):
        super().__init__(native, graph, states, spec, clips)
        self.clips = clips
        put = native.movement.put
        put(JOB+16, "Q", JOB+128)
        put(JOB+192, "QQQ", graph, CONTEXT, JOB+256)
        for rva, hook in [(0xae87d0, self.leaf_pose), (0xb071f8, self.sample)]:
            at = native.base + rva
            self.hooks.append(native.u.hook_add(UC_HOOK_CODE, hook, begin=at, end=at))

    def leaf_pose(self, u, address, size, data):
        # Only the leaf pose is a fixture. Keep Skyrim's output allocation,
        # traversal, binding copies, wrappers and transition generation.
        output = u.reg_read(x.UC_X86_REG_R9)
        p, = struct.unpack("<Q", u.mem_read(output, 8))
        pose = IDENTITY*3
        if self.clips:
            pose[24] = self.clips.index(u.reg_read(x.UC_X86_REG_RCX)) % 2
        self.native.movement.put(p+64, "36fQ", *pose, 3)
        u.reg_write(x.UC_X86_REG_RIP, STUB+8)

    def sample(self, u, address, size, data):
        node = u.reg_read(x.UC_X86_REG_RBX)
        self.samples.append([self.names[node], *struct.unpack("<2i", u.mem_read(node+96, 8)),
                             *struct.unpack("<2i", u.mem_read(node+176, 8))])

    def begin(self, values):
        if self.initial is None:
            self.initial = self.writes.copy()
        super().begin()
        self.samples.clear()
        self.native.movement.put(self.inputs, "ff", *values[:2])
        self.native.movement.put(self.inputs+16, "i", values[2])
        self.offset = values[3]

    def snapshot(self):
        before = len(self.writes)
        # Negative sentinel: no job. Positive offset: actual prediction,
        # including the per-generator time mapping at ACDD21.
        self.native.movement.put(JOB+240, "f", self.offset)
        if self.offset >= 0:
            self.native.call(0xc41730, rdx=JOB, limit=150000)
        first, self.initial = self.initial, []
        word, = struct.unpack("<I", self.native.u.mem_read(self.words, 4))
        pose, = struct.unpack("<f", self.native.u.mem_read(JOB+256+176, 4))
        return [self.samples.copy(), self.writes.copy(), first, word, before, pose]


def stock_settings(archive):
    from reference_audit import inspect, members, payload
    with archive.open("rb") as stream:
        for path, entry in list(members(stream)):
            if not path.endswith(".hkx"):
                continue
            data = payload(stream, *entry)
            if b"hkbDampingModifier" not in data:
                continue
            base, objects, links = inspect(data)
            graph = next(k for k, v in objects.items() if v == "hkbBehaviorGraphData")
            for node, kind in objects.items():
                if kind != "hkbDampingModifier":
                    continue
                flags, enabled, p, i, d, scalar, vector, raw, out = struct.unpack_from(
                    "<Q16xB7x3fBB2xff", data, base+node+48)
                assert (flags, enabled, scalar, vector, raw, out) == (1, 1, 1, 0, 0, 0)
                binding = links[node+16]
                fields = []
                for j in range(struct.unpack_from("<I", data, base+binding+24)[0]):
                    field = links[binding+16]+40*j
                    start = base+links[field]
                    name = data[start:data.index(0, start)].decode()
                    index, bit, source = struct.unpack_from("<ibb", data, base+field+28)
                    assert bit == -1 and source == 0
                    assert data[base+links[graph+32]+6*index+4] == (0 if name == "enable" else 4)
                    fields.append(name)
                assert fields in (["rawValue", "dampedValue"], ["kP", "rawValue", "dampedValue"],
                                  ["enable", "rawValue", "dampedValue"])
                yield dict(damping=[p, i, d], enableLeaf="enable" in fields, dynamic="kP" in fields,
                           clone=True, userData=flags, stock=path)


def vectors(native, archive):
    native.u.mem_map(JOB, 4096)
    Tracks(native, [IDENTITY]).output(JOB+256, [IDENTITY]*3)
    for gate, enabled, fade, dynamic, (clone, flags), predict in itertools.product(
            (None, True, False), (False, True), (0, .25), (False, True),
            ((True, 1), (False, 0), (False, 1)), (False, True)):
        spec = dict(damping=[.2, .015, -.1], enableLeaf=enabled, clone=clone, userData=flags, dynamic=dynamic)
        if gate is not None:
            spec["gate"] = [7, 8, gate]
        events = {0: [7], 2: [8, 7], 4: [1, 7], 6: [1, 7], 10: [8], 11: [7], 14: [1, 7]}
        frames = [(events.get(i, []), .0625, [45 if i < 9 else -45, .05*(1+i%4),
                   int(i not in (1, 5, 9, 10)), .03 if predict and i in (0, 5, 9, 13)
                   else -1 if predict and i in (7, 11) else 0]) for i in range(20)]
        yield graph_steps(native, [(0, 12), (.125, 18)], frames, [0, .2, .125, .25],
                          seconds=fade, modifiers=spec)
    for fade, blend, dynamic, enabled in itertools.product((0, .25), (16, 17), (False, True), (False, True)):
        spec = dict(damping=[.2, .015, -.1], enableLeaf=enabled, clone=True, userData=1, dynamic=dynamic)
        tree = dict(groups=[[0, 1], [2, 3]], states=[-1, -2, 4, 5], blendFlags=blend, initial=[.25, .25])
        frames = [([1] if i == 4 else [], .0625, [1 if i < 10 else -.25, .125, int(i != 8), 0])
                  for i in range(16)]
        yield graph_steps(native, [], frames, [0, .2, .125, .25, 0, 0], seconds=fade, tree=tree, modifiers=spec)
    for fade, reverse, gated, enabled in itertools.product((0, .25), (False, True), (False, True), (False, True)):
        spec = dict(damping=[.2, .015, -.1], enableLeaf=enabled, clone=True, userData=1, dynamic=False,
                    reverse=reverse)
        if gated:
            spec["gate"] = [7, 8, True]
        events = {2: [8, 7], 4: [1], 9: [8], 11: [7]}
        frames = [(events.get(i, []), .0625, [45 if i < 10 else -45, .2, int(i != 6), 0])
                  for i in range(16)]
        yield graph_steps(native, [], frames, [0, .2, .125, .25], seconds=fade, modifiers=spec)
    if archive:
        settings = list(stock_settings(archive))
        assert len(settings) == 43
        for spec in settings:
            frames = [([], 1/30 if i%2 else 1/60, [v, .0625*(1+i%4), int(i not in (9, 10)), 0])
                      for i, v in enumerate([45]*10+[0]*10+[-45]*10)]
            yield graph_steps(native, [], frames, [0, .2, .125, .25], modifiers=spec)
    native.u.mem_unmap(JOB, 4096)
