"""State-local hkbModifierGenerator fixtures for the 58510 graph scheduler."""
import itertools
import struct
from unicorn import UC_HOOK_CODE, UC_HOOK_MEM_WRITE
from unicorn import x86_const as x
from native_machine import SM, IndexedPoseJob, graph_steps


def member_roles(native, pe):
    """59474 after path lookup. Supply the actual hkClassMember, observe both direction flags."""
    u, base, put = native.u, native.base, native.movement.put
    fields = [(0x19fba70 + 80*i, f"bIsActive{i}", 0x50 + 2*i, 1, 1) for i in range(5)]
    for i in range(3):
        fields.extend([(0x19fce90 + 120*i, f"bEnableEvent{i+1}", 0x50 + 24*i, 1, 0),
                       (0x19fceb8 + 120*i, f"bVariableToTest{i+1}", 0x51 + 24*i, 1, 0)])
    fields += [(0x19cebe8, "selectedGeneratorIndex", 0x58, 3, 0),
               (0x20c1820, "startStateId", 0x68, 7, 0),
               (0x20c1910, "currentStateId", 0x80, 7, 1),
               (0x20c19d8, "isActive", 0x88, 1, 1),
               (0x20c14c8, "twistAngle", 0x60, 11, 0),
               (0x19fe708, "timeStep", 0x50, 11, 1),
               (0x20c5518, "fBlendParameter", 0x78, 11, 0),
               (0x20c5540, "fTransitionDuration", 0x7c, 11, 0),
               (0x19c73c0, "degreesPerSecond", 0x50, 11, 0),
               (0x19c73e8, "speedMultiplier", 0x54, 11, 0),
               (0x19fc2f0, "state", 0x50, 7, 0), (0x19fc318, "direction", 0x54, 11, 0),
               (0x19fc340, "goalSpeed", 0x58, 11, 0), (0x19fc368, "speedOut", 0x5c, 11, 1),
               (0x19c8bc0, "enable", 0x48, 1, 0),
               (0x19c9a30, "inputValue", 0x50, 11, 0),
               (0x19c9a58, "lowerBound", 0x54, 11, 0),
               (0x19cb2b0, "alarmTimeSeconds", 0x50, 11, 0),
               (0x19fcd50, "alarmTimeSeconds", 0x50, 11, 0),
               (0x19fcda0, "resetAlarm", 0x68, 1, 0)]
    fields.extend([(0x19fbec8, "onGain", 36, 11, 0), (0x19fbef0, "offGain", 40, 11, 0),
                   (0x19fbf18, "enabled", 44, 1, 0)])
    fields.extend((0x19fdab0 + 40*i, name, offset, kind, output)
                  for i, name, offset, kind, output in (
                      (0, "lookAtTarget", 80, 1, 0), (3, "limitAngleDegrees", 120, 11, 0),
                      (4, "limitAngleThresholdDegrees", 124, 11, 0),
                      (5, "continueLookOutsideOfLimit", 128, 1, 0),
                      (6, "onGain", 132, 11, 0), (7, "offGain", 136, 11, 0),
                      (8, "useBoneGains", 140, 1, 0), (9, "targetLocation", 144, 12, 0),
                      (10, "targetOutsideLimits", 160, 1, 1), (12, "lookAtCamera", 184, 1, 0),
                      (13, "lookAtCameraX", 188, 11, 0), (14, "lookAtCameraY", 192, 11, 0),
                      (15, "lookAtCameraZ", 196, 11, 0)))
    fields.extend((0x19cfd20 + 40*i, name, offset, kind, output)
                  for i, (name, offset, kind, output) in enumerate([
                      ("kP", 80, 11, 0), ("kI", 84, 11, 0), ("kD", 88, 11, 0),
                      ("enableScalarDamping", 92, 1, 0), ("enableVectorDamping", 93, 1, 0),
                      ("rawValue", 96, 11, 0), ("dampedValue", 100, 11, 1),
                      ("rawVector", 112, 12, 0), ("dampedVector", 128, 12, 1)]))
    fields.extend((0x19fee10 + 40*i, name, 80 + 4*i, 11, int(i == 2))
                  for i, name in enumerate(("source", "target", "result", "gain")))
    fields.extend([(0x19cf110, "errorOutTranslation", 144, 12, 1),
                   (0x19cf138, "alignWithGroundRotation", 160, 13, 1)])
    fields.extend([(0x20c0070, "raycastDistanceUp", 144, 11, 0),
                   (0x20c0098, "raycastDistanceDown", 148, 11, 0),
                   (0x20c00e8, "errorOut", 156, 11, 1),
                   (0x20c0110, "errorOutTranslation", 160, 12, 1),
                   (0x20c0138, "alignWithGroundRotation", 176, 13, 1)])
    fields.extend((0x19c3f08 + 40*i, name, 112 + 4*i, 11, 0)
                  for i, name in enumerate(("footPlantedAnkleHeightMS", "footRaisedAnkleHeightMS",
                                            "maxAnkleHeightMS", "minAnkleHeightMS")))
    fields.extend([(0x19feac0, "iStateVar", 80, 7, 1), (0x19fc610, "iStateToSetAs", 12, 7, 0)])
    fields.extend((0x19c42b0 + 40*i, name, 4*i, 11, 0) for i, name in enumerate((
        "onOffGain", "groundAscendingGain", "groundDescendingGain", "footPlantedGain", "footRaisedGain",
        "footUnlockGain", "worldFromModelFeedbackGain", "errorUpDownBias", "alignWorldFromModelGain",
        "hipOrientationGain", "maxKneeAngleDifference", "ankleOrientationGain")))
    roles = {}
    stack, group, record = native.stack - 0x48, 0x134000, 0x134080
    for rva, name, offset, kind, output in fields:
        member = base + rva
        if (pe.cstr(pe.qword(member)) != name or u.mem_read(member + 24, 1)[0] != kind or
                int.from_bytes(u.mem_read(member + 30, 2), "little") != offset):
            raise ValueError(name)
        put(stack + 0x30, "Q", member)
        put(stack + 0x58, "B", kind)
        put(group + 36, "B", 0)
        put(record + 36, "B", 255)
        for reg, value in [(x.UC_X86_REG_RSP, stack), (x.UC_X86_REG_RBX, record), (x.UC_X86_REG_RSI, group)]:
            u.reg_write(reg, value)
        u.emu_start(base + 0xaffbec, base + 0xaffc1f, count=500)
        if (u.reg_read(x.UC_X86_REG_RIP) != base + 0xaffc1f or
                any(u.mem_read(p + 36, 1)[0] != output for p in (group, record))):
            raise ValueError(f"Unexpected binding direction: {name}")
        key = "foot/"+name if rva in (0x20c0110, 0x20c0138) else name
        roles[key] = (offset, kind, u.mem_read(record + 36, 1)[0])
    return roles


