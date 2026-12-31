"""1.7.104 BGSFootIkRaycastInterfaceDB and CachedRaycastData on NPC proxies."""
from contextlib import contextmanager, ExitStack
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_tracks import CHARACTER


@contextmanager
def provider(native, characters=(CHARACTER,)):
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
        u.mem_map(arena, 0x8000)
        stack.callback(u.mem_unmap, arena, 0x8000)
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

        def observe(u, at, size, _):
            r = at-base
            rcx = u.reg_read(x.UC_X86_REG_RCX)
            rdx = u.reg_read(x.UC_X86_REG_RDX)
            if r == 0x54b2ad:
                assert read(rcx, "I")[0] == 42
                put(actor+0x28, "I", 2)
                put(rdx, "Q", 0 if current.get("source") == "missing" else actor)
            elif r in (0x1096df3, 0x1054529):
                index = (rcx-objects)//256
                ray = u.reg_read(x.UC_X86_REG_R8)
                hit = current["shapes"][index][2]
                trace.append((index, read(ray, "3f4x3f4xI")))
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
            current.update(spec)
            trace.clear()
            put(actor+0x1f8, "Q", race if spec["race"] is not None else 0)
            put(race+0x108, "I", spec["race"] or 0)
            put(arena+0x4430, "Q", world if spec["world"] else 0)
            put(phantom+0x48, "B", 2 if spec["proxy"] else 0)
            put(phantom+0x4c, "I", spec["filter"])
            put(phantom+0x1a0, "QI", arena+0x2800, len(spec["shapes"]))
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
                put(body+0x90, "QI", arena+0x2800, len(spec["shapes"]))
            for j, (mask, transform, _) in enumerate(spec["shapes"]):
                shape = objects+256*j
                put(arena+0x2808+16*j, "Q", shape+32)
                if "motion" in spec:
                    agent = arena+0x2a00+64*j
                    put(arena+0x2800+16*j, "Q", agent)
                    pair = (body+32, shape+32)
                    put(agent+24, "QQ", *(pair if j%2 else pair[::-1]))
                    put(shape+32+0x24, "I", spec["keys"][j])
                put(shape, "Q", tables)
                put(shape+32, "Q8xQ", 0 if spec.get("missing") == j else shape, shape+128)
                put(shape+32+0x2c, "I", mask)
                put(shape+128, "16f", *(v for i in range(4) for v in (*transform[3*i:3*i+3], 0)))

        yield prepare, trace, cached, read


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
