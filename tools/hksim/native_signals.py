"""AE event counters and exit signals, from finish-loaded objects through FIFO dispatch."""
import itertools
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_machine import SM, NotificationProbe, graph_steps
from native_modifiers import Probe


class SignalProbe(Probe):
    def __init__(self, native, graph, states, spec):
        u, put = native.u, native.movement.put
        self.wrappers, self.names, self.signals = [], {}, []
        gates, nodes = [], {SM, *states}
        self.random = graph + 0x560
        put(graph + 0x78, "Q", self.random)
        put(self.random, "II", spec["seed"], spec["seed"])
        put(SM + 0x7c, "i", -1)
        maximum, minimum, randomize = spec["counter"]
        for i, state in enumerate(states):
            root = 0x134010 + i*0x400
            group, counter, exit_node = root+256, root+512, root+768
            self.wrappers.append(root)
            # B13750 shares this unbound list; let Skyrim register it again
            # if a gate closes and reopens during a single FIFO pass.
            nodes.update((root, counter, exit_node))
            u.mem_write(root, bytes(0x3f0))
            put(counter+0x50, "i", 5)
            put(counter+0x60, "i", spec["send"]+i)
            put(counter+0x70, "bbB", maximum, minimum, randomize)
            put(exit_node+0x50, "i", 60+i)
            for node, va, table in ((counter, 0xbb7020, 0x1a04088), (exit_node, 0xbb7560, 0x1a04280)):
                put(node+0x48, "B", 1)
                native.call(va, node, 1)
                assert struct.unpack("<Q", u.mem_read(node, 8))[0] == native.base+table
                self.names[node] = str(i)
            assert u.mem_read(counter+0x78, 1)[0] == maximum
            put(group, "Q", native.base+0x19e0e00)
            put(group+0x48, "B", 1)
            put(group+0x50, "QIIQQ", group+96, 2, 2, counter, exit_node)
            child = group
            if "gate" in spec:
                child = root+0x380
                gates.append(child)
                nodes.add(child)
                put(child, "Q", native.base+0x19e0040)
                put(child+0x48, "B", 1)
                put(child+0x50, "QiiB", group, *spec["gate"])
            put(root, "Q", native.base+0x19de798)
            put(root+0x48, "QQ", child, state)
            for node in (root, child, group):
                put(node+0x28, "B", 1)
                put(node+0x30, "Q", 1)
        super().__init__(native, None, [], gates)
        self.notifications = None
        if "stance" in spec:
            from native_blender import bind_reals
            counters = [root+512 for root in self.wrappers]
            arena = 0x13f300
            self.stance, _ = bind_reals(put, graph, counters, [[0x48]]*4, arena)
            put(self.stance, "i", spec["stance"])
            put(arena+516, "B", 3)  # iCombatStance: INT32
            slots, values = [], []
            for i, counter in enumerate(counters):
                group = arena+1024+i*256
                put(group+32, "i", 0)
                put(group+64+28, "ibBBB", 0, -1, 0, 1, 3)
                slots.extend((counter+0x60, counter+256+0x50))
                values.extend(((spec["send"]+i, spec["growl"]), (60+i, "exit")))
            self.notifications = NotificationProbe(native, values)
            self.notifications.install_slots(slots)
            self.copies = []
            at = native.base + 0xb1f453
            self.hooks.append(u.hook_add(UC_HOOK_CODE, self.copy_enable, begin=at, end=at))
        self.clone_nodes(graph, nodes, self.names, 3)
        self.counter = None
        for rva in (0xbb7090, 0xbb70ab, 0xbb70dc, 0xbb71b8, 0xbb71de, 0xbb7333, 0xbb7673):
            at = native.base + rva
            self.hooks.append(u.hook_add(UC_HOOK_CODE, self.observe_signal, begin=at, end=at))

    def copy_enable(self, u, address, size, data):
        node = u.reg_read(x.UC_X86_REG_RCX)-0x48
        self.copies.append((self.names[node], bool(u.reg_read(x.UC_X86_REG_R8B))))

    def observe_signal(self, u, address, size, data):
        rva = address-self.native.base
        node = u.reg_read(x.UC_X86_REG_RCX)
        if rva in (0xbb71b8, 0xbb7673):
            # The actual FIFO payload store, before advancing its tail.
            event = u.reg_read(x.UC_X86_REG_XMM0) & 0xffffffff
            sender = u.reg_read(x.UC_X86_REG_XMM1) & 0xffffffffffffffff
            if rva == 0xbb7673:
                self.signals.append((self.names[sender], None, event, None, None))
            else:
                assert self.counter and sender == self.counter[0]
                self.raised = event
        elif rva in (0xbb7090, 0xbb70dc):
            assert self.counter is None
            self.counter = node, rva == 0xbb7090
            self.raised = None
        elif self.counter:
            node, entering = self.counter
            if not entering and rva == 0xbb7333:
                return  # the random draw returns to BB71DE
            seen, threshold = struct.unpack("<ib", u.mem_read(node+0x74, 5))
            self.signals.append((self.names[node], None if entering else 5, self.raised, seen, threshold))
            self.counter = None

    def begin(self, stance=None):
        super().begin()
        if self.notifications:
            self.native.movement.put(self.stance, "i", stance)
            self.notifications.begin()
        if self.initial is None:
            self.initial = self.signals.copy()
        self.signals.clear()

    def snapshot(self):
        assert self.counter is None
        state, = struct.unpack("<I", self.native.u.mem_read(self.random+4, 4))
        initial, self.initial = self.initial, []
        result = [self.signals.copy(), state, self.events.copy(), initial]
        if self.notifications:
            result.append(self.notifications.snapshot())
            result.append(self.copies.copy())
            self.copies.clear()
        return result

    def close(self):
        if self.notifications:
            self.notifications.close()
        super().close()


