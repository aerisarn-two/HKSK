"""AE 59309: control tracks from real modifier lists over a fresh 58472 output."""
import struct
from native_machine import STUB
from native_tracks import Tracks, NODE, CONTEXT, OUTPUT, INPUTS, CHILDREN, IDENTITY, CHARACTER, REFERENCE, STATES


TABLES = {"key": 0x19e1648, "rigid": 0x19e1948, "powered": 0x19e17e8}


def sample(native, count, modifiers, offset=0, activate=False, raw=False, stacked=False):
    assert 0 <= count <= 48 and 1 <= len(modifiers) <= 5
    t = Tracks(native, [IDENTITY])
    put = t.put
    def read(address, fmt):
        return struct.unpack("<"+fmt, t.u.mem_read(address, struct.calcsize("<"+fmt)))

    nodes = [0x138010+0x410*i for i in range(len(modifiers)+1)]
    t.graph(nodes)
    put(STUB+32, "Q", native.machine_scratch)
    put(native.stack+40, "3Q", 0, 21, 0)
    native.call(0xad8310, OUTPUT, 3, count, 0)
    base, = read(OUTPUT, "Q")
    put(NODE+72, "Q", nodes[0])
    put(nodes[0], "Q", native.base+0x19e0e00)
    put(nodes[0]+66, "B5xB", 2, 1)
    put(nodes[0]+80, "QII", CHILDREN, len(modifiers), len(modifiers))
    for i, (node, spec) in enumerate(zip(nodes[1:], modifiers)):
        kind, indices = spec["kind"], spec["indices"]
        put(CHILDREN+8*i, "Q", node)
        put(node, "Q", native.base+TABLES[kind])
        put(node+66, "B5xB", 2, spec["enable"])
        if "targets" in spec:
            targets = spec["targets"]
            assert kind == "key" and len(targets) <= 48
            data = 0x13a000 + i*0x1000
            put(node+80, "QII", data, len(targets), len(targets))
            for j, (bone, valid, *pose) in enumerate(targets):
                put(data+48*j, "8fhB", *pose, bone, valid)
            if activate:
                native.call(0xb16150, node, CONTEXT)
                for j, (bone, valid, *pose) in enumerate(targets):
                    assert read(data+48*j, "8fhB") == (*pose, bone, 0)
        if indices is not None:
            assert len(indices) <= 64
            put(node+{"key": 96, "rigid": 144, "powered": 112}[kind], "Q", node+256)
            put(node+304, "QII", node+320, len(indices), len(indices))
            put(node+320, f"{len(indices)}h", *indices)
        if kind == "rigid":
            put(node+80, "13f", *spec["values"])
        if kind == "powered":
            put(node+80, "5f", *spec["values"])
            put(node+120, "3hb", *spec["mode"])
            weights = spec["weights"]
            if weights is not None:
                assert len(weights) <= count
                put(node+128, "Q", node+512)
                put(node+560, "QII", node+576, len(weights), len(weights))
                put(node+576, f"{len(weights)}f", *weights)
    if stacked:
        # B03DE6 copies all child tracks when the scheduler chooses a
        # separate output. Preserve every intermediate header and palette.
        rows = []
        for i, node in enumerate(nodes[1:]):
            dest = OUTPUT+16*(i+1)
            put(native.stack+40, "3Q", 0, 21, 0)
            native.call(0xad8310, dest, 3, count, 0)
            put(NODE+72, "Q", node)
            put(INPUTS, "Q", dest-16)
            native.offset(0)
            native.call(0xb03d40, NODE, CONTEXT, INPUTS, dest, limit=200000)
            tracks, fractions = decode(read, read(dest, "Q")[0], count)
            rows.append(dict(tracks=tracks, fractions=fractions))
        return dict(count=count, modifiers=modifiers, wrappers=rows)
    put(INPUTS, "Q", OUTPUT)
    native.offset(offset)
    native.call(0xb03d40, NODE, CONTEXT, INPUTS, OUTPUT, limit=200000)
    if raw:
        # Supply the same dense pose on both sides. A switch from powered
        # to rigid can replace the source pose with the character reference.
        for i in range(3):
            start, = read(base+16*(i+1)+4, "h")
            put(base+16*(i+1)+8, "f", 1)
            for j in range(3 if i == 2 else 1):
                put(base+start+48*j, "12f", *IDENTITY)
        put(base+start+144, "I", 15)
        return bytes(t.u.mem_read(base, read(base, "I")[0]))
    return dict(count=count, modifiers=modifiers, offset=offset, activate=activate,
                tracks=decode(read, base, count)[0])


