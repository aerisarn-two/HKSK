"""AE 59575 candidate preparation: 64104 twice, then 64072 with constraints = 2."""
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_machine import STUB, graph_nodes
from native_tracks import CHARACTER, CONTEXT, IDENTITY, NODE, Tracks, transform


def sample(native, parents, pose, target, reference, locks, pairs, missing, keep, chains=(), activation=None, schedule=None,
           starts=None, groups=None, bindings=None):
    n, m = len(parents), len(target)
    assert 0 < n == len(pose) <= 100 and 0 < m == len(reference) == len(locks) <= 100
    assert len(pairs) <= 128 and len(missing) <= m and len(chains) <= 32
    tracks = Tracks(native, [IDENTITY])
    put = tracks.put
    local, model, ref, out = 0x139000, 0x13b000, 0x13d000, 0x13e400
    for data, indices, values, start, end in (
            (NODE+256, parents, pose, local, model), (NODE+512, target, reference, ref, out)):
        put(data, f"{len(indices)}h", *indices)
        for i, t in enumerate(values):
            put(start+i*48, "12f", *t)
        native.call(0xbf1250, len(indices), data, start, end)
    put(NODE+24, "QQI", NODE+1024, 0x136000, len(pairs))
    put(NODE+48, "QI", 0x138100, len(chains))
    put(NODE+64, "QI", 0x138000, len(missing))
    put(NODE+128, "B", keep)
    put(NODE+1024+24, "QIIQI", NODE+512, m, m, NODE+2048, m)
    for i, lock in enumerate(locks):
        put(NODE+2048+16*i+8, "B", lock)
    for i, (a, b, offset) in enumerate(pairs):
        put(0x136000+64*i, "hh12x12f", a, b, *offset)
    for i, (a, b, c, d, start, end) in enumerate(chains):
        put(0x138100+112*i, "4h8x24f", a, b, c, d, *start, *end)
    if missing:
        put(0x138000, f"{len(missing)}h", *missing)
    put(native.stack+40, "I", 2)
    native.call(0xbecaa0, NODE, model, ref, out)

    def read(address, count):
        return list(struct.iter_unpack("<12f", native.u.mem_read(address, count*48)))

    result = dict(parents=parents, pose=pose, target=target, reference=reference, locks=locks,
                  pairs=pairs, chains=chains, missing=missing, keep=bool(keep), model=read(model, n), result=read(out, m))
    if activation is not None:
        # Move the mapper to a separate arena before rebuilding the graph
        # fixture. Keep pointer targets (indices, locks and pairs) outside
        # the character and context area.
        clone, poses, bones = activation
        result["activation"] = activate(native, tracks, clone, poses, bones, parents, target, reference, schedule,
                                         starts, groups, bindings, pose)
    return result


def candidate_groups(native, arena, clips, groups):
    """Empty weights denote a direct clip; otherwise build a fixed independent group."""
    from native_tree import blender_node
    put = native.movement.put
    first = 0
    for i, weights in enumerate(groups):
        node = clips[first]
        if weights:
            # Tail of this clip's 16 KiB block, after two 100-bone dense keys.
            node = arena+0x4000*(i+1)+0x3010
            blender_node(native, node, clips[first:first+len(weights)], 0, [1, 0, 0])
            for j, weight in enumerate(weights):
                desc = node+384+128*j
                put(desc, "Q", native.base+0x19de0e8)
                put(desc+40, "B", 1)
                put(desc+64, "f", weight)
        put(arena+8448+128*i+48, "Q", node)
        first += len(weights) or 1
    assert first == len(clips)