def growl_settings(archive):
    """Read the INT32 binding, event pair and string from the saved modifier."""
    from reference_audit import inspect, members, payload
    with archive.open("rb") as stream:
        entry = dict(members(stream))["meshes/actors/sabrecat/behaviors/forwardlocomotion.hkx"]
        data = payload(stream, *entry)
    base, objects, links = inspect(data)
    def text(slot):
        start = base+links[slot]
        return data[start:data.index(0, start)].decode()
    graph, = (p for p, kind in objects.items() if kind == "hkbBehaviorGraphData")
    node, = (p for p, kind in objects.items() if kind == "BSEventEveryNEventsModifier")
    table = links[graph+120]
    group = links[node+16]
    field = links[group+16]
    assert struct.unpack_from("<I4xi", data, base+group+24) == (1, 0)
    index, bit, source = struct.unpack_from("<ibb", data, base+field+28)
    assert (text(field), bit, source) == ("enable", -1, 0)
    assert text(links[table+48]+8*index) == "iCombatStance" and data[base+links[graph+32]+6*index+4] == 3
    assert data[base+node+72] == 1 and node+88 not in links
    ids = struct.unpack_from("<i12xi", data, base+node+80)
    assert [text(links[table+16]+8*i) for i in ids] == ["FootFront", "SoundPlay"]
    assert objects[links[node+104]] == "hkbStringEventPayload"
    return struct.unpack_from("<bb?", data, base+node+112), text(links[node+104]+16)


def bound_vectors(native, archive=None):
    """Sabre cat INT32 -> enable, including changes while a clone is live."""
    saved, sound = growl_settings(archive) if archive else ((22, 7, True), "NPCSabreCatAttack")
    for counter, initial, fade, gate, seed in itertools.product(
            ((1, 1, False), (3, 1, True), saved), (0, 1, -1), (0, 1, 2, 3), (False, True), (37, 91)):
        spec = dict(counter=counter, seed=seed, send=40, clone=True, stance=initial, growl=sound)
        if gate:
            spec["gate"] = [7, 8, True]
        frames = []
        for i in range(32):
            events = {4: [8], 6: [7], 10: [1], 17: [1], 19: [8, 7], 26: [1]}.get(i, [])
            frames.append((events+[5]*4, .0625, (1, 0, -1, 0, 256, 1, 1)[i%7]))
        yield graph_steps(native, [(0, 5), (.125, 5)], frames, [0, .2, .125, .25],
                          seconds=.25 if fade else 0, mode=fade or 1, modifiers=spec)


def stock_counters(archive):
    """Keep the saved periods and randomization; remap the events to fixture IDs."""
    from reference_audit import inspect, members, payload
    with archive.open("rb") as stream:
        for path, entry in list(members(stream)):
            if not path.endswith(".hkx"):
                continue
            data = payload(stream, *entry)
            if b"BSEventEveryNEventsModifier" not in data:
                continue
            base, objects, links = inspect(data)
            for node, kind in objects.items():
                if kind != "BSEventEveryNEventsModifier" or any(node+i in links for i in (16, 88, 104)):
                    continue
                assert data[base+node+72] == 1
                yield path, struct.unpack_from("<bb?", data, base+node+112)


def vectors(native, archive=None):
    for counter, seed, fade, gate, send in itertools.product(
            ((1, 1, False), (4, 1, False), (3, 1, True), (5, 2, True), (4, 4, True)),
            (0, 0xffffffff), (None, 1, 2, 3), (None, False, True), (40, 1)):
        spec = dict(counter=counter, seed=seed, send=send, clone=True)
        if gate is not None:
            spec["gate"] = [7, 8, gate]
        schedule = {0: [5, 5, 7, 5], 1: [5, 5, 5, 5], 2: [8, 5, 7, 5], 3: [5, 5],
                    5: [1, 7, 5], 6: [5, 5, 5, 5], 7: [5, 1, 5, 7, 5], 8: [8, 7, 5],
                    10: [5, 5, 5, 5], 13: [1], 15: [5, 5]}
        cues = [(0, 5), (.125, 5)]
        if send == 1:
            # One request at a time; don't loop back into a still-live generator.
            schedule = {0: [7], 5: [5], 10: [5], 15: [5]}
            cues = [(0, 5)] if fade else [(.125, 5)]
        frames = [(schedule.get(i, []), .0625) for i in range(19)]
        yield graph_steps(native, cues, frames, [0, .2, .125, .25],
                          seconds=.25 if fade else 0, mode=fade or 1, modifiers=spec)
    if archive:
        counters = list(stock_counters(archive))
        assert len(counters) == 84
        for i, (path, counter) in enumerate(counters):
            spec = dict(counter=counter, seed=1117+i, send=40, clone=True, path=path)
            # At least two full periods, including the slowest possible draw.
            frames = [([5]*4, .0625) for _ in range((counter[0]+1)//2)]
            frames.extend([([1], .0625), ([], .0625)])
            yield graph_steps(native, [], frames, [0, .2, .125, .25], modifiers=spec)
