"""AE 59914/59918: chain construction and dense local-pose modification."""
import itertools
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_damping import DampingProbe, JOB
from native_machine import STUB, graph_steps
from native_tracks import CHARACTER, CHILDREN, CONTEXT, IDENTITY, NODE, OUTPUT, Tracks, transform


def skeleton(put, parents, data=CHILDREN):
    put(CHARACTER+0x158, "QI", data, len(parents))
    put(CHARACTER+0x170, "I", len(parents))
    put(data, f"{len(parents)}h", *parents)


def sample(native, parents, pose, axis, degrees, start, end, ramp, local, additive, mask=None, delta=False):
    n = len(parents)
    assert 0 < n <= 256 and len(pose) == n
    t = Tracks(native, [IDENTITY])
    put, read = t.put, native.u.mem_read
    put(STUB+32, "Q", native.machine_scratch)
    skeleton(put, parents)
    put(NODE+80, "5fhhbbb", *axis, 0, degrees, start, end, ramp, local, additive)
    native.call(0xb194d0, NODE, CONTEXT)

    def indices(offset):
        data, count = struct.unpack("<QI", read(NODE+offset, 12))
        return struct.unpack(f"<{count}h", read(data, count*2)) if count else ()

    chain, ancestors = indices(112), indices(128)
    # Poison the missing keys with authored values distinct from the reference.
    t.output(OUTPUT, [transform(.2, .5), transform(.3, -.25), IDENTITY])
    put(OUTPUT+76, "B", delta)
    put(OUTPUT+16, "I", 160+n*48+48)
    put(OUTPUT+64, "hh", n, n)
    base = OUTPUT+176
    for i, value in enumerate(pose):
        put(base+48*i, "12f", *value)
    size = 4*(n//32+1)
    bits = base+48*n
    native.u.mem_write(bits, b"\xff"*size if mask is None else mask.to_bytes(size, "little"))
    if mask is not None:
        rest = [transform(.24*i, -.05*i, (i+1)%3) for i in range(n)]
        put(CHARACTER+0x178, "Qii", 0x13b000, n, n)
        for i, t in enumerate(rest):
            put(0x13b000+48*i, "12f", *t)
    before = read(OUTPUT, 176+48*n+48)
    native.call(0xb196f0, NODE, CONTEXT, OUTPUT, limit=200000)
    sparse = {}
    if mask is not None:
        expected = b"\xff"*size if chain else mask.to_bytes(size, "little")
        assert read(bits, size) == expected
        before[176+48*n:176+48*n+size] = expected
        for i in range(n):
            if chain and not (mask >> i & 1):
                before[176+48*i:224+48*i] = struct.pack("<12f", *rest[i])
        sparse = dict(mask=mask, reference=rest, input=pose,
                      output=list(struct.iter_unpack("<12f", read(base, 48*n))))
    rotations = []
    for i in chain:
        rotations.append(struct.unpack("<4f", read(base+48*i+16, 16)))
        pos = 192+48*i
        before[pos:pos+16] = read(OUTPUT+pos, 16)
    assert before == read(OUTPUT, len(before))
    native.call(0xb195a0, NODE, CONTEXT)
    assert not indices(112) and not indices(128)
    return dict(parents=parents, rotations=[t[4:8] for t in pose], axis=axis, degrees=degrees,
                start=start, end=end, ramp=ramp, local=local, additive=additive,
                chain=chain, ancestors=ancestors, result=rotations, **sparse)


def stock(archive):
    from reference_audit import inspect, members, payload
    with archive.open("rb") as stream:
        files = dict(members(stream))
        for path, entry in files.items():
            if not path.endswith(".hkx"):
                continue
            data = payload(stream, *entry)
            if b"hkbTwistModifier" not in data:
                continue
            folder = path.split("/behaviors/")[0]
            asset = {"_1stperson": "characterassets/skeletonfirst.hkx",
                     "netch": "characterassets/skeleton.hkx",
                     "tail": "character assets/tailskeleton.hkx"}.get(folder.split("/")[-1],
                                                                     "character assets/skeleton.hkx")
            rig = payload(stream, *files[folder+"/"+asset])
            base, objects, links = inspect(rig)
            sk = next(k for k, v in objects.items() if v == "hkaSkeleton")
            n, = struct.unpack_from("<i", rig, base+sk+32)
            parents = struct.unpack_from(f"<{n}h", rig, base+links[sk+24])
            pose = [struct.unpack_from("<12f", rig, base+links[sk+56]+48*i) for i in range(n)]
            base, objects, links = inspect(data)
            for node, tag in objects.items():
                if tag != "hkbTwistModifier":
                    continue
                a = struct.unpack_from("<5fhhbbb", data, base+node+80)
                assert a[3] == 0 and a[7:] == (0, 0, 1)
                for angle in ((-75, 0, 42) if node+16 in links else (a[4],)):
                    yield parents, pose, a[:3], angle, *a[5:]


def vectors(native, archive):
    parents = [-1, 0, 0, 1, 1, 4, 5, 6, 6, 8, 9]
    pose = [transform(.1*i, .4+i*.33, i % 3, -1 if i % 2 else 1) for i in range(len(parents))]
    for (a, b), ramp, local, additive, angle in itertools.product(
            ((0, 0), (5, 5), (1, 7), (5, 10), (0, 9), (2, 6), (-1, 3)),
            range(2), range(2), range(2), (-145, 0, 37, 180)):
        yield sample(native, parents, pose, (.36, -.48, .8), angle, a, b, ramp, local, additive)
    for n, start, angle, local, additive in itertools.product((11, 33, 46), (-1, 1), (0, 37), range(2), range(2)):
        parents = [-1]+[(i-1)//2 for i in range(1,n)]
        pose = [transform(.1*i, .4+i*.33, i % 3) for i in range(n)]
        mask = sum(1 << i for i in range(local, n, 2))
        for delta in (False, True):
            yield sample(native, parents, pose, (.36, -.48, .8), angle, start, n-1, 0, local, additive, mask, delta)
    if archive:
        cases = list(stock(archive))
        assert len(cases) == 49
        for case in cases:
            yield sample(native, *case)


class TwistProbe(DampingProbe):
    def wrap_leaf(self, native, node, spec, i):
        group = super().wrap_leaf(native, node, spec, i)
        if not spec.get("innerList"):
            return group
        # A fixed list contains damping plus a BOOL-bound sublist. Only
        # the latter owns enable; the twist has a single REAL binding.
        put = native.movement.put
        inner, twist = group+512, group+128
        self.bind(native, twist, twist+192, [(3, "twistAngle")])
        put(inner, "Q", native.base+0x19e0e00)
        put(inner+48, "Q", 1)
        put(inner+72, "B", 1)
        put(inner+80, "QIIQ", inner+96, 1, 1, twist)
        self.bind(native, inner, inner+128, [(4, "enable")])
        put(group+96+8*int(not spec["reverse"]), "Q", inner)
        self.names[inner] = f"inner{i}"
        return group

    def second(self, native, other, i):
        put = native.movement.put
        put(other, "Q", native.base+0x19e21d8)
        put(other+0x50, "5fhhbbb", 0, 0, (-1 if i % 2 else 1), 0, 0, 0, 0, 0, 0, 1)
        self.bind(native, other, other+192, [(3, "twistAngle"), (4, "enable")])
        self.names[other] = f"twist{i}"

    def __init__(self, native, graph, states, spec, clips):
        super().__init__(native, graph, states, spec, clips)
        self.deltas = spec.get("deltaClips", [])
        skeleton(native.movement.put, [-1], JOB+3904)
        self.angles = []
        at = native.base + 0xb196f0
        self.hooks.append(native.u.hook_add(UC_HOOK_CODE, self.observe_angle, begin=at, end=at))

    def leaf_pose(self, u, address, size, data):
        super().leaf_pose(u, address, size, data)
        if self.deltas:
            output = u.reg_read(x.UC_X86_REG_R9)
            p, = struct.unpack("<Q", u.mem_read(output, 8))
            index = self.clips.index(u.reg_read(x.UC_X86_REG_RCX))
            self.native.movement.put(p+60, "B", index in self.deltas)

    def observe_angle(self, u, address, size, data):
        node = u.reg_read(x.UC_X86_REG_RCX)
        self.angles.append((self.names[node], struct.unpack("<i", u.mem_read(node+96, 4))[0]))

    def snapshot(self):
        self.angles.clear()
        row = super().snapshot()
        q = struct.unpack("<4f", self.native.u.mem_read(JOB+256+192, 16))
        return [*row, self.angles.copy(), q]


def arm_jobs(native):
    """Run the actual generation traversal on private arm outputs before blending."""
    for fade, reverse, gated, clone, stack, depth in itertools.product(
            (0, .25), (True, False), (True, False), (True, False), (False, True), (1, 2)):
        groups = [[1, 2], [3, 4]] if depth == 1 else [[-3, 2], [3, 4], [1, 5]]
        tree = dict(groups=groups, states=[0, -1, -2, 0], blendFlags=16, initial=[.25]*len(groups), stayOnEntry=True)
        spec = dict(damping=[.2, .015, -.1], enableLeaf=False, clone=clone, userData=1, dynamic=False,
                    reverse=reverse, twist=True, stack=stack, arms=[[0, 0], [0, 1], [1, 0], [1, 1]])
        if gated:
            spec["gate"] = [7, 8, True]
        events = {1: [1], 4: [8], 5: [7], 7: [1], 8: [8], 9: [7]}
        values = [.25, .6, .3, -1, .2, .9, .8, .2, .75, .9, .5, 1.1, 1.5, .2, -.5, .5]
        frames = [(events.get(i, []), .0625, [v, .2, int(i not in (2, 10)), -1 if i == 6 else 0])
                  for i, v in enumerate(values)]
        yield graph_steps(native, [], frames, [0, .2, .125, .25, 0, 0], seconds=fade, tree=tree, modifiers=spec)


def delta_jobs(native):
    """Twist and damping on additive leaves and on a nested delta output."""
    for reverse, gated, clone, stack, mode in itertools.product((False, True), (False, True),
                                                               (False, True), (False, True), range(4)):
        groups = [[1, 2], [3, 4]] if mode == 0 else [[-3, 2], [3, 4], [1, 5]]
        # A feedback write can overshoot the parameter keys. Keep the
        # absolute base active on both machine roots, even at weight zero.
        tree = dict(groups=groups, states=[0, -1, -2, 0], blendFlags=24, initial=[.25]*len(groups))
        if mode == 3:
            tree["subtract"] = 2
        assets = ([1, 4], [1, 3], [1, 5, 4], [3])[mode]
        spec = dict(damping=[.2, .015, -.1], enableLeaf=False, clone=clone, userData=1, dynamic=False,
                    reverse=reverse, twist=True, stack=stack, arms=[[0, 0], [0, 1], [1, 0], [1, 1]], deltaClips=assets)
        if gated:
            spec["gate"] = [7, 8, True]
        events = {1: [1], 4: [8], 5: [7], 10: [1], 11: [8], 13: [7]}
        frames = [(events.get(i, []), .0625, [v, .2, int(i not in (2, 10)), -1 if i == 6 else 0])
                  for i, v in enumerate([.25, .6, .3, .1, .2, .9, .8, .2, .75, .9, .5, .15, .55, .2, .35, .5])]
        yield graph_steps(native, [], frames, [0, .2, .125, .25, 0, 0], seconds=.25, tree=tree, modifiers=spec)


def shared_jobs(native):
    """Keep both pose paths through the same active clip, with separate wrapper outputs."""
    for reverse, clone, stack, arms in itertools.product(
            (False, True), (False, True), (False, True),
            ([[0, 0], [1, 0]], [[0, 0], [0, 1], [1, 0], [1, 1]])):
        tree = dict(groups=[[1, 2], [3, 2]], states=[0, -1, -2, 0], blendFlags=16,
                    initial=[.25, .25], sharedLeaf=True)
        spec = dict(damping=[.2, .015, -.1], enableLeaf=False, clone=clone, userData=1, dynamic=False,
                    reverse=reverse, twist=True, stack=stack, arms=arms)
        frames = [([1] if i in (1, 9) else [], 1/30, [.35, .2, 1, 0]) for i in range(19)]
        yield graph_steps(native, [], frames, [0, .2, .125, .25], seconds=.25, tree=tree, modifiers=spec)
    for reverse, clone, stack, synchronized in itertools.product((False, True), repeat=4):
        tree = dict(groups=[[1, -3], [3, -3], [2, 5]], states=[0, -1, -2, 0], blendFlags=16,
                    groupFlags={"2": 17 if synchronized else 16}, initial=[.25]*3, sharedGroup=True)
        spec = dict(damping=[.2, .015, -.1], enableLeaf=False, clone=clone, userData=1, dynamic=False,
                    reverse=reverse, twist=True, stack=stack, arms=[[0, 0], [1, 0], [2, 0], [2, 1]])
        frames = [([1] if i in (1, 9) else [], 1/30, [.35, .2, 1, 0]) for i in range(19)]
        yield graph_steps(native, [], frames, [0, .2, .125, .25, 0, .1], seconds=.25, tree=tree, modifiers=spec)
    for reverse, clone, stack, outer in itertools.product((False, True), repeat=4):
        tree = dict(groups=[[1, -3], [3, -3], [2, 5]], states=[0, -1, -2, -1], blendFlags=16,
                    groupFlags={"2": 17}, initial=[.25]*3, returning=True, repeatWrapper=outer)
        spec = dict(damping=[.2, .015, -.1], enableLeaf=False, clone=clone, userData=1, dynamic=False,
                    reverse=reverse, twist=True, stack=stack)
        if not outer:
            spec["arms"] = [[0, 0], [1, 0], [2, 0], [2, 1]]
        frames = [([1] if i in (1, 9, 12) else [], 1/30, [.35, .2, 1, 0]) for i in range(24)]
        yield graph_steps(native, [], frames, [0, .2, .125, .25, 0, .1], seconds=.25, tree=tree, modifiers=spec)


def inner_lists(native):
    native.u.mem_map(JOB, 4096)
    try:
        Tracks(native, [IDENTITY]).output(JOB+256, [IDENTITY]*3)
        for fade, reverse, clone, phase in itertools.product((0, .25), (True, False), (True, False), range(4)):
            spec = dict(damping=[.2, .015, -.1], enableLeaf=False, clone=clone, userData=1, dynamic=False,
                        reverse=reverse, twist=True, innerList=True)
            frames = [([1] if i in (4, 10) else [], .0625, [45-i*3, .2, (i+phase)//2 % 2, 0])
                      for i in range(18)]
            yield graph_steps(native, [], frames, [0, .2, .125, .25], seconds=fade, modifiers=spec)
    finally:
        native.u.mem_unmap(JOB, 4096)


def machines(native):
    native.u.mem_map(JOB, 4096)
    Tracks(native, [IDENTITY]).output(JOB+256, [IDENTITY]*3)
    yield from arm_jobs(native)
    yield from delta_jobs(native)
    yield from shared_jobs(native)
    for fade, reverse, gated, clone, predict, stack in itertools.product(
            (0, .25), (True, False), (True, False), (True, False), (True, False), (False, True)):
        spec = dict(damping=[.2, .015, -.1], enableLeaf=False, clone=clone, userData=1, dynamic=False,
                    reverse=reverse, twist=True, stack=stack)
        if gated:
            spec["gate"] = [7, 8, True]
        events = {2: [8, 7], 4: [1], 6: [1], 9: [8], 11: [7]}
        frames = [(events.get(i, []), .0625, [45 if i < 10 else -45, .2, int(i not in (1, 7)),
                   .03 if predict and i in (0, 5, 12) else 0]) for i in range(16)]
        yield graph_steps(native, [], frames, [0, .2, .125, .25], seconds=fade, modifiers=spec)
    native.u.mem_unmap(JOB, 4096)