def activate(native, tracks, clone, poses, bones, parents, target, reference, schedule, starts, groups,
             bindings=None, rest=None):
    """Run the entire B04330, including temporary graph creation and disposal."""
    graph, arena = 0x131000, 0x9d0000
    n, m, count = len(parents), len(target), len(poses)
    assert 1 <= count <= 6 and 3 <= m <= 64
    u, put = native.u, tracks.put
    u.mem_map(arena, 0x20000)
    setup, data, rig, mapper, rag, skeleton = [arena+512*i for i in range(6)]
    u.mem_write(mapper, bytes(u.mem_read(NODE, 144)))
    u.mem_write(skeleton, bytes(u.mem_read(NODE+1024, 120)))
    u.mem_write(NODE, bytes(512))
    u.mem_write(0x13c000, bytes(0x4000))
    put(mapper+24, "Q", skeleton)
    put(skeleton+24, "Q", arena+3072)
    put(skeleton+56, "QII", arena+4096, m, m)
    put(arena+3072, f"{m}h", *target)
    put(arena+3328, f"{m}i", *([-1]*m))
    put(rag+48, "Q", arena+3328)
    put(rag+64, "Q", skeleton)
    put(rag+256+136, "Q", rag)
    for i, t in enumerate(reference):
        put(arena+4096+48*i, "12f", *t)
    put(setup+32, "Q8xQ8xQ", rig, mapper, data)
    put(data+48, "4f", 0, 0, 1, 0)
    put(data+168, "f", 1)
    put(rig+24, "QII", arena+3584, n, n)
    put(rig+48, "I", n)
    if bindings:
        # ACD437 publishes the temporary graph before B046A2 builds the
        # source model. Keep the two skeletons' reference poses distinct.
        put(rig+56, "QII", arena+0x1d000, n, n)
        for i, t in enumerate(rest):
            put(arena+0x1d000+48*i, "12f", *t)
    put(arena+3584, f"{n}h", *parents)
    put(CHARACTER+0x22, "h", -1)
    put(CHARACTER+48, "Q", rag+256)
    put(CHARACTER+80, "Q", setup)
    put(CHARACTER+128, "Q", arena+12288)
    put(arena+12288, "QI", arena+12352, 128)
    put(CONTEXT, "QQ", CHARACTER, graph)
    root = NODE if schedule is None else arena+0x1c010
    tracks.graph([root])
    put(STUB+32, "Q", native.machine_scratch)
    put(native.base+0x325a808, "Q", 0x13f0c0)
    clips = [0x13c010+0x210*i for i in range(count)]
    graph_nodes(native, graph, [root], clips, starts, False, [(1, 1, [])]*count, [], True)
    if clone:
        native.call(0xaccb40, graph)
        instance = u.reg_read(x.UC_X86_REG_RAX)
        u.mem_write(graph+224, bytes(u.mem_read(instance+224, 16)))
    put(NODE, "Q", native.base+0x19de8b0)
    put(NODE+88, "hh4xQII", -1, 0, arena+8192, count, count)
    put(NODE+160, "8fii4h", 0, 0, 0, 1, 1, .2, .2, 0, 13, 11, *bones, 0)
    for i, pose in enumerate(poses):
        assert len(pose) == n
        desc, keys = arena+8448+128*i, arena+16384+i*16384
        mapping = arena+10240+256*i
        put(arena+8192+8*i, "Q", desc)
        put(desc+48, "Q8xff", clips[i], 1, 1)
        indices, additive, fill = bindings[i] if bindings else (list(reversed(range(n))), False, False)
        k = len(indices)
        put(0x13e100+128*i+32, "QII", mapping, k, k)
        put(0x13e100+128*i+64, "B", additive)
        put(clips[i]+115, "B", 8 if fill else 0)
        put(mapping, f"{k}h", *indices)
        put(0x13e500+128*i+24, "I", k)
        put(0x13e500+128*i+56, "QII", keys, 2*k, 2*k)
        for j, bone in enumerate(indices):
            put(keys+48*j, "12f", *pose[bone])
            put(keys+48*(j+k), "12f", *IDENTITY)

    if groups:
        assert schedule is None
        candidate_groups(native, arena, clips, groups)
        count = len(groups)
        put(NODE+104, "II", count, count)
    mapped, published = [], []
    def capture(u, addr, size, data):
        p = u.reg_read(x.UC_X86_REG_R8)
        published.append(list(struct.iter_unpack("<12f", u.mem_read(p, 48*n))))
    def insert(u, addr, size, data):
        p = u.reg_read(x.UC_X86_REG_RDX)
        mapped.append(list(struct.iter_unpack("<12f", u.mem_read(p, 48*m))))
    at = native.base+0xb0473b
    if schedule is None:
        hook = u.hook_add(UC_HOOK_CODE, insert, begin=at, end=at)
        if bindings:
            site = native.base+0xb046a2
            local_hook = u.hook_add(UC_HOOK_CODE, capture, begin=site, end=site)
    # Large track arrays need a larger continuous TLS scratch span. Keep
    # the profiler cursor above it and check the same balanced start.
    tls = 0x121000
    saved = bytes(u.mem_read(tls+8, 32))
    put(tls+8, "QQQQ", tls+0xe000, 0xd000, tls+0x1000, tls+0xe000)
    if schedule is None:
        native.call(0xb04330, NODE, CONTEXT, limit=500000)
    else:
        result = schedule(tracks, graph, root, rag, bones, clips, arena)
    u.mem_write(tls+8, saved)
    if schedule is not None:
        u.mem_unmap(arena, 0x20000)
        return result
    u.hook_del(hook)
    if bindings:
        u.hook_del(local_hook)
        assert len(published) == count
    utility, = struct.unpack("<Q", u.mem_read(NODE+232, 8))
    start, size = struct.unpack("<QI", u.mem_read(utility, 12))
    assert count == len(mapped) == size
    keys = [struct.unpack("<4f", u.mem_read(start+32*i, 16)) for i in range(count)]
    assert struct.unpack("<Q", u.mem_read(CHARACTER+88, 8))[0] == graph
    u.mem_unmap(arena, 0x20000)
    return dict(clone=bool(clone), poses=poses, bones=bones, mapped=mapped, keys=keys, starts=starts, groups=groups,
                bindings=bindings, published=published)


