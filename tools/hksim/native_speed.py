"""63306 -> 63823 with the actual manager lookup, speed records and graph copies."""
import base64
import itertools
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_machine import SM, graph_steps
from native_modifiers import Probe
from native_tracks import Tracks, IDENTITY, CHARACTER, CONTEXT, NODE


MANAGER, PROJECT, BLOCK = 0x940000, 0x940100, 0x941000


def install(native, graph, mode):
    # One bucket; BDDEC0 still hashes and compares interned pointer identities.
    put = native.movement.put
    put(native.base+0x3266500, "Q", 0 if mode == "absent" else MANAGER)
    put(native.base+0x20c5ca8, "B", mode != "disabled")
    put(MANAGER, "Q", native.base+0x1a080c8)
    put(MANAGER+0x1c, "I", 1)
    put(MANAGER+0x38, "Q", MANAGER+64)
    put(MANAGER+64, "QQQ", PROJECT, BLOCK, MANAGER+96)
    put(MANAGER+0x28, "Q", MANAGER+96)
    put(graph+0x30, "Q", PROJECT)
    put(PROJECT+0x1f0, "Q", PROJECT+int(mode == "missing"))


def blocks(native, raw):
    """Rehouse file-order floats in BSTArray descriptors; no sorting or axis swap."""
    count = int(raw.split(b"\n", 1)[0])
    header = raw.split(b"\n", count+1)
    pos = len(raw)-len(header[-1])
    put = native.movement.put
    for index in range(count):
        cursor = BLOCK+32
        def reserve(n):
            nonlocal cursor
            start = cursor
            cursor += n
            assert cursor <= MANAGER+0x80000
            return start
        version, size = struct.unpack_from("<II", raw, pos)
        assert version == 1
        pos += 8
        entries = reserve(32*size)
        put(BLOCK, "I4xQI4xI", 1, entries, size, size)
        queries = []
        for i in range(size):
            key, headings = struct.unpack_from("<iI", raw, pos)
            pos += 8
            records = reserve(32*headings)
            put(entries+32*i, "i4xQI4xI", key, records, headings, headings)
            queries.extend((key, h, 47.662605) for h in (-.05, .03, .95, .99648553, 1))
            for j in range(headings):
                direction, length = struct.unpack_from("<fI", raw, pos)
                pos += 8
                points = reserve(length*8)
                put(records+32*j, "f4xQI4xI", direction, points, length, length)
                native.u.mem_write(points, raw[pos:pos+8*length])
                previous = 0
                for _, y in struct.iter_unpack("<ff", raw[pos:pos+8*length]):
                    queries.extend(((key, direction, y), (key, direction, (previous+y)/2)))
                    previous = y
                queries.extend(((key, direction, -1), (key, direction, previous+1)))
                pos += 8*length
        yield index, queries + [(-1, .2, 14), (999, .75, 120)]
    assert pos == len(raw)


def synthetic():
    raw = bytearray(b"1\r\nTestData\\Test.spd\r\n")
    keys = (-3, 0, 7, 7, 7, 16777216, 16777217)
    raw.extend(struct.pack("<II", 1, len(keys)))
    for i, key in enumerate(keys):
        # Distinguish duplicate state keys. Heading .5 feeds the two live ladders.
        curves = [(0, [(1+i, 0), (12+i, 4), (20+i, 4), (25+i, 4), (48+i, 24)]),
                  (.25, [(4+i, 2**-23), (20+i, 13), (31+i, 11), (50+i, 25)]),
                  (.5, [(1 if key == 0 else 2, 2)]), (.75, [])]
        raw.extend(struct.pack("<iI", key, len(curves)))
        for heading, points in curves:
            raw.extend(struct.pack("<fI", heading, len(points)))
            for a, b in points:
                raw.extend(struct.pack("<ff", a, b))
    return bytes(raw)


def query(native, raw):
    t = Tracks(native, [IDENTITY])
    t.put(CHARACTER+0x58, "Q", 0x131000)
    install(native, 0x131000, "active")
    rows = []
    for index, queries in blocks(native, raw):
        for key, direction, goal in queries:
            t.put(NODE+0x50, "iff", key, direction, goal)
            native.call(0xbbba20, NODE, CONTEXT)
            # A midpoint between two float32s may round differently if its
            # float64 decimal spelling is parsed directly into a float32.
            # Send the actual member bits consumed and produced by 63306.
            rows.append((index, *struct.unpack("<4i", native.u.mem_read(NODE+0x50, 16))))
        assert native.u.mem_read(BLOCK, 4) == struct.pack("<I", 1)
    return dict(cache=base64.b64encode(raw).decode(), rows=rows)


