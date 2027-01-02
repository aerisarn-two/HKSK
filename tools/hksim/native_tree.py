"""AE 58510 nested blender trees. Negative IDs are blenders in preorder, leaves start at zero."""
import itertools
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_blender import bind_reals, overlay_assets
from native_machine import graph_nodes, HEAP, STUB, QUEUE
from native_tracks import Tracks, IDENTITY, CONTEXT, CHARACTER, OUTPUT


def blender_node(native, node, children, flags, world):
    put = native.movement.put
    n = len(children)
    assert 1 <= n <= 5
    put(node, "Q", native.base + 0x19de110)
    put(node + 0x28, "B", 1)
    put(node + 0x50, "ffhH", -1, 1, -1, flags)
    states = node + (304 if n > 3 else 288)
    put(node + 0x60, "QIIQIIQII", node+256, n, n, states, 0, n, states+32, 0, n)
    for j, child in enumerate(children):
        desc = node + 384 + 128*j
        put(node + 256 + j*8, "Q", desc)
        put(desc + 0x30, "Q8xff", child, j, world[j])


def selector_node(native, node, children):
    put = native.movement.put
    put(node, "Q", native.base + 0x19de528)
    put(node + 0x28, "B", 1)
    put(node + 0x48, "QII", node+256, len(children), len(children))
    put(node + 256, f"{len(children)}Q", *children)


def selector_binding(put, arena, index, kind):
    # B1ECB0 reads the graph word's type separately from the INT8 member.
    put(arena + 512 + 6*index + 4, "B", kind)
    put(arena + 1024 + index*256 + 64 + 34, "B", 3)


