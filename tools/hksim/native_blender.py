"""AE 58510 with a live hkbBlenderGenerator root and direct clip children."""
import itertools
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_machine import graph_nodes, HEAP, STUB, QUEUE
from native_tracks import Tracks, IDENTITY, CONTEXT, CHARACTER, OUTPUT, transform


def bind_reals(put, graph, nodes, fields, arena=0x139000):
    """Resolved graph-local REAL input bindings in variable index order."""
    variables, words, infos = arena, arena+256, arena+512
    count = sum(map(len, fields))
    assert len(nodes) == len(fields) and count <= 32
    put(graph + 0xd8, "Q", variables)
    put(variables + 16, "QII", words, count, count)
    put(graph + 0x620, "QII", infos, count, count)
    index = 0
    for i, (node, offsets) in enumerate(zip(nodes, fields)):
        bindings = arena + 1024 + i*256
        put(node + 16, "Q", bindings)
        put(bindings + 16, "QIIi", bindings + 64, len(offsets), len(offsets), -1)
        for j, offset in enumerate(offsets):
            put(infos + 6*index + 4, "B", 4)
            # 60017 uses offset + 1; -1 bit index, variable, TYPE_REAL, input.
            put(bindings + 64 + 40*j + 16, "iiiibBBB", offset+1, 0, 0, index, -1, 0, 11, 4)
            index += 1
    return words, count


def real_inputs(put, graph, root, descriptors, parametric, rate_clips):
    """Root members, then cached child bindables."""
    fields = [[0x48, 0x4c] if parametric else [0x48]]
    fields += [[0x44] if parametric else [0x40, 0x44] for _ in descriptors]
    fields += [[0x64] for _ in rate_clips]
    cache = 0x139300
    put(root + 0x18, "QII", cache, len(descriptors), len(descriptors))
    for i, node in enumerate(descriptors):
        put(cache + i*16, "Q", node)
    return bind_reals(put, graph, [root, *descriptors, *rate_clips], fields)


def overlay_assets(put, overlays, storage=0x13a000):
    """Five interleaved frames per binding, at most four bones per clip."""
    assets = []
    assert len(overlays) <= 4
    put(CHARACTER+0x22, "h", -1)
    put(CHARACTER+0x140, "Q", 0x135700)
    put(0x1357a8, "f", 1)
    for i, (additive, mapping) in enumerate(overlays):
        binding, anim, data = 0x13e100+i*128, 0x13e500+i*128, storage+i*1024
        keys = [transform(.7*i+.035*j, .13*j+.22*i, (j+i)%3, -1 if j%5 == 0 else 1)
                for j in range(5*len(mapping))]
        put(binding+32, "QII", binding+80, len(mapping), len(mapping))
        put(binding+64, "B", additive)
        put(binding+80, f"{len(mapping)}h", *mapping)
        put(anim+24, "I", len(mapping))
        put(anim+56, "QII", data, len(keys), len(keys))
        for j, key in enumerate(keys):
            put(data+48*j, "12f", *key)
        assets.append(dict(additive=additive, mapping=mapping, keys=keys))
    return assets