class Probe:
    def __init__(self, native, words, timers, gates, enabled=None, prop=None, output_only=False):
        self.native, self.words, self.timers = native, words, timers
        self.output_only = output_only
        self.updates, self.writes, self.elapsed = [], [], []
        self.gates, self.events = gates, []
        self.enabled, self.enables, self.initial = enabled, [], None
        self.restore = None
        self.clones = set()
        self.property_index = prop["character"][0].index(prop["local"][prop["slot"]]) if prop else None
        self.hooks = [native.u.hook_add(UC_HOOK_CODE, self.observe, begin=native.base+a, end=native.base+a)
                      for a in (0xb18fa0, 0xbbbd30)]
        for rva in (0xb190a2, 0xb190b2, 0xbbbe31, 0xbbbe41):
            at = native.base + rva
            self.hooks.append(native.u.hook_add(UC_HOOK_CODE, self.store, begin=at, end=at))
        if words:
            self.hooks.append(native.u.hook_add(UC_HOOK_MEM_WRITE, self.write, begin=words, end=words+3))
        if enabled:
            for rva in (0xb1f7a3, 0xaf131e, 0xaef3e5, 0xaef445, 0xb2a22f):
                at = native.base + rva
                self.hooks.append(native.u.hook_add(UC_HOOK_CODE, self.enable, begin=at, end=at))
        if gates:
            at = native.base + 0xb09b60
            self.hooks.append(native.u.hook_add(UC_HOOK_CODE, self.event, begin=at, end=at))
            at = native.base + 0xb09bbb
            self.hooks.append(native.u.hook_add(UC_HOOK_CODE, self.event_end, begin=at, end=at))

    def enable(self, u, address, size, data):
        rva = address - self.native.base
        node = u.reg_read(x.UC_X86_REG_RCX)
        if rva == 0xb1f7a3:
            if node-0x48 in self.enabled:
                # R9D is the actual remapped word index, not just its BOOL value.
                if self.property_index is not None:
                    assert u.reg_read(x.UC_X86_REG_R9D) == self.property_index
                self.enables.append((self.enabled[node-0x48], 0, u.reg_read(x.UC_X86_REG_R8B)))
        elif node in self.enabled:
            op = 1 if rva in (0xaf131e, 0xaef3e5) else 2
            self.enables.append((self.enabled[node], op, u.mem_read(node+0x48, 1)[0]))

    def event(self, u, address, size, data):
        gate = u.reg_read(x.UC_X86_REG_RCX)
        event, = struct.unpack("<i", u.mem_read(u.reg_read(x.UC_X86_REG_R8), 4))
        self.events.append((self.gates.index(gate), event, u.mem_read(gate+0x61, 1)[0]))

    def event_end(self, u, address, size, data):
        i, event, before = self.events[-1]
        self.events[-1] = (i, event, before, u.mem_read(self.gates[i]+0x61, 1)[0])

    def write(self, u, access, address, size, value, data):
        assert address == self.words and size == 4
        self.writes.append(value)

    def store(self, u, address, size, data):
        # A second-pass activation can zero the timer before the end of the frame.
        self.elapsed.append(struct.unpack("<f", struct.pack("<I", u.reg_read(x.UC_X86_REG_XMM6) & 0xffffffff))[0])

    def observe(self, u, address, size, data):
        node = u.reg_read(x.UC_X86_REG_RCX)
        delta, = struct.unpack("<f", struct.pack("<I", u.reg_read(x.UC_X86_REG_XMM2) & 0xffffffff))
        self.updates.append((self.timers.index(node), delta, u.mem_read(node + 0x68, 1)[0]
                             if address == self.native.base + 0xbbbd30 else 0))

    def begin(self, value=None):
        if self.restore:
            self.restore()
        if self.enabled and self.initial is None:
            self.initial = [self.enables.copy(), self.writes.copy()]
        self.enables.clear()
        self.updates.clear()
        self.elapsed.clear()
        self.writes.clear()
        self.events.clear()
        if self.words and value is not None and not self.output_only:
            if self.enabled:
                self.native.movement.put(self.words, "II", *value)
            else:
                self.native.movement.put(self.words, "I", value)

    def snapshot(self):
        read = self.native.u.mem_read
        assert len(self.elapsed) == len(self.updates)
        word = struct.unpack("<I", read(self.words, 4))[0] if self.words else None
        final = []
        for timer in self.timers:
            table, = struct.unpack("<Q", read(timer, 8))
            offset = 0x6c if table == self.native.base + 0x1a04df8 else 0x68
            final.append(struct.unpack("<f", read(timer + offset, 4))[0])
        result = [self.updates.copy(), self.elapsed.copy(), word, self.writes.copy(), self.events.copy(), final]
        if self.enabled:
            result.append(self.enables.copy())
            if self.initial:
                result.append(self.initial)
                self.initial = []
        return result

    def close(self):
        for hook in self.hooks:
            self.native.u.hook_del(hook)
        if self.restore:
            assert self.clones

    def clone_nodes(self, graph, nodes, targets, flags, *, reuse=False, dynamic_skip=False):
        """Leave selected modifiers for AF1183 to clone. Other objects are fixture-owned."""
        u, put = self.native.u, self.native.movement.put
        # 63847 calls 58340. Transplant the two native empty clone maps
        # into the initialized scheduler, retaining its prepared active list.
        self.native.call(0xaccb40, graph)
        instance = u.reg_read(x.UC_X86_REG_RAX)
        maps = struct.unpack("<QQ", u.mem_read(instance+0xe0, 16))
        assert all(maps) and maps[0] != maps[1]
        put(graph+0xe0, "QQ", *maps)
        put(self.native.base + 0x325a808, "Q", 0x13f0c0)
        owned = nodes - targets.keys()
        for node in owned:
            put(node+0x42, "B", 2)
        # B2A24B drops even pre-existing identity entries on retirement.
        pending = set(owned)
        def restore():
            while pending:
                self.native.call(0xace570, graph, pending.pop())
        self.restore = restore
        restore()
        def retiring(u, address, size, data):
            source = u.reg_read(x.UC_X86_REG_RDX)
            if source in owned:
                pending.add(source)
        at = self.native.base + 0xb2a24b
        self.hooks.append(u.hook_add(UC_HOOK_CODE, retiring, begin=at, end=at))
        originals = targets.copy()
        gates = self.gates.copy()
        def expected(source):
            return flags[source] if isinstance(flags, dict) else flags
        sources = {}
        def cloned(u, address, size, data):
            source, clone = u.reg_read(x.UC_X86_REG_RSI), u.reg_read(x.UC_X86_REG_RAX)
            if source not in originals:
                return
            if reuse is True or (reuse and source in reuse):
                assert source == clone and u.mem_read(source+0x42, 1)[0] == 3
            else:
                assert source != clone
            self.clones.add(clone)
            assert u.mem_read(source, 8) == u.mem_read(clone, 8)
            assert u.mem_read(clone+0x30, 8) == struct.pack("<Q", expected(source))
            sources[clone] = source
            targets[clone] = originals[source]
            if source in gates:
                self.gates[gates.index(source)] = clone
            # Binding paths are already resolved in this fixture.
            put(clone+0x28, "B", 1)
        at = self.native.base + 0xaf1188
        self.hooks.append(u.hook_add(UC_HOOK_CODE, cloned, begin=at, end=at))
        def skipped(u, address, size, data):
            node = u.reg_read(x.UC_X86_REG_RDI)
            if node in targets and not dynamic_skip:
                assert node in self.clones and u.mem_read(node+0x30, 1)[0] & 1 == expected(sources[node]) & 1
        at = self.native.base + 0xacbf23
        self.hooks.append(u.hook_add(UC_HOOK_CODE, skipped, begin=at, end=at))