def decode(read, base, count):
    fractions = []

    def track(i):
        capacity, size, start, stride, fraction = read(base+16*(i+1), "4hf")
        fractions.append(fraction)
        if not fraction:
            return None
        p = base+start
        if i == 9:
            assert capacity == count and 0 <= size <= count
            indices = read(p+count*stride, f"{size}B")
            return [[bone, *read(p+j*stride, "11f")] for j, bone in enumerate(indices)]
        if i in (4, 6):
            assert capacity == count and 0 < size <= count
            indices = read(p+count*stride, f"{count}b")
            assert all(-1 <= j < size for j in indices)
            return [read(p+j*stride, "13f" if i == 4 else "5f") if j >= 0 else None for j in indices]
        return read(p, {5: "f", 7: "3hb", 8: f"{count}f"}[i])
    return [track(i) for i in range(4, 10)], fractions


def transition(native, count, source, dest, weight, capture=False, masks=None):
    t = Tracks(native, [[8, *IDENTITY[1:]]]*3)
    put = t.put
    def read(address, fmt):
        return struct.unpack("<"+fmt, t.u.mem_read(address, struct.calcsize("<"+fmt)))
    assert len(source) == len(dest) <= 8192
    if masks:
        def masked(data, bits):
            data = bytearray(data)
            start, = struct.unpack_from("<h", data, 0x34)
            struct.pack_into("<I", data, start+144, bits)
            return bytes(data)
        source, dest = masked(source, masks[0]), masked(dest, masks[1])
        # Distinguish the skeleton reference, scene memory and both clips.
        put(CHARACTER+0x178, "QII", 0x13e000, 3, 3)
        for i in range(3):
            put(0x13e000+48*i, "12f", -1-i, *IDENTITY[1:])
    for i, data in enumerate((dest, source)):
        address = OUTPUT+0x100+0x2100*i
        put(INPUTS+8*i, "Q", address)
        put(address, "Q", address+16)
        t.u.mem_write(address+16, data)
    put(STUB+32, "Q", native.machine_scratch)
    put(native.stack+40, "3Q", 0, 21, 0)
    native.call(0xad8310, OUTPUT, 3, count, 0)
    base, = read(OUTPUT, "Q")
    put(NODE+0x5b, "B", 1)  # linear: test the exact input weight
    put(NODE+0x60, "QQ", CHILDREN, CHILDREN+16)
    put(NODE+0x80, "ff", 1-weight, weight)
    native.offset(0)
    native.call(0xb1b9c0, NODE, CONTEXT, INPUTS, OUTPUT, limit=200000)
    tracks, fractions = decode(read, base, count)
    replaced = bool(read(NODE+0x89, "B")[0])
    start, = read(base+0x34, "h")
    old, = read(INPUTS+8, "Q")
    previous, = read(old, "Q")
    if replaced:
        assert read(previous+start, "f") == (8,)
        assert read(previous+0x78, "f") == (0,)
    if capture:
        # A first replacement reads the live character pose. 59969
        # saves the *next update's* value for subsequent generations.
        assert replaced and weight == .25
        rows = []
        def publish(expected):
            if not masks:
                assert read(base+start, "f") == (expected,)
                return
            # B29D02 copies exactly 48*n bytes; the original validity survives.
            assert read(previous+start+144, "I") == (masks[0],)
            assert read(base+start+144, "I")[0] & 7 == (masks[0] | masks[1]) & 7
            put(0x13d000+72, "QQ", CONTEXT, OUTPUT)
            native.call(0xacdd80, 0, 0x13d000)
            rows.append([read(base+start+48*i, "12f") for i in range(3)])
        publish(6)
        t.graph([NODE])
        put(CHARACTER+0x170, "I", 3)
        put(NODE+0x70, "QII", 0x13f000, 0, 3)
        for value, expected in ((12, 6), (16, 3)):
            put(REFERENCE, "f", value)
            native.call(0xb1b7c0, NODE, CONTEXT, xmm2=.25)
            assert read(NODE+0x78, "I") == (3,) and read(0x13f000, "f") == (12,)
            t.u.mem_write(previous, source)
            native.offset(0)
            native.call(0xb1b9c0, NODE, CONTEXT, INPUTS, OUTPUT, limit=200000)
            assert read(previous+start, "f") == (12,)
            publish(expected)
        return rows
    return bytes(t.u.mem_read(base, len(source))), dict(weight=weight, tracks=tracks, fractions=fractions,
                                                       replaced=replaced)


