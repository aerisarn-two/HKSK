"""AE 59252 activation with resolved animation annotations in the character slot."""
import itertools
import struct

from native_machine import STUB, graph_nodes
from native_tracks import CHARACTER, CONTEXT, IDENTITY, OUTPUT, Tracks


def install(put, index, annotations):
    # graph_nodes allocates six 64-byte binding slots. An annotation
    # record is 24 bytes, independently of the 32-byte clip triggers.
    slot = 0x13e100-384+64*index
    data = 0x13b000+256*index
    assert 0 <= index < 6 and len(annotations) <= 10
    put(slot+24, "QII", data, len(annotations), len(annotations))
    for i, (time, event) in enumerate(annotations):
        put(data+24*i, "f4xi4xQ", time, event, 0)


def stock_enforced(native, archive):
    """All actor controls with nonzero enforcedDuration. Replay saved triggers,
    no slot annotations; feed a repeating scrub to the two mode-2 controls."""
    from reference_audit import inspect, members, payload
    with archive.open("rb") as source:
        files = dict(members(source))
        for path, entry in files.items():
            if not path.startswith("meshes/actors/") or "/behaviors/" not in path or not path.endswith(".hkx"):
                continue
            data = payload(source, *entry)
            if b"hkbClipGenerator" not in data:
                continue
            base, objects, links = inspect(data)
            for i, t in objects.items():
                if t != "hkbClipGenerator":
                    continue
                head, tail, start, rate, enforced, fraction, _, mode, flags = struct.unpack_from("<6fhBB", data, base+i+88)
                if not enforced:
                    continue
                assert i+16 not in links and mode in (0, 1, 2) and flags in (0, 16)
                def text(field):
                    return data[base+links[i+field]:].split(b"\0", 1)[0].decode()
                name = text(56)
                asset = path.split("/behaviors/")[0]+"/"+text(72).lower().replace("\\", "/")
                raw = payload(source, *files[asset])
                origin, animations, offsets = inspect(raw)
                anim, = (j for j, kind in animations.items() if kind == "hkaSplineCompressedAnimation")
                assert anim+32 not in offsets
                duration, = struct.unpack_from("<f", raw, origin+anim+20)
                triggers = []
                if i+80 in links:
                    array = links[i+80]
                    count, = struct.unpack_from("<I", data, base+array+24)
                    for j in range(count):
                        trigger = links[array+16]+32*j
                        assert trigger+16 not in links
                        triggers.append(struct.unpack_from("<f4xi12x3B", data, base+trigger))
                f = Tracks(native, [IDENTITY])
                graph, node, queue = 0x131000, 0x13c010, 0x13a000
                f.graph([node])
                f.put(CONTEXT+8, "Q", graph)
                f.put(CHARACTER+128, "Q", queue)
                f.put(STUB+32, "Q", native.machine_scratch)
                graph_nodes(native, graph, [node], [node], [start], mode, [(duration, rate, [])],
                            [c[:2] for c in triggers], False)
                f.put(graph+0x640, "QII", 0x134000, 256, 256)
                native.u.mem_write(0x134000, bytes(1024))
                f.put(node+88, "6f", head, tail, start, rate, enforced, fraction)
                f.put(node+115, "B", flags)
                for j, c in enumerate(triggers):
                    f.put(0x13e800+64+32*j+24, "3B", *c[2:])
                native.call(0xae7b20, node, CONTEXT)
                initial, = struct.unpack("<f", native.u.mem_read(node+240, 4))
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
                    visitor = struct.unpack("<f8xf", native.u.mem_read(OUTPUT+264, 16))
                    rows.append([*clock, events, *visitor])
                yield dict(name=name, path=path, duration=duration, head=head, tail=tail, start=start,
                           rate=rate, enforced=enforced, fraction=fraction, mode=mode, flags=flags,
                           triggers=triggers, initial=initial, rows=rows)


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
