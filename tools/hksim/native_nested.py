"""State machine chains in one 58510 update, including the 59400 lookup table."""
import itertools
import struct
from unicorn import UC_HOOK_CODE, UC_HOOK_MEM_WRITE
from unicorn import x86_const as x
from native_machine import SM, IndexedPoseJob, graph_steps


CHILD = 0x134010
GRAND = 0x135610
COMMON = 0x962010


def discover(native, graph, assign_ids=False, limit=50000):
    """58366 -> 58381. Supply only the external hkClass lookup for this graph."""
    put, u = native.movement.put, native.u
    registry = 0x13f100
    pointer = native.base + 0x3260f70
    old = bytes(u.mem_read(pointer, 8))
    put(pointer, "Q", registry)
    put(registry, "Q", registry)
    put(registry + 32, "QQ", registry + 80, registry + 64)
    u.mem_write(registry + 64, b"\x48\x89\xc8\xc3")
    u.mem_write(registry + 80, b"\xc3")
    def lookup(u, address, size, data):
        table, = struct.unpack("<Q", u.mem_read(u.reg_read(x.UC_X86_REG_RDX), 8))
        if table == native.base + 0x19e37f0:
            result = native.base + 0x3260380
        elif table == native.base + 0x19c09f0:
            result = native.base + 0x325bc70
        else:
            result = 0
        u.reg_write(x.UC_X86_REG_RAX, result)
    hook = u.hook_add(UC_HOOK_CODE, lookup, begin=registry+80, end=registry+80)
    try:
        native.call(0xace720, graph, limit=limit)
        if assign_ids:
            native.call(0xace8e0, graph)
    finally:
        u.hook_del(hook)
        u.mem_write(pointer, old)


def build_table(native, graph, deep, siblings, assign_ids=False, parallel=False, common=False, reverse=False,
                third=False, extra_arm=False, transfer=False, pairs=False, directions=(), choices=None, triple=False):
    discover(native, graph, assign_ids)
    u = native.u
    def ptr(addr):
        return struct.unpack("<Q", u.mem_read(addr, 8))[0]
    descriptors, count = struct.unpack("<QI", u.mem_read(ptr(graph + 0xb0) + 16, 12))
    if isinstance(transfer, dict) and transfer.get("outer"):
        order = [SM, GRAND, CHILD]
        if transfer.get("clip"):
            if transfer.get("extra"):
                order.append(COMMON)
            assert [ptr(descriptors+48*i) for i in range(count)] == order
            assert struct.unpack("<4i", u.mem_read(ptr(ptr(descriptors+32)), 16)) == (-1, 1, -1, -1)
            assert struct.unpack("<2i", u.mem_read(ptr(ptr(descriptors+48+32)), 8)) == (count-1, -1)
            return
        if transfer.get("deep"):
            order.append(COMMON)
            assert struct.unpack("<2i", u.mem_read(ptr(ptr(descriptors+96+32)), 8)) == (3, -1)
        assert [ptr(descriptors+48*i) for i in range(count)] == order
        assert struct.unpack("<4i", u.mem_read(ptr(ptr(descriptors+32)), 16)) == (-1, 1, 2, -1)
        assert struct.unpack("<2i", u.mem_read(ptr(ptr(descriptors+48+32)), 8)) == (2, -1)
        return
    if common == "machineSelector":
        assert [ptr(descriptors+48*i) for i in range(count)] == [SM, GRAND, COMMON, CHILD]
        assert struct.unpack("<4i", u.mem_read(ptr(ptr(descriptors+32)), 16)) == (-1, 3, -1, -1)
        assert struct.unpack("<2i", u.mem_read(ptr(ptr(descriptors+48*3+32)), 8)) == (1, -1)
        return
    if common == "switchClip":
        assert [ptr(descriptors+48*i) for i in range(count)] == [SM, CHILD, COMMON, GRAND, COMMON+4096]
        assert struct.unpack("<4i", u.mem_read(ptr(ptr(descriptors+32)), 16)) == (-1, 3, -1, -1)
        for index, target in ((1, 2), (3, 4)):
            assert struct.unpack("<2i", u.mem_read(ptr(ptr(descriptors+48*index+32)), 8)) == (target, -1)
        return
    if common == "directArm":
        assert [ptr(descriptors+48*i) for i in range(count)] == [SM, CHILD, COMMON]
        assert struct.unpack("<4i", u.mem_read(ptr(ptr(descriptors+32)), 16)) == (-1, 1, 2, -1)
        assert struct.unpack("<2i", u.mem_read(ptr(ptr(descriptors+48+32)), 8)) == (2, -1)
        return
    if common == "reparentArm":
        assert [ptr(descriptors+48*i) for i in range(count)] == [SM, CHILD, COMMON, GRAND, COMMON+4096]
        for index, target in ((1, 2), (3, 4), (4, 2)):
            assert struct.unpack("<2i", u.mem_read(ptr(ptr(descriptors+48*index+32)), 8)) == (target, -1)
        return
    if common in ("reparentTree", "reparentDag"):
        inner = [COMMON+12288] if common == "reparentDag" else []
        order = [SM, CHILD, COMMON, *inner, COMMON+4096, GRAND]
        assert [ptr(descriptors+48*i) for i in range(count)] == order
        assert struct.unpack("<4i", u.mem_read(ptr(ptr(descriptors+32)), 16)) == (-1, 1, count-1, -1)
        # AD0C90 keeps the first result for the cache. The first parent
        # gets both descriptor writes; the second gets one cached write.
        for index, target in ((1, count-2), (count-1, 2)):
            assert struct.unpack("<2i", u.mem_read(ptr(ptr(descriptors+48*index+32)), 8)) == (target, -1)
        if inner:
            for index in (2, 4):
                assert struct.unpack("<2i", u.mem_read(ptr(ptr(descriptors+48*index+32)), 8)) == (3, -1)
        return
    if common == "reparentEntry":
        assert [ptr(descriptors+48*i) for i in range(count)] == [SM, CHILD, GRAND, COMMON, COMMON+4096]
        assert struct.unpack("<2i", u.mem_read(ptr(ptr(descriptors+48+32)), 8)) == (2, 4)
        for index in (2, 4):
            assert struct.unpack("<2i", u.mem_read(ptr(ptr(descriptors+48*index+32)), 8)) == (3, -1)
        return
    if triple:
        assert [ptr(descriptors+48*i) for i in range(count)] == [SM, CHILD, GRAND, COMMON]
        assert struct.unpack("<4i", u.mem_read(ptr(ptr(descriptors+32)), 16)) == (-1, 3, -1, -1)
        return
    if choices:
        order = [SM, CHILD, GRAND] + ([COMMON] if choices == "nested" else [])
        assert [ptr(descriptors+48*i) for i in range(count)] == order
        assert struct.unpack("<4i", u.mem_read(ptr(ptr(descriptors+32)), 16)) == (-1, 1, -1, -1)
        return
    if directions:
        assert [ptr(descriptors+48*i) for i in range(count)] == [SM, CHILD, *directions]
        assert struct.unpack("<4i", u.mem_read(ptr(ptr(descriptors+32)), 16)) == (-1, count-1, -1, -1)
        return
    if extra_arm:
        order = [SM, CHILD, COMMON, GRAND] if extra_arm == 1 else [SM, CHILD, GRAND, COMMON]
        assert count == 4 and [ptr(descriptors+48*i) for i in range(4)] == order
        assert struct.unpack("<4i", u.mem_read(ptr(ptr(descriptors+32)), 16)) == (-1, 1, order.index(GRAND), -1)
        assert struct.unpack("<ii", u.mem_read(descriptors+48*order.index(COMMON)+40, 8)) == (extra_arm, 0)
        if common == "reparent":
            for index in (1, 3):
                assert struct.unpack("<2i", u.mem_read(ptr(ptr(descriptors+48*index+32)), 8)) == (2, -1)
        return
    if third:
        assert count == 4 and [ptr(descriptors+48*i) for i in range(4)] == [SM, CHILD, GRAND, COMMON]
        assert struct.unpack("<4i", u.mem_read(ptr(ptr(descriptors+32)), 16)) == (-1, 1, 2, 3)
        return
    if common == "pair":
        assert [ptr(descriptors+48*i) for i in range(count)] == [SM, CHILD, COMMON, COMMON+4096, GRAND]
        assert struct.unpack("<4i", u.mem_read(ptr(ptr(descriptors+32)), 16)) == (-1, 4, -1, -1)
        for i in (1, 4):
            assert struct.unpack("<2i", u.mem_read(ptr(ptr(descriptors+48*i+32)), 8)) == (2, 3)
        return
    if common:
        assert count == 4 and [ptr(descriptors+48*i) for i in range(4)] == [SM, CHILD, COMMON, GRAND]
        assert struct.unpack("<4i", u.mem_read(ptr(ptr(descriptors+32)), 16)) == (-1, 3, -1, -1)
        for i in (1, 3):
            assert struct.unpack("<2i", u.mem_read(ptr(ptr(descriptors+48*i+32)), 8)) == (2, -1)
        assert struct.unpack("<ii", u.mem_read(descriptors+96+40, 8)) == (1, 0)
        return
    if parallel and reverse:
        assert [ptr(descriptors+48*i) for i in range(count)] == [SM, GRAND, CHILD]
        assert struct.unpack("<4i", u.mem_read(ptr(ptr(descriptors+32)), 16)) == (-1, 2, -1, -1)
        return
    assert count == 2 + (deep or siblings or parallel) and ptr(descriptors) == SM and ptr(descriptors + 48) == CHILD
    if ptr(graph + 0xb8):
        # A missing hkbBehaviorGraph class lookup silently assigns the
        # parent's event map to the child during cascading exits.
        assert ptr(descriptors + 48 + 8) == 0x941010
    by_state = ptr(ptr(descriptors + 0x20))
    if isinstance(transfer, dict):
        if transfer.get("mixed"):
            assert count == 2 and struct.unpack("<4i", u.mem_read(by_state, 16)) == (-1, 1, 1, -1)
            return
        assert struct.unpack("<4i", u.mem_read(by_state, 16)) == (-1, 1, 1 if transfer["reverse"] else 2, -1)
        assert ptr(descriptors+96) == GRAND
        return
    if transfer:
        assert struct.unpack("<4i", u.mem_read(by_state, 16)) == (-1, 1, 1, -1)
        assert struct.unpack("<ii", u.mem_read(descriptors+48+40, 8)) == (0, 1)
        return
    # Two descriptor entries can point back to one parent state. Only
    # the last survives in the state -> nested machine lookup.
    assert struct.unpack("<4i", u.mem_read(by_state, 16)) == (-1, 2 if parallel else 1, 2 if siblings else -1, -1)
    if deep or siblings or parallel:
        assert ptr(descriptors + 96) == GRAND
    if deep:
        by_state = ptr(ptr(descriptors + 48 + 0x20))
        assert struct.unpack("<2i", u.mem_read(by_state, 8)) == ((2, 2) if pairs else (-1, 2) if reverse else (2, -1))
        assert struct.unpack("<ii", u.mem_read(descriptors+96+40, 8)) == (1, int(reverse))


class Probe:
    collect = True
    competing = False
    track_pending = False
    deferred = None

    def __init__(self, native, modifier, deep):
        self.native = native
        self.modifier = modifier
        self.nodes = [SM, CHILD, GRAND] if deep else [SM, CHILD]
        self.pending = {}
        self.hooks = [native.u.hook_add(UC_HOOK_CODE, self.observe, begin=native.base+a, end=native.base+a)
                      for a in (0xaf2340, 0xaf2940, 0xaf2690, 0xaf2950, 0xaf7339, 0xaf8d6a, 0xad022d, 0xad0277)]

    def begin(self, *inputs):
        self.events, self.steps, self.lifecycle, self.indices = [], [], [], []
        self.global_entries = []
        if hasattr(self, "guard_word"):
            self.decisions = []
            self.native.movement.put(self.guard_word, "i", inputs[0])
        if self.modifier:
            self.modifier.begin()

    def observe(self, u, address, size, data):
        rva = address - self.native.base
        if rva == 0xad0277:
            level = self.nodes.index(u.reg_read(x.UC_X86_REG_RAX))
            self.pending[level] = u.reg_read(x.UC_X86_REG_ECX)
            return
        if rva == 0xad022d:
            level = self.nodes.index(u.reg_read(x.UC_X86_REG_RDI))
            self.pending[level] = u.reg_read(x.UC_X86_REG_EAX)
            self.global_entries.append([level, self.pending[level]])
            return
        if rva == 0xaf7339:
            level = self.nodes.index(u.reg_read(x.UC_X86_REG_RSI))
            self.pending[level] = u.reg_read(x.UC_X86_REG_EAX)
            return
        node = u.reg_read(x.UC_X86_REG_RCX)
        level = self.nodes.index(node)
        if rva == 0xaf8d6a:
            # A zero-weight blender arm can consume the index much later.
            index, = struct.unpack("<i", u.mem_read(node+0xfc, 4))
            assert index == self.pending.pop(level)
            self.indices.append([level, index])
        elif rva == 0xaf2940:
            event, = struct.unpack("<i", u.mem_read(u.reg_read(x.UC_X86_REG_R8), 4))
            self.events.append([level, event])
        elif rva == 0xaf2690:
            delta, = struct.unpack("<f", struct.pack("<I", u.reg_read(x.UC_X86_REG_XMM2) & 0xffffffff))
            self.steps.append([level, delta])
        else:
            assert level > 0
            self.lifecycle.append([level, rva == 0xaf2340])

    def state(self, node):
        read = self.native.u.mem_read
        if not read(node + 0x88, 1)[0]:
            return None
        count, = struct.unpack("<i", read(node + 0xb8, 4))
        effects = []
        for j in range(count):
            effect, target = struct.unpack("<Q24xi", read(node + 0x800 + j*40, 36))
            effects.append([target, struct.unpack("<f", read(effect + 0x84, 4))[0]])
        return [struct.unpack("<i", read(node + 0x80, 4))[0],
                *struct.unpack("<f4xi", read(node + 0xf0, 12)), effects]

    def snapshot(self):
        result = [[self.state(node) for node in self.nodes[1:]], self.events, self.steps, self.lifecycle, self.indices,
                  self.modifier.snapshot() if self.modifier else getattr(self, "decisions", None)]
        if self.deferred:
            owner, child = self.deferred
            read = self.native.u.mem_read
            if read(owner+0x88, 1)[0] and struct.unpack("<i", read(owner+0xb8, 4))[0] == 2:
                # The repeated edge leaves one active target. AF175D chooses
                # the newer delta parent only for a synchronized effect.
                def ptr(at):
                    return struct.unpack("<Q", read(at, 8))[0]
                start, count = struct.unpack("<QI", read(ptr(0x131098), 12))
                nodes = [ptr(start+144*i+0x58) for i in range(count)]
                assert nodes.count(child) == 1
                record = start+144*nodes.index(child)
                refs, parent, mute = struct.unpack("<i8xi8xB", read(record+0x6c, 25))
                first = ptr(owner+0xb0)
                synced = bool(read(ptr(first)+88, 1)[0] & 2)
                assert refs == 2 and nodes[parent] == ptr(first+40*synced)
                assert mute == (read(ptr(first)+73, 1)[0] == 3)
        if self.competing:
            result.append(self.global_entries)
        if self.track_pending:
            read = self.native.u.mem_read
            data, count = struct.unpack("<QI", read(CHILD+0xe0, 12))
            result.append([struct.unpack("<i", read(data+24*i+12, 4))[0] for i in range(count)])
        return result

    def close(self):
        if self.modifier:
            self.modifier.close()
        for hook in self.hooks:
            self.native.u.hook_del(hook)


class SharedOverlayJob(IndexedPoseJob):
    """Two sibling machines reach the same clip from different fixed blenders."""
    def __init__(self, native, graph, tracks, blends, config):
        super().__init__(native, graph, tracks)
        self.blends, self.graph = blends, graph
        self.shared = 0x13c010+5*0x210
        put = native.movement.put
        for i, blend in enumerate(blends):
            put(blend+16, "Q", 0)
            for j, weight in enumerate(config["masks"][i]):
                mask = self.job+512+128*(2*i+j)
                put(blend+384+128*j+56, "Qff", mask, 1, config["world"][i][j])
                put(mask+48, "QIIf", mask+64, 1, 1, weight)

    def begin(self):
        self.calls = 0

    def leaf(self, u, address, size, data):
        if u.reg_read(x.UC_X86_REG_RCX) == self.shared:
            self.calls += 1
        super().leaf(u, address, size, data)

    def snapshot(self):
        self.generate()
        read = self.native.u.mem_read
        array, = struct.unpack("<Q", read(self.graph+0x98, 8))
        start, count = struct.unpack("<QI", read(array, 12))
        nodes = [struct.unpack("<Q", read(start+144*i+0x58, 8))[0] for i in range(count)]
        parents = [i for i, node in enumerate(self.blends) if node in nodes]
        assert nodes.count(self.shared) == self.calls == bool(parents)
        if parents:
            record = start+144*nodes.index(self.shared)
            refs, parent, suppression = struct.unpack("<i8xi8xB", read(record+0x6c, 25))
            assert refs == len(parents)
            assert 0 <= parent < count and nodes[parent] == self.blends[parents[-1]]
        else:
            suppression = -1
        return [struct.unpack("<f", read(self.output+176, 4))[0], len(parents), suppression]


