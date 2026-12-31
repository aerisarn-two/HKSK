"""AE 59252 activation with resolved animation annotations in the character slot."""
import itertools
import posixpath
import struct

from native_machine import STUB, graph_nodes
from native_tracks import CHARACTER, CONTEXT, IDENTITY, OUTPUT, Tracks


def array(raw, base, pointers, field, stride):
    count, = struct.unpack_from("<I", raw, base+field+8)
    return [pointers[field]+i*stride for i in range(count)]


def event_ids(behavior, start, objects, links):
    strings, = (i for i, t in objects.items() if t == "hkbBehaviorGraphStringData")
    return {behavior[start+links[e]:].split(b"\0", 1)[0]: j
            for j, e in enumerate(array(behavior, start, links, strings+16, 8))}


def annotations(raw, events):
    from reference_audit import inspect
    base, types, pointers = inspect(raw)
    anim, = (i for i, t in types.items() if t == "hkaSplineCompressedAnimation")
    result = []
    for track in array(raw, base, pointers, anim+40, 24):
        for entry in array(raw, base, pointers, track+8, 16):
            tag = raw[base+pointers[entry+8]:].split(b"\0", 1)[0]
            if tag in events:
                result.append((struct.unpack_from("<f", raw, base+entry)[0], events[tag]))
    return result


def install(put, index, annotations, *, single=False):
    # graph_nodes allocates six 64-byte binding slots. An annotation
    # record is 24 bytes, independently of the 32-byte clip triggers.
    slot = 0x13e100-384+64*index
    data = 0x13b000+256*index
    assert 0 <= index < 6 and len(annotations) <= (64 if single and index == 0 else 10)
    put(slot+24, "QII", data, len(annotations), len(annotations))
    for i, (time, event) in enumerate(annotations):
        put(data+24*i, "f4xi4xQ", time, event, 0)


def stock_timing(native, archive):
    """Actor controls with enforced duration, nonpositive speed or reflection.
    Replay saved scalar fields (before bindings), triggers, graph flags and slot annotations."""
    from reference_audit import inspect, members, payload
    with archive.open("rb") as source:
        files = dict(members(source))
        for path, entry in files.items():
            if not path.startswith("meshes/actors/") or "/behaviors" not in path or not path.endswith(".hkx"):
                continue
            data = payload(source, *entry)
            if b"hkbClipGenerator" not in data:
                continue
            base, objects, links = inspect(data)
            for i, t in objects.items():
                if t != "hkbClipGenerator":
                    continue
                head, tail, start, rate, enforced, fraction, _, mode, flags = struct.unpack_from("<6fhBB", data, base+i+88)
                if not enforced and rate > 0 and not flags & 4:
                    continue
                assert (flags & 4 or i+16 not in links) and mode in (0, 1, 2) and flags in (0, 4, 16)
                def text(field):
                    return data[base+links[i+field]:].split(b"\0", 1)[0].decode()
                name = text(56)
                asset = posixpath.normpath(path.split("/behaviors")[0]+"/"+text(72).lower().replace("\\", "/"))
                raw = payload(source, *files[asset])
                origin, animations, offsets = inspect(raw)
                anim, = (j for j, kind in animations.items() if kind == "hkaSplineCompressedAnimation")
                assert anim+32 not in offsets
                duration, = struct.unpack_from("<f", raw, origin+anim+20)
                ids = event_ids(data, base, objects, links)
                tags = annotations(raw, ids)
                gd, = (j for j, kind in objects.items() if kind == "hkbBehaviorGraphData")
                info = [struct.unpack_from("<I", data, base+j)[0] for j in array(data, base, links, gd+64, 4)]
                triggers = []
                if i+80 in links:
                    for trigger in array(data, base, links, links[i+80]+16, 32):
                        assert trigger+16 not in links
                        triggers.append(struct.unpack_from("<f4xi12x3B", data, base+trigger))
                # The character master graphs exceed the fixture's 4 KiB
                # event buffer. Keep the original indices through the last ID used.
                last = max((c[1] for c in triggers + tags), default=0)
                assert 0 <= last < len(info)
                info = info[:last+1]
                f = Tracks(native, [IDENTITY])
                graph, node, queue = 0x131000, 0x13c010, 0x13a000
                f.graph([node])
                f.put(CONTEXT+8, "Q", graph)
                f.put(CHARACTER+128, "Q", queue)
                f.put(STUB+32, "Q", native.machine_scratch)
                graph_nodes(native, graph, [node], [node], [start], mode, [(duration, rate, [])],
                            [c[:2] for c in triggers], False)
                assert len(info) <= 1024
                f.put(graph+0x640, "QII", 0x134000, len(info), len(info))
                f.put(0x134000, f"{len(info)}I", *info)
                install(f.put, 0, tags, single=True)
                f.put(node+88, "6f", head, tail, start, rate, enforced, fraction)
                f.put(node+115, "B", flags)
                for j, c in enumerate(triggers):
                    f.put(0x13e800+64+32*j+24, "3B", *c[2:])
                native.call(0xae7b20, node, CONTEXT)
                initial, = struct.unpack("<f", native.u.mem_read(node+240, 4))
                native.call(0xae8d00, node, CONTEXT, 0x132000)
                count = native.u.mem_read(0x13204c, 1)[0]
                markers = list(struct.iter_unpack("<if", native.u.mem_read(0x132000, count*8)))
                rows = []
                for k in range(180):
                    if mode == 2:
                        f.put(node+108, "f", (k % 31)/30)
                    f.put(queue, "QIIII", queue+64, 128, 0, 0, 0)
                    native.call(0xae8210, node, CONTEXT, xmm2=1/30)
                    clock = struct.unpack("<ff12xB", native.u.mem_read(node+240, 21))
                    size, = struct.unpack("<I", native.u.mem_read(queue+20, 4))
                    events = [struct.unpack("<i", native.u.mem_read(queue+64+j*24, 4))[0] for j in range(size)]
                    assert f.visit(node, 0, 0x133000) == 1
                    visitor = struct.unpack("<f8xfB", native.u.mem_read(OUTPUT+264, 17))
                    rows.append([*clock, events, *visitor])
                yield dict(name=name, path=path, duration=duration, head=head, tail=tail, start=start,
                           rate=rate, enforced=enforced, fraction=fraction, mode=mode, flags=flags,
                           triggers=triggers, initial=initial, rows=rows, annotations=tags, markers=markers,
                           info=info)