def scalar_settings(archive, tag):
    """Resolve saved graph-local scalar bindings, retaining aliased variable indices."""
    from reference_audit import inspect, members, payload
    with archive.open("rb") as stream:
        for path, entry in list(members(stream)):
            if not path.endswith(".hkx"):
                continue
            data = payload(stream, *entry)
            if tag.encode() not in data:
                continue
            base, objects, links = inspect(data)
            graph = next(k for k, v in objects.items() if v == "hkbBehaviorGraphData")
            for node, kind in objects.items():
                if kind != tag:
                    continue
                binding, fields = links[node+16], {}
                for j in range(struct.unpack_from("<I", data, base+binding+24)[0]):
                    field = links[binding+16]+40*j
                    start = base+links[field]
                    name = data[start:data.index(0, start)].decode()
                    index, bit, source = struct.unpack_from("<ibb", data, base+field+28)
                    assert name not in fields and bit == -1 and source == 0
                    assert data[base+links[graph+32]+6*index+4] == (0 if name == "enable" else 4)
                    fields[name] = index
                yield path, fields, data, base+node


def wrap(native, graph, states, spec, arena_start=0x134010):
    from native_blender import bind_reals
    put = native.movement.put
    put(SM + 0x7c, "i", -1)
    wrappers, timers, fields, gates = [], [], [], []
    extra_timers = []
    enabled = {}
    for i, state in enumerate(states):
        root = arena_start + i*0x400
        group, timer, latch = root+0x100, root+0x200, root+0x300
        wrappers.append(root)
        timers.append(timer)
        for node, table in [(root, 0x19de798), (group, 0x19e0e00), (latch, 0x1a04618),
                            (timer, 0x1a04df8 if i else 0x19e1ef0)]:
            native.u.mem_write(node, bytes(128))
            put(node, "Q", native.base + table)
            put(node + 0x28, "B", 1)
            put(node + 0x48, "B", 1)
        put(timer + 0x50, "f4xi", spec["alarm"], spec["event"] if i == 0 else 60+i)
        child = latch if spec.get("latch") else timer if spec.get("single") else group
        if "gate" in spec:
            on, off, initial = spec["gate"]
            gate = root + 0x380
            gates.append(gate)
            native.u.mem_write(gate, bytes(104))
            put(gate, "Q", native.base + 0x19e0040)
            put(gate + 0x28, "B", 1)
            put(gate + 0x48, "B", 1)
            put(gate + 0x50, "QiiB", child, on, off, initial)
            child = gate
        put(root + 0x48, "QQ", child, state)
        if spec.get("single"):
            put(timer, "Q", native.base + 0x19e1ef0)
            if spec["bound"]:
                # Read the same REAL as the first blender's blendParameter.
                native.u.mem_write(group, bytes(128))
                native.u.mem_write(latch, bytes(128))
                put(timer + 16, "Q", group)
                put(group + 16, "QIIi", latch, 1, 1, -1)
                offset, kind, output = native.modifier_roles["alarmTimeSeconds"]
                put(latch + 16, "iiiibBBBB", offset+1, 0, 0, 0, -1, 0, kind, 4, output)
            continue
        put(group + 0x50, "QII", group + 96, 2, 2)
        children = [timer, latch] if spec["reverse"] else [latch, timer]
        targets = [("timer", timer, str(i)), ("latch", latch, f"latch{i}"), ("list", group, f"list{i}")]
        if "branches" in spec:
            for j, config in enumerate(spec["branches"]):
                inner = root + 0x80 + 0x100*j
                targets.append((f"branch{j}", inner, str(len(gates))))
                gates.append(inner)
                native.u.mem_write(inner, bytes(104))
                put(inner, "Q", native.base+0x19e0040)
                put(inner+40, "B", 1)
                put(inner+48, "Q", 1)
                put(inner+72, "B", 1)
                put(inner+80, "QiiB", children[j], *config)
                children[j] = inner
        put(group + 96, "QQ", *children)
        if "depth" in spec:
            # Separate wrappers, not a list. Each wrapper copies the
            # generator's sync record and owns its own modifier delta.
            arena = 0x924000 + 0x400*i
            native.u.mem_write(arena, bytes(0x400))
            for j in range(spec["depth"]-2):
                extra = arena + 0x200 + 0x80*j
                put(extra, "Q", native.base+0x19e1ef0)
                put(extra+40, "B", 1)
                put(extra+72, "B", 1)
                put(extra+80, "f4xi", .0625*(j+1), 80+len(extra_timers))
                extra_timers.append(extra)
                children.append(extra)
            for j, modifier in enumerate(children):
                wrapper = root if j == len(children)-1 else arena + 0x80*j
                put(wrapper, "Q", native.base+0x19de798)
                put(wrapper+40, "B", 1)
                put(wrapper+72, "QQ", modifier, state)
                state = wrapper
        slot = spec.get("slot", 0)
        put(latch + 0x51 + 2*slot, "B", i % 2 if not spec.get("same") else 0)
        fields.append((latch, *native.modifier_roles[f"bIsActive{slot}"]))
        if i:
            fields.append((timer, *native.modifier_roles["resetAlarm"]))
        if "gate" in spec:
            targets.append(("gate", child, str(i)))
        for key, node, name in targets:
            if key in spec.get("disabled", []):
                put(node + 0x48, "B", 0)
            elif key in spec.get("enable", []):
                enabled[node] = name
                put(node + 0x30, "Q", spec.get("userData", 0))
                put(node + 0x48, "B", spec["stored"])
                if key in ("list", "gate", "branch0", "branch1") or (key == "timer" and not i):
                    fields.append((node, *native.modifier_roles["enable"]))
    timers.extend(extra_timers)
    if "armOutput" in spec:
        word = arm_latches(native, graph, wrappers, spec["armOutput"])
        return wrappers, Probe(native, word, timers, gates, output_only=True)
    if not fields:
        return wrappers, Probe(native, None, timers, gates)
    prop = spec.get("property")
    if prop:
        from native_properties import install
        install(native, graph, prop)
    if "container" in spec:
        arena = 0x922000
        native.u.mem_write(arena, bytes(4096))
    else:
        arena = 0x921000 if prop else 0x13f300
    assert len(fields) <= (9 if arena == 0x13f300 else 12)
    words, _ = bind_reals(put, graph, [f[0] for f in fields], [[f[1]] for f in fields], arena)
    put(words, "I", 0)
    put(arena + 512 + 4, "B", 0)  # BOOL
    for j, (_, _, kind, output) in enumerate(fields):
        bindings = arena + 1024 + j*256
        put(bindings + 0x24, "B", output)
        put(bindings + 64 + 0x1c, "ibBBBB", 0, -1, 0, kind, 0, output)
        node, offset = fields[j][:2]
        if node in enabled:
            index = int(offset != 0x48)
            if index and spec["first"]:
                native.u.mem_write(bindings+104, bytes(native.u.mem_read(bindings+64, 40)))
                index = 0
            count = 1 + int(offset != 0x48)
            put(bindings + 24, "IIi", count, count, index)
            target = prop["slot"] if prop else 0 if spec["shared"] else 1
            member, kind, output = native.modifier_roles["enable"]
            put(bindings + 64 + index*40 + 16, "iiiibBBBB", member+1, 0, 0, target, -1, int(bool(prop)), kind, 0, output)
    if enabled:
        put(arena + 512 + 10, "B", 0)
        put(words + 4, "I", spec["initial"])
    probe = Probe(native, words, timers, gates, enabled, prop)
    if "latchOwners" in spec:
        targets = {}
        lists = set()
        for root, owner in zip(wrappers, spec["latchOwners"], strict=True):
            members = owner if isinstance(owner, list) else [owner]
            nodes = [wrappers[j]+768 for j in members]
            for latch, j in zip(nodes, members):
                put(latch+48, "Q", spec.get("latchFlags", 0))
                targets[latch] = str(j)
            path = nodes[0]
            if isinstance(owner, list):
                path = root+256
                lists.add(path)
                put(path+48, "Q", 1)
                put(path+80, "QII", path+96, len(nodes), len(nodes))
                put(path+96, f"{len(nodes)}Q", *nodes)
            put(root+72, "Q", path)
        if spec["clone"]:
            probe.clone_nodes(graph, {SM, *states, *wrappers, *lists}, targets, 2)
    elif spec.get("clone"):
        nodes = {SM, *states, *wrappers, *gates}
        nodes.update(root + offset for root in wrappers for offset in (256, 512, 768))
        targets = {gate: str(i) for i, gate in enumerate(gates)} if spec.get("disabled") and not enabled else enabled
        probe.clone_nodes(graph, nodes, targets, 1)
    return wrappers, probe


