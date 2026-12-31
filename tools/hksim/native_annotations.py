"""AE 59252 activation with resolved animation annotations in the character slot."""
import itertools
import struct

from native_machine import STUB, graph_nodes
from native_tracks import CHARACTER, CONTEXT, IDENTITY, Tracks


def install(put, index, annotations):
    # graph_nodes allocates six 64-byte binding slots. An annotation
    # record is 24 bytes, independently of the 32-byte clip triggers.
    slot = 0x13e100-384+64*index
    data = 0x13b000+256*index
    assert 0 <= index < 6 and len(annotations) <= 10
    put(slot+24, "QII", data, len(annotations), len(annotations))
    for i, (time, event) in enumerate(annotations):
        put(data+24*i, "f4xi4xQ", time, event, 0)


def vectors(native):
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
                   annotations=annotations, merged=merged, steps=steps)
