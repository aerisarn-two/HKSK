"""59688 resolves statement targets; 59687 and 59686 run under 58510."""
import itertools
import re
import struct
from unicorn import UC_HOOK_CODE, UC_HOOK_MEM_WRITE
from unicorn import x86_const as x
from native_machine import SM, graph_steps
from native_tracks import CONTEXT


ROOT, STRINGS, VALUES = 0x910000, 0x915000, 0x916000


class Probe:
    def __init__(self, native, graph, states, spec):
        self.native, self.nodes = native, []
        self.writes, self.runtime = [], []
        self.results, self.raised = [], []
        u, put = native.u, native.movement.put
        u.mem_write(ROOT, bytes(0x7000))
        put(SM + 0x7c, "i", -1)
        self.wrappers = []
        self.once = spec.get("once")
        self.seed = spec.get("expressionSeed")
        if self.seed is not None:
            put(0x131078, "Q", 0x131560)
            put(0x131560, "II", self.seed, self.seed)
        stride = 2048 if self.once else 4096
        for i, state in enumerate(states*2 if self.once else states):
            root = ROOT + i*stride
            node, array, data = root + 128, root + 256, root + 320
            if i < len(states):
                self.wrappers.append(root)
            self.nodes.append(node)
            put(root, "Q", native.base + 0x19de798)
            put(root + 0x48, "QQ", node, state)
            put(node, "Q", native.base + 0x19dfc78)
            for ptr in (root, node):
                put(ptr + 0x28, "B", 1)
            put(node + 0x48, "B7xQ", 1, array)
            if "enableIndex" in spec:
                bindings = ROOT + 0x4000 + 128*i
                put(node + 16, "Q", bindings)
                put(bindings + 16, "QIIi", bindings + 64, 1, 1, 0)
                offset, kind, output = native.modifier_roles["enable"]
                put(bindings + 80, "iiiibBBBB", offset+1, 0, 0, spec["enableIndex"], -1, 0, kind, 0, output)
            expressions = spec["expressions"][i]
            put(array, "Q", native.base + 0x19dfc58)
            put(array + 16, "QII", data, len(expressions), len(expressions))
            ptr = root + 1024
            for j, (text, mode) in enumerate(expressions):
                raw = text.encode("ascii")
                assert ptr + len(raw) < root + stride and j < 28
                u.mem_write(ptr, raw + b"\0")
                put(data + 24*j, "QiiB", ptr, -1, -1, mode)
                ptr += (len(raw) + 2) & ~1
        self.count = len(spec["types"])
        self.formats = ["f" if kind == 4 else "i" for kind in spec["types"]]
        info = graph + 0x600
        put(graph + 0x88, "Q", info)
        put(info + 0x78, "Q", STRINGS)
        put(info + 0x20, "QII", VALUES + 256, self.count, self.count)
        put(graph + 0xd8, "Q", VALUES)
        put(VALUES + 16, "QII", VALUES + 64, self.count, self.count)
        for i, kind in enumerate(spec["types"]):
            put(VALUES + 260 + 6*i, "B", kind)
        for j, names in enumerate((spec["events"], spec["variables"])):
            assert len(names) <= (16 if j == 0 else 32)
            pointers = STRINGS + 128 + 256*j
            put(STRINGS + 16 + 32*j, "QII", pointers, len(names), len(names))
            for i, name in enumerate(names):
                assert len(name) < 64
                ptr = STRINGS + 1024 + j*1024 + i*64
                put(pointers + i*8, "Q", ptr)
                u.mem_write(ptr, name.encode("ascii") + b"\0")
        if spec["limits"]:
            for i, limit in enumerate((-3, 5)):
                addr = VALUES + 512 + 128*i
                put(info + 0x50 + 16*i, "QII", addr, self.count, self.count)
                for j, kind in enumerate(spec["types"]):
                    put(addr + j*4, "f" if kind == 4 else "i", limit)
        put(CONTEXT + 8, "Q", graph)
        for i, node in enumerate(self.nodes):
            try:
                native.call(0xb084a0, node, CONTEXT, limit=5000000)
            except (RuntimeError, AssertionError) as err:
                raise RuntimeError((i, spec["expressions"][i])) from err
            compiled, = struct.unpack("<Q", u.mem_read(node + 0x58, 8))
            assert u.mem_read(compiled + 0x30, 1)[0] == len(spec["expressions"][i])
            for j, (text, _) in enumerate(spec["expressions"][i]):
                var, event = struct.unpack("<ii", u.mem_read(node + 192 + j*24 + 8, 8))
                if j in spec.get("unresolved", []):
                    assert var == event == -1, text
                else:
                    assert (var == -1) != (event == -1), text
        put(CONTEXT + 8, "Q", 0)
        self.branches = None
        if self.once:
            self.once_nodes(graph, states, spec)
        if "lists" in spec:
            self.graph = graph
            self.suppressed = []
            self.shared_lists(graph, states, spec)
        at, result, emit = (native.base + rva for rva in (0xb08130, 0xb081ff, 0xb082c0))
        self.hooks = [u.hook_add(UC_HOOK_CODE, self.observe, begin=at, end=at),
                      u.hook_add(UC_HOOK_CODE, self.result, begin=result, end=result),
                      u.hook_add(UC_HOOK_CODE, self.emit, begin=emit, end=emit)]
        if self.count:
            self.hooks.append(u.hook_add(UC_HOOK_MEM_WRITE, self.store, begin=VALUES+64, end=VALUES+63+self.count*4))

    def once_nodes(self, graph, states, spec):
        """BBAEB0/BBAF10 call private expression children, never active records."""
        from native_modifiers import Probe as GateProbe
        u, put = self.native.u, self.native.movement.put
        self.compiled = [bytes(u.mem_read(node+88, 8)) for node in self.nodes]
        self.initial = self.cloner = None
        targets, flags, groups = {}, {}, []
        for i, wrapper in enumerate(self.wrappers):
            node = ROOT+0x4000+256*i
            put(node, "Q", self.native.base+0x1a04b10)
            put(node+40, "B", 1)
            put(node+72, "B7xQ8xQ", 1, self.nodes[i] if self.once & 1 else 0,
                self.nodes[i+4] if self.once & 2 else 0)
            targets[node], flags[node] = str(i), 3
            if spec["listed"]:
                group = node+128
                put(group, "Q", self.native.base+0x19e0e00)
                put(group+40, "B", 1)
                put(group+48, "Q", 1)
                put(group+72, "B7xQIIQ", 1, group+96, 1, 1, node)
                groups.append(group)
                targets[group], flags[group] = "list", 1
                node = group
            put(wrapper+72, "Q", node)
        if spec["clone"]:
            self.cloner = GateProbe(self.native, None, [], [], targets)
            self.cloner.clone_nodes(graph, {SM, *states, *self.wrappers}, targets, flags, reuse=groups)

    def shared_lists(self, graph, states, spec):
        """One persistent list per owner, two gates with the same expression child."""
        from native_modifiers import Probe as GateProbe
        put = self.native.movement.put
        gates, targets, flags, groups = [], {}, {}, []
        for i in range(2):
            group = ROOT + i*4096 + 2048
            groups.append(group)
            put(group, "Q", self.native.base+0x19e0e00)
            put(group+40, "B", 1)
            put(group+72, "B7xQII", 1, group+96, 3, 3)
            put(group+96, "Q", self.nodes[2*i])
            put(group+48, "Q", 1)
            targets[group], flags[group] = "list", 1
            for j in range(2):
                node = self.nodes[2*i+j]
                targets[node], flags[node] = str(2*i+j), 2
                gate = group + 128 + 256*j
                put(group+104+8*j, "Q", gate)
                put(gate, "Q", self.native.base+0x19e0040)
                put(gate+40, "B", 1)
                put(gate+72, "B7xQiiB", 1, self.nodes[2*i+1], 7+j, 9+j, 0)
                targets[gate], flags[gate] = str(len(gates)), 1
                gates.append(gate)
                binding = gate + 128
                put(gate+16, "Q", binding)
                put(binding+16, "QIIi", binding+64, 1, 1, 0)
                offset, kind, output = self.native.modifier_roles["enable"]
                put(binding+80, "iiiibBBBB", offset+1, 0, 0, j, -1, 0, kind, 0, output)
        for wrapper, owner in zip(self.wrappers, spec["lists"], strict=True):
            put(wrapper+72, "Q", groups[owner])
        put(VALUES+64, "ii", *spec["initial"])
        self.branches = GateProbe(self.native, None, [], gates, targets)
        if spec["clone"]:
            self.branches.clone_nodes(graph, {SM, *states, *self.wrappers}, targets, flags, reuse=groups)

    def observe(self, u, address, size, data):
        node = u.reg_read(x.UC_X86_REG_RCX)
        if self.once:
            assert u.reg_read(x.UC_X86_REG_XMM2) & 0xffffffff == 0
            self.runtime.append(self.compiled.index(bytes(u.mem_read(node+88, 8))))
            return
        self.runtime.append(int(self.branches.enabled[node]) if self.branches else self.nodes.index(node))
        if self.branches:
            array, = struct.unpack("<Q", u.mem_read(self.graph+0x98, 8))
            records, count = struct.unpack("<QI", u.mem_read(array, 12))
            active = [records+144*i for i in range(count)]
            record, = (r for r in active if int.from_bytes(u.mem_read(r+0x58, 8), "little") == node)
            self.suppressed.append(u.mem_read(record+0x84, 1)[0])

    def result(self, u, address, size, data):
        assert u.reg_read(x.UC_X86_REG_AL)
        value, = struct.unpack("<i", u.mem_read(u.reg_read(x.UC_X86_REG_RSP) + 0x80, 4))
        self.results.append(value)

    def emit(self, u, address, size, data):
        # Before the queue mapping, including suppressed branches.
        self.raised.append((len(self.results)-1, u.reg_read(x.UC_X86_REG_ECX)))

    def store(self, u, access, address, size, value, data):
        assert size == 4
        self.writes.append(((address - VALUES - 64)//4, value & 0xffffffff))

    def begin(self, value):
        if self.once:
            if self.initial is None:
                self.initial = self.snapshot()
            if self.cloner:
                self.cloner.begin()
        if self.branches:
            self.branches.begin()
            self.suppressed.clear()
        inputs = value if isinstance(value, list) else [value]
        self.native.movement.put(VALUES + 64, "".join(self.formats[:len(inputs)]), *inputs)
        self.runtime.clear()
        self.writes.clear()
        self.results.clear()
        self.raised.clear()

    def snapshot(self):
        words = struct.unpack(f"<{self.count}I", self.native.u.mem_read(VALUES+64, self.count*4))
        result = [self.runtime.copy(), self.writes.copy(), words, self.results.copy(), self.raised.copy()]
        if self.seed is not None:
            result.append(struct.unpack("<I", self.native.u.mem_read(0x131564, 4))[0])
        if self.once and self.initial:
            result.append(self.initial)
            self.initial = []
        if self.branches:
            result.append(self.branches.events.copy())
            result.append(self.suppressed.copy())
        return result

    def close(self):
        if self.once and self.cloner:
            self.cloner.close()
        if self.branches:
            self.branches.close()
        for hook in self.hooks:
            self.native.u.hook_del(hook)


class SiblingAssignments(Probe):
    """Two sibling state machines can reach the same saved assignment list."""
    def __init__(self, native, graph, states, machines, spec):
        from native_modifiers import Probe as CloneProbe
        super().__init__(native, graph, states[1:5], spec)
        self.graph, self.suppressed = graph, []
        put = native.movement.put
        groups = []
        targets = {node: str(i) for i, node in enumerate(self.nodes)}
        flags = dict.fromkeys(self.nodes, 2)
        if spec["listed"]:
            for i, node in enumerate(self.nodes):
                group = ROOT + i*4096 + 2048
                groups.append(group)
                put(group, "Q", native.base+0x19e0e00)
                put(group+40, "B7xQ", 1, 1)
                put(group+72, "B7xQIIQ", 1, group+96, 1, 1, node)
                targets[group], flags[group] = "list", 1
        for i, owner in enumerate(spec["owners"]):
            put(self.wrappers[i]+72, "Q", (groups or self.nodes)[owner])
            put(machines[i//2]+0x258+512*(i%2), "Q", self.wrappers[i])
        self.branches = CloneProbe(native, None, [], [], targets)
        if spec["clone"]:
            self.branches.clone_nodes(graph, {SM, *machines, *states, *self.wrappers}, targets, flags, reuse=groups)

    def begin(self):
        super().begin([])


def sibling_assignments(native):
    from native_nested import scenario
    for owners, listed, clone, seconds, mode, switch in itertools.product(
            ([0, 0, 0, 0], [0, 1, 0, 1], [0, 1, 0, 2]), (False, True), (False, True),
            (0, .25), (1, 2, 3), (False, True)):
        if not seconds and mode != 1:
            continue
        config = dict(variables=["count", "chain", "sample"], types=[3, 4, 4],
                      events=["unused", "go"], limits=False, clone=clone, listed=listed, owners=owners,
                      expressionSeed=0xfffffff1, expressions=[
                          [("count = count + 1", 0), ("sample = rand01()", 0),
                           (f"chain = chain * 0.5 + sample + {i}", 0)] for i in range(4)])
        events = {1: [1], 7: [4], 15: [3], 21: [1], 27: [4], 34: [3]}
        if switch:
            events.update({8: [16], 12: [16], 23: [2], 29: [16]})
        yield scenario(native, -1, -1, 4, seconds, mode, .0625, [events.get(i, []) for i in range(40)],
                       sibling=dict(event=16, guard=-1, target=-1, fade=False, assignments=config))


def shared_lists(native):
    for owners, clone, initial, fade, mode, interrupt in itertools.product(
            ([0, 0, 0, 0], [0, 0, 1, 0], [0, 1, 0, 1]), (False, True),
            ([1, 1], [1, 0], [0, 1], [0, 0]), (None, 0, 2), (1, 2, 3), (False, True)):
        if fade is None and (mode != 1 or interrupt):
            continue
        spec = dict(variables=["IsEquipping", "IsUnequipping", "bAttached"], types=[0, 0, 0],
                    events=["unused", "go"], limits=False, clone=clone, initial=initial, lists=owners,
                    expressions=[[("bAttached = 0", 0)], [("bAttached = 1", 0)]]*2)
        schedule = {1:[7], 2:[8], 3:[1], 4:[9], 5:[10], 6:[8, 7], 7:[1, 9], 8:[7],
                    9:[10], 10:[9], 11:[7], 12:[1], 13:[8], 14:[9], 15:[10], 17:[7, 8], 19:[9, 10]}
        if interrupt:
            schedule[5], schedule[7] = [1, 10], [9]
        frames = [(schedule.get(i, []), .0625, [i % 2, int(i % 3 != 0), 0]) for i in range(21)]
        yield graph_steps(native, [], frames, [0, .125, 0, .25], seconds=0 if fade is None else .25,
                          flags=[fade or 0]*4, mode=mode, modifiers=spec)


def once_vectors(native):
    for once, listed, clone, duration, mode, interrupt in itertools.product(
            (1, 2, 3), (False, True), (False, True), (0, .25), (1, 2, 3), (False, True)):
        if not duration and mode != 1:
            continue
        spec = dict(variables=["input", "BlendJump", "chain"], types=[4]*3,
                    events=["unused", "go"], limits=False, clone=clone, listed=listed, once=once,
                    expressions=[[(f"BlendJump = {value}", 0), (f"chain = chain + BlendJump + input + {j}", 0)]
                                 for j, value in enumerate((.8, .2, .5, .25, .6, .3, .7, .125))])
        steps = (1, 3, 5, 11, 13) if interrupt else (1, 6, 11, 16, 21)
        frames = [([1] if i in steps else [], .0625, i/16) for i in range(26)]
        yield graph_steps(native, [], frames, [0, .125, 0, .25], seconds=duration, mode=mode, modifiers=spec)


def unresolved_targets(native):
    """Falmer's saved State assignment lacks a target; its inputs all exist."""
    for mode, duration, suppression, seed in itertools.product(range(4), (0, .25), (1, 2, 3), (0, 0xfffffff1)):
        if not duration and suppression != 1:
            continue
        statements = [("runStart if ( SpeedSampled > 100 )", 2),
                      ("walkStart if ( SpeedSampled < 130 )", 2),
                      ("State = cond (( iStateCurrent == 0), iState_Falmer1HMWalk, iState_Falmer1HMRun)", 0),
                      ("missing if rand01()", mode), ("unknown = rand01()", 0),
                      ("iState = iState + 1", 0), ("sample = rand01()", 0)]
        spec = dict(variables=["SpeedSampled", "iStateCurrent", "iState_Falmer1HMWalk",
                               "iState_Falmer1HMRun", "iState", "sample"], types=[4, 3, 3, 3, 3, 4],
                    events=["unused", "go", "runStart", "walkStart"], limits=False,
                    expressionSeed=seed, unresolved=[2, 3, 4], expressions=[statements]*4)
        frames = [([1] if i in (3, 5, 10, 14) else [], .0625, [speed, i % 2, 31, 42, -7, 0])
                  for i, speed in enumerate([0, 100, 120, 130, 170, 125, 90, 150, 100]*2)]
        yield graph_steps(native, [], frames, [0, .125, .25, 0], seconds=duration, mode=suppression, modifiers=spec)


def vectors(native):
    native.u.mem_map(ROOT, 0x7000)
    yield from shared_lists(native)
    for mode, limits, duration, suppression in itertools.product(range(4), (False, True), (0, .25), (1, 2, 3)):
        if not duration and suppression != 1:
            continue
        spec = dict(variables=["input", "flag", "small", "medium", "whole", "real", "chain"],
                    types=[4, 0, 1, 2, 3, 4, 4], events=["unused", "go", "a", "b", "c", "d"], limits=limits,
                    expressions=[[("flag = input", 0), ("small = input", 0), ("medium = input", 0),
                                  ("whole = input", 0), ("real = input", 0),
                                  (f"chain = real + flag + {i}", 0), (f"{event} if input", mode)]
                                 for i, event in enumerate("abcd")])
        values = [-.25, 0, .125, 1, 0, 1, 2, -3.25, 258, -129.75, 65538, 0, 1, -1, 2, 2, 0, .5, 1]
        frames = [([1] if i in (4, 6, 11, 14) else [], .125, val) for i, val in enumerate(values)]
        yield graph_steps(native, [(0, 10), (.2, 15)], frames, [0, .125, .25, 0],
                          seconds=duration, mode=suppression, modifiers=spec)
    for mode, duration, suppression in itertools.product(range(4), (0, .25), (1, 2, 3)):
        if not duration and suppression != 1:
            continue
        spec = dict(variables=["input", "sum"], types=[4, 4], events=["unused", "go", "mark"], limits=False,
                    expressions=[[("sum = sum + input", 0), ("go if(sum > 1)", mode)],
                                 [("mark if sum", mode)], [("mark if input", mode)], [("mark if input", mode)]])
        frames = [([], .125, val) for val in (-1, 0, 1, 1, 1, 1, 0, 0, 1, -1, 0)]
        yield graph_steps(native, [(0, 10), (.5, 15)], frames, [0]*4, seconds=duration,
                          mode=suppression, modifiers=spec)
    for mode, suppression, self_disable in itertools.product(range(4), (1, 2, 3), (False, True)):
        # A statement can close its own enable, including for the next branch
        # in this same update. The rest of the array still runs.
        spec = dict(variables=["input", "enabled"], types=[4, 0], enableIndex=1,
                    events=["unused", "go", "a", "b", "c", "d"], limits=False,
                    expressions=[[("enabled = input" if self_disable else "input = input", 0),
                                  (f"{event} if 1", mode), (f"{event} if input", mode)]
                                 for event in "abcd"])
        values = [1, 1, 0, 1, 1, 0, 1, 0, 0, 1, 1, 1, 0, 1, 1]
        frames = [([1] if i in (3, 5, 9) else [], .0625, [int(i % 3 != 0), v]) for i, v in enumerate(values)]
        yield graph_steps(native, [], frames, [0]*4, seconds=.25, mode=suppression, modifiers=spec)
    # Keep the entire saved statement, including the target and event mode.
    for (kind, text), modes in getattr(native, "expression_sources", {}).items():
        if kind != "hkbExpressionDataArray":
            continue
        target, op, rhs = re.fullmatch(r"([\w.]+)\s*(=|if\b)\s*(.+)", text.strip()).groups()
        variables = set(re.findall(r"\b[A-Za-z_]\w*\b", rhs)) - set(re.findall(r"\b(\w+)\s*\(", rhs))
        events = ["unused", "go"]
        if op == "=":
            variables.add(target)
        else:
            events.append(target)
        n = len(variables)
        frames = [([], .125, [v]*n) for v in (-1, 0, .5, 1, 100, -1, 1)]
        for mode in sorted(modes):
            spec = dict(variables=sorted(variables), types=[4]*n, events=events, limits=False,
                        expressions=[[(text, mode)], [], [], []], stock=True)
            yield graph_steps(native, [], frames, [0]*4, modifiers=spec)