def blend_steps(native, specs, starts, flags, master, initial, frames, loop=True, threshold=0, bound=False,
                overlays=None, mask=None):
    t = Tracks(native, [IDENTITY]*(4 if overlays else 1))
    graph, root, children, states = 0x131000, 0x138000, 0x138200, 0x138300
    u, put = native.u, t.put
    clips = [0x13c010 + i*0x210 for i in range(len(specs))]
    t.graph([root])
    put(STUB + 32, "Q", HEAP)
    put(STUB + 48, "B", 0)
    put(CHARACTER + 0x80, "Q", QUEUE)
    put(QUEUE, "QI", QUEUE + 64, 128)
    cues = [(0, 5), (.08, 10), (.37, 15)]
    graph_nodes(native, graph, [root], clips, starts, loop, specs, cues, True)
    put(root, "Q", native.base + 0x19de110)
    put(root + 0x48, "f", threshold)
    put(root + 0x50, "ffhH", -1, 1, master, flags)
    n = len(clips)
    put(root + 0x60, "QIIQIIQII", children, n, n, states, 0, n, states + 32, 0, n)
    descriptors = [0x138400 + i*128 for i in range(n)]
    world = [1, .7, 0, .35][:n]
    for i, node in enumerate(clips):
        put(children + 8*i, "Q", descriptors[i])
        put(descriptors[i] + 0x30, "Q8xff", node, 0, world[i])
    assets = overlay_assets(put, overlays) if overlays else []
    if bound:
        rates = len(initial) == 5
        words, count = real_inputs(put, graph, root, descriptors, flags & 16, clips if rates else [])

    def control(values):
        parameter, keys = values[:2]
        assert len(keys) == n
        if bound:
            limit, world_weights = values[2:4]
            inputs = [limit]
            if flags & 16:
                inputs += [parameter, *world_weights]
                for desc, key in zip(descriptors, keys):
                    put(desc + 0x40, "f", key)
            else:
                for pair in zip(keys, world_weights):
                    inputs.extend(pair)
            if rates:
                inputs.extend(values[4])
            put(words, f"{count}f", *inputs)
            return
        put(root + 0x4c, "f", parameter)
        for desc, key in zip(descriptors, keys):
            put(desc + 0x40, "f", key)

    entered, exited, updates, dispatched, seeks = [], [], [], [], []
    order = []

    def observe(u, address, size, data):
        if address == native.base + 0xb1ecb0:
            index, source = struct.unpack("<ixB", u.mem_read(u.reg_read(x.UC_X86_REG_RDX) + 28, 6))
            order.append(("CopyProperty" if source else "Copy", index))
            return
        if address == native.base + 0xb018b0:
            order.append(("Activate", -1))
            return
        if address == native.base + 0xb01990:
            order.append(("Blend", -1))
            return
        if address == native.base + 0xacfc70:
            dispatched.append(struct.unpack("<i", u.mem_read(u.reg_read(x.UC_X86_REG_R8), 4))[0])
            return
        index = clips.index(u.reg_read(x.UC_X86_REG_RCX))
        if address == native.base + 0xae7b20:
            entered.append(index)
            order.append(("Activate", index))
        elif address == native.base + 0xae85b0:
            exited.append(index)
            order.append(("Deactivate", index))
        else:
            reg = x.UC_X86_REG_XMM1 if address == native.base + 0xae90a0 else x.UC_X86_REG_XMM2
            dt, = struct.unpack("<f", struct.pack("<I", u.reg_read(reg) & 0xffffffff))
            (updates if address == native.base + 0xae8210 else seeks).append((index, dt))
            order.append(("Update" if address == native.base + 0xae8210 else "Seek", index))

    def snapshot():
        if mask:
            assert struct.unpack("<Q", u.mem_read(descriptors[1]+56, 8))[0] == pointer
        array, = struct.unpack("<Q", u.mem_read(graph + 0x98, 8))
        records, count = struct.unpack("<QI", u.mem_read(array, 12))
        clocks = []
        for i in range(count):
            record = records + 144*i
            node, = struct.unpack("<Q", u.mem_read(record + 0x58, 8))
            if node in clips:
                local, elapsed = struct.unpack("<ff", u.mem_read(node + 0xf0, 8))
                clocks.append((clips.index(node), local, elapsed))
            else:
                assert node == root and i == count - 1
                parent = struct.unpack("<ff", u.mem_read(record + 0x40, 8))
        weights = [native.call(0xb236f0, root, i) for i in range(n)]
        # 65237, current published state, before supplying the next control input.
        put(CONTEXT + 8, "Q", graph)
        count = t.visit(root, .025, 0x134000)
        put(CONTEXT + 8, "Q", 0)
        playing = [struct.unpack("<ffff", u.mem_read(OUTPUT + 0x108 + i*32, 16)) for i in range(count)]
        row = dict(clocks=clocks, parent=parent, weights=weights, updates=updates.copy(),
                   entered=entered.copy(), exited=exited.copy(), events=dispatched.copy(), seeks=seeks.copy(),
                   playing=playing)
        if isinstance(loop, list):
            size, cyclic = u.mem_read(record+0x4c, 2)
            row["cyclic"] = bool(cyclic)
            row["points"] = [struct.unpack("<if", u.mem_read(record+j*8, 8)) for j in range(size)]
        if overlays:
            inputs = 0x13bf00
            u.mem_write(0x13b000, bytes(0x1000))
            for j, (index, _, _) in enumerate(clocks):
                output = 0x13b000 + 0x300*j
                t.output(output)
                put(inputs+8*j, "Q", output)
                native.offset(0)
                native.call(0xae87d0, clips[index], CONTEXT, 0, output)
            u.mem_write(OUTPUT, bytes(0x300))
            t.output(OUTPUT)
            native.call(0xb01df0, root, CONTEXT, inputs, OUTPUT)
            row["pose"] = t.result()
        if bound:
            row["order"] = order.copy()
            row["members"] = [*struct.unpack("<ff", u.mem_read(root+0x48, 8))]
            for desc in descriptors:
                row["members"].extend(struct.unpack("<ff", u.mem_read(desc+0x40, 8)))
            if rates:
                row["rates"] = [struct.unpack("<f", u.mem_read(node+0x64, 4))[0] for node in clips]
        for log in (entered, exited, updates, dispatched, seeks, order):
            log.clear()
        return row

    hooks = [u.hook_add(UC_HOOK_CODE, observe, begin=native.base+a, end=native.base+a)
             for a in (0xacfc70, 0xae7b20, 0xae85b0, 0xae8210, 0xae90a0, 0xb1ecb0, 0xb018b0, 0xb01990)]
    saved = {}
    try:
        if mask:
            from native_saved_blender import bind_mask
            saved = {native.base+p: bytes(u.mem_read(native.base+p, 8)) for p in (0x3270910, 0x3260f70)}
            pointer = bind_mask(native, graph, root, 0, 3, 1, mask["weights"], insert=(descriptors[1], mask["position"]))
        control(initial)
        put(CONTEXT + 8, "Q", graph)
        if bound:
            native.call(0xadba30, root, CONTEXT)
        native.call(0xb018b0, root, CONTEXT)
        native.call(0xb29f40, graph, CONTEXT)
        put(CONTEXT + 8, "Q", 0)
        rows = [snapshot()]
        for values, dt in frames:
            control(values)
            if mask:
                put(descriptors[1]+56, "Q", 0)  # require a fresh pointer copy, even while inactive
            native.call(0xadae70, rdx=CONTEXT, r8=CHARACTER, xmm0=dt, limit=150000)
            rows.append(snapshot())
    finally:
        for address, value in saved.items():
            u.mem_write(address, value)
        for hook in hooks:
            u.hook_del(hook)
    return dict(specs=specs, starts=starts, flags=flags, master=master, initial=initial, frames=frames,
                loop=loop, world=world, threshold=threshold, cues=cues, rows=rows, bound=bound, assets=assets)


