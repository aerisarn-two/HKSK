"""1.7.104 BGSFootIkRaycastInterfaceDB and CachedRaycastData on NPC proxies."""
from contextlib import contextmanager, ExitStack
import struct
from unicorn import UC_HOOK_CODE, UC_PROT_WRITE
from unicorn import x86_const as x
from native_tracks import CHARACTER


@contextmanager
def provider(native, characters=(CHARACTER,), physical=None):
    """Pre-register characters for the same actor. Supply handle resolution,
    world hits and shape-local hits; execute candidate filtering and reduction."""
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1e00000
    db, entry, cached, stub, actor, race, process, mid, controller, proxy, wrapper, phantom, world, tables, group, objects = (
        arena+i for i in (0, 0x100, 0x200, 0x300, 0x400, 0x800, 0xa00, 0xb00, 0x1000, 0x1700, 0x1800,
                          0x1900, 0x2000, 0x2100, 0x2400, 0x3000))

    def read(address, fmt):
        return struct.unpack("<"+fmt, u.mem_read(address, struct.calcsize("<"+fmt)))

    with ExitStack() as stack:
        solid = physical and physical.solid
        if solid:
            group = read(base+0x21a3e00, "Q")[0]
        u.mem_map(arena, 0x10000)
        stack.callback(u.mem_unmap, arena, 0x10000)
        u.mem_map(base+0x3204000, 4096)  # uncontended DB lock
        stack.callback(u.mem_unmap, base+0x3204000, 4096)
        for r, value in ((0x325bb88, db), (0x17c8440, stub), (0x21a3e00, group)):
            stack.callback(put, base+r, "Q", read(base+r, "Q")[0])
            put(base+r, "Q", value)
        u.mem_write(stub, bytes.fromhex("b801000000 c3 31c0 c3 b802000000 c3 c3"))
        put(db, "Q", base+0x18e9d20)
        put(db+0x1c, "I", 1)
        put(db+0x28, "Q", entry+64)
        put(db+0x38, "QQ", entry, cached)
        assert 1 <= len(characters) <= 2
        put(db+0x50, "I", len(characters))
        for i, character in enumerate(characters):
            successor = entry+24 if i+1 < len(characters) else entry+64
            put(entry+24*i, "QIIQ", character, 42, i, successor)
            put(cached+56*i, "QI", base+0x18e9d40, 42)
        put(actor+0x1a, "B", 0x3e)
        put(actor+0xf8, "Q", process)
        put(process+8, "Q", mid)
        put(mid+0x250, "Q", controller)
        put(controller, "Q", base+0x1a89578)
        put(controller+0x340, "Q", proxy)
        put(controller+0x590, "Q", wrapper)
        put(proxy+0x80, "Q", phantom)
        put(phantom, "Q", tables)
        put(phantom+0x18, "Q", wrapper)
        put(phantom+0x40, "b", -32)  # collidable back to its owner at 10CA8D6
        put(wrapper+0x10, "Q", phantom)
        put(world, "Q", tables)
        put(tables+0x30, "Q", stub+9)  # phantom type
        put(tables+0x58, "Q", stub+14)  # candidates already sorted
        put(tables+0x140, "Q", stub+6)  # no lock target
        put(tables+0x198, "Q", stub+14)
        # bhkWorld returned by the controller's +330 subobject.
        put(controller+0x330, "Q", tables+0x180)
        put(tables+0x180+0x140, "Q", stub+16)
        u.mem_write(stub+16, b"\x48\xb8"+struct.pack("<Q", arena+0x4000)+b"\xc3")
        trace = []
        current = {}
        if physical:
            # Share the actor, process, controller, world and sorted
            # candidates with the movement worker, including its tilt probes.
            stack.callback(put, base+0x31df418, "Q", read(base+0x31df418, "Q")[0])
            put(base+0x31df418, "Q", db)
            actor = physical.actor
            phantom, world = physical.scene.phantom, physical.scene.world
            put(phantom+0x18, "Q", read(physical.controller+0x590, "Q")[0])
            put(physical.scene.table+0x30, "Q", stub+9)
            if physical.boxes:
                if not solid:
                    native.call(0x107cbd0, group, limit=120000)
                physical.trace = trace
            else:
                candidate = read(phantom+0x1a0, "Q")[0]
                objects = read(candidate+8, "Q")[0]

        def observe(u, at, size, _):
            if physical and not physical.animating and not physical.boxes:
                return
            r = at-base
            rcx = u.reg_read(x.UC_X86_REG_RCX)
            rdx = u.reg_read(x.UC_X86_REG_RDX)
            if r == 0x54b2ad:
                assert read(rcx, "I")[0] in (42, 43)
                put(actor+0x28, "I", read(actor+0x28, "I")[0]+1 if physical else 2)
                put(rdx, "Q", 0 if current.get("source") == "missing" else actor)
            elif r in (0x1096df3, 0x1054529):
                index = physical.shapes.index(rcx) if solid else (rcx-objects)//(288 if current.get("mixed") else 256)
                ray = u.reg_read(x.UC_X86_REG_R8)
                hit = current["shapes"][index][2]
                trace.append((index, read(ray, "3f4x3f4xI")))
                if current.get("boxes"):
                    assert read(rcx, "Q")[0] == base+{1: 0x19e7178, 4: 0x19e6e00, 7: 0x19e7248}[len(hit)]
                    return  # actual shape virtual, including misses
                put(rdx, "B", hit is not None)
                if hit:
                    put(u.reg_read(x.UC_X86_REG_R9), "5f", *hit[1], 0, hit[0])
            elif r == 0x54b0dd:
                assert rcx == world
                trace.append((-1, read(rdx, "3f4x3f8xI")))
                hit = current["worldHit"]
                if hit:
                    put(rdx+48, "5f", *hit[1], 0, hit[0])
                    put(rdx+48+80, "Q", actor)
            else:
                assert rcx == phantom
                trace.append((-2 if r == 0x1096bd0 else -3, read(rdx, "3f4x3f8xI")))
                return
            u.reg_write(x.UC_X86_REG_RIP, at+size)

        for r in (0x54b2ad, 0x1096df3, 0x54b0dd, 0x1096bd0, 0x10542d0, 0x1054529):
            at = base+r
            hook = u.hook_add(UC_HOOK_CODE, observe, begin=at, end=at)
            stack.callback(u.hook_del, hook)

        def fallback(spec):
            # Supply TESObjectREFR::Get3D, NiAVObject::AsNode and the
            # body's world getter. 1052030 performs the actual tree walk.
            source = spec["source"]
            put(actor, "Q", arena+0x5000)
            put(actor+0x1a, "B", 0x20 if source == "reference" else 0x3e)
            put(actor+0xf8, "Q", 0 if source == "process" else process)
            put(process+8, "Q", 0 if source == "middle" else mid)
            put(mid+0x250, "Q", controller if source == "controller" else 0)
            put(arena+0x5378, "Q", stub+48)
            put(arena+0x5018, "Q", stub)
            put(arena+0x5138, "Q", stub+16)
            nodes = iter(range(arena+0x5400, arena+0x8000, 0x300))

            def install(node):
                if node is None:
                    return 0
                ptr = next(nodes)
                collision, children = node
                put(ptr, "Q", arena+0x5000)
                put(ptr+0x40, "Q", ptr+0x180 if collision is not None else 0)
                put(ptr+0x118, "Q2xH", ptr+0x140, len(children))
                for j, child in enumerate(children):
                    put(ptr+0x140+8*j, "Q", install(child))
                if collision is not None:
                    put(ptr+0x1a0, "Q", ptr+0x200 if collision >= 0 else 0)
                    put(ptr+0x200, "Q", arena+0x5000)
                    put(ptr+0x210, "Q", ptr+0x240 if collision else 0)
                    put(ptr+0x28c, "I", max(collision, 0))
                return ptr

            put(stub+80, "Q", install(spec["root"]))
            u.mem_write(stub+48, b"\x48\xa1"+struct.pack("<Q", stub+80)+b"\xc3")

        def prepare(spec):
            nonlocal objects
            current.clear()
            current.update(spec)
            trace.clear()
            if physical:
                put(read(actor+0x1f8, "Q")[0]+0x108, "I", spec["race"])
                if not physical.boxes:
                    put(phantom+0x4c, "I", spec["filter"])
                    put(objects+0x2c, "I", spec["shapes"][0][0])
                    return
                layer = read(group+0x1d0+43*8, "Q")[0]
                if solid:
                    assert read(phantom+0x4c, "I")[0] == spec["filter"]
                    physical.row["layer43"] = layer
                    return
                physical.row.update(geometry=spec, layer43=layer)
            else:
                put(actor+0x1f8, "Q", race if spec["race"] is not None else 0)
                put(race+0x108, "I", spec["race"] or 0)
                put(arena+0x4430, "Q", world if spec["world"] else 0)
                put(phantom+0x48, "B", 2 if spec["proxy"] else 0)
            put(phantom+0x4c, "I", spec["filter"])
            objects = arena+0x9800
            contacts = arena+0x8000
            assert len(spec["shapes"]) <= 64
            put(phantom+0x1a0, "QI", contacts, len(spec["shapes"]))
            if "source" in spec:
                fallback(spec)
            if "motion" in spec:
                # The rigid controller's +350 points at a character object
                # whose +20 is the hkpRigidBody. Its collidable starts at +20.
                body = phantom
                put(controller, "Q", base+0x1a89bf0)
                put(controller+0x340, "Q8xQ", tables+0x180, proxy)
                put(proxy+0x20, "Q", body)
                put(body+0x40, "b7xB", -32, 1)
                put(body+0x160, "B", spec["motion"])
                put(body+0x90, "QI", contacts, len(spec["shapes"]))
            for j, (mask, transform, data) in enumerate(spec["shapes"]):
                # The capsule's second endpoint extends beyond a box slot.
                shape = objects+(288 if spec.get("mixed") else 256)*j
                put(contacts+8+16*j, "Q", shape+32)
                if "motion" in spec:
                    agent = arena+0x8500+64*j
                    put(contacts+16*j, "Q", agent)
                    pair = (body+32, shape+32)
                    put(agent+24, "QQ", *(pair if j%2 else pair[::-1]))
                    put(shape+32+0x24, "I", spec["keys"][j])
                geometry = shape+192
                if spec.get("mixed") and len(data) == 7:
                    put(geometry, "Q16xI4xf12x3f4x3f", base+0x19e7248, 5, data[6], *data[:6])
                elif spec.get("mixed") and len(data) == 1:
                    put(geometry, "Q16xI4xf", base+0x19e7178, 1, data[0])
                elif spec.get("boxes"):
                    put(geometry, "Q16xI4xf12x3f", base+0x19e6e00, 4, data[3], *data[:3])
                else:
                    put(geometry, "Q", tables)
                put(shape+32, "Q8xQ", 0 if spec.get("missing") == j else geometry, shape+128)
                put(shape+32+0x2c, "I", mask)
                put(shape+128, "16f", *(v for i in range(4) for v in (*transform[3*i:3*i+3], 0)))

        yield prepare, trace, cached, read


