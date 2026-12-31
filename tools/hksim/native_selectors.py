"""Manual selection via 60016, 59545/6 and the graph scheduler."""
import itertools
import struct
from native_blender import bind_reals
from native_machine import graph_nodes, graph_steps
from native_tracks import Tracks, IDENTITY, CONTEXT
from native_tree import selector_binding, selector_node, tree_steps


def forward_outputs(native):
    """59551 has an in-place fast path and otherwise tail-calls AECA70."""
    from native_tracks import NODE, INPUTS, OUTPUT, transform
    for count, inplace in itertools.product((1, 4, 46), (False, True)):
        t = Tracks(native, [IDENTITY]*count)
        src = OUTPUT if inplace else OUTPUT+4096
        t.output(OUTPUT)
        t.output(src, [transform(i, i*.15) for i in range(count+2)])
        expected = bytes(t.u.mem_read(src+16, 176+48*count))
        t.put(INPUTS, "Q", src)
        native.call(0xb037f0, NODE, CONTEXT, INPUTS, OUTPUT)
        assert t.u.mem_read(OUTPUT+16, len(expected)) == expected


def stock_layouts(archive):
    from reference_audit import inspect, members, payload
    with archive.open("rb") as stream:
        for path, entry in list(members(stream)):
            if not path.endswith(".hkx"):
                continue
            data = payload(stream, *entry)
            if b"hkbManualSelectorGenerator" not in data:
                continue
            base, objects, links = inspect(data)
            graph = next(p for p, k in objects.items() if k == "hkbBehaviorGraphData")
            for node, kind in objects.items():
                if kind != "hkbManualSelectorGenerator":
                    continue
                count, = struct.unpack_from("<I", data, base+node+80)
                children = [links[links[node+72]+8*i] for i in range(count)]
                bindings = links[node+16]
                assert struct.unpack_from("<I", data, base+bindings+24)[0] == 1
                field = links[bindings+16]
                assert data.startswith(b"selectedGeneratorIndex\0", base+links[field])
                index, bit, source = struct.unpack_from("<ibb", data, base+field+28)
                assert bit == -1 and source == 0
                yield data[base+links[graph+32]+6*index+4], [children.index(c) for c in children]


def bindings(native, archive):
    # Replace the children by opaque identities, keeping repeated pointers.
    # B03500 compares those pointers before requesting the membership rebuild.
    t = Tracks(native, [IDENTITY])
    graph, root, arena = 0x131000, 0x138000, 0x139000
    t.graph([root])
    graph_nodes(native, graph, [root], [0x13c010], [0], True, [(1, 1, [])], [], False)
    t.put(CONTEXT+8, "Q", graph)
    words, _ = bind_reals(t.put, graph, [root], [[0x58]], arena)
    layouts = [(kind, list(range(n))) for kind in range(5) for n in (1, 4, 128)]
    layouts.extend((kind, [0, 1, 0, 1]) for kind in range(5))
    if archive:
        layouts.extend(stock_layouts(archive))
        assert len(layouts) == 602
    for kind, slots in layouts:
        selector_node(native, root, [0x13c010 + 16*j for j in slots])
        selector_binding(t.put, arena, 0, kind)
        values = [1, 3, 0, 2, -1, 127, 128, 255, 256, 257, 16777217, -2147483648, 2147483647]
        if kind == 4:
            values += [1.99, -2.7, 1e30]
        rows = []
        for j, v in enumerate(values):
            t.put(words, "f" if kind == 4 else "i", v)
            t.put(graph+0x12e, "B", 0)
            native.call(0xadba30, root, CONTEXT)
            native.call(0xb03500 if j else 0xb034e0, root, CONTEXT)
            selected, current = struct.unpack("<bb", native.u.mem_read(root+0x58, 2))
            rows.append([v, selected, current, native.u.mem_read(graph+0x12e, 1)[0]])
        yield dict(kind=kind, slots=slots, rows=rows)


def shared_paths(native):
    """Same saved clip below distinct, mutually exclusive selector paths."""
    for groups, kind, loop, dt, markers in itertools.product(
            ([[-2, 1, 0], [0, 1]], [[-2, -3], [0, 1], [1, 0]]),
            (0, 3, 4), (False, True), (1/30, .125), (0, 2)):
        specs = [(d, 1, [(0, .125), (1, d*.7)][:markers]) for d in (.5, .625)]
        controls = []
        for i, (outer, left, right) in enumerate((
                (0, 1, 0), (1, 1, 0), (0, 1, 1), (1, 0, 0), (1, 1, 0), (1, 1, 0),
                (0, 0, 1), (1, 1, 1), (0, 0, 0), (2, 1, 0), (0, 1, 1), (1, 0, 1))):
            controls.append(([outer, left, right][:len(groups)], [.75+i%3*.25, 1.25-i%2*.5],
                             [.025*(i%4), .125]))
        yield tree_steps(native, specs, groups, [0]*len(groups), controls[0],
                         [(v, dt) for v in controls*2], [kind]*len(groups), loop,
                         overlays=[(False, [0, 2]), (False, [1, 3])])


