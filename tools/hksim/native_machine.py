"""AE 59334/59336/59335 on a persistent, flat hkbStateMachine."""
import itertools
import random
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_tracks import Tracks, IDENTITY, CONTEXT, CHARACTER, OUTPUT

SM, EVENT, STATES, TABLE = 0x138000, 0x138110, 0x138200, 0x138300
HEAP, STUB = 0x800000, 0x120300
# Long expressions allocate a temporary string for every token.
HEAP_SIZE = 0x40000
QUEUE, NOTIFY = 0x136000, 0x137000
CLONES = [0x13d010 + i*0x110 for i in range(7)]


class IndexedPoseJob:
    """Run C41730 with clip indices as the only synthetic pose inputs."""
    def __init__(self, native, graph, tracks):
        from native_damping import JOB
        self.native, self.job, self.output = native, JOB, JOB+256
        native.u.mem_map(JOB, 4096)
        tracks.output(self.output, [IDENTITY]*3)
        tracks.put(JOB+16, "Q", JOB+128)
        tracks.put(JOB+192, "QQQ", graph, CONTEXT, self.output)
        at = native.base+0xae87d0
        self.hook = native.u.hook_add(UC_HOOK_CODE, self.leaf, begin=at, end=at)

    def leaf(self, u, address, size, data):
        node = u.reg_read(x.UC_X86_REG_RCX)
        index, rest = divmod(node-0x13c010, 0x210)
        assert not rest and 0 <= index < 6
        output, = struct.unpack("<Q", u.mem_read(u.reg_read(x.UC_X86_REG_R9), 8))
        pose = IDENTITY*3
        pose[24] = index
        self.native.movement.put(output+64, "36fQ", *pose, 3)
        u.reg_write(x.UC_X86_REG_RIP, STUB+8)

    def generate(self):
        self.native.call(0xc41730, rdx=self.job, limit=200000)

    def close(self):
        self.native.u.hook_del(self.hook)
        self.native.u.mem_unmap(self.job, 4096)


class TreePoseJob(IndexedPoseJob):
    def begin(self, *inputs):
        pass

    def snapshot(self):
        self.generate()
        return struct.unpack("<f", self.native.u.mem_read(self.output+176, 4))[0]


class ReturningWrapperJob(TreePoseJob):
    def __init__(self, probe, graph, tracks):
        super().__init__(probe.native, graph, tracks)
        self.begin = probe.begin
        self.probe = probe

    def snapshot(self):
        return [*self.probe.snapshot(), super().snapshot()]

    def close(self):
        super().close()
        self.probe.close()


def allocator(native, descriptor_arena=False):
    """Bounded scratch for hkArray growth. Return the actual capacity in bytes."""
    u, put = native.u, native.movement.put
    native.machine_scratch = HEAP
    capacity = 0x400000 if descriptor_arena else HEAP_SIZE
    u.mem_map(HEAP, capacity)
    put(native.base + 0x20bce08, "Q", STUB + 64)
    put(STUB + 64 + 8, "Q", STUB + 24)
    put(STUB + 64 + 16, "QQQQ", STUB + 8, STUB, STUB + 8, STUB + 16)
    put(0x121088, "Q", STUB + 24)
    u.mem_write(STUB, b"\xc3"*25)
    def allocate(u, address, size, data):
        if address == STUB + 24:
            length = u.reg_read(x.UC_X86_REG_EDX)
            # ACDD0D allocates one prediction delta per active record plus
            # the AA3A10 header. Keep the 144-byte effect allocator distinct.
            origin = int.from_bytes(u.mem_read(u.reg_read(x.UC_X86_REG_RSP), 8), "little") - native.base
            prediction = length in range(20, 144, 4) and origin == 0xaa3a28
            pose = (length == 112 and origin == 0xaca3af) or (length == 144 and origin in (0xb196ca, 0xac77e0)) or (
                origin == 0xaa3a28 and length in (208, 352))
            look = length == 224 and origin == 0xbba08a
            foot = (length, origin) in ((240, 0xb0d567), (240, 0xad44da), (176, 0xb0a6e4))
            collision = (length, origin) in ((32, 0xc872a4), (32, 0xc84a64), (32, 0xc82584), (64, 0xc79ada))
            # 59575: matching utility, temporary clip clone and dense
            # generator output from 58472 via the AA3A10 header.
            matching = (origin, length) in ((0xb0446c, 48), (0xae87aa, 272),
                                             (0xb04b5a, 240), (0xb01609, 80)) or (
                origin == 0xaa3a28 and 512 <= length <= 8192)
            listener = length == 136 and origin == 0xbb1f7a
            time_step = length == 88 and origin == 0xbb80aa
            # BBAFB0 clones both private modifiers through B08A90, including
            # their arrays and variable-length strings with the AA3A10 header.
            expression = (length, origin) in ((112, 0xbbafe2), (112, 0xb08aba), (32, 0xb080c1)) or (
                origin == 0xaa3a28 and 16 < length <= 80)
            trigger_array = length == 32 and origin in (0xae7d6a, 0xae7da5)
            pointer_map = origin == 0xaa6d81 and (length in (2048, 4096, 8192, 16384) or
                descriptor_arena and length in (32768, 65536, 131072, 262144, 524288))
            sync_binding = (length, origin) == (72, 0xbbc87c)
            tag_listener = length == 24 and origin in (0xc44e86, 0xbaf235, 0xbbd21c)  # listener or string payload
            mirror = (length == 80 and origin == 0xafff08) or (origin == 0xaa3992 and 32 < length <= 2080)
            atom = origin == 0xb8cac2 and length in (128, 192, 320, 640, 2048, 4096)
            collision |= (length, origin) in ((960, 0xc076a1), (32, 0xc81b04), (240, 0xb7dea4))
            collision |= origin == 0xc01ffd and length in (64,128,256,384)
            collision |= (length, origin) == (184, 0xb5ff58)
            collision |= (length, origin) == (320, 0xb61784)  # saved dynamic motion
            range_clone = (length, origin) == (112, 0xb0a3ba)
            if sync_binding or range_clone or time_step or atom or collision or tag_listener or expression or mirror or trigger_array or pointer_map or listener or matching or pose or look or foot or prediction or length in (8, 16, 56, 96, 104, 128, 160, 192, 256, 304, 384, 512, 768, 1024, 1536):
                cursor, = struct.unpack("<Q", u.mem_read(STUB + 32, 8))
                assert HEAP <= cursor <= HEAP + capacity - length
                put(STUB + 32, "Q", cursor + ((length + 15) & ~15))
                u.reg_write(x.UC_X86_REG_RAX, cursor)
                return
            assert u.reg_read(x.UC_X86_REG_EDX) == 144
            i = u.mem_read(STUB + 48, 1)[0]
            put(STUB + 48, "B", i+1)
            u.reg_write(x.UC_X86_REG_RAX, CLONES[i])
            return
        if address == STUB + 8:
            return
        resize = address == STUB + 16
        ptr = u.reg_read(x.UC_X86_REG_R9 if resize else x.UC_X86_REG_RDX)
        length, = struct.unpack("<I", u.mem_read(ptr, 4))
        cursor, = struct.unpack("<Q", u.mem_read(STUB + 32, 8))
        # A stack of four wrapper chains can double a 33-record active list.
        growing_records = resize and length <= 96*144 and length % 288 == 0 and length == 2*u.reg_read(x.UC_X86_REG_R8D)
        assert (0 < length <= (131072 if descriptor_arena else 8192) or growing_records) and HEAP <= cursor <= HEAP + capacity - length
        if resize:
            old = u.reg_read(x.UC_X86_REG_RDX)
            count = u.reg_read(x.UC_X86_REG_R8D)
            if count > length:
                # AA3820 shrinks collidable links or sector pointers after unlink.
                origin = int.from_bytes(u.mem_read(u.reg_read(x.UC_X86_REG_RSP), 8), "little") - native.base
                assert origin == 0xaa38a5 and (count,length) in ((128,64),(64,32)), (hex(origin),count,length)
                count = length
            if count:
                u.mem_write(cursor, bytes(u.mem_read(old, count)))
        put(STUB + 32, "Q", cursor + ((length + 15) & ~15))
        u.reg_write(x.UC_X86_REG_RAX, cursor)
    u.hook_add(UC_HOOK_CODE, allocate, begin=STUB, end=STUB + 24)