class LatchJob:
    """Generate after both FIFO passes, recording even repeated BOOL stores."""
    def __init__(self, probe, graph, tracks):
        self.probe = probe
        self.begin = probe.begin
        self.pose = IndexedPoseJob(probe.native, graph, tracks)

    def snapshot(self):
        before = len(self.probe.writes)
        self.pose.generate()
        return [*self.probe.snapshot(), len(self.probe.writes)-before]

    def close(self):
        self.pose.close()
        self.probe.close()


def latch_vectors(native, generate=False):
    """Multiple wrappers refer to the same fixed BSIsActiveModifier."""
    for owners, clone, slot, fade, schedule in itertools.product(
            ([0, 0, 0, 0], [0, 0, 1, 0], [0, 1, 0, 1], [1, 0, 0, 1]),
            (False, True), (0, 4), (None, 0, 2), ((1, 6, 8), (2, 3, 4), (1, 7, 13))):
        spec = dict(latch=True, latchOwners=owners, clone=clone, reverse=False, slot=slot, alarm=1, event=60)
        if generate:
            spec["generateLatch"] = True
        shapes = [(d, r, [(0, .125), (1, .7*d)]) for d, r in ((1, 1), (1.2, .75), (1.375, 1.3), (2, 1))]
        frames = [([1] if i in schedule else [], .0625, i % 2) for i in range(20)]
        yield graph_steps(native, [(0, 5), (.35, 25)], frames, [0, .2, .125, .25],
                          seconds=0 if fade is None else .25, flags=[fade or 0]*4, mode=1,
                          sync=shapes, modifiers=spec)