def blender(native, count, children, threshold=0, hints=None, subtract=False):
    """AE 59528 with full 58472 child outputs, including tracks beyond the pose."""
    t = Tracks(native, [IDENTITY]*3)
    put = t.put
    def read(address, fmt):
        return struct.unpack("<"+fmt, t.u.mem_read(address, struct.calcsize("<"+fmt)))
    size = len(children)
    assert 1 <= size <= 4
    put(NODE+0x48, "f", threshold)
    put(NODE+0x60, "QIIQII", CHILDREN, size, size, STATES, size, size)
    put(NODE+0x94, "I", size)
    put(NODE+0x9d, "B", subtract)
    for i, (blob, weight, world, mask) in enumerate(children):
        assert len(blob) <= 8192
        desc = 0x136200 + i*0x180
        put(CHILDREN+8*i, "Q", desc)
        put(STATES+2*i, "BB", 1, 0)
        put(desc+0x40, "ff", weight, world)
        if mask:
            put(desc+0x38, "Q", desc+0x50)
            put(desc+0x80, "QII", desc+0x90, len(mask), len(mask))
            put(desc+0x90, f"{len(mask)}f", *mask)
        address = OUTPUT+0x100+0x2100*i
        put(INPUTS+8*i, "Q", address)
        put(address, "Q", address+16)
        t.u.mem_write(address+16, blob)
        if hints:
            put(address+16+60, "B", hints[i])
    put(STUB+32, "Q", native.machine_scratch)
    put(native.stack+40, "3Q", 0, 21, 0)
    native.call(0xad8310, OUTPUT, 3, count, 0)
    native.offset(0)
    native.call(0xb01df0, NODE, CONTEXT, INPUTS, OUTPUT, limit=200000)
    base, = read(OUTPUT, "Q")
    tracks, fractions = decode(read, base, count)
    start, fraction = read(base+196, "h2xf")
    foot = [fraction, read(base+start, "12f")] if fraction else None
    return bytes(t.u.mem_read(base, read(base, "I")[0])), dict(tracks=tracks, fractions=fractions, foot=foot)