def machine(native, edges, frames, disabled=-1, seconds=0, capacity=3, start=0, change=99, sync_start=None,
            tracks=None, choice=None, payloads=None):
    t = tracks or Tracks(native, [IDENTITY])
    put, u = t.put, native.u
    t.graph([SM, *CLONES])
    put(STUB + 48, "B", 0)
    put(STUB + 32, "Q", native.machine_scratch)
    put(CONTEXT + 8, "Q", 0x131000)
    put(SM, "Q", native.base + 0x19e37f0)
    put(CONTEXT + 0x18, "Q", QUEUE)
    put(QUEUE, "QI", QUEUE + 64, 128)
    put(SM + 0x48, "i", change)
    put(SM + 0x68, "7i", start, 11, -1, -1, -1, 0, -1)
    put(0x1310d8, "Q", 0x131400)
    put(0x131410, "Q", 0x131500)
    put(0x131500, "i", -1 if sync_start is None else sync_start)
    put(SM + 0x85, "BB", capacity, sync_start is not None)
    template = 0x13bd00
    put(template, "Q", native.base + 0x19e2d88)
    put(template + 0x50, "f", seconds)
    states = choice["states"] if choice else [(i, 1) for i in range(4)]
    if choice:
        put(SM+0x70, "i", choice["event"])
        put(SM+0x86, "B", 2 if choice["randomStart"] else 0)
        put(0x131078, "Q", 0x131560)
        put(0x131560, "II", choice["seed"], choice["seed"])
    count = len(states)
    assert 0 < count <= 32
    put(SM + 0x90, "QII", STATES, count, count)
    put(SM + 0xa8, "Q", TABLE)
    entries, mask, records = (0x133000, 63, 0x134000) if choice else (TABLE+32, 7, 0x138500)
    put(TABLE, "QII", entries, count, mask)
    u.mem_write(entries, b"\xff"*(16*(mask+1)))
    for i, (state_id, weight) in enumerate(states):
        state = records + 128*i
        u.mem_write(state, bytes(128))
        put(STATES + i*8, "Q", state)
        # AA6960 probes linearly from the shifted ID hash.
        slot = ((state_id >> 4) * 0x9e3779b1) & mask
        while u.mem_read(entries + 16*slot, 8) != b"\xff"*8:
            slot = (slot+1) & mask
        put(entries + 16*slot, "QQ", state_id, i)
        put(state + 0x58, "Q", 0x13c000 + 0x210*i)
        put(state + 0x68, "ifB", state_id, weight, state_id != disabled)
        for side in range(2):
            events = NOTIFY + 128*i + 64*side
            put(state + 0x40 + 8*side, "Q", events)
            put(events + 16, "QII", events + 32, 2, 2)
            put(events + 32, "i12xi", 20 + i + 10*side, 40 + i + 10*side)
    put(SM + 0xfc, "i", -1)
    for i in range(4):
        put(SM + 0xb0 + i*16, "QII", 0x13b000 + i*512, 0, 12)
    for i in range(-1, count):
        group = [e for e in edges if e[0] == (-1 if i < 0 else states[i][0])]
        if not group:
            continue
        assert len(group) <= 12 and i < 5
        array = 0x139000 + (i+1)*0x500
        put(SM + 0xa0 if i < 0 else records + 80 + 128*i, "Q", array)
        put(array + 16, "QII", array + 32, len(group), len(group))
        for j, (_, target, event, priority, flags, enter, leave, begin, end, condition) in enumerate(group):
            addr = array + 32 + 72*j
            put(addr, "ii8xii", enter, leave, begin, end)
            if seconds:
                put(addr + 32, "Q", template)
            if condition >= 0:
                put(addr + 40, "Q", native.conditions[condition])
                put(0x131088, "Q", 0x131600)
                put(0x131620, "QII", 0x131700, 1, 1)
                put(0x131704, "B", 3)  # INT32 state sync word
            put(addr + 48, "iiiihh", event, target, -1, -1, priority, flags)
    def snapshot():
        state, = struct.unpack("<i", u.mem_read(SM + 0x80, 4))
        time, _, previous = struct.unpack("<ffi", u.mem_read(SM + 0xf0, 12))
        pending, = struct.unpack("<i", u.mem_read(SM + 0xe8, 4))
        active, = struct.unpack("<i", u.mem_read(SM + 0xb8, 4))
        count, = struct.unpack("<i", u.mem_read(QUEUE + 0x14, 4))
        assert 0 <= count < 128
        emitted = [struct.unpack("<i", u.mem_read(QUEUE + 64 + i*24, 4))[0] for i in range(count)]
        targets = [struct.unpack("<i", u.mem_read(0x13b020 + i*40, 4))[0] for i in range(active)]
        sync, = struct.unpack("<i", u.mem_read(0x131500, 4))
        waiting = [struct.unpack("<i", u.mem_read(0x13b60c + i*24, 4))[0] for i in range(pending)]
        row = [state, previous, time, waiting, targets, emitted, sync]
        if choice:
            row.append(struct.unpack("<I", u.mem_read(0x131564, 4))[0])
        return row
    if payloads:
        payloads.install()
    native.call(0xaf2340, SM, CONTEXT)
    rows = [snapshot()]
    def effects():
        count, = struct.unpack("<i", u.mem_read(SM + 0xb8, 4))
        return [struct.unpack("<Q", u.mem_read(0x13b000 + i*40, 8))[0] for i in range(count)]
    def retain():
        # The fixture owns all clones. Disable destructor calls into the engine heap.
        for effect in effects():
            assert effect in CLONES
            put(effect + 8, "H", 0)
    for events, dt in frames:
        for event in events:
            put(EVENT, "i", event)
            native.call(0xaf2940, SM, CONTEXT, EVENT)
            retain()
            rows.append(snapshot())
        # Explicit child-first test schedule, END_MODE_NONE. Supply the
        # activation timer and refresh remaining as in 59962.
        for effect in effects():
            duration, = struct.unpack("<f", u.mem_read(effect + 0x50, 4))
            age, = struct.unpack("<f", u.mem_read(effect + 0x84, 4))
            put(effect + 0x80, "f", duration - age)
            native.call(0xb1b7c0, effect, CONTEXT, xmm2=dt)
        native.call(0xaf2690, SM, CONTEXT, xmm2=dt)
        retain()
        rows.append(snapshot())
    return dict(edges=edges, disabled=disabled, frames=frames, rows=rows, seconds=seconds,
                capacity=capacity, start=start, change=change, syncStart=sync_start, choice=choice)


def effect_registry(native):
    # 59492 unwraps two special generator classes. The fixture has neither.
    put = native.movement.put
    registry = 0x13f000
    put(native.base + 0x3260f70, "Q", registry)
    put(registry, "Q", registry)
    put(registry + 32, "QQ", registry + 64, registry + 64)
    native.u.mem_write(registry + 64, b"\x48\x89\xc8\xc3")  # return this
    put(CHARACTER + 0x60, "Q", registry + 128)
    put(native.base + 0x325a808, "Q", registry + 192)  # single-threaded refcounts


def resolved_effects(native):
    # The fixture has no reflection registry. Mark only the cloned
    # effect's field offsets as pre-resolved before ADBA30 runs.
    def resolved(u, address, size, data):
        node = u.reg_read(x.UC_X86_REG_RCX)
        if node in CLONES:
            native.movement.put(node+0x28, "B", 1)
    site = native.base + 0xaf130d
    return native.u.hook_add(UC_HOOK_CODE, resolved, begin=site, end=site)


