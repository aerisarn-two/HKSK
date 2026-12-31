"""BSLookAtModifier activation, mapped updates and generation on dense outputs."""
import itertools
import struct
from native_tracks import CHARACTER, CHILDREN, CONTEXT, IDENTITY, NODE, OUTPUT, Tracks, transform
from native_twist import skeleton


def sample(native, parents, pose, settings, bones, eyes, rotated=False, camera=False, event=-1):
    n = len(parents)
    assert 0 < n <= 256 and len(pose) == n
    t = Tracks(native, [IDENTITY])
    put = t.put

    def read(address, fmt):
        return struct.unpack("<"+fmt, native.u.mem_read(address, struct.calcsize("<"+fmt)))

    skeleton(put, parents)
    put(CHARACTER+0x178, "Qii", 0x13b000, n, n)
    for j, b in enumerate(pose):
        put(0x13b000+48*j, "12f", *b)
    put(NODE, "Q", native.base+0x1a04898)
    put(NODE+120, "ff?3xff?", *settings)
    put(NODE+168, "i", event)
    put(CONTEXT+24, "Q", 0x134000)
    put(0x134000, "Qii", 0x134100, 8, 8)
    put(0x134018, "Q", 0)
    base = CHILDREN+512
    put(NODE+88, "Qii", base, len(bones), len(bones))
    put(NODE+104, "Qii", base+64*len(bones), len(eyes), len(eyes))
    for j, b in enumerate(bones+eyes):
        put(base+64*j, "h14x4f3f?", *b)
    native.call(0xbb9d90, NODE, CONTEXT)
    valid, = read(NODE+204, "?")
    world = [2, -3, 5, *transform(0, .49)[3:]] if rotated else IDENTITY
    rows = []
    for i, target in enumerate(((45, 100, 12), (-50, 80, 31), (124, 66, 0), (130, -110, 40),
                                (130, -110, 40), (124, 66, 0), (-190, 30, -40), (20, 200, 15),
                                (-170, -60, 2), (-170, -60, 2), (25, 115, -50), (25, 115, -50))):
        active = i not in (7, 9, 11)
        delta = (0, 1/60, 1/30, .1, .02)[i % 5]
        put(NODE+80, "?", active)
        put(NODE+144, "4f", *(target if not camera else (0, 0, 0)), 0)
        put(NODE+184, "?3x3f", camera, *target)
        put(0x134010, "ii", 0, 0)
        t.output(OUTPUT, [world, IDENTITY, IDENTITY])
        put(OUTPUT+16, "I", 160+n*48+48)
        put(OUTPUT+64, "hh", n, n)
        data = OUTPUT+176
        for j, b in enumerate(pose):
            put(data+48*j, "12f", *b)
        native.u.mem_write(data+48*n, b"\xff"*48)
        native.call(0xbba0b0, NODE, CONTEXT, xmm2=delta)
        native.call(0xbba0c0, NODE, CONTEXT, OUTPUT, limit=500000)
        count, = read(0x134014, "i")
        assert count in (0, 1)
        rows.append([active, delta, target, read(NODE+160, "?")[0], read(0x134100, "i")[0] if count else -1,
                     [read(base+64*j+48, "3f") for j in range(len(bones+eyes))],
                     [read(data+48*j, "12f") for j in range(n)]])
    native.call(0xbb9f00, NODE, CONTEXT)
    assert not read(NODE+160, "?")[0]
    return dict(parents=parents, pose=pose, settings=settings, bones=bones, eyes=eyes, world=world,
                camera=camera, event=event, valid=valid, rows=rows)


def stock(archive):
    from reference_audit import inspect, members, payload
    with archive.open("rb") as stream:
        files = dict(members(stream))
        for path, entry in files.items():
            if not path.endswith(".hkx"):
                continue
            data = payload(stream, *entry)
            if b"BSLookAtModifier" not in data:
                continue
            base, objects, links = inspect(data)
            folder = path.split("/behaviors/")[0]
            asset = {"_1stperson": "characterassets/skeletonfirst.hkx",
                     "canine": "character assets wolf/skeleton.hkx"}.get(folder.split("/")[-1],
                                                                         "character assets/skeleton.hkx")
            if folder.endswith("quadrupedbehavior.hkx"):
                folder = "meshes/actors/sabrecat"
            rig = payload(stream, *files[folder+"/"+asset])
            start, tags, pointers = inspect(rig)
            sk = next(k for k, v in tags.items() if v == "hkaSkeleton")
            size, = struct.unpack_from("<i", rig, start+sk+32)
            parents = struct.unpack_from(f"<{size}h", rig, start+pointers[sk+24])
            pose = [struct.unpack_from("<12f", rig, start+pointers[sk+56]+48*i) for i in range(size)]
            for k, tag in objects.items():
                if tag == "BSLookAtModifier":
                    groups = []
                    for offset in (88, 104):
                        count, = struct.unpack_from("<i", data, base+k+offset+8)
                        groups.append([struct.unpack_from("<h14x4f3f?", data, base+links[k+offset]+64*j)
                                       for j in range(count)])
                    yield parents, pose, struct.unpack_from("<ff?3xff?", data, base+k+120), *groups


def vectors(native, archive):
    # Give the native pose allocator a contiguous scratch span for large rigs.
    arena = bytes(native.u.mem_read(0x121008, 32))
    native.movement.put(0x121008, "4Q", 0x129000, 0x7000, 0x122000, 0x129000)
    try:
        for rotate, outside, gains, camera, length, disabled in itertools.product(
                (False, True), (False, True), (False, True), (False, True), (1, 2, 4), (False, True)):
            parents = [-1, 0, 1, 2, 3, 4, 4]
            pose = [transform(.4*i, .07*i if rotate else 0, i % 3) for i in range(7)]
            bones = [(j, 0, 1, 0, 0, 8+10*j, .15*j, .1*j, not disabled or j != 1)
                     for j in range(1, length+1)]
            eyes = [(j, 0, 1, 0, 0, 25, .75, .3, True) for j in (5, 6)]
            yield sample(native, parents, pose, (50, 20, outside, .2, .4, gains), bones, eyes, rotate, camera, 31)
        if archive:
            cases = list(stock(archive))
            assert len(cases) == 128
            for case in cases:
                yield sample(native, *case)
    finally:
        native.u.mem_write(0x121008, arena)
