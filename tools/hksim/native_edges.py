"""AE 63226 false-to-true slots. Observe the actual copies, latches and queue stores."""
import itertools
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_machine import QUEUE, SM, graph_steps
from native_modifiers import Probe


class EdgeProbe(Probe):
    def __init__(self, native, graph, states, spec):
        u, put = native.u, native.movement.put
        self.wrappers, self.names, self.rows = [], {}, []
        gates, nodes = [], {SM, *states}
        put(SM + 0x7c, "i", -1)
        arena = 0x13f300
        self.inputs = arena + 256
        put(graph + 0xd8, "Q", arena)
        put(arena + 16, "QII", self.inputs, 7, 7)
        put(graph + 0x620, "QII", arena+512, 7, 7)
        put(self.inputs, "7i", *spec["initial"])
        for i, state in enumerate(states):
            root = 0x134010 + i*0x400
            u.mem_write(root, bytes(0x3f0))
            self.wrappers.append(root)
            node, bindings = root+128, root+384
            nodes.update((root, node))
            self.names[node] = str(i)
            put(node+0x48, "B", 1)
            native.call(0xbb78f0, node, 1)
            assert u.mem_read(node+0x98, 3) == bytes(3)
            fields = []
            for j, event in enumerate(spec["edgeSlots"]):
                put(node+0x50+24*j, "BB6xi", 1, 0, event if event == -1 or i == 0 else event+10*i)
                if spec["dynamic"]:
                    fields.append((f"bEnableEvent{j+1}", 3+j))
                fields.append((f"bVariableToTest{j+1}", j))
            if spec["enableLeaf"]:
                fields.append(("enable", 6))
            put(node+16, "Q", bindings)
            put(node+0x28, "B", 1)
            put(bindings+16, "QIIi", bindings+64, len(fields), len(fields),
                len(fields)-1 if spec["enableLeaf"] else -1)
            for j, (name, index) in enumerate(fields):
                offset, kind, output = native.modifier_roles[name]
                put(bindings+64+40*j+16, "iiiibBBBB", offset+1, 0, 0, index, -1, 0, kind, 0, output)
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
        super().__init__(native, None, [], gates)
        if spec["clone"]:
            self.clone_nodes(graph, nodes, self.names, 2)
        self.stores = [0xbb7a6e, 0xbb7b4a, 0xbb7c35]
        for rva in (0xbb7970, *self.stores, 0xbb7c94, 0xbb7cb0):
            at = native.base + rva
            self.hooks.append(u.hook_add(UC_HOOK_CODE, self.observe_edge, begin=at, end=at))

    def observe_edge(self, u, address, size, data):
        rva = address-self.native.base
        if rva == 0xbb7970:
            self.node = u.reg_read(x.UC_X86_REG_RCX)
            context = u.reg_read(x.UC_X86_REG_RDX)
            queue, = struct.unpack("<Q", u.mem_read(context+0x18, 8))
            self.suppressed = int(bool(queue) and queue != QUEUE)
            self.previous = u.mem_read(self.node+0x98, 3)
            self.sent = [None]*3
        elif rva in self.stores:
            assert u.reg_read(x.UC_X86_REG_XMM1) & 0xffffffffffffffff == self.node
            assert (u.reg_read(x.UC_X86_REG_RDI) != QUEUE) == self.suppressed
            self.sent[self.stores.index(rva)] = u.reg_read(x.UC_X86_REG_XMM0) & 0xffffffff
        else:
            for j in range(3):
                enabled, value = u.mem_read(self.node+0x50+24*j, 2)
                current = u.mem_read(self.node+0x98+j, 1)[0]
                self.rows.append([self.names[self.node], j+1, enabled, value, self.previous[j], current,
                                  self.sent[j], self.suppressed])

    def begin(self, values):
        super().begin()
        self.rows.clear()
        self.native.movement.put(self.inputs, "7i", *values)

    def snapshot(self):
        return [self.rows.copy(), self.events.copy()]


def stock_slots(archive):
    """Keep local event IDs and resolve the BOOL sources in saved slot order."""
    from reference_audit import inspect, members, payload
    with archive.open("rb") as stream:
        for path, entry in list(members(stream)):
            if not path.endswith(".hkx"):
                continue
            data = payload(stream, *entry)
            if b"BSEventOnFalseToTrueModifier" not in data:
                continue
            base, objects, links = inspect(data)
            graph = next(p for p, k in objects.items() if k == "hkbBehaviorGraphData")
            strings = links[graph+120]
            def text(field):
                start = base + links[field]
                return data[start:data.index(0, start)].decode("ascii")
            for node, kind in objects.items():
                if kind != "BSEventOnFalseToTrueModifier":
                    continue
                assert data[base+node+72] == 1
                bindings = links[node+16]
                count, = struct.unpack_from("<I", data, base+bindings+24)
                assert 1 <= count <= 3
                slots, sources = [], []
                for j in range(3):
                    at = node+80+24*j
                    enabled, test, event = struct.unpack_from("<BB6xi", data, base+at)
                    assert not test and at+16 not in links
                    if j >= count:
                        assert not enabled and event == -1
                        continue
                    field = links[bindings+16]+40*j
                    assert enabled and event >= 0 and text(field) == f"bVariableToTest{j+1}"
                    word, bit, source = struct.unpack_from("<ibb", data, base+field+28)
                    assert bit == -1 and source == 0 and data[base+links[graph+32]+6*word+4] == 0
                    slots.append(event)
                    sources.append((text(links[strings+48]+8*word), text(links[strings+16]+8*event)))
                yield dict(edgeSlots=slots, clone=True, dynamic=False, enableLeaf=False, initial=[0]*7,
                           path=path, sources=sources)


def vectors(native, archive=None, *, strings=False):
    for clone, gate, dynamic, enable, fade, slots in itertools.product(
            (False, True), (None, True, False), (False, True), (False, True),
            (0, 1, 2, 3), ([40, 41, 42], [40, -1, 40], [1, 41, -1])):
        spec = dict(edgeSlots=slots, clone=clone, dynamic=dynamic, enableLeaf=enable, initial=[1]*7)
        if strings:
            if not dynamic or not enable:
                continue
            spec["strings"] = [s for i in range(4) for s in (f"first{i}", "", f"last{i}")]
        if gate is not None:
            spec["gate"] = [7, 8, gate]
        schedule = {0: [7], 2: [8, 7], 4: [1, 7], 6: [1, 7], 8: [8], 9: [7], 14: [1, 7]}
        if slots[0] == 1:
            schedule = {0: [7], 6: [8, 7], 9: [1, 7]}
        frames = []
        for i, mask in enumerate([7, 7, 7, 0, 7, 3, 5, 6, 7, 7, 7, 7, 0, 3, 4, 0, 7, 1]):
            enabled = [7, 6, 7, 7, 5, 7, 7, 3, 7][i % 9]
            values = [int(bool(bits & (1 << j))) for bits in (mask, enabled) for j in range(3)]
            values.append(int(i not in (1, 5, 10, 11)))
            frames.append((schedule.get(i, []), .0625, values))
        yield graph_steps(native, [(0, 12), (.125, 18)], frames, [0, .2, .125, .25],
                          seconds=.25 if fade else 0, mode=fade or 1, modifiers=spec)
    if archive:
        stock = list(stock_slots(archive))
        assert len(stock) == 23
        for spec in stock:
            frames = [([], 1/30, [mask & 1, mask >> 1, 0, 0, 0, 0, 0])
                      for mask in (0, 1, 1, 3, 2, 0, 3, 3, 0)]
            yield graph_steps(native, [], frames, [0]*4, modifiers=spec)