def collision_filters(native):
    """Run the actual bhkCollisionFilter initializer, setters and both
    unkeyed dispatches. A failed handle lookup still writes CUSTOMPICK1."""
    import random
    rng = random.Random(0x107c870)
    put = native.movement.put
    with provider(native) as (prepare, trace, cached, read):
        group = read(native.base+0x21a3e00, "Q")[0]
        a, b, result = group+0x500, group+0x580, group+0x600
        native.call(0x107cbd0, group, limit=120000)

        def batch(op, queries):
            rows = []
            for source, target in queries:
                put(a+0x24, "I4xI", source, source)
                put(b+0x2c, "I", target)
                if len(rows) % 2:
                    native.call(0x107c570, group+0x10, result, a, b)
                else:
                    native.call(0x107c6f0, group+0x28, result, a, b)
                rows.append([source, target, read(result, "B")[0]])
            return dict(op=op, layers=read(group+0x1d0, "47Q"), queries=rows)

        yield batch([], ((0x10000 | i, 0x20000 | j) for i in range(47) for j in range(47)))
        # Include every part combination on BIPED, DEADBIP and BIPED NO CC,
        # even pairs initially disabled by the layer table.
        for i in (8, 32, 33):
            for j in (8, 32, 33):
                native.call(0x107cae0, group, i, j, 1)
                yield batch(["pair", i, j, 1], ((0x90000 | x << 8 | i, 0x90000 | y << 8 | j)
                                                 for x in range(32) for y in range(32)))
        for k in range(96):
            layer = (30, 43, 44, rng.randrange(47))[k//4 % 4]
            mask = (0, 0xffffffffffffffff, rng.getrandbits(64))[k//4 % 3]
            if k%4 == 0:
                native.call(0x107cb70, group, layer, mask)
                op = ["layer", layer, mask]
            elif k%4 == 1:
                other = rng.randrange(47)
                native.call(0x107cae0, group, layer, other, k//4 % 2)
                op = ["pair", layer, other, k//4 % 2]
            elif k%4 == 2:
                put(group+0x3d0, "Q", mask)
                op = ["controller", mask]
            else:
                spec = scene(k)
                spec.update(source="missing", root=None)
                prepare(spec)
                put(native.stack+40, "QQ", result+16, result+32)
                native.call(0x54af00, cached, result, result+48, result+64)
                assert not trace and not read(result, "B")[0]
                op = ["foot"]
            queries = []
            for n in range(160):
                x, y = rng.randrange(32), rng.randrange(32)
                other = rng.choice((30, 1, 8, 32, 33, 43, 44, rng.randrange(47)))
                if n%5 == 0:
                    x = 31
                if n%5 == 1:
                    y = (x+1) % 32
                group_a, group_b = ((1, 2), (1, 1), (0, 3), (2, 0), (1, 1), (1, 2))[n%6]
                flags = rng.choice((0, 0x8000, 0x4000, 0xa080))
                left = group_a << 16 | flags | x << 8 | layer
                right = group_b << 16 | rng.choice((flags, 0x8000, 0)) | y << 8 | other
                queries.extend(((left, right), (right, left)))
            yield batch(op, queries)


def scene(k):
    basis = [(1, 0, 0, 0, 1, 0, 0, 0, 1), (.6, .8, 0, -.8, .6, 0, 0, 0, 1),
             (1, 0, 0, 0, .8, .6, 0, -.6, .8)]
    source = (0, 12, 0x8abc)[k//5 % 3]
    masks = (1, 2, 3, 13, 17, 32, 0, 30, 43, 44, 46, 0x4001, k%47)
    hits = (None, (.375, (2, 1, 3)), (.375, (0, 0, 1)), (.25, (0, 0, -1)),
            (.75, (-2, 1, .2)), (.5, (0, 3, 0)), (.875, (.3, -.6, .8)))
    shapes = []
    for j in range(5):
        target = (0, source, 21, 0x8abc)[(j+k//7) % 4]
        mask = target << 16 | masks[(k+5*j) % len(masks)]
        shapes.append((mask, (*basis[(k+j)%3], k*.123, -j*.75, .125), hits[(k+3*j)%7]))
    return dict(race=(None, 0, 0x20000, 0x40000, 0xffffffff)[k % 5], world=k%11 != 3,
                proxy=k%13 != 5, filter=source << 16 | 0x40ab, shapes=shapes, worldHit=hits[k%7])


def rigid_scene(k):
    spec = scene(k)
    count = k%16 if k//16 % 2 else 5
    spec.update(proxy=False, motion=(1, 4, 5)[k % 3], missing=k//3 % 17,
                keys=[(k*7+3*j)%4 + (0x80000000 if j%5 == 2 else 0) for j in range(count)])
    spec["shapes"] = (spec["shapes"]*3)[:count]
    if k%4 == 1:
        # Equal fractions with different normals expose the traversal order.
        spec["shapes"] = [(1, t, (.375, (j+1, 0, 1))) for j, (_, t, _) in enumerate(spec["shapes"])]
    return spec


def box_scene(k, rigid):
    """Local contacts only. Include both sides of the 20-entry inline
    boundary and the 40-entry minimum heap capacity in C03870."""
    spec = scene(k)
    count = (19, 20, 21, 40, 41)[k//7 % 5] if rigid and k%7 == 0 else 5
    shapes = []
    for j in range(count):
        mask, matrix, _ = spec["shapes"][j%5]
        height = ((j*3+k)%7-3)*.035
        center = ((j%3-1)*.125, (j%2-.5)*.25, height-.06)
        shapes.append((mask if j or k%4 else 1, (*matrix[:9], *center),
                       (.125+.08*(j%3), .25, .05, (k+j)%4*.005)))
    spec.update(race=0, world=True, proxy=not rigid, boxes=True, shapes=shapes)
    if rigid:
        spec.update(motion=(1, 4, 5)[k % 3], missing=k//3 % 9,
                    keys=[(k*7+3*j)%4 + (0x80000000 if j%5 == 2 else 0) for j in range(count)])
    return spec


def tilt_scene(k, rigid):
    spec = box_scene(k, rigid)
    # Include groups which reject every candidate and groups whose
    # decisions change after CUSTOMPICK1 is rewritten by a foot probe.
    word = (0, 12, 0x8abc)[k//5 % 3] << 16 | 30
    spec["filter"] = word | (0, 0, 0x4000, 0x8000, 0x1f00, 0, 0)[k%7]
    spec["shapes"][0] = (21 << 16 | (43 if k%2 else 1),
                         (1,0,0, 0,1,0, 0,0,1, 0,0,-.125), (.75, .75, .10, .025))
    return spec


def mixed_scene(k, rigid, tilt=False):
    spec = tilt_scene(k, rigid) if tilt else box_scene(k, rigid)
    spec["mixed"] = True
    for j, (mask, frame, data) in enumerate(spec["shapes"]):
        radius = (.125, .225, .3125)[(k//3+j)%3]
        kind = (k+j)%3
        if kind == 0:
            data = (radius,)
        elif kind == 1:
            axis = ((0,0,.25), (0,.25,0), (.25,0,0), (.125,-.25,.1875))[k//7%4]
            data = (*axis, *(-v for v in axis), radius)
        spec["shapes"][j] = (mask, frame, data)
    return spec


def mixed_casts(native):
    for rigid in (False, True):
        yield from casts(native, lambda k: mixed_scene(k, rigid))


def tilt_rays(native, mixed=False):
    """10CA760 with bit 18 set, including the actual controller getter,
    local route and height reconstruction on a miss."""
    for rigid in (False, True):
        with provider(native) as (prepare, trace, cached, read):
            db = read(native.base+0x325bb88, "Q")[0]
            group, controller, orient = db+0x2400, db+0x1000, db+0x2900
            native.call(0x107cbd0, group, limit=120000)
            put = native.movement.put
            put(controller+0x218, "I", 1 << 18)
            for k in range(480):
                spec = mixed_scene(k, rigid, True) if mixed else tilt_scene(k, rigid)
                prepare(spec)
                mask = (0, 2, 1 << 30)[k//3 % 3]
                put(group+0x3d0, "Q", mask)
                i = k%4
                p = orient+16*(i+1)
                put(p, "4f", (k%13-6)*.07, (k%9-4)*.06, (.625, 1.5, 2.75, .05)[k//4%4], 0)
                native.call(0x10ca760, orient, controller, i, orient+96, limit=200000)
                assert trace[0][0] == (-3 if rigid else -2)
                yield dict(scene=spec, mask=mask, calls=trace.copy(),
                           start=read(p, "3f"), end=read(orient+96, "3f"))


def phantom_contacts(native):
    """Actual hkpCachingShapePhantom overlap mutation, membership, dirty
    sort and ray dispatch. Supply listener decisions and a null agent factory."""
    import random
    rng = random.Random(0xb66660)
    u, put = native.u, native.movement.put
    with provider(native) as (prepare, trace, cached, read):
        db = read(native.base+0x325bb88, "Q")[0]
        group, phantom, controller, ptr = (db+i for i in (0x2400, 0x1900, 0x1000, 0x2900))
        world, dispatcher, listener = db+0x6800, db+0x5000, db+0x3800
        array, objects = db+0x8000, db+0x9800
        put(phantom, "Q", native.base+0x19f4688)
        put(phantom+0x10, "Q", world)
        put(phantom+0x20, "Q", db+0x3200)
        put(db+0x3218, "I", 5)
        put(world+0xc8, "Q", db+0x3000)
        put(db+0x3000, "Q", dispatcher)
        put(dispatcher+0xab0, "Q", db+0x306)  # factory returns null
        put(controller+0x218, "I", 1 << 18)
        put(phantom+0xd0, "QI", listener, 1)
        put(listener, "QQQQ", listener+8, listener+16, listener+64, listener+80)
        # Listener records the removal's wasAdded byte or vetoes an add.
        u.mem_write(listener+64, bytes.fromhex("8b4120 894210 c3"))
        u.mem_write(listener+80, bytes.fromhex("8a4210 884121 c3"))
        for seed in range(32):
            native.call(0x107cbd0, group, limit=120000)
            spec = tilt_scene(seed, False)
            spec["shapes"] *= 5
            spec.update(missing=24, filter=0x1001e)
            # Equal fractions with different normals expose equal-key swaps.
            if seed%2:
                spec["boxes"] = False
                spec["shapes"] = [(1, t, (.375, (j+1, 0, 1))) for j, (_, t, _) in enumerate(spec["shapes"])]
            prepare(spec)
            keys = [rng.choice((0, 0xffffffff, 7, 7, 0x80000000, 3)) for _ in spec["shapes"]]
            for j, key in enumerate(keys):
                put(objects+256*j+32+0x24, "I", key)
            put(phantom+0x1a0, "QiiB", array, 0, 64, 0)
            ops = []
            for step in range(-4, 96):
                trace.clear()
                if step < 0:
                    op, j = ("add", "tilt", "remove", "foot")[step+4], 0
                elif step < 26:
                    op, j = "add", step%25
                elif step < 32:
                    op, j = ("foot", "foot", "remove", "veto", "tilt", "remove")[step-26], 0
                else:
                    j = rng.randrange(25)
                    op = rng.choice(("add", "remove", "remove", "foot", "tilt", "sort", "add"))
                    if op == "add" and step%3 == 0:
                        op = "veto"
                collidable = objects+256*j+32
                put(listener+40, "I", int(op == "veto"))
                put(listener+41, "B", 2 if op == "remove" else 0)
                hit = None
                if op in ("add", "veto"):
                    native.call(0xb66850, phantom, collidable)
                elif op == "remove":
                    native.call(0xb66a50, phantom, collidable)
                    hit = read(listener+41, "B")[0]
                elif op == "sort":
                    native.call(0xb66660, phantom)
                elif op == "foot":
                    put(ptr, "8f", 0, 0, 24, 0, 0, 0, -16, 0)
                    put(native.stack+40, "QQ", ptr+48, ptr+64)
                    native.call(0x54af00, cached, ptr+32, ptr, ptr+16, limit=200000)
                    if read(ptr+32, "B")[0]:
                        hit = read(ptr+48, "f12x3f")
                else:
                    put(ptr+16, "4f", 0, 0, .75, 0)
                    native.call(0x10ca760, ptr, controller, 0, ptr+96, limit=200000)
                    hit = read(ptr+104, "f")[0]
                native.call(0xb66bd0, phantom, ptr+112, collidable)
                n = read(phantom+0x1a8, "i")[0]
                assert 0 <= n <= 64
                order = [(read(array+16*i+8, "Q")[0]-objects-32)//256 for i in range(n)]
                ops.append([op, j, hit, read(ptr+112, "B")[0], read(phantom+0x1b0, "B")[0], order, trace.copy()])
            yield dict(scene=spec, keys=keys, ops=ops)


def box_rays(native):
    """Direct local B37200 segments. Include coincident faces, starts and
    ends on the shell, zero length, and corner entries of mixed sign."""
    import itertools
    import random
    u, put = native.u, native.movement.put
    box = 0x1e00000
    u.mem_map(box, 4096)
    try:
        rng = random.Random(0xb37200)
        points = list(itertools.product((-2, -1, 0, 1, 2), repeat=3))
        for i in range(4096):
            if i < 2048:
                shape = (.875, .875, .875, .125)
                start = points[i%len(points)]
                end = ((0, 0, 0), tuple(-x for x in start), start, rng.choice(points))[i//len(points)%4]
            else:
                shape = tuple(rng.uniform(.01, 1) for _ in range(4))
                start, end = [tuple(rng.uniform(-2, 2) for _ in range(3)) for _ in range(2)]
            put(box, "Q16xI4xf12x3f", native.base+0x19e6e00, 4, shape[3], *shape[:3])
            put(box+128, "8f", *start, 0, *end, 0)
            put(box+272, "f", 1)
            put(box+320, "I", 0)
            native.call(0xb37200, box, box+64, box+128, box+256)
            hit = struct.unpack("<3f4xf", u.mem_read(box+256, 20)) if u.mem_read(box+64, 1)[0] else None
            yield [shape, start, end, hit]
    finally:
        u.mem_unmap(box, 4096)


def round_rays(native):
    """Local shape calls sharing the B3AF00 sphere and capsule cap test."""
    import random
    u, put = native.u, native.movement.put
    shape = 0x1e00000
    result, ray, output = shape+96, shape+128, shape+256
    rng = random.Random(0xb3b8f0)
    u.mem_map(shape, 4096)
    try:
        for capsule in (False, True):
            for i in range(8192):
                radius = (.25, .5, .125, 1)[i//16%4]
                a = (0, 0, -.75)
                b = (0, 0, .75)
                limit = (1, .5, .875, 1)[i//64%4]
                z = (-1, -.75, -.25, 0, .75, .875, 1, 1.5)[i//256%8]
                if i < 2048:
                    start = ((radius,0,z), (0,0,z), (2,0,z), (2,radius,z))[i%4]
                    end = ((-2,0,z), start, (0,0,0), (0,0,-2))[i//4%4]
                else:
                    def vector(scale):
                        return tuple(rng.uniform(-scale, scale) for _ in range(3))
                    start = vector((2, 4, 25, 250)[i%4])
                    end = vector(1) if i%5 == 0 else tuple(-v+e for v,e in zip(start, vector(radius)))
                    if capsule:
                        a, b = vector(.75), vector(.75)
                        if i%8 == 1:  # exactly parallel to the shaft
                            start = (a[0], a[1], a[2]+2)
                            end = tuple(v+2*(w-x) for v,w,x in zip(start,b,a))
                if capsule:
                    put(ray, "8f", *a, 0, *b, 0)
                    native.call(0xb3b6e0, shape, ray, ray+16, xmm3=radius)
                else:
                    native.call(0xb3a8f0, shape, xmm1=radius)
                put(ray, "8f", *start, 0, *end, 0)
                put(output+16, "fi8xI", limit, -1, 123)
                put(output+64, "I", 0)
                native.call(0xb3b8f0 if capsule else 0xb3a9f0, shape, result, ray, output)
                hit = None
                if u.mem_read(result, 1)[0]:
                    hit = struct.unpack("<3f4xfi", u.mem_read(output, 24))
                    assert u.mem_read(output+32, 4) == b"\xff"*4
                yield [(*a, *b, radius) if capsule else [radius], start, end, limit, hit]
    finally:
        u.mem_unmap(shape, 4096)


def fallback_scene(k):
    spec = scene(k)
    a, b = [0x12340001, []], [0x8abc0002, []]
    roots = [None, [None, []], a, [None, [None, [None, [b]], a]],
             [None, [[-1, []], a]], [0, [a]], [0x32100003, [b]], [None, [[None, []], a, b]]]
    spec.update(source=("controller", "process", "middle", "detached", "reference", "missing")[k%6],
                root=roots[k//6 % len(roots)])
    return spec


def casts(native, cases=scene):
    u, put = native.u, native.movement.put
    with provider(native) as (prepare, trace, cached, read):
        db = read(native.base+0x325bb88, "Q")[0]
        ptr = db+0x2900
        for k in range(720):
            spec = cases(k)
            prepare(spec)
            native.call(0x54ac90, db, CHARACTER)
            assert u.reg_read(x.UC_X86_REG_RAX) == cached
            if spec.get("mixed"):
                put(ptr, "8f", k%33-16, k%27-13, 35, 0, 7-k%15, 13-k%27, -32, 0)
            else:
                put(ptr, "8f", k*.35, 41, 28, 0, -k*.123, 42, -18, 0)
            mask = (None, 34, 0x80000003)[k%3]
            if mask is None:
                put(native.stack+40, "QQ", ptr+48, ptr+64)
            else:
                put(native.stack+40, "QQQ", mask, ptr+48, ptr+64)
            native.call(0x54af00 if mask is None else 0x54b1e0, cached, ptr+32, ptr, ptr+16)
            hit = read(ptr+48, "f12x3f") if read(ptr+32, "B")[0] else None
            if "source" in spec:
                spec["resolved"] = read(cached+0x28, "IB")
            assert read(db+0x2400+0x1d0+43*8, "Q")[0] == 0x10002200e
            yield dict(**spec, ray=read(ptr, "3f4x3f"), mask=mask, trace=trace.copy(), hit=hit,
                       latched=read(cached+0x30, "B")[0])
            if k%4 == 3:
                native.call(0x54b530, cached)


def registry(native):
    """Run the real database constructor, registration, lookup, reset and
    removal with two reference handles. Each manager may have several graphs."""
    u, put, base = native.u, native.movement.put, native.base
    with ExitStack() as stack:
        prepare, _, _, read = stack.enter_context(provider(native))
        arena = read(base+0x325bb88, "Q")[0]
        actor, stub, tables = arena+0x400, arena+0x300, arena+0x5000
        manager, array, out = arena+0x5400, arena+0x5600, arena+0x5900
        db = base+0x32047e0
        for r in (0x369a000, 0xcde000):
            page = base+r
            if not any(lo <= page <= hi for lo, hi, _ in u.mem_regions()):
                u.mem_map(page, 4096)
                stack.callback(u.mem_unmap, page, 4096)
                if r == 0x369a000:
                    put(page+0xc98, "I", 2)
        assert read(base+0x369ac98, "I")[0] == 2 and not read(base+0x369a278, "I")[0]
        for page in (base+0x31df000, base+0x325b000):
            old = next(p for lo, hi, p in u.mem_regions() if lo <= page <= hi)
            stack.callback(u.mem_protect, page, 4096, old)
            u.mem_protect(page, 4096, old | UC_PROT_WRITE)
        stack.callback(put, base+0x31df418, "Q", read(base+0x31df418, "Q")[0])
        put(base+0x31df418, "Q", 0)
        stack.callback(u.reg_write, x.UC_X86_REG_GS_BASE, u.reg_read(x.UC_X86_REG_GS_BASE))
        u.reg_write(x.UC_X86_REG_GS_BASE, arena+0x6000)
        put(arena+0x6058, "Q", arena+0x6100)
        put(arena+0x6100, "Q", arena+0x6200)
        put(actor+0x38, "Q", tables)
        put(actor+0x28, "I", 2)
        put(tables+0x10, "Q", stub+64)
        put(tables+0x90, "Q", stub+80)
        put(manager+0x40, "I4xQ", 72, array)
        put(manager+8, "I", 2)
        put(out+16, "Q", manager)
        u.mem_write(stub+64, b"\xc3")
        u.mem_write(stub+80, b"\xc3")
        heap = 0x1e10000
        u.mem_map(heap, 0x10000)
        stack.callback(u.mem_unmap, heap, 0x10000)
        cursor = heap
        allocations = {}
        reads, refreshes = [], []

        def service(u, at, size, _):
            nonlocal cursor
            rcx = u.reg_read(x.UC_X86_REG_RCX)
            rdx = u.reg_read(x.UC_X86_REG_RDX)
            result = 0
            if at == base+0xcde250:
                assert 0 < rdx <= 11200 and cursor+rdx <= heap+0x10000
                allocations[cursor] = rdx
                result = cursor
                cursor += (rdx+15) & ~15
            elif at == base+0xcde6a0:
                del allocations[rdx]
            elif at == base+0x17e640:
                assert rdx == actor
                put(rcx, "I", handle)
                result = rcx
            elif at == base+0x54b280:
                refreshes.append(read(rdx, "I")[0])
                return
            elif at == stub+64:
                assert rcx == actor+0x38
                if attached:
                    put(manager+8, "I", read(manager+8, "I")[0]+1)
                    put(rdx, "Q", manager)
                    result = 1
            else:
                assert rcx == actor+0x38
                key = (rdx-base-0x32047c0)//8
                reads.append(key)
                if words[key] is not None:
                    put(u.reg_read(x.UC_X86_REG_R8), "B", words[key])
                    result = 1
            u.reg_write(x.UC_X86_REG_RAX, result)
            u.reg_write(x.UC_X86_REG_RIP, stub+14)

        for at in (stub+64, stub+80, base+0x17e640, base+0x54b280, base+0xcde250, base+0xcde6a0):
            hook = u.hook_add(UC_HOOK_CODE, service, begin=at, end=at)
            stack.callback(u.hook_del, hook)
        native.call(0x54a6e0)
        assert read(base+0x325bb88, "Q")[0] == db
        assert read(db+0x1c, "I")[0] == 64 and read(db+0x50, "I")[0] == 50
        graphs = [0x1e30000+0x300*i for i in range(72)]
        for kind, handle, ids, words, attached in registration_steps():
            reads.clear()
            refreshes.clear()
            put(manager+0x50, "I", len(ids))
            for j, index in enumerate(ids):
                put(array+8*j, "Q", 0 if index < 0 else graphs[index])
            extra = {}
            if kind in ("register", "dirty", "write", "read"):
                if kind == "read":
                    put(out, "3B", 2, 2, 2)
                    put(native.stack+40, "Q", out+2)
                    native.call(0x54a9f0, db, actor, out, out+1)
                    extra["result"] = read(out, "3B")
                else:
                    native.call({"register": 0x54a2a0, "dirty": 0x54a560, "write": 0x54a860}[kind],
                                db, actor, limit=500000)
            elif kind == "remove":
                native.call(0x54a420, db, out+16, limit=500000)
            elif kind == "clear":
                native.call(0x54aba0, db)
            elif kind in ("lookup", "cast"):
                native.call(0x54ac90, db, graphs[ids[0]]+0xc0)
                caster = u.reg_read(x.UC_X86_REG_RAX)
                extra["slot"] = (caster-read(db+0x40, "Q")[0])//56 if caster else None
                if kind == "cast" and caster:
                    prepare(dict(scene(0), race=0x20000, worldHit=(.5, (0, 0, 1)) if words[0] else None))
                    put(out+64, "8f", 0, 0, 10, 0, 0, 0, -10, 0)
                    put(native.stack+40, "QQ", out+112, out+128)
                    native.call(0x54af00, caster, out+96, out+64, out+80)
                    assert read(out+96, "B")[0] == words[0]
            else:
                raise ValueError(kind)
            count = read(db+0x50, "I")[0]
            slots = read(db+0x40, "Q")[0]
            assert read(manager+8, "I")[0] == 2
            put(out, "B", 2)
            native.call(0x54abe0, db, actor, out)
            found = u.reg_read(x.UC_X86_REG_AL)
            assert found or read(out, "B")[0] == 2
            def slot(i):
                owner, dirty, free, *flags = read(slots+56*i+8, "I33x5B")
                return [None if free else owner, dirty, *flags]

            yield dict(kind=kind, handle=handle, ids=ids, words=words, attached=attached,
                       active=read(db+0x1c, "I")[0]-read(db+0x20, "I")[0],
                       slots=[slot(i) for i in range(count)],
                       preserve=read(out, "B")[0] if found else None, reads=reads.copy(),
                       refresh=refreshes.copy(), **extra)


def registration_steps():
    def op(name, ids=(), handle=42, flags=(0, 0, 0), attached=True):
        return name, handle, ids, flags, attached
    yield op("register", [0, -1, 1], attached=False)
    yield op("lookup", [0])
    yield op("register", [0, -1, 1, 0, 2])
    yield op("register", [0, 2], 43)
    yield op("write", [0, 1], flags=(1, 1, 1))
    yield op("cast", [1], flags=(1, 0, 0))
    yield op("lookup", [0])
    yield op("cast", [0])
    yield op("read", [1, 0])
    yield op("read", [0, 1])
    yield op("dirty", [0, 2])
    yield op("lookup", [0])
    yield op("remove", [1, 2])
    yield op("clear")
    yield op("register", [3], 43)
    yield op("lookup", [3], 43)
    yield op("read", [3], 43)
    yield op("write", [0, 3], flags=(1, 0, 1))
    yield op("register", list(range(4, 72)))
    for i in range(71, 3, -1):
        yield op("lookup", [i])
    import random
    rnd = random.Random(32742)
    for i in range(512):
        name = rnd.choice(("cast", "lookup", "register", "remove", "write", "read", "dirty", "clear"))
        count = 1 if name in ("cast", "lookup") else rnd.randrange(1, 7)
        ids = [rnd.randrange(72) for _ in range(count)]
        words = [rnd.choice((0, 1, None)) for _ in range(3)] if name == "write" else [i%2, 0, 0]
        yield op(name, ids, 42+i%2, words, i%11 != 0)