def mask_vectors(native):
    for position, additive, flags in itertools.product(range(3), (False, True), (0, 1, 4, 8)):
        mask = dict(position=position, weights=[0, .25, 1, .625])
        controls = [(0, [1, weight], 0, [1, world]) for weight, world in
                    ((0,0), (.375,0), (1,.5), (.75,0), (0,0), (0,1), (1,0), (.25,1))]
        case = blend_steps(native, [(1,1,[]), (1.25,.75,[])], [.125,.25], flags, -1,
                           controls[0], [(v,.125) for v in controls*2], bound=True,
                           overlays=[(False,[2,0,3,1]), (additive,[1,3,2])], mask=mask)
        yield dict(case, mask=mask)


def overlay_vectors(native):
    base = (False, [2, 0, 3, 1])
    partial = (False, [3, 1])
    delta = (True, [2, 1])
    for layout, (flags, master), limit, bound in itertools.product(
            ((base, delta, partial), (partial, delta, base), (base, delta, (True, [0, 1, 3]))),
            ((0,-1), (1,-1), (4,-1), (8,-1), (9,-1), (1,1), (1,0)), (0, .63), (False, True)):
        controls = [(0, w, limit, [1, .7, 0]) for w in
                    ([1, 0, 0], [.35, .45, .2], [1, .7, 0], [.3, 0, 0],
                     [.1, 1, 1], [.8, 0, .7], [.01, 1, 1], [1, 0, 0])]
        specs = [(1, 1, []), (1.25, .6, []), (1.5, 1.2, [])]
        yield blend_steps(native, specs, [.1, .3, .2], flags, master, controls[0],
                          [(v, .125) for v in controls*2], threshold=limit, bound=bound, overlays=layout)
        if flags & 1:
            marked = [(length, rate, [(0, .05*(i+1)), (1, .65+.13*i)] if i != 1 or bound else [])
                      for i, (length, rate, _) in enumerate(specs)]
            yield blend_steps(native, marked, [.1, .3, .2], flags, master, controls[0],
                              [(v, .125) for v in controls*2], threshold=limit, bound=bound, overlays=layout)


