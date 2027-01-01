"""Character property resolution under AE 59467 -> 60016 -> 57195."""
import itertools
import struct
from native_machine import graph_steps
from native_tracks import CHARACTER


def linked_vectors(native):
    """B1ECB0: linked variable bindings, not character properties.
    Local index, global symbol, root word and quad index are independent."""
    u, put = native.u, native.movement.put
    c = 0x1f60000
    u.mem_map(c,0x2000)
    try:
        values, source, target, info, binding, node, table = (c+i for i in
            (0x100,0x300,0x400,0x500,0x600,0x700,0x800))
        put(c,"Q8xQQ16xQ",values,source,target,info)
        put(values+16,"QIIQII",values+64,4,4,values+128,4,4)
        put(source+16,"QII",source+64,4,4)
        for seed in range(64):
            local = [(j+seed)%4 for j in range(4)]
            slots = [(3*j+seed//4)%4 for j in range(4)]
            if seed&16: slots[3] = slots[1]
            symbols = [41+157*i+seed for i in range(4)]
            u.mem_write(table,b"\xff"*256)
            put(target+32,"QII",table,0,15)
            for j,symbol in enumerate(symbols):
                native.call(0xaa6a60,target+32,0,symbol+1,j)
                put(info+6*j+4,"B",7)
                put(source+64+4*j,"i",symbols[local[j]])
            put(values+64,"4i",*slots)
            initial = [[(i+1)*16+j+seed*.125 for j in range(4)] for i in range(4)]
            for i,v in enumerate(initial): put(values+128+16*i,"4f",*v)
            steps = []
            for i in range(12):
                index = (i+seed//32)%4
                output = 4<=i<8
                put(binding+16,"iiiibBBB?",17,0,0,index,-1,0,12,0,output)
                value = [-100-seed,-i,seed+i*.25,1.5]
                put(node+16,"4f",*value)
                put(native.stack+40,"Q",int(output))
                native.call(0xb1ecb0,c,binding,0,node)
                steps.append(dict(index=index,write=value if output else None,
                    member=struct.unpack("<4f",u.mem_read(node+16,16)),
                    quads=[struct.unpack("<4f",u.mem_read(values+128+16*k,16)) for k in slots]))
            yield dict(local=local,slots=slots,initial=initial,steps=steps)
    finally:
        u.mem_unmap(c,0x2000)


def install(native, graph, spec):
    """Supply distinct graph and character symbol maps, with shared synthetic global IDs."""
    put = native.movement.put
    names, words, types = spec["character"]
    local = spec["local"]
    assert len(names) == len(words) == len(types) <= 64 and len(local) <= 32
    base = 0x920000
    native.u.mem_write(base, bytes(0x2000))
    data, values = base, base+256
    source, target, table = base+1024, base+1536, base+2048
    put(CHARACTER + 0x140, "QQQ", data, 0, target)
    put(data + 0x80, "Q", values)
    put(values + 0x10, "QII", values+64, len(words), len(words))
    put(values + 64, f"{len(words)}i", *words)
    put(graph + 0xd0, "Q", source)
    put(graph + 0x630, "QII", source+256, len(local), len(local))
    put(source + 16, "QII", source+64, len(local), len(local))
    # Non-identity, non-contiguous keys. AA6960 expects global ID + 1.
    symbols = {name: 103+19*i for i, name in enumerate(sorted(set(local + names)))}
    for i, name in enumerate(local):
        put(source + 64 + i*4, "i", symbols[name])
        put(source + 260 + i*6, "B", spec["localTypes"][i])
    native.u.mem_write(table, b"\xff"*2048)
    put(target+32, "QII", table, 0, 127)
    for i, name in enumerate(names):
        native.call(0xaa6a60, target+32, 0, symbols[name]+1, i)


def quadrupeds(archive):
    """Match the stock shared behavior copies to character files (dog and wolf have separate folders)."""
    from reference_audit import inspect, members, payload
    with archive.open("rb") as stream:
        files = dict(members(stream))
        graphs = sorted(name for name in files if name.endswith("/quadrupedbehavior.hkx"))
        assert len(graphs) == 11
        for path in graphs:
            folder, variant = path.rsplit("/behaviors", 1)
            suffix = variant.split("/")[0]
            if folder.endswith("/canine") and not suffix:
                suffix = " dog"
            character, = [name for name in files if name.startswith(folder+"/characters"+suffix+"/")
                          and name.endswith(".hkx")]
            def read(name, is_graph):
                data = payload(stream, *files[name])
                base, objects, links = inspect(data)
                root, = [p for p, k in objects.items() if k == ("hkbBehaviorGraphData" if is_graph else "hkbCharacterData")]
                strings = links[root + (120 if is_graph else 152)] + (64 if is_graph else 80)
                infos = root + (48 if is_graph else 96)
                def count(p):
                    return struct.unpack_from("<I", data, base+p+8)[0]
                n = count(strings)
                assert n == count(infos)
                names = []
                for i in range(n):
                    start = base + links[links[strings]+8*i]
                    names.append(data[start:data.index(0, start)].decode("ascii"))
                types = [data[base+links[infos]+6*i+4] for i in range(n)]
                if not is_graph:
                    values = links[root+128]+16
                    assert count(values) == n
                    return [names, struct.unpack_from(f"<{n}i", data, base+links[values]), types]
                slots = []
                for node, kind in objects.items():
                    if kind != "hkbModifierList" or node+16 not in links:
                        continue
                    bindings = links[node+16]
                    index, = struct.unpack_from("<i", data, base+bindings+32)
                    if index < 0:
                        continue
                    record = links[bindings+16]+index*40
                    key = base+links[record]
                    slot, bit, binding = struct.unpack_from("<ibb", data, base+record+28)
                    assert data[key:key+7] == b"enable\0" and (bit, binding, types[slot]) == (-1, 1, 0)
                    user_data, = struct.unpack_from("<Q", data, base+node+48)
                    slots.append((slot, data[base+node+72], user_data))
                assert len(slots) == 9
                return names, types, slots
            names, types, slots = read(path, True)
            values = read(character, False)
            for slot, stored, user_data in slots:
                yield dict(local=names, localTypes=types, character=values, slot=slot, stored=stored,
                           path=path, file=character, userData=user_data)


def vectors(native, archive=None):
    native.u.mem_map(0x920000, 0x2000)
    def run(properties, target, reverse=False, fade=0, gate=False):
        spec = dict(alarm=.125, event=60, reverse=reverse, slot=2, enable=target.split("+"),
                    stored=properties["stored"], initial=0, first=not reverse, property=properties)
        if "path" in properties:
            spec.update(clone=True, userData=properties["userData"])
        if gate:
            spec["gate"] = [7, 8, True]
        inputs = [[], [8, 7], [], [1], [1], [], [8], [7], [], [1], [], []]
        frames = [(events, .0625, [i%2, 0]) for i, events in enumerate(inputs)]
        return graph_steps(native, [(0, 5), (.125, 10)], frames, [0, .2, .125, .25],
                           seconds=fade, modifiers=spec)
    for target, reverse, fade, gate, flag in itertools.product(
            ("list", "timer", "latch", "list+latch+timer"), (False, True), (0, .25), (False, True), (0, 1)):
        yield run(dict(local=["alpha", "selected"], localTypes=[0, 0],
                       character=[["selected", "alpha"], [flag, 1-flag], [0, 0]], slot=1, stored=1-flag),
                  target, reverse, fade, gate)
    if archive:
        for spec in quadrupeds(archive):
            yield run(spec, "list")
