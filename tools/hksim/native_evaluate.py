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
        for i, state in enumerate(states):
            root = ROOT + i*0x1000
            node, array, data = root + 128, root + 256, root + 320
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
                assert ptr + len(raw) < root + 4096 and j < 28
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
                assert (var == -1) != (event == -1), text
        put(CONTEXT + 8, "Q", 0)
        at, result, emit = (native.base + rva for rva in (0xb08130, 0xb081ff, 0xb082c0))
        self.hooks = [u.hook_add(UC_HOOK_CODE, self.observe, begin=at, end=at),
                      u.hook_add(UC_HOOK_CODE, self.result, begin=result, end=result),
                      u.hook_add(UC_HOOK_CODE, self.emit, begin=emit, end=emit)]
        if self.count:
            self.hooks.append(u.hook_add(UC_HOOK_MEM_WRITE, self.store, begin=VALUES+64, end=VALUES+63+self.count*4))

    def observe(self, u, address, size, data):
        self.runtime.append(self.nodes.index(u.reg_read(x.UC_X86_REG_RCX)))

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
        inputs = value if isinstance(value, list) else [value]
        self.native.movement.put(VALUES + 64, "".join(self.formats[:len(inputs)]), *inputs)
        self.runtime.clear()
        self.writes.clear()
        self.results.clear()
        self.raised.clear()

    def snapshot(self):
        words = struct.unpack(f"<{self.count}I", self.native.u.mem_read(VALUES+64, self.count*4))
        return [self.runtime.copy(), self.writes.copy(), words, self.results.copy(), self.raised.copy()]

    def close(self):
        for hook in self.hooks:
            self.native.u.hook_del(hook)


def vectors(native):
    native.u.mem_map(ROOT, 0x7000)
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