def tree_steps(native, specs, groups, flags, initial, frames, selectors=None, loop=True, overlays=None, subtract=False,
               masters=None, cyclic=None, switch=None, masks=None, switches=None, keys=None, split=False,
               parents=False):
    t = Tracks(native, [IDENTITY]*(4 if overlays else 1))
    graph, root = 0x131000, 0x138000
    u, put = native.u, t.put
    clips = [0x13c010 + i*0x210 for i in range(len(specs))]
    # Keep the binding arena at 139000 and the four clip buffers at
    # 13A000. Trees have no state-machine effect clones at 13D000.
    blends = [root+i*0x410 if i < 4 else 0x13d000+(i-4)*0x410 for i in range(len(groups))]
    nodes = {**{i: p for i, p in enumerate(clips)}, **{-1-i: p for i, p in enumerate(blends)}}
    ids = {p: i for i, p in nodes.items()}
    compass = cyclic.get("compass", 0) if cyclic else None
    wrapper = None
    bound = blends.copy()
    if cyclic:
        wrapper = 0x13d900
        if compass == 0:
            root = wrapper
        bound[compass] = wrapper
        wrapper_id, clone_id = -1-len(groups), -2-len(groups)
        nodes[wrapper_id] = wrapper
    t.graph([root])
    put(STUB + 32, "Q", HEAP)
    put(STUB + 48, "B", 0)
    put(CHARACTER + 0x80, "Q", QUEUE)
    put(QUEUE, "QI", QUEUE + 64, 128)
    cues = [(0, 5), (.08, 10), (.37, 15)]
    graph_nodes(native, graph, [root], clips, [0]*len(clips), loop, specs, cues, True)
    assets = overlay_assets(put, overlays) if overlays else []
    world = []
    assert len(groups) == len(flags) <= 6
    switch_nodes = {blends[i]: s for i, s in enumerate(switches or []) if s}
    kinds = selectors or [None]*len(groups)
    for i, (node, children) in enumerate(zip(blends, groups)):
        n = len(children)
        if switch or node in switch_nodes:
            from native_switch import install
            if switch:
                assert len(groups) == 1
                install(native, node, clips, switch)
                put(node+0x30, "Q", int(len(clips) == 3))
            else:
                assert n == 2
                install(native, node, [nodes[c] for c in children], [switches[i]["mask"]])
                # The synthetic mask has no bindings. Mark the descriptor
                # cache ready as on the ordinary blender above.
                put(node+0x28, "B", 1)
                put(node+0x30, "Q", int(switches[i]["skip"]))
            world.append([1]*n)
            continue
        if kinds[i] is not None:
            world.append([1]*n)
            selector_node(native, node, [bound[-1-child] if child < 0 else nodes[child] for child in children])
            continue
        world.append([1]*n if n in (1, 4) else [.7, 1, .25] if n == 3 else ([.7, .6] if not i else [1, .3]))
        blender_node(native, node, [bound[-1-child] if child < 0 else nodes[child] for child in children],
                     flags[i], world[i])
        if not cyclic and flags[i] & 32:
            put(node+0x50, "ff", 0, n)
        if masters:
            put(node+0x58, "h", masters[i])
        if subtract and i == 1:
            put(node+0x5c, "B", 1)
    fields = [[0x4c if k is None else 0x58] for k in kinds]
    fields += [[0x60, 0x64] if i % 2 else [0x64, 0x60] for i in range(len(clips))]
    if cyclic:
        put(wrapper, "Q", native.base+0x1a03548)
        put(wrapper+0x28, "B", 1)
        put(wrapper+0x50, "Qi12xi12xff", blends[compass], 40, 41, 0, cyclic["duration"])
        fields[compass] = [0x78]
        if cyclic.get("boundDuration"):
            assert compass == 0
            fields[compass] = [native.modifier_roles[k][0] for k in ("fBlendParameter", "fTransitionDuration")]
        put(blends[compass]+0x50, "ff", 0, len(groups[compass]))
    if switch:
        words, count = bind_reals(put, graph, clips, fields[1:])
    else:
        words, count = bind_reals(put, graph, [*bound, *clips], fields)
    for i, kind in enumerate(kinds):
        if kind is not None:
            selector_binding(put, 0x139000, i, kind)
        elif blends[i] in switch_nodes:
            put(blends[i]+16, "Q", 0)
        elif keys and keys[i]:
            for j, key in enumerate(keys[i]):
                put(blends[i]+384+128*j+64, "f", key)
        elif masks:
            # Keep clip and selector input copies live. Fixed blenders
            # have no blendParameter binding and each edge owns its mask.
            put(blends[i]+16, "Q", 0)
            for j, weights in enumerate(masks[i]):
                desc = blends[i]+384+128*j
                mask = 0x13f100+128*(4*i+j)
                put(desc+56, "Qf", mask if weights else 0, 1)
                if weights:
                    put(mask+48, "QII4f", mask+64, 4, 4, *weights)

    def control(values):
        parameters, rates, starts = values
        inputs = list(parameters)
        for i, (rate, start) in enumerate(zip(rates, starts)):
            inputs.extend((start, rate) if i % 2 else (rate, start))
        fmt = "".join("f" if k in (None, 4) else "i" for k in kinds) if not switch else ""
        put(words, fmt + f"{count-len(fmt)}f", *inputs)

    calls = {0xb1ecb0: "Copy", 0xb018b0: "Activate", 0xae7b20: "Activate",
             0xb034e0: "Activate", 0xb03500: "Select", 0xad20e0: "Deactivate",
             0xb01990: "Update", 0xae8210: "Update", 0xae90a0: "Seek",
             0xb01b00: "Deactivate", 0xae85b0: "Deactivate", 0xacfc70: "Event"}
    log, events = [], []
    inactive = {}

    def zero_rate(u, address, size, data):
        # AE8FC9 only clears +40. +44 can contain old record bytes,
        # including a NaN. A subsequent ACDFE0 seek *does* publish it.
        record = u.reg_read(x.UC_X86_REG_RBX)
        inactive[u.reg_read(x.UC_X86_REG_RDI)] = bytes(u.mem_read(record+0x44, 4))
    if switch or switch_nodes:
        calls[0xad20d0] = "Activate"
        calls[0xad21e0] = "Update"
    if cyclic:
        calls[0xbb3b60] = "Activate"
        calls[0xbb3c80] = "Update"
        calls[0xbb3c20] = "Deactivate"
        ids[wrapper] = wrapper_id

    def observe(u, address, size, data):
        op = calls[address-native.base]
        if address-native.base in (0xad20d0, 0xad21e0) and u.reg_read(x.UC_X86_REG_RCX) not in (
                {root} if switch else switch_nodes):
            return
        if op == "Event":
            events.append(struct.unpack("<i", u.mem_read(u.reg_read(x.UC_X86_REG_R8), 4))[0])
            return
        if op == "Copy":
            index, = struct.unpack("<i", u.mem_read(u.reg_read(x.UC_X86_REG_RDX) + 28, 4))
        else:
            index = ids[u.reg_read(x.UC_X86_REG_RCX)]
        seconds = 0
        if op in ("Update", "Seek", "Select"):
            reg = x.UC_X86_REG_XMM1 if op == "Seek" else x.UC_X86_REG_XMM2
            seconds, = struct.unpack("<f", struct.pack("<I", u.reg_read(reg) & 0xffffffff))
        log.append((op, index, seconds))

    def snapshot():
        array, = struct.unpack("<Q", u.mem_read(graph + 0x98, 8))
        records, length = struct.unpack("<QI", u.mem_read(array, 12))
        active = []
        for i in range(length):
            record = records + 144*i
            node, = struct.unpack("<Q", u.mem_read(record + 0x58, 8))
            index = ids[node]
            freq, sync = struct.unpack("<ff", u.mem_read(record + 0x40, 8))
            if switch and node == root:
                assert i == length-1 and freq == sync == 0
                assert bool(u.mem_read(node+0x30, 1)[0] & 1) == bool(rows_started or len(clips) == 3)
                active.append([index, freq, sync])
                continue
            if node in switch_nodes:
                assert freq == sync == 0
                active.append([index, freq, sync])
                continue
            if node == wrapper:
                wrapper_record = record
                if u.mem_read(wrapper+0xa8, 1)[0] != 2:
                    assert u.mem_read(record, 0x4e) == u.mem_read(record-144, 0x4e)
                active.append([index, freq, sync])
                continue
            if cyclic and index == clone_id:
                active.append([index, freq, sync, *[native.call(0xb236f0, node, j) for j in range(len(groups[compass]))]])
                continue
            if index < 0 and kinds[-1-index] is not None:
                assert u.mem_read(record+0x89, 1)[0]
                alias, = struct.unpack("<i", u.mem_read(record+0x68, 4))
                assert 0 <= alias < i
                freq, sync = struct.unpack("<ff", u.mem_read(records + alias*144 + 0x40, 8))
                selected, current = struct.unpack("<bb", u.mem_read(node+0x58, 2))
                active.append([index, freq, sync, selected, current])
            elif index < 0:
                weights = [native.call(0xb236f0, node, j) for j in range(len(groups[-1-index]))]
                active.append([index, freq, sync, *weights])
            else:
                local, elapsed = struct.unpack("<ff", u.mem_read(node + 0xf0, 8))
                start, rate = struct.unpack("<ff", u.mem_read(node + 0x60, 8))
                if freq == 0 and rate == 0:
                    seeks = [t for op, slot, t in log if op == "Seek" and slot == index]
                    if seeks:
                        assert sync == seeks[-1]
                    else:
                        assert u.mem_read(record+0x44, 4) == inactive[node]
                        sync = 0  # canonical unpublished local
                active.append([index, freq, sync, local, elapsed, start, rate])
        put(CONTEXT + 8, "Q", graph)
        entries = t.visit(root, .025, 0x134000, .625, .75) if switch else t.visit(root, .025, 0x134000)
        put(CONTEXT + 8, "Q", 0)
        playing = [struct.unpack("<ffff", u.mem_read(OUTPUT + 0x108 + i*32, 16)) for i in range(entries)]
        row = dict(active=active, log=log.copy(), events=events.copy(), playing=playing)
        if parents:
            row["parents"] = []
            for i, (index, *_) in enumerate(active):
                refs, delta, events_from, sync_edge = struct.unpack(
                    "<i8xii6x?", u.mem_read(records+144*i+0x6c, 27))
                assert all(k == -1 or i < k < length for k in (delta, events_from))
                row["parents"].append([index, refs, None if delta < 0 else active[delta][0],
                                       None if events_from < 0 else active[events_from][0], sync_edge])
        if split:
            # The first clip is reachable directly and via the masked pair.
            # Read its actual update parent, independently of either weight.
            assert active[0][0] == 0
            refs, owner = struct.unpack("<i8xi", u.mem_read(records+0x6c, 16))
            direct, masked = (w > 0 for w in active[-1][3:])
            assert refs == direct + masked and active[owner][0] == (-1 if direct else -2)
        if cyclic and any(a[0] == wrapper_id for a in active):
            effect, = struct.unpack("<Q", u.mem_read(wrapper+0xa0, 8))
            row["cyclic"] = [u.mem_read(wrapper+0xa8, 1)[0], struct.unpack("<f", u.mem_read(blends[compass]+0x4c, 4))[0],
                             *struct.unpack("<ff", u.mem_read(effect+128, 8))]
            if cyclic.get("boundDuration"):
                row["duration"] = struct.unpack("<f", u.mem_read(wrapper+124, 4))[0]
                if row["cyclic"][0] == 2:
                    row["latched"] = struct.unpack("<f", u.mem_read(effect+80, 4))[0]
            size, looping = u.mem_read(wrapper_record+0x4c, 2)
            row["points"] = [struct.unpack("<if", u.mem_read(wrapper_record+8*j, 8)) for j in range(size)]
            row["looping"] = bool(looping)
            if row["cyclic"][0] == 2:
                # The last descriptor can still own the phase even when
                # ACDFE0 starts at the other compass.
                clone_index = next(i for i, a in enumerate(active) if a[0] == clone_id)
                live = next(a for a in active if a[0] == -1-compass)
                for j, child in enumerate(groups[compass]):
                    if (masters and masters[compass] == j) or (active[clone_index][3+j] and live[3+j]):
                        rec = records+144*next(i for i, a in enumerate(active) if a[0] == child)
                        refs, owner = struct.unpack("<i8xi", u.mem_read(rec+0x6c, 16))
                        live_index = next(i for i, a in enumerate(active) if a[0] == -1-compass)
                        assert refs == sum(a[3+k] > 0 or bool(masters and masters[compass] == k)
                                              for a in (live, active[clone_index])
                                              for k, c in enumerate(groups[compass]) if c == child)
                        assert owner == (clone_index if flags[compass] & 1 else live_index)
        if overlays:
            assert length <= 10  # eight contiguous outputs, one spill and the root
            # Generate in native active-record order. Feed the child output
            # directly to the parent, including sparse bits and the blend hint.
            outputs = {}
            # Four clip buffers end at 13AFC0. A cyclic clone can occupy
            # the eighth child output, ending at 13C000. The extra masked
            # pair in a split attack can use the space after the wrapper.
            inputs = 0x13f000
            u.mem_write(0x13b000, bytes(0x1000))
            u.mem_write(OUTPUT, bytes(512))
            native.offset(0)
            for j, (index, *_) in enumerate(active):
                node = nodes[index]
                output = OUTPUT if node == root else 0x13da00 if j == 8 else 0x13b000+j*512
                if output == 0x13da00:
                    u.mem_write(output, bytes(512))
                t.output(output)
                if index >= 0:
                    native.call(0xae87d0, node, CONTEXT, 0, output)
                elif switch or node in switch_nodes:
                    children = groups[-1-index]
                    put(inputs, f"{len(children)}Q", *(outputs[c] for c in children))
                    native.call(0xbb35e0, node, CONTEXT, inputs, output)
                elif node == wrapper:
                    put(inputs, "QQ", outputs[-1-compass], outputs.get(clone_id, 0))
                    native.call(0xbb42e0, wrapper, CONTEXT, inputs, output)
                elif (not cyclic or index != clone_id) and kinds[-1-index] is not None:
                    # B03820 flattens selector aliases; B037F0 receives the
                    # current arm, not all descriptors with a live pointer.
                    source = outputs[groups[-1-index][active[j][4]]]
                    put(inputs, "Q", source)
                    native.call(0xb037f0, node, CONTEXT, inputs, output)
                    alias, = struct.unpack("<i", u.mem_read(records+144*j+0x68, 4))
                    hint = bool(u.mem_read(records+144*alias+0x4f, 1)[0])
                    assert hint == bool(u.mem_read(output+16+0x3c, 1)[0] & 1)
                    row.setdefault("selectorHints", []).append((index, hint))
                else:
                    if parents:
                        # The same generator may be active via another edge.
                        # Use membership of this descriptor, not output presence.
                        states, = struct.unpack("<Q", u.mem_read(node+0x70, 8))
                        sources = [outputs[c] for k, c in enumerate(groups[-1-index]) if u.mem_read(states+2*k, 1)[0]]
                    elif cyclic or keys and keys[-1-index]:
                        children = groups[compass if cyclic and index == clone_id else -1-index]
                        master, = struct.unpack("<h", u.mem_read(node+0x58, 2))
                        sources = [outputs[c] for k, c in enumerate(children) if active[j][3+k] > 0 or k == master]
                    else:
                        sources = [outputs[c] for c in groups[-1-index] if c in outputs]
                    assert len(sources) == int.from_bytes(u.mem_read(node+0x94, 4), "little")
                    put(inputs, f"{len(sources)}Q", *sources)
                    native.call(0xb01df0, node, CONTEXT, inputs, output)
                    if index == -2 and not cyclic:
                        row["difference"] = bool(u.mem_read(node+0x9d, 1)[0])
                        row["hint"] = bool(u.mem_read(records+144*j+0x4f, 1)[0])
                        assert row["hint"] == bool(u.mem_read(output+16+0x3c, 1)[0] & 1)
                outputs[index] = output
                if node == wrapper:
                    outputs[-1-compass] = output
            row["pose"] = t.result()
        log.clear()
        events.clear()
        inactive.clear()
        return row

    hooks = [u.hook_add(UC_HOOK_CODE, observe, begin=native.base+a, end=native.base+a) for a in calls]
    hooks.append(u.hook_add(UC_HOOK_CODE, zero_rate, begin=native.base+0xae8fc9, end=native.base+0xae8fc9))
    try:
        control(initial)
        put(CONTEXT + 8, "Q", graph)
        native.call(0xadba30, root, CONTEXT)
        native.call(0xad20d0 if switch or root in switch_nodes else 0xbb3b60 if root == wrapper else
                    0xb018b0 if kinds[0] is None else 0xb034e0, root, CONTEXT)
        def register_clone():
            if cyclic:
                clone, = struct.unpack("<Q", u.mem_read(wrapper+0x90, 8))
                if clone:
                    ids[clone] = clone_id
                    nodes[clone_id] = clone
        native.call(0xb29f40, graph, CONTEXT)
        register_clone()
        put(CONTEXT + 8, "Q", 0)
        rows_started = False
        rows = [snapshot()]
        rows_started = True
        for step, (values, dt) in enumerate(frames):
            control(values)
            if cyclic:
                for event in cyclic["events"][step]:
                    tail, count_queued = struct.unpack("<II", u.mem_read(QUEUE+16, 8))
                    put(QUEUE+64+(tail%128)*24, "i20x", event)
                    put(QUEUE+16, "II", tail%128+1, count_queued+1)
            native.call(0xadae70, rdx=CONTEXT, r8=CHARACTER, xmm0=dt, limit=200000)
            register_clone()
            rows.append(snapshot())
    finally:
        for hook in hooks:
            u.hook_del(hook)
    return dict(specs=specs, groups=groups, flags=flags, initial=initial, frames=frames,
                world=world, cues=cues, rows=rows, selectors=selectors, loop=loop, assets=assets, subtract=subtract,
                masters=masters, **({"cyclic": cyclic} if cyclic else {}),
                **({"masks": masks} if masks else {}), **({"keys": keys} if keys else {}),
                **({"switches": switches} if switches else {}),
                **({"switch": switch, "skipUpdate": len(clips) == 3} if switch else {}))