def latch_lists(native):
    """Fixed lists and direct wrappers alias the same saved latches."""
    for owners, clone, flags, fade, schedule in itertools.product(
            ([0, [0], 0, [0]], [[0], 0, [1], 0], [[0], [1], [0], [1]],
             [0, [1, 0], [0, 1], 1], [[0, 1, 2], [2, 1, 0], 1, [1, 2]]),
            (False, True), (0, 2), (None, 0, 2), ((1, 6, 8), (2, 3, 4), (1, 7, 13))):
        spec = dict(latch=True, latchOwners=owners, latchFlags=flags,
                    clone=clone, reverse=False, slot=0, alarm=1, event=60, generateLatch=True)
        shapes = [(d, r, [(0, .125), (1, .7*d)]) for d, r in ((1, 1), (1.2, .75), (1.375, 1.3), (2, 1))]
        frames = [([1] if i in schedule else [], .0625, i % 2) for i in range(20)]
        yield graph_steps(native, [(0, 5), (.35, 25)], frames, [0, .2, .125, .25],
                          seconds=0 if fade is None else .25, flags=[fade or 0]*4, mode=1,
                          sync=shapes, modifiers=spec)


def enable_vectors(native):
    shapes = [(1.25, 1, [(0, .15), (1, .6)]), (2, 1.25, [(0, .15), (1, .6)]),
              (1.5, .875, [(0, .15), (1, .6)]), (2, 2, [(0, .15), (1, .6)])]
    for targets, reverse, fade, mode, initial, gate in itertools.product(
            ("timer", "latch", "both", "shared", "disabled"),
            (False, True), (None, 0, 2), (1, 2, 3), (0, 1), (False, True)):
        if fade is None and mode != 1:
            continue
        if targets == "disabled" and (initial or mode != 1):
            continue
        spec = dict(alarm=.125, event=60, reverse=reverse, slot=2, shared=targets == "shared",
                    stored=1-initial, initial=initial, first=not reverse)
        if targets == "disabled":
            spec["disabled"] = ["timer", "latch"]
        else:
            spec["enable"] = ["timer", "latch"] if targets == "both" else ["timer" if spec["shared"] else targets]
        if gate:
            spec["gate"] = [7, 8, True]
        values = [0, 1, 1, 0, 0, 1, 1, 1, 0, 1, 0, 1, 1, 1, 0, 0, 1, 0]
        schedule = {3: [8, 7], 4: [1], 6: [1], 8: [8], 9: [7, 1], 14: [1], 16: [8, 7]}
        frames = [(schedule.get(i, []), .0625, [i % 2, value] if "enable" in spec else i % 2)
                  for i, value in enumerate(values)]
        yield graph_steps(native, [(0, 5), (.125, 10)], frames, [0, .2, .125, .25],
                          seconds=0 if fade is None else .25, flags=[fade or 0]*4, mode=mode,
                          sync=shapes, modifiers=spec)