class MachineWords:
    """Observe actual ADBA30 copies in order, even when the value is unchanged."""
    def __init__(self, native, graph, spec, parallel=False):
        self.native = native
        put = native.movement.put
        self.words = 0x13f400
        put(graph+0xd8, "Q", 0x13f300)
        kinds = (0, 3, 0, 3, 0, 3) if parallel else (0, 3, 0, 3, 3)
        self.count = 6 if parallel else 4
        put(0x13f310, "QII", self.words, len(kinds), len(kinds))
        put(self.words, "6i", 1, 0, 0, -1, 0 if parallel else 32, -1)
        put(graph+0x620, "QII", 0x13f500, len(kinds), len(kinds))
        for i, kind in enumerate(kinds):
            put(0x13f500+6*i+4, "B", kind)
        for j, node in enumerate((SM, CHILD, GRAND) if parallel else (SM, CHILD)):
            put(node+135, "B", spec["mode"])
            fields = spec["fields"] if j else ["isActive", "currentStateId"]
            table = 0x13f700+256*j
            put(node+16, "Q", table)
            put(table+16, "QIIiB", table+64, len(fields), len(fields), -1, any(f != "startStateId" for f in fields))
            for k, field in enumerate(fields):
                offset, kind, output = native.modifier_roles[field]
                slot = 4 if not output else 2*j + (field == "currentStateId")
                put(table+80+40*k, "iiiibBBBB", offset+1, 0, 0, slot, -1, 0, kind, 3 if kind == 7 else 0, output)
        self.hook = native.u.hook_add(UC_HOOK_MEM_WRITE, self.write, begin=self.words, end=self.words+4*self.count-1)

    def begin(self, *inputs):
        self.writes = []

    def write(self, u, access, address, size, value, data):
        assert size == 4
        self.writes.append(((address-self.words)//4, value))

    def snapshot(self):
        return [self.writes, struct.unpack(f"<{self.count}i", self.native.u.mem_read(self.words, 4*self.count))]

    def close(self):
        self.native.u.hook_del(self.hook)


class BridgePoseJob(IndexedPoseJob):
    """Multiple incoming edges must not run a leaf generation job twice."""
    def generate(self):
        self.visited = set()
        super().generate()

    def leaf(self, u, address, size, data):
        node = u.reg_read(x.UC_X86_REG_RCX)
        assert node not in self.visited
        self.visited.add(node)
        super().leaf(u, address, size, data)


class MachineWrapperJob(MachineWords):
    """A direct path and a BSIsActiveModifier wrapper share one machine."""
    def __init__(self, native, graph, states, spec, tracks):
        from native_modifiers import arm_latches, Probe as Outputs
        super().__init__(native, graph, spec["machineWords"])
        self.graph = graph
        put = native.movement.put
        self.shared = GRAND if "grand" in spec else CHILD
        wrappers = [self.shared]
        word = arm_latches(native, graph, wrappers, 4)
        put(word, "I", 0)
        self.wrapper, = wrappers
        latch = self.wrapper+128
        config = spec["machineWrapper"]
        put(latch+48, "Q", config["userData"])
        put(latch+72, "B", config["enabled"])
        self.latch = Outputs(native, word, [], [], output_only=True)
        if config["clone"]:
            self.latch.clone_nodes(graph, {SM, CHILD, self.shared, *states, self.wrapper}, {latch: "ready"}, 2)
        if self.shared == GRAND:
            put(CHILD+0x458, "Q", self.wrapper)
            put(CHILD+0x4d0, "i", 3)
        else:
            put(0x138558+128, "Q", self.wrapper if config["reverse"] else CHILD)
            put(0x138558+256, "Q", CHILD if config["reverse"] else self.wrapper)
            put(0x139f20+48, "ii", 2 if config["concurrent"] else 3, 1)
        self.pose = BridgePoseJob(native, graph, tracks)

    def begin(self):
        self.latch.begin()
        super().begin()

    def snapshot(self):
        before = len(self.latch.writes)
        self.pose.generate()
        read = self.native.u.mem_read
        array, = struct.unpack("<Q", read(self.graph+0x98, 8))
        start, count = struct.unpack("<QI", read(array, 12))
        nodes = [struct.unpack("<Q", read(start+144*i+0x58, 8))[0] for i in range(count)]
        assert nodes.count(self.shared) == int(struct.unpack("<i", read(SM+0x80, 4))[0] != 0)
        link = None
        if self.shared in nodes:
            record = start+144*nodes.index(self.shared)
            refs, parent, muted = struct.unpack("<i8xi8xB", read(record+0x6c, 25))
            assert refs in (1, 2) and (refs == 1 or nodes[parent] == self.wrapper)
            link = [refs, nodes[parent] == self.wrapper, muted]
        return [*super().snapshot(), struct.unpack("<f", read(self.pose.output+176, 4))[0],
                link, self.latch.writes.copy(), len(self.latch.writes)-before]

    def close(self):
        self.pose.close()
        self.latch.close()
        super().close()


class ReparentJob(MachineWords):
    """Two distinct parent machines use one live child through saved paths."""
    def __init__(self, native, graph, states, spec, tracks):
        from native_modifiers import arm_latches, Probe as Outputs
        super().__init__(native, graph, spec["machineWords"])
        self.graph = graph
        put = native.movement.put
        config = spec["reparent"]
        self.parents = (CHILD, GRAND)
        self.parent_cuts = config.get("parentCuts")
        if config.get("exchange"):
            # Returning to the child and leaving it now use the same event
            # on opposite parents. Both changes precede one AF10B0 pass.
            put(CHILD+0x4d0, "i", 16)
            put(GRAND+0x4d0, "i", 2)
        self.direct_arm = config.get("arm", {}).get("direct", False)
        if "grand" in spec:
            self.parents = (GRAND, COMMON+4096)
            machine(native, COMMON+4096, [COMMON, states[2]], 95, 17, 84, False)
            put(CHILD+0x458, "Q", COMMON+4096)
            put(CHILD+0x4d0, "i", 3)
        machine(native, COMMON, [states[1], states[5]], 96, config.get("trigger", 18), 80, False)
        self.shared = COMMON
        self.inner = config.get("inner", False)
        if "tree" in config:
            from native_tree import blender_node
            self.shared = COMMON+8192
            machine(native, COMMON+4096, [states[3], states[4]], 95, 17, 84, False)
            if self.inner:
                machine(native, COMMON+12288, [states[1], states[3]], 94, 19, 88, False)
                for arm in (COMMON, COMMON+4096):
                    put(arm+0x258, "Q", COMMON+12288)
            native.u.mem_write(self.shared, bytes(704))
            blender_node(native, self.shared, [COMMON, COMMON+4096], 0, [1, 1])
            put(self.shared+384+64, "f", config["tree"])
            if config["returning"]:
                put(0x139f20+52, "i", 1)
        wrappers = [self.shared, self.shared]
        word = arm_latches(native, graph, wrappers, 4)
        put(word, "I", 0)
        self.latch = Outputs(native, word, [], [], output_only=True)
        nodes = [self.shared, *wrappers]
        self.paths = [nodes[j] for j in config["paths"]]
        if config["bound"]:
            put(0x13f318, "II", 7, 7)
            put(graph+0x628, "II", 7, 7)
            put(0x13f500+6*6+4, "B", 4)
            table = 0x13fa00
            put(table+16, "QIIiB", table+64, 1, 1, -1, 0)
            put(table+80, "iiiibBBBB", 0x51, 0, 0, 6, -1, 0, 11, 4, 0)
            for node in (0x13bd00, 0x13bf00):
                put(node+16, "Q", table)
            if any(config["paths"]):
                self.latch.clone_nodes(graph, {SM, CHILD, GRAND, COMMON, *states, *wrappers},
                                       {p+128: str(i) for i, p in enumerate(wrappers) if p in self.paths}, 2)
        for parent, path in zip(self.parents, self.paths):
            put(parent+0x258, "Q", path)
        if "arm" in config:
            from native_tree import blender_node
            blend = COMMON+8192
            native.u.mem_write(blend, bytes(704))
            inputs = [states[3], self.paths[0]]
            if config["arm"]["first"]:
                inputs.reverse()
            blender_node(native, blend, inputs, 0, [1, 1])
            put(blend+384+64, "f", 1)
            put(CHILD+0x258, "Q", blend)
            if self.direct_arm:
                put(0x138558+256, "Q", self.paths[1])
            if config["arm"]["deep"]:
                machine(native, COMMON+4096, [self.paths[1], states[2]], 95, 17, 84, False)
                put(GRAND+0x258, "Q", COMMON+4096)
            if self.paths[0] == COMMON:
                self.paths[0] = blend
            if self.paths[1] == COMMON and config["arm"]["deep"]:
                self.paths[1] = COMMON+4096
        if config["middle"]:
            put(0x139a20+52, "i", 3)
            put(0x13a420+48, "ii", 9, 2)
        self.pose = BridgePoseJob(native, graph, tracks)

    def begin(self, *inputs):
        super().begin()
        self.latch.begin()

    def snapshot(self):
        before = len(self.latch.writes)
        self.pose.generate()
        read = self.native.u.mem_read
        array, = struct.unpack("<Q", read(self.graph+0x98, 8))
        start, count = struct.unpack("<QI", read(array, 12))
        nodes = [struct.unpack("<Q", read(start+144*i+0x58, 8))[0] for i in range(count)]
        parents = [i for i, owner in enumerate(self.parents) if owner in nodes and
                   (not self.parent_cuts or read(owner+0x80, 1)[0] == 22)]
        if self.direct_arm and (read(SM+0x80, 1)[0] == 2 or not parents and COMMON in nodes):
            parents.append(1)
        assert nodes.count(self.shared) == bool(parents)
        if self.shared != COMMON:
            assert nodes.count(COMMON) == nodes.count(COMMON+4096) == bool(parents)
        if self.inner:
            assert nodes.count(COMMON+12288) == bool(parents)
            if parents:
                record = start+144*nodes.index(COMMON+12288)
                refs, parent = struct.unpack("<i8xi", read(record+0x6c, 16))
                assert refs == 2 and nodes[parent] == COMMON+4096
        link = None
        if parents:
            record = start+144*nodes.index(self.shared)
            refs, parent, muted = struct.unpack("<i8xi8xB", read(record+0x6c, 25))
            edges = [self.paths[i] if self.paths[i] != self.shared else self.parents[i] for i in parents]
            # The old parent supplies +78 even when the new parent
            # is reached first. In the deep case state 22 is the return.
            reverse = len(parents) == 2 and (read(CHILD+0x80, 1)[0] == 22 if self.parents[0] == GRAND else
                                              read(SM+0x80, 1)[0] == 1)
            # An independent blender loses +78 to a machine parent.
            if len(edges) == 2 and edges[0] == COMMON+8192:
                reverse = True
            assert refs == len(set(edges)) and nodes[parent] == edges[int(reverse)]
            if self.parent_cuts:
                event, = struct.unpack("<i", read(record+0x7c, 4))
                assert event == parent and read(start+144*event+0x84, 1)[0] == muted
            link = [refs, nodes[parent], muted]
        return [*super().snapshot(), struct.unpack("<f", read(self.pose.output+176, 4))[0],
                link, self.latch.writes.copy(), len(self.latch.writes)-before]

    def close(self):
        self.pose.close()
        self.latch.close()
        super().close()


class ParallelJob(MachineWords):
    """Keep the original mask, machine, effect and wrapper jobs; supply only leaf poses."""
    def __init__(self, native, graph, spec, blend, config, tracks, clones=None):
        super().__init__(native, graph, spec, True)
        self.clones = clones
        self.latch = "latch" in config or "unwrap" in config
        self.wrapper_paths = config.get("paths")
        self.graph, self.blend, self.master = graph, blend, config["master"]
        self.shared = GRAND if config.get("defaultTurn") else CHILD
        self.turn_slot = config.get("turnSlot")
        self.selector_owner = config.get("selectorOwner")
        self.direct_sibling = config.get("directSibling", False)
        self.clip_sibling = config.get("clipSibling")
        self.control_parents = ((CHILD, GRAND, COMMON) if "controlSlots" in config else
                                (CHILD, GRAND) if config.get("sharedControl") else ())
        self.switch_clip = config.get("switchClip")
        self.ladder_exit = config.get("ladderExit")
        self.common_pair = config.get("common") == "pair"
        self.transfer = config.get("transfer")
        self.bridge = config.get("bridge")
        self.timer = None
        self.effect_hook = None
        if self.bridge:
            if self.bridge["timer"]:
                from native_modifiers import Probe as TimerProbe
                self.timer = TimerProbe(native, None, [0x134d80], [])
            if self.bridge["bound"]:
                from native_machine import resolved_effects
                self.effect_hook = resolved_effects(native)
                put = native.movement.put
                put(0x13f318, "II", 7, 7)
                put(graph+0x628, "II", 7, 7)
                put(0x13f500+6*6+4, "B", 4)
                table = 0x13fa00
                put(table+16, "QIIiB", table+64, 1, 1, -1, 0)
                put(table+80, "iiiibBBBB", 0x51, 0, 0, 6, -1, 0, 11, 4, 0)
                for node in (0x13bd00, 0x13be00):
                    put(node+16, "Q", table)
        self.split = config.get("split")
        self.unwrap = "unwrap" in config
        self.directional = "directions" in config
        self.random_state = "seed" in config
        put = native.movement.put
        inputs = [blend] if config.get("selector") or self.split or "machineKey" in config else []
        if self.selector_owner:
            inputs = [0x13b800]
            if config.get("nestedSlots"):
                inputs.append(0x13ac20)
        if self.directional:
            inputs = [blend, 0x13ac20]
        if "hands" in config or config.get("syncSelectors"):
            inputs += [0x13ac20, 0x13ae00]
        if config.get("alias"):
            desc = blend+384+128
            put(blend+24, "QII", blend+768, 1, 1)
            put(blend+768, "Q", desc)
            inputs = [desc]
        for i, node in enumerate(inputs):
            # Inputs follow the six machine output words.
            slot = 6+i
            put(0x13f318, "II", slot+1, slot+1)
            put(graph+0x628, "II", slot+1, slot+1)
            put(0x13f500+6*slot+4, "B", 4)
            table = 0x13fa00+i*256
            put(node+16, "Q", table)
            put(table+16, "QIIiB", table+64, 1, 1, -1, 0)
            member, kind = (0x4d, 11) if self.split or self.directional or "machineKey" in config else (0x59, 3)
            if config.get("alias"):
                member, kind = 0x41, 11
            put(table+80, "iiiibBBBB", member, 0, 0, slot, -1, 0, kind, 4, 0)
            if "repeated" in config:
                # The first machine descriptor copies a REAL weight. The
                # other always keeps the same machine in the active set.
                put(0x13f318, "II", 8, 8)
                put(graph+0x628, "II", 8, 8)
                put(0x13f500+6*7+4, "B", 4)
                blend = 0x13b800
                desc = blend+384+128
                put(blend+24, "QII", blend+880, 1, 1)
                put(blend+880, "Q", desc)
                put(desc+16, "Q", table+256)
                put(table+272, "QIIiB", table+320, 1, 1, -1, 0)
                put(table+336, "iiiibBBBB", 0x41, 0, 0, 7, -1, 0, 11, 4, 0)
        unique = self.bridge or self.selector_owner or self.switch_clip or self.control_parents or "alias" in config or self.unwrap
        self.pose = (BridgePoseJob if unique else IndexedPoseJob)(native, graph, tracks)
        if self.wrapper_paths:
            self.generated = []
            at = native.base + 0xacf9ef
            self.generate_hook = native.u.hook_add(UC_HOOK_CODE, self.generate_record, begin=at, end=at)
        if self.split:
            blend = 0x13b800
        if self.transfer:
            for i, weight in enumerate(config["masks"][::-1]):
                mask = self.pose.job+768+128*i
                put(0x13ac20+384+128*i+56, "Q", mask)
                put(mask+48, "QIIf", mask+64, 1, 1, weight)
        for i, weight in enumerate([] if "switch" in config else config["masks"]):
            mask = self.pose.job+512+128*i
            put(blend+384+128*i+56, "Q", mask)
            put(mask+48, "QIIf", mask+64, 1, 1, weight)
        self.turns = []
        at = native.base+0xb29250
        self.turn_hook = native.u.hook_add(UC_HOOK_CODE, self.turn, begin=at, end=at)

    def begin(self, *inputs):
        if self.clones:
            self.clones.begin()
        if self.timer:
            self.timer.begin()
        super().begin()

    def turn(self, u, address, size, data):
        node = u.reg_read(x.UC_X86_REG_RCX)
        self.turns.append(struct.unpack("<f", u.mem_read(node+112, 4))[0])

    def generate_record(self, u, address, size, data):
        # ACF90B packs generator inputs in edge order. Read the pointers
        # before later jobs return the child's storage to the free list.
        node = u.reg_read(x.UC_X86_REG_RCX)
        output = u.reg_read(x.UC_X86_REG_R9)
        source = None
        if node in (0x134d00, 0x134e00):
            source, = struct.unpack("<Q", u.mem_read(u.reg_read(x.UC_X86_REG_R8), 8))
        self.generated.append((node, source, output))

    def snapshot(self):
        self.turns.clear()
        if self.wrapper_paths:
            self.generated.clear()
        before = len(self.writes)
        self.pose.generate()
        if self.control_parents or self.turns or self.direct_sibling or self.clip_sibling or self.common_pair or self.ladder_exit or self.selector_owner or self.switch_clip:
            # AF175D chooses a single delta parent even when two paths
            # consume the machine. Check the actual record, not just its dt.
            read = self.native.u.mem_read
            def ptr(at):
                return struct.unpack("<Q", read(at, 8))[0]
            start, count = struct.unpack("<QI", read(ptr(self.graph+0x98), 12))
            records = [start+i*0x90 for i in range(count)]
            nodes = [ptr(r+0x58) for r in records]
            if self.control_parents:
                paths = {}
                for n in nodes:
                    if n in self.control_parents:
                        target = ptr(n+0x258 if read(n+0x80, 1)[0] == 22 else n+0x458)
                        paths.setdefault(target, []).append(n)
                for n in self.control_parents:
                    for slot in (0x258, 0x458):
                        target = ptr(n+slot)
                        assert (target in nodes) == (target in paths)
                for shared, parents in paths.items():
                    assert nodes.count(shared) == 1
                    record = records[nodes.index(shared)]
                    refs, delta, event = struct.unpack("<i8xii", read(record+0x6c, 20))
                    assert refs == len(parents)
                    assert nodes[delta] == nodes[event] == parents[-1]
                    assert read(record+0x84, 1) == read(records[event]+0x84, 1)
            elif self.switch_clip:
                shared = ptr(COMMON+0x258)
                assert nodes.count(shared) == int(self.blend in nodes)
                if self.blend in nodes:
                    record = records[nodes.index(shared)]
                    refs, parent, muted = struct.unpack("<i8xi8xB", read(record+0x6c, 25))
                    assert refs == 2 and nodes[parent] == COMMON, (refs, hex(nodes[parent]))
                    assert muted == read(records[nodes.index(GRAND)]+0x84, 1)[0]
            elif self.selector_owner:
                assert nodes.count(0x13b800) == int(self.blend in nodes)
                if self.blend in nodes:
                    record = records[nodes.index(0x13b800)]
                    refs, parent, muted = struct.unpack("<i8xi8xB", read(record+0x6c, 25))
                    assert refs == 1 + (read(CHILD+0x80, 1)[0] == 22)
                    assert nodes[parent] == (CHILD if refs == 2 else self.blend), (refs, hex(nodes[parent]))
                    assert muted == read(records[nodes.index(CHILD)]+0x84, 1)[0]
            elif self.turn_slot is not None:
                target = (CHILD, GRAND)[self.turn_slot]
                record = records[nodes.index(target)]
                refs, parent = struct.unpack("<i8xi", read(record+0x6c, 16))
                assert refs == len(self.turns) == 1 and nodes[parent] == 0x13b800
            elif self.ladder_exit:
                # The effect first publishes its direct destination. A
                # synchronized path in its source then replaces only +78.
                shared = ptr(0x134d00+384+48)
                if 0x134d00 in nodes:
                    assert nodes.count(shared) == 1
                    record = records[nodes.index(shared)]
                    refs, parent, muted = struct.unpack("<i8xi8xB", read(record+0x6c, 25))
                    assert nodes[parent] == 0x134d00
                    exiting = struct.unpack("<i", read(SM+0x80, 4))[0] == 2
                    assert refs == (2 if exiting else 1)
                    if refs == 2:
                        assert nodes[0] == shared
                        assert muted == (read(0x13bd49, 1)[0] == 3)
            elif self.common_pair and GRAND in nodes:
                # Direct machine edges override independent effects as the
                # delta parent, regardless of descriptor order. The last
                # visit publishes suppression independently of that choice.
                parents = [CHILD, GRAND]
                inherited = read(records[nodes.index(GRAND)]+0x84, 1)[0]
                active = [struct.unpack("<i", read(p+0xb8, 4))[0] for p in parents]
                effects = [ptr(p+0x800) if a else None for p, a in zip(parents, active)]
                target = ptr(CHILD+0x258) if struct.unpack("<i", read(CHILD+0x80, 4))[0] == 22 else ptr(CHILD+0x458)
                for child in (COMMON, COMMON+4096):
                    dest = child == target
                    assert nodes.count(child) == int(dest or any(active))
                    if child not in nodes:
                        continue
                    record = records[nodes.index(child)]
                    refs, parent, muted = struct.unpack("<i8xi8xB", read(record+0x6c, 25))
                    assert refs == (2 if dest else sum(active))
                    owner = next((p for p, a in reversed(list(zip(parents, active))) if dest and not a),
                                 next((e for e in effects if e), None))
                    assert nodes[parent] == owner
                    last = effects[1] if dest else effects[1] or effects[0]
                    assert muted == bool(inherited or last and read(last+0x49, 1)[0] == (3 if dest else 2))
            elif self.turns or GRAND in nodes:
                target = ptr(GRAND+0x258) if self.clip_sibling else self.shared
                upper, = (r for r in records if ptr(r+0x58) == target)
                refs, parent = struct.unpack("<i8xi", read(upper+0x6c, 16))
                assert 0 <= parent < count
                exited = (self.direct_sibling or self.clip_sibling) and struct.unpack("<i", read(GRAND+0x80, 4))[0] == 32
                if self.clip_sibling == "handoff":
                    assert refs == 1 + (0x13b800 in nodes)
                    assert read(upper+0x84, 1) == read(records[nodes.index(GRAND)]+0x84, 1)
                else:
                    assert refs == (1 if exited else 2)
                if self.clip_sibling:
                    expected = (CHILD if self.clip_sibling == "direct" else 0x13b800) if exited else GRAND
                else:
                    owner = GRAND if self.direct_sibling else 0x13b800
                    expected = self.blend if self.master == 0 or exited else owner
                assert nodes[parent] == expected, (self.master, refs, hex(nodes[parent]), hex(expected))
        value, = struct.unpack("<f", self.native.u.mem_read(self.pose.output+176, 4))
        rotation = struct.unpack("<4f", self.native.u.mem_read(self.pose.output+96, 16))
        result = [*super().snapshot(), value, rotation, self.turns.copy()]
        if self.bridge:
            read = self.native.u.mem_read
            array, = struct.unpack("<Q", read(self.graph+0x98, 8))
            start, count = struct.unpack("<QI", read(array, 12))
            nodes = [struct.unpack("<Q", read(start+144*i+0x58, 8))[0] for i in range(count)]
            shared = CHILD
            expected = read(SM+0x80, 1)[0] != 0
            if self.bridge.get("clip"):
                shared, = struct.unpack("<Q", read(0x138558+256, 8))
                assert nodes.count(CHILD) == int(self.blend in nodes)
            elif self.bridge.get("outer"):
                expected |= read(SM+0xb8, 1)[0] != 0
            assert nodes.count(shared) == int(expected)
            if shared in nodes:
                record = start+144*nodes.index(shared)
                refs, parent, muted = struct.unpack("<i8xi8xB", read(record+0x6c, 25))
                assert refs in (1, 2)
                if refs == 2 and self.bridge.get("clip"):
                    assert nodes[parent] == self.blend
                    assert muted == (read(0x13bd49, 1)[0] == (3 if read(SM+0x80, 1)[0] == 2 else 2))
                elif refs == 2:
                    assert nodes[parent] == (0x134d00 if self.timer else self.blend)
                    to_pair = not self.bridge.get("outer") and struct.unpack("<i", read(SM+0x80, 4))[0] == 2
                    assert muted == (read(0x13bd49, 1)[0] == (2 if self.timer or to_pair else 3))
                result.append([refs, nodes[parent], muted])
            else:
                result.append(None)
            result.append(self.timer.snapshot() if self.timer else None)
        if self.random_state:
            result.append(struct.unpack("<I", self.native.u.mem_read(0x131564, 4))[0])
        if self.latch:
            assert all(slot == 4 for slot, _ in self.writes[before:])
            result.append(len(self.writes)-before)
        if self.wrapper_paths:
            # Project actual AF10B0 records, excluding modifier jobs and
            # the machine's private subtree. Preserve publication order.
            read = self.native.u.mem_read
            array, = struct.unpack("<Q", read(self.graph+0x98, 8))
            start, count = struct.unpack("<QI", read(array, 12))
            nodes = [struct.unpack("<Q", read(start+144*i+0x58, 8))[0] for i in range(count)]
            assert [n for n, _, _ in self.generated] == [
                n for i, n in enumerate(nodes) if read(start+144*i+0x85, 1)[0]]
            outputs = {n: output for n, _, output in self.generated}
            assert len(outputs) == len(self.generated)
            assert all(source == outputs[CHILD] for _, source, _ in self.generated if source is not None)
            local = [i for i, n in enumerate(nodes) if n in (self.blend, CHILD, 0x134d00, 0x134e00)]
            assert nodes.count(CHILD) == int(self.blend in nodes)
            assert not local or nodes[local[-1]] == self.blend
            parents = []
            for i in local[:-1]:
                refs, delta, event, sync = struct.unpack("<i8xii6xB", read(start+144*i+0x6c, 27))
                parents.append([refs, local.index(delta), local.index(event), sync])
            if parents and parents[0][0] > 1:
                # ACF72A rules out in-place output for a multiply referenced child.
                assert all(outputs[nodes[i]] != outputs[CHILD] for i in local[1:-1])
            result.append(parents)
        if self.unwrap:
            read = self.native.u.mem_read
            array, = struct.unpack("<Q", read(self.graph+0x98, 8))
            start, count = struct.unpack("<QI", read(array, 12))
            nodes = [struct.unpack("<Q", read(start+144*i+0x58, 8))[0] for i in range(count)]
            assert nodes.count(self.blend) <= 1
            if self.blend in nodes:
                root = start+144*nodes.index(self.blend)
                paths, owner, event = struct.unpack("<i8xii", read(root+0x6c, 20))
                if paths == 2:
                    from native_machine import CLONES
                    assert nodes[owner] == 0x134d00 and nodes[event] in CLONES
                else:
                    assert paths == 1
        if self.transfer or self.split:
            read = self.native.u.mem_read
            array, = struct.unpack("<Q", read(self.graph+0x98, 8))
            start, count = struct.unpack("<QI", read(array, 12))
            nodes = [struct.unpack("<Q", read(start+144*i+0x58, 8))[0] for i in range(count)]
            assert nodes.count(CHILD) == int(self.blend in nodes or 0x13ac20 in nodes)
            if CHILD in nodes:
                record = start+144*nodes.index(CHILD)
                refs, parent, suppression = struct.unpack("<i8xi8xB", read(record+0x6c, 25))
                if self.split:
                    direct = self.native.call(0xb236f0, self.blend, 0) > 0
                    assert refs == direct + (0x13b800 in nodes)
                    assert nodes[parent] == (self.blend if direct else 0x13b800)
                    if self.unwrap:
                        root = start+144*nodes.index(self.blend)
                        paths, owner, muted = struct.unpack("<i8xi8xB", read(root+0x6c, 25))
                        if paths == 2:
                            assert nodes[owner] == 0x134d00
                            assert muted == suppression
                else:
                    assert refs == int(self.blend in nodes) + int(0x13ac20 in nodes)
                if self.transfer and refs == 2:
                    assert nodes[parent] == (0x13ac20 if self.transfer == "direct" else 0x134d00)
                result.append([refs, nodes[parent], suppression])
            else:
                result.append(None)
        return result

    def close(self):
        self.pose.close()
        if self.wrapper_paths:
            self.native.u.hook_del(self.generate_hook)
        if self.timer:
            self.timer.close()
        if self.effect_hook:
            self.native.u.hook_del(self.effect_hook)
        self.native.u.hook_del(self.turn_hook)
        if self.clones:
            self.clones.close()
        super().close()


def machine(native, node, leaves, change, event, notify, fade):
    put, u = native.movement.put, native.u
    u.mem_write(node-16, bytes(0xa00 if node == GRAND else 4096))
    put(node, "Q", native.base + 0x19e37f0)
    put(node + 0x28, "B", 1)
    put(node + 0x48, "i", change)
    put(node + 0x68, "7i", 22, -1, -1, -1, -1, -1, -1)
    put(node + 0x85, "B", 3)
    put(node + 0xfc, "i", -1)
    put(node + 0x90, "QII", node + 0x110, 2, 2)
    put(node + 0xa8, "Q", node + 0x130)
    put(node + 0x130, "QII", node + 0x150, 2, 7)
    u.mem_write(node + 0x150, b"\xff"*128)
    for i in range(4):
        put(node + 0xb0 + i*16, "QII", node + 0x800 + i*128, 0, 3)
    for i, key in enumerate((22, 32)):
        state = node + 0x200 + i*0x200
        put(node + 0x110 + i*8, "Q", state)
        put(node + 0x150 + 16*(key >> 4), "QQ", key, i)
        put(state + 0x50, "QQ", state + 0x80, leaves[i])
        put(state + 0x68, "ifB", key, 1, True)
        put(state + 0x90, "QII", state + 0xa0, 1, 1)
        put(state + 0xd0, "iiiihh", event, 32 if not i else 22, -1, -1, 0, 0)
        if fade:
            put(state + 0xc0, "Q", 0x13bf00)
        for side in range(2):
            events = state + 0x100 + 64*side
            put(state + 0x40 + 8*side, "Q", events)
            put(events + 16, "QII", events + 32, 1, 1)
            put(events + 32, "i", notify + i + 2*side)


def install(native, graph, states, spec, tracks):
    put = native.movement.put
    put(SM + 0x7c, "i", -1)
    machine(native, CHILD, states[1:3], 98, 2, 60, spec["childFade"])
    if "repeatClip" in spec:
        put(CHILD+0x2d4, "i", 22)
        if spec["repeatClip"]:
            # Move the first state's transition array to the local wildcard
            # slot, with the flags used by the stock idle machines.
            put(CHILD+0x250, "Q", 0)
            put(CHILD+0xa0, "Q", CHILD+0x280)
            put(CHILD+0x2e2, "H", 0xb00)
    if "stateManager" in spec:
        from native_istate import Manager
        return Manager(native, graph, states, CHILD, spec["stateManager"])
    deep = "grand" in spec
    if deep:
        g = spec["grand"]
        if g.get("pairs"):
            machine(native, GRAND, [0x13c010+0x210, states[4]], 97, g["event"], 64, g["fade"])
            for blend in states[1:3]:
                put(blend+16, "Q", 0)
                put(blend+384+48, "Q", GRAND)
                put(blend+384+64, "ff", 1, 1)
        else:
            machine(native, GRAND, [states[1], states[4]], 97, g["event"], 64, g["fade"])
            put(CHILD + 0x258, "Q", GRAND)
        if g.get("reverse"):
            # Keep state IDs and edges fixed, exchange the array slots
            # and the values in both ID -> index tables.
            for node in (CHILD, GRAND):
                put(node+0x110, "QQ", node+0x400, node+0x200)
                put(node+0x160, "4Q", 22, 1, 32, 0)
        if g["guard"] >= 0:
            put(CHILD + 0x2d8, "i6xH", g["guard"], 0x1000)
        if g["target"] >= 0:
            put(CHILD + 0x4dc, "i2xH", g["target"], 0x2000)
    modifier, child, destination = None, CHILD, states[3]
    clones = None
    sibling = spec.get("sibling")
    overlay = spec.get("sharedOverlay")
    extra_arm = overlay and overlay["machine"]
    parallel = "parallel" in spec
    mixed = spec.get("parallel", {}).get("mixed", False)
    directions = []
    if sibling:
        machine(native, GRAND, states[3:5], 97, sibling["event"], 64, sibling["fade"])
        destination = GRAND
        if "assignments" in sibling:
            from native_evaluate import SiblingAssignments
            modifier = SiblingAssignments(native, graph, states, [CHILD, GRAND], sibling["assignments"])
        if overlay:
            modifier = SharedOverlayJob(native, graph, tracks, [states[1], states[3]], overlay)
            put(0x138558+384, "Q", 0x13c010+3*0x210)
            if extra_arm:
                slot = states[2*extra_arm-1]+384+0x30
                base, = struct.unpack("<Q", native.u.mem_read(slot, 8))
                machine(native, COMMON, [base, states[4]], 96, 18, 80, False)
                put(slot, "Q", COMMON)
        if "arm" in spec:
            destination = states[3]
            descriptor, = struct.unpack("<Q", native.u.mem_read(destination+256, 8))
            clip, = struct.unpack("<Q", native.u.mem_read(descriptor+0x30, 8))
            put(GRAND+0x258, "Q", clip)
            put(descriptor+0x30, "Q", GRAND)
            put(0x138558 + 384, "Q", clip)  # state 3 is outside the tested route
    if "arm" in spec:
        # State 1 owns a blender. Replace the first descriptor's clip with
        # the machine and give that original clip to its first state.
        child = states[1]
        clip = child
        selector = spec.get("parallel", {}).get("selector")
        if selector:
            count, = struct.unpack("<I", native.u.mem_read(child+80, 4))
            slots = struct.unpack(f"<{count}Q", native.u.mem_read(child+256, 8*count))
            clip = next(x for x in slots if x != states[3])
        else:
            for _ in range(spec.get("depth", 1)):
                descriptor, = struct.unpack("<Q", native.u.mem_read(clip+256, 8))
                clip, = struct.unpack("<Q", native.u.mem_read(descriptor+0x30, 8))
        put(CHILD+0x258, "Q", clip)
        arm = CHILD
        if spec["wrapper"] and "sharedDrives" not in spec["wrapper"]:
            from native_modifiers import wrap
            (arm,), modifier = wrap(native, graph, [arm], spec["wrapper"], CHILD+0xa00)
        if not selector:
            put(descriptor+0x30, "Q", arm)
        if parallel:
            config = spec["parallel"]
            if "innerWeight" in config:
                from native_tree import blender_node
                inner = 0x13b800
                native.u.mem_write(inner, bytes(704))
                blender_node(native, inner, [CHILD, states[4]], 0, [1, 0])
                put(inner+384+64, "f", 1)
                put(inner+512+64, "f", config["innerWeight"])
                put(descriptor+48, "Q", inner)
            if not mixed and "directions" not in config:
                machine(native, GRAND, states[3:5], 97, config["event"], 64, config["fade"])
            put(child+16, "Q", 0)
            other = states[3] if mixed else GRAND
            if "hands" in config:
                from native_tree import selector_node
                from native_switch import install as switch_node
                outer, inner = 0x13ac20, 0x13ae00
                native.u.mem_write(outer, bytes(896))
                selector_node(native, outer, [states[3], inner, inner])
                selector_node(native, inner, [states[4], states[3]])
                other = outer
                if config["hands"] == "dual":
                    switch = 0x13b800
                    native.u.mem_write(switch, bytes(512))
                    switch_node(native, switch, [states[3], inner], [[.25]])
                    put(switch+0x28, "Q", 1)
                    put(switch+0x30, "Q", 1)
                    put(outer+264, "Q", switch)
                if config["hands"] in ("shared", "dual"):
                    put(CHILD+0x258, "Q", outer)
                elif config["hands"] == "sharedBase":
                    put(CHILD+0x258, "Q", states[4])
                if config["hands"] in ("masked", "sharedBase"):
                    other = 0x13b800
                    native.u.mem_write(other, bytes(512))
                    switch_node(native, other, [states[4], outer], [[.25]])
                    put(other+0x28, "Q", 1)
                    put(other+0x30, "Q", 1)
            if selector:
                if "ladders" in config:
                    from native_tree import blender_node
                    other, first, second = 0x13b800, 0x13ac20, 0x134d00
                    for addr in (other, first, second):
                        native.u.mem_write(addr, bytes(704))
                    multi = config.get("ladderExit") == "mixed"
                    for addr, clips in ((first, [states[3]] if multi else states[3:5]),
                                        (second, [states[5], states[4]] if multi else [states[5]])):
                        blender_node(native, addr, clips, 17, [1]*len(clips))
                        if len(clips) > 1:
                            put(addr+0x4c, "f", config["ladders"])
                    blender_node(native, other, [first, second], 0, [1, 0])
                    put(other+384+64, "f", 1)
                if "overlay" in config:
                    from native_switch import install as switch_node
                    other = 0x13b800
                    native.u.mem_write(other, bytes(512))
                    switch_node(native, other, [CHILD, states[3]], [[config["overlay"]]])
                    put(other+0x28, "B", 1)  # fixed mask, initialized empty binding cache
                    put(other+0x30, "Q", 1)
                arm = CHILD
                if "repeated" in config:
                    from native_tree import blender_node
                    arm = 0x13b800
                    native.u.mem_write(arm, bytes(960))
                    base = states[3] if config["repeated"] else states[4]
                    if config["pair"]:
                        first = 0x13ac20
                        native.u.mem_write(first, bytes(704))
                        blender_node(native, first, [base, states[4] if base == states[3] else states[3]], 0, [1, 0])
                        put(first+384+64, "f", 1)
                        base = first
                    blender_node(native, arm, [base, CHILD, CHILD], 0, [1, 0, 0])
                    for j in range(3):
                        put(arm+384+128*j+64, "f", 1)
                if "choices" in config:
                    from native_tree import selector_node
                    if config["choices"] == "masked":
                        from native_switch import install as switch_node
                        other = 0x13b800
                        native.u.mem_write(other, bytes(512))
                        switch_node(native, other, [GRAND, states[5]], [[.25]])
                        put(other+0x28, "Q", 1)
                        put(other+0x30, "Q", 1)
                    alternative = states[5] if config["choices"] == "mixed" else arm
                    if config["choices"] == "nested":
                        machine(native, COMMON, [states[5], states[0]], 96, 17, 68, False)
                        alternative = 0x13b800
                        native.u.mem_write(alternative, bytes(512))
                        selector_node(native, alternative, [COMMON, arm])
                    selector_node(native, child, [arm, other, other, alternative, arm])
                else:
                    put(child+256, f"{count}Q", *(arm if p == clip else other for p in slots))
            elif "switch" in config:
                from native_switch import install as switch_node
                native.u.mem_write(child+0x48, bytes(0x240))
                switch_node(native, child, [CHILD, other], [[config["switch"]]])
                put(child+0x30, "Q", 1)
            else:
                put(child+0x58, "h", config["master"])
                put(descriptor+64, "ff", 1, config.get("world", 0))
                if "contributor" in config:
                    generators = (other, CHILD) if config["clipFirst"] else (CHILD, other)
                    for j, generator in enumerate(generators):
                        weight = int(j == config["contributor"])
                        put(descriptor+128*j+48, "Q8xff", generator, weight, weight)
                elif "directions" in config:
                    # The final saved descriptor, not the greatest key, owns
                    # the nested state lookup. All directions share word 4.
                    directions = [GRAND, COMMON, COMMON+4096]
                    put(graph+0x78, "Q", graph+0x560)
                    put(graph+0x560, "II", config["seed"], config["seed"])
                    put(CHILD+0x86, "B", 2)
                    put(CHILD+0x46c, "f", config["probability"])
                    for j in range(2):
                        put(CHILD+0x250+j*0x200, "Q", 0)
                    put(descriptor+64, "ff", 0, 1)
                    put(0x13ac20+0x50, "ff", 0, 1)
                    for j, node in enumerate(directions):
                        machine(native, node, [states[3+j]]*2, 97-j, 16, 64+j*4, False)
                        put(node+0x98, "I", 1)
                        put(node+0x138, "I", 1)
                        native.u.mem_write(node+0x170, b"\xff"*16)
                        put(node+0x250, "Q", 0)
                        put(node+16, "Q", 0x13f900)
                        put(0x13ac20+384+128*j+48, "Q8xff", node, config["directions"][j], 1)
                elif "machineKey" in config:
                    put(child+0x50, "ff", 0, 1)
                    if config.get("sharedControl"):
                        put(GRAND+0x258, "Q", clip)
                    if "seed" in config:
                        put(graph+0x78, "Q", graph+0x560)
                        put(graph+0x560, "II", config["seed"], config["seed"])
                        for node in (CHILD, GRAND):
                            # Match the saved +80 of all 3,643 installed
                            # machines, not machine()'s synthetic -1.
                            put(node+0x80, "i", 0)
                            put(node+0x86, "B", 2)
                            put(node+0x46c, "f", config["probability"])
                    for j, generator in enumerate((CHILD, other)):
                        slot = j ^ config["machineKey"]
                        put(descriptor+128*slot+48, "Q8xff", generator, slot*.5, 1)
                elif config.get("split"):
                    from native_tree import blender_node
                    pair = 0x13b800
                    native.u.mem_write(pair, bytes(704))
                    blender_node(native, pair, [CHILD, states[3]], 0, [1, 1])
                    put(pair+384+64, "f", 1)
                    put(descriptor+64, "ff", 0, 1)
                    put(descriptor+128+48, "Q", pair)
                elif config.get("selectorOwner"):
                    from native_tree import selector_node
                    owner = 0x13b800
                    native.u.mem_write(owner, bytes(512))
                    slots = [clip, states[3], states[3], states[4]]
                    if config.get("machineSlots"):
                        machine(native, GRAND, [clip, states[4]], 97, 16, 64, False)
                        machine(native, COMMON, [states[4], clip], 96, 17, 68, False)
                        # The serialized +80 is zero in all 3,643 machines.
                        # Do not let the generic fixture's -1 sentinel act
                        # as a special "missing child" result in AF58AC.
                        put(GRAND+0x80, "i", 0)
                        if "slotGuard" in config:
                            put(CHILD+0x2d8, "i6xH", config["slotGuard"], 0x1000)
                        slots[0], slots[3] = GRAND, COMMON
                        if config.get("nestedSlots"):
                            inner = 0x13ac20
                            native.u.mem_write(inner, bytes(384))
                            selector_node(native, inner, [GRAND, states[3], COMMON])
                            slots[0] = inner
                            if config["nestedSlots"] == "repeat":
                                slots[3] = inner
                    selector_node(native, owner, slots)
                    put(descriptor+48, "Q", owner)
                    put(descriptor+128+48, "Q", CHILD)
                    put(CHILD+0x258, "Q", owner)
                elif "triple" in config:
                    machine(native, COMMON, [states[5]]*2, 96, 17, 68, False)
                    for j, node in enumerate((CHILD, GRAND, COMMON)):
                        put(descriptor+128*j+48, "Q8xff", node, config["triple"][j], 1)
                        if "controlSlots" in config:
                            for k, index in enumerate(config["controlSlots"][j]):
                                put(node+0x258+512*k, "Q", clip if index == 1 else states[index])
                elif not mixed and "machineKey" not in config:
                    put(descriptor+128+48, "Q", GRAND)
                elif "latch" in config:
                    from native_modifiers import arm_latches, Probe as Outputs
                    # The absent sibling leaves BOOL word 4 free. Capture
                    # its writes alongside the parent and child machine words.
                    paths = config.get("paths")
                    wrapped = [CHILD] * (2 if paths == "both" else 1)
                    arm_latches(native, graph, wrapped, 4)
                    latch = wrapped[0]+128
                    put(latch+81, "B", config["latch"])
                    put(latch+48, "Q", config["userData"])
                    targets = {latch: "ready"}
                    put(descriptor+48, "Q", wrapped[0])
                    if paths:
                        if paths == "both":
                            targets[wrapped[1]+128] = "second"
                            put(wrapped[1]+128+48, "Q", config["userData"])
                            put(wrapped[1]+128+81, "B", not config["latch"])
                        endpoints = (wrapped[0], wrapped[1] if paths == "both" else CHILD)
                        if paths == "bareFirst":
                            endpoints = endpoints[::-1]
                        for k, endpoint in enumerate(endpoints):
                            put(descriptor+128*k+48, "Q", endpoint)
                    elif config.get("alias") == "nested":
                        from native_tree import blender_node
                        inner = 0x13b800
                        native.u.mem_write(inner, bytes(704))
                        blender_node(native, inner, [states[3], wrapped[0]], config.get("innerFlags", 0), [1, 0])
                        put(inner+384+64, "f", 1)
                        put(descriptor+128+48, "Q", inner)
                        wrapped.append(inner)
                    elif config.get("alias"):
                        put(descriptor+128+48, "Q", wrapped[0])
                    if config["clone"]:
                        clones = Outputs(native, None, [], [])
                        clones.clone_nodes(graph, {SM, CHILD, *states, clip, *wrapped}, targets, 2)
            if config.get("common"):
                machine(native, COMMON, [clip, states[2]], 96, 17, 68, config["fade"])
                for parent in (CHILD, GRAND):
                    put(parent+0x258, "Q", COMMON)
                    if config["common"] == "pair":
                        put(parent+0x458, "Q", COMMON+4096)
                        for k in range(2):
                            put(parent+0x2d0+512*k, "i", 16+k)
                            if config["fade"]:
                                put(parent+0x2c0+512*k, "Q", 0x13be00 if parent == CHILD else 0x13bf00)
                    elif not config.get("branchExit"):
                        put(parent+0x250, "Q", 0)
                if config["common"] == "pair":
                    machine(native, COMMON+4096, states[3:5], 95, 18, 72, False)
                    put(0x13be50, "f", config["first"])
                    put(0x13bf50, "f", config["second"])
            separate_exit = "ladders" in config and not config.get("ladderExit")
            destination = states[0] if directions or separate_exit or "choices" in config or "triple" in config else states[5]
            if "unwrap" in config:
                # The transition bypasses a latch, retaining its exact child
                # tree. The blend itself still owns the input binding.
                from native_modifiers import arm_latches
                wrapped = [child]
                arm_latches(native, graph, wrapped, 4)
                put(wrapped[0]+128+48, "Q", config.get("userData", 2))
                put(0x138558+128, "Q", wrapped[0])
                destination = child
                put(0x13bd00+0x48, "B", 1)
                if config["unwrap"] is None:
                    put(0x139a20+32, "Q", 0)
                else:
                    put(0x13bd00+0x50, "f", config["unwrap"])
            if config.get("transfer"):
                put(destination+16, "Q", 0)
                put(destination+384+64, "ff", 1, 1)
                put(destination+384+48, "Q", CHILD if config["transfer"] in ("out", "direct") else wrapped[0])
                if config["transfer"] in ("in", "direct"):
                    put(descriptor+48, "Q", CHILD)
                if config["transfer"] == "both":
                    second = 0x134e00
                    native.u.mem_write(second, bytes(native.u.mem_read(wrapped[0], 128)))
                    put(destination+384+48, "Q", second)
            if config.get("syncSelectors"):
                from native_tree import selector_node
                for machine_node, selector, first, second in (
                        (CHILD, 0x13ac20, clip, states[2]), (GRAND, 0x13ae00, states[3], states[4])):
                    native.u.mem_write(selector, bytes(384))
                    selector_node(native, selector, [first, second])
                    put(machine_node+0x258, "Q", selector)
            elif config.get("directDefault"):
                put(CHILD+0x258, "Q", GRAND)
            elif config.get("borrowGroup"):
                if config.get("timedGroup"):
                    wrapper = inner+768
                    timer = wrapper+128
                    native.u.mem_write(wrapper, bytes(256))
                    put(wrapper, "Q", native.base+0x19de798)
                    put(wrapper+40, "B", 1)
                    put(wrapper+72, "QQ", timer, inner)
                    put(timer, "Q", native.base+0x19e1ef0)
                    put(timer+40, "B", 1)
                    put(timer+72, "B", 1)
                    put(timer+80, "f4xi", .125, 71)
                    put(descriptor+48, "Q", wrapper)
                    inner = wrapper
                put(GRAND+0x258, "Q", inner)
            elif config.get("directSibling"):
                put(GRAND+0x258, "Q", CHILD)
            elif config.get("clipSibling"):
                put(GRAND+0x258, "Q", clip)
                if config["clipSibling"] in ("selector", "handoff"):
                    from native_tree import selector_node
                    selector = 0x13b800
                    native.u.mem_write(selector, bytes(512))
                    selector_node(native, selector, [clip, states[3]])
                    put(CHILD+0x258, "Q", selector)
                    if config["clipSibling"] == "handoff":
                        native.u.mem_write(selector+512, bytes(512))
                        selector_node(native, selector+512, [states[2], states[3 if config["dormant"] else 5]])
                        put(CHILD+0x458, "Q", selector+512)
                        put(0x13bf50, "f", config["duration"])
            elif config.get("shared") or "turnSlot" in config:
                wrap = 0x13b800
                if "turnSlot" in config:
                    slot = config["turnSlot"]
                    target = (CHILD, GRAND)[slot]
                    put(child+(0x50 if slot == 0 else 256+48), "Q", wrap)
                else:
                    # Either arm can reach the other through a turn modifier.
                    owner, target = (CHILD, GRAND) if config.get("defaultTurn") else (GRAND, CHILD)
                    put(owner+0x258, "Q", wrap)
                put(wrap, "Q", native.base+0x19de798)
                put(wrap+40, "B", 1)
                put(wrap+72, "QQ", wrap+128, target)
                put(wrap+128, "Q", native.base+0x19e1aa8)
                put(wrap+168, "B", 1)
                put(wrap+200, "B", 1)
                put(wrap+208, "8f", 90, 1, 0, 0, 0, 0, 1, 0)
    if switch_clip := spec.get("parallel", {}).get("switchClip"):
        from native_tree import selector_node
        top, bottom = COMMON+8192, COMMON+8704
        native.u.mem_write(top, bytes(1024))
        machine(native, COMMON, [clip, states[2]], 96, 17, 68, False)
        selector_node(native, bottom, [clip, states[3], clip])
        machine(native, COMMON+4096, [bottom, states[4]], 95, 18, 72, False)
        selector_node(native, top, [COMMON+4096, states[3], COMMON+4096])
        put(CHILD+0x258, "Q", COMMON)
        put(GRAND+0x258, "Q", top if switch_clip == "selector" else COMMON+4096)
    if spec["wrapper"] and "sharedDrives" in spec["wrapper"]:
        from native_shared_drives import DriveProbe
        if "arm" in spec:
            slot = descriptor+128+0x30
            other, = struct.unpack("<Q", native.u.mem_read(slot, 8))
            extra = list(states)
            if "differenceSlot" in spec["wrapper"]:
                put(other+0x5c, "B", 1)
                extra.append(other)
                slots = struct.unpack("<2Q", native.u.mem_read(other+256, 16))
                index = spec["wrapper"]["differenceSlot"]
                extra.append(struct.unpack("<Q", native.u.mem_read(slots[1-index]+0x30, 8))[0])
                slot = slots[index]+0x30
                other, = struct.unpack("<Q", native.u.mem_read(slot, 8))
            modifier = DriveProbe(native, graph, [CHILD, clip, states[2], other], spec["wrapper"], extra=extra)
            arm, first, second, sibling_arm = modifier.wrappers
            put(descriptor+0x30, "Q", arm)
            put(slot, "Q", sibling_arm)
        else:
            modifier = DriveProbe(native, graph, [CHILD, *states[1:]], spec["wrapper"], extra=states[:1])
            child, first, second, destination = modifier.wrappers
        put(CHILD+0x258, "Q", first)
        put(CHILD+0x458, "Q", second)
    if "link" in spec and "arm" in spec:
        ref = reference(native, graph, CHILD, spec["link"], spec["rates"])
        put(descriptor+0x30, "Q", ref)
        if spec["fixed"]:
            put(child+16, "Q", 0)
            put(descriptor+64, "ff", 1, 1)
            put(descriptor+128+68, "f", 0)
    elif "link" in spec:
        child = reference(native, graph, child, spec["link"], spec.get("rates"))
    if spec["wrapper"] and "arm" not in spec and "sharedDrives" not in spec["wrapper"]:
        from native_modifiers import wrap
        (child,), modifier = wrap(native, graph, [child], spec["wrapper"], CHILD+0xa00)
    if spec["timers"]:
        from native_modifiers import wrap
        # A parent latch can own movement with two unbound child timers.
        # With unwrapped parent, observe the child's own bindings and gates.
        nodes, timers = wrap(native, graph, states[1:3], spec["timers"], 0x135600)
        if modifier:
            assert not timers.words and not timers.gates
            timers.close()
            modifier.timers = timers.timers
        else:
            modifier = timers
        for i, node in enumerate(nodes):
            put(CHILD + 0x258 + i*0x200, "Q", node)
    if "unwrap" not in spec.get("parallel", {}):
        put(0x138558 + 128, "Q", child)
    put(0x138558 + 256, "Q", destination)
    for i, (event, target, source, dest) in enumerate((
            (1, 1, -1, spec["target"]), (spec["event"], 2, spec["guard"], sibling["target"] if sibling else -1),
            (3, 0, sibling["guard"] if sibling else -1, -1))):
        edge = 0x139000 + (i+1)*0x500 + 32
        flags = (0x1000 if source >= 0 else 0) | (0x2000 if dest >= 0 else 0)
        put(edge + 48, "iiiihh", event, target, source, dest, 0, flags)
        if not spec["seconds"]:
            put(edge + 32, "Q", 0)
    put(0x139a18, "I", 1)
    if bridge := spec.get("parallel", {}).get("bridge"):
        direct = CHILD
        if bridge["timer"]:
            direct = 0x134d00
            timer = direct+128
            native.u.mem_write(direct, bytes(256))
            put(direct, "Q", native.base+0x19de798)
            put(direct+40, "B", 1)
            put(direct+72, "QQ", timer, CHILD)
            put(timer, "Q", native.base+0x19e1ef0)
            put(timer+40, "B", 1)
            put(timer+72, "B", 1)
            put(timer+80, "f4xi", bridge["alarm"], bridge["signal"])
        put(0x138558+128, "Q", direct)
        put(0x138558+256, "Q", child)
        put(0x139f20+52, "i", 1)
        if mixed:
            put(descriptor+128+68, "f", 0)
            put(0x13bd00+72, "B", bridge["reentry"])
            put(0x13bd00+80, "f", bridge["duration"])
        if bridge["reverse"]:
            put(descriptor+48, "Q", states[3] if mixed else GRAND)
            put(descriptor+128+48, "Q", CHILD)
        if bridge.get("outer"):
            machine(native, GRAND, [child, states[4]], 97, 16, 64, False)
            if bridge.get("deep"):
                machine(native, COMMON, [clip, states[5]], 96, 17, 68, False)
                put(CHILD+0x258, "Q", COMMON)
            put(0x138558+128, "Q", GRAND)
            put(0x138558+256, "Q", CHILD)
            put(0x139f20+52, "i", 0)
            if bridge.get("clip"):
                put(0x138558+256, "Q", states[3])
                put(0x139f20+52, "i", 1)
                put(descriptor+68, "f", int(bridge["reverse"]))
                put(descriptor+128+68, "f", int(not bridge["reverse"]))
                if bridge["extra"]:
                    machine(native, COMMON, [states[4], states[5]], 96, 17, 68, False)
                    put(descriptor+128+48, "Q8xff", COMMON, 1, 0)
                    put(descriptor+256+48, "Q8xff", states[3], 1, 1)
    if "deferState" in spec:
        # Delay the state ID, not the activation of the target generator.
        for at in ([0x139520, 0x139a20] if spec["deferState"] == "root" else
                   [CHILD+0x2a0, CHILD+0x4a0]):
            flags, = struct.unpack("<H", native.u.mem_read(at+66, 2))
            put(at+66, "H", flags | 0x110)
    if "self" in spec:
        target = spec["self"]
        put(0x139a20+52, "iiihH", 1, -1, target, 0, 0x2100 if target >= 0 else 0x100)
        if spec["missing"]:
            put(CHILD+0x250, "Q", 0)
        if "later" in spec:
            put(0x139a18, "II", 2, 2)
            put(0x13be00+0x48, "B", 3)
            at = 0x139a20 + 72
            native.u.mem_write(at, bytes(72))
            put(at+32, "Q8x4ihH", 0x13be00, 7, 1, -1, spec["later"], 0,
                0x2100 if spec["later"] >= 0 else 0x100)
    if "wild" in spec:
        wild = spec["wild"]
        owner = GRAND if "interrupt" in wild or deep and "nestedTarget" not in wild else CHILD
        owners = (SM, CHILD, GRAND) if "other" in wild else (SM, owner)
        for j, node in enumerate(owners):
            table = 0x139000 + 0x100*j
            entries = [wild["other"]] if j == 2 else wild["edges"] if j else [(47, 2, 0, 0x500)]
            put(node+160, "Q", table)
            put(table+16, "QII", table+32, len(entries), len(entries))
            for k, (event, target, priority, flags) in enumerate(entries):
                at = table+32+72*k
                native.u.mem_write(at, bytes(72))
                put(at+48, "4i2h", event, target, -1, wild["nestedTarget"] if flags & 0x2000 else -1, priority, flags)
                if flags & 2:
                    put(at+16, "ii", *wild["initiate"])
                if j and "guards" in wild:
                    put(at+40, "Q", native.conditions[wild["guards"][1 if j == 2 else k]])
                if j and wild["otherFade" if j == 2 else "fade"]:
                    put(at+32, "Q", 0x13bf00)
        put(0x139520+64, "h", wild["parent"])
        if "interrupt" in wild:
            put(0x139520+66, "H", wild["interrupt"])
            put(0x139a20+64, "h", wild["overridePriority"])
        if "overrides" in wild:
            for i, (priority, flags, condition, _) in enumerate(wild["overrides"]):
                at = 0x139020 if i else 0x139520
                # The local edge fades, the parent's wildcard cuts. Both
                # use unrelated event IDs and point to the same parent state.
                put(at, "ii", 44, 45)
                put(at+40, "Q4i2h", native.conditions[condition], 47 if i else 1, 1, 22, -1, priority, flags)
        if "guards" in wild:
            put(graph+0x620, "QII", graph+0x580, 1, 1)
            put(graph+0x584, "B", 3)
            put(graph+0x410, "Qii", graph+0x500, 1, 1)
    two = parallel and (not mixed or bool(bridge and bridge.get("outer")))
    common = spec.get("parallel", {}).get("common", False)
    if switch_clip:
        common = "switchClip"
    if spec.get("parallel", {}).get("machineSlots"):
        common, two = "machineSelector", True
    third = "latches" in spec.get("wild", {})
    if third:
        from native_modifiers import arm_latches, Probe as Outputs
        # Enter the source through a normal cut so all three sibling
        # machines are activated by Skyrim's own membership rebuild.
        machine(native, COMMON, [states[5], states[0]], 96, 17, 80, False)
        put(0x139520+32, "Q", 0)
        put(0x139520+48, "ii", 1, 3)
        wrappers = [CHILD, GRAND, COMMON]
        word = arm_latches(native, graph, wrappers, 4)
        put(word, "I", 0)
        for i, index in enumerate(wild["latches"]):
            put(wrappers[i]+72, "Q", wrappers[index]+128)
            put(0x138558+128*(i+1), "Q", wrappers[i])
        modifier = Outputs(native, word, [], [], output_only=True)
        if wild["clone"]:
            targets = {wrappers[k]+128: str(k) for k in wild["latches"]}
            modifier.clone_nodes(graph, {SM, CHILD, GRAND, COMMON, *states, *wrappers}, targets, 2)
    if "machineWrapper" in spec:
        modifier = MachineWrapperJob(native, graph, states, spec, tracks)
    triple = "triple" in spec.get("parallel", {})
    rewrap = "machineWrapper" in spec
    if "reparent" in spec:
        modifier = ReparentJob(native, graph, states, spec, tracks)
        common, extra_arm = "reparentEntry" if deep else "reparent", 1
        if "tree" in spec["reparent"]:
            common = "reparentDag" if modifier.inner else "reparentTree"
        if spec["reparent"].get("arm", {}).get("deep"):
            common = "reparentArm"
        if modifier.direct_arm:
            common = "directArm"
    build_table(native, graph, deep, bool(sibling), "wild" in spec, two, common,
                deep and spec["grand"].get("reverse", False) or two and spec.get("parallel", {}).get("machineKey") == 1,
                third, extra_arm,
                bridge or spec.get("parallel", {}).get("transfer") or "unwrap" in spec.get("parallel", {}) or rewrap and not deep,
                deep and (rewrap or spec["grand"].get("pairs", False)), directions, spec.get("parallel", {}).get("choices"), triple)
    if parallel:
        modifier = ParallelJob(native, graph, spec["machineWords"], child, spec["parallel"], tracks, clones)
    elif "machineWords" in spec and not rewrap and "reparent" not in spec:
        modifier = MachineWords(native, graph, spec["machineWords"])
    elif "payloads" in spec:
        from native_machine import NotificationProbe
        assert modifier is None
        modifier = NotificationProbe(native, spec["payloads"])
        modifier.install(CHILD)
    probe = Probe(native, modifier, deep or bool(sibling) or two)
    probe.visit_order = two and "machineKey" in spec.get("parallel", {})
    if probe.visit_order and "seed" in spec["parallel"]:
        target = (GRAND, CHILD)[spec["parallel"]["machineKey"]]
        def guarded_arm(u, address, size, data):
            assert u.reg_read(x.UC_X86_REG_RAX) == target
        at = native.base+0xaf58a6
        probe.hooks.append(native.u.hook_add(UC_HOOK_CODE, guarded_arm, begin=at, end=at))
    if "slotGuard" in spec.get("parallel", {}):
        def guarded_child(u, address, size, data):
            assert u.reg_read(x.UC_X86_REG_RAX) == GRAND
        at = native.base+0xaf58a6
        probe.hooks.append(native.u.hook_add(UC_HOOK_CODE, guarded_child, begin=at, end=at))
    if triple or spec.get("parallel", {}).get("choices") == "nested" or bridge and (bridge.get("deep") or bridge.get("extra")):
        probe.nodes.append(COMMON)
    if "deferState" in spec:
        probe.deferred = (SM, CHILD) if spec["deferState"] == "root" else (CHILD, GRAND)
    if directions:
        probe.nodes.extend(directions[1:])
    probe.competing = "other" in spec.get("wild", {})
    probe.track_pending = "initiate" in spec.get("wild", {})
    if "guards" in spec.get("wild", {}):
        probe.guard_word = graph+0x500
        def decision(u, address, size, data):
            owner, = struct.unpack("<Q", u.mem_read(0x135108, 8))
            assert owner == (0x941010 if "link" in spec else graph)
            probe.decisions.append(bool(u.reg_read(x.UC_X86_REG_AL)))
        at = native.base+0xacffb3
        probe.hooks.append(native.u.hook_add(UC_HOOK_CODE, decision, begin=at, end=at))
    if common or third or extra_arm:
        probe.nodes.append(COMMON)
    if common in ("pair", "reparentEntry", "reparentTree", "reparentDag", "reparentArm", "switchClip"):
        probe.nodes.append(COMMON+4096)
    if common == "reparentDag":
        probe.nodes.append(COMMON+12288)
    probe.linked = "link" in spec
    return probe


def id_table(native, table, names):
    u, put = native.u, native.movement.put
    assert len(set(names)) == len(names) <= 384
    mask = 255 if len(names) < 192 else 511
    entries = table + (1024 if mask == 255 else 2048)
    put(table+16, "QIIQII", table+256, len(names), len(names), entries, len(names), mask)
    u.mem_write(entries, b"\xff"*(16*(mask+1)))
    used = set()
    for i, key in enumerate(names):
        put(table+256+4*i, "i", key)
        j = (((key+1) >> 4)*0x9e3779b1) & mask
        while j in used:
            j = (j+1) & mask
        used.add(j)
        put(entries+16*j, "QQ", key+1, i)


def reference(native, graph, child, ids, rates):
    """AE7110 -> ACC490. Supply the two already-linked event tables."""
    u, put = native.u, native.movement.put
    ref, sub = 0x940010, 0x941010
    u.mem_write(0x940000, bytes(0x8000))
    put(ref, "Q", native.base+0x19ddfc0)
    put(ref+40, "B", 1)
    put(ref+80, "Q", sub)
    put(sub, "Q", native.base+0x19c09f0)
    put(sub+40, "B", 1)
    put(sub+128, "QQ", child, graph+0x600)
    u.mem_write(sub+0xd8, bytes(u.mem_read(graph+0xd8, 8)))
    for owner, table, names in ((graph, 0x943000, range(100)), (sub, 0x945000, ids)):
        put(owner+0xb8, "Q", table)
        id_table(native, table, names)
    if rates:
        # B1ECD2: owning file -> shared symbol -> character word.
        symbols = [27, 4, 17, 3, 53, 65, 72, 81][:len(rates)]
        put(graph+0xc8, "Q", 0x947000)
        put(sub+0xc8, "Q", 0x949000)
        id_table(native, 0x947000, symbols)
        id_table(native, 0x949000, [symbols[j] for j in rates])
    return ref


def scenario(native, target=32, guard=22, event=2, seconds=0, mode=1, dt=.1, sequence=None,
             child_fade=False, cues=None, wrapper=None, timers=None, markers=0, outer_sync=False, inner_sync=False,
             grand=None, sibling=None, fraction=0, link=None, rates=None, machine_words=None, wild=None, payloads=None,
             horizons=False):
    spec = dict(target=target, guard=guard, event=event, seconds=seconds, childFade=child_fade,
                wrapper=wrapper, timers=timers)
    sequence = sequence or [[], [1], [2], [], [], [], [3], [], [], [], [1, 2], [], [], []]
    if link is not None:
        spec["link"] = link
    if payloads:
        spec["payloads"] = payloads
    if machine_words:
        spec["machineWords"] = machine_words
    if wild:
        spec["wild"] = wild
    shapes = [(d, r, [(0, .125), (1, d*.675)][:markers])
              for d, r in ((1, 1), (1.2, .75), (1.375, 1.3), (2, 1))]
    flags = [2*outer_sync, 2*outer_sync, 0, 2*inner_sync]
    starts = [0, .125, .2, .25]
    if grand or sibling:
        spec["grand" if grand else "sibling"] = grand or sibling
        shapes.append((1.7, .85, [(0, .125), (1, 1.15)][:markers]))
        starts.append(.3)
    if wild and "latches" in wild:
        shapes.append((1.5, 1.125, [(0, .125), (1, 1.125)][:markers]))
        starts.append(.25)
    frames = [(events, dt) for events in sequence]
    if wild and "guards" in wild:
        frames = [(events, dt, word) for (events, dt), word in zip(frames, wild["words"], strict=True)]
    direct = None
    if wild and "fields" in wild:
        fields = wild["fields"]
        direct = dict(initial=[.25]*(4*len(fields)), start=False, effect=True, effectFields=fields)
        frames = [(events, dt, [(.125 + ((i//2 + k*3) % 5)/32 if field == 80 else ((i+k) % 7)/8)
                               for k in range(4) for field in fields])
                  for i, events in enumerate(sequence)]
    elif rates:
        direct = dict(initial=[1, .75, 1.3, 1], start=False)
        frames = [(events, dt, [1+i%3*.125, .5+i%2*.25, 1.5-i%4*.125, .875+i%5*.0625])
                  for i, events in enumerate(sequence)]
    if rates:
        spec["rates"] = rates
    return graph_steps(native, cues or [(0, 5), (.175, 10)], frames,
                       starts, seconds=seconds, mode=mode, flags=flags, sync=shapes, nested=spec,
                       fraction=fraction, direct=direct, horizons=horizons)


def fraction_vectors(native):
    """ACDFE0 through aliased machine records, including independent interruptions."""
    for target, dt, markers, wrapped, outer, inner, route in itertools.product(
            (22, 32), (1/30, .1), (0, 2), (False, True), (False, True), (False, True), range(3)):
        wait = [[]] * (int(.25/dt) + 2)
        sequence = ([[1], *wait, [2], *wait, [4]], [[1], [2], [4]], [[1, 2], [4]])[route]
        wrapper = dict(slot=0, alarm=0, event=4, latch=True, reverse=False) if wrapped else None
        yield scenario(native, target, -1, 4, .25, 1, dt, [[], *sequence, *wait], True,
                       wrapper=wrapper, markers=markers, outer_sync=outer, inner_sync=inner, fraction=.625)


def linked_entries(native):
    """AF7339 uses the child state array even through a wrapped reference."""
    ids = list(range(100))
    for a, b in ((2, 23), (60, 40), (61, 41), (62, 42), (63, 43), (98, 88)):
        ids[a], ids[b] = ids[b], ids[a]
    for target, guard, dt, seconds, wrapped, sync, fraction in itertools.product(
            (22, 32), (22, 32), (1/30, .1), (0, .1875), (False, True), (False, True), (0, .375)):
        if not seconds and (sync or fraction):
            continue
        wait = [[]]*(int(seconds/dt)+2)
        wrapper = dict(single=True, bound=False, alarm=.125, event=40) if wrapped else None
        sequence = [[], [1], *wait, [4], *wait, [23, 4], *wait, [3], *wait, [1], *wait]
        yield scenario(native, target, guard, 4, seconds, 1, dt, sequence, False,
                       wrapper=wrapper, markers=2, outer_sync=sync, fraction=fraction, link=ids)


def linked_arms(native):
    """A parent-owned blender with an AE7110 reference as its first arm."""
    native.u.mem_map(0x940000, 0xb000)
    try:
        ids = list(range(100))
        for a,b in ((2,23), (60,40), (61,41), (62,42), (63,43), (98,88), (11,51), (12,52)):
            ids[a], ids[b] = ids[b], ids[a]
        for fixed, target, guard, seconds, mode in itertools.product(
                (True,False), (-1,22,32), (-1,32), (0,.1875), (1,2,3)):
            if not seconds and mode != 1:
                continue
            spec = dict(target=target, guard=guard, event=4, seconds=seconds, childFade=bool(seconds),
                        wrapper=None, timers=None, arm=True, link=ids, rates=[0,1,3,2,4,5], fixed=fixed)
            tree = dict(groups=[[1,4]], states=[0,-1,2,3], blendFlags=0 if fixed else 16,
                        initial=[0,1,.5,1.25,1,1], rates=True)
            events = {1:[1], 5:[2,23], 9:[23], 13:[23], 17:[4], 22:[3], 26:[1]}
            frames = [(events.get(i,[]), .0625, [1 if 8 <= i < 11 else .25, 1,
                       .5+(i%3)*.125, 1.25-(i%2)*.25, 1, .875]) for i in range(32)]
            shapes = [(d, 1, []) for d in (1,1.25,1.375,2,.875)]
            yield graph_steps(native, [(0,5),(.175,10)], frames, [0,.125,.2,.25,.3],
                              seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, nested=spec, tree=tree)
    finally:
        native.u.mem_unmap(0x940000, 0xb000)


def linked_vectors(native):
    """Nonidentity, partial and colliding event namespaces. Child exit 63
    maps to 43 on both cascading exit and ordinary retirement."""
    native.u.mem_map(0x940000, 0xb000)
    try:
        yield from linked_entries(native)
        for dt, layout, mode, route, markers in itertools.product(
                (1/30, .1), range(2), (0, 1, 2, 3), range(3), (0, 2)):
            named = {2: 23, 23: 2, 5: 28, 10: 65, 60: 40, 61: 41, 62: 42, 63: 43, 98: 88}
            if layout:
                del named[61], named[98]
                named.update({70: 70, 71: 71})
            free = itertools.count(100)
            ids = [named[i] if i in named else next(free) for i in range(100)]
            seconds = .1875 if mode else 0
            wait = [[]]*(int(seconds/dt)+2)
            sequence = [[], [1], [], [2, 57, 23], [], [4], *wait, [3], *wait, [1, 23], *wait]
            for rates in (None, [2, 0, 3, 1]):
                yield scenario(native, -1, -1, 4, seconds, mode or 1, dt, sequence, mode != 0,
                               markers=markers, outer_sync=route == 2, inner_sync=route != 0,
                               fraction=.375 if route == 1 else 0, link=ids, rates=rates)
    finally:
        native.u.mem_unmap(0x940000, 0xb000)


def output_vectors(native):
    fields = [["isActive"], ["currentStateId"], ["isActive", "currentStateId"],
              ["currentStateId", "isActive"], ["startStateId", "isActive"],
              ["startStateId", "currentStateId"], ["startStateId", "isActive", "currentStateId"]]
    for mode, layout, dt, route in itertools.product(range(3), fields, (1/30, .1), range(5)):
        wait = [[]]*(int(.1875/dt)+2)
        # A cue in the second pass changes currentStateId before the next
        # update. Compare the output word separately from the machine state.
        sequence = [[], [1], [], [2], [], [4], *wait, [3], *wait, [1, 2], *wait]
        if route == 4:
            sequence = [[], [1], *wait, [4], *wait]
        yield scenario(native, -1, -1, 4, .1875 if route in (1, 2, 3) else 0, 1, dt, sequence, route in (2, 3),
                       cues=[(.275, 2)] if route == 4 else None,
                       outer_sync=route == 3, inner_sync=route == 3,
                       machine_words=dict(mode=mode, fields=layout))


def global_links(native):
    """AD08ED registers the child's event under its character-wide symbol."""
    native.u.mem_map(0x940000, 0xb000)
    try:
        for dt, style, wrapped, conflict, private in itertools.product(
                (1/30, .1), range(4), (False, True), (False, True), (False, True)):
            ids = list(range(100))
            if private:
                ids[48] = 100
            else:
                ids[48], ids[49] = 49, 48
            seconds = .1875 if style else 0
            wait = [[]]*(int(seconds/dt)+2)
            wrapper = dict(single=True, bound=False, alarm=.125, event=40) if wrapped else None
            sequence = [[], [48], [ids[48]], *wait, [4], *wait, [3], *wait, [1], *wait, [ids[48]], *wait]
            edges = [(48, 32, 0, 0x500)]
            if conflict:
                edges.append((1, 32, 3, 0x500))
            yield scenario(native, -1, -1, 4, seconds, 1, dt, sequence, False,
                           wrapper=wrapper, markers=2, outer_sync=style == 3, inner_sync=style == 2,
                           wild=dict(edges=edges, parent=0, fade=style >= 2), link=ids)
    finally:
        native.u.mem_unmap(0x940000, 0xb000)


def deep_globals(native):
    """AD0277 stores the intervening state index until AF8D6A consumes it."""
    for dt, style, priority, target, active in itertools.product(
            (1/30, .1), range(4), (-1, 0, 1), (22, 32), (False, True)):
        seconds = .1875 if style else 0
        wait = [[]]*(int(seconds/dt)+2)
        path = [[1], *wait] if active else []
        sequence = [[], *path, [48], *wait, [48], [16], *wait, [2], *wait,
                    [48], *wait, [4], *wait, [3], *wait]
        if not active:
            sequence.extend([[48], *wait])
        yield scenario(native, 32, -1, 4, seconds, 1, dt, sequence, bool(seconds),
                       grand=dict(event=16, guard=-1, target=-1, fade=bool(seconds)),
                       markers=2, outer_sync=style == 3, inner_sync=style == 2,
                       wild=dict(edges=[(48, target, 0, 0x500)], parent=priority, fade=style >= 2))
    native.u.mem_map(0x940000, 0xb000)
    try:
        for style, target, private, cue in itertools.product(range(4), (22, 32), (False, True), (False, True)):
            ids = list(range(100))
            if private:
                ids[48] = 100
            else:
                ids[48], ids[49] = 49, 48
            seconds = .1875 if style else 0
            wait = [[]]*6
            sequence = [[], ([1] if private else []) if cue else [ids[48]], *wait, [2], *wait, [ids[48]], *wait]
            yield scenario(native, -1, -1, 4, seconds, 1, .0625, sequence, bool(seconds),
                           grand=dict(event=16, guard=-1, target=-1, fade=False, reverse=True),
                           cues=[(.0625, 49)] if cue and not private else None, link=ids,
                           markers=2, outer_sync=style == 3, inner_sync=style == 2,
                           wild=dict(edges=[(48, target, 0, 0x500)], parent=0, fade=style >= 2))
    finally:
        native.u.mem_unmap(0x940000, 0xb000)


def guarded_globals(native):
    """AD0999 preselects one edge. ACFFA1 tests its condition at delivery."""
    from native_expression import GUARDS
    native.u.mem_map(0x940000, 0xb000)
    try:
        for condition, flags, style, route, priority in itertools.product(
                range(len(GUARDS)), (0x400, 0x500, 0xc00, 0xd00), range(3), range(4), (-1, 0, 1)):
            ids = None
            if route & 1:
                ids = list(range(100))
                ids[48], ids[49] = 49, 48
            deep = dict(event=16, guard=-1, target=-1, fade=False) if route & 2 else None
            symbol = 49 if ids else 48
            wait = [[]]*4
            sequence = [[], [symbol], *wait, [symbol], *wait, [4], *wait, [3], *wait, [symbol], *wait]
            words = [0]*6 + [1]*15 + [2]*5
            guards = [condition, 1]
            yield scenario(native, -1, -1, 4, .1875 if style else 0, 1, .0625, sequence,
                           markers=2, outer_sync=style == 2, inner_sync=style == 2,
                           grand=deep, link=ids, wild=dict(edges=[(48, 32, 0, flags), (48, 22, priority, flags)],
                               parent=0, fade=bool(style), guards=guards, texts=[GUARDS[i] for i in guards], words=words))
    finally:
        native.u.mem_unmap(0x940000, 0xb000)


def competing_globals(native):
    """Two dormant state-owned machines subscribe to the same event."""
    from native_expression import GUARDS
    for fades, priority, sync, target, request, guards in itertools.product(
            range(4), (-1, 0, 1), (False, True), (22, 32), (-1, 22, 32),
            (None, (2, 1), (1, 3), (3, 1), (0, 0))):
        wait = [[]]*4
        # A cut to the second owner can leave the first entry unconsumed.
        # Revisit the first via a normal edge with or without a forced ID.
        sequence = [[], [48], *wait, [4], *wait, [3], *wait, [1], *wait, [4], *wait, [3], *wait]
        wild = dict(edges=[(48, target, 0, 0x500)], parent=0, fade=bool(fades & 1),
                    other=(48, 32, priority, 0x500), otherFade=bool(fades & 2))
        if guards:
            wild.update(guards=guards, texts=[GUARDS[i] for i in guards], words=[0]*len(sequence))
        yield scenario(native, request, -1, 4, .1875, 1, .0625, sequence,
                       markers=2, outer_sync=sync, inner_sync=sync, wild=wild,
                       sibling=dict(event=16, guard=-1, target=-1, fade=False))


def bound_globals(native):
    """Global templates and parent overrides both participate in ADBA30."""
    for route, sync, priority, flags, target, phase in itertools.product(
            range(3), (False, True), (-1, 0, 1), (0xd00, 0xf00), (22, 32), (False, True)):
        if route == 2 and phase:
            continue
        wild = dict(edges=[(48, target, 0, flags)], parent=priority, fade=True,
                    fields=[80, 84] if phase else [80])
        sibling = grand = None
        if route == 1:
            grand = dict(event=16, guard=-1, target=-1, fade=False)
        if route == 2:
            wild.update(other=(48, 32, -priority, flags), otherFade=True)
            sibling = dict(event=16, guard=-1, target=-1, fade=False)
        wait = [[]]*5
        sequence = [[], [48], *wait, *([] if sibling else [[4], *wait]), [3], *wait, [48], *wait]
        yield scenario(native, -1, -1, 4, .375, 1, .0625, sequence,
                       markers=2, outer_sync=sync, inner_sync=sync, wild=wild, sibling=sibling, grand=grand)


def linked_effects(native):
    """Same saved wildcard blend, first on the parent, then in the active reference."""
    from native_machine import CLONES
    u = native.u
    ids = list(range(100))
    ids[48], ids[49] = 49, 48
    wait = [[]]*5
    sequence = [[], [49], *wait, [4], *wait, [3], *wait, [1], *wait, [49], *wait]
    u.mem_map(0x940000, 0xb000)
    try:
        for phase, sync, priority, flags, order in itertools.product(
                (False, True), range(4), (-1, 0, 1), (0xd00, 0xf00), ([2, 0, 3, 1], [1, 3, 2, 0])):
            fields = [80, 84] if phase else [80]
            mapping = [len(fields)*i+j for i in order for j in range(len(fields))]
            wild = dict(edges=[(48, 32, 0, flags)], parent=priority, fade=True,
                        fields=fields)
            owners = []
            def observe(u, address, size, data):
                record = u.reg_read(x.UC_X86_REG_RDI)
                node, owner = struct.unpack("<QQ", u.mem_read(record+88, 16))
                if node in CLONES:
                    owners.append((node, owner))
            site = native.base + 0xaf15be
            hook = u.hook_add(UC_HOOK_CODE, observe, begin=site, end=site)
            try:
                result = scenario(native, -1, -1, 4, .375, 1, .0625, sequence,
                                  markers=2, outer_sync=bool(sync & 1), inner_sync=bool(sync & 2),
                                  wild=wild, link=ids, rates=mapping)
            finally:
                u.hook_del(hook)
            assert dict(owners) == dict(zip(CLONES[:5], [0x131000]*4+[0x941010]))
            assert all(owner == (0x941010 if node == CLONES[4] else 0x131000) for node, owner in owners)
            yield result
    finally:
        u.mem_unmap(0x940000, 0xb000)


def stock_global_flags(native):
    """Remaining global flag combinations observed in stock behavior files."""
    from native_expression import GUARDS
    ids = list(range(100))
    ids[48], ids[49] = 49, 48
    ids[44], ids[46] = 46, 44
    wait = [[]]*4
    native.u.mem_map(0x940000, 0xb000)
    try:
        for flags, linked, style, priority, variant in itertools.product(
                (0x2500, 0x2d04, 0x2f00, 0x504, 0x700, 0xc20, 0xd02, 0xd06, 0xf06),
                (False, True), range(4), (-1, 0, 1), range(2)):
            event, gate = (49, 46) if linked else (48, 44)
            grand = None
            wild = dict(edges=[(48, 22, 0, flags)], parent=priority, fade=style >= 2)
            # Deliver the same event while dormant and after a local change.
            sequence = [[], [event], *wait, [2], *wait, [event], *wait]
            if flags & 0x2000:
                grand = dict(event=16, guard=-1, target=-1, fade=False, reverse=bool(variant))
                wild["nestedTarget"] = 32 if variant else 22
            elif flags & 2:
                wild["initiate"] = [44, 45]
                sequence = [[], [event], *wait, [2], *wait, [gate], [45] if variant else [],
                            [event], [], [gate], *wait]
            elif flags == 0xc20:
                wild.update(guards=[3], texts=[GUARDS[3]], words=[variant]*len(sequence))
            else:
                wild["edges"] = [(48, 32 if variant else 22, 0, flags)]
            yield scenario(native, -1, -1, 4, .1875 if style else 0, 1, .0625, sequence,
                           markers=2, outer_sync=style == 3, inner_sync=style == 2,
                           wild=wild, grand=grand, link=ids if linked else None)
    finally:
        native.u.mem_unmap(0x940000, 0xb000)


def nested_targets(native):
    """AF7258 checks the owner's flag, AF7339 writes its child's state index."""
    from native_expression import GUARDS
    native.u.mem_map(0x940000, 0xb000)
    try:
        for target, reverse, style, parent, linked, guarded in itertools.product(
                (22, 32), (False, True), range(4), (-1, 0, 1), (False, True), (False, True)):
            ids = None
            if linked:
                ids = list(range(100))
                ids[48], ids[49] = 49, 48
            symbol = 49 if linked else 48
            wait = [[]]*4
            # First attempt may fail its guard. After the dormant route,
            # switch away and exercise the very same edge as a local wildcard.
            sequence = [[], [symbol] if guarded else [], [symbol], *wait, [16], [2], *wait,
                        [symbol], *wait, [4], *wait, [3], *wait, [symbol], *wait]
            wild = dict(edges=[(48, 22, 0, 0x2c00 if guarded else 0x2d00)],
                        nestedTarget=target, parent=parent, fade=style >= 2)
            if guarded:
                wild.update(guards=[3], texts=[GUARDS[3]], words=[0, 0]+[1]*(len(sequence)-2))
            grand = dict(event=16, guard=-1, target=-1, fade=False)
            if reverse:
                grand["reverse"] = True
            yield scenario(native, -1, -1, 4, .1875 if style else 0, 1, .0625, sequence,
                           markers=2, outer_sync=style == 3, inner_sync=style == 2,
                           wild=wild, grand=grand, link=ids)
    finally:
        native.u.mem_unmap(0x940000, 0xb000)


def wrapped_globals(native):
    """Three state-owned machines, two receiving globals, shared latch outputs."""
    native.u.mem_map(0x962000, 4096)
    try:
        for latches, fades, sync, priority, target, mode in itertools.product(
                ([0, 1, 2], [0, 0, 2], [1, 1, 2]), range(4), (False, True), (-1, 0, 1), (22, 32), (1, 2, 3)):
            wait = [[]]*5
            sequence = [[], [1], [], [48], *wait, [3], *wait]
            wild = dict(edges=[(48, target, 0, 0xd00)], parent=0, fade=bool(fades & 1),
                        other=(48, 32, priority, 0xd00), otherFade=bool(fades & 2),
                        fields=[80], latches=latches, clone=mode != 1)
            yield scenario(native, -1, -1, 4, .1875, mode, .0625, sequence,
                           markers=2, outer_sync=sync, inner_sync=sync, wild=wild,
                           sibling=dict(event=16, guard=-1, target=-1, fade=False))
    finally:
        native.u.mem_unmap(0x962000, 4096)


def parent_effects(native):
    """AF4A70 calls AF56F0 twice, ignoring event IDs but not guards."""
    from native_expression import GUARDS
    for local, other, priority, global_fade, linked in itertools.product(
            (0, 0x100, 1, 0x20, 0x1000), (0x800, 0x900, 0x801, 0x820), (-1, 0, 1),
            (False, True), (False, True)):
        ids = None
        if linked:
            ids = list(range(100))
            ids[48], ids[49] = 49, 48
        wait = [[]]*4
        event = 49 if linked else 48
        sequence = [[], [event], *wait, [4], *wait, [3], *wait,
                    [44, event], *wait, [4], *wait, [3], *wait, [45, event], *wait]
        overrides = [(1, local, 3, GUARDS[3]), (1+priority, other, 2, GUARDS[2])]
        wild = dict(edges=[(48, 32, 0, 0x500)], parent=1, fade=global_fade,
                    overrides=overrides, guards=[1], texts=["1"], words=[0]*16 + [1]*20)
        if linked:
            native.u.mem_map(0x940000, 0xb000)
        try:
            yield scenario(native, -1, -1, 4, .1875, 1, .0625, sequence,
                           markers=2, outer_sync=True, wild=wild, link=ids)
        finally:
            if linked:
                native.u.mem_unmap(0x940000, 0xb000)


def eventless_globals(native):
    """Distinguish registration at AD0A70 from execution during ADAE70."""
    from native_expression import GUARDS
    u = native.u
    def unexpected(u, address, size, data):
        raise AssertionError(f"Unexpected eventless dispatch at {address-native.base:X}")
    hooks = [u.hook_add(UC_HOOK_CODE, unexpected, begin=native.base+at, end=native.base+at)
             for at in (0xad0020, 0xad0125, 0xacffb0, 0xaf58d3)]
    native.u.mem_map(0x940000, 0xb000)
    try:
        for flags, priority, style, linked, first in itertools.product(
                (0x400, 0xc00), (-1, 0, 1), range(3), (False, True), (1, 2, 3)):
            ids = None
            if linked:
                ids = list(range(100))
                ids[2], ids[49] = 49, 2
            wait = [[]]*4
            sequence = [[], [48], *wait, [1], *wait, [49 if linked else 2], *wait,
                        [4], *wait, [3], *wait, [48], *wait]
            wild = dict(edges=[(-1, 32, 0, flags), (-1, 22, priority, flags)], parent=0,
                        fade=bool(style), guards=[first, 1], texts=[GUARDS[first], "1"],
                        words=[i % 3 for i in range(len(sequence))])
            result = scenario(native, -1, -1, 4, .1875 if style else 0, 1, .0625, sequence,
                              markers=2, outer_sync=style == 2, wild=wild, link=ids)
            def ptr(address):
                return struct.unpack("<Q", u.mem_read(address, 8))[0]
            table = ptr(0x131000+0xb0)
            assert struct.unpack("<i", u.mem_read(ptr(table+32), 4)) == (1,)
            registered = ptr(ptr(table+16)+48+16)
            assert struct.unpack("<i", u.mem_read(registered+8, 4)) == (2,)
            order = struct.unpack("<2h", u.mem_read(ptr(registered), 4))
            assert order == ((1, 0) if priority > 0 else (0, 1))
            yield result
    finally:
        for hook in hooks:
            u.hook_del(hook)
        native.u.mem_unmap(0x940000, 0xb000)


def interrupted_returns(native):
    """Revisit A and B in A -> child -> B -> A -> child -> B."""
    for dt, markers, mode, outer, inner, when in itertools.product(
            (.03125, 1/30), range(3), (1, 2, 3), (False, True), (False, True), (3, 6)):
        sequence = [[], [1], [2]] + [[]]*(when-3) + [[3]] + [[]]*(9-when) + [[1, 2]] + [[]]*15
        shared = []

        def parent(u, address, size, data):
            def ptr(p):
                return struct.unpack("<Q", u.mem_read(p, 8))[0]
            records, count = struct.unpack("<QI", u.mem_read(ptr(0x131098), 12))
            for i in range(count):
                record = records + 144*i
                node = ptr(record+0x58)
                if node not in (0x13c010, 0x13c640):
                    continue
                refs, delta, muted = struct.unpack("<i8xi8xB", u.mem_read(record+0x6c, 25))
                if refs != 2:
                    continue
                owner = 2 if node == 0x13c640 and outer else 0
                assert i == 0 and 0 <= delta < count and muted == (mode == 3)
                assert ptr(records+144*delta+0x58) == ptr(0x13b000 + 40*owner)
                shared.append(owner)

        site = native.base + 0xad0ea0
        hook = native.u.hook_add(UC_HOOK_CODE, parent, begin=site, end=site)
        try:
            result = scenario(native, -1, -1, 2, .25, mode, dt, sequence, True, markers=markers,
                              outer_sync=outer, inner_sync=inner, horizons=True)
        finally:
            native.u.hook_del(hook)
        assert shared
        result["nested"]["returnParents"] = shared
        yield result


def interrupt_globals(native):
    """A dormant sibling interrupts the parent's fade; a local edge follows."""
    for locked, flags, priority, sync, fade, override, early in itertools.product(
            (0, 4), (0xd00, 0xd04, 0xc04), (-1, 0, 1), range(4), (False, True), (False, True), (False, True)):
        # 0 -> 1 is still playing at step 3. The global fade can block the
        # local return. A synchronized first fade can retain 0 through step 5.
        sequence = [[], [1], [], [48], [], [], [], [], [], [], [3], [], [], [], []]
        sequence[4 if early else 5] = [3]
        wild = dict(edges=[(48, 32, priority, flags)], parent=2, fade=fade,
                    interrupt=locked, overridePriority=2 if override else -2)
        if flags == 0xc04:
            wild.update(guards=[3], texts=["state != 0"], words=[1]*len(sequence))
        shared = []
        def parent(u, address, size, data):
            from native_machine import CLONES
            def ptr(p):
                return struct.unpack("<Q", u.mem_read(p, 8))[0]
            array = ptr(0x131098)
            records, count = struct.unpack("<QI", u.mem_read(array, 12))
            for i in range(count):
                record = records + 144*i
                if ptr(record+88) != 0x13c010:
                    continue
                parents, delta = struct.unpack("<i8xi", u.mem_read(record+108, 16))
                if parents == 2:
                    assert i == 0 and 0 <= delta < count and ptr(records+144*delta+88) == CLONES[0]
                    shared.append(delta)
        site = native.base + 0xad0ea0
        hook = native.u.hook_add(UC_HOOK_CODE, parent, begin=site, end=site)
        try:
            result = scenario(native, -1, -1, 4, .25, 1, .0625, sequence, markers=2,
                              outer_sync=bool(sync & 1), inner_sync=bool(sync & 2), wild=wild,
                              sibling=dict(event=16, guard=-1, target=-1, fade=False))
        finally:
            native.u.hook_del(hook)
        wild["sharedSteps"] = len(shared)
        yield result


def global_vectors(native):
    """ACFE90 skips active owners. AD01B0 forces the dormant child's entry."""
    for dt, style, priority, pair, local in itertools.product(
            (1/30, .1), range(4), (-1, 0, 1), (False, True), (False, True)):
        seconds = .1875 if style != 0 else 0
        wait = [[]]*(int(seconds/dt)+2)
        flags = 0xd00 if local else 0x500
        edges = [(48, 32, 0, flags)]
        if pair:
            edges.append((48, 22, priority, flags))
        sequence = [[], [47], [48], *wait, [48], *wait, [4], *wait, [3], *wait,
                    [1], *wait, [48], *wait]
        yield scenario(native, -1, -1, 4, seconds, 1, dt, sequence, False,
                       markers=2, outer_sync=style == 3, inner_sync=style == 2,
                       wild=dict(edges=edges, parent=priority, fade=style >= 2))


def vectors(native):
    yield from global_vectors(native)
    yield from global_links(native)
    yield from output_vectors(native)
    yield from linked_vectors(native)
    yield from fraction_vectors(native)
    yield from sibling_machines(native)
    yield from sibling_arms(native)
    yield from wrapped_arms(native)
    yield from machine_arms(native)
    yield from three_levels(native)
    # Non-contiguous child IDs deliberately differ from their array indices.
    for target, guard, dt, (seconds, mode, fade) in itertools.product(
            (-1, 22, 32), (-1, 22, 32), (1/30, .1, .125),
            [(0, 1, False)] + [(.25, m, f) for m in (1, 2, 3) for f in (False, True)]):
        wait = [[]] * (int(seconds / dt) + 2)
        sequence = [[], [1], [2]] + wait + [[3]] + wait + [[1, 2]] + wait
        yield scenario(native, target, guard, 2, seconds, mode, dt, sequence, fade)
    for target, mode, dt in itertools.product((22, 32), (1, 2, 3), (1/30, .1)):
        # A fading child can change its own state after its parent left.
        yield scenario(native, target, -1, 4, .25, mode, dt, [[1], [4], [2], [2]] + [[]]*9)
        # Trigger the parent from the second pass; its entry notifications
        # and those of the newly activated child wait until the next pass.
        yield scenario(native, target, -1, 4, .25, mode, dt, [[], [2], [], [4]] + [[]]*10,
                       True, [(0, 1), (.175, 10)])
    for target, dt, mode, kind, fade in itertools.product((22, 32), (1/30, .1), (1, 2, 3),
                                                         ("latch", "timer", "gate"), (False, True)):
        wrapper = dict(slot=0, alarm=.125, event=4, reverse=False, latch=kind == "latch")
        if kind == "gate":
            wrapper["gate"] = [7, 8, False]
        # The ungated latch alone matches the shape of the posture owner.
        sequence = [[], [1, 7], [2], [8, 7]] + [[]]*9 + [[4]] + [[]]*9
        yield scenario(native, target, -1, 4, .16, mode, dt, sequence, fade, wrapper=wrapper)
    for mode, dt, alarm, fade, early in itertools.product((1, 2, 3), (1/30, .125),
                                                        (.125, .375), (False, True), (False, True)):
        wrapper = dict(slot=0, alarm=0, event=4, latch=True, reverse=False)
        timers = dict(single=True, bound=False, alarm=alarm, event=2)
        sequence = [[1], [4] if early else []] + [[]]*16 + [[4]] + [[]]*6
        yield scenario(native, 22, -1, 4, .16, mode, dt, sequence, fade, wrapper=wrapper, timers=timers)
    yield from synchronized(native)
    native.u.mem_map(0x924000, 4096)
    for depth, reverse, markers, mode, early, gate in itertools.product(
            (1, 2, 4), (False, True), (0, 2), (1, 2, 3), (False, True), (False, True)):
        spec = dict(alarm=.125, event=60, slot=1, reverse=reverse, children=2)
        if depth != 1:
            spec["depth"] = depth
        if gate:
            spec["branches"] = [[7, 8, True], [8, 7, False]]
        sequence = [[], [1, 8]] + ([] if early else [[]]*6) + [[2, 7], [], [8], [7, 8], [], [], [4], [7]] + [[]]*8
        yield scenario(native, 32, -1, 4, .25, mode, .0625, sequence, True,
                       timers=spec, markers=markers, outer_sync=True, inner_sync=True)
    for depth, reverse, markers, mode, early in itertools.product(
            (2, 4), (False, True), range(3), (1, 2, 3), (False, True)):
        wrapper = dict(depth=depth, alarm=.11, event=60, slot=1, reverse=reverse)
        sequence = [[], [1]] + ([] if early else [[]]*6) + [[2]] + [[]]*6 + [[4]] + [[]]*8
        yield scenario(native, 32, -1, 4, .25, mode, .0625, sequence, True, wrapper=wrapper,
                       markers=markers, outer_sync=True, inner_sync=True)
    native.u.mem_unmap(0x924000, 4096)
    yield from trees(native)


def trees(native):
    # The parent has two single-clip states. The nested machine owns
    # the two middle trees; their parameters change even on retirement.
    layouts = (None, [True, True], [True, False], [False, True])

    def replay(selectors, flags, markers, seconds, mode, fx, target, dt, sequence):
        spec = dict(target=target, guard=-1, event=4, seconds=seconds, childFade=bool(seconds),
                    wrapper=None, timers=None)
        shapes = [(d, r, [(0, .125), (1, d*.675)][:markers]) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
        control = [0, .25, 1, .6, 0, .75, .9, 1, 0]
        tree = dict(groups=[[1, 4], [2, 5]], states=[0, -1, -2, 3], blendFlags=flags, initial=[.5]*2)
        if selectors:
            tree["selectors"] = selectors
        frames = [(ids, dt, [control[(i+j*3) % len(control)] for j in range(2)])
                  for i, ids in enumerate(sequence)]
        return graph_steps(native, [(0, 5), (.175, 10)], frames, [0, .125, .2, .25, 0, .125],
                           seconds=seconds, mode=mode, flags=[fx]*4, sync=shapes, nested=spec, tree=tree)

    for selectors, flags, markers, early, seconds, mode in itertools.product(
            layouts, (16, 17), (0, 2), (False, True), (0, .25), (1, 2, 3)):
        if not seconds and (early or mode != 1):
            continue
        sequence = [[], [1]] + ([] if early else [[]]*6) + [[2], [], [4]] + [[]]*8
        for fx in ([0, 2] if flags == 17 and seconds else [0]):
            yield replay(selectors, flags, markers, seconds, mode, fx, 22, .0625, sequence)
    # Seek the inner effect twice before its first update. With one
    # marker an aliased selector writes back a different low bit.
    for selectors, markers, target, dt, sequence in itertools.product(
            layouts, range(3), (22, 32), (1/30, .1),
            ([[1, 2], [], [4]], [[1], [2, 4]], [[1], [4], [2]], [[1], [], [], [2], [], [], [], [4]])):
        yield replay(selectors, 17, markers, .25, 1, 2, target, dt, [[], []]+sequence+[[]]*10)


def sibling_machines(native):
    for mode, seconds, dt, markers, target in itertools.product((1, 2, 3), (0, .35), (1/30, .1), (-1, 0, 2), (-1, 32)):
        if not seconds and (markers != -1 or mode != 1):
            continue
        wait = [[]] * (int(seconds/dt) + 2)

        def replay(sequence, trigger=16, guard=-1, event=4, effects=True):
            second = dict(event=trigger, guard=guard, target=target, fade=effects and bool(seconds))
            return scenario(native, 22, -1, event, seconds, mode, dt, [[], *sequence, *wait],
                            effects and bool(seconds), markers=max(0, markers),
                            outer_sync=markers >= 0, inner_sync=markers >= 0, sibling=second)

        yield replay([[1], *wait, [4], *wait, [16], *wait, [3]])
        yield replay([[1], *wait, [4], [2], [16], *wait, [3]], guard=22)
        yield replay([[1], *wait, [4, 2], *wait, [3]], trigger=2)
        yield replay([[1], *wait, [4], [2], *wait, [3]], trigger=2, effects=False)
        yield replay([[1], *wait, [2], [16], *wait, [3]], event=2)
        yield replay([[1], [4], [16], *wait, [3]])
        yield replay([[1], *wait, [4], [3]])


def selected_machines(native, mixed=False, overlay=False, repeated=False, hands=None, ladders=False, ladder_exit=False,
                      choices=None):
    """Two machines or one machine and a clip, including repeated slots."""
    for initial, dt, markers, seconds, mode, fade, target in itertools.product(
            (0, 1), (.0625, 1/30), (0, 2), (0, .25), (1, 2, 3), (False, True), (-1, 32)):
        if not seconds and (fade or mode != 1):
            continue
        tree = dict(groups=[[1, 3]], states=[0, -1, 2, 3, 4, 5], selectors=[True], initial=[0])
        config = dict(selector=True, master=-1, masks=[], event=16, fade=fade)
        spec = dict(target=target, guard=-1, event=4, seconds=seconds, childFade=fade,
                    wrapper=None, timers=None, arm=True, parallel=config,
                    machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
        shapes = [(d, r, [(0, .125), (1, d*.675)][:markers]) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
        events = {1: [1], 3: [2, 16], 8: [16, 2], 14: [2, 16], 18: [4]}
        frames = [(events.get(i, []), dt, [initial ^ (5 <= i < 12 or i >= 20)]) for i in range(28)]
        if choices:
            config["choices"] = choices
            slots = [initial]*4 + [2 if initial else 4]*2 + [1-initial]*4 + [3]*2 + [initial]*4 + [1]*4 + [0]*8
            frames = [(events.get(i, []), dt, [slot]) for i, slot in enumerate(slots)]
        if mixed:
            config["mixed"] = True
            if ladders:
                config["ladders"] = .375 if markers else .75
                if ladder_exit:
                    config["ladderExit"] = ladder_exit
            if overlay:
                # The default stays active when the selector adds or drops
                # the switch, including during an inner machine fade.
                config["overlay"] = .25 if markers else 0
            tree["groups"] = [[1, 3, 3, 1] if not initial else [3, 1, 1, 3]]
            slots = [0]*4 + [3]*2 + [1]*4 + [2]*2 + [0]*4 + [3]*4 + [1]*8
            frames = [(events.get(i, []), dt, [slot]) for i, slot in enumerate(slots)]
            if hands:
                config["hands"] = hands
                for i, (_, _, values) in enumerate(frames):
                    values.extend([1 if hands == "dual" and i in (5, 6, 11, 12, 19, 20) else (i//2)%3,
                                   0 if hands == "dual" else (i//3)%2])
            if repeated:
                config["masks"] = [1, .75, .25] if markers else [.5, 1, 0]
                config["repeated"] = bool(initial)
                for i, (_, _, values) in enumerate(frames):
                    values.append([0, .5, 1, 0, .25][i%5])
        for pair in (False, True) if repeated else (False,):
            variant = dict(spec, parallel=dict(config, pair=pair)) if repeated else spec
            yield graph_steps(native, [(0, 5), (.175, 10)], frames, [0, .125, .2, .25, .3, 0],
                              seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, nested=variant, tree=tree,
                              trace_modes=bool(ladder_exit))


def selector_choices(native):
    """Repeated machine slots, direct clips, masked and nested alternatives."""
    native.u.mem_map(COMMON-16, 4096)
    try:
        for layout in ("direct", "masked", "mixed", "nested"):
            yield from selected_machines(native, choices=layout)
    finally:
        native.u.mem_unmap(COMMON-16, 4096)


def synced_pairs(native):
    """Fixed machine arms synchronized by weighted phase or an explicit master."""
    for master, selectors, dt, markers, seconds, mode, switch in itertools.product(
            (-1, 0, 1), (False, True), (.0625, 1/30), (0, 2), (0, .1875), (1, 2, 3), (False, True)):
        if not seconds and mode != 1:
            continue
        tree = dict(groups=[[1, 3]], states=[0, -1, 2, 3, 4, 5], blendFlags=1, initial=[0])
        config = dict(master=master, syncSelectors=selectors, event=2 if switch and not selectors else 16, fade=bool(seconds),
                      masks=[.25, .75] if markers else [0, 1])
        spec = dict(target=32 if markers and not selectors else -1, guard=-1, event=4,
                    seconds=seconds, childFade=bool(seconds), wrapper=None, timers=None, arm=True,
                    parallel=config, machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
        shapes = [(d, r, [(0, .125), (1, d*.675)][:markers]) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
        events = {1: [1], 19: [4]}
        if not selectors or not switch:
            events.update({7: [16], 9: [2]})
        frames = [(events.get(i, []), dt, [(i//4) % 2, (i//6+1) % 2] if selectors and switch else [0, 0]
                   if selectors else []) for i in range(28)]
        yield graph_steps(native, [(0, 5), (.175, 10)], frames, [0, .125, .2, .25, .3, 0],
                          seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, nested=spec, tree=tree)


def shared_selectors(native, machines=False, guard=None):
    """A later machine enters the same manual selector as an earlier descriptor."""
    for dt, seconds, mode, world, leave, changing in itertools.product(
            (1/30, .0625), (0, .1875), (1, 2, 3), (0, 1), (False, True), (False, True, None) if machines else (False, True)):
        if not seconds and mode != 1:
            continue
        tree = dict(groups=[[1, 3]], states=[0, -1, 2, 3, 4, 5], blendFlags=0, initial=[0])
        config = dict(master=-1, mixed=True, selectorOwner=True, world=world, event=16, fade=False,
                      masks=[.25, .75] if world else [1, 0])
        if machines:
            config["machineSlots"] = True
            if guard is not None:
                config["slotGuard"] = guard[0 if leave else 1]
        spec = dict(target=-1, guard=-1, event=4, seconds=seconds, childFade=False,
                    wrapper=None, timers=None, arm=True, parallel=config,
                    machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
        shapes = [(d, r, []) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
        events = {1: [1], 17: [4]}
        if leave:
            events[10] = [2]
        if machines:
            events.update({2: [16], 11: [17], 15: [16]})
            if guard is not None:
                events.pop(10, None)
                events[13 if leave else 10] = [2]
        frames = [(events.get(i, []), dt, [(i//3) % 4 if changing else 3 if changing is None else world]) for i in range(28)]
        yield graph_steps(native, [(0, 5), (.175, 10)], frames, [0, .125, .2, .25, .3, 0],
                          seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, nested=spec, tree=tree)


def shared_machine_selectors(native):
    native.u.mem_map(COMMON-16, 4096)
    try:
        yield from shared_selectors(native, machines=True)
        yield from shared_selectors(native, machines=True, guard=(22, 32))
        yield from shared_selectors(native, machines=True, guard=(0, 0))
    finally:
        native.u.mem_unmap(COMMON-16, 4096)


def nested_slots(native):
    """A later machine borrows a selector containing another selector."""
    native.u.mem_map(COMMON-16, 4096)
    try:
        for layout, dt, guard, seconds, mode, shift in itertools.product(
                ("repeat", "direct"), (.0625, 1/30), (0, 22, 32), (0, .1875), (1, 2, 3), range(4)):
            if not seconds and mode != 1:
                continue
            tree = dict(groups=[[1, 3]], states=[0, -1, 2, 3, 4, 5], blendFlags=0, initial=[0])
            config = dict(master=-1, mixed=True, selectorOwner=True, world=1, event=16, fade=False,
                          masks=[.25, .75], machineSlots=True, slotGuard=guard, nestedSlots=layout)
            spec = dict(target=-1, guard=-1, event=4, seconds=seconds, childFade=False,
                        wrapper=None, timers=None, arm=True, parallel=config,
                        machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
            shapes = [(d, r, []) for d, r in (
                (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
            events = {1: [1], 2: [16], 7: [17], 10: [2], 12: [16], 15: [17], 18: [4]}
            inputs = [(0, 0), (3, 2), (3, 0), (0, 1), (1, 2), (0, 2), (0, 0), (3, 1), (2, 0), (0, 0)]
            frames = [(events.get(i, []), dt, inputs[(i//2+shift) % len(inputs)]) for i in range(28)]
            yield graph_steps(native, [(0, 5), (.175, 10)], frames, [0, .125, .2, .25, .3, 0],
                              seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, nested=spec, tree=tree)
    finally:
        native.u.mem_unmap(COMMON-16, 4096)


def fixed_triples(native):
    """Three independent machine arms with smoothed or linear descriptor weights."""
    native.u.mem_map(COMMON-16, 4096)
    try:
        for flags, weights, dt, seconds, mode, forced, simultaneous in itertools.product(
                (0, 4), ([1, 1, 1], [.25, .625, .875]), (1/30, .0625), (0, .1875), (1, 2, 3),
                (False, True), (False, True)):
            if not seconds and mode != 1:
                continue
            tree = dict(groups=[[1, 3, 5]], states=[0, -1, 2, 3, 4, 5], blendFlags=flags, initial=[0])
            config = dict(master=-1, event=2 if simultaneous else 16, fade=bool(seconds),
                          masks=[.25, .75, .5] if forced else [0, 1, 1], triple=weights)
            spec = dict(target=32 if forced else -1, guard=32 if forced else 22, event=4,
                        seconds=seconds, childFade=bool(seconds), wrapper=None, timers=None, arm=True,
                        parallel=config, machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
            shapes = [(d, r, []) for d, r in (
                (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
            events = {1: [1], 3: [2], 5: [16], 12: [2], 13: [4]}
            frames = [(events.get(i, []), dt, []) for i in range(24)]
            yield graph_steps(native, [(0, 5), (.175, 10)], frames, [0, .125, .2, .25, .3, 0],
                              seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, nested=spec, tree=tree)
    finally:
        native.u.mem_unmap(COMMON-16, 4096)


def control_triples(native):
    """Three independent parent paths can join, split or exchange controls."""
    native.u.mem_map(COMMON-16, 4096)
    try:
        for slots, flags, dt, seconds, mode, simultaneous in itertools.product(
                ([[1, 2], [1, 4], [1, 5]], [[1, 2], [2, 1], [1, 2]], [[1, 2], [2, 4], [4, 1]]),
                (0, 1, 4), (1/30, .0625), (0, .1875), (1, 2, 3), (False, True)):
            if not seconds and mode != 1:
                continue
            tree = dict(groups=[[1, 3, 5]], states=[0, -1, 2, 3, 4, 5], blendFlags=flags, initial=[0])
            config = dict(master=-1, event=2 if simultaneous else 16, fade=False,
                          masks=[.25, .75, .5], triple=[.25, .625, .875], controlSlots=slots)
            spec = dict(target=-1, guard=-1, event=4, seconds=seconds, childFade=False,
                        wrapper=None, timers=None, arm=True, parallel=config,
                        machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
            shapes = [(d, r, []) for d, r in (
                (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
            events = {1: [1], 3: [2], 5: [16], 7: [17], 8: [16, 2], 10: [17, 16], 12: [2],
                      14: [17], 15: [4], 16: [16]}
            frames = [(events.get(i, []), dt, []) for i in range(24)]
            yield graph_steps(native, [(0, 5), (.175, 10)], frames, [0, .125, .2, .25, .3, 0],
                              seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, nested=spec, tree=tree)
    finally:
        native.u.mem_unmap(COMMON-16, 4096)


def directional_machines(native):
    """Speed ladder with a random standing machine and a cyclic direction ladder."""
    native.u.mem_map(COMMON-16, 8192)
    try:
        for dt, marks, mode, loop, reverse, seed in itertools.product(
                (1/30, .0625), (0, 2), (1, 2, 3), (False, True), (False, True), (37, 1973)):
            keys = [0, .75, .375] if reverse else [0, .375, .75]
            tree = dict(groups=[[1, -2], [3, 4, 5]], states=[0, -1, 2, 3, 4, 5],
                        blendFlags=17, groupFlags={"1": 49}, initial=[0, 0])
            config = dict(master=-1, event=16, fade=False, masks=[], directions=keys,
                          seed=seed, probability=.25 if reverse else 1)
            spec = dict(target=-1, guard=-1, event=4, seconds=.1875, childFade=False,
                        wrapper=None, timers=None, arm=True, parallel=config,
                        machineWords=dict(fields=["isActive"], mode=0))
            shapes = [(d, r, [(0, .125), (1, d*.675)][:marks]) for d, r in (
                (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
            inputs = [(0, 0), (.375, .125), (1, .375), (.75, .5), (1, .75),
                      (.5, .875), (.25, 0), (0, .625), (1, .5), (.625, .75), (.5, .9)]
            events = {1: [1], 23: [4]}
            frames = [(events.get(i, []), dt, inputs[(i//2 + (3 if seed == 1973 else 0)) % len(inputs)])
                      for i in range(32)]
            yield graph_steps(native, [(0, 5), (.175, 15)], frames, [0, .125, .2, .25, .3, 0],
                              loop=loop, seconds=.1875, mode=mode, flags=[0]*4, sync=shapes, nested=spec, tree=tree)
    finally:
        native.u.mem_unmap(COMMON-16, 8192)


def weighted_machines(native):
    """An independent parameter moves a machine into and out of the active set."""
    for target, flags, slot, dt, markers, duration, mode, fade in itertools.product(
            (-1, 32), (16, 48), (0, 1), (.0625, 1/30), (0, 2), (0, .25), (1, 2, 3), (False, True)):
        if not duration and (fade or mode != 1):
            continue
        tree = dict(groups=[[1, 3]], states=[0, -1, 2, 3, 4, 5], blendFlags=flags, initial=[0])
        config = dict(master=-1, event=16, fade=False, mixed=True, machineKey=slot, masks=[])
        spec = dict(target=target, guard=-1, event=4, seconds=duration, childFade=fade,
                    wrapper=None, timers=None, arm=True, parallel=config,
                    machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
        shapes = [(d, r, [(0, .125), (1, d*.675)][:markers]) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
        events = {1: [1], 3: [2], 7: [2], 11: [2], 15: [2], 23: [4]}
        keys = [0, .125, .375, .5, .75, .875, 0, .5, 0, .25, .75, .125, .5, .25, 0]
        frames = [(events.get(i, []), dt, [keys[i//2]]) for i in range(30)]
        yield graph_steps(native, [(0, 5), (.175, 10)], frames, [0, .125, .2, .25, .3, 0],
                          seconds=duration, mode=mode, flags=[0]*4, sync=shapes, nested=spec, tree=tree)


def changing_arms(native):
    """Two distinct machine arms can appear, disappear and overlap on update."""
    for slot, flags, master, first, dt, markers, duration, mode in itertools.product(
            (0, 1), (16, 17), (-1, 0, 1), (0, 1), (.0625, 1/30), (0, 2), (0, .1875), (1, 2, 3)):
        if not duration and mode != 1:
            continue
        tree = dict(groups=[[1, 3]], states=[0, -1, 2, 3, 4, 5], blendFlags=flags, initial=[0])
        config = dict(master=master, event=16, fade=bool(duration), machineKey=slot, masks=[.25, .75])
        spec = dict(target=-1, guard=-1, event=4, seconds=duration, childFade=bool(duration),
                    wrapper=None, timers=None, arm=True, parallel=config,
                    machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
        shapes = [(d, r, [(0, .125), (1, d*.675)][:markers]) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
        events = {1: [1], 3: [2, 16], 7: [16], 14: [2, 16], 20: [4]}
        keys = [0, 0, .125, .375, .5, 0, .25, .5, .125, 0, .25, .5, 0, .375, .25]
        frames = [(events.get(i, []), dt, [.5-keys[i//2] if first else keys[i//2]]) for i in range(30)]
        yield graph_steps(native, [(0, 5), (.175, 10)], frames, [0, .125, .2, .25, .3, 0],
                          seconds=duration, mode=mode, flags=[0]*4, sync=shapes, nested=spec, tree=tree)


def shared_controls(native, cuts=False):
    """Two live parents may appear in either order around one clip record."""
    for slot, flags, master, first, dt, markers, duration, mode in itertools.product(
            (0, 1), (16, 17), (-1, 0, 1), (0, 1), (.0625, 1/30), (0, 2), (0, .1875), (1, 2, 3)):
        if not duration and mode != 1:
            continue
        tree = dict(groups=[[1, 3]], states=[0, -1, 2, 3, 4, 5], blendFlags=flags, initial=[0])
        config = dict(master=master, event=16, fade=False, machineKey=slot, masks=[.25, .75], sharedControl=True)
        spec = dict(target=-1, guard=-1, event=4, seconds=duration, childFade=False,
                    wrapper=None, timers=None, arm=True, parallel=config,
                    machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
        shapes = [(d, r, [(0, .125), (1, d*.675)][:markers]) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
        events = {1: [1], 20: [4]}
        if cuts:
            config["controlCuts"] = True
            config["event"] = 2 if first else 16
            events.update({5: [2], 6: [16], 7: [2], 10: [16], 12: [2, 16], 13: [16, 2],
                           15: [16], 17: [2], 19: [16], 21: [2]})
        keys = [0, 0, .125, .375, .5, 0, .25, .5, .125, 0, .25, .5, 0, .375, .25]
        frames = [(events.get(i, []), dt, [.5-keys[i//2] if first else keys[i//2]]) for i in range(30)]
        yield graph_steps(native, [(0, 5), (.175, 10)], frames, [0, .125, .2, .25, .3, 0],
                          seconds=duration, mode=mode, flags=[0]*4, sync=shapes, nested=spec, tree=tree)


def control_cuts(native):
    yield from shared_controls(native, cuts=True)


def arm_entries(native):
    """Slot one owns the nested target even when it has not activated."""
    for slot, flags, seed, first, target, guard in itertools.product(
            (0, 1), (16, 17), (0, 1973, 0x92afd603), (0, .25, .5), (-1, 32), (0, 22, 32)):
        tree = dict(groups=[[1, 3]], states=[0, -1, 2, 3, 4, 5], blendFlags=flags, initial=[0])
        config = dict(master=-1, event=16, fade=False, machineKey=slot, masks=[.25, .75],
                      seed=seed, probability=.75)
        spec = dict(target=target, guard=guard, event=4, seconds=0, childFade=False,
                    wrapper=None, timers=None, arm=True, parallel=config,
                    machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
        shapes = [(d, r, []) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
        events = {1: [1], 2: [4], 3: [3], 4: [1], 7: [4], 8: [3], 9: [1],
                  12: [2, 16], 14: [4], 15: [3], 16: [1], 18: [4]}
        keys = [0, first, first, 0, 0, .25, 0, 0, .25, .5, 0, .25, .25, 0, 0, 0, first, .25, .25, 0]
        frames = [(events.get(i, []), .0625, [key]) for i, key in enumerate(keys)]
        yield graph_steps(native, [], frames, [0, .125, .2, .25, .3, 0],
                          seconds=0, mode=1, flags=[0]*4, sync=shapes, nested=spec, tree=tree)


def split_machines(native, unwrap=False):
    """Keep the live machine when its direct synchronized edge drops out."""
    for dt, markers, seconds, mode, fade, target, phase in itertools.product(
            (.0625, 1/30), (0, 2), (0, .25), (1, 2, 3), (False, True), (-1, 32), range(3)):
        if not seconds and (fade or mode != 1):
            continue
        if unwrap and not seconds:
            continue
        tree = dict(groups=[[1, 3]], states=[0, -1, 2, 3, 4, 5], blendFlags=17, initial=[0])
        config = dict(master=-1, event=16, fade=fade, mixed=True, split=True, masks=[.25, .75])
        spec = dict(target=target, guard=-1, event=4, seconds=seconds, childFade=fade,
                    wrapper=None, timers=None, arm=True, parallel=config,
                    machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
        shapes = [(d, r, [(0, .125), (1, d*.675)][:markers]) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
        events = {1: [1], 6: [2], 17: [2], 21: [4]}
        speeds = [0, .375, 1, .625, 0, 1, 0, .25]
        cues = [(0, 5), (.175, 10)]
        if unwrap:
            config["unwrap"] = 0
            events = {1: [1], 17: [2], 26: [3]}
            if phase == 0:
                events[12] = [4]
            else:
                # An authored cue on the child reaches the second FIFO.
                cues.append((.625, 3 if target == -1 else 2))
                if phase == 2:
                    speeds = [.375]*8
        frames = [(events.get(i, []), dt, [speeds[(phase+i//2)%len(speeds)]]) for i in range(31)]
        yield graph_steps(native, cues, frames, [0, .125, .2, .25, .3, 0],
                          seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, nested=spec, tree=tree)


def tree_bypasses(native):
    """Keep the live tree when a transition bypasses its outer modifier."""
    for flags, slot, duration, dt, mode, fade, phase, user_data in itertools.product(
            (0, 1, 4, 9, 16, 17), (0, 1), (None, 0, .1875), (.0625, 1/30), (1, 2, 3),
            (False, True), (0, 1), (0, 2)):
        if slot and not flags & 16:
            continue
        tree = dict(groups=[[1, 3]], states=[0, -1, 2, 3, 4, 5], blendFlags=flags, initial=[0])
        config = dict(master=-1, event=16, fade=fade, mixed=True, masks=[.25, .75], world=1,
                      unwrap=duration, userData=user_data)
        if flags & 16:
            config.update(machineKey=slot, masks=[])
        spec = dict(target=-1, guard=-1, event=4, seconds=.25, childFade=fade,
                    wrapper=None, timers=None, arm=True, parallel=config,
                    machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
        shapes = [(d, r, [(0, .125), (1, d*.675)][:phase*2]) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
        events = {1: [1], 12: [4], 13: [2], 22: [2], 26: [3]}
        speeds = [0, .125, .5, .375, .25, 0, .375, .5]
        frames = [(events.get(i, []), dt, [speeds[(phase+i//2)%8]] if flags & 16 else []) for i in range(31)]
        yield graph_steps(native, [(0, 5), (.175, 10)], frames, [0, .125, .2, .25, .3, 0],
                          seconds=.25, mode=mode, flags=[0]*4, sync=shapes, nested=spec, tree=tree)


def switch_clips(native):
    """A default machine and a selected overlay independently reach one clip."""
    native.u.mem_map(COMMON-16, 12288)
    try:
        for path, turn, dt, seconds, mode, mask in itertools.product(
                ("direct", "selector"), (None, 1), (1/30, .0625), (0, .25), (1, 2, 3), (0, .75, 1)):
            if not seconds and mode != 1:
                continue
            tree = dict(groups=[[1, 3]], states=[0, -1, 2, 3, 4, 5], blendFlags=0, initial=[0])
            config = dict(master=-1, event=16, fade=False, switch=mask, switchClip=path)
            if turn is not None:
                config["turnSlot"] = turn
            spec = dict(target=-1, guard=-1, event=4, seconds=seconds, childFade=False,
                        wrapper=None, timers=None, arm=True, parallel=config,
                        machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
            shapes = [(d, r, []) for d, r in (
                (1, 1), (.625, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
            events = {1: [1], 21: [4]}
            frames = [(events.get(i, []), dt, []) for i in range(32)]
            yield graph_steps(native, [(.175, 40), (.35, 50)], frames, [0, .125, .2, .25, .3, 0],
                              seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, nested=spec, tree=tree, trace_modes=True)
    finally:
        native.u.mem_unmap(COMMON-16, 12288)


def parallel_arms(native, shared=False, switch=False, default_turn=False, mixed=False, latch=False, direct=False,
                  hands=False, inner=False, alias=False, clip_sibling=False, borrow_group=False, turn_slot=None,
                  keep_active=False, contributor=None, clip_first=False):
    """A machine with a second machine or clip under a fixed blender or bone switch."""
    for master, dt, markers, seconds, mode, fade, simultaneous in itertools.product(
            (-1, 0, 1) if contributor is not None else (-1, 0),
            (.0625, 1/30), (0, 2), (0, .25), (1, 2, 3), (False, True), (False, True)):
        if not seconds and (fade or mode != 1):
            continue
        tree = dict(groups=[[1, 3]], states=[0, -1, 2, 3, 4, 5], blendFlags=int(master == 0), initial=[0])
        if keep_active:
            if contributor is None and master != -1:
                continue
            tree["blendFlags"] = 8
        spec = dict(target=32 if markers else -1, guard=22 if markers else -1, event=4, seconds=seconds, childFade=fade,
                    wrapper=None, timers=None, arm=True, parallel=dict(master=master, event=2 if simultaneous else 16, fade=fade),
                    machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
        spec["parallel"]["masks"] = [.25, .75] if simultaneous else [1, 0] if markers else [0, 1]
        if inner:
            if master != -1:
                continue
            spec["parallel"]["innerWeight"] = .375 if mixed else 0
        if switch:
            tree["blendFlags"] = 0
            spec["parallel"].update(master=-1, switch=0 if master == -1 else .25)
            if turn_slot is not None:
                spec["parallel"]["turnSlot"] = turn_slot
            del spec["parallel"]["masks"]
        shapes = [(d, r, [(0, .125), (1, d*.675)][:markers]) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
        events = {1: [1], 3: [2], 5: [16], 14: [4], 15: [2], 16: [16]}
        if mixed:
            assert not shared and not default_turn
            spec["parallel"]["mixed"] = True
            if not switch:
                spec["parallel"]["world"] = int(not simultaneous)
                if latch:
                    spec["parallel"]["latch"] = simultaneous
            events = {1: [1], 5: [2], 15: [4]}
            if simultaneous:
                events[13] = [2]
        elif default_turn:
            assert switch and not shared
            spec.update(target=-1, guard=-1, childFade=False)
            spec["parallel"].update(shared=True, defaultTurn=True, event=16)
            if direct:
                spec["parallel"]["directDefault"] = True
            events = {1: [1], 5: [16], 15: [4]}
            if simultaneous:
                events[10] = [16]
        elif borrow_group:
            assert inner and not mixed
            spec.update(target=-1, guard=-1)
            spec["parallel"].update(borrowGroup=True, timedGroup=simultaneous,
                                    innerWeight=.375 if markers else 0, event=16, fade=False)
            events = {1: [1], 5: [2], 15: [4]}
        elif clip_sibling:
            if master != -1:
                continue
            spec.update(target=-1, guard=-1)
            spec["parallel"].update(clipSibling="selector" if fade else "direct", event=16, fade=False)
            events = {1: [1], 15: [4]}
            if simultaneous:
                events[10] = [16]
        elif shared:
            spec.update(target=-1, guard=-1)
            spec["parallel"].update(shared=True, event=16, fade=False)
            if direct:
                spec["parallel"]["directSibling"] = True
            events = {1: [1], 5: [2], 15: [4]}
            if simultaneous:
                events[10] = [16]
        if contributor is not None:
            assert keep_active and (mixed or not clip_first)
            spec["parallel"].update(contributor=contributor, clipFirst=clip_first, masks=[])
        frames = [(events.get(i, []), dt, []) for i in range(25)]
        if alias:
            assert mixed and latch
            if master != -1:
                continue
            spec["parallel"]["alias"] = "nested" if simultaneous else "direct"
            for i, (_, _, values) in enumerate(frames):
                values.append((0, .375, 1, 0)[(i//2) % 4])
        if hands:
            assert switch and mixed
            spec["parallel"]["hands"] = "override"
            for i, (_, _, values) in enumerate(frames):
                values.extend([(i//2)%3, (i//3)%2])
        # At 30 Hz the second event precedes retirement of the first fade.
        if latch:
            for clone, flags in itertools.product((False, True), (0, 2)):
                variant = dict(spec, parallel=dict(spec["parallel"], clone=clone, userData=flags))
                yield graph_steps(native, [(0, 5), (.175, 10)], frames, [0, .125, .2, .25, .3, 0],
                                  seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, nested=variant, tree=tree)
            continue
        for reentry in range(4) if default_turn and simultaneous and fade and dt < .05 else (0,):
            yield graph_steps(native, [(0, 5), (.175, 10)], frames, [0, .125, .2, .25, .3, 0],
                              seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, nested=spec, tree=tree,
                              reentry=reentry, trace_modes=default_turn)


def timed_wrappers(native, paths=None):
    """Two descriptor paths to one wrapper, including nested synchronization."""
    for (flags, inner), dt, markers, duration, mode, clone in itertools.product(
            ((1, None), (4, None), (9, None), (0, 1), (1, 1), (4, 1), (9, 1), (1, 0)),
            (.0625, 1/30), (0, 2), (0, .1875), (1, 2, 3), (False, True)):
        if not duration and mode != 1:
            continue
        if paths and inner is not None:
            continue
        tree = dict(groups=[[1, 3]], states=[0, -1, 2, 3, 4, 5], blendFlags=flags, initial=[0])
        config = dict(master=-1, event=16, fade=False, mixed=True, masks=[.25, .75], world=1,
                      alias="direct" if inner is None else "nested", latch=bool(markers),
                      clone=clone, userData=0, innerFlags=inner or 0)
        if paths:
            config["paths"] = paths
        spec = dict(target=32 if markers else -1, guard=-1, event=4, seconds=duration, childFade=False,
                    wrapper=None, timers=None, arm=True, parallel=config,
                    machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
        shapes = [(d, r, [(0, .125), (1, d*.675)][:markers]) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
        events = {1: [1], 5: [2], 13: [2], 16: [4]}
        frames = [(events.get(i, []), dt, [(0, .375, 1, 0)[(i//2) % 4]]) for i in range(25)]
        yield graph_steps(native, [(0, 5), (.175, 10)], frames, [0, .125, .2, .25, .3, 0],
                          seconds=duration, mode=mode, flags=[0]*4, sync=shapes, nested=spec, tree=tree)


def wrapper_paths(native):
    """Direct and wrapped paths to one machine, or two different wrappers."""
    for endpoints in ("bareFirst", "wrappedFirst", "both"):
        yield from timed_wrappers(native, endpoints)


def zero_arms(native):
    """Keep both descriptors live; only one supplies pose and world."""
    for mixed, first in ((False, False), (True, False), (True, True)):
        for contributor in range(2):
            yield from parallel_arms(native, mixed=mixed, keep_active=True,
                                     contributor=contributor, clip_first=first)


def clip_handoffs(native):
    """The first selector leaves a clip playing in the second arm, then returns."""
    for dormant, dt, marked, duration, mode in itertools.product(
            (False, True), (1/30, .0625), (False, True), (None, 0, .25), (1, 2, 3)):
        if duration is None and mode != 1:
            continue
        config = dict(master=-1, event=16, fade=False, clipSibling="handoff", masks=[.25, .75],
                      duration=duration or 0, dormant=dormant)
        spec = dict(target=-1, guard=-1, event=4, seconds=.25, childFade=duration is not None, wrapper=None,
                    timers=None, arm=True, parallel=config, machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
        tree = dict(groups=[[1, 3]], states=[0, -1, 2, 3, 4, 5], blendFlags=0, initial=[0])
        shapes = [(d, r, [(0, .125), (1, d*.675)] if marked else []) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
        events = {1: [1], 10: [2], 22: [2], 34: [4]}
        frames = [(events.get(i, []), dt, []) for i in range(43)]
        yield graph_steps(native, [(0, 5), (.175, 10), (.45, 25), (.8, 35)], frames, [0, .125, .2, .25, .3, 0],
                          seconds=.25, mode=mode, flags=[0]*4, sync=shapes, nested=spec, tree=tree)


def common_pairs(native):
    """Two independent parents change between the same two state machines."""
    native.u.mem_map(COMMON-16, 8192)
    try:
        for mode, dt, marked, (first, second) in itertools.product(
                (1, 2), (1/30, .0625), (False, True), ((0, 0), (.25, .25), (.125, .25), (.25, .125))):
            if not first and mode != 1:
                continue
            config = dict(master=-1, event=16, fade=bool(first), common="pair", first=first, second=second,
                          masks=[.25, .75])
            spec = dict(target=-1, guard=-1, event=4, seconds=.25, childFade=bool(first), wrapper=None,
                        timers=None, arm=True, parallel=config, machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
            tree = dict(groups=[[1, 3]], states=[0, -1, 2, 3, 4, 5], blendFlags=0, initial=[0])
            shapes = [(d, r, [(0, .125), (1, d*.675)] if marked else []) for d, r in (
                (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
            events = {1: [1], 10: [16], 20: [18], 23: [17], 34: [4]}
            frames = [(events.get(i, []), dt, []) for i in range(42)]
            yield graph_steps(native, [(0, 5), (.175, 10)], frames, [0, .125, .2, .25, .3, 0],
                              seconds=.25, mode=mode, flags=[0]*4, sync=shapes, nested=spec, tree=tree)
    finally:
        native.u.mem_unmap(COMMON-16, 8192)


def common_child(native, branch_exit=False):
    """Body and camera both point directly at one nested state machine."""
    native.u.mem_map(COMMON-16, 4096)
    try:
        for dt, marked, seconds, mode, fade, layout in itertools.product(
                (1/30, .0625), (False, True), (0, .25), (1, 2, 3), (False, True), range(4)):
            if not seconds and (fade or mode != 1):
                continue
            config = dict(master=0 if layout == 3 else -1, event=16, fade=fade, common=True)
            if branch_exit:
                if layout != 2 or mode != 1:
                    continue
                config["branchExit"] = True
            if layout < 2:
                config["switch"] = layout
            else:
                config["masks"] = [.25, .75]
            spec = dict(target=-1, guard=-1, event=4, seconds=seconds, childFade=False, wrapper=None, timers=None,
                        arm=True, parallel=config, machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
            tree = dict(groups=[[1, 3]], states=[0, -1, 2, 3, 4, 5], blendFlags=int(layout == 3), initial=[0])
            shapes = [(d, r, [(0, .125), (1, d*.675)] if marked else []) for d, r in (
                (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
            events = {1: [1], 5: [17], 15: [4]}
            if branch_exit:
                events = {1: [1], 10: [16], 12: [17], 21: [4]}
            frames = [(events.get(i, []), dt, []) for i in range(25)]
            yield graph_steps(native, [(0, 5), (.175, 10)], frames, [0, .125, .2, .25, .3, 0],
                              seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, nested=spec, tree=tree)
    finally:
        native.u.mem_unmap(COMMON-16, 4096)


def deferred_states(native):
    """Compare old state publication with live target clocks on both levels."""
    for level, dt, mode, sync, forced, delivery in itertools.product(
            ("root", "child"), (1/30, .0625), (1, 2, 3), (False, True), (False, True),
            ("before", "after", "repeat")):
        if delivery == "repeat" and forced:
            continue
        spec = dict(target=32 if forced and level == "root" else -1, guard=-1, event=4,
                    seconds=.25, childFade=True, wrapper=None, timers=None, deferState=level,
                    machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
        shapes = [(d, r, [(0, .125), (1, d*.675)]) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (1.7, .85))]
        events = {1: [1]}
        if level == "child":
            spec["grand"] = dict(event=16, guard=-1, target=32 if forced else -1, fade=False)
            events.update({23: [2], 34: [4]})
            flags = [0, 0, 0, 2*sync]
            cue = 1
        else:
            shapes.pop()
            flags = [2*sync, 2*sync, 0, 0]
            cue = 2 if forced else 3
        if delivery != "after":
            events[12] = [2 if level == "child" else 4]
        if delivery == "repeat":
            events[25 if level == "child" else 3] = [2 if level == "child" else 1]
        frames = [(events.get(i, []), dt) for i in range(44)]
        yield graph_steps(native, [(.45 if level == "child" else .625, cue if delivery == "after" else 40), (.75, 50)],
                          frames, [0, .125, .2, .25, .3][:len(shapes)], seconds=.25,
                          mode=mode, flags=flags, sync=shapes, nested=spec, trace_modes=True)


def child_clip_reentry(native):
    """Re-enter one child control through a local or wildcard edge."""
    for wildcard, dt, loop, mode, (fade, effect, synced), cue in itertools.product(
            (False, True), (1/30, .0625), (False, True), (1, 2, 3),
            [(False, 0, False)] + list(itertools.product([True], range(4), (False, True))), (False, True)):
        if not fade and mode != 1:
            continue
        spec = dict(target=-1, guard=-1, event=4, seconds=.25, childFade=fade,
                    wrapper=None, timers=None, repeatClip=wildcard,
                    machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
        shapes = [(d, r, [(0, .125), (1, d*.675)]) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1))]
        events = {1: [1], 24: [4]}
        if not cue:
            events.update({11: [2], 13: [2], 16: [2]})
        frames = [(events.get(i, []), dt) for i in range(33)]
        yield graph_steps(native, [(.45, 1 if cue else 40), (.5, 50)], frames, [0, .125, .2, .25],
                          seconds=.25, mode=mode, flags=[0, 0, 0, 2*synced], sync=shapes, nested=spec,
                          trace_modes=True, reentry=effect, loop=loop)


def machine_reentry(native):
    """AF3790 marks active machines. AF7C22 consumes even an ignored forced index."""
    shapes = [(d, r, [(0, .125), (1, d*.675)]) for d, r in (
        (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1))]
    layouts = (range(3), (0, 1, 2, 11, 12), (*range(11), 13), range(11))
    for mode, dt, loop, (effect, route) in itertools.product(
            range(3), (1/30, .0625), (False, True),
            [(effect, route) for effect, routes in enumerate(layouts) for route in routes]):
        # With one event for both levels the child can start an effect
        # before the parent effect visits its already active descendants.
        together = route in (1, 2, 6, 7)
        target = (-1, 32, 32, 22, 32, 32, -1, 22, 32, -1, -1, 32, 32, 32)[route]
        event = 2 if together else 4
        spec = dict(target=-1, guard=-1, event=event, seconds=.25, childFade=route in (2, 5, 7, 10, 13),
                    wrapper=None, timers=None, self=target, missing=route == 8,
                    machineWords=dict(fields=["isActive", "currentStateId"], mode=mode))
        events = {1: [1], 11: [event]}
        if route in (9, 10, 13):
            events[10] = [2]
        if route in (11, 12):
            # Continue leaves +FC pending until a subsequent Blend. A
            # second forced destination overwrites the previous index.
            events[19] = [7]
            spec["later"] = -1 if route == 11 else 22
        frames = [(events.get(i, []), dt) for i in range(24)]
        yield graph_steps(native, [(.35, 40), (.5, 50)], frames, [0, .125, .2, .25],
                          seconds=.25, mode=1, flags=[0]*4, sync=shapes[:4], nested=spec,
                          trace_modes=True, reentry=effect, loop=loop)
    # Clip 1 adds one to the cue ID. Self entry now occurs in the
    # post-update pass; a blend consumes the index on the next update.
    for mode, dt, effect, inner in itertools.product(range(3), (1/30, .0625), (2, 3), (False, True)):
        spec = dict(target=-1, guard=-1, event=4, seconds=.25, childFade=inner,
                    wrapper=None, timers=None, self=32, missing=False,
                    machineWords=dict(fields=["isActive", "currentStateId"], mode=mode))
        frames = [([1] if i == 1 else [], dt) for i in range(24)]
        yield graph_steps(native, [(.45, 3)], frames, [0, .125, .2, .25],
                          seconds=.25, mode=1, flags=[0]*4, sync=shapes[:4], nested=spec,
                          trace_modes=True, reentry=effect, loop=True)
    # A parent re-enters the stance machine while the stance changes.
    # Both blenders reach the same grandchild, and optionally the same clip.
    for dt, same, inner, mode, simultaneous in itertools.product(
            (1/30, .0625), (False, True), (False, True), (1, 2, 3), (False, True)):
        spec = dict(target=-1, guard=-1, event=2, seconds=.25, childFade=True,
                    wrapper=None, timers=None, self=32, missing=False,
                    grand=dict(guard=-1, target=-1, event=2 if simultaneous else 5, fade=inner, pairs=True))
        tree = dict(groups=[[1, 3], [1, 3 if same else 2]], states=[0, -1, -2, 3, 4],
                    blendFlags=0, initial=[0, 0])
        events = {1: [1], 11: [2], 22: [5]}
        frames = [(events.get(i, []), dt, [0, 0]) for i in range(32)]
        yield graph_steps(native, [(.35, 40), (.5, 50)], frames, [0, .125, .2, .25, .3],
                          seconds=.25, mode=mode, flags=[0]*4, sync=shapes, nested=spec,
                          trace_modes=True, reentry=3, tree=tree)


def machine_wrappers(native):
    """Direct -> wrapped -> direct with a running child state machine."""
    shapes = [(d, r, [(0, .125), (1, d*.675)]) for d, r in (
        (1, 1), (1.2, .75), (1.375, 1.3), (2, 1))]
    for reverse, mode, dt, seconds, clone, flags, reentry, concurrent, enabled in itertools.product(
            (False, True), (1, 2, 3), (1/30, .0625), (0, .1875), (False, True), (0, 2), (0, 1, 3),
            (False, True), (False, True)):
        if not seconds and (mode != 1 or reentry):
            continue
        if not enabled and (not clone or flags != 2):
            continue
        spec = dict(target=-1, guard=-1, event=2 if concurrent else 4, seconds=seconds, childFade=False,
                    wrapper=None, timers=None, machineWrapper=dict(reverse=reverse, clone=clone, userData=flags,
                                                                  concurrent=concurrent, enabled=enabled),
                    machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
        events = {1: [1], 8: [2], 11: [4], 13: [2], 20: [2], 24: [3], 26: [2]}
        if concurrent:
            events = {1: [1], 11: [2], 24: [2]}
        frames = [(events.get(i, []), dt) for i in range(37)]
        yield graph_steps(native, [(.35, 40), (.5, 50), (.625, 85)], frames, [0, .125, .2, .25],
                          seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, nested=spec,
                          trace_modes=True, reentry=reentry)

    # An outer self edge forces the state already selected by the child.
    # The grandchild appears on both sides of that child's live effect.
    for mode, dt, seconds, enabled, event in itertools.product(
            (1, 2, 3), (1/30, .0625), (.1875, .4), (False, True), (2, 8)):
        spec = dict(target=-1, guard=-1, event=2, seconds=seconds, childFade=True,
                    wrapper=None, timers=None, self=32, missing=False,
                    grand=dict(guard=-1, target=-1, event=event, fade=False),
                    machineWrapper=dict(clone=True, userData=2, enabled=enabled),
                    machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
        events = {1: [1], 16: [2], 31: [3]}
        frames = [(events.get(i, []), dt) for i in range(46)]
        yield graph_steps(native, [(.35, 40), (.5, 50)], frames, [0, .125, .2, .25, .1],
                          seconds=seconds, mode=mode, flags=[0]*4, sync=shapes+[(1.45, .8, [])],
                          nested=spec, trace_modes=True, reentry=3)


def machine_bridges(native):
    """Direct machine -> masked machine pair -> direct machine."""
    for reverse, mode, dt, seconds, timer, bound, child_fade in itertools.product(
            (False, True), (1, 2, 3), (1/30, .0625), (0, .1875), ("none", "notify", "drive"),
            (False, True), (False, True)):
        if not seconds and (mode != 1 or bound or child_fade):
            continue
        tree = dict(groups=[[1, 3]], states=[0, -1, 2, 3, 4, 5], blendFlags=0, initial=[0])
        bridge = dict(timer=timer != "none", reverse=reverse, bound=bound,
                      signal=4 if timer == "drive" else 71, alarm=.3125)
        config = dict(master=-1, event=16, fade=child_fade, masks=[.25, .75], bridge=bridge)
        spec = dict(target=-1, guard=-1, event=4, seconds=seconds, childFade=child_fade,
                    wrapper=None, timers=None, arm=True, parallel=config,
                    machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
        shapes = [(d, r, [(0, .125), (1, d*.675)]) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
        events = {1: [1], 9: [2], 11: [4], 13: [2], 19: [16], 24: [3], 25: [2]}
        if timer == "drive":
            events = {1: [1], 13: [2], 17: [16], 22: [3], 24: [2]}
        frames = [(events.get(i, []), dt, [.25 if i % 12 < 6 else .1875] if bound else []) for i in range(46)]
        test = graph_steps(native, [(.35, 40), (.5, 50), (.625, 85)], frames, [0, .125, .2, .25, .3, 0],
                           seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, nested=spec, tree=tree,
                           trace_modes=True)
        if timer == "drive":
            assert sum(4 in row[5] and row[0] == 2 for row in test["rows"]) == 2
        yield test


def mixed_bridges(native, outer=False, deep=False):
    """Direct machine -> fixed machine and clip in either order -> same machine."""
    for reverse, mode, dt, (seconds, duration, reentry), fade in itertools.product(
            (False, True), (1, 2, 3), (1/30, .0625), ((0, 0, 0), (.1875, 0, 3),
            (.1875, .1875, 0), (.1875, .1875, 3)), (False, True)):
        if not seconds and (mode != 1 or fade):
            continue
        tree = dict(groups=[[1, 3]], states=[0, -1, 2, 3, 4, 5], blendFlags=0, initial=[0])
        bridge = dict(timer=False, reverse=reverse, bound=False, mixed=True, duration=duration, reentry=reentry)
        if outer:
            bridge["outer"] = True
            if deep:
                bridge["deep"] = True
        config = dict(master=-1, event=16, fade=False, masks=[.25, .75], bridge=bridge, mixed=True, world=1)
        spec = dict(target=-1, guard=-1, event=4, seconds=seconds, childFade=fade,
                    wrapper=None, timers=None, arm=True, parallel=config,
                    machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
        shapes = [(d, r, [(0, .125), (1, d*.675)]) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
        events = {1: [1], 9: [2], 11: [4], 13: [2], 24: [3], 25: [2]}
        if deep:
            events = {1: [1], 8: [17], 11: [4], 13: [17], 19: [2], 24: [3]}
        frames = [(events.get(i, []), dt, []) for i in range(36)]
        yield graph_steps(native, [(.35, 40), (.5, 50), (.625, 85)], frames, [0, .125, .2, .25, .3, 0],
                          seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, nested=spec, tree=tree,
                          trace_modes=True)


def outer_bridges(native):
    """Exit an independent pair through its parent into the already active machine."""
    native.u.mem_map(COMMON-16, 4096)
    try:
        yield from mixed_bridges(native, outer=True)
        yield from mixed_bridges(native, outer=True, deep=True)
    finally:
        native.u.mem_unmap(COMMON-16, 4096)


def clip_bridges(native):
    """Keep the loop when an effect bypasses and then restores its parent machine."""
    native.u.mem_map(COMMON-16, 4096)
    try:
        for layout, dt, mode, seconds, bound, fade in itertools.product(
                ("first", "last", "third"), (1/30, .0625), (1, 2, 3), (0, .1875), (False, True), (False, True)):
            if not seconds and (mode != 1 or bound or fade):
                continue
            extra = layout == "third"
            tree = dict(groups=[[1, 3, 5] if extra else [1, 3]], states=[0, -1, 2, 3, 4, 5], blendFlags=0, initial=[0])
            bridge = dict(timer=False, reverse=layout == "first", bound=bound, mixed=True, duration=seconds,
                          reentry=0, outer=True, clip=True, extra=extra)
            config = dict(master=-1, event=16, fade=False, masks=[.25, .75, .5] if extra else [.25, .75],
                          bridge=bridge, mixed=True, world=0)
            spec = dict(target=-1, guard=-1, event=4, seconds=seconds, childFade=fade,
                        wrapper=None, timers=None, arm=True, parallel=config,
                        machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
            shapes = [(d, r, []) for d, r in (
                (1, 1), (1.2, .75), (1.375, 1.3), (.625, 1), (.875, 1.1), (1.5, .9))]
            events = {1: [1], 9: [2], 11: [4], 13: [17], 24: [3], 25: [2], 28: [17]}
            frames = [(events.get(i, []), dt, [.25 if i % 12 < 6 else .1875] if bound else []) for i in range(40)]
            yield graph_steps(native, [(.35, 40), (.5, 50), (.6, 85)], frames, [0, .125, .2, .25, .3, 0],
                              seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, nested=spec, tree=tree,
                              trace_modes=True)
    finally:
        native.u.mem_unmap(COMMON-16, 4096)


def transferred_arms(native):
    """Keep the locomotion machine alive as the stance and mask change."""
    for direction, dt, seconds, mode, fade, target, same in itertools.product(
            ("in", "out", "both", "direct"), (1/30, .0625), (0, .25), (1, 2, 3), (False, True), (-1, 32), (False, True)):
        if not seconds and (mode != 1 or fade):
            continue
        tree = dict(groups=[[1, 3], [1, 3 if same else 4]], states=[0, -1, 2, 3, 4, -2],
                    blendFlags=0, initial=[0, 0])
        config = dict(master=-1, event=16, fade=False, mixed=True, world=.5,
                      masks=[.25, .75], latch=False, clone=False, userData=2, transfer=direction)
        spec = dict(target=target, guard=-1, event=4, seconds=seconds, childFade=fade,
                    wrapper=None, timers=None, arm=True, parallel=config,
                    machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
        shapes = [(d, r, [(0, .125), (1, d*.675)]) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
        events = {1: [1], 9: [2], 11: [4], 13: [2], 22: [2], 32: [3]}
        frames = [(events.get(i, []), dt, []) for i in range(42)]
        for event in (4, 2):
            if event == 2:
                # The child commits first, then the parent re-enters
                # the child's newly selected state during a fade.
                frames = frames.copy()
                frames[9], frames[11] = ([], dt, []), ([2], dt, [])
            yield graph_steps(native, [(.35, 40), (.5, 50), (.625, 85)], frames, [0, .125, .2, .25, .3, 0],
                              seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, nested=dict(spec, event=event), tree=tree,
                              trace_modes=True, reentry=3)


def reparented_machines(native):
    native.u.mem_map(COMMON-16, 4096)
    try:
        for paths, mode, dt, seconds, middle, concurrent, bound in itertools.product(
                ([0, 0], [1, 1], [1, 2], [0, 1], [1, 0]), (1, 2, 3), (1/30, .0625), (0, .25),
                (False, True), (False, True), (False, True)):
            if not seconds and (mode != 1 or middle or bound):
                continue
            spec = dict(target=-1, guard=-1, event=4, seconds=seconds, childFade=False,
                        sibling=dict(event=16, guard=-1, target=-1, fade=False), wrapper=None, timers=None,
                        reparent=dict(paths=paths, middle=middle, bound=bound),
                        machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
            shapes = [(d, r, [(0, .125), (1, .7*d)]) for d, r in (
                (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
            events = {1: [1], 12: [4], 15: [18], 24: [18], 30: [3]}
            if middle:
                events[13] = [9]
            if concurrent:
                spec["event"] = 18
                events[12] = [18]
            frames = [(events.get(i, []), dt, [.1875 if i >= 15 else .25]) if bound else
                      (events.get(i, []), dt) for i in range(40)]
            sample = graph_steps(native, [(.35, 40), (.5, 50)], frames, [0, .125, .2, .25, .3, .05],
                                 seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, nested=spec, trace_modes=True)
            overlap = [row[14][5][3] for row in sample["rows"] if all(row[14][0])]
            assert bool(overlap) == bool(seconds) and all(link[2] == (mode == 2) for link in overlap)
            yield sample
    finally:
        native.u.mem_unmap(COMMON-16, 4096)


def parent_cuts(native, returning=False, exchange=False):
    """A parent changes state while an independent effect still visits both paths."""
    native.u.mem_map(COMMON-16, 4096)
    try:
        for paths, mode, dt, cut, bound in itertools.product(
                ([0, 0], [1, 1], [1, 2], [0, 1], [1, 0]), (1, 2, 3), (1/30, .0625),
                ("old", "new") if exchange else ("old", "new", "both", "oldNew", "newOld"), (False, True)):
            spec = dict(target=-1, guard=-1, event=4, seconds=.25, childFade=False,
                        sibling=dict(event=2 if cut == "both" else 16, guard=-1, target=-1, fade=False),
                        wrapper=None, timers=None, reparent=dict(paths=paths, middle=False, bound=bound, parentCuts=cut),
                        machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
            shapes = [(d, r, [(0, .125), (1, .7*d)]) for d, r in (
                (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
            events = {1: [1], 9: [18], 12: [4], 13: [16 if cut in ("new", "newOld") else 2],
                      15: [18], 24: [18], 27: [3]}
            if cut in ("oldNew", "newOld"):
                events[14] = [16 if cut == "oldNew" else 2]
            if returning:
                spec["reparent"]["rejoin"] = True
                if cut in ("oldNew", "newOld"):
                    events[14] += events[13] + events[14]
                else:
                    events[14] = events[13]
            if exchange:
                spec["reparent"]["exchange"] = True
                first, second = (2, 16) if cut == "old" else (16, 2)
                # Identity-mapped fixture nodes are restored between frames.
                # Double exchange before the effect's retirement frame.
                events[14] = [second, 18, first]
                events[15] = [second]
                events[16] = [first]
            frames = [(events.get(i, []), dt, [.1875 if i >= 15 else .25]) if bound else
                      (events.get(i, []), dt) for i in range(37)]
            yield graph_steps(native, [(.35, 40), (.5, 50)], frames, [0, .125, .2, .25, .3, .05],
                              seconds=.25, mode=mode, flags=[0]*4, sync=shapes, nested=spec, trace_modes=True)
    finally:
        native.u.mem_unmap(COMMON-16, 4096)


def parent_returns(native):
    yield from parent_cuts(native, returning=True)


def parent_exchanges(native):
    yield from parent_cuts(native, exchange=True)


def reparent_arms(native, direct=False):
    """A fixed blender and a chain of machines reach one saved generator."""
    native.u.mem_map(COMMON-16, 12288)
    try:
        for wrapped, first, deep, mode, dt, seconds, concurrent in itertools.product(
                (False, True), (False, True), (False, True), (1, 2, 3), (1/30, .0625), (0, .25), (False, True)):
            if not seconds and mode != 1:
                continue
            if direct and (deep or not wrapped):
                continue
            event = 18 if concurrent else 4
            spec = dict(target=-1, guard=-1, event=event, seconds=seconds, childFade=False,
                        sibling=dict(event=16, guard=-1, target=-1, fade=False), wrapper=None, timers=None,
                        reparent=dict(paths=[int(wrapped)]*2, middle=False, bound=False, arm=dict(first=first, deep=deep)),
                        machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
            if direct:
                spec["reparent"]["arm"]["direct"] = True
            shapes = [(d, r, []) for d, r in (
                (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
            events = {1: [1], 12: [event], 15: [18], 24: [18], 30: [3]}
            frames = [(events.get(i, []), dt) for i in range(40)]
            sample = graph_steps(native, [(.35, 40), (.5, 50)], frames, [0, .125, .2, .25, .3, .05],
                                 seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, nested=spec, trace_modes=True)
            overlap = [row[14][5][3] for row in sample["rows"] if row[0] == 2 and row[14][0][0]]
            assert bool(overlap) == bool(seconds) and all(link[2] == (mode == (3 if direct else 2)) for link in overlap)
            yield sample
    finally:
        native.u.mem_unmap(COMMON-16, 12288)


def reparent_entries(native):
    """The outer self effect forces the new parent while both paths reach one child."""
    native.u.mem_map(COMMON-16, 8192)
    try:
        for paths, mode, dt, seconds, trigger in itertools.product(
                ([0, 0], [1, 1], [1, 2], [0, 1], [1, 0]), (1, 2, 3), (1/30, .0625), (.1875, .4), (2, 18)):
            spec = dict(target=-1, guard=-1, event=2, seconds=seconds, childFade=True,
                        wrapper=None, timers=None, self=32, missing=False,
                        grand=dict(guard=-1, target=-1, event=16, fade=False),
                        reparent=dict(paths=paths, trigger=trigger, middle=False, bound=False),
                        machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
            shapes = [(d, r, [(0, .125), (1, .7*d)]) for d, r in (
                (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
            events = {1: [1], 16: [2], 18: [18], 31: [3], 33: [18]}
            frames = [(events.get(i, []), dt) for i in range(46)]
            sample = graph_steps(native, [(.35, 40), (.5, 50)], frames, [0, .125, .2, .25, .3, .05],
                                 seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, nested=spec,
                                 trace_modes=True, reentry=3)
            overlap = [row[14] for row in sample["rows"] if all(row[14][0])]
            assert {r[0][0][0] for r in overlap} == {22, 32}
            assert all(r[5][3][2] == (mode == 2) for r in overlap)
            yield sample
    finally:
        native.u.mem_unmap(COMMON-16, 8192)


def reparent_trees(native):
    """Keep both machine arms of one fixed blender through a change of parent."""
    native.u.mem_map(COMMON-16, 16384)
    try:
        for paths, mode, dt, seconds, returning, (weight, inner) in itertools.product(
                ([0, 0], [1, 1], [1, 2], [0, 1], [1, 0]), (1, 2, 3), (1/30, .0625), (0, .25),
                (False, True), ((1, False), (.375, False), (1, True))):
            if not seconds and mode != 1:
                continue
            config = dict(paths=paths, middle=False, bound=False, tree=weight, returning=returning, inner=inner)
            spec = dict(target=-1, guard=-1, event=4, seconds=seconds, childFade=False,
                        sibling=dict(event=16, guard=-1, target=-1, fade=False), wrapper=None, timers=None,
                        reparent=config, machineWords=dict(fields=["isActive", "currentStateId"], mode=0))
            shapes = [(d, r, [(0, .125), (1, .7*d)]) for d, r in (
                (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
            events = {1: [1], 12: [4], 14: [17], 15: [18], 24: [3], 26: [18], 27: [17]}
            if inner:
                events = {1: [1], 12: [4], 14: [19], 24: [3], 26: [19]}
            frames = [(events.get(i, []), dt) for i in range(36)]
            sample = graph_steps(native, [(.35, 40), (.5, 50)], frames, [0, .125, .2, .25, .3, .05],
                                 seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, nested=spec, trace_modes=True)
            overlap = [row[14][5][3] for row in sample["rows"] if all(row[14][0])]
            assert bool(overlap) == bool(seconds) and all(link[2] == (mode == 2) for link in overlap)
            yield sample
    finally:
        native.u.mem_unmap(COMMON-16, 16384)


def shared_overlays(native):
    """Carry one masked control from an attack through the return to locomotion."""
    native.u.mem_map(COMMON-16, 4096)
    try:
        for seconds, mode, dt, machine_arm, masked, cue, loop in itertools.product(
                (0, .25), (1, 2, 3), (.0625, 1/30), (0, 1, 2), (False, True), (False, True), (False, True)):
            if not seconds and (mode != 1 or cue):
                continue
            overlay = dict(machine=machine_arm, masks=[[1, 0], [0, 1]] if masked else [[.25, .75], [.75, .25]],
                           world=[[1, 0], [1, 1]] if masked else [[1, .5], [1, .25]])
            spec = dict(target=-1, guard=-1, event=4, seconds=seconds, childFade=False,
                        sibling=dict(event=16, guard=-1, target=-1, fade=False), wrapper=None, timers=None,
                        sharedOverlay=overlay)
            tree = dict(groups=[[1, 5], [3, 5]], states=[0, -1, 2, -2, 4, 5], blendFlags=0, initial=[0, 0])
            shapes = [(d, r, []) for d, r in (
                (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (.625, .9))]
            events = {1: [1], 29: [3]}
            if not cue:
                events[12] = [4]
            if machine_arm == 2:
                events[14 if dt < .05 else 9 if cue else 13] = [18]
            frames = [(events.get(i, []), dt, [0, 0]) for i in range(39)]
            cues = [(.425, 3 if cue else 14), (.5, 40), (.575, 50)]
            sample = graph_steps(native, cues, frames, [0, .125, .2, .25, .3, .05],
                                 loop=[True, False, True, True, True, loop], seconds=seconds, mode=mode,
                                 flags=[0]*4, sync=shapes, nested=spec, tree=tree, trace_modes=True)
            shared = [r[14][5][2] for r in sample["rows"] if r[14][5][1] == 2]
            assert bool(shared) == bool(seconds) and all(value == (mode == 2) for value in shared)
            yield sample
    finally:
        native.u.mem_unmap(COMMON-16, 4096)


def sibling_arms(native):
    """Keep two independent machine-bearing trees live during the parent fade."""
    for mode, seconds, initial, target, sync, swap in itertools.product(
            (1, 2, 3), (0, .35), (0, .35, 1), (-1, 32), (False, True), (False, True)):
        if not seconds and (mode != 1 or sync):
            continue
        tree = dict(groups=[[1, 5], [3, 0]], states=[0, -1, 2, -2, 4], blendFlags=16, initial=[initial]*2)
        shapes = [(d, r, [(0, .125), (1, d*.675)]) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))]
        second = dict(event=2, guard=-1, target=target, fade=bool(seconds))
        spec = dict(target=target, guard=-1, event=4, seconds=seconds, childFade=bool(seconds),
                    wrapper=None, timers=None, arm=True, sibling=second)
        # Clip 0 retires before the second tree first references it.
        values = [initial]*3 + [.6, .35, 0, .75, .2, .5, 1, 0, .5, .3, 1, .4, .25, .5, .5, 1]
        events = {1: [1], 3: [2], 7: [4], 8: [2], 13: [2], 16: [2]}
        frames = [(events.get(i, []), .1, [p, values[max(0, i-2)] if swap else p])
                  for i, p in enumerate(values)]
        yield graph_steps(native, [(0, 5), (.175, 10)], frames, [0, .125, .2, .25, .3, 0],
                          seconds=seconds, mode=mode, flags=[0, 0, 0, 2*sync], sync=shapes, nested=spec, tree=tree)


def wrapped_arms(native):
    """Independent parent blenders above a child machine and its gated timer."""
    for depth, initial, target, sync, mode, bound in itertools.product(
            (1, 2), (0, .35, 1), (-1, 32), (False, True), (1, 2, 3), (False, True)):
        groups = [[-2, 5], [1, 4]] if depth == 2 else [[1, 4]]
        tree = dict(groups=groups, states=[0, -1, 2, 3], blendFlags=16, initial=[initial]*depth)
        starts = [0, .125, .2, .25, .3, 0][:4+depth]
        shapes = [(d, r, [(0, .125), (1, d*.675)]) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))][:len(starts)]
        wrapper = dict(single=True, bound=bound, alarm=.125, event=16, gate=[7, 8, True])
        spec = dict(target=target, guard=32, event=4, seconds=.25, childFade=True,
                    wrapper=wrapper, timers=None, arm=True, depth=depth)
        values = [initial]*3 + [.6, .35, 0, .75, 1, 1, .2, 0, .5, .3, .7, .4, .25, .5, .5, 1]
        events = {1: [1], 4: [2], 5: [8], 7: [7], 8: [2], 10: [2], 14: [4]}
        frames = [(events.get(i, []), .1, [p, values[max(0, i-2)]][:depth]) for i, p in enumerate(values)]
        yield graph_steps(native, [(0, 5), (.175, 10)], frames, starts, seconds=.25, mode=mode,
                          flags=[0, 0, 0, 2*sync], sync=shapes, nested=spec, tree=tree)


def machine_arms(native):
    for initial, seconds, mode, target, parametric, inner_sync in itertools.product(
            (0, .35, 1), (0, .25), (1, 2, 3), (-1, 32), (False, True), (False, True)):
        if not seconds and (inner_sync or mode != 1):
            continue
        groups = [[1, -2], [4, 5]] if parametric else [[1, 4]]
        tree = dict(groups=groups, states=[0, -1, 2, 3], blendFlags=16, initial=[initial, .25][:len(groups)])
        starts = [0, .125, .2, .25, .3, 0][:4+len(groups)]
        shapes = [(d, r, [(0, .125), (1, d*.675)]) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (.875, 1.1), (1.5, .9))][:len(starts)]
        for early in (False, True):
            spec = dict(target=target, guard=-1 if early else 32, event=4, seconds=seconds,
                        childFade=bool(seconds), wrapper=None, timers=None, arm=True)
            control = [initial, initial, initial, .6, .35, 0, .75, 1, 1, .2, 0, .5, .3, .7, .4, .25, .5, .5, 1]
            events = {1: [1], 2: [2], 4: [4]} if early else {1: [1], 4: [2], 8: [2], 10: [2], 14: [4]}
            frames = [(events.get(i, []), .1, [p, [0, .25, 1, .75][i % 4]][:len(groups)])
                      for i, p in enumerate(control)]
            yield graph_steps(native, [(0, 5), (.175, 10)], frames, starts, seconds=seconds, mode=mode,
                              flags=[0, 0, 0, 2*inner_sync], sync=shapes, nested=spec, tree=tree)


def three_levels(native):
    for seconds, mode, markers, dt in itertools.product((0, .25), (1, 2, 3), (-1, 0, 1, 2), (.1, 1/30)):
        if not seconds and (markers != -1 or mode != 1):
            continue
        wait = [[]] * (int(seconds/dt) + 2)

        def replay(sequence, target=22, event=4, inner=16, guard=-1, entry=32, fade=True, cues=None):
            grand = dict(event=inner, guard=guard, target=entry, fade=bool(seconds))
            return scenario(native, target, -1, event, seconds, mode, dt, [[], *sequence, *wait],
                            fade and bool(seconds), cues=cues, markers=max(markers, 0),
                            outer_sync=markers >= 0, inner_sync=markers >= 0, grand=grand)

        yield replay([[1], *wait, [16], *wait, [2], *wait, [2], *wait, [4]], guard=32)
        yield replay([[1], *wait, [2], *wait, [16], *wait, [4]], target=32)
        yield replay([[1], *wait, [2]], inner=2, event=2)
        yield replay([[1], *wait, [2]], inner=2, event=2, fade=False)
        yield replay([[1], *wait, [2]], inner=2, guard=32)
        yield replay([[1], *wait, [2]], inner=2, guard=22)
        yield replay([[1], *wait, [4], [16]])
        yield replay([[1], *wait, [2], [16]])
        yield replay([[1], [16], [2], [4]])
        yield replay([[1, 16, 2], [4]])
        yield replay([[1], *wait, [16, 2, 4]])
        yield replay([[1], *wait, [2], *wait, [4]], target=32, entry=22)
        yield replay([[1], *wait, [4]], cues=[(.175, 15 if seconds else 16)])


def synchronized(native):
    for target, dt, markers, wrapped, early in itertools.product(
            (22, 32), (1/30, .1, .125), range(3), (False, True), (False, True)):
        wait = [[]] * (int(.25/dt) + 2)
        enter = [[], [1]]
        active = enter + ([] if early else wait)
        changes = active + [[2]] + wait + [[2]] + wait + [[4]] + wait
        wrapper = dict(slot=0, alarm=0, event=4, latch=True, reverse=False) if wrapped else None

        def replay(sequence, event=4, outer=True, timers=None):
            return scenario(native, target, -1, event, .25, 1, dt, sequence, True,
                            wrapper=wrapper, timers=timers, markers=markers, outer_sync=outer, inner_sync=True)

        yield replay(changes, outer=False)
        yield replay(changes)
        if wrapped:
            yield replay(changes, timers=dict(single=True, bound=False, alarm=3, event=2))
        # Exit while the child is changing, or change the fading child.
        yield replay(enter + wait + ([[2], [4]] if early else [[4], [2]]) + wait)
        # Two rebuilds before update vs. two edges in the same rebuild.
        yield replay([[], [1, 2]] + wait if early else enter + wait + [[2, 4]] + wait)
        yield replay(active + [[2]] + wait, event=2)


if __name__ == "__main__":
    import json
    import sys
    from pathlib import Path
    from native_check import Native
    from native_machine import allocator

    suites = {"--changing-arms": changing_arms, "--arm-entries": arm_entries, "--nested-slots": nested_slots,
              "--shared-controls": shared_controls, "--control-cuts": control_cuts, "--control-triples": control_triples,
              "--timed-wrappers": timed_wrappers, "--parent-cuts": parent_cuts, "--parent-returns": parent_returns,
              "--parent-exchanges": parent_exchanges, "--tree-bypasses": tree_bypasses,
              "--wrapper-paths": wrapper_paths}
    if not __debug__ or len(sys.argv) != 3 or sys.argv[2] not in suites:
        raise SystemExit("python3 native_nested.py SkyrimSE.exe.unpacked.exe " + "|".join(suites))
    engine = Native(Path(sys.argv[1]))
    allocator(engine)
    json.dump(list(suites[sys.argv[2]](engine)), sys.stdout, separators=(",", ":"), allow_nan=False)