def sparse_vectors(native):
    """Direct sparse inputs, overlapping groups and overlays on a partial base."""
    for n in (6,33,46):
        parents = [-1]+[(i-1)//2 for i in range(1,n)]
        target = [-1,0,1,1,3]
        rest = [transform(.18*i, .13*i, i%3) for i in range(n)]
        reference = [transform(-.1*i, i*.18, (i+1)%3) for i in range(5)]
        pairs = [(a,b,transform(.07*b, .29*b, b%3)) for b,a in enumerate((0,1,3,n-2,n-1))]
        poses = [[transform(.12*i+.3*j, .13*i+.26*j, (i+j)%3) for i in range(n)] for j in range(1,7)]
        odd, even = list(range(1,n,2))[::-1], list(range(0,n,2))[::-1]
        third = list(range(0,n,3))
        for i in range(16):
            fill, dense, clone, keep = (bool(i & bit) for bit in (1,2,4,8))
            bindings = [(odd,False,fill), (even,False,not fill), (third,False,False),
                        (odd,False,fill), (even,False,False), (list(range(n)) if dense else third,True,fill)]
            args = parents, rest, target, reference, [0,1,0,0,1], pairs, [], keep
            item = sample(native, *args, activation=(clone, poses, [0,2,3]),
                          starts=[0,.25,.375,1,.75,.9], groups=[[],[],[.35,.8],[1,.65]], bindings=bindings)
            item["getUp"] = []
            yield item


def unpack(data):
    from reference_audit import inspect
    base, objects, links = inspect(data)

    def read(off, fmt):
        return struct.unpack_from("<"+fmt, data, base+off)

    def array(off):
        count, = read(off+8, "i")
        return links.get(off, 0), count

    def rig(node):
        start, n = array(node+24)
        parents = read(start, f"{n}h")
        pose = [read(links[node+56]+48*i, "12f") for i in range(n)]
        locks = [read(links[node+40]+16*i+8, "B")[0] for i in range(n)]
        return parents, pose, locks

    for p, tag in objects.items():
        if tag != "hkaSkeletonMapper":
            continue
        parents, pose, _ = rig(links[p+16])
        target, ref, locks = rig(links[p+24])
        start, count = array(p+32)
        pairs = [(*read(q, "hh"), read(q+16, "12f")) for q in range(start, start+count*64, 64)]
        start, count = array(p+48)
        chains = [(*read(q, "4h"), read(q+16, "12f"), read(q+64, "12f"))
                  for q in range(start, start+count*112, 112)]
        start, count = array(p+64)
        yield parents, pose, target, ref, locks, pairs, read(start, f"{count}h"), read(p+128, "B")[0], chains


def vectors(native, archive):
    from native_getup import cases, settings_by_folder
    parents = [-1, 0, 0, 2, 1, 4]
    target = [-1, 0, 1, 0, 2, 4, 3]
    pose = [transform(.25*i, i*.43, i % 3) for i in range(len(parents))]
    ref = [transform(-.1*i, i*.18, (i+1) % 3) for i in range(len(target))]
    pairs = [(a, b, transform(a*.13, b*.37, b % 3)) for a, b in ((1, 0), (2, 1), (3, 4), (5, 1))]
    for keep in (0, 1):
        for locks in ([0]*7, [1]*7, [0, 1, 0, 1, 0, 1, 0]):
            args = parents, pose, target, ref, locks, pairs, [2, 3, 5, 6], keep
            item = sample(native, *args, activation=(keep, [pose, list(reversed(pose))], [0, 4, 1]))
            item["getUp"] = list(cases(native, args, [
                (0, 0, 1, 0, 1, .25, 0, 4, 1), (.6, 0, .8, 0, .75, .375, 0, 4, 1),
                (0, 0, 0, 0, 1, .5, 0, 4, 1), (0, 0, 1, 0, 0, 0, 0, 4, 4)], synthetic=True))
            yield item
            starts = [.16666670143604279, .375, .75, .99, 1]
            varied = sample(native, *args, activation=(keep, [pose]*len(starts), [0, 4, 1]), starts=starts)
            varied["getUp"] = []
            yield varied
            for w in (0, .125, .33, .75, 1):
                poses = [pose] + [pose, list(reversed(pose))]*2
                blended = sample(native, *args, activation=(keep, poses, [0, 4, 1]),
                                 starts=starts, groups=[[1], [1, w], [w, .75]])
                blended["getUp"] = []
                yield blended
    # Non-contiguous links, branching side bones and a shared end/start.
    # Deliberately leave some end slots in the reference pose.
    for i in range(48):
        chains = [(1, 5, 1, (2, 4, 5)[i % 3], transform(i*.13, .15*i), transform(.3, -.7, 0))]
        if i % 3 == 1:
            chains.append((5, 3, 4, 5, transform(.7, -.1, 1), IDENTITY))
        yield sample(native, parents, pose, target, ref, [(i >> (j % 4)) & 1 for j in range(7)],
                     pairs, [3, 6], i % 2, chains)
    for y in (1, -1):
        for x in (0, .002, .01, .1):
            yield sample(native, [-1, 0], [IDENTITY, [x, y, 0, *IDENTITY[3:]]], [-1, 0, 1],
                         [IDENTITY, transform(0, 0), transform(0, 0)], [0]*3, [], [], 0,
                         [(0, 1, 0, 2, IDENTITY, IDENTITY)])
    if archive:
        from reference_audit import members, payload
        settings = settings_by_folder(archive)
        count = with_chains = 0
        with archive.open("rb") as stream:
            for path, entry in list(members(stream)):
                if not path.endswith(".hkx"):
                    continue
                data = payload(stream, *entry)
                if b"hkaSkeletonMapper" not in data:
                    continue
                for args in unpack(data):
                    count += 1
                    with_chains += bool(args[8])
                    test = None
                    if len(args[0]) > len(args[2]) >= 3:
                        test = (count % 2, [args[1], list(reversed(args[1]))], [0, 1, 2])
                    item = sample(native, *args, activation=test)
                    if test:
                        folder = path.rsplit("/", 2)[0]
                        # The dragon has chain mappings but no saved get-up modifier.
                        item["getUp"] = list(cases(native, args, [] if folder == "meshes/actors/dragon" else settings[folder]))
                    yield item
        assert (count, with_chains) == (96, 4)