def container_vectors(native):
    native.u.mem_map(0x922000, 4096)
    shapes = [(1.25, 1, [(0, .15), (1, .6)]), (2, 1.25, [(0, .15), (1, .6)]),
              (1.5, .875, [(0, .15), (1, .6)]), (2, 2, [(0, .15), (1, .6)])]
    for default, initial, fade, mode, shared, alternate in itertools.product(
            (None, False, True), (0, 1), (None, 0, 2), (1, 2, 3), (False, True), (False, True)):
        if fade is None and mode != 1:
            continue
        key = "list" if default is None else "gate"
        spec = dict(alarm=.125, event=60, reverse=alternate, slot=2, enable=[key], container=key,
                    shared=shared, stored=1-initial, initial=initial, first=True)
        if default is not None:
            spec["gate"] = [7, 8, default]
        values = [0, 0, 1, 0, 1, 0, 1, 1, 0, 1, 0, 1, 1, 1, 0, 0, 1, 0]
        schedule = {0: [7], 1: [8], 3: [7], 4: [7, 1], 6: [1, 7], 8: [8], 9: [7, 1],
                    10: [8, 7], 12: [7], 14: [1], 16: [8, 7]}
        frames = [(schedule.get(i, []), .0625, [i % 2, value ^ alternate]) for i, value in enumerate(values)]
        def replay(clone, user_data):
            return graph_steps(native, [(0, 5), (.125, 10)], frames, [0, .2, .125, .25],
                               seconds=0 if fade is None else .25, flags=[fade or 0]*4, mode=mode,
                               sync=shapes, modifiers=dict(spec, clone=clone, userData=user_data))
        zero, preset, cloned = replay(False, 0), replay(False, 1), replay(True, 2*initial + int(alternate))
        assert zero["rows"] != preset["rows"] == cloned["rows"]
        yield from (zero, preset, cloned)


def bound_branches(native):
    """A BOOL-driven gate inside a fixed list, alongside a second event gate."""
    native.u.mem_map(0x922000, 4096)
    try:
        for index, default, initial, fade, reverse, clone in itertools.product(
                (0, 1), (False, True), (0, 1), (None, 0, 2), (False, True), (False, True)):
            spec = dict(alarm=.125, event=60, reverse=reverse, slot=2, branches=[[7, 8, default], [8, 7, not default]],
                        enable=[f"branch{index}"], container="branch", shared=False, stored=1-initial, initial=initial,
                        first=True, clone=clone, userData=0)
            values = [0, 1, 0, 1, 1, 0, 1, 1, 0, 0, 1, 0, 1, 0, 1, 0, 1, 1]
            sequence = [[7], [], [8], [7, 8], [1, 7], [8], [], [1, 8], [7], [8, 7], [],
                        [7, 8], [1], [8], [7], [], [8], []]
            frames = [(events, .0625, [i % 2, values[i]]) for i, events in enumerate(sequence)]
            shapes = [(d, r, [(0, .125), (1, .7*d)]) for d, r in ((1, 1), (1.2, .75), (1.375, 1.3), (2, 1))]
            yield graph_steps(native, [(0, 5), (.31, 7)], frames, [0, .2, .125, .25],
                              seconds=0 if fade is None else .25, flags=[fade or 0]*4, mode=1,
                              sync=shapes, modifiers=spec)
    finally:
        native.u.mem_unmap(0x922000, 4096)


def disabled_gates(native):
    """Unbound disabled gates, including an active-by-default outer gate."""
    for disabled, default, reverse, fade, clone in itertools.product(
            (["branch0"], ["branch1"], ["branch0", "branch1"], ["gate"]),
            (False, True), (False, True), (False, True), (False, True)):
        spec = dict(alarm=.125, event=60, reverse=reverse, slot=2, clone=clone,
                    disabled=disabled, branches=[[7, 8, default], [8, 7, not default]])
        if "gate" in disabled:
            spec["gate"] = [9, 10, default]
        steps = [[], [9, 7], [], [], [8], [1, 7], [8], [7], [10], [9, 8], [], [], [1], [7], []]
        yield graph_steps(native, [(0, 5), (.31, 7)], [(events, .0625, i % 2) for i, events in enumerate(steps)],
                          [0, .2, .125, .25], seconds=.25 if fade else 0, flags=[0]*4, mode=1, modifiers=spec)