def graph_steps(native, cues, frames, starts=None, loop=True, rate=1, markers=(), duration=1,
                seconds=0, mode=0, fraction=0, sync=None, flags=None, capacity=3, reentry=0, tree=None,
                modifiers=None, nested=None, direct=None, trims=None, enforced=None, ping_pong=None, overlays=None,
                trace_modes=False, cycle=4, payloads=None, foot_writers=None, horizons=False, powered=None,
                reference=None, sequence=None, participant=None, generator_effect=None):
    """65200 -> 58510. Direct clips or trees with up to six leaves."""
    edges = [(i, (i+1) % cycle, 1, 0, 0, -1, -1, -1, -1, -1) for i in range(4)]
    if not seconds and not reference and not sequence and not participant and not (tree and tree.get("stayOnEntry")):
        edges += [(1, 3, 21, 0, 0, -1, -1, -1, -1, -1)]
    tracks = Tracks(native, [IDENTITY]*(4 if overlays else 1))
    probe = None
    if payloads:
        assert not (nested or modifiers or overlays)
        probe = NotificationProbe(native, payloads)
    machine(native, edges, [], seconds=seconds, capacity=capacity, tracks=tracks,
            payloads=probe if payloads else None)
    u, put = native.u, native.movement.put
    graph, clip = 0x131000, 0x13c010
    put(CONTEXT + 8, "Q", 0)
    put(CHARACTER + 0x80, "Q", QUEUE)
    if seconds:
        effect_registry(native)
        for i in range(4):
            template = 0x13bc00 + 0x100*i
            put(0x139000 + (i+1)*0x500 + 64, "Q", template)
            put(template, "Q", native.base + 0x19e2d88)
            put(template + 0x48, "BB", reentry, mode)
            put(template + 0x50, "ffH", seconds, fraction, flags[i] if flags else 2 if sync else 0)
    clips = [clip + (i*0x210 if starts else 0) for i in range(len(starts) if starts else 4)]
    words = None
    states = clips
    bound_effect = direct and direct.get("effect")
    if direct:
        from native_blender import bind_reals
        put(SM + 0x7c, "i", -1)
        fields = [[0x64, 0x60] if direct["start"] else [0x64] for _ in clips]
        if direct.get("controlled"):
            fields = [[0x6c]]*len(clips)
        if bound_effect:
            templates = [0x13bc00+256*i for i in range(4)]
            for template in templates:
                put(template+0x5a, "B", direct.get("endMode", 0))
            fields = direct.get("effectFields", [0x50])
            words, count = bind_reals(put, graph, templates, [fields]*4, 0x13f300)
            hook = resolved_effects(native)
            if 0x54 in fields:
                bound_effect = "fraction"
        else:
            words, count = bind_reals(put, graph, clips, fields, 0x13f300)
        put(words, f"{count}f", *direct["initial"])
    if tree:
        from native_tree import blender_node, selector_binding, selector_node
        from native_blender import bind_reals
        put(SM + 0x7c, "i", -1)
        nodes = [0x13a910, 0x13ac20, 0x13b830][:len(tree["groups"])]
        selectors = tree.get("selectors", [False]*len(nodes))
        for index, (node, group, selector) in enumerate(zip(nodes, tree["groups"], selectors)):
            children = [clips[i] if i >= 0 else nodes[-1-i] for i in group]
            if selector:
                selector_node(native, node, children)
            else:
                flags_for_node = tree.get("groupFlags", {}).get(str(index), tree["blendFlags"])
                blender_node(native, node, children, flags_for_node, [.7]+[1]*(len(children)-1))
                if tree.get("subtract") == index:
                    put(node+0x5c, "B", 1)
        states = [clips[i] if i >= 0 else nodes[-1-i] for i in tree["states"]]
        bound = clips if tree.get("rates") else []
        fields = [[0x58 if s else 0x4c] for s in selectors] + [[0x64]]*len(bound)
        if tree.get("controlled"):
            bound = [clips[1]]
            fields.append([0x6c])
        if tree.get("durations"):
            assert not bound and not direct
            bound = [0x13bc00+256*i for i in range(4)]
            fields += [[0x50]]*4
            hook = resolved_effects(native)
            bound_effect = True
        words, count = bind_reals(put, graph, nodes + bound, fields, 0x13f300)
        for i, selector in enumerate(selectors):
            if selector:
                selector_binding(put, 0x13f300, i, 4)
        assert count <= 9
        put(words, f"{count}f", *tree["initial"])
    if modifiers and "arms" in modifiers:
        # Replace only the generator pointer in each descriptor, preserving
        # all keys, world weights and graph-local REAL bindings.
        slots = [nodes[group]+384+128*slot+0x30 for group, slot in modifiers["arms"]]
        children = [struct.unpack("<Q", u.mem_read(p, 8))[0] for p in slots]
    if modifiers and any(key in modifiers for key in ("speed", "damping", "interp", "timeStep", "look", "turn", "ranges")):
        if "ranges" in modifiers:
            from native_ranges import RangeProbe as ScalarProbe
        elif "timeStep" in modifiers:
            from native_interp import StepProbe as ScalarProbe
        elif "turn" in modifiers:
            from native_turn import TurnProbe as ScalarProbe
        elif "look" in modifiers:
            from native_look import LookProbe as ScalarProbe
        elif "speed" in modifiers:
            from native_speed import SpeedProbe as ScalarProbe
        elif "interp" in modifiers:
            from native_interp import InterpProbe as ScalarProbe
        elif "twist" in modifiers:
            from native_twist import TwistProbe as ScalarProbe
        elif "vector" in modifiers:
            from native_damping import VectorProbe as ScalarProbe
        else:
            from native_damping import DampingProbe as ScalarProbe
        if tree:
            # The two ladders consume the modifier output.
            for i in range(len(nodes)):
                put(0x13f300 + 1024 + i*256 + 64 + 28, "i", 3)
            words = None
        if "arms" in modifiers:
            probe = ScalarProbe(native, graph, children, modifiers, clips + nodes)
            wrappers = probe.wrappers
        else:
            # Keep nested blenders in the fixture's identity map too: only
            # the selected modifiers are cloned by this probe.
            probe = ScalarProbe(native, graph, states, modifiers, clips + nodes if tree else [])
            states = probe.wrappers
    elif modifiers and "sharedDrives" in modifiers:
        from native_shared_drives import DriveProbe
        probe = DriveProbe(native, graph, states, modifiers)
        states = probe.wrappers
    elif modifiers and "contactBones" in modifiers:
        from native_contacts import ContactProbe
        probe = ContactProbe(native, graph, states, modifiers)
        states = probe.wrappers
    elif modifiers and "edgeSlots" in modifiers:
        from native_edges import EdgeProbe
        probe = EdgeProbe(native, graph, states, modifiers)
        states = probe.wrappers
    elif modifiers and "counter" in modifiers:
        from native_signals import SignalProbe
        probe = SignalProbe(native, graph, states, modifiers)
        states = probe.wrappers
    elif modifiers and "expressions" in modifiers:
        from native_evaluate import Probe
        probe = Probe(native, graph, states, modifiers)
        states = probe.wrappers
    elif modifiers:
        from native_modifiers import wrap
        if "arms" in modifiers:
            wrappers, probe = wrap(native, graph, children, modifiers)
        else:
            states, probe = wrap(native, graph, states, modifiers)
    if modifiers and "arms" in modifiers:
        for ptr, wrapper in zip(slots, wrappers, strict=True):
            put(ptr, "Q", wrapper)
    if modifiers and modifiers.get("generateLatch"):
        from native_modifiers import LatchJob
        probe = LatchJob(probe, graph, tracks)
    if tree and tree.get("repeatWrapper"):
        states[3] = states[1]
    if tree and tree.get("clipReturn"):
        states[2] = states[0]
        probe = ReturningWrapperJob(probe, graph, tracks)
    if foot_writers:
        from native_scene_foot import wrap_feet
        states = wrap_feet(native, states, *foot_writers)
    if powered:
        from native_drive import wrap_powered
        states = wrap_powered(native, states, *powered)
    if reference:
        from native_tracks import REFERENCE
        from native_tree import blender_node, selector_binding, selector_node
        pose, group = 0x13b710, 0x13b800
        put(REFERENCE, "f", 7)
        put(pose, "Q", native.base+0x19dea60)
        put(pose+40, "B", 1)
        states = clips.copy()
        if reference in ("selector", "changing"):
            selector_node(native, group, [pose, clips[1], pose])
            if reference == "changing":
                from native_blender import bind_reals
                put(SM + 0x7c, "i", -1)
                words, _ = bind_reals(put, graph, [group], [[0x58]], 0x13f300)
                selector_binding(put, 0x13f300, 0, 4)
        elif reference in ("blend", "syncFirst", "syncLast"):
            children = [pose, clips[1]] if reference != "syncLast" else [clips[1], pose]
            blender_node(native, group, children, int(reference != "blend"), [int(c != pose) for c in children])
            for j, child in enumerate(children):
                put(group+384+j*128+64, "f", .375 if child == pose else 1)
        else:
            assert reference == "direct"
            group = pose
        states[1] = group
        probe = TreePoseJob(native, graph, tracks)
        probe.clockless = True
    if sequence:
        from native_sequence import SequenceJob
        from native_blender import bind_reals
        put(SM + 0x7c, "i", -1)
        states = clips.copy()
        states[1] = 0x13b710
        words, _ = bind_reals(put, graph, [states[1]], [[0x54]], 0x13f300)
        probe = SequenceJob(native, graph, tracks, states[1], sequence)
    graph_nodes(native, graph, [states[0], SM], clips, starts, loop, sync or
                [(duration, rate, list(enumerate(markers)))]*len(clips), cues, bool(seconds) and not participant)
    if participant:
        states = clips.copy()
        probe = participant(graph, clips, tracks)
        states[1] = probe.root
    if generator_effect:
        endpoints = clips.copy()
        probe = generator_effect(graph, endpoints, tracks)
        if not tree:
            states = endpoints
    for i, node in enumerate(states):
        put(0x138558 + 128*i, "Q", node)
    for index in (modifiers or {}).get("deltaClips", []):
        put(0x13e100+index*128+64, "B", 1)
    if trims:
        for node, trim in zip(clips, trims, strict=True):
            put(node+0x58, "ff", *trim)
    if enforced:
        for node, length in zip(clips, enforced, strict=True):
            put(node+0x68, "f", length)
    if ping_pong is not None:
        for node in clips:
            put(node+0x72, "BB", 3, ping_pong)
    if (tree or direct or {}).get("controlled"):
        for node in clips[1:3] if tree else clips:
            put(node+0x72, "B", 2)
            put(node+0x6c, "f", .375)
    if nested:
        from native_nested import install
        if nested.get("wrapper") and nested["wrapper"].get("additive"):
            put(0x13e100+4*128+64, "B", 1)
        probe = install(native, graph, states, nested, tracks)
        if nested.get("reparent", {}).get("bound"):
            hook = resolved_effects(native)
            words = probe.modifier.words+24
            bound_effect = True
        if "parallel" in nested:
            # MachineWords owns the first six output words.
            config = nested["parallel"]
            has_inputs = config.get("bridge", {}).get("bound") or config.get("syncSelectors") or any(k in config for k in
                ("selector", "selectorOwner", "split", "directions", "hands", "alias", "machineKey"))
            words = probe.modifier.words+24 if has_inputs else None
    if overlays:
        from native_sparse import EffectProbe
        probe = EffectProbe(tracks, graph, clips, overlays)
    strings = None
    if modifiers and "strings" in modifiers:
        # Inspect the saved event properties before the scheduler clones any
        # modifier. Keep the fixture's IDs, including repeated slots.
        if "ranges" in modifiers:
            slots = probe.event_slots
        elif "alarm" in modifiers:
            slots = [node+88 for node in probe.timers]
        else:
            offsets = (88, 112, 136) if "edgeSlots" in modifiers else (168,) if "look" in modifiers else (88,)
            slots = [node+offset for node in probe.names for offset in offsets]
        values = [(struct.unpack("<i", u.mem_read(slot, 4))[0], text)
                  for slot, text in zip(slots, modifiers["strings"], strict=True)]
        strings = NotificationProbe(native, values)
        strings.install_slots(slots)
    clones = None
    if tree and tree.get("cloneClips"):
        from native_modifiers import Probe
        assert states[0] in nodes and probe is None
        clones = Probe(native, None, [], [])
        # AF1188 adds each new runtime pointer to this index. The group
        # and machine are fixture-owned; every clip uses the real maps.
        clones.clip_map = {clip: i for i, clip in enumerate(clips)}
        clones.clone_nodes(graph, {SM, *nodes}, clones.clip_map, 0)
    put(CONTEXT + 8, "Q", graph)
    if states[0] in clips:
        if direct:
            native.call(0xadba30, states[0], CONTEXT)
        native.call(0xae7b20, states[0], CONTEXT)
    elif tree and not modifiers:
        native.call(0xadba30, states[0], CONTEXT)
        native.call(0xb034e0 if selectors[nodes.index(states[0])] else 0xb018b0, states[0], CONTEXT)
    native.call(0xb29f40, graph, CONTEXT)
    put(CONTEXT + 8, "Q", 0)
    if tree and tree.get("syncReturn"):
        probe = TreePoseJob(native, graph, tracks)
    result = machine_frames(native, graph, clips, frames, starts, seconds, words, tracks,
                            probe,
                            trace_modes or tree and tree.get("returning"),
                            bound_effect or nested and nested.get("parallel", {}).get("bridge", {}).get("bound"),
                            collect=cycle != 4,
                            strings=strings, horizons=horizons, clones=clones)
    if bound_effect:
        u.hook_del(hook)
    if payloads:
        result["payloads"] = payloads
    if reference:
        result["reference"] = reference
    if sequence:
        result["sequence"] = sequence
    return result | dict(
        cues=cues, frames=frames, starts=starts, loop=loop, rate=rate, markers=markers, duration=duration,
        seconds=seconds, mode=mode, fraction=fraction, sync=sync, flags=flags, capacity=capacity, reentry=reentry,
        tree=tree, modifiers=modifiers, nested=nested, direct=direct, trims=trims, enforced=enforced,
        pingPong=ping_pong, assets=probe.assets if overlays else None, traceModes=trace_modes, cycle=cycle)


