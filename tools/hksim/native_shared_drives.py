"""Unbound drive writers shared across AE generator outputs during fades."""
import itertools
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_machine import SM, STUB, graph_steps
from native_modifiers import Probe
from native_ragdoll import TABLES, decode
from native_tracks import CONTEXT, IDENTITY


JOB = 0x925000


class DriveProbe(Probe):
    def __init__(self, native, graph, states, spec, *, extra=()):
        u, put = native.u, native.movement.put
        self.graph = graph
        self.additive = states[-1] if spec.get("additive") else None
        self.wrappers, self.calls = [], []
        put(SM + 0x7c, "i", -1)
        u.mem_write(JOB, bytes(4096))
        nodes = {SM, *states, *extra}
        self.writers = {}
        for i, kind in enumerate(("key", "rigid", "powered")):
            node = JOB + 512 + 256*i
            self.writers[node] = kind
            put(node, "Q", native.base+TABLES[kind])
            put(node+40, "B", 1)
            put(node+48, "Q", 1)
            put(node+72, "B", 1)
            if kind == "rigid":
                put(node+80, "13f", *spec["writers"][kind]["values"])
            elif kind == "powered":
                put(node+80, "5f", *spec["writers"][kind]["values"])
                put(node+120, "3hb", *spec["writers"][kind]["mode"])
            else:
                put(node+96, "Q", node+128)
                put(node+176, "QIIhh", node+192, 2, 2, *spec["writers"][kind]["indices"])
        for i, state in enumerate(states):
            root = JOB + 1536 + i*512
            group = root+128
            nodes.update((root, group))
            u.mem_write(root, bytes(512))
            self.wrappers.append(root)
            put(root, "Q", native.base+0x19de798)
            put(root+40, "B", 1)
            put(root+72, "QQ", group, state)
            put(group, "Q", native.base+0x19e0e00)
            put(group+40, "B", 1)
            put(group+48, "Q", 1)
            put(group+72, "B", 1)
            children = [node for node, tag in self.writers.items() if tag in spec["sharedDrives"][i]]
            if spec.get("foot", [None]*4)[i]:
                writer = root+256
                self.writers[writer] = f"foot{i}"
                put(writer, "Q", native.base+0x19e03e8)
                put(writer+40, "B", 1)
                put(writer+48, "Q", 1)
                put(writer+72, "B", 1)
                put(writer+80, "12f", *spec["foot"][i])
                children.append(writer)
            put(group+80, "QII", group+96, len(children), len(children))
            put(group+96, f"{len(children)}Q", *children)
        super().__init__(native, None, [], [])
        self.clone_nodes(graph, nodes, self.writers, 1, reuse=True)
        put(JOB+16, "Q", JOB+128)
        put(JOB+192, "QQQ", graph, CONTEXT, JOB+256)
        put(native.stack+40, "3Q", 0, 21, 0)
        native.call(0xad8310, JOB+256, 1, 3, 0)
        self.data, = self.read(JOB+256, "Q")
        self.fresh = bytes(u.mem_read(self.data, self.read(self.data, "I")[0]))
        for rva in (0xae87d0, 0xb03d40, 0xb166c0, 0xb17110, 0xb16e30, 0xb0a8d0):
            at = native.base + rva
            self.hooks.append(u.hook_add(UC_HOOK_CODE, self.generate, begin=at, end=at))

    def read(self, p, fmt):
        return struct.unpack("<"+fmt, self.native.u.mem_read(p, struct.calcsize("<"+fmt)))

    def generate(self, u, address, size, data):
        node = u.reg_read(x.UC_X86_REG_RCX)
        if address == self.native.base+0xae87d0:
            # Only the dense leaf pose is a fixture.
            base, = self.read(u.reg_read(x.UC_X86_REG_R9), "Q")
            for i in range(3):
                start, = self.read(base+16*(i+1)+4, "h")
                self.native.movement.put(base+16*(i+1)+8, "f", 1)
                self.native.movement.put(base+start, "12f", *IDENTITY)
            self.native.movement.put(base+start+48, "I", 3)
            if node == self.additive:
                self.native.movement.put(base+60, "B", 1)
            u.reg_write(x.UC_X86_REG_RIP, STUB+8)
        elif address == self.native.base+0xb03d40:
            self.calls.append([self.wrappers.index(node), []])
        else:
            self.calls[-1][1].append(self.writers[node])

    def snapshot(self):
        records, count = self.read(self.read(self.graph+152, "Q")[0], "QI")
        active = [self.read(records+144*j+88, "Q")[0] for j in range(count)]
        self.calls = []
        self.native.u.mem_write(self.data, self.fresh)
        self.native.call(0xc41730, rdx=JOB, limit=500000)
        # A writer may run on multiple outputs despite occupying just
        # one active record and one entry in the clone map.
        used = {name for _, names in self.calls for name in names}
        for node, name in self.writers.items():
            assert active.count(node) == int(name in used)
        tracks, fractions = decode(self.read, self.data, 3)
        start, fraction = self.read(self.data+196, "h2xf")
        foot = [fraction, self.read(self.data+start, "12f")] if fraction else None
        return dict(calls=self.calls, tracks=tracks, fractions=fractions, foot=foot)