def branch_vectors(native):
    yield from bound_branches(native)
    shapes = [(1.25, 1, [(0, .15), (1, .6)]), (2, 1.25, [(0, .15), (1, .6)]),
              (1.5, .875, [(0, .15), (1, .6)]), (2, 2, [(0, .15), (1, .6)])]
    for pair, outer, reverse, fade, mode in itertools.product(
            (([-1, 7, True], [7, -1, False]), ([7, 8, False], [8, 7, True]),
             ([7, 7, True], [7, 7, True]), ([8, 60, True], [60, 8, False])),
            (False, True), (False, True), (None, 0, 2), (1, 2, 3)):
        if fade is None and mode != 1:
            continue
        spec = dict(alarm=.125, event=60, reverse=reverse, slot=2, branches=pair)
        if outer:
            spec["gate"] = [9, 10, True]
        steps = [[], [], [], [7], [8, 7], [10, 7], [9], [1, 7], [8], [7, 8, 7],
                 [9, 7], [], [10], [9, 8], [7], [], [], []]
        frames = [(events, .0625, i % 2) for i, events in enumerate(steps)]
        yield graph_steps(native, [(0, 5), (.31, 7)], frames, [0, .2, .125, .25],
                          seconds=0 if fade is None else .25, flags=[fade or 0]*4, mode=mode,
                          sync=shapes, modifiers=spec)


def arm_latches(native, graph, wrappers, slot):
    """Put independent outer latches around the gated timers. All publish one BOOL."""
    put = native.movement.put
    arena = 0x13f300
    put(arena+24, "II", slot+1, slot+1)
    put(graph+0x628, "II", slot+1, slot+1)
    put(arena+512+6*slot+4, "B", 0)
    offset, kind, output = native.modifier_roles["bIsActive0"]
    for i, child in enumerate(wrappers):
        wrapper = 0x134d00 + i*256
        latch = wrapper+128
        native.u.mem_write(wrapper, bytes(256))
        put(wrapper, "Q", native.base+0x19de798)
        put(wrapper+40, "B", 1)
        put(wrapper+72, "QQ", latch, child)
        put(latch, "Q", native.base+0x1a04618)
        put(latch+40, "B", 1)
        put(latch+72, "B", 1)
        put(latch+81, "B", i%2)
        binding = arena+1024+256*(slot+i)
        put(latch+16, "Q", binding)
        put(binding+16, "QIIiB", binding+64, 1, 1, -1, output)
        put(binding+80, "iiiibBBBB", offset+1, 0, 0, slot, -1, 0, kind, 0, output)
        wrappers[i] = wrapper
    return arena + 256 + slot*4