def masked_paths(native):
    """Direct and masked paths to one clip, including coexisting parents."""
    layouts = [
        ([[0, -2, 0, 2], [1, 0]], [True, False]),
        ([[-2, 1, 2], [0, 1]], [True, False]),
        ([[-2, -3], [0, 1], [1, 2]], [True, False, False]),
        ([[-2, 2, 1], [0, -3], [1, 0]], [True, True, False]),
        ([[0, -2], [0, 1]], [False, False]),
        ([[-2, 2], [0, 1, 0]], [False, False]),
        ([[-2, -3], [0, 1], [1, 2]], [False, False, False]),
        ([[-2, -3], [0, 1], [1, 2]], [False, True, True]),
        ([[0, -2], [0, 1]], [False, True])]
    patterns = [None, [1, 0, .5, .25], [.25, 1, 0, .75], [0, .5, 1, 1]]
    for (groups, selected), dt, loop, sparse, phase in itertools.product(
            layouts, (1/30, .125), (False, True), (False, True), range(2)):
        kinds = [3 if flag else None for flag in selected]
        masks = [None if selected[i] else [patterns[(i+j+phase)%4] for j in range(len(group))]
                 for i, group in enumerate(groups)]
        n = max(max(g) for g in groups)+1
        specs = [(d, 1, [(0, .125), (1, d*.7)]) for d in (.5, .625, .875)[:n]]
        def values(i):
            seq = [0, 1, 1, 0, 2, 0, 1, 2, 1, 0, 3, 0]
            return ([seq[(i+k*3+phase)%12] % len(g) if selected[k] else 0 for k, g in enumerate(groups)],
                    [.75+i%3*.25, 1.25-i%2*.5, .8][:n], [.025*(i%4), .125, 0][:n])
        bindings = [[0, 2], [1, 2, 3], [0, 1]] if sparse else [[0, 1, 2, 3]]*3
        yield tree_steps(native, specs, groups, [0]*len(groups), values(0),
                         [(values(i), dt) for i in range(1, 25)], kinds, loop,
                         overlays=[(False, mapping) for mapping in bindings[:n]], masks=masks)


