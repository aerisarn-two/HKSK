"""AE 58510 nested blender trees. Negative IDs are blenders in preorder, leaves start at zero."""
import itertools
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_blender import bind_reals
from native_machine import graph_nodes, HEAP, STUB, QUEUE
from native_tracks import Tracks, IDENTITY, CONTEXT, CHARACTER, OUTPUT


def blender_node(native, node, children, flags, world):
    put = native.movement.put
    n = len(children)
    assert 1 <= n <= 3
    put(node, "Q", native.base + 0x19de110)
    put(node + 0x28, "B", 1)
    put(node + 0x50, "ffhH", -1, 1, -1, flags)
    put(node + 0x60, "QIIQIIQII", node+256, n, n, node+288, 0, n, node+320, 0, n)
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


def tree_steps(native, specs, groups, flags, initial, frames, selectors=None, loop=True):
    t = Tracks(native, [IDENTITY])
    graph, root = 0x131000, 0x138000
    u, put = native.u, t.put
    clips = [0x13c010 + i*0x210 for i in range(len(specs))]
    blends = [root + i*0x410 for i in range(len(groups))]
    nodes = {**{i: p for i, p in enumerate(clips)}, **{-1-i: p for i, p in enumerate(blends)}}
    ids = {p: i for i, p in nodes.items()}
    t.graph([root])
    put(STUB + 32, "Q", HEAP)
    put(STUB + 48, "B", 0)
    put(CHARACTER + 0x80, "Q", QUEUE)
    put(QUEUE, "QI", QUEUE + 64, 128)
    cues = [(0, 5), (.08, 10), (.37, 15)]
    graph_nodes(native, graph, [root], clips, [0]*len(clips), loop, specs, cues, True)
    world = []
    assert len(groups) == len(flags) <= 3
    kinds = selectors or [None]*len(groups)
    for i, (node, children) in enumerate(zip(blends, groups)):
        n = len(children)
        if kinds[i] is not None:
            world.append([1]*n)
            selector_node(native, node, [nodes[child] for child in children])
            continue
        world.append([.7, 1, .25] if n == 3 else ([.7, .6] if not i else [1, .3]))
        blender_node(native, node, [nodes[child] for child in children], flags[i], world[i])
    fields = [[0x4c if k is None else 0x58] for k in kinds]
    fields += [[0x60, 0x64] if i % 2 else [0x64, 0x60] for i in range(len(clips))]
    words, count = bind_reals(put, graph, [*blends, *clips], fields)
    for i, kind in enumerate(kinds):
        if kind is not None:
            selector_binding(put, 0x139000, i, kind)

    def control(values):
        parameters, rates, starts = values
        inputs = list(parameters)
        for i, (rate, start) in enumerate(zip(rates, starts)):
            inputs.extend((start, rate) if i % 2 else (rate, start))
        fmt = "".join("f" if k in (None, 4) else "i" for k in kinds)
        put(words, fmt + f"{count-len(kinds)}f", *inputs)

    calls = {0xb1ecb0: "Copy", 0xb018b0: "Activate", 0xae7b20: "Activate",
             0xb034e0: "Activate", 0xb03500: "Select", 0xad20e0: "Deactivate",
             0xb01990: "Update", 0xae8210: "Update", 0xae90a0: "Seek",
             0xb01b00: "Deactivate", 0xae85b0: "Deactivate", 0xacfc70: "Event"}
    log, events = [], []

    def observe(u, address, size, data):
        op = calls[address-native.base]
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
                active.append([index, freq, sync, local, elapsed, start, rate])
        put(CONTEXT + 8, "Q", graph)
        entries = t.visit(root, .025, 0x134000)
        put(CONTEXT + 8, "Q", 0)
        playing = [struct.unpack("<ffff", u.mem_read(OUTPUT + 0x108 + i*32, 16)) for i in range(entries)]
        row = dict(active=active, log=log.copy(), events=events.copy(), playing=playing)
        log.clear()
        events.clear()
        return row

    hooks = [u.hook_add(UC_HOOK_CODE, observe, begin=native.base+a, end=native.base+a) for a in calls]
    try:
        control(initial)
        put(CONTEXT + 8, "Q", graph)
        native.call(0xadba30, root, CONTEXT)
        native.call(0xb018b0 if kinds[0] is None else 0xb034e0, root, CONTEXT)
        native.call(0xb29f40, graph, CONTEXT)
        put(CONTEXT + 8, "Q", 0)
        rows = [snapshot()]
        for values, dt in frames:
            control(values)
            native.call(0xadae70, rdx=CONTEXT, r8=CHARACTER, xmm0=dt, limit=200000)
            rows.append(snapshot())
    finally:
        for hook in hooks:
            u.hook_del(hook)
    return dict(specs=specs, groups=groups, flags=flags, initial=initial, frames=frames,
                world=world, cues=cues, rows=rows, selectors=selectors, loop=loop)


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