def arm_vectors(native):
    """Timers below blender descriptors, including branches that leave and re-enter."""
    for nested, dt, flags, markers, mode, bound, initial in itertools.product(
            (False, True), (.1, 1/30), (16, 17), (0, 2), (1, 2, 3), (False, True), (False, True)):
        if flags == 16 and markers:
            continue
        groups = [[-2, 2], [1, 4]] if nested else [[1, 2]]
        arms = [[0, 0], [0, 1]] + ([[1, 1]] if nested else [])
        spec = dict(single=True, alarm=.125, bound=bound, event=60, gate=[7, 8, initial], arms=arms)
        shapes = [(d, r, [(0, .125), (1, d*.675)][:markers])
                  for d, r in ((1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (1.7, .85))]
        control = [0, .25, 1, .6, 0, .75, .9, 1, 0]
        tree = dict(groups=groups, states=[0, -1, 3, 0], blendFlags=flags, initial=[.5]*len(groups))
        frames = [({1: [1], 3: [7], 6: [8], 8: [7], 12: [8, 7], 15: [1], 16: [7]}.get(i, []), dt,
                   [control[(i+j*3) % len(control)] for j in range(len(groups))]) for i in range(25)]
        yield graph_steps(native, [(0, 5), (.175, 10)], frames, [0, .125, .2, .25, .3],
                          seconds=.25, mode=mode, flags=[2 if flags == 17 else 0]*4,
                          sync=shapes, tree=tree, modifiers=spec)
        if not bound and initial:
            yield graph_steps(native, [(0, 5), (.175, 10)], frames, [0, .125, .2, .25, .3],
                              seconds=.25, mode=mode, flags=[2 if flags == 17 else 0]*4,
                              sync=shapes, tree=tree, modifiers=spec | dict(armOutput=len(groups)))


def payload_vectors(native):
    from native_edges import vectors as edges
    from native_contacts import vectors as contacts
    from native_look import machines as look
    for mode, alarm, gate, reverse in itertools.product(range(4), (0, .0625, .125), (False, True), (False, True)):
        spec = dict(alarm=alarm, event=60, slot=2, reverse=reverse, strings=["alarm", "", "repeat", "last"])
        if gate:
            spec["gate"] = [7, 8, True]
        schedule = {2: [1], 4: [8, 7], 6: [1], 9: [1], 13: [8], 14: [7]}
        frames = [(schedule.get(i, []), .0625, i % 2) for i in range(18)]
        yield graph_steps(native, [(0, 5), (.125, 10)], frames, [0, .2, .125, .25],
                          seconds=.25 if mode else 0, mode=mode or 1, modifiers=spec)
    yield from edges(native, strings=True)
    yield from contacts(native, strings=True)
    yield from look(native, strings=True)


def vectors(native):
    yield from arm_vectors(native)
    yield from wrapper_vectors(native)
    shapes = [(1.25, 1, [(0, .15), (1, .6)]), (2, 1.25, [(0, .15), (1, .6)]),
              (1.5, .875, [(0, .15), (1, .6)]), (2, 2, [(0, .15), (1, .6)])]
    for index, (fade, dt, mode, reverse, alarm) in enumerate(itertools.product(
            (None, 0, 2), (1/30, .125), (0, 2, 3), (False, True), (0, .025, .125, .23))):
        spec = dict(alarm=alarm, event=60, reverse=reverse, slot=index % 5)
        frames = [([1] if i in (1, 4, 7) else [], dt, i % 2) for i in range(20)]
        yield graph_steps(native, [(0, 5), (.125, 10)], frames, [0, .2, .125, .25],
                          seconds=0 if fade is None else .28, flags=[fade or 0]*4, mode=mode,
                          sync=shapes, modifiers=spec)
    for alarm, reverse in itertools.product((0, .125, .25), (False, True)):
        # A timer alone generates the event that changes state in pass two.
        spec = dict(alarm=alarm, event=1, reverse=reverse, slot=4)
        frames = [([], .125, i % 2) for i in range(10)]
        yield graph_steps(native, [(.125, 10)], frames, [0]*4, seconds=.25, modifiers=spec)
    # Both active owners publish true. Retirement still clears the word for one frame.
    spec = dict(alarm=.125, event=60, reverse=False, slot=0, same=True)
    case = graph_steps(native, [], [([1], .125, 1), ([], .125, 1), ([], .125, 0)],
                       [0]*4, seconds=.25, modifiers=spec)
    assert [r[13][3] for r in case["rows"]] == [[1, 1, 1], [1, 1, 0], [1]]
    yield case
    for blend, dt, mode, bound, schedule in itertools.product(
            (16, 17), (1/30, .1), (1, 2, 3), (False, True), ((2, 4), (3, 12), ())):
        tree = dict(groups=[[1, 2]], states=[0, -1, 3, 0], blendFlags=blend, initial=[.5])
        spec = dict(single=True, bound=bound, alarm=.125, event=60 if schedule else 1)
        control = [.5, .25, 0, .6, .125, 1, .1, 0, .75]
        frames = [([1] if i in schedule else [], dt, [control[i % len(control)]]) for i in range(20)]
        for flag in ([0, 2] if blend == 17 else [0]):
            yield graph_steps(native, [(0, 5), (.08, 10)], frames, [0, .2, .125, .25],
                              seconds=.2, flags=[flag]*4, mode=mode, sync=shapes, tree=tree, modifiers=spec)
    # A gate can rebuild between two events of one FIFO pass, even at effect age zero.
    for (on, off), initial, mode, fade, reverse in itertools.product(
            ((7, 8), (7, 7), (1, 8), (7, 1), (7, 60), (7, -1), (-1, 8)),
            (False, True), (0, 2, 3), (None, 0, 2), (False, True)):
        spec = dict(alarm=.125, event=60, reverse=reverse, slot=2, gate=[on, off, initial])
        sequence = [[], [7], [8, 7], [1, 7], [8], [7, 1, 8], [7, 7], [], [8, 7], [], [], [], [8], [7]]
        frames = [(events, .0625, i % 2) for i, events in enumerate(sequence)]
        yield graph_steps(native, [(0, 7), (.125, 8)], frames, [0, .2, .125, .25],
                          seconds=0 if fade is None else .25, flags=[fade or 0]*4, mode=mode,
                          sync=shapes, modifiers=spec)
    for mode, initial, fade, bound in itertools.product((0, 2, 3), (False, True), (0, 2), (False, True)):
        tree = dict(groups=[[1, 2]], states=[0, -1, 3, 0], blendFlags=17, initial=[.5])
        spec = dict(single=True, bound=bound, alarm=.125, event=60, gate=[7, 8, initial])
        sequence = [[], [7], [1, 8, 7], [], [8, 1, 7], [8, 7], [], [], [8], [7], [], []]
        frames = [(events, .0625, [[.5, 0, .25, 1, .125, .4][i % 6]]) for i, events in enumerate(sequence)]
        yield graph_steps(native, [(0, 7), (.125, 8)], frames, [0, .2, .125, .25],
                          seconds=.25, flags=[fade]*4, mode=mode, sync=shapes, modifiers=spec, tree=tree)


def wrapper_vectors(native):
    native.u.mem_map(0x924000, 4096)
    for depth, reverse, fade, mode, dt, gates in itertools.product(
            (2, 3, 4), (False, True), (None, 0, 2), (1, 2, 3), (1/30, .125), (False, True)):
        if fade is None and mode != 1:
            continue
        shapes = [(d, r, [(0, .125), (1, .675*d)]) for d, r in
                  ((1, 1), (1.2, .75), (1.375, 1.3), (2, 1))]
        spec = dict(alarm=.125, event=60, reverse=reverse, slot=2, depth=depth)
        if gates:
            spec["branches"] = [[7, 8, True], [8, 7, False]]
        sequence = [[], [8], [1, 7], [], [8, 7], [1], [8], [], [1, 8], [7]] + [[]]*9
        frames = [(events, dt, i % 2) for i, events in enumerate(sequence)]
        yield graph_steps(native, [(0, 5), (.31, 7)], frames, [0, .125, .2, .25],
                          seconds=0 if fade is None else .25, flags=[fade or 0]*4, mode=mode,
                          sync=shapes, modifiers=spec)
    native.u.mem_unmap(0x924000, 4096)