def vectors(native):
    shapes = [
        [(1, 1, []), (2, 1, []), (1.2, 1, [])],
        [(1, .6, [(0, .1)]), (1.375, 1.73, [(0, .2)]), (1.2, .75, [(0, .6)])],
        [(1, 1, [(0, .15), (1, .75)]), (2, 1, [(1, .25), (0, 1.5)]),
         (1.2, .7, [(0, .1), (1, .6)])],
        [(1.2, .75, [(0, .1), (2, .2), (1, .8)]), (1.5, 1.2, [(0, .1), (1, .9)]),
         (1, 1, [(1, .2)])],
    ]
    for specs, dt, (flags, master), offset in itertools.product(shapes, (1/30, .1, .125),
            ((0, -1), (4, -1), (8, -1), (16, -1), (20, 1), (24, -1), (48, -1),
             (1, -1), (5, -1), (9, -1), (17, -1), (17, 1), (25, -1), (49, -1)), (0, 1)):
        if flags & 16:
            keys = [.75, -.8, .15] if offset else [-.9, -.1, .7]
            controls = [(p, keys) for p in (keys[0], keys[0], -.3, -.3, keys[1], keys[2], .56,
                                            .82, 1, -.95, .15, .12, keys[0], 0, -.62, -.8)]
        else:
            controls = [(0, w) for w in ([1, 0, 0], [.35, .45, .2], [0, .7, .3], [0, 1, 0],
                [0, 0, 1], [.8, 0, .7], [.01, 1, 1], [1, 0, 0], [1, 0, 0], [.3, .2, 0])]
        starts = [.2, .1, .3] if offset else [0]*3
        yield blend_steps(native, specs, starts, flags, master, controls[0], [(v, dt) for v in controls*2])
    for flags in (0, 4, 8, 16, 24):
        controls = [(p, [-.8, .1, .75] if flags & 16 else w) for p, w in
                    ((-.8, [1, 0, 0]), (.6, [0, .2, 1]), (.75, [0, 0, 1]), (-1, [1, 0, 0]))]
        yield blend_steps(native, shapes[0], [0]*3, flags, -1, controls[0],
                          [(v, .125) for v in controls for _ in range(18)], loop=False)
    for specs, dt, flags in itertools.product(shapes, (1/30, .1), (0, 1, 5, 9)):
        controls = [(0, w) for w in ([.2, .5, 0, 0], [.05, .2, .12, .17], [.6, .3, 0, 0],
                                      [0, 1, 0, 0], [.1, 0, .3, .2], [0, 0, 0, .7])]
        yield blend_steps(native, specs + [specs[0]], [0]*4, flags, -1, controls[0],
                          [(v, dt) for v in controls*3], threshold=.75)
    for specs, flags, master in itertools.product(shapes, (16, 17, 25), (-1, 0)):
        controls = [(p, [0, 1]) for p in (0, .33, .85, 1, 1, .2, 0, 1, 0)]
        yield blend_steps(native, specs[:2], [0, 0], flags, master, controls[0],
                          [(v, 1/60) for v in controls*2])
    for specs, flags, dt in itertools.product(shapes, (0, 1, 5, 9, 16, 17, 25, 49), (1/30, .125)):
        controls = [(p, [.75, -.8, .15] if flags & 16 else weights, limit, world)
                    for p, weights, limit, world in (
                        (.15, [1, 0, 0], 0, [0, 1, .2]),
                        (.33, [.2, .4, 0], .85, [1, .3, 0]),
                        (-.8, [0, 1, 0], .25, [.4, .5, .6]),
                        (.75, [0, 0, 1], 0, [1, 1, 1]),
                        (-.3, [.22, .45, .05], 1, [1, 0, .7]),
                        (.9, [.6, 0, .4], .5, [0, .1, 1]))]
        yield blend_steps(native, specs, [.1, .2, .3], flags, -1, controls[0],
                          [(v, dt) for v in controls*3], bound=True)
        speeds = [(.7, 1, 1.2), (1.3, .6, .9), (.5, .8, 1.1),
                  (1, 1.4, 1.5), (.7, .7, .7), (1.25, 1.25, 1.25)]
        changing = [(*v, speed) for v, speed in zip(controls, speeds)]
        yield blend_steps(native, specs, [.1, .2, .3], flags, -1, changing[0],
                          [(v, dt) for v in changing*3], bound=True)