def parent_vectors(native):
    """AF173D and AF175D can select different parents of the same active record."""
    layouts = [
        ([[0, -2], [0, 1]], None),
        ([[-2, 0], [0, 1]], None),
        ([[-2, -3], [0, 1], [0, 2]], None),
        ([[-2, -3], [0, 1], [2, 0]], None),
        ([[-2, -3], [0, 1], [0, 2]], [None, 3, None]),
        ([[-2, -3], [0, 1], [2, 0]], [None, None, 3]),
        ([[-2, -3], [-3, 2], [0, 1]], None),
        ([[-2, -4], [0, -3], [1, 2], [-3, 3]], None),
        ([[-2, -4], [0, -3], [1, 2], [-3, 3]], [None, 3, None, None]),
        ([[-2, -4], [0, -3], [1, 2], [-3, 3]], [None, None, 3, None]),
        ([[0, 0]], None),
        ([[-2, -2], [0, 1]], None),
    ]
    parametric, synchronize, keep = 16, 1, 8
    for (groups, selectors), mask, marked, dt in itertools.product(layouts, range(8), (False, True), (1/30, .125)):
        count = max(max(g) for g in groups)+1
        specs = [(d, 1, [(0, .125), (1, .7*d)] if marked else []) for d in (.75, 1, 1.25, 1.5)[:count]]
        flags = [0 if selectors and selectors[i] else
                 parametric | (synchronize if mask & (1 << i) else 0) | (keep if mask == 7 else 0)
                 for i in range(len(groups))]
        masters = [0 if mask == 4 and i == 1 else -1 for i in range(len(groups))]
        def values(i):
            params = [((i//2+j) % 2 if selectors and selectors[j] else
                       [.375, 0, 1, .5, .25, 1, 0, .625][(i+j*3) % 8]) for j in range(len(groups))]
            rates = [.75, 1, 1.25, .875]
            return (params, (rates[i%4:]+rates[:i%4])[:count], [.125, .25, 0, .375][:count])
        yield tree_steps(native, specs, groups, flags, values(0), [(values(i), dt) for i in range(1, 17)],
                         selectors=selectors, masters=masters, parents=True,
                         overlays=[(False, mapping) for mapping in ([1, 3], [2, 0, 3, 1], [0, 2], [1, 2])[:count]])


def split_attacks(native):
    """Direct attack -> masked attack and locomotion, driven by speed."""
    for marked, loop, sparse, dt, start, reverse in itertools.product(
            (False, True), (False, True), (False, True), (1/30, .125), (0, .5, 1), (False, True)):
        specs = [(d, 1, [(0, .2), (1, .5)] if marked else []) for d in (.75, 1)]
        pattern = [start, .25, .75, .5, 1, 1, .25, .75, 0, 1, 0, .5, 0]
        def values(i):
            p = pattern[i % len(pattern)]
            return ([-p if reverse else p, 0], [.75+i%3*.25, .85], [.025*(i%4), .125])
        bindings = [[0, 2, 3], [1, 2]] if sparse else [[0, 1, 2, 3]]*2
        yield tree_steps(native, specs, [[0, -2], [0, 1]], [17, 0], values(0),
                         [(values(i), dt) for i in range(1, 27)], loop=loop,
                         overlays=[(False, mapping) for mapping in bindings],
                         masks=[None, [[0, .25, 1, 0], [1, .75, 0, 1]]],
                         keys=[[0, -1 if reverse else 1], None], split=True)


def moving_attacks(native, nested=False):
    """Split upper body over a compass with a private frozen clone."""
    for marked, loop, sparse, dt, mode in itertools.product(
            (False, True), (False, True), (False, True), (1/30, .0625), range(6)):
        specs = [(d, 1, [(0, .125), (1, .7*d)] if marked else []) for d in (.75, 1, 1.25, 1.5)]
        events = [[] for _ in range(27)]
        if mode:
            events[3] = [40]
            events[6] = [41]
            events[17] = [40]
            events[19] = [41]
        if mode == 3:
            events[8] = [41]
        def values(i):
            stopped = (mode in (2, 4, 5) and i < 2) or (mode == 5 and 8 <= i < 16)
            speed = 0 if stopped else 1 if mode == 4 or 12 <= i < 15 else .375
            parameters = [speed, 0, [0, .3, 1, 1.75, 2.8, .75, .5][i%7]]
            if nested:
                parameters.append([.25, .625, .75, 0, 1][i%5])
            return (parameters, [1, .75, 1.25, .875], [0]*4)
        bindings = [[0, 2, 3], [1, 2], [0, 1], [1, 3]] if sparse else [[0, 1, 2, 3]]*4
        groups = [[0, -2], [0, -3]] + ([[-4, 3], [1, 2]] if nested else [[1, 2, 3]])
        yield tree_steps(native, specs, groups, [17, 0, 49, 17][:len(groups)], values(0),
                         [(values(i), dt) for i in range(1, len(events)+1)], loop=loop,
                         overlays=[(False, mapping) for mapping in bindings],
                         masks=[None, [[0, .25, 1, 0], [1, .75, 0, 1]]] + [None]*(len(groups)-2),
                         keys=[[0, 1], None] + [list(range(len(g))) for g in groups[2:]], split=True,
                         cyclic=dict(events=events, duration=.2, compass=2))


def cyclic_vectors(native, bound_duration=False, ladder_flags=None):
    """63130–40: live direction, freeze, arm, cross-fade and re-cross."""
    for nested, marked, dt, mode in itertools.product((False, True), (False, True), (1/30, .0625), range(8)):
        if ladder_flags and not nested:
            continue
        groups = [[-2, -3], [0, 1], [2, 3]] if nested else [[0, 1, 2]]
        n = 4 if nested else 3
        specs = [(d, 1, [(0, .125+i*.025), (1, .7*d)] if marked else [])
                 for i, d in enumerate((1, 1.2, 1.375, .875)[:n])]
        params = [.25, .6, .75, .2, 0, 1, .5, .25, 1, 1.3, 1.9, 0, .25, .8, 1, 0]
        if mode >= 6:
            params = [0, 0, 0, 1, 1, 1, 1, 1, len(groups[0])-.125, .125, 0, 1, 1.5, 0]
        def values(i):
            direction = params[i % len(params)]
            parameters = [direction, .25 if i < 10 else .6, .8] if nested else [direction]
            if bound_duration:
                # Vary on the frame before the cross, on delivery itself,
                # during the fade and before the reflection at step seven.
                duration = {4: 0 if mode == 2 else .25, 5: .375, 7: .5, 8: .125, 15: .3125}.get(i, .1875)
                parameters.insert(1, duration)
            return (parameters, [1, .75, 1.3, .9][:n], [0]*n)
        events = [[] for _ in range(24)]
        if mode:
            events[0] = [41]  # ignored before freeze
            events[2] = [40]
            events[3] = [40]
        if mode >= 2:
            events[4] = [41]
        if mode == 4:
            events[7] = [41]
        if mode == 5:
            events[15] = [40, 41]
        if mode == 7:
            events[5] = [41]  # reflect at zero age
        yield tree_steps(native, specs, groups, ladder_flags or [49]+[17]*(len(groups)-1), values(0),
                         [(values(i+1), dt) for i in range(len(events))],
                         overlays=[(False, [0, 1, 2, 3])]*n,
                         cyclic=dict(events=events, duration=0 if mode == 2 else .2,
                                     **({"boundDuration": True} if bound_duration else {})))


def compass_paths(native):
    """Masked parents, selector aliases, mixed clocks and an independent seam."""
    for flags in ([49, 17, 16], [48, 16, 16]):
        yield from cyclic_vectors(native, ladder_flags=flags)
    # The same synchronized ladder is reachable directly, through a
    # directional selector, and through one of that selector's masks.
    for marked, dt, loop in itertools.product((False, True), (1/30, .0625), (False, True)):
        specs = [(d, 1, [(0, .125), (1, .7*d)] if marked else []) for d in (.75, 1, 1.25, 1.5)]
        groups = [[-2, -4], [-3, 3], [-4, -5, -4], [0, 1], [-4, 2]]
        def choices(i):
            return ([int(i % 5 == 4), [0, .5, 1, 1.85][i % 4], i % 3, [0, .3, 1][(i//2) % 3], 0],
                    [1, .75, 1.25, .875], [0]*4)
        yield tree_steps(native, specs, groups, [0, 48, 0, 17, 0], choices(0),
                         [(choices(i+1), dt) for i in range(24)], loop=loop, selectors=[3, None, 3, None, None],
                         overlays=[(False, [0, 1, 2, 3])]*4, keys=[None, [0, 1], None, [0, 1], None],
                         masks=[None, None, None, None, [[0, .25, 1, 0], [1, .75, 0, 1]]])
    for path, marked, dt, recross in itertools.product(
            ("master", "selector", "seam"), (False, True), (1/30, .0625), (False, True)):
        specs = [(d, 1, [(0, .125), (1, .7*d)] if marked else []) for d in (.75, 1, 1.25, 1.5)]
        masks = [[0, .25, 1, 0], [1, .75, 0, 1]]
        selectors = None
        if path == "selector":
            groups, flags, compass = [[-2, -3, -3], [0, -3], [1, 2, 3]], [0, 0, 49], 2
            selectors = [3, None, None]
            edges, keys = [None, masks, None], [None, None, [0, 1, 2]]
        elif path == "seam":
            groups, flags, compass = [[-2, 3], [-3, 2, -3], [0, 1]], [0, 48, 16], 1
            edges, keys = [masks, None, None], [None, [.15, 1.5, 2.85], [0, 1]]
        else:
            groups, flags, compass = [[0, -2], [1, 2, 3]], [0, 49], 1
            edges, keys = [masks, None], [None, [0, 1, 2]]
        events = [[] for _ in range(24)]
        events[2], events[5], events[16] = [40], [41], [40, 41]
        if recross:
            events[8] = [41]
        def values(i):
            direction = [0, .125, 1, 1.75, 2.9, .75, .5][i%7]
            params = [0, direction]
            if path == "selector":
                params = [[0, 1, 2, 1, 0][i%5], 0, direction]
            if path == "seam":
                params.append([.25, .625, 0, 1][i%4])
            return (params, [1, .75, 1.25, .875], [0]*4)
        yield tree_steps(native, specs, groups, flags, values(0),
                         [(values(i+1), dt) for i in range(len(events))], selectors=selectors,
                         overlays=[(False, [0, 1, 2, 3])]*4, masks=edges, keys=keys,
                         masters=[0, -1] if path == "master" else None,
                         cyclic=dict(events=events, duration=.2, compass=compass))


def jump_vectors(native):
    """Four directions; zero-weight forward master on both sides of a crossing."""
    for marked, loop, dt, mode in itertools.product((False, True), (False, True), (1/30, .0625), range(6)):
        specs = [(d, 1, [(0, .125+i*.025), (1, .7*d)] if marked else [])
                 for i, d in enumerate((1, 1.2, 1.375, .875))]
        directions = [0, .5, 1, 1.25, 2, 2.5, 3, 3.75, 0, .125, 1.5, 2.75, 3, 0]
        def values(i):
            return ([directions[(i+mode) % len(directions)]], [1, .75, 1.3, .9], [0]*4)
        events = [[] for _ in range(32)]
        if mode:
            events[2] = [40]
            events[5] = [41]
        if mode > 1:
            events[8] = [41]
        if mode > 2:
            events[15] = [40, 41]
        if mode > 3:
            events[23] = [40]
            events[25] = [41]
        yield tree_steps(native, specs, [[0, 1, 2, 3]], [49], values(0),
                         [(values(i+1), dt) for i in range(len(events))], loop=loop, masters=[0],
                         overlays=[(False, [0, 1, 2, 3])]*4, cyclic=dict(events=events, duration=.2))


def master_vectors(native):
    """B01C79 selects delta edges by descriptor, B02371 copies an independent master's clock."""
    for (groups, positions), flags, marked, dt in itertools.product((
            ([[0,-2], [1,2]], (0,1)),
            ([[-2,2], [0,1]], (0,0)),
            ([[-2,-3], [0,1], [2,3]], (1,0,1)),
            ([[-2,3], [0,-3], [1,2]], (0,1,0))),
            ((16,16), (16,17), (17,16), (17,17), (25,17)), (False,True), (1/30,.125)):
        n = len(groups)+1
        specs = [(duration, 1, [(0, .05*(i+1)), (1, .6+.1*i)] if marked else [])
                 for i,duration in enumerate((1, 1.25, 1.5, 1.375)[:n])]
        controls = []
        for i, params in enumerate(((0,.3,1), (1,0,.4), (.5,1,0), (.7,.7,.5), (0,.4,.7), (.6,0,1), (1,1,1))):
            rates = [.7,1.3,.9,1.2]
            k = i % 4
            controls.append((params[:len(groups)], (rates[k:]+rates[:k])[:n], [.1,.2,.3,0][:n]))
        for mode in (1,2,3):
            masters = [p if mode & (1 if not i else 2) else -1 for i,p in enumerate(positions)]
            yield tree_steps(native, specs, groups, [flags[0]]+[flags[1]]*(len(groups)-1), controls[0],
                             [(v, dt) for v in controls*2], masters=masters)


def slow_masters(native):
    """Zero-frequency entry under nested master, parametric and kept arms."""
    for speed, marked, dt, mode, root, child in itertools.product(
            (0, .0001, -.0001), (False, True), (1/30, .0625), (16, 17, 25), (-1, 0, 1), (-1, 0, 1)):
        specs = [(d, 1, [(0, .125), (1, .75)] if marked else []) for d in (1, 1.25, 1.375)]
        for i in range(3):
            def values(j):
                rates = [1, -1, 1]
                rates[i] = speed if j % 4 < 2 else -1
                rates[(i+1) % 3] = 0 if j % 5 == 2 else .875
                return ([(.375, .75), (1, 0), (0, 1), (.5, .25), (.25, .75)][j % 5], rates, [0, .25, 0])

            yield tree_steps(native, specs, [[-2, 2], [0, 1]], [mode, 17], values(0),
                             [(values(j), dt) for j in range(15)], masters=[root, child])


def overlay_vectors(native):
    body = (False, [1, 3])
    normal = (False, [2, 0, 3, 1])
    partial = (False, [0, 2])
    delta = (True, [1, 2])
    for (layout, subtract), flags, marked, dt in itertools.product((
            ((body, normal, partial), True),
            ((body, partial, delta, normal), True),
            ((body, partial, normal, delta), True),
            ((body, delta, partial), False),
            ((body, partial, delta), False),
            ((body, delta, (True, [0, 3])), False)),
            ([16,16], [16,24], [16,17], [17,17], [17,25], [25,17]), (False,True), (1/30,.1)):
        # Two shared markers with zero total timing weight produce native
        # NaNs (B26B3C). Keep a timing donor in marked synchronized runs.
        if marked and flags[1] & 1 and (layout[1][0] and layout[-1][0]):
            continue
        specs = [(duration, 1, [(0, .05*(i+1)), (1, .6+.1*i)] if marked else [])
                 for i,duration in enumerate((1, 1.25, 1.5, 1.375)[:len(layout)])]
        groups = [[0, -2], list(range(1, len(layout)))]
        controls = [([outer, inner*(len(layout)-2)], [.7,1.3,.9,1.2][:len(layout)], [.1,.2,.3,0][:len(layout)])
                    for outer,inner in ((0,0),(.4,0),(.5,.4),(.7,.8),(.2,1),(.4,.5),(.3,.2),(0,.7),(.7,.6),(.6,0))]
        if marked and flags[1] & 1:
            for params, _, _ in controls:
                # First interval; a non-additive first or second slot always contributes.
                params[1] = .15 + .7 * params[1]/(len(layout)-2)
        yield tree_steps(native, specs, groups, flags, controls[0], [(v, dt) for v in controls*2],
                          overlays=layout, subtract=subtract)


def nested_deltas(native):
    """Unwrapped normal and additive children of a live selector or subtractor."""
    base = (False, [1, 3])
    normal = (False, [2, 0, 3, 1])
    partial = (False, [0, 2])
    delta = (True, [1, 2])
    dense = (True, [0, 1, 2, 3])
    layouts = [
        ([[0, -2], [1, 2, 1, 3]], [None, 3], (base, delta, normal, dense), False),
        ([[0, -2], [1, -3], [2, 3]], [None, 4, 3], (base, delta, partial, dense), False),
        ([[0, -2], [1, -3], [2, 3]], [None, 3, None], (base, dense, partial, delta), False),
        ([[0, -2], [1, -3], [2, 3]], [None, None, 3], (base, normal, partial, delta), True),
        ([[0, -2], [-3, 3], [1, 2]], [None, None, 4], (base, delta, partial, normal), True),
        ([[0, -2], [1, -3], [2, 3]], None, (base, partial, normal, delta), True),
        ([[0, -2], [-3, 3], [1, 2]], None, (base, partial, normal, base), True),
        ([[0, -2], [1, -3], [2, 3]], None, (base, delta, partial, normal), False),
    ]
    for (groups, kinds, assets, subtract), flags, marked, dt in itertools.product(
            layouts, (16, 17, 24, 25), (False, True), (1/30, .125)):
        specs = [(d, 1, [(0, .05*(i+1)), (1, .6+.1*i)] if marked else [])
                 for i,d in enumerate((1, 1.25, 1.5, 1.375))]
        modes = kinds or [None]*len(groups)
        blends = [flags if k is None else 0 for k in modes]
        controls = []
        for i in range(20):
            params = []
            for j, kind in enumerate(modes):
                if kind is not None:
                    values = (0, 1, 0, 2, 3, 0, -1, 1)
                elif j == 0 or marked and flags & 1:
                    values = (.25, .6, .875, .4, .75)
                else:
                    values = (.2, 1, .5, 0, .8)
                params.append(values[(i+j) % len(values)])
            controls.append((params, [.7, 1.3, .9, 1.2], [.1, .2, .3, 0]))
        # A selector may leave only additive timing contributors in the
        # subtractor. Use its explicit master for marked sync in that layout.
        masters = None
        if marked and flags & 1 and (modes[1] is None and assets[1][0]):
            masters = [-1, 0, -1]
        yield tree_steps(native, specs, groups, blends, controls[0], [(v, dt) for v in controls],
                         selectors=kinds, overlays=assets, subtract=subtract, masters=masters)


def single_children(native):
    """Keep the one-child parent in the update, generation and movement paths."""
    sync, parametric = 1, 16
    for nested, marked, dt, timing, (kind, key) in itertools.product(
            (False, True), (False, True), (1/30, .0625), (0, sync),
            ((parametric, 0), (parametric, 400), (0, .25), (0, 1))):
        groups = [[0, -2], [1]] if nested else [[0]]
        flags = [parametric | timing, kind | timing] if nested else [kind | timing]
        keys = [[0, 1], [key]] if nested else [[key]]
        specs = [(d, 1, [(0, .125), (1, d*.675)] if marked else []) for d in (1.2, 1.375)[:len(groups)]]
        layout = [(False, [1, 3]), (False, [2, 0, 3, 1])][:len(groups)]
        controls = []
        for i, at in enumerate((-1, 0, 15, 400, 500, .25, 0, 1)):
            parameters = [[0, .3, 1, .5, 0, 1, 1, 0][i], at] if nested else [at]
            controls.append((parameters, [.75 if i < 5 else 1.25, 1.3][:len(groups)], [.125, .375][:len(groups)]))
        yield tree_steps(native, specs, groups, flags, controls[0], [(v, dt) for v in controls*2],
                         overlays=layout, keys=keys)


def vectors(native):
    shapes = [
        [[], [], [], []],
        [[(0, .1)], [(0, .2)], [(0, .6)], [(0, .3)]],
        [[(0, .15), (1, .75)], [(1, .25), (0, 1.5)], [(0, .1), (1, .6)], [(1, .4), (0, 1)]],
        [[(0, .1), (2, .2), (1, .8)], [(0, .1), (1, .9)], [(1, .2)], []],
    ]
    trees = [
        [[-2, -3], [0, 1], [2, 3]],
        [[-2, 3], [0, 1, 2]],
        [[0, -2], [1, 2, 3]],
        [[-2, 3], [0, -3], [1, 2]]
    ]
    for groups, shape, dt, mode, changing in itertools.product(
            trees, shapes, (1/30, .1), (0, 1, 2, 3, 4), (False, True)):
        flags = [[16]*3, [16, 17, 17], [17]*3, [25, 17, 17], [17, 25, 25]][mode][:len(groups)]
        specs = [(duration, 1, points) for duration, points in zip((1, 2, 1.2, 1.375), shape)]
        controls = []
        for i, params in enumerate(((0, .4, 1), (.4, 1, 0), (1, 0, .7), (.5, .5, 1), (0, 1, 1),
                                    (0, .6, .25), (1, 0, 0), (1, .7, .4), (.7, .3, .7), (.3, .5, .5))):
            rates = [.7, 1.3, .9, 1.2]
            starts = [.1, .2, .3, 0]
            if changing:
                j = i % 4
                rates = rates[j:] + rates[:j]
                starts = starts[-j:] + starts[:-j]
            controls.append(([p*(len(g)-1) for p, g in zip(params, groups)], rates, starts))
        yield tree_steps(native, specs, groups, flags, controls[0], [(v, dt) for v in controls*2])


if __name__ == "__main__":
    import json
    import sys
    from pathlib import Path
    from native_check import Native
    from native_machine import allocator

    if not __debug__ or len(sys.argv) != 2:
        raise SystemExit("python3 native_tree.py SkyrimSE.exe.unpacked.exe")
    engine = Native(Path(sys.argv[1]))
    allocator(engine)
    json.dump(list(parent_vectors(engine)), sys.stdout, separators=(",", ":"), allow_nan=False)