def settings(lists):
    return dict(sharedDrives=lists, clone=True, writers={
        "key": dict(kind="key", indices=[0, 2]),
        "rigid": dict(kind="rigid", indices=None, values=[.125*(i+1) for i in range(13)]),
        "powered": dict(kind="powered", indices=None, weights=None, mode=[0, 1, 2, 2],
                        values=[200, .8, 1, 2, 1])})


def vectors(native):
    native.u.mem_map(JOB, 4096)
    for kind, fade, mode in itertools.product(TABLES, (None, 0, 2), (1, 2, 3)):
        if fade is None and mode != 1:
            continue
        lists = [[tag for tag in TABLES if tag == kind or i == 1 or i == 2 and tag == "key"] for i in range(4)]
        spec = settings(lists)
        frames = [([1] if i in (2, 4, 10) else [], .0625) for i in range(17)]
        yield graph_steps(native, [], frames, [0, .125, .2, .25], seconds=0 if fade is None else .25,
                          flags=[fade or 0]*4, mode=mode, modifiers=spec)
    native.u.mem_unmap(JOB, 4096)


def nested_vectors(native):
    from native_nested import scenario
    native.u.mem_map(JOB, 4096)
    for kind, other, sync, early in itertools.product(TABLES, TABLES, (False, True), (False, True)):
        spec = settings([[kind], [other], [t for t in TABLES if t != other], [t for t in TABLES if t in (kind, other)]])
        sequence = [[1]] + ([] if early else [[]]*5) + [[2], [], [4]] + [[]]*6
        yield scenario(native, 22, -1, 4, .25, 1, .0625, sequence, True,
                       wrapper=spec, markers=2, outer_sync=sync, inner_sync=sync)
    yield from arm_vectors(native)
    yield from arm_vectors(native, additive=True)
    yield from arm_vectors(native, difference=True)
    native.u.mem_unmap(JOB, 4096)


def arm_vectors(native, additive=False, difference=False):
    """Wrapper over a nested machine and a sibling clip, each with private controls."""
    for kind, other, sync, override, initial in itertools.product(TABLES, TABLES, (False, True), (False, True), (0, 1)):
        wrapper = settings([[kind], [other], ["key", "rigid"], ["powered", "key"]])
        if additive:
            wrapper["additive"] = True
            initial *= .7
        if difference:
            wrapper["differenceSlot"] = initial
        wrapper["foot"] = [[.1*(i+1)+.023*j for j in range(12)] if enabled else None
                           for i, enabled in enumerate((override, False, True, True))]
        spec = dict(target=22, guard=-1, event=4, seconds=.25, childFade=True,
                    wrapper=wrapper, timers=None, arm=True)
        tree = dict(groups=[[1, 4]], states=[0, -1, 2, 3], blendFlags=16, initial=[initial])
        values = [initial]*3 + [.35, .6, .25, .75, .2, 0, 1, .5, .25, .125, .35, .5, .25] + [.5]*5
        if additive:
            values = [min(.9, v) for v in values]
        events = {1: [1], 4: [2], 11: [2], 15: [4]}
        frames = [(events.get(i, []), .0625, [v]) for i, v in enumerate(values)]
        starts = [0, .125, .2, .25, .3]
        if difference:
            tree.update(groups=[[1, -2], [4, 5]], initial=[.25, .5])
            starts.append(.0625)
            frames = [(e, dt, [min(.9, v[0]), (.5, .25, 0, .75, 1, .6)[i % 6]])
                      for i, (e, dt, v) in enumerate(frames)]
        yield graph_steps(native, [], frames, starts, seconds=.25, mode=1,
                          flags=[0, 0, 0, 2*sync], nested=spec, tree=tree)
