"""BSBoneSwitchGenerator: resolved masks, sparse validity and ordered overrides."""
import itertools
from native_tracks import Tracks, CONTEXT, INPUTS, OUTPUT, IDENTITY, transform


def install(native, root, children, masks):
    put = native.movement.put
    assert 1 <= len(masks) <= 3 and len(children) == len(masks)+1
    put(root, "Q", native.base+0x1a03348)
    put(root+0x50, "QQII", children[0], root+128, len(masks), len(masks))
    for i, mask in enumerate(masks):
        desc = root+256+i*640
        put(root+128+i*8, "Q", desc)
        put(desc, "Q", native.base+0x1a03520)
        put(desc+48, "QQ", children[i+1], desc+64 if mask is not None else 0)
        if mask is not None:
            assert len(mask) <= 127
            put(desc+112, "QII", desc+128, len(mask), len(mask))
            put(desc+128, f"{len(mask)}f", *mask)


def vectors(native):
    for n, layers, layout in itertools.product((1, 3, 4, 5, 31, 32, 33, 46), (1, 2, 3), range(7)):
        t = Tracks(native, [IDENTITY]*n)
        masks, children = [], []
        dense = (1 << (n+1))-1
        for i in range(layers+1):
            output = 0x138000+i*0x1000
            values = [transform(.4*i+.01*j, .13*i-.025*j, (i+j)%3) for j in range(n+2)]
            valid = dense
            if layout in (2, 3, 4):
                valid = sum(1 << j for j in range(n) if (j+i)%2 == 0)
            if i:
                mask = [[0, 1, -.5, .001, 2][(i+j)%5] for j in range(n)]
                if layout in (1, 2):
                    mask = [.01*i]*n
                elif layout == 4:
                    mask = [0]*n
                elif layout == 5:
                    mask = mask[:-1]
                elif layout == 6:
                    mask = None
                masks.append(mask)
            t.put(INPUTS+8*i, "Q", output)
            t.output(output, values)
            t.put(output+176+n*48, "Q", valid)
            children.append(dict(tracks=values, valid=valid))
        root = 0x13c000
        install(native, root, [0x13d000+i*128 for i in range(layers+1)], masks)
        t.output(OUTPUT)
        native.call(0xbb35e0, root, CONTEXT, INPUTS, OUTPUT)
        yield dict(children=children, masks=masks, result=t.result())


def trees(native):
    from native_tree import tree_steps
    for layers, sparse, dt, layout in itertools.product((1, 2, 3), range(3), (1/30, .125), range(3)):
        n = layers+1
        specs = [(1+i*.25, 1, [(0, .125), (1, .6)]) for i in range(n)]
        masks = [[0, .5, 1, 0], [.01, 1, 0, -.2], [0, .7, 0, 1]][:layers]
        if layout == 1:
            masks[-1] = None
        if layout == 2:
            masks[-1] = [1, 1]
        def values(i):
            return ([], [(.75, 1.25, 1, 1.5)[(i//6+j)%4] for j in range(n)], [0]*n)
        overlays = [(False, [0, 2] if sparse and i%2 == sparse%2 else [0, 1, 2, 3]) for i in range(n)]
        yield tree_steps(native, specs, [list(range(n))], [0], values(0),
                         [(values(i), dt) for i in range(24)], overlays=overlays, switch=masks)


def paths(native, nested=False):
    """Unshared and shared controls through independent switches and parametric ladders."""
    from native_tree import tree_steps
    # S: switch, M: manual selector, P: parametric blender, B: fixed blender.
    layouts = [
        ("SM", [[0, -2], [1, 2, 1]]),
        ("MS", [[0, -2, 2, -2], [0, 1]]),
        ("BSS", [[-2, -3], [0, 1], [1, 0]]),
        ("MSS", [[-2, -3, 0], [0, 1], [2, 0]]),
        ("PS", [[-2, 0], [0, 1]]),
        ("PS", [[0, -2], [0, 1]]),
        ("PSSM", [[-2, 0, -3], [0, 1], [0, -4], [2, 2, 3]]),
        ("PMS", [[-2, -3], [0, 1, 2], [0, 1]]),
        ("SB", [[0, -2], [1, 0]]),
        ("PB", [[0, -2], [0, 1]]),
        ("MSP", [[-2, -3, 0], [0, 1], [-2, 0]]),
        ("PS", [[-2, -2, 0], [0, 1]]),
        ("BSP", [[-2, -3], [0, 1], [2, -2]]),
        ("BSM", [[-2, -3], [0, 1], [-2, 2, 1]])]
    if nested:
        # A pair of selectors used both separately and together under
        # a bone switch, as in MagicReady_LHSelector_MSG.
        layouts = [
            ("SMM", [[-2, -3], [0, 1], [2, 3]]),
            ("SMM", [[-2, -3], [0, 1, 0], [1, 0]]),
            ("MSMM", [[-2, -3, -4], [-3, -4], [0, 1], [2, 3, 2]]),
            ("MMMS", [[-2, -3, -4], [0, 1], [2, 3], [-2, -3]]),
            ("MMMMS", [[-2, -3], [0, 1], [-4, -5], [2, 3], [-2, -4]]),
            ("SMMMMS", [[0, -2], [-3, -4], [1, 2], [-5, -6], [3, 1], [-3, -5]]),
            ("SMMMS", [[0, -2], [-3, -4, -5], [1, 2], [3, 1], [-3, -4]]),
            ("SMS", [[0, -2], [1, -3], [1, 2]])]
    for (layout, groups), dt, sparse, reverse, skip in itertools.product(
            layouts, (1/30, .125), (False, True), (False, True), (False, True)):
        n = max(max(g) for g in groups)+1
        specs = [(d, 1, [(0, .125), (1, d*.7)]) for d in (.5, .625, .875, 1)[:n]]
        masks = [[0, 1, .5, 0], [1, 0, 0, .25]]
        switches = [dict(mask=masks[i%2], skip=skip) if c == "S" else None for i, c in enumerate(layout)]
        keys = [[1-j if reverse else j for j in range(len(g))] if c == "P" else None
                for c, g in zip(layout, groups)]
        def values(i):
            seq = [0, .25, .75, 1, 1, 1.5, 2, 1.25, 1, 0, .5, 2, 0]
            at = seq[i%len(seq)]
            return ([(1-at if reverse else at) if c == "P" else
                     ((i//(2+j%3)+j) if nested else i//2)%len(g) if c == "M" else 0
                     for j, (c, g) in enumerate(zip(layout, groups))],
                    [.75+i%3*.25, 1.25-i%2*.5, .8, 1.2][:n], [.025*(i%4), .125, 0, .25][:n])
        bindings = [[0, 2], [1, 2, 3], [0, 1], [2, 3]] if sparse else [[0, 1, 2, 3]]*4
        yield tree_steps(native, specs, groups, [16 if c == "P" else 0 for c in layout], values(0),
                         [(values(i), dt) for i in range(1, 27)], [3 if c == "M" else None for c in layout],
                         loop=not reverse, overlays=[(False, mapping) for mapping in bindings[:n]],
                         masks=[[None, masks[0]] if c == "B" else None for c in layout], switches=switches, keys=keys)