def commands(count, slot, live_targets=True):
    ids = [0, count-1] if count > 1 and not slot else [count//2]
    key = dict(kind="key", enable=True, indices=ids)
    if live_targets:
        key["targets"] = [[j, True, 5.75, -.75, slot, 3, 0, .25, 0, -.75] for j in ids]
    return [
        dict(kind="rigid", enable=True, indices=ids, values=[(i+1)*.17+slot for i in range(13)]),
        dict(kind="powered", enable=True, indices=ids, values=[slot*200, .3, 1, 2, .4+slot],
             mode=[slot, 1, 2, 4-2*slot], weights=[]), key]


def control_input(native, count, group, i, zero_lanes=False):
    data = bytearray(sample(native, count, group, raw=True))
    gains = None
    if i % 3:
        # Inject the already published track (including partial fractions).
        start, = struct.unpack_from("<h", data, 196)
        gains = [.37 if i % 2 else 1, [(i+1)*.192+j*.033 for j in range(12)]]
        if zero_lanes:
            gains[1][i%3::3] = [0]*4
        struct.pack_into("<f", data, 200, gains[0])
        struct.pack_into("<12f", data, start, *gains[1])
    return bytes(data), dict(modifiers=group, foot=gains)


def sparse_blenders(native):
    """A single live keyframe target track alongside masked or unassigned siblings."""
    import itertools
    for count, slot in itertools.product((1, 5, 19), (0, 1)):
        live = control_input(native, count, commands(count, slot), 1)
        other = control_input(native, count, commands(count, 1-slot, live_targets=False), 2)
        for index, value, threshold in itertools.product(range(3), (0, .0001, .2, .75, 1), (0, 1)):
            inputs = [other, other]
            inputs.insert(index, live)
            weights = [.31, .75]
            weights.insert(index, value)
            data, result = blender(native, count, [(blob, w, float(j != index), [0]*3 if j == index else None)
                                    for j, ((blob, _), w) in enumerate(zip(inputs, weights))], threshold)
            rows = [dict(extra=[s for _, s in inputs[1:]], weights=weights, threshold=threshold, **result)]
            for weight in (.7, .125):
                data, result = blender(native, count, [(data, weight, 0, None), (other[0], .25, 1, None)])
                rows.append(dict(extra=[other[1]], weights=[weight, .25], threshold=0, **result))
            yield dict(count=count, first=inputs[0][1], blends=rows)


def blenders(native):
    """Full and partial control tracks through four nested blenders."""
    import itertools
    for count in (1, 5, 19):
        # B16150 clears live targets on activation. Saved graphs provide
        # masks but no binding that can repopulate these rows.
        a, b = (commands(count, slot, live_targets=False) for slot in (0, 1))
        groups = [[], a[:1], b[1:2], a, b, b[1:], [b[0]], [a[1] | dict(weights=[.5]*count)],
                  [a[0], b[0]], [a[1], b[1]], [b[1] | dict(mode=[0, 0, 0, 3])]]
        bank, specs = [], []
        for i, group in enumerate(groups):
            data, spec = control_input(native, count, group or [a[0] | dict(enable=False)], i)
            bank.append(data)
            specs.append(spec)
        for i, j in itertools.product(range(len(groups)), repeat=2):
            rows = []
            data = bank[i]
            weights = ([1, 0], [0, 1], [.2, .53], [.75, .25], [.8, .7], [.0001, .3])[j % 6]
            for ids, ws, threshold in (([], [.37], i % 2), ([j], weights, 0),
                                       ([(j+1) % len(groups), i], [.53, .1, .2], 1),
                                       ([j, 3, 4], [.71, .105, .23, .49], 0)):
                children = [(blob, w, k*.25, [0, 0, 0] if not k and i % 2 else None)
                            for k, (blob, w) in enumerate(zip([data]+[bank[h] for h in ids], ws))]
                data, result = blender(native, count, children, threshold)
                rows.append(dict(extra=[specs[h] for h in ids], weights=ws, threshold=threshold, **result))
            yield dict(count=count, first=specs[i], blends=rows)
    yield from sparse_blenders(native)
    yield from additive_blenders(native)
    yield from difference_blenders(native)


def additive_blenders(native):
    """Track 2 hint selects a distinct pass for tracks 4–8 and 11 too."""
    import itertools
    for count in (1, 5, 19):
        a, b = (commands(count, i, live_targets=False) for i in range(2))
        bank = [control_input(native, count, group, i, zero_lanes=True) for i, group in enumerate(
            ([a[0] | dict(enable=False)], a, b, a[:1], b[1:], [a[1]], b[:1]))]
        for i, j, reverse in itertools.product(range(len(bank)), range(len(bank)), (False, True)):
            children = [bank[i], bank[j]]
            hints = [False, True]
            if reverse:
                children.reverse()
                hints.reverse()
            ws = ([.17, .41], [.5, 0], [1, 1], [.2, 1e-8], [.7, .125], [.3, .6])[i % 6]
            rows = []
            data, first = children[0]
            for others, weights, additive in ((children[1:], ws, hints),
                    ([bank[i], bank[j]], [.23, .46, .8], [False, True, True]),
                    ([bank[j], bank[i]], [.5, .325, .05], [False, True, False]),
                    ([bank[i], bank[j]], [.7, .125, .55], [True, True, True]),
                    ([bank[j]], [.375, .25], [False, False])):
                inputs = [(blob, w, 0, [0]*3) for (blob, _), w in zip([(data, None), *others], weights)]
                data, result = blender(native, count, inputs, i % 2, additive)
                rows.append(dict(extra=[spec for _, spec in others], weights=weights, hints=additive,
                                 threshold=i % 2, **result))
            yield dict(count=count, first=first, blends=rows)


def difference_blenders(native):
    """Keep signed fractions on the difference, then feed it to a normal parent."""
    import itertools
    for count in (1, 5, 19):
        a, b = (commands(count, i, live_targets=False) for i in range(2))
        bank = [control_input(native, count, group, i, zero_lanes=True) for i, group in enumerate(
            ([a[0] | dict(enable=False)], a, b, a[:1], b[1:], [a[1]], b[:1]))]
        for i, j, overlay in itertools.product(range(len(bank)), range(len(bank)), (False, True)):
            data, first = bank[i]
            weight = (0, .125, .6, 1)[(i+j) % 4]
            rows = []
            mid = [bank[(i+j+1) % len(bank)]] if overlay else []
            for others, weights, hints, subtract in (
                    (mid+[bank[j]], [.375]+[.7]*len(mid)+[weight], [False]+[True]*len(mid)+[False], True),
                    ([bank[j]], [.53, .25], [True, False], False)):
                children = [(blob, w, 0, None) for (blob, _), w in zip([(data, None), *others], weights)]
                data, result = blender(native, count, children, i % 2, hints, subtract)
                assert bool(data[60] & 1) == subtract
                rows.append(dict(extra=[spec for _, spec in others], weights=weights, hints=hints,
                                 threshold=i % 2, subtract=subtract, **result))
            yield dict(count=count, first=first, blends=rows)


def transitions(native):
    from itertools import product
    for count in (1, 5, 19):
        a, b = commands(count, 0), commands(count, 1)
        for group in (a, [*b, a[1], a[0]], [a[2], b[2]], [a[1], b[0], b[1] | dict(mode=[0, 0, 0, 3])]):
            yield sample(native, count, group, activate=True, stacked=True)
        groups = [[], a[:1], a[1:2], a, b, b[1:], [b[0]], [a[1] | dict(weights=[.5]*count)],
                  [a[0], b[0]], [a[2], b[2]], [b[1] | dict(mode=[0, 0, 0, 3])]]
        raw = [sample(native, count, g or [a[0] | dict(enable=False)], raw=True) for g in groups]
        transition(native, count, raw[2], raw[1], .25, capture=True)
        for masks in product((1, 2, 3, 4, 5, 6, 15), repeat=2):
            rows = transition(native, count, raw[2], raw[1], .25, capture=True, masks=masks)
            yield dict(count=count, modifiers=[a[1], a[0]], masks=masks, published=rows)
        for i, j in product(range(len(groups)), repeat=2):
            layers = []
            data = raw[i]
            for dest, weight in ((j, (0, .1, .25, .5, .99, 1)[(i+j)%6]),
                                 ((j+1)%len(groups), .333), (i, .0001)):
                data, result = transition(native, count, data, raw[dest], weight)
                layers.append(dict(modifiers=groups[dest], **result))
            yield dict(count=count, modifiers=groups[i], layers=layers)


def unpack(data):
    from reference_audit import inspect
    base, objects, links = inspect(data)
    for k, tag in objects.items():
        kind = {"hkbKeyframeBonesModifier": "key", "hkbRigidBodyRagdollControlsModifier": "rigid",
                "hkbPoweredRagdollControlsModifier": "powered"}.get(tag)
        if not kind:
            continue
        def read(p, fmt):
            return struct.unpack_from("<"+fmt, data, base+p)
        def array(offset, fmt):
            if k+offset not in links:
                return None
            a = links[k+offset]
            assert a+16 not in links
            n, = read(a+56, "i")
            return read(links[a+48], f"{n}{fmt}") if n else []
        assert k+16 not in links
        spec = dict(kind=kind, enable=bool(data[base+k+72]),
                    indices=array({"key": 96, "rigid": 144, "powered": 112}[kind], "h"))
        if kind == "key":
            assert read(k+88, "i") == (0,)
        elif kind == "rigid":
            spec.update(values=read(k+80, "13f"))
        else:
            spec.update(values=read(k+80, "5f"), mode=read(k+120, "3hb"), weights=array(128, "f"))
        yield spec


def stock(archive):
    from reference_audit import inspect, members, payload
    with archive.open("rb") as stream:
        files = dict(members(stream))
        for path, entry in files.items():
            if not path.endswith(".hkx"):
                continue
            data = payload(stream, *entry)
            if b"RagdollControlsModifier" not in data and b"hkbKeyframeBonesModifier" not in data:
                continue
            folder = path.split("/behaviors")[0]
            counts = set()
            for name in files:
                if name.startswith(folder+"/") and name.endswith("/skeleton.hkx"):
                    raw = payload(stream, *files[name])
                    base, objects, links = inspect(raw)
                    for k, tag in objects.items():
                        if tag == "hkaRagdollInstance":
                            counts.add(struct.unpack_from("<i", raw, base+links[k+64]+48)[0])
            if folder.endswith("/_1stperson"):
                counts = {0}  # skeletonfirst.hkx has no ragdoll instance
            assert len(counts) == 1, (path, counts)
            for spec in unpack(data):
                yield next(iter(counts)), spec


def targets(native):
    for count in (1, 5, 19, 48):
        def key(ids, start=0):
            return dict(kind="key", indices=[0], enable=True, targets=[
                [bone, valid, start+j, -j, j*.25, 3, 0, .25, 0, -.75]
                for j, (bone, valid) in enumerate(ids)])
        a = key([(count-1, True), (0, False), (0, True), (count-1, True), (0, False), (0, True)])
        b = key([(0, True)], 10)
        c = key([(count//2, True)], 20)
        for group in ([a], [b, a], [b, c], [c, b, a], [a, b | dict(enable=False)],
                      [a, key([(0, False)])], [key([(i, True) for i in reversed(range(count))])]):
            for activate in (False, True):
                yield sample(native, count, group, activate=activate)
        for offset in (-.025, .025):
            yield sample(native, count, [a], offset)


def vectors(native, archive):
    yield from targets(native)
    for count in (0, 1, 7, 19, 48):
        key = dict(kind="key", enable=True, indices=[-1, 0, 0, 3, 5, count, 32767])
        rigid = dict(kind="rigid", enable=True, indices=[], values=[(i+1)/8 for i in range(13)])
        powered = dict(kind="powered", enable=True, indices=None, values=[12, .5, .25, 4, .75],
                       mode=[0, 1, 2, 2], weights=[])
        for offset in (0, .03):
            for order in ([key, rigid, powered], [powered, rigid, key, key | dict(indices=None)],
                          [key | dict(enable=False), powered | dict(mode=[1, 2, 3, 3])]):
                yield sample(native, count, order, offset)
        if count >= 7:
            for first, last in (([], [1, 3]), ([1, 3], [2, 3]), ([0, 5], []), ([], [])):
                yield sample(native, count, [rigid | dict(indices=first), powered | dict(indices=first),
                    rigid | dict(indices=last, values=[2]*13),
                    powered | dict(indices=last, values=[3]*5, mode=[1, 2, 3, 3])])
            for indices in ([0, 3, 6], [1, 2], []):
                yield sample(native, count, [rigid | dict(indices=indices), powered | dict(indices=indices)])
                yield sample(native, count, [powered | dict(indices=indices, weights=[.25, 0, 1, .5, .25])])
    if archive:
        cases = list(stock(archive))
        assert len(cases) == 239
        for count, spec in cases:
            yield sample(native, count, [spec])
