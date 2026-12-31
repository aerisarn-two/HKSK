"""BSLookAtModifier activation, mapped updates and generation on dense outputs."""
import itertools
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_damping import DampingProbe, JOB
from native_machine import graph_steps
from native_tracks import CHARACTER, CHILDREN, CONTEXT, IDENTITY, NODE, OUTPUT, Tracks, transform
from native_twist import skeleton


def sample(native, parents, pose, settings, bones, eyes, rotated=False, camera=False, event=-1, sparse=False,
           additive=False):
    n = len(parents)
    assert 0 < n <= 256 and len(pose) == n
    t = Tracks(native, [IDENTITY])
    put = t.put

    def read(address, fmt):
        return struct.unpack("<"+fmt, native.u.mem_read(address, struct.calcsize("<"+fmt)))

    skeleton(put, parents)
    put(CHARACTER+0x178, "Qii", 0x13b000, n, n)
    rest = [transform(.2*j, -.03*j, (j+1)%3) for j in range(n)] if sparse else pose
    for j, b in enumerate(rest):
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
        t.output(OUTPUT, [world, IDENTITY, IDENTITY], additive)
        put(OUTPUT+16, "I", 160+n*48+48)
        put(OUTPUT+64, "hh", n, n)
        data = OUTPUT+176
        for j, b in enumerate(pose):
            put(data+48*j, "12f", *b)
        mask = sum(1 << j for j in range(i%3, n, 3)) if sparse else None
        native.u.mem_write(data+48*n, mask.to_bytes(48, "little") if sparse else b"\xff"*48)
        native.call(0xbba0b0, NODE, CONTEXT, xmm2=delta)
        native.call(0xbba0c0, NODE, CONTEXT, OUTPUT, limit=500000)
        assert bool(read(OUTPUT+76, "B")[0] & 1) == additive
        if sparse:
            length = (n//32+1)*4
            expected = b"\xff"*length if valid and bones else mask.to_bytes(length, "little")
            assert native.u.mem_read(data+48*n, length) == expected
        count, = read(0x134014, "i")
        assert count in (0, 1)
        rows.append([active, delta, target, read(NODE+160, "?")[0], read(0x134100, "i")[0] if count else -1,
                     [read(base+64*j+48, "3f") for j in range(len(bones+eyes))],
                      [read(data+48*j, "12f") for j in range(n)], mask])
    native.call(0xbb9f00, NODE, CONTEXT)
    assert not read(NODE+160, "?")[0]
    return dict(parents=parents, pose=pose, settings=settings, bones=bones, eyes=eyes, world=world,
                camera=camera, event=event, valid=valid, rows=rows, reference=rest if sparse else None)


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
        for n, length, rotate, camera in itertools.product((7, 33, 46), (0, 2, 4), (False, True), (False, True)):
            parents = [-1]+list(range(n-1))
            pose = [transform(.4*i, .07*i if rotate else 0, i % 3) for i in range(n)]
            bones = [(j, 0, 1, 0, 0, 20, .5, .25, True) for j in range(1, length+1)]
            eyes = [(n if length == 4 else n-1, 0, 1, 0, 0, 25, .75, .3, True)]
            for additive in (False, True):
                yield sample(native, parents, pose, (50, 20, True, .2, .4, False), bones, eyes, rotate, camera, 31,
                             True, additive)
        if archive:
            cases = list(stock(archive))
            assert len(cases) == 128
            for case in cases:
                yield sample(native, *case)
    finally:
        native.u.mem_write(0x121008, arena)


class LookProbe(DampingProbe):
    kinds = [0, 7, 4, 0, 0]
    initial_words = ("iifii", 0, 2, .2, 0, 1)
    vtable, flags = 0x1a04898, 0
    generates_events = True

    def fields(self, put, node, spec, i):
        bone = node+560
        put(node+88, "Qii", bone, 1, 1)
        put(bone, "h14x4f3f?", 0, 0, 1, 0, 0, 45, .2, .4, True)
        put(node+120, "ff?3xff?", 50+i*5, 10, spec["look"], .2, .3, spec["bone"] == 4)
        put(node+168, "i", 70+i)
        fields = list(enumerate(("lookAtTarget", "targetLocation", "enabled" if spec["bone"] in (0, 3) else "onGain",
                                 "targetOutsideLimits", "enable")))
        return fields if spec["enableLeaf"] else fields[:-1]

    def bind(self, native, node, bindings, fields):
        super().bind(native, node, bindings, fields)
        if self.bone != -1:
            # 60017: array member offset + 1 and resolved element field offset + 1.
            put = native.movement.put
            put(bindings+64+40*2+16, "ii", 89, (36 if self.bone == 4 else 44)+1)

    def __init__(self, native, graph, states, spec, clips):
        self.bone = spec["bone"]
        self.kinds = [0, 7, self.bone if self.bone >= 0 else 4, 0, 0]
        super().__init__(native, graph, states, spec, clips)
        put = native.movement.put
        skeleton(put, [-1], JOB+3904)
        # Deliberately separate the word slot, quad index and data address.
        put(self.inputs-256+32, "Qii", JOB+512, 3, 3)
        put(JOB+512, "12f", -10, -20, -30, -40, 12, 21, 33, 44, 4, 5, 6, 7)
        at = native.base+0xbba0c0
        self.hooks.append(native.u.hook_add(UC_HOOK_CODE, self.observe_look, begin=at, end=at))

    def observe_look(self, u, address, size, data):
        node = u.reg_read(x.UC_X86_REG_RCX)
        self.samples.append([self.names[node], *struct.unpack("<f", u.mem_read(node+200, 4)),
                             *struct.unpack("<4f", u.mem_read(node+144, 16))])

    def set_inputs(self, values):
        put = self.native.movement.put
        put(self.inputs, "i", values[0])
        put(JOB+544, "4f", *values[1])
        put(self.inputs+8, "i" if self.bone in (0, 3) else "f", values[2])
        put(self.inputs+16, "i", values[3])
        self.offset = values[4]

    def snapshot(self):
        result = super().snapshot()
        return [*result, struct.unpack("<4f", self.native.u.mem_read(JOB+256+192, 16))]


def machines(native, *, strings=False):
    native.u.mem_map(JOB, 4096)
    Tracks(native, [IDENTITY]).output(JOB+256, [IDENTITY]*3)
    for clone, outside, enabled, fade, gated, mode in itertools.product(
            (False, True), (False, True), (False, True), (0, .25), (False, True), (1, 2, 3)):
        if not fade and mode != 1:
            continue
        bone = (-1, 0, 3, 4)[int(outside)*2+int(gated)]
        spec = dict(look=outside, clone=clone, enableLeaf=enabled, bone=bone)
        if strings:
            spec["strings"] = ["outside", "", "turn", "head"]
        if gated:
            spec["gate"] = [7, 8, True]
        events = {3: [1], 5: [1], 7: [8], 9: [7], 12: [1], 17: [1]}
        frames = [(events.get(i, []), .0625, [int(i not in (6, 15)),
                   [45-i, 90 if i%5 < 3 else -50, 8+i, -2*i],
                   [0, 1, -2, 256][i%4] if bone in (0, 3) else .1*(i%4+1),
                   int(i not in (1, 10)), -1 if i in (4, 14) else 0]) for i in range(22)]
        yield graph_steps(native, [], frames, [0, .2, .125, .25], seconds=fade, mode=mode, modifiers=spec)
    native.u.mem_unmap(JOB, 4096)