def vectors(native, enforced=0):
    u, put = native.u, native.movement.put
    graph, node, queue = 0x131000, 0x13c010, 0x13a000

    def read(address, fmt):
        return struct.unpack("<"+fmt, u.mem_read(address, struct.calcsize("<"+fmt)))

    for (head, tail, loop), flags, authored, start, rate in itertools.product(
            ((0, 0, False), (.125, .25, False), (.16666670143604279, 0, False), (0, 0, True),
             (.125, .25, True), (.16666670143604279, 0, True), (.5, .2, True), (.2, .4, True)),
            (0, 16), (False, True),
            (0, .125), (.5, 1, 1.5)):
        clips = [(.5, 50), (.125, 51), (.125, 52), (.25, 53), (-.125, 54), (.25, 55)] if authored else []
        annotations = [(0, 20), (.0625, 21), (.125, 22), (.25, 23), (.5, 24),
                       (.75, 25), (1, 26), (.5, 50), (.125, 27)]
        f = Tracks(native, [IDENTITY])
        f.graph([node])
        put(CONTEXT+8, "Q", graph)
        put(CHARACTER+128, "Q", queue)
        put(STUB+32, "Q", native.machine_scratch)
        graph_nodes(native, graph, [node], [node], [start], loop, [(1, rate, [])], clips, False)
        if not clips:
            put(node+80, "Q", 0)
        else:
            array, = read(node+80, "Q")
            triggers, = read(array+16, "Q")
            put(triggers+4*32+24, "B", 1)  # relative to the trimmed end
            put(triggers+5*32+25, "B", 1)  # acyclic, elapsed time
            clips = [(*c, int(i == 4), int(i == 5)) for i, c in enumerate(clips)]
        install(put, 0, annotations)
        put(node+88, "ff", head, tail)
        put(node+104, "f", enforced)
        put(node+115, "B", flags)
        native.call(0xae7b20, node, CONTEXT)
        array, = read(node+80, "Q")
        ptr, count = read(array+16, "QI") if array else (0, 0)
        merged = [read(ptr+32*j, "f4xi12x3B") for j in range(count)]
        steps = []
        for i in range(19):
            put(queue, "QIIII", queue+64, 128, 0, 0, 0)
            native.call(0xae8210, node, CONTEXT, xmm2=.125)
            events = [read(queue+64+24*j, "i")[0] for j in range(read(queue+20, "i")[0])]
            steps.append([*read(node+240, "f"), *read(node+260, "B"), events])
        yield dict(head=head, tail=tail, loop=loop, flags=flags, clips=clips, start=start, rate=rate,
                   annotations=annotations, merged=merged, steps=steps, enforced=enforced)