def synchronized_paths(native):
    """A selector can preserve a control across a change of timing parent."""
    layouts = [
        ([[0, -2, 2], [0, 1]], [3, None], [0, 1]),
        ([[-2, 1, 2], [0, 1]], [3, None], [0, 1]),
        ([[-2, -3], [0, 1], [1, 2]], [3, None, None], [0, 1, 1]),
        ([[-2, -3], [0, 1], [1, 2]], [3, None, 3], [0, 1, 0]),
        ([[-2, -4], [0, -3], [1, 2], [2, 3]], [3, None, 3, 3], [0, 1, 0, 0]),
        ([[-2, -4], [0, -3], [1, 2], [2, 3]], [3, None, None, 3], [0, 1, 16, 0])]
    for (groups, kinds, flags), master, dt, markers, loop in itertools.product(
            layouts, (-1, 0, 1), (1/30, .125), (0, 2), (False, True)):
        n = max(max(g) for g in groups)+1
        specs = [(d, 1, [(0, .125), (1, d*.7)][:markers]) for d in (.75, 1, 1.25, 1.5)[:n]]
        def values(i):
            slot = [0, 0, 1, 1, 0, 1, 0, 2, 0, 1, 1, 0][i%12]
            return ([slot%len(groups[0])] + [0 if f == 1 else (i//4)%2 if k else (i%5)*.25
                                              for k, f in zip(kinds[1:], flags[1:])],
                    [.75+i%3*.25, 1.25-i%2*.5, .8, 1.2][:n], [.025*(i%4), .125, 0, .25][:n])
        yield tree_steps(native, specs, groups, flags, values(0),
                         [(values(i), dt) for i in range(1, 25)], kinds, loop,
                         overlays=[(False, [0, 1, 2, 3] if i%2 else [0, 2]) for i in range(n)],
                         masters=[master if f == 1 else -1 for f in flags],
                         masks=[[None, [1, 0, .5, .25]] if f == 1 else None for f in flags],
                         keys=[[0, 1] if f == 16 else None for f in flags])


def shared_ladders(native):
    """Keep the synchronized blender itself when a selector adds one or two masks."""
    layouts = [
        ("MLB", [[-2, -3, -2], [0, 1, 2], [-2, 3]]),
        ("MBL", [[-2, -3, 3], [-3, 2], [0, 1]]),
        ("MLMBB", [[-2, -3], [0, 1], [-4, -5], [-2, 2], [-2, 2, 3]]),
        ("MBLB", [[-2, -4, 3], [-3, 2], [0, 1], [-3, 3]])]
    for (layout, groups), dt, marked, loop, sparse, reverse in itertools.product(
            layouts, (1/30, .125), (False, True), (False, True), (False, True), (False, True)):
        specs = [(d, 1, [(0, .125), (1, d*.7)] if marked else []) for d in (.75, 1, 1.25, 1.5)]
        kinds = [3 if c == "M" else None for c in layout]
        masks = [[None, [0, .25, 1, 0], [1, 0, 0, .5]][:len(g)] if c == "B" else None
                 for c, g in zip(layout, groups)]
        keys = [[-j if reverse else j for j in range(len(g))] if c == "L" else None
                for c, g in zip(layout, groups)]
        def values(i):
            at = [0, .25, .75, .5, 1, 1.25, 1.75, 2, 1, .5, 0, .25][i%12]
            return ([(-at if reverse else at) if c == "L" else (i//(2 if j else 5))%len(g) if c == "M" else 0
                     for j, (c, g) in enumerate(zip(layout, groups))],
                    [.75+i%3*.25, 1.25-i%2*.5, .8, 1.2], [.025*(i%4), .125, 0, .25])
        bindings = [[0, 2], [1, 2, 3], [0, 1], [2, 3]] if sparse else [[0, 1, 2, 3]]*4
        yield tree_steps(native, specs, groups, [17 if c == "L" else 0 for c in layout], values(0),
                         [(values(i), dt) for i in range(1, 31)], kinds, loop,
                         overlays=[(False, mapping) for mapping in bindings], masks=masks, keys=keys)


def trees(native):
    yield from shared_paths(native)
    layouts = [([[0, 1, 2, 3]], [0], [True]), ([[0, 1, 0, 1]], [0], [True]),
               ([[-2, 2], [0, 1]], [0, 0], [True, True]),
               ([[-2, 2], [0, 1]], [0, 17], [True, False]),
               ([[-2, 2], [0, 1]], [16, 0], [False, True]),
               ([[-2, 2], [0, 1]], [17, 0], [False, True])]
    for (groups, flags, mask), kind, dt, markers in itertools.product(
            layouts, range(5), (1/30, .1), (0, 1, 2)):
        kinds = [kind if selector else None for selector in mask]
        count = 1 + max(max(g) for g in groups)
        specs = [(d, 1, [(0, .125), (1, d*.7)][:markers]) for d in (1.2, 1.375, 2, 1)[:count]]
        controls = []
        for j in range(18):
            params = [([0, 1, 1, 3, 0, 2, 127, 128, -1, 257, 0, 0] if selector else
                       [0, .25, .6, 1, 1, .5, 0, .125, .3, 0, 1, 0])[(j + i*3) % 12]
                      for i, selector in enumerate(mask)]
            controls.append((params, [[.7, 1.3, .9, 1][(j//3+i)%4] for i in range(count)],
                             [[.1, .2, .3, 0][(j//4+i)%4] for i in range(count)]))
        yield tree_steps(native, specs, groups, flags, controls[0], [(v, dt) for v in controls], kinds)
    # SINGLE arms: dwell past the endpoint, change index to an alias,
    # switch to a different generator, and finally return to the first one.
    for kind, dt in itertools.product(range(5), (1/30, .125)):
        controls = [([j], [1, 1.3], [0, .1]) for j in [0]*15 + [2]*3 + [1]*14 + [3, 0, 0]]
        yield tree_steps(native, [(.4, 1, []), (.45, 1, [])], [[0, 1, 0, 1]], [0],
                         controls[0], [(v, dt) for v in controls], [kind], loop=False)


def machines(native):
    for which, dt, mode, markers, sync in itertools.product(
            ([True, True], [False, True], [True, False]), (1/30, .1), (1, 2, 3), (0, 1, 2), (0, 2)):
        tree = dict(groups=[[0, 1], [2, 3]], states=[-1, -2, -1, -2], blendFlags=17,
                    selectors=which, initial=[0, 1])
        specs = [(d, rate, [(0, .125), (1, d*.7)][:markers])
                 for d, rate in ((1.2, .7), (1.375, 1.3), (2, .9), (1, 1))]
        frames = [([1] if i in (3, 12) else [], dt,
                   [[0, 1, .5, 0, .5, 1, 1, 0, 1][(i+j*2) % 9] for j in range(2)]) for i in range(20)]
        yield graph_steps(native, [(0, 5), (.08, 10), (.37, 15)], frames, [0, .125, .2, 0],
                          seconds=.2, mode=mode, sync=specs, flags=[sync]*4, tree=tree)
        if all(which):
            spec = dict(single=True, bound=False, alarm=.125, event=60, gate=[7, 8, True])
            gated = [(events + ([8, 7] if i in (3, 4, 12) else []), step, values)
                     for i, (events, step, values) in enumerate(frames)]
            yield graph_steps(native, [(0, 5), (.08, 10), (.37, 15)], gated, [0, .125, .2, 0],
                              seconds=.2, mode=mode, sync=specs, flags=[sync]*4, tree=tree, modifiers=spec)
