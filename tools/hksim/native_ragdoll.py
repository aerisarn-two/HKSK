"""AE 59309: control tracks from real modifier lists over a fresh 58472 output."""
import struct
from native_machine import STUB
from native_tracks import Tracks, NODE, CONTEXT, OUTPUT, INPUTS, CHILDREN, IDENTITY


TABLES = {"key": 0x19e1648, "rigid": 0x19e1948, "powered": 0x19e17e8}


def sample(native, count, modifiers, offset=0, activate=False):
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
    put(INPUTS, "Q", OUTPUT)
    native.offset(offset)
    native.call(0xb03d40, NODE, CONTEXT, INPUTS, OUTPUT, limit=200000)

    def track(i):
        capacity, size, start, stride, fraction = read(base+16*(i+1), "4hf")
        assert fraction in (0, 1)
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
    return dict(count=count, modifiers=modifiers, offset=offset, activate=activate,
                tracks=[track(i) for i in range(4, 10)])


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