class NotificationProbe:
    """Track the second qword in the 24-byte FIFO and at AF2940."""
    def __init__(self, native, payloads):
        self.native, self.payloads = native, payloads
        self.delivered = []
        self.values = {0: None}

    def install(self, child=None):
        if child is None:
            slots = [NOTIFY + 64*(i//2) + 32 + 16*(i%2) for i in range(16)] + [SM+0x48]
        else:
            slots = [child+0x320+state*0x200+side*64 for state in range(2) for side in range(2)]
            slots.append(child+0x48)
            # Two authored triggers on each of the child's two clips.
            slots.extend(0x13e800+256*k+72+32*j for k in (1, 2) for j in range(2))
            for slot in slots[6::2]:
                self.native.movement.put(slot+17, "B", 1)  # second cue is elapsed-time (acyclic)
        self.install_slots(slots)

    def install_slots(self, slots):
        self.write_slots(slots)
        at = self.native.base+0xaf2940
        self.hook = self.native.u.hook_add(UC_HOOK_CODE, self.observe, begin=at, end=at)

    def write_slots(self, slots, storage=NOTIFY+1024):
        u, put = self.native.u, self.native.movement.put
        for i, (slot, (event, text)) in enumerate(zip(slots, self.payloads, strict=True)):
            ptr = 0
            if text is not None:
                ptr = storage+64*i
                put(ptr, "Q8xQ", self.native.base+0x19dd3d8, ptr+24)
                raw = text.encode("ascii")+b"\0"
                assert len(raw) <= 40
                u.mem_write(ptr+24, raw)
                self.values[ptr] = text
            put(slot, "i4xQ", event, ptr)

    def read(self, record):
        key, = struct.unpack("<Q", self.native.u.mem_read(record+8, 8))
        return self.values[key]

    def observe(self, u, address, size, data):
        self.delivered.append(self.read(u.reg_read(x.UC_X86_REG_R8)))

    def begin(self):
        self.delivered.clear()

    def snapshot(self):
        head, _, count = struct.unpack("<III", self.native.u.mem_read(QUEUE+12, 12))
        return [self.delivered.copy(), [self.read(QUEUE+64+24*((head+i) % 128)) for i in range(count)]]

    def close(self):
        self.native.u.hook_del(self.hook)


def notification_vectors(native):
    values = (None, "", "Camera3rd [Cam3]", "DLC02AnimObjectHeart")
    for duplicate, shift, fade, mode in itertools.product((False, True), range(4), (0, .25), (1, 2, 3)):
        if not fade and mode != 1:
            continue
        payloads = [(20+i//4+10*((i//2)%2)+20*(i%2 and not duplicate), values[(i+shift)%4])
                    for i in range(16)] + [(99, values[shift])]
        frames = [([1, 20] if i in (1, 4, 9, 15, 21, 28) else [30, 99], .0625) for i in range(34)]
        yield graph_steps(native, [(.125, 20), (.375, 30)], frames, [0, .125, 0, .25],
                          seconds=fade, mode=mode, payloads=payloads)
    from native_nested import scenario
    native.u.mem_map(0x940000, 0xb000)
    try:
        for partial, mode, shift, target in itertools.product((False, True), range(4), range(4), (22, 32)):
            ids = list(range(100))
            for a, b in ((2, 23), (60, 40), (61, 41), (62, 42), (63, 43), (98, 88)):
                ids[a], ids[b] = ids[b], ids[a]
            if partial:
                ids[10], ids[61], ids[98] = 100, 101, 102
            fade = .1875 if mode else 0
            wait = [[]]*5
            sequence = [[], [1], *wait, [23, 40], *wait, [4], *wait, [3], *wait]
            events = [60, 62, 61, 63, 98] + [e+(k if fade else 0) for k in (1, 2) for e in (5, 10)]
            payloads = [(e, values[(i+shift)%4]) for i, e in enumerate(events)]
            yield scenario(native, target, -1, 4, fade, mode or 1, .0625, sequence,
                           bool(fade), cues=[(.25, 5), (.3125, 10)], link=ids, payloads=payloads)
    finally:
        native.u.mem_unmap(0x940000, 0xb000)


def graph_nodes(native, graph, active, clips, starts, loop, specs, cues, distinct):
    """Initialized active-node rebuild path (60079 -> 59319), up to six clip bindings."""
    u, put = native.u, native.movement.put
    infos, binding, anim, triggers = 0x132000, 0x13e100, 0x13e500, 0x13e800
    assert 0 < len(clips) <= 6
    put(native.base + 0x3260f60, "B", 1)
    put(0x121090, "Q", STUB + 8)
    put(graph, "Q", native.base + 0x19c09f0)
    put(graph + 0x80, "Q", active[-1])
    put(graph + 0x88, "Q", graph + 0x600)
    put(graph + 0x640, "QII", graph + 0x700, 100, 100)
    put(graph + 0xa8, "Q", graph + 0x900)
    put(graph + 0x900, "QII", graph + 0x920, 1, 16)
    put(graph + 0x200, "QII", infos, len(active), len(active))
    put(graph + 0x218, "I", len(active))
    u.mem_write(graph + 0x300, b"\xff"*128)
    for i, node in enumerate(active):
        info = infos + i*144
        native.info(info, 1, [], 0)
        put(info + 0x50, "QQQ", node, node, graph)
        put(info + 0x78, "i", len(active)-1 if i < len(active)-1 else -1)
        put(info + 0x85, "B", 1)
        put(info + 0x88, "B", 1)
        put(node + 0x28, "B", 1)  # binding cache initialized, empty
        put(graph + 0x300 + 16*((node >> 4) & 7), "QQ", node, i)
    put(CHARACTER + 0x68, "Q", binding - 512)
    put(binding - 496, "QII", binding - 480, len(clips), len(clips))
    for i, node in enumerate(dict.fromkeys(clips)):
        length, speed, points = specs[i]
        put(node, "Q", native.base + 0x19e3418)
        put(node + 0x28, "B", 1)
        put(node + 0x60, "ff", starts[i] if starts else 0, speed)
        put(node + 0x70, "h", i)
        put(node + 0x72, "B", loop[i] if isinstance(loop, list) else loop)
        slot = binding - 384 + 64*i
        put(binding - 480 + i*8, "Q", slot)
        put(slot + 16, "Q", binding + i*128)
        put(binding + i*128 + 0x18, "Q", anim + i*128)
        put(anim + i*128, "Q8xIfI", native.base + 0x1a0b998, 1, length, 1)
        all_cues = list(cues)
        for key, time in points:
            put(graph + 0x700 + (70+key)*4, "I", 3)  # silent sync point
            all_cues.append((time, 70+key))
        assert len(all_cues) <= 6
        array = triggers + 256*i
        put(node + 0x50, "Q", array)
        put(array + 16, "QII", array + 64, len(all_cues), len(all_cues))
        for j, (time, event) in enumerate(all_cues):
            put(array + 64 + j*32, "f4xI", time, event + (i if distinct and j < len(cues) else 0))


def machine_frames(native, graph, clips, frames, starts, seconds, words, tracks, probe=None, controls=False,
                   bound_effect=False, collect=False, strings=None, horizons=False, clones=None):
    u, put, clip = native.u, native.movement.put, clips[0]
    def word(address):
        return struct.unpack("<i", u.mem_read(address, 4))[0]
    rows = []
    passes = []
    activated, deactivated, updates = [], [], []
    clip_steps, effect_steps, seeks = [], [], []
    linked = getattr(probe, "linked", False)
    slot = clones.clip_map.__getitem__ if clones else clips.index
    def observe(u, address, size, data):
        if address == native.base + 0xacd4b0:
            passes.append([])
        elif address in (native.base + 0xaf2940, native.base + 0xacfc70):
            if linked or u.reg_read(x.UC_X86_REG_RCX) == SM:
                passes[-1].append(word(u.reg_read(x.UC_X86_REG_R8)))
        elif address == native.base + 0xae90a0:
            target, = struct.unpack("<f", struct.pack("<I", u.reg_read(x.UC_X86_REG_XMM1) & 0xffffffff))
            seeks.append((slot(u.reg_read(x.UC_X86_REG_RCX)), target))
        elif address in (native.base + 0xae8210, native.base + 0xb1b7c0, native.base + 0xb1c9b0):
            delta, = struct.unpack("<f", struct.pack("<I", u.reg_read(x.UC_X86_REG_XMM2) & 0xffffffff))
            if address == native.base + 0xae8210:
                updates.append(slot(u.reg_read(x.UC_X86_REG_RCX)))
                clip_steps.append(delta)
            else:
                effect_steps.append(delta)
        else:
            log = activated if address == native.base + 0xae7b20 else deactivated
            log.append(slot(u.reg_read(x.UC_X86_REG_RCX)))
    hooks = [u.hook_add(UC_HOOK_CODE, observe, begin=native.base+a, end=native.base+a)
             for a in (0xacd4b0, 0xacfc70 if linked else 0xaf2940, 0xae7b20, 0xae85b0, 0xae8210, 0xb1b7c0, 0xb1c9b0, 0xae90a0)]
    checkpoint = None
    if getattr(probe, "visit_order", False):
        # A zero-weight master still updates. Observe the actual visitor
        # after the first dispatch, independently of AE8210 and the pose.
        visits = []
        def visitor(u, address, size, data):
            visits.append(slot(u.reg_read(x.UC_X86_REG_R9)))
        at = native.base + 0xbe1c00
        hooks.append(u.hook_add(UC_HOOK_CODE, visitor, begin=at, end=at))
        def pause(u, address, size, data):
            if probe.before is None:
                u.emu_stop()
        at = native.base + 0xadaf01
        hooks.append(u.hook_add(UC_HOOK_CODE, pause, begin=at, end=at))
        def before_update():
            saved = bytes(u.mem_read(OUTPUT, 512))
            previous = bytes(u.mem_read(CONTEXT+8, 8))
            put(CONTEXT+8, "Q", graph)
            visits.clear()
            n = tracks.visit(SM, 0, 0x133000)
            assert n == len(visits)
            probe.before = visits.copy()
            visits.clear()
            u.mem_write(CONTEXT+8, previous)
            u.mem_write(OUTPUT, saved)
        checkpoint = (0xadaf01, before_update)
    if horizons:
        from native_cadence import ActiveDeadlines
        scan = ActiveDeadlines(native, graph, clips)
        hooks.append(scan.hook)
        scan.sample()
    for events, dt, *inputs in frames:
        if clones:
            clones.begin()
        if strings:
            strings.begin()
        if probe:
            probe.begin(*inputs)
        if words:
            put(words, f"{len(inputs[0])}f", *inputs[0])
        passes.clear()
        activated.clear()
        deactivated.clear()
        updates.clear()
        clip_steps.clear()
        effect_steps.clear()
        seeks.clear()
        for event in events:
            tail = word(QUEUE + 16) % 128
            put(QUEUE + 64 + tail*24, "i20x", event)
            put(QUEUE + 16, "II", tail+1, word(QUEUE + 20)+1)
        if checkpoint:
            probe.before = None
        native.call(0xadae70, rdx=CONTEXT, r8=CHARACTER, xmm0=dt, limit=300000, checkpoint=checkpoint)
        head, count = word(QUEUE+12), word(QUEUE+20)
        queue = [word(QUEUE + 64 + ((head+i) % 128)*24) for i in range(count)]
        # Inspect the rebuilt active list, not the state's target pointer.
        array, = struct.unpack("<Q", u.mem_read(graph+0x98, 8))
        records, count = struct.unpack("<QI", u.mem_read(array, 12))
        clocks = []
        live_clips = []
        for i in range(count):
            node, = struct.unpack("<Q", u.mem_read(records + 144*i + 0x58, 8))
            if node in (clones.clones if clones else clips):
                live_clips.append(node)
                local, = struct.unpack("<f", u.mem_read(node+0xf0, 4))
                clocks.append([slot(node), local])
        time, = struct.unpack("<f", u.mem_read(SM+0xf0, 4))
        assert len(passes) == 2
        targets = [word(0x13b020 + 40*i) for i in range(word(SM+0xb8))]
        ages, durations = [], []
        for i in range(len(targets)):
            effect, = struct.unpack("<Q", u.mem_read(0x13b000 + i*40, 8))
            age_offset = 0x78 if getattr(probe, "generator_effect", False) else 0x84
            ages.append(struct.unpack("<f", u.mem_read(effect + age_offset, 4))[0])
            if bound_effect:
                if bound_effect == "fraction":
                    duration, fraction, remaining = struct.unpack("<ff40xf", u.mem_read(effect + 0x50, 52))
                    durations.append((duration, remaining, fraction))
                else:
                    durations.append(struct.unpack("<f44xf", u.mem_read(effect + 0x50, 52)))
        row = [word(SM+0x80), time, clocks, queue, *passes, activated.copy(), deactivated.copy(),
               updates.copy(), targets, ages, clip_steps.copy(), effect_steps.copy()]
        if words or collect or getattr(probe, "collect", False):
            # The visitor's output aliases the state notification arrays.
            saved = bytes(u.mem_read(OUTPUT, 512))
            put(CONTEXT + 8, "Q", graph)
            n = tracks.visit(SM, .025, 0x133000)
            put(CONTEXT + 8, "Q", 0)
            assert 0 <= n <= len(clips) and (n or getattr(probe, "clockless", False))
            row.append([struct.unpack("<ffff", u.mem_read(OUTPUT + 0x108 + i*32, 16)) for i in range(n)])
            u.mem_write(OUTPUT, saved)
        if starts is None and seconds:
            data, count = struct.unpack("<QI", u.mem_read(clip + 0xe0, 12))
            assert 0 <= count <= 2
            row.append(struct.unpack("<f", u.mem_read(clip + 0xf4, 4))[0])
            row.append([struct.unpack("<fff", u.mem_read(data + 16*j, 12)) for j in range(count)])
        if probe:
            row.append(probe.snapshot())
            if checkpoint:
                assert len(visits) == n
                row[-1].append([probe.before, visits.copy()])
            if strings:
                # Generation (look-at) can append after both FIFO passes.
                row[-1].append(strings.snapshot())
            if getattr(probe, "generates_events", False):
                head, count = word(QUEUE+12), word(QUEUE+20)
                row[3] = [word(QUEUE+64+((head+i) % 128)*24) for i in range(count)]
        if controls:
            samples = []
            for node in live_clips:
                data, size = struct.unpack("<QI", u.mem_read(node+0xe0, 12))
                assert 0 <= size <= 2
                samples.append([struct.unpack("<f", u.mem_read(node+0xf4, 4))[0],
                                [struct.unpack("<fff", u.mem_read(data+16*j, 12)) for j in range(size)],
                                bool(u.mem_read(node+0x104, 1)[0]), bool(u.mem_read(node+0x106, 1)[0])])
            row.append(samples)
        if bound_effect:
            row.append(durations)
        row.append(seeks.copy())
        rows.append(row)
        if horizons:
            scan.sample()
    for hook in hooks:
        u.hook_del(hook)
    if clones:
        clones.close()
    if probe:
        probe.close()
    if strings:
        strings.close()
    return dict(rows=rows, horizons=scan.samples) if horizons else dict(rows=rows)


def clip_returns(native):
    """Revisit a live direct generator through one or two intervening states."""
    for cycle, mode, reentry, loop, dt, capacity in itertools.product(
            (2, 3), (1, 2, 3), range(4), (False, True), (1/30, .0625), (2, 3)):
        shapes = [(d, r, [(0, .125), (1, .7*d)]) for d, r in ((.875, 1), (1.2, .75), (1.375, 1.3), (2, 1))]
        events = (1, 4, 6, 8, 10)
        frames = [([1] if i in events else [], dt) for i in range(26)]
        yield graph_steps(native, [(0, 5), (.25, 10), (.35, 13), (.44, 12)], frames, [.125, 0, .2, .3],
                          seconds=.4375, mode=mode, reentry=reentry, loop=loop, sync=shapes, flags=[0]*4,
                          capacity=capacity, trace_modes=True, cycle=cycle)


def duration_vectors(native):
    """B1B750/B1C160: activation, changing the deadline and interrupting a live effect."""
    for dt, sync, root, layout, schedule in itertools.product(
            (1/30, .0625), (False, True), (0, 1, 4), range(5), range(3)):
        shapes = [(d, r, [(0, .125), (1, .7*d)]) for d, r in ((1, 1), (1.2, .75), (1.375, 1.3), (2, 1))]
        frames = []
        for i in range(24):
            seconds = [.3125, .125 if i < 3 else .5, .5 if i < 5 else .0625,
                       0 if i < 3 else .25, .375 if i < 5 else 0][layout]
            events = [1] if i in ((1,), (1, 4, 7), (1, 12, 14))[schedule] else []
            frames.append((events, dt, [seconds, .375 if i < 8 else .25, .15625, .5]))
        yield graph_steps(native, [(0, 5), (.35, 25), (.52, 14)], frames, [0, .125, .2, .3],
                          seconds=.75, mode=1, sync=shapes if sync else None, flags=[root | (2 if sync else 0)]*4,
                          direct=dict(effect=True, start=False, initial=[.625]*4))


def deadline_vectors(native):
    """B1C160: source end, capped duration, and a synchronized effect's own clock."""
    for end, loop, sync, dt, delay, interrupt in itertools.product(
            (1, 2), (False, True), (0, 1, 2), (1/30, .0625), (1, 6, 12), (False, True)):
        shapes = [(d, r, [(0, .125), (1, .7*d)] if sync == 2 else [])
                  for d, r in ((.5, 1), (1.2, .75), (1.375, 1.3), (2, 1))]
        events = (delay, delay+2) if interrupt else (delay,)
        frames = [([1] if i in events else [], dt, [.3125 if i <= delay+3 else .25, .375, .25, .5])
                  for i in range(32)]
        yield graph_steps(native, [(0, 5), (.25, 25)], frames, [0, .125, .2, .3], loop=loop,
                          seconds=.75, mode=1, sync=shapes, flags=[2 if sync else 0]*4,
                          direct=dict(effect=True, start=False, endMode=end, initial=[.625]*4))


def fraction_vectors(native):
    """B1BF8D: independent seeks with bound effect or destination fields and wrapper chains."""
    native.u.mem_map(0x924000, 4096)
    for loop, dt, fraction, schedule in itertools.product(
            (False, True), (1/30, .0625), (.25, .8125, 1), ((2, 14), (3, 5), (2, 2))):
        shapes = [(d, r, [(0, .125), (1, d*.675)]) for d, r in ((1, 1), (1.2, .75), (1.375, 1.3), (2, 1))]
        events = [([1]*schedule.count(i), dt) for i in range(24)]
        for fields in ([84], [80, 84], [84, 80], None):
            def values(step):
                result = []
                for j in range(4):
                    if fields:
                        phase = fraction if step in schedule else .5 if step % 2 else 0
                        result.extend(phase if field == 84 else .3125 for field in fields)
                    else:
                        result.extend(([.75, 1, 1.4, .45, 1.1][(step+j)%5], [.125, .375, 0, .25][(step//3+j)%4]))
                return result
            direct = dict(start=not fields, initial=values(-1))
            if fields:
                direct.update(effect=True, effectFields=fields)
            frames = [(e, t, values(i)) for i, (e, t) in enumerate(events)]
            yield graph_steps(native, [(0, 5), (.37, 18)], frames, [0, .125, .2, .3], loop=loop,
                              seconds=.375, mode=1, sync=shapes, flags=[0]*4, direct=direct,
                              fraction=0 if fields else fraction)
        for depth in (1, 3):
            spec = dict(alarm=.125, event=60, reverse=False, slot=2)
            if depth > 1:
                spec["depth"] = depth
            yield graph_steps(native, [(0, 5), (.37, 18)], [(e, t, 0) for e, t in events],
                              [0, .125, .2, .3], loop=loop, seconds=.375, mode=1, sync=shapes,
                              flags=[0]*4, modifiers=spec, fraction=fraction)
    native.u.mem_unmap(0x924000, 4096)


def tree_fractions(native):
    """Seek synchronized blender subtrees, skip inactive records and test flag 2 precedence."""
    for layout, loop, dt, markers, schedule, sync in itertools.product(
            range(4), (False, True), (1/30, .0625), (False, True), ((2,), (2, 4), (2, 2)), (False, True)):
        if layout == 0 and sync:
            continue
        shapes = [(d, r, [(0, .125), (1, d*.675)] if markers else [])
                  for d, r in ((1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (1.5, 1.1))]
        groups = [[1, -2], [2, 4]] if layout == 2 else [[1, 2]]
        tree = dict(groups=groups, states=[0, -1, 3, 0], blendFlags=16 if layout == 0 else 17,
                    initial=[.5]*len(groups))
        if layout == 3:
            tree.update(selectors=[True], initial=[0])
        frames = [([1]*schedule.count(i), dt, [(i//4) % 2] if layout == 3 else
                   [[.5, .25, 1, .75, .125][(j+i//3)%5] for j in range(len(groups))]) for i in range(20)]
        yield graph_steps(native, [(0, 5), (.37, 18)], frames, [0, .125, .2, .3, .15], loop=loop,
                          seconds=.375, mode=1, sync=shapes, flags=[2 if sync else 0]*4, tree=tree, fraction=.625)


def dormant_vectors(native):
    """Two live parents can reference the same dormant clip or group."""
    for shared, owner, dt, mode, flags in itertools.product((2, -3), (0, 1, 2), (1/30, .1), (1, 2, 3), (16, 17)):
        groups = [[1, shared], [3, shared]] + ([[2, 4]] if shared < 0 else [])
        tree = dict(groups=groups, states=[0, -1, -2, 0], blendFlags=flags, initial=[0]*len(groups), dormant=True)
        shapes = [(d, r, [(0, .125), (1, .7*d)]) for d, r in ((1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (1.7, .85))]
        frames = []
        for i in range(26):
            # Retire the shared branch entirely for at least one update
            # before re-entering it under the other descriptor.
            a = .5 if 1 <= i < (10 if owner == 1 else 4) else 0
            b = .75 if i >= (6 if owner == 2 else 13) else 0
            frames.append(([1] if i in (1, 6) else [], dt, [a, b] + ([.25] if shared < 0 else [])))
        yield graph_steps(native, [(0, 5), (.08, 12), (.37, 18)], frames, [0, .125, .2, .25, .375],
                          seconds=.25, mode=mode, sync=shapes, flags=[2 if flags == 17 else 0]*4, tree=tree)


def shared_arm_vectors(native):
    """AF14A9: two state trees can refer to a single live clip record."""
    for mode, seconds, dt, rates, layout in itertools.product(
            (1, 2, 3), (0, .3125), (.0625, 1/30), (False, True), range(6)):
        groups = [[1, 2], [3, 2]]
        tree = dict(groups=groups, states=[0, -1, -2, 0], blendFlags=16, stayOnEntry=True,
                    rates=rates, initial=[0, 0] + ([1]*4 if rates else []), sharedLeaf=True)
        frames = []
        for i in range(25):
            a, b = [(.5, .75), (1, 1), (i < 9, i >= 9), (i >= 9, i < 9),
                    (.5 if i < 9 else 0, .75 if i < 9 else 0),
                    (0 if i < 8 else .25, 0 if i < 8 else .5)][layout]
            inputs = [float(a), float(b)] + ([1, .9, .75 if i < 8 else 1.25, 1] if rates else [])
            frames.append(([1] if i in (1, 7) else [], dt, inputs))
        yield graph_steps(native, [(0, 5), (.35, 25), (.52, 14), (.59, 65), (.72, 75)],
                          frames, [0, .125, .2, .3], seconds=seconds, mode=mode, tree=tree)
        if seconds and not rates and layout in (0, 1, 2, 3):
            for arms in ([[0, 1]], [[1, 1]], [[0, 1], [1, 1]]):
                spec = dict(single=True, alarm=.125, bound=False, event=60, arms=arms)
                yield graph_steps(native, [(0, 5), (.35, 25), (.52, 14), (.59, 65), (.72, 75)],
                                  frames, [0, .125, .2, .3], seconds=seconds, mode=mode,
                                  tree=tree, modifiers=spec)


def shared_group_vectors(native):
    """Two independent parents of one group, including synchronized grandchildren."""
    for mode, seconds, dt, synchronized, layout in itertools.product(
            (1, 2, 3), (0, .3125), (.0625, 1/30), (False, True), range(6)):
        tree = dict(groups=[[1, -3], [3, -3], [2, 4]], states=[0, -1, -2, 0],
                    blendFlags=16, groupFlags={"2": 17 if synchronized else 16},
                    stayOnEntry=True, initial=[0]*3, sharedGroup=True)
        shapes = [(d, r, [(0, .125), (1, .7*d)]) for d, r in
                  ((1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (1.7, .85))]
        frames = []
        for i in range(26):
            a, b = [(.5, .75), (1, 1), (i < 9, i >= 9), (i >= 9, i < 9),
                    (.5 if i < 9 else 0, .75 if i < 9 else 0),
                    (0 if i < 8 else .25, 0 if i < 8 else .5)][layout]
            phase = [.25, 1, .5, 0, .75, .4][i % 6]
            events = {1: [1], 7: [1], 8: [8], 10: [7], 14: [8], 15: [7]}
            frames.append((events.get(i, []), dt, [float(a), float(b), phase]))
        spec = dict(single=True, alarm=.125, bound=False, event=60, arms=[[2, 0], [2, 1]], gate=[7, 8, True])
        yield graph_steps(native, [(0, 5), (.35, 25), (.52, 14), (.59, 65)], frames, [0, .125, .2, .3, .28],
                          seconds=seconds, mode=mode, flags=[0]*4, sync=shapes, tree=tree, modifiers=spec)


def returning_vectors(native):
    """Return to the first tree while its outgoing effect is still active."""
    shapes = [(d, r, [(0, .125), (1, .7*d)]) for d, r in
              ((1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (1.7, .85))]
    for mode, reentry, dt, layout, outer in itertools.product(
            (1, 2, 3), range(4), (1/30, .0625), range(4), (False, True)):
        groups = [[1, -3], [3, -3], [2, 4]] if layout >= 2 else [[1, 2], [3, 4]]
        tree = dict(groups=groups, states=[0, -1, -2, -1], blendFlags=17 if layout == 1 else 16,
                    groupFlags={"2": 17}, initial=[.5]*len(groups), returning=True, repeatWrapper=outer)
        spec = dict(single=True, alarm=.375, bound=False, event=60, gate=[7, 8, True])
        if not outer:
            spec["arms"] = [[0, 0], [0, 1]] if layout < 2 else [[0, 0], [2, 1]]
        frames = []
        for i in range(24):
            events = {1: [1], 9: [1], 12: [1], 15: [8], 17: [7]}
            phase = (.25, .75, 0, 1, .5)[i % 5] if layout == 3 else .5
            frames.append((events.get(i, []), dt, [.5, .75, phase][:len(groups)]))
        yield graph_steps(native, [(.17, 15), (.35, 24), (.52, 10)], frames, [0, .125, .2, .3, .28],
                          seconds=.3125, mode=mode, flags=[0]*4, tree=tree, reentry=reentry, modifiers=spec,
                          sync=shapes if dt == .0625 else None)


def synchronized_returns(native):
    """A -> B -> A before the first synchronized fade retires."""
    for again, mode, dt, markers, delay, varying, deep in itertools.product(
            (False, True), (1, 2, 3), (1/30, .0625), (0, 2), (0, 1, 3), (False, True), (False, True)):
        groups = [[0, -3], [2, 3], [1, 4]] if deep else [[0, 1], [2, 3]]
        tree = dict(groups=groups, states=[-1, -2, -1, -2], blendFlags=17, initial=[.5]*len(groups),
                    syncReturn=True)
        shapes = [(d, r, [(0, .125), (1, .7*d)][:markers]) for d, r in (
            (1, 1), (1.2, .75), (1.375, 1.3), (2, 1), (1.7, .85))][:4+deep]
        events = [3, 3+delay]
        if again:
            events.append(4+delay)
        frames = []
        for i in range(22):
            phase = (.25, .75, 0, 1, .5)[i % 5] if varying else .5
            frames.append(([1]*events.count(i), dt, [phase, .75, .375][:len(groups)]))
        yield graph_steps(native, [(.17, 15), (.35, 24), (.52, 10)], frames, [0, .125, .2, .3, .28][:4+deep],
                          seconds=.25, mode=mode, flags=[2]*4, tree=tree, sync=shapes, trace_modes=True)


def wrapped_clip_returns(native):
    """Revisit a live modifier generator after entering a selector or ladder."""
    for mode, dt, delay, selector, bound, gated in itertools.product(
            (1, 2, 3), (1/30, .0625), (0, 1, 3, None), (False, True), (False, True), (False, True)):
        if delay is None and (not selector or mode == 3):
            continue  # clip 1 must be selected and allowed to fire its entry cue
        def values(i):
            phase = 0 if delay is None else float(i % 2) if selector else (.25, .75, .5)[i % 3]
            return [phase] + ([.3125 if i < 7 else .25, .4375 if i < 8 else .375, .25, .25] if bound else [])
        tree = dict(groups=[[1, 2]], states=[0, -1, 0, 3], blendFlags=17, selectors=[selector],
                    initial=values(0), clipReturn=True, durations=bound)
        spec = dict(single=True, alarm=.25, bound=False, event=60)
        if gated:
            spec["gate"] = [7, 8, True]
        events = [3, 20] if delay is None else [3, 3+delay, 20]
        frames = [([1]*events.count(i) + {9: [8], 12: [7]}.get(i, []), dt, values(i))
                  for i in range(32)]
        shapes = [(d, r, [(0, .125), (1, .7*d)]) for d, r in ((1, 1), (1.2, .75), (1.375, 1.3), (2, 1))]
        cues = [(.13, 0)] if delay is None else []
        test = graph_steps(native, cues + [(.17, 15), (.35, 24), (.52, 10)], frames, [0, .125, .2, .3],
                           seconds=.3125, mode=mode, flags=[0]*4, tree=tree, modifiers=spec, sync=shapes,
                           trace_modes=True)
        if delay is None:
            assert 1 in test["rows"][3][5] and test["rows"][3][9] == [1, 2]
        yield test


def tree_machine_vectors(native):
    yield from returning_vectors(native)
    yield from shared_group_vectors(native)
    yield from shared_arm_vectors(native)
    yield from dormant_vectors(native)
    layouts = [
        ([[1, 2]], [0, -1, 3, 0]),
        ([[0, 1], [2, 3]], [-1, -2, -1, -2]),
        ([[1, -2], [2, 3]], [0, -1, 0, -1])
    ]
    for (groups, states), dt, blend, mode, markers, schedule in itertools.product(
            layouts, (1/30, .1), (16, 17), (1, 2, 3), (False, True), ((3,), (3, 12), (2, 4), ())):
        if len(groups) > 1 and schedule == (2, 4):
            continue  # would share a live generator
        specs = [(d, r, [(0, .1), (1, d*.8)] if markers else [])
                 for d, r in ((1, 1), (1.2, .75), (2, 1.25), (1.375, .9))]
        # In the cue-driven case keep leaf zero live until retirement to avoid
        # re-firing its entry cue into a still active, shared generator.
        control = [0, .25, 1, .6, 0, .75, .9, 1, 0] if schedule else [.5, .25, 0, .6, 0, .75, .9, 1, 0]
        frames = [([1] if i in schedule else [], dt,
                   [control[(i+j*3) % len(control)] for j in range(len(groups))])
                  for i in range(22 if schedule else 8)]
        tree = dict(groups=groups, states=states, blendFlags=blend, initial=[.5]*len(groups))
        effects = [[0]*4]
        if blend == 17:
            effects.append([2]*4)
            if schedule == (2, 4) and dt < .1:
                effects.extend([[0, 2, 0, 0], [2, 0, 0, 0]])
        for flags in effects:
            yield graph_steps(native, [(0, 5 if schedule else 1), (.08, 10), (.37, 15)], frames, [0, .125, .2, 0],
                              seconds=.2, mode=mode, sync=specs, flags=flags, tree=tree)
    # Three disjoint groups overlap. A changed parameter and a rate write
    # can reach the same leaf at different stages of this step.
    for pair, dt, mode, markers, delay in itertools.product(
            ((0, 0), (0, 2), (2, 0), (2, 2)), (1/30, .1), (1, 2, 3), (0, 1, 2), (0, 2)):
        tree = dict(groups=[[0, 1], [2, 3], [4, 5]], states=[-1, -2, -3, -1], blendFlags=17,
                    rates=True, initial=[.5]*3 + [1]*6)
        durations = (1, 1.2, 2, 1.375, .875, 1.5)
        specs = [(d, 1, [(i % 2, .125), (1-i % 2, d*.75)][:markers]) for i, d in enumerate(durations)]
        frames = []
        for i in range(20):
            params = [[.25, .6, .75, .4, .5, .25, 1, 0, .5][(i+j) % 9] for j in range(3)]
            rates = [[.8, 1, 1.3, .9][(i//2+j) % 4] for j in range(6)]
            frames.append(([1]*[2, 2+delay].count(i), dt, params + rates))
        def replay(shape, controls):
            return graph_steps(native, [(0, 5), (.08, 12), (.37, 18)], controls, [0, .125, .2, 0, .1, .2],
                               seconds=.35, mode=mode, sync=shape, flags=[*pair, 0, 0], tree=tree)
        case = replay(specs, frames)
        yield case
        if pair == (2, 2) and dt == 1/30 and mode == 3 and markers == 1 and not delay:
            # Only change the marker IDs, then repeat both schedules at unit speed.
            common = [(d, 1, [(0, .125)]) for d in durations]
            fixed = [(events, step, values[:3] + [1]*6) for events, step, values in frames]
            controls = [case, replay(common, frames), replay(specs, fixed), replay(common, fixed)]
            for test, expected in zip(controls, (1.92760515, .05260518, 1.93089175, .05589181)):
                row = test["rows"][8]
                assert abs(row[11][row[8].index(2)] - expected) < 1e-7
            yield from controls[1:]


def enforced_vectors(native):
    enforced = [.5, 1.75, .7, 2.5]
    trims = [(.125, .25), (.16666670143604279, 0), (.2, .4), (0, .2)]
    for dt, loop, fraction, markers in itertools.product(
            (1/30, .1, .125), (False, True), (0, .25, 1, None), (0, 2)):
        if fraction is None and not loop:
            continue
        shapes = [(d, r, [(0, .08), (1, .31)][:markers]) for d, r in
                  ((1, 1), (1.2, .75), (1.375, 1.3), (2, 1))]
        for bound in (False, True):
            if bound and fraction:
                continue
            frames = [([1] if i in (2, 4, 17) else [], dt, [[.5, 1.25, 1.73, 1][(i+j)%4] for j in range(4)])
                      for i in range(32)]
            yield graph_steps(native, [(0, 5), (.08, 12), (.37, 18), (.7, 24)],
                              frames if bound else [f[:2] for f in frames], [0, .125, .2, 0], loop=loop,
                              seconds=.35, mode=1, sync=shapes, fraction=fraction or 0,
                              flags=[2 if fraction is None else 0]*4, trims=trims, enforced=enforced,
                              direct=dict(start=False, initial=[1]*4) if bound else None)
    yield from controlled_vectors(native, trims, enforced)


def trimmed_vectors(native):
    trims = [(.125, .25), (.16666670143604279, 0), (.2, .4), (0, .2)]
    cues = [(0, 5), (.08, 12), (.37, 18), (.7, 24)]
    for dt, schedule, loop, fraction, markers in itertools.product(
            (1/30, .1, .125), ((2, 13), (1, 3, 5)), (False, True), (0, .25, 1, None), (0, 2)):
        if fraction is None and not loop:
            continue
        shapes = [(d, r, [(0, .08), (1, .31)][:markers]) for d, r in
                  ((1, 1), (1.2, .75), (1.375, 1.3), (2, 1))]
        for tree in (False, True):
            if tree and (fraction or len(schedule) > 2):
                continue
            frames = [([1] if i in schedule else [], dt, [[0, .35, 1, .75, .5][(i//2) % 5]]) for i in range(32)]
            yield graph_steps(native, cues, frames if tree else [f[:2] for f in frames],
                              [0, .125, .2, 0], loop=loop, seconds=.35, mode=1, sync=shapes,
                              fraction=fraction or 0, flags=[2 if fraction is None else 0]*4, trims=trims,
                              tree=dict(groups=[[1, 2]], states=[0, -1, 3, 0], blendFlags=17 if fraction is None else 16,
                                        initial=[.25]) if tree else None)
    yield from controlled_vectors(native, trims)


def controlled_vectors(native, trims=None, enforced=None):
    """Mode 2: activation takes the current input, later updates can run backwards."""
    for tree, dt, mode, seconds, initial in itertools.product(
            (False, True), (.1, 1/30), (1, 2, 3), (0, .25), (0, .6, 1)):
        if not seconds and mode != 1:
            continue
        shapes = [(d, r, []) for d, r in ((1, 1), (1.2, .75), (1.375, 1.3), (2, 1))]
        control = [0, .75, 1, .5, .25, .25, 0, .6, .875, 1, .125]
        def values(i):
            if tree:
                return [control[i % len(control)], control[(i+2) % len(control)]]
            return [control[(i+j*3) % len(control)] for j in range(4)]
        frames = [([1] if i in (1, 15) else [], dt, values(i)) for i in range(26)]
        yield graph_steps(native, [(0, 5), (.08, 12), (.37, 18), (1, 24)], frames, [0, .125, .2, 0],
                          loop=False, seconds=seconds, mode=mode, sync=shapes, flags=[0]*4, trims=trims, enforced=enforced,
                          tree=dict(groups=[[1, 2]], states=[0, -1, 3, 0], blendFlags=16,
                                    initial=[initial, initial], controlled=True) if tree else None,
                          direct=None if tree else dict(start=False, initial=[initial]*4, controlled=True))


def bound_vectors(native):
    """Direct state leaves: old sync records map the delta before new REAL copies."""
    yield from controlled_vectors(native)
    for loop, dt, start, markers, schedule in itertools.product(
            (False, True), (1/30, .1), (False, True), range(3), ((3, 12), (2, 4), (2, 2))):
        shapes = [(d, 1, [(0, .125), (1, d*.675)][:markers]) for d in (1, 1.2, 1.375, 2)]
        def values(i):
            fields = []
            for j in range(4):
                fields.append([.75, 1, 1.4, .45, 1.1][(i+j)%5])
                if start:
                    fields.append([.125, .375, 0, .25][(i//3+j)%4])
            return fields
        frames = [([1]*schedule.count(i), dt, values(i)) for i in range(24)]
        for seconds, sync in [(0, False), (.25, False)] + ([(.25, True)] if loop else []):
            yield graph_steps(native, [(0, 5), (.08, 12), (.37, 18)], frames, [0, .125, .2, 0],
                              loop=loop, seconds=seconds, mode=1, sync=shapes, flags=[2*sync]*4,
                              direct=dict(start=start, initial=values(-1)))


def reference_states(native):
    """Run B05310 in a real generation job between two ordinary clip states."""
    for path, dt, seconds, mode, interrupt in itertools.product(
            ("direct", "selector", "changing", "blend", "syncFirst", "syncLast"),
            (1/30, .0625), (0, .25), (1, 2, 3), (False, True)):
        if not seconds and (mode != 1 or interrupt):
            continue
        events = (2, 5 if interrupt else 12, 23)
        frames = [([1] if i in events else [], dt) for i in range(34)]
        if path == "changing":
            frames = [(events, dt, [[0, 2, 1, 0, 1, 2][i//2 % 6]]) for i, (events, dt) in enumerate(frames)]
        yield graph_steps(native, [(.16, 40), (.31, 50)], frames, [0, .1, .2, .3],
                          seconds=seconds, mode=mode, cycle=3, reference=path, trace_modes=True)


def graph_vectors(native):
    for dt, cues, first in itertools.product((.125, .1, 1/30), ([0], [.25, .25, 1], [0, .25, .75]),
                                             ([], [1], [1, 1])):
        frames = [(first if i == 0 else [1, 1] if i == 5 else [], dt) for i in range(16)]
        triggers = [(time, 1) for time in cues]
        yield graph_steps(native, triggers, frames)
        for loop in (False, True):
            yield graph_steps(native, triggers, frames, [0, .2, .375, 1], loop)
    for loop, dt in itertools.product((False, True), (.25, .6, 1.125)):
        yield graph_steps(native, [(.35, 7), (.1, 8), (.1, 9), (0, 10), (1, 12)],
                          [([1] if i in (2, 6) else [], dt) for i in range(10)], [1, .2, 0, 0], loop)
    for loop, dt, rate, markers in itertools.product((False, True), (1/30, .125, .35),
            (.6, 1, 1.73), ([], [0], [.2], [0, .47, .83], [.1, .4, .9])):
        yield graph_steps(native, [(0, 5), (.7, 6), (1, 7)],
                          [([1] if i in (4, 17) else [], dt) for i in range(48)],
                          [0, .125, .3, .7], loop, rate, markers, 41/30)
    for mode, dt, seconds, schedule in itertools.product((1, 2, 3), (1/30, .1, .125),
            (.08, .3), ((0,), (1, 2), (0, 0, 0), (1, 2, 3))):
        frames = [([1]*schedule.count(i), dt) for i in range(16)]
        yield graph_steps(native, [(i*dt, 5) for i in range(6)], frames, [0]*4, seconds=seconds, mode=mode)
    for loop, rate, fraction in itertools.product((False, True), (.6, 1, 1.73), (.25, .75, 1)):
        yield graph_steps(native, [(0, 5), (.7, 5), (1.1, 5)],
                          [([1] if i in (0, 2, 3) else [], .1) for i in range(16)],
                          [0, 0, .3, .7], loop, rate, duration=41/30, seconds=.3, mode=1, fraction=fraction)
    for mode in (1, 2, 3):
        # Source event 1 interrupts the fade in the second pass unless suppressed.
        yield graph_steps(native, [(.12, 1)], [([1], .1)] + [([], .1)]*7, [0]*4, seconds=.3, mode=mode)
    for pair, dt, delay, seconds in itertools.product((
            [(1, 1, []), (2, 1, [])],
            [(1, .6, []), (1.375, 1.73, [])],
            [(1, 1, [(0, .2)]), (1.2, 1, [(0, .75)])],
            [(1, 1, [(0, 0), (1, .5)]), (1.5, 1, [(0, 0), (1, .75)])],
            [(1, 1, [(0, .15), (1, .75)]), (2, 1, [(1, .25), (0, 1.5)])],
            [(1.2, .75, [(0, .1), (2, .2), (1, .8)]), (1.5, 1.2, [(0, .1), (1, .9)])],
            [(1, 1, [(0, .1)]), (1.5, 1, [(1, .2)])]),
            (1/30, .1, .125), (0, 1, 9), (.5, 1.25)):
        frames = [([1] if i == delay else [], dt) for i in range(delay + int(seconds/dt) + 5)]
        yield graph_steps(native, [(0, 5), (.25, 10), (.6, 15)], frames, [0]*4, seconds=seconds,
                          mode=1, sync=pair*2)
    for mode, delay in itertools.product((1, 2, 3), (0, 4, 17)):
        pair = [(41/30, 1, [(0, 0)]), (1.500709176, 1, [(0, .55)])]
        yield graph_steps(native, [(0, 5), (.55, 10)], [([1] if i == delay else [], 1/60) for i in range(96)],
                          [1.1, 0, 0, 0], seconds=.5, mode=mode, sync=pair*2)
    # Reach 1.1 by playback instead of moving the sync origin to 1.1.
    yield graph_steps(native, [(0, 5), (.55, 10)], [([], 1.1)] +
                      [([1] if i == 4 else [], 1/60) for i in range(96)], [0]*4, seconds=.5, mode=1, sync=pair*2)
    for pair, dt, schedule, mode in itertools.product((
            [(1, 1, []), (2, 1, [])],
            [(1.2, .75, []), (1.375, 1.73, [])],
            [(1, 1, [(0, .2)]), (1.2, 1, [(0, .75)])],
            [(1, 1, [(0, .15), (1, .75)]), (2, 1, [(1, .25), (0, 1.5)])],
            [(1.2, .75, [(0, .1), (2, .2), (1, .8)]), (1.5, 1.2, [(0, .1), (1, .9)])]),
            (1/30, .1, .125), ((0, 1), (1, 3, 4), (0, 0, 0)), (1, 2, 3)):
        yield graph_steps(native, [(0, 5), (.25, 10), (.6, 15)],
                          [([1]*schedule.count(i), dt) for i in range(24)], [0]*4,
                          seconds=.5, mode=mode, sync=pair*2)
    for pair, dt, schedule, flags in itertools.product((
            [(1, 1, []), (2, 1, [])],
            [(1.2, .75, [(0, .1), (2, .2), (1, .8)]), (1.5, 1.2, [(0, .1), (1, .9)])],
            [(1, 1, [(0, .15), (1, .75)]), (2, 1, [(1, .25), (0, 1.5)])]),
            (1/30, .1, .125), ((0, 2), (1, 2, 3), (0, 0, 0)),
            ((0, 2, 2, 0), (2, 0, 2, 0), (2, 2, 0, 0), (0, 2, 0, 0))):
        yield graph_steps(native, [(0, 5), (.25, 10), (.6, 15)],
                          [([1]*schedule.count(i), dt) for i in range(24)], [0]*4,
                          seconds=.5, mode=1, sync=pair*2, flags=flags)
    for pair, dt, schedule, capacity, flags in itertools.product((
            [(1, 1, []), (2, 1, [])],
            [(1.2, .75, [(0, .1), (2, .2), (1, .8)]), (1.5, 1.2, [(0, .1), (1, .9)])],
            [(1, 1, [(0, .15), (1, .75)]), (2, 1, [(1, .25), (0, 1.5)])]),
            (1/30, .1), ((1, 2, 3), (2, 2, 2)), (1, 2),
            ((2, 2, 2, 0), (0, 2, 2, 0), (2, 0, 2, 0), (0, 0, 0, 0))):
        yield graph_steps(native, [(0, 5), (.25, 10), (.6, 15)],
                          [([1]*schedule.count(i), dt) for i in range(24)], [0]*4,
                          seconds=.5, mode=1, sync=pair*2, flags=flags, capacity=capacity)
    for loop, reentry, mode, flags, rate, dt in itertools.product(
            (False, True), range(4), (1, 2, 3), (0, 2), (.6, 1, 1.73), (.1, 1/30)):
        yield graph_steps(native, [(0, 5), (.05, 6), (.3, 7)],
                          [([1] if i in (2, 3, 4, 17) else [], dt) for i in range(24)],
                          loop=loop, rate=rate, markers=(.15, .75), seconds=.5,
                          mode=mode, fraction=.35, flags=[flags]*4, reentry=reentry)
    # A clip trigger in the second FIFO pass leaves the effect live at age zero.
    for loop, reentry, mode, flags in itertools.product((False, True), range(4), (1, 2, 3), (0, 2)):
        yield graph_steps(native, [(.22, 1), (.1, 6)], [([], .1)]*14, loop=loop,
                          markers=(.15, .75), seconds=.5, mode=mode, flags=[flags]*4, reentry=reentry)


def condition_vectors(native):
    """Run AF2940 with actual string dispatch and empty compiled streams."""
    from native_expression import compile_condition, CONDITION, SOURCE
    u, put = native.u, native.movement.put
    assert not any(u.mem_read(native.base+0x3260b50, 8))
    assert u.mem_read(native.base+0x20c25ae, 1)[0] == 1
    strings = ["0", "state < 0", "SpeedSampled >= 5.0", "SpeedSampled < 5.0",
               "iRightHandEquipped == 0", "isInFurniture == 1"]
    rejected = ["(state > .3 , < .7)", "(state, 2)", "state, 2", "1 || (state, 0)",
                "(staggerDirection < .25) || (staggerDirection > .75) || (staggerMagnitude > .3 , < .7)"]
    scratch, saved = native.machine_scratch, native.conditions
    native.conditions = [CONDITION]
    try:
        for text in strings + rejected:
            if text in strings:
                u.mem_write(SOURCE, text.encode()+b"\0")
                put(CONDITION, "Q8xQ", native.base+0x19ddc08, SOURCE)
            else:
                put(STUB+32, "Q", scratch)
                _, count = compile_condition(native, text, ["state", "staggerDirection", "staggerMagnitude"])
                assert count == 0
                native.machine_scratch, = struct.unpack("<Q", u.mem_read(STUB+32, 8))
            for source, bypass, seconds in itertools.product((0,-1), (0,256), (0,.25)):
                flags = 2048 if source == -1 else 0
                test = machine(native, [(source,1,1,2,flags|bypass,5,6,7,8,0), (source,2,1,1,flags,5,6,7,8,-1)],
                               [([1],.125), ([],.125), ([],.125)], seconds=seconds)
                assert test["rows"][-1][0] == (1 if bypass or text in strings else 2)
                yield dict(test, guards=[text], stringGuard=text in strings)
    finally:
        native.conditions, native.machine_scratch = saved, scratch


def vectors(native):
    from native_expression import guards, GUARDS
    allocator(native)
    native.machine_scratch = guards(native)

    def edge(target, source=0, event=1, priority=0, flags=0, trigger=(5, 6), initiate=(7, 8), condition=-1):
        return (source, target, event, priority, flags, *trigger, *initiate, condition)

    for source, a, b, priority, opened in itertools.product((0, -1), (0, 2), (0, 2), (-1, 0, 1), ([], [7], [9])):
        # Within one list vs across lists; equal priority, one or both gates open.
        yield machine(native, [edge(1, flags=a), edge(2, source, priority=priority,
                      flags=b | (2048 if source < 0 else 0), initiate=(9, 10))],
                      [(opened + [1], .1), ([9], .2), ([7], .3)])
    for f, priority, g in itertools.product((2, 10), (-1, 0, 1), (0, 2)):
        yield machine(native, [edge(1, flags=f), edge(2, event=2, priority=priority,
                      flags=g, initiate=(9, 10))], [([1, 1, 2], .125), ([7], .25), ([9], .125)])
    for source, flags in ((0, 0), (-1, 0), (-1, 2048), (-1, 2560)):
        for target in (0, 1):
            yield machine(native, [edge(target, source, flags=flags)], [([], .1), ([1, 1], .2)])
    for flags, condition, disabled in itertools.product((0, 32, 256), (-1, 0, 1), (-1, 1)):
        yield machine(native, [edge(1, priority=32767, flags=flags, condition=condition),
                      edge(2, priority=-32768)], [([1], .125)], disabled=disabled)
    for gate, source, interval in itertools.product((1, 2, 3), (0, -1), ((5, 6), (-1, 6), (1, -1), (1, 1))):
        yield machine(native, [edge(1, source, flags=gate | (2048 if source < 0 else 0),
                      trigger=interval, initiate=interval)],
                      [([1, 6], .1), ([5, 6, 1], .2), ([5, 1], .3)])
    for f, p, capacity, g in itertools.product((0, 4, 16, 20), (-1, 0, 1), (1, 3), (0, 16)):
        yield machine(native, [edge(1, flags=f), edge(2, 0 if f & 16 else 1, 2, p, g)],
                      [([1], .125), ([2], .125), ([], .25), ([], .125)], seconds=.5, capacity=capacity)
    for capacity, target in itertools.product((1, 2, 3), (0, 1, 2, 3)):
        yield machine(native, [edge(1), edge(2, 1), edge(target, 2)],
                      [([1], .125), ([1, 1], .25), ([], .125), ([], .125)], seconds=.5, capacity=capacity)
    for duration, flags in itertools.product((0, .25), (0, 2, 16, 64)):
        yield machine(native, [edge(1, 2), edge(2, 1, 2, flags=flags)],
                      [([1], .25), ([11], .125), ([7], .125), ([], .25)], seconds=duration, start=2)
    for initial in (1, 3, 99):
        yield machine(native, [edge(1, 1), edge(2, 3)], [([1], .1), ([], .3)],
                      seconds=.25, sync_start=initial, start=3, change=-1)
    for condition, flags, seconds in itertools.product(range(2, len(GUARDS)), (0, 256), (0, .25)):
        # A guard reads the sync word written by the preceding transition.
        test = machine(native, [edge((i+1)%4, i, condition=condition, flags=flags, priority=1)
                               for i in range(4)] + [edge((i+2)%4, i) for i in range(4)],
                       [([1, 1], .125), ([1], .25), ([1, 1], .125)], seconds=seconds)
        yield dict(test, guards=GUARDS)
    rng = random.Random(59380)
    for i in range(256):
        edges = [edge(rng.randrange(4), source, rng.choice((1, 1, 2)), rng.randint(-1, 1),
                      rng.choice((0, 0, 1, 2, 3, 4, 10, 16, 32, 256)) | (2048 if source < 0 else 0),
                      initiate=rng.choice(((7, 8), (9, 10))), condition=rng.choice((-1, 0, 1)))
                 for source in range(-1, 4) for _ in range(5)]
        frames = [([rng.choice((5, 6, 7, 8, 9, 10)), rng.choice((1, 1, 2, 11))],
                   rng.choice((.1, .125, 1/30))) for _ in range(6)]
        yield machine(native, edges, frames, seconds=rng.choice((0, .125, .27, .5)),
                      capacity=rng.randint(1, 3), start=rng.randrange(4))