class ScalarProbe(Probe):
    """Five graph words, output at index 3, optional enable at index 4."""
    def bind(self, native, node, bindings, fields):
        put = native.movement.put
        put(node+16, "Q", bindings)
        put(node+0x28, "B", 1)
        put(bindings+16, "QIIiB", bindings+64, len(fields), len(fields),
            next((j for j, (_, name) in enumerate(fields) if name == "enable"), -1), 1)
        for j, (index, name) in enumerate(fields):
            offset, kind, output = native.modifier_roles[name]
            put(bindings+64+40*j+16, "iiiibBBBB", offset+1, 0, 0, index, -1, 0, kind, self.kinds[index], output)

    def wrap_leaf(self, native, node, spec, i):
        return node

    def __init__(self, native, graph, states, spec, clips):
        u, put = native.u, native.movement.put
        self.wrappers, self.names, self.samples = [], {}, []
        self.collect = bool(clips)
        gates, nodes = [], {SM, *states, *clips}
        put(SM+0x7c, "i", -1)
        arena = 0x13f300
        self.inputs = arena+256
        kinds = self.kinds
        put(graph+0xd8, "Q", arena)
        put(arena+16, "QII", self.inputs, 5, 5)
        put(graph+0x620, "QII", arena+512, 5, 5)
        for j, kind in enumerate(kinds):
            put(arena+516+6*j, "B", kind)
        put(self.inputs, *self.initial_words)
        for i, state in enumerate(states):
            root = 0x134010 + i*0x400
            u.mem_write(root, bytes(0x3f0))
            self.wrappers.append(root)
            node, bindings = root+128, root+384
            nodes.update((root, node))
            self.names[node] = str(i)
            put(node, "Q", native.base+self.vtable)
            put(node+0x48, "B", 1)
            fields = self.fields(put, node, spec, i)
            self.bind(native, node, bindings, fields)
            node = self.wrap_leaf(native, node, spec, i)
            if isinstance(node, tuple):
                inner, node = node
                wrapper = root+0x300
                nodes.add(wrapper)
                put(wrapper, "Q", native.base+0x19de798)
                put(wrapper+0x28, "B", 1)
                put(wrapper+0x48, "QQ", inner, state)
                state = wrapper
            child = node
            if "gate" in spec:
                child = root+0x380
                gates.append(child)
                nodes.add(child)
                put(child, "Q", native.base+0x19e0040)
                put(child+0x28, "B", 1)
                put(child+0x30, "Q", 1)
                put(child+0x48, "B", 1)
                put(child+0x50, "QiiB", node, *spec["gate"])
            put(root, "Q", native.base+0x19de798)
            put(root+0x28, "B", 1)
            put(root+0x48, "QQ", child, state)
        super().__init__(native, self.inputs+12, [], gates)
        if spec["clone"]:
            self.clone_nodes(graph, nodes, self.names, self.flags)

    def begin(self, values):
        if self.initial is None:
            self.initial = self.writes.copy()
        super().begin()
        self.samples.clear()
        self.set_inputs(values)

    def set_inputs(self, values):
        self.native.movement.put(self.inputs, self.initial_words[0][:3], *values[:3])
        self.native.movement.put(self.inputs+16, "i", values[3])

    def snapshot(self):
        first, self.initial = self.initial, []
        word, = struct.unpack("<I", self.native.u.mem_read(self.words, 4))
        return [self.samples.copy(), self.writes.copy(), first, word]


class SpeedProbe(ScalarProbe):
    kinds = [3, 4, 4, 4, 0]
    initial_words = ("ifffi", 7, .125, 6, .25, 1)
    vtable, flags = 0x1a04d08, 2

    def fields(self, put, node, spec, i):
        put(node+0x50, "ifff", [0, 7, -3, 99][i], 0, 0, -10-i)
        fields = list(enumerate(("state", "direction", "goalSpeed", "speedOut", "enable")))
        return fields[int(spec["stored"]):5 if spec["enableLeaf"] else 4]

    def __init__(self, native, graph, states, spec, clips):
        install(native, graph, spec["speed"])
        super().__init__(native, graph, states, spec, clips)
        at = native.base+0xbbba95
        self.hooks.append(native.u.hook_add(UC_HOOK_CODE, self.observe_sample, begin=at, end=at))

    def observe_sample(self, u, address, size, data):
        node = u.reg_read(x.UC_X86_REG_RBX)
        self.samples.append([self.names[node], *struct.unpack("<iffi", u.mem_read(node+0x50, 16))])


def vectors(native, archive):
    native.u.mem_map(MANAGER, 0x80000)
    assert native.u.mem_read(native.base+0x20c5ca8, 1) == b"\x01"
    result = query(native, synthetic())
    graphs = result["graphs"] = []
    for mode, stored, gate, enabled, fade, clone in itertools.product(
            ("active", "disabled", "missing", "absent"), (True, False),
            (None, True, False), (True, False), (0, .25), (True, False)):
        if not clone and mode != "active":
            continue
        spec = dict(speed=mode, stored=stored, enableLeaf=enabled, clone=clone)
        if gate is not None:
            spec["gate"] = [7, 8, gate]
        events = {0: [7], 2: [8, 7], 4: [1, 7], 6: [1, 7], 10: [8], 11: [7], 14: [1, 7]}
        frames = [(events.get(i, []), .0625, [[0, 7, -3, 16777217, 44][i%5],
                   [0, .03, .25, .6, .95][i%5], (i*3.25)%28, int(i not in (1, 5, 9, 10))]) for i in range(20)]
        graphs.append(graph_steps(native, [(0, 12), (.125, 18)], frames, [0, .2, .125, .25],
                                  seconds=fade, modifiers=spec))
    for mode, flags, fade, stored in itertools.product(("active", "disabled"), (16, 17), (0, .25), (True, False)):
        spec = dict(speed=mode, stored=stored, enableLeaf=False, clone=True)
        tree = dict(groups=[[0, 1], [2, 3]], states=[-1, -2, 4, 5], blendFlags=flags, initial=[.25, .25])
        goals = [.75, .25, 1, 0, .5, 0, .75, .25, 0, 1, .5, .25, .75, 0, 1]
        frames = [([1] if i == 6 else [], .0625, [0, .5, goal, 1]) for i, goal in enumerate(goals)]
        graphs.append(graph_steps(native, [(0, 12)], frames, [0, .2, .125, .25, 0, 0],
                                  seconds=fade, tree=tree, modifiers=spec))
    if archive:
        from reference_audit import members, payload
        with archive.open("rb") as stream:
            raw = payload(stream, *dict(members(stream))["meshes/speeddatasinglefile.txt"])
        result["stock"] = query(native, raw)
    install(native, 0x131000, "absent")
    native.u.mem_unmap(MANAGER, 0x80000)
    return result
