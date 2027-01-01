"""Character proxy collision and support on the 1.7.104 image."""
import itertools
import math
import random
import struct
from contextlib import contextmanager, ExitStack
from types import SimpleNamespace
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x


ZERO = (0, 0, 0)
UP = (0, 0, 1)


def planes():
    """Normal, offset, surface velocity, static/up/down/dynamic friction, priority."""
    normals = [UP, (1, 0, 0), (0, 1, 0), (.6, 0, .8), (0, -.8, .6), (-.8, 0, .6)]
    friction = [(0, 0, 0, 1), (.5, 0, 0, .25), (.25, 1, .5, 0), (0, .25, 1, .8)]
    for dt, minimum, velocity in itertools.product((.0001, .000101, .125), (0, .125), (UP, (3, -4, -2))):
        yield ZERO, velocity, dt, minimum, 10, []
    for normal, velocity, speed, coeff in itertools.product(normals, ((1, 0, -2), (-1, -3, -2),
            (-4, -1, 2), (0, 0, -1)), (ZERO, (.125, 1.5, 2)), friction):
        for offset in (-.1, 0, .0625, .25):
            yield ZERO, velocity, .125, .125, 10, [(*normal, offset, *speed, *coeff, 1)]
    for count, speed, limit in itertools.product((2, 3, 4), (0, 1), (.25, 20)):
        contacts = [(*n, 0, *(speed*j for j in n), 0, 0, 0, 1, i)
                    for i, n in enumerate(normals[:count])]
        if count == 4:
            contacts[-1] = (0, 0, -1, .01, 0, 0, -2, 0, 0, 0, 1, 3)
        yield ZERO, (-1, -2, -3), .125, .125, limit, contacts
    rng = random.Random(64909)
    def vector():
        return tuple(rng.uniform(-3, 3) for _ in range(3))
    for i in range(1800):
        rows = []
        for j in range(2 + i % 5):
            v = vector()
            n = tuple(a/math.hypot(*v) for a in v) if i % 3 else rng.choice(normals)
            rows.append((*n, rng.choice((0, 0, .025, -.01)), *vector(),
                         *rng.choice(friction), rng.randrange(3)))
        yield (ZERO if i % 2 else tuple(a*.01 for a in vector())), vector(), .1, \
            rng.choice((0, .03, .1, .1)), rng.choice((1, 20)), rows


def simplex(native):
    u, put = native.u, native.movement.put
    arg, out, constraints, hits = 0x1801000, 0x1801100, 0x1801200, 0x1801600
    u.mem_map(arg, 4096)
    counts = []
    def active(u, address, size, _):
        counts.append(u.reg_read(x.UC_X86_REG_R8))
    hook = u.hook_add(UC_HOOK_CODE, active, begin=native.base+0xc2d256, end=native.base+0xc2d256)
    try:
        for position, velocity, dt, minimum, limit, rows in planes():
            counts.clear()
            put(arg, "18fQi", *position, 0, *velocity, 0, limit, limit, limit, 0, *UP, 0,
                dt, minimum, constraints, len(rows))
            for i, row in enumerate(rows):
                put(constraints+64*i, "12fi", *row[:7], 0, *row[7:])
            put(out+40, "Q", hits)
            native.call(0xc2cf30, arg, out, limit=500000)
            values = struct.unpack("<9f", u.mem_read(out, 36))
            contacts = list(struct.iter_unpack("<B3xffi", u.mem_read(hits, 16*len(rows)))) if rows else []
            yield dict(position=position, velocity=velocity, dt=dt, minimum=minimum, limit=limit,
                       planes=rows, result=values[:3]+values[4:7]+values[8:], contacts=contacts, counts=counts.copy())
    finally:
        u.hook_del(hook)
        u.mem_unmap(arg, 4096)


def stairs(native):
    """Run the registered material callback with a synthetic one-bucket MATT table."""
    yield from with_materials(native, manifold(native, materials=True))


def quadruped(native):
    yield from with_materials(native, integration(native, multiple=True, rotating=True, quad=True))


def with_materials(native, cases):
    u, base, put = native.u, native.base, native.movement.put
    records = 0x1810000
    u.mem_map(records, 4096)
    saved = [(base+at, bytes(u.mem_read(base+at, size))) for at, size in
             ((0x3337660, 8), (0x207e29c, 4), (0x207e2a8, 8), (0x207e2b8, 8))]
    try:
        assert bytes(u.mem_read(base+0x3fd79f, 7)) == bytes.fromhex("488d0d0a50f2ff")
        assert bytes(u.mem_read(base+0x10542a0, 8)) == bytes.fromhex("48890db9332e02c3")
        put(base+0x3337660, "Q", base+0x3227b0)
        put(base+0x207e29c, "I", 1)
        put(base+0x207e2a8, "Q", records+48)
        put(base+0x207e2b8, "Q", records)
        for i, mat in enumerate((3741512247, 899511101)):
            form = records+0x100+i*0x100
            put(records+i*24, "I4xQQ", mat, form, records+(i+1)*24)
            put(form+0x44, "I", 2+i)
        yield from cases
    finally:
        for at, data in saved:
            u.mem_write(at, data)
        u.mem_unmap(records, 4096)


def manifold(native, materials=False):
    """1098E90 with a supplied manifold, optional real step and material checks."""
    from native_jump import movement_settings
    movement_settings(native)
    u, base, put = native.u, native.base, native.movement.put
    gs = u.reg_read(x.UC_X86_REG_GS_BASE)
    arena = 0x1800000
    u.mem_map(arena, 0x6000)
    tls = base+0x369a000
    own_tls = not any(lo <= tls <= hi for lo, hi, _ in u.mem_regions())
    if own_tls:
        u.mem_map(tls, 4096)
    hooks = []
    try:
        assert u.mem_read(tls+0x278, 4) == bytes(4)
        u.reg_write(x.UC_X86_REG_GS_BASE, arena)
        put(arena+0x58, "QQ", arena+0x60, arena)
        controller, proxy, points, bodies = arena+0x1010, arena+0x2000, arena+0x2400, arena+0x3000
        orient, table, stub = arena+0x1800, arena+0x1900, arena+0x1c00
        put(controller-16, "Q8xQ", base+0x1a89540, base+0x1a89578)
        put(controller+0x330, "Q8xQ", table, proxy)
        put(controller+0x190, "Q", orient)
        put(orient, "Q", table)
        put(table+0x48, "Q", stub)
        put(table+0x138, "Q", stub)
        u.mem_write(stub, b"\x31\xc0\xc3")
        put(proxy, "Q", base+0x1a96970)
        put(proxy+0x90, "4f", *UP, 0)
        put(proxy+0xb4, "if", 4, 20)
        put(proxy+0xc8, "QiiQ", proxy+0x100, 1, 1, 0)
        put(proxy+0x100, "Q", controller-16)
        put(controller+0x304, "I", 1)
        if materials:
            phantom, capsule = arena+0x2800, arena+0x2a00
            put(controller+0x590, "Q", arena+0x2b00)
            put(arena+0x2b10, "Q", phantom)
            put(proxy+0x80, "Q", phantom)
            put(phantom+0x20, "Q8xQ8xb7xB", capsule, phantom+0xf0, -32, 2)
            put(phantom+0xf0, "16f", 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0)
            put(capsule+0x18, "I4xf12x8f", 5, .25, 0, .5, .25, 0, 0, -.5, .25, 0)
            put(controller+0x290, "ff", .25, 1.5)
            put(controller+0x30c, "ff", .3, .125)
            put(orient, "Q", base+0x1a92d08)
            native.call(0x10c9ca0, orient, controller)
        def read(at, fmt):
            return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))
        def step(u, address, size, _):
            assert u.reg_read(x.UC_X86_REG_RCX) == controller
            i = (u.reg_read(x.UC_X86_REG_RDX)-points)//64
            probes.append(i)
            if materials:
                return
            sp = u.reg_read(x.UC_X86_REG_RSP)
            u.reg_write(x.UC_X86_REG_RAX, int(rows[i][-1]))
            u.reg_write(x.UC_X86_REG_RIP, read(sp, "Q")[0])
            u.reg_write(x.UC_X86_REG_RSP, sp+8)
        def inspect(u, address, size, _):
            arg = u.reg_read(x.UC_X86_REG_RCX)
            start, count = read(arg+72, "Qi")
            for i in range(count):
                row = read(start+i*64, "12fi")
                assert row[4:7] == ZERO
                constraints.append(row[:4]+row[8:])
        def extracted(u, address, size, _):
            sp = u.reg_read(x.UC_X86_REG_RSP)
            planes = read(sp+0x20, "Q")[0]
            row = read(planes+len(raw)*64, "12fi")
            raw.append(row[:7]+row[8:])
        for rva, fn in ((0x1067e90, step), (0xc2cf30, inspect), (0xb9d493, extracted)):
            hooks.append(u.hook_add(UC_HOOK_CODE, fn, begin=base+rva, end=base+rva))
        if materials:
            def observe(u, address, size, _):
                if address == base+0x3227b0:
                    lookups.append(u.reg_read(x.UC_X86_REG_ECX))
                elif address == base+0x10683c4:
                    rays.append((probes[-1], read(u.reg_read(x.UC_X86_REG_RBP)+0x30, "f")[0]))
                else:
                    i = (u.reg_read(x.UC_X86_REG_RDX)-points)//64
                    (notices if address == base+0x10c9e60 else support).append(i)
            for rva in (0x3227b0, 0x10683c4, 0x10c9e60, 0x1067d50):
                hooks.append(u.hook_add(UC_HOOK_CODE, observe, begin=base+rva, end=base+rva))
        rng = random.Random(62635)
        normals = [UP, (.6, 0, .8), (-.8, 0, .6), (0, .8, .6), (1, 0, 0), (0, 0, -1)]
        for z in (.01, .08, .081, .199, .2, .4, .599, .7, .999):
            normals.append((math.sqrt(1-z*z), 0, z))
        cases = [([(n, .05, 5, 1, allow)], mode, .6, .6, moving, False)
                 for n, allow, mode, moving in itertools.product(normals, (False, True), (0, 2), (False, True))]
        for i in range(1200):
            rows = [(rng.choice(normals), rng.choice((-.01, .05, .051, .067, .15)),
                     rng.choice((1, 4, 5)), rng.choice((1, 2)), rng.choice((False, True)))
                    for _ in range(i % 7)]
            cases.append((rows, i % 3, rng.choice((.4, .6, .9)), rng.choice((.5, .6, .8)), i % 2 == 0, i % 5 == 0))
        for index, (rows, mode, threshold, slope, moving, chase) in enumerate(cases):
            constraints, probes, raw = [], [], []
            if materials:
                lookups, rays, notices, support, shapes = [], [], [], [], []
                cached = 3741512247 if index % 8 == 0 else 0
                initial = index % 3 == 0
                put(controller+0x304, "II", cached, 7)
                put(controller+0x100, "4f", 7, 8, 9, 0)
                rows = [(((-abs(n[0]) if index % 4 else n[0]), n[1], n[2]), d, 4, layer, None)
                        for n, d, _, layer, _ in rows]
            previous = 0 if index < 120 else rng.randrange(3)
            put(controller+0x200, "ii", mode, previous)
            flags = 0x10404 | (8 if moving else 0) | (0x800 if chase else 0)
            if materials:
                flags = (flags if index % 5 == 0 else flags & ~0x10000) | (initial << 24)
            put(controller+0x218, "I", flags)
            put(controller+0x300, "f", threshold)
            put(proxy+0x20, "Qii", points, len(rows), 8)
            put(proxy+0x88, "ff", .75, .125)
            put(proxy+0xa0, "fff", .05, .1, .05)
            put(proxy+0xd8, "ff", slope, 2.5)
            for j, (normal, distance, motion, layer, allow) in enumerate(rows):
                body = bodies+j*0x300
                put(points+64*j, "8fQ8xQi", 1, 2, 3, 0, *normal, distance, proxy, body+0x20, -1)
                put(body+0x40, "b7xB3xI", -32, 1, layer)
                put(body+0x160, "B", motion)
                put(body+0x1b0, "8f", .125, 0, 0, 0, .25, 0, 0, 10)
                put(body+0x200, "4f", 0, .1, 0, 0)
                put(body+0x230, "8f", j+.5, 1, -.5, 0, 0, 0, -.125, 0)
                if materials:
                    shape, wrapper = arena+0x4800+j*0x200, arena+0x4900+j*0x200
                    mat = rng.choice((0, 3741512247, 899511101, 899511101, 777))
                    kind = rng.choice((3, 3, 16, 24, 31, 32)) if mat == 899511101 else 3
                    top = rng.choice((.25, .55, .8))
                    pos = (rng.choice((.15, .3)), rng.choice((-.5, 0, .5)), rng.choice((.1, .4, .75)))
                    put(points+64*j, "3f", *pos)
                    put(points+64*j+32, "Q", phantom+0x20)
                    put(body+0x20, "Q", shape)
                    put(body+0x170, "16f", 0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0, pos[0]+.5, 0, top-.5, 0)
                    put(shape, "Q8xQI", base+0x19e6e00, wrapper, kind)
                    put(shape+0x20, "f12x4f", .025, 1, .475, .475, 0)
                    put(wrapper+0x20, "I", mat)
                    shapes.append((pos, top, mat, kind))
            native.call(0x1098e90, controller, limit=500000)
            extra = {}
            if materials:
                extra = dict(shapes=shapes, cached=cached, initial=initial, bit16=index % 5 == 0, lookups=lookups, rays=rays,
                             notices=notices, support=support, heights=read(orient+0x50, "4f"),
                             material=read(controller+0x304, "II"), linear=read(controller+0x100, "3f"))
            yield dict(rows=rows, mode=mode, previous=previous, threshold=threshold, slope=slope, moving=moving,
                       **extra, chase=chase, raw=raw, planes=constraints, probes=probes, flags=read(controller+0x218, "I")[0],
                       veto=bool(read(controller+0x31c, "B")[0]), normal=read(controller+0x110, "3f"),
                       count=read(controller+0x2a8, "I")[0], surface=read(controller+0x1a0, "I")[0],
                       surfaceNormal=read(controller+0x1b0, "3f"), velocity=read(controller+0x1c0, "3f"))
    finally:
        for hook in hooks:
            u.hook_del(hook)
        u.reg_write(x.UC_X86_REG_GS_BASE, gs)
        if own_tls:
            u.mem_unmap(tls, 4096)
        u.mem_unmap(arena, 0x6000)


def steps(native):
    """Unkeyed capsule vs box: real orientation slots and hkpBoxShape ray cast."""
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1800000
    u.mem_map(arena, 0x3000)
    controller, orient, table, stub = arena, arena+0x400, arena+0x500, arena+0x600
    capsule, box, point, body, actor = (arena+i for i in (0x800, 0x900, 0xa00, 0x1000, 0x1800))
    hooks = []
    try:
        def read(at, fmt):
            return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))
        def observe(u, address, size, _):
            rva = address-base
            if address in (stub, stub+1):
                dst = u.reg_read(x.UC_X86_REG_RDX)
                if address == stub:
                    put(dst, "4f", *actor_frame[12:])
                else:
                    put(dst, "16f", *actor_frame)
            elif rva == 0x1067feb:
                ends.append(u.reg_read(x.UC_X86_REG_EAX))
            elif rva == 0x10683c1:
                at = u.reg_read(x.UC_X86_REG_R8)
                rays.append(read(at, "3f4x3f"))
            elif rva == 0x10683c4:
                fraction.append(read(u.reg_read(x.UC_X86_REG_RBP)+0x30, "f")[0])
            else:
                notifications.append(rva)
        for at in (stub, stub+1, base+0x1067feb, base+0x10683c1, base+0x10683c4, base+0x1068706):
            hooks.append(u.hook_add(UC_HOOK_CODE, observe, begin=at, end=at))
        put(controller, "Q", table)
        put(controller+0x190, "Q", orient)
        put(controller+0x290, "f", .4)
        put(controller+0x30c, "ff", .3, .125)
        put(table+0x10, "Q8xQ", stub, stub+1)
        u.mem_write(stub, b"\xc3\xc3")
        put(actor+0x20, "Q24xb", capsule, -32)
        put(body+0x20, "Q24xb7xB", box, -32, 1)
        put(point+0x20, "Q8xQi", actor+0x20, body+0x20, -1)
        put(capsule+0x18, "I4xf12x8f", 5, .25, 0, .5, .25, 0, 0, -.5, .25, 0)
        put(box, "Q16xI", base+0x19e6e00, 4)
        primary = itertools.product(
                (False, True), (False, True), (0, 1, -1), (.2, .375, .5), (.25, .3, .55, .8),
                (.1, .3, .4, .55, .65), (False, True))
        rng = random.Random(78310)
        additional = ((i % 2 == 0, i % 3 == 0, rng.uniform(-1.5, 1.5), rng.uniform(.03, .4),
                       rng.uniform(.2, 1), rng.uniform(.1, .5), False, rng.uniform(-math.pi, math.pi))
                      for i in range(600))
        for quad, tilt, direction, distance, top, z, back, angle in itertools.chain(
                ((*r, math.pi/2) for r in primary), additional):
            ends, rays, fraction, notifications = [], [], [], []
            if quad:
                put(orient, "Q", base+0x1a92d08)
                native.call(0x10ca590, orient)
            else:
                put(orient, "Q", base+0x1a8ab30)
            c, s = (.8, .6) if tilt else (1, 0)
            actor_frame = (1, 0, 0, 0, 0, c, s, 0, 0, -s, c, 0, 0, 0, 0, 0)
            a, b = (0, 1) if angle == math.pi/2 else (math.cos(angle), math.sin(angle))
            box_frame = (a, b, 0, 0, -b, a, 0, 0, 0, 0, 1, 0, distance+.5, 0, top-.5, 0)
            put(body+0x170, "16f", *box_frame)
            put(box+0x20, "f12x4f", .025, 1, .475, .475, 0)
            put(point, "8f", distance, direction*.5, z, 0, 1 if back else -1, 0, 0, .01)
            native.call(0x1067e90, controller, point)
            allowed = bool(u.reg_read(x.UC_X86_REG_RAX) & 255)
            assert allowed == bool(notifications) and len(ends) == 1 and len(fraction) == len(rays) <= 1
            yield dict(quad=quad, tilt=tilt, point=read(point, "3f"), back=back, center=box_frame[12:15], axis=(a, b),
                       end=ends[0] if quad else -1, ray=rays[0] if rays else None,
                       fraction=fraction[0] if rays else None, allowed=allowed)
    finally:
        for hook in hooks:
            u.hook_del(hook)
        u.mem_unmap(arena, 0x3000)


def tilt(native):
    """Controller geometry initialization and quadruped tilt after contacts."""
    from native_jump import controller_scene
    from native_movement import unary_float, bits
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1801000
    u.mem_map(arena, 0x3000)
    hooks = []
    atan = base+0x17c8e50
    saved = bytes(u.mem_read(atan, 8))
    # controller_frames already translated the return path through
    # 106599C. Re-translate with the shorter emulation stop address.
    u.ctl_remove_cache(base+0x1065940, base+0x1065a60)
    try:
        controller, data, _, stub = controller_scene(native)
        table, orient, info, body, point = arena+0x400, arena+0x1000, arena+0x1200, arena+0x1400, arena+0x1800
        put(orient, "Q", base+0x1a92d08)
        put(controller+0x190, "Q", orient)
        put(atan, "Q", stub+5)
        hooks.append(u.hook_add(UC_HOOK_CODE, unary_float, math.atan, begin=stub+5, end=stub+5))
        u.mem_write(stub+1, b"\xc3"*5)
        for i, offset in enumerate((0x80, 0x20, 0x40, 0x198), 1):
            put(table+offset, "Q", stub+i)
        def read(at, fmt):
            return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))
        def scene(u, address, size, _):
            dst = u.reg_read(x.UC_X86_REG_RDX)
            if address == stub+1:
                u.reg_write(x.UC_X86_REG_RAX, body if special else 0)
            elif address == stub+2:
                put(dst, "16f", *frame)
            elif address == stub+3:
                put(dst, "I", 0x1234)
            else:
                assert address == stub+4 and read(dst+36, "I")[0] == 0x1234
                rays.append(read(dst, "3f4x3f"))
                f = fractions[len(rays)-1]
                if f is not None:
                    put(dst+64, "f", f)
                u.reg_write(x.UC_X86_REG_RAX, int(f is not None))
        hooks.append(u.hook_add(UC_HOOK_CODE, scene, begin=stub+1, end=stub+4))
        put(body+0x20, "Q", body+0x100)
        put(body+0x118, "I", 9)
        def section(lo, hi):
            u.reg_write(x.UC_X86_REG_RSP, native.stack-0x208)
            u.reg_write(x.UC_X86_REG_RSI, info if lo == 0x1063b00 else controller)
            u.reg_write(x.UC_X86_REG_R14, controller)
            u.reg_write(x.UC_X86_REG_RBP, 0)
            u.reg_write(x.UC_X86_REG_XMM7, 0)
            u.reg_write(x.UC_X86_REG_XMM12, bits(1))
            u.emu_start(base+lo, base+hi, count=5000)
            assert u.reg_read(x.UC_X86_REG_RIP) == base+hi
        rng = random.Random(80142)
        for i in range(768):
            radius, length = rng.choice(((.25, 1.5), (.25, .5), (.375, 1.25), (.4, 1.75)))
            rise = rng.choice((.1, .2, .375, .6))
            put(info+0x50, "f", rise)
            put(info+0x64, "ff", length, radius)
            section(0x1063b00, 0x1063bef)
            threshold, = read(controller+0x300, "f")
            height, reach = read(controller+0x30c, "ff")
            assert height == read(info+0x50, "f")[0]
            special = i % 2 == 0
            c, s = rng.choice(((1, 0), (.6, .8), (.8, -.6)))
            frame = (1, 0, 0, 0, 0, c, s, 0, 0, -s, c, 0, .25, -1, 2, 0)
            native.call(0x10c9ca0, orient, controller)
            native.call(0x10ca590, orient)
            anchors = [read(orient+16+j*16, "3f") for j in range(4)]
            contacts = []
            for j in range(i % 9):
                xy = rng.choice(((.25, -1), (-1, 0), (1, -2), (-.25, -1), (.5, .5)))
                p = (*xy, rng.uniform(-1, 4))
                put(point, "4f", *p, 0)
                native.call(0x10c9e60, orient, point)
                contacts.append(p)
            heights = read(orient+0x50, "4f")
            rays = []
            fractions = [rng.choice((None, 0, .25, .8, 1)) for _ in range(4)]
            pitch, roll, gain = rng.uniform(-1, 1), rng.uniform(-1, 1), rng.choice((0, .125, .6, 1, 1.5))
            flags = (i % 4) << 25 | (0x20000 if i % 7 == 0 else 0)
            time = 0 if i % 11 == 0 else .03
            enabled = i % 13 != 0
            put(controller+0x218, "I", flags)
            put(controller+0x22c, "f", time)
            put(controller+0x31f, "B", enabled)
            put(controller+0x24c, "fff", pitch, roll, gain)
            section(0x1065947, 0x106599c)
            yield dict(radius=radius, length=length, rise=rise, threshold=threshold, reach=reach,
                       special=special, axis=(c, s), anchors=anchors, contacts=contacts, heights=heights,
                       fractions=fractions, rays=rays, before=(pitch, roll, gain), flags=flags, time=time,
                       enabled=enabled, after=read(controller+0x24c, "3f"))
    finally:
        for hook in hooks:
            u.hook_del(hook)
        u.mem_write(atan, saved)
        u.ctl_remove_cache(base+0x1065940, base+0x1065a60)
        u.mem_unmap(arena, 0x3000)


def corners(native):
    yield from integration(native, multiple=True)


def rotating(native):
    yield from integration(native, multiple=True, rotating=True)


def corner_scenes():
    """Three successive frames per scene, preserving native manifold and displacement."""
    rng = random.Random(62647)
    wall, side = (-1, 0, 0), (0, -1, 0)
    layouts = ((UP, wall), (wall, UP), (UP, side, wall), (wall, side, UP, (0, 0, -1)),
               (UP, (-.96, 0, .28), wall), ((.6, 0, .8), side, wall), (UP, (0, .1, math.sqrt(.99)), side),
               (UP, (-.8, 0, .6), wall, side))
    for i in range(512):
        fixed = i < 96
        layout = layouts[i % len(layouts)]
        surfaces = []
        for j, n in enumerate(layout):
            distance = (.05, .125, .025)[i//8 % 3] if fixed else rng.choice((.05, .125, rng.uniform(-.015, .35)))
            speed = ZERO if fixed else rng.choice((ZERO, ZERO, (.25, -.5, .125), (0, 0, -.5)))
            layer = 1 if fixed else rng.choice((1, 2))
            surfaces.append((n, distance, speed, layer, not fixed and rng.randrange(3) == 0))
        old = (.25, .25, -.25) if i % 2 else ZERO
        sensitivity = (.25, 1, 2, .5)[i//24 % 4]
        for frame in range(3):
            v = ((2, 2, -2), (1, -2, -1), (-1, 0, .5))[frame] if fixed else tuple(rng.uniform(-4, 4) for _ in range(3))
            yield frame, surfaces, v, old, (.125 if fixed else rng.choice((.03, .05, .125))), \
                i % 7 == 0, sensitivity, i % 5 != 0


@contextmanager
def proxy_scene(native, quad):
    """Unattached proxy, collectors and optional quadruped with capsule."""
    from native_jump import movement_settings
    from native_machine import STUB
    movement_settings(native)
    u, base, put = native.u, native.base, native.movement.put
    gs = u.reg_read(x.UC_X86_REG_GS_BASE)
    arena = 0x1800000
    u.mem_map(arena, 0x6000)
    tls = base+0x369a000
    own_tls = not any(lo <= tls <= hi for lo, hi, _ in u.mem_regions())
    if own_tls:
        u.mem_map(tls, 4096)
        put(tls+0xc98, "I", 2)
    hooks = []
    saved = bytes(u.mem_read(STUB+32, 8))
    atan = base+0x17c8e50
    old_atan = bytes(u.mem_read(atan, 8))
    try:
        assert u.mem_read(tls+0x278, 4) == bytes(4)
        u.reg_write(x.UC_X86_REG_GS_BASE, arena)
        put(arena+0x58, "QQ", arena+0x60, arena)
        controller, proxy, phantom, body = arena+0x1010, arena+0x2000, arena+0x2800, arena+0x3000
        orient, table, stub, world = arena+0x1800, arena+0x1900, arena+0x1c00, arena+0x4000
        put(controller-16, "Q8xQ", base+0x1a89540, base+0x1a89578)
        put(controller+0x330, "Q8xQ", table, proxy)
        put(controller+0x190, "Q", orient)
        put(orient, "Q", base+0x1a8ab30)
        put(world+0x20, "4f", 0, 0, -9.81, 0)
        put(table+0x138, "Q", stub)
        put(table+0x78, "Q", stub+16)
        u.mem_write(stub, b"\x48\xb8"+struct.pack("<Q", world)+b"\xc3")
        u.mem_write(stub+16, b"\xc3\xc3")
        put(proxy, "Q", base+0x1a96970)
        put(proxy+0x80, "Qff4f", phantom, .75, .125, *UP, 0)
        put(proxy+0xa0, "4f", .05, .1, .05, .025)
        put(proxy+0xb4, "if", 4, 20)
        put(proxy+0xc8, "QiiQ", proxy+0x100, 1, 1, 0)
        put(proxy+0x100, "Q", controller-16)
        put(proxy+0xd8, "ff", .6, 2.5)
        put(phantom, "Q", table)
        put(phantom+0x40, "b7xB", -32, 2)
        put(phantom+0xf0, "12f", 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0)
        put(controller+0x300, "fI", .6, 1)
        native.call(0x10dd3d0, controller+0x350)
        def read(at, fmt):
            return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))
        if quad:
            from native_movement import unary_float
            u.ctl_remove_cache(base+0x1065940, base+0x1065a60)
            capsule = arena+0x2a00
            put(controller+0x590, "Q", arena+0x2b00)
            put(arena+0x2b10, "Q", phantom)
            put(phantom+0x20, "Q8xQ", capsule, phantom+0xf0)
            put(capsule+0x18, "I4xf12x8f", 5, .25, 0, .5, .25, 0, 0, -.5, .25, 0)
            put(controller+0x290, "ff", .25, 1.5)
            # Geometry recovered from 1063B00 for a .375 rise.
            put(controller+0x300, "f", .6819983720779419)
            put(controller+0x30c, "ff", .375, .405728816986084)
            put(controller+0x31f, "B", 1)
            put(orient, "Q", base+0x1a92d08)
            put(table+0x140, "Q", stub+48)
            u.mem_write(stub+48, b"\x48\xb8"+struct.pack("<Q", arena+0x5000)+b"\xc3")
            put(arena+0x5430, "Q", world)
            put(world, "Q", table)
            put(table+0x198, "Q", stub+64)
            put(atan, "Q", stub+65)
            u.mem_write(stub+64, b"\xc3\xc3")
            hooks.append(u.hook_add(UC_HOOK_CODE, unary_float, math.atan, begin=stub+65, end=stub+65))
        yield SimpleNamespace(arena=arena, controller=controller, proxy=proxy, phantom=phantom, body=body,
                              orient=orient, table=table, stub=stub, world=world, hooks=hooks, read=read)
    finally:
        for hook in hooks:
            u.hook_del(hook)
        u.mem_write(STUB+32, saved)
        if quad:
            u.mem_write(atan, old_atan)
            u.ctl_remove_cache(base+0x1065940, base+0x1065a60)
        u.reg_write(x.UC_X86_REG_GS_BASE, gs)
        if own_tls:
            u.mem_unmap(tls, 4096)
        u.mem_unmap(arena, 0x6000)


def grazing_scenes():
    """A sphere within one position ULP of the wall. A lower floor gap
    can exclude the wall from start contacts before the second cast."""
    for i in range(128):
        wall = ((0,1,0), 0, ZERO, 1, False)
        floor = (UP, (-.025,0,.025,.05)[i//2%4], ZERO, 1, False)
        surfaces = [floor, wall] if i%2 else [wall, floor]
        old = (0,-1,0) if i//8%2 else ZERO
        for frame in range(3):
            yield frame, surfaces, (0,(-8,-2,-4,-1)[i//16%4],0), old, .125, i >= 64, 1, True


def integration(native, multiple=False, rotating=False, quad=False, solid=False, grazing=False, capsules=False,
                triangles=False, dense=False):
    """1098C90 through phantom publication, using planes or an attached caching phantom."""
    from native_machine import STUB
    from native_movement import bits
    u, base, put = native.u, native.base, native.movement.put
    with proxy_scene(native, quad) as ctx, ExitStack() as shared, ExitStack() as stack:
        arena, controller, proxy, phantom = ctx.arena, ctx.controller, ctx.proxy, ctx.phantom
        orient, body, stub, hooks, read = ctx.orient, ctx.body, ctx.stub, ctx.hooks, ctx.read
        def surface(at):
            i, residue = divmod(read(at+0x30, "Q")[0]-body-0x20, 0x400)
            assert residue == 0 and 0 <= i < len(surfaces)
            return i
        def contacts():
            ptr, count = read(proxy+0x20, "Qi")
            assert 0 <= count <= 8
            return [(surface(ptr+64*j), read(ptr+64*j, "3f"), read(ptr+64*j+28, "f")[0]) for j in range(count)]
        if quad:
            def track(u, address, size, _):
                dst = u.reg_read(x.UC_X86_REG_RDX)
                if address == stub+64:
                    rays.append(read(dst, "3f4x3f"))
                    f = fractions[len(rays)-1]
                    if f is not None:
                        put(dst+64, "f", f)
                    u.reg_write(x.UC_X86_REG_RAX, int(f is not None))
                elif address == base+0x10ca590:
                    notices.append([])
                elif address == base+0x10c9e60:
                    notices[-1].append((surface(dst), read(dst, "3f")))
                elif address == base+0x10683c4:
                    step_rays.append((probes[-1], read(u.reg_read(x.UC_X86_REG_RBP)+0x30, "f")[0]))
                else:
                    lookups.append(u.reg_read(x.UC_X86_REG_ECX))
            for at in (stub+64, base+0x10ca590, base+0x10c9e60, base+0x10683c4, base+0x3227b0):
                hooks.append(u.hook_add(UC_HOOK_CODE, track, begin=at, end=at))
            def update_tilt():
                u.reg_write(x.UC_X86_REG_RSP, native.stack-0x208)
                u.reg_write(x.UC_X86_REG_RSI, controller)
                u.reg_write(x.UC_X86_REG_XMM7, 0)
                u.reg_write(x.UC_X86_REG_XMM12, bits(1))
                u.emu_start(base+0x1065947, base+0x106599c, count=5000)
                assert u.reg_read(x.UC_X86_REG_RIP) == base+0x106599c
        def observe(u, address, size, _):
            arg = u.reg_read(x.UC_X86_REG_RCX)
            if address == stub+16:
                start = read(u.reg_read(x.UC_X86_REG_RDX), "3f")
                end = read(u.reg_read(x.UC_X86_REG_R8), "3f")
                near, = read(u.reg_read(x.UC_X86_REG_RSP)+40, "Q")
                if dense:
                    dense_points.cast(start,end,near,surfaces)
                    return
                hits = []
                for j, (normal, distance, _, _, _) in enumerate(surfaces):
                    gap = distance + sum((a-b)*c for a,b,c in zip(start, origin, normal))
                    approach = sum((a-b)*c for a,b,c in zip(start, end, normal))
                    separation = gap if near and gap <= .075 else None
                    fraction = gap/approach if 0 < gap <= approach else None
                    # Sphere of radius .25, with radius already included in gap.
                    # The closest point and the point hit during a sweep differ.
                    start_point = sweep_point = start
                    if rotating:
                        start_point = tuple(a-(gap+.25)*n for a,n in zip(start, normal))
                        if fraction is not None:
                            sweep_point = tuple(a+(b-a)*fraction-.25*n for a,b,n in zip(start, end, normal))
                    for collector, value in ((near, separation), (u.reg_read(x.UC_X86_REG_R9), fraction)):
                        if value is not None:
                            ptr, count = read(collector+16, "Qi")
                            assert 0 <= count < 8
                            point = start_point if collector == near else sweep_point
                            put(ptr+count*64, "8fQi4xQi", *point, 0, *normal, value, phantom+0x20, -1,
                                body+j*0x400+0x20, -1)
                            put(collector+24, "I", count+1)
                    # Record the actual collector floats. Serializing a double
                    # halfway between floats can change the tie on JSON read.
                    hits.append(tuple(None if v is None else struct.unpack("<f", struct.pack("<f", v))[0]
                                      for v in (separation, fraction)) if multiple else (separation, fraction))
                casts.append((bool(near), start, end, hits) if multiple else (bool(near), start, end, *hits[0]))
            elif address == base+0x1067e90:
                j = surface(u.reg_read(x.UC_X86_REG_RDX))
                probes.append(j)
                if quad:
                    return
                u.reg_write(x.UC_X86_REG_RAX, int(surfaces[j][4]))
                u.reg_write(x.UC_X86_REG_RIP, stub+17)
            elif address == base+0xc2cf30:
                ptr, count = read(arg+72, "Qi")
                constraints = [read(ptr+64*j, "7f4x4fi") for j in range(count)]
                inputs.append((read(arg, "3f4x3f36x2f"), constraints))
                if multiple:
                    refreshed.append(contacts())
                if quad:
                    anchors.append([read(orient+16+j*16, "3f") for j in range(4)])
            elif address == base+0xb9f488:
                bp = u.reg_read(x.UC_X86_REG_RBP)
                remaining = struct.unpack("<f", struct.pack("<I", u.reg_read(x.UC_X86_REG_XMM7) & 0xffffffff))[0]
                points = contacts()
                assert multiple or len(points) <= 1
                advances.append((read(bp+0x20, "3f"), remaining, points if multiple else points[0][2] if points else None))
            else:
                outputs.append(read(u.reg_read(x.UC_X86_REG_RBP)+0x30, "3f4x3f4xf"))
        if solid or dense:
            from native_collector import DensePoints, history_heap, snapshot
            assert multiple and not (rotating or quad or solid and dense)
            shared.enter_context(history_heap(native,ctx))
            persistent = controller+0x350
            seed = 0
        if dense:
            dense_points = DensePoints(native,ctx,shared)
        if solid:
            from native_linear import dispatcher, corner_world
            table = dispatcher(native, shared)
            if triangles:
                from native_linear import welding_table
                welding_table(native, shared, arena+0xd00)
            def trace(u, at, size, _):
                dst = u.reg_read(x.UC_X86_REG_RDX)
                if at == base+0xb661d0:
                    collector = u.reg_read(x.UC_X86_REG_R9)
                    near, = read(u.reg_read(x.UC_X86_REG_RSP)+40, "Q")
                    assert near in (0, persistent) and collector != persistent
                    casts.append(dict(query=(bool(near), read(dst, "3f"), read(u.reg_read(x.UC_X86_REG_R8), "3f")),
                                      limit=read(collector+8, "f")[0], agents=[], hits=[]))
                    collectors[:] = [near, collector]
                elif at == base+0xb6f9f0:
                    stores.append(read(dst, "3f4x3f"))
                elif at == base+0xcc1d30:
                    if triangles:
                        assert read(u.reg_read(x.UC_X86_REG_RCX), "Q")[0] == base+0x1a1a5f8
                        assert read(u.reg_read(x.UC_X86_REG_R9)+8,"I") == (spec["weld"],)
                    if capsules:
                        expected = 0x1a1a570 if "capsule" in spec else 0x1a1a370
                        assert read(u.reg_read(x.UC_X86_REG_RCX), "Q")[0] == base+expected
                    casts[-1]["agents"].append((u.reg_read(x.UC_X86_REG_R8)-body-32)//0x400)
                elif at == base+0xb663a2:
                    def retained(collector):
                        ptr,count = read(collector+16,"QI")
                        return [(surface(ptr+64*j),read(ptr+64*j+40,"I")[0]) for j in range(count)]
                    casts[-1]["arrays"] = [retained(persistent),retained(collectors[1])]
                elif at == base+0xc85161:
                    casts[-1].setdefault("welds",[]).append(u.reg_read(x.UC_X86_REG_EAX))
                else:
                    target = collectors.index(u.reg_read(x.UC_X86_REG_RCX))
                    casts[-1]["hits"].append((target, (read(dst+56, "Q")[0]-body-32)//0x400, read(dst, "3f4x4f")))
            for r in (0xb661d0, 0xb6f9f0, 0xcc1d30, 0x10dd570):
                hooks.append(u.hook_add(UC_HOOK_CODE, trace, begin=base+r, end=base+r))
            if triangles:
                for r in (0xb663a2,0xc85161):
                    hooks.append(u.hook_add(UC_HOOK_CODE, trace, begin=base+r, end=base+r))
        for at in (stub+16, base+0x1067e90, base+0xc2cf30, base+0xb9f004, base+0xb9f488):
            hooks.append(u.hook_add(UC_HOOK_CODE, observe, begin=at, end=at))
        assert not grazing or solid
        assert not capsules or (solid and not grazing)
        assert not triangles or (solid and not grazing and not capsules)
        origin = (3.25, -4.1, .375) if grazing else (.25, -.5, 1.25)
        primary = itertools.product(
                (UP, (-1, 0, 0), (.6, 0, .8)), ((1, 0, -2), ZERO, (3, -1, -3)),
                (1, .05, .02, .125), (ZERO, (.125, 0, -.25)), (.125, .03), (False, True))
        rng = random.Random(62646)
        def extra():
            for i in range(1200):
                normal = rng.choice((UP, (-1, 0, 0), (0, 0, -1), (.6, 0, .8), (-.96, 0, .28)))
                v = tuple(rng.uniform(-4, 4) for _ in range(3)) if i % 10 else (24, 0, -1)
                old = rng.choice((ZERO, (.25, .125, -.2), (-.1, 0, .125)))
                speed = rng.choice((ZERO, (.5, .25, -.25), (-.125, 0, .5)))
                yield normal, v, rng.uniform(-.015, .225), old, rng.choice((.016, .05, .125)), \
                    i % 3 == 0, speed, i % 4 < 2, i % 7 != 0
        def singles():
            for n, v, d, old, dt, quick, speed, allow, moving in itertools.chain(
                    ((*r, ZERO, False, True) for r in primary), extra()):
                yield 0, [(n, d, speed, 1, allow)], v, old, dt, quick, 0, moving
        scenes = grazing_scenes() if grazing else corner_scenes() if multiple else singles()
        if dense:
            scenes = itertools.islice(scenes, 192*3)
        for frame, rows, velocity, old, dt, quick, sensitivity, moving in scenes:
            casts, inputs, outputs, advances, probes, refreshed = [], [], [], [], [], []
            surfaces = []
            put(STUB+32, "Q", heap if (solid or dense) and frame else native.machine_scratch)
            put(controller+0x80, "8f", 0, dt, dt, 1/dt, *velocity, 0)
            put(controller+0x218, "I", (8 if moving else 0) | (1 << 20 if quick else 0))
            if not frame:
                rotations = []
                boxes = []
                put(proxy+0x20, "QiiQiiQii", proxy+0x200, 0, 8, proxy+0x500, 0, 8, proxy+0x600, 0, 8)
                put(proxy+0x70, "4f", *old, 0)
                put(phantom+0x120, "4f", *origin, 0)
                put(proxy+0xb0, "f", sensitivity)
                for j, (n, d, speed, layer, allow) in enumerate(rows):
                    ptr = body+0x400*j
                    put(ptr+0x40, "b7xB3xI", -32, 1, layer)
                    put(ptr+0x2b8, "Q", ptr+0x300)
                    put(ptr+0x310, "QHH", ptr+0x340, 0, 8)
                    put(ptr+0x160, "B", 5 if speed == ZERO else 4)
                    put(ptr+0x230, "4f", *speed, 0)
                    if rotating:
                        center = (.5*j, -.25*j, 1)
                        angular = rng.choice(((0, 0, 2), (-.5, 1, 0), (1, -.25, -.5), (0, -3, 0)))
                        rotations.append((center, angular))
                        put(ptr+0x160, "B", 4)
                        put(ptr+0x1c0, "4f", *center, 0)
                        put(ptr+0x240, "4f", *angular, 0)
                    if quad:
                        box = arena+0x4800+j*0x100
                        mat = 899511101 if allow else 3741512247
                        put(ptr+0x20, "Q", box)
                        put(box, "Q8xQI", base+0x19e6e00, box+0x80, 4)
                        put(box+0xa0, "I", mat)
                        put(box+0x20, "f12x4f", .025, .475, .475, .475, 0)
                        center = (origin[0]-n[0]*(d+.75), origin[1]-n[1]*(d+.75), rng.choice((1, 1.25, 1.5, 1.75)))
                        put(ptr+0x170, "16f", 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, *center, 0)
                        boxes.append((read(ptr+0x1a0, "3f"), mat))
            for n, d, speed, layer, allow in rows:
                nx, ny, nz, distance = struct.unpack("<4f", struct.pack("<4f", *n, d))
                surfaces.append(((nx, ny, nz), distance, speed, layer, allow))
            position = read(phantom+0x120, "3f")
            if frame:
                old = read(proxy+0x70, "3f")
            if (solid or dense) and not frame:
                if seed:
                    native.call(0x10dd460,persistent)
                    native.call(0x10dd3d0,persistent)
                seed += 1
            if dense:
                dense_points.begin(seed-1,frame)
                casts = dense_points.casts
            if solid:
                stores, collectors = [], []
                if not frame:
                    stack.close()
                    spec = corner_world(native, ctx, stack, seed-1, origin, surfaces, table,
                                        grazing=grazing, capsules=capsules, triangles=triangles)
            if quad:
                notices, rays, step_rays, lookups = [], [], [], []
                fractions = [rng.choice((None, .1, .2, .375, .5)) for _ in range(4)]
                put(controller+0x218, "I", read(controller+0x218, "I")[0] | 0x6000000)
                put(controller+0x22c, "f", dt)
                put(controller+0x304, "II", 0, 0)
                put(controller+0x100, "4f", 0, 0, 0, 0)
                if not frame:
                    put(controller+0x24c, "3f", 0, 0, rng.choice((.25, .6, 1)))
                    c, s = rng.choice(((1, 0), (1, 0), (.8, .6), (.6, -.8)))
                    put(phantom+0xf0, "12f", 1, 0, 0, 0, 0, c, s, 0, 0, -s, c, 0)
                anchors = []
                before = read(controller+0x24c, "3f")
                native.call(0x10c9ca0, orient, controller)
            native.call(0x1098c90, controller, limit=2000000 if dense else 500000)
            if solid or dense:
                # Cached agents and grown start arrays can survive the frame.
                heap, = read(STUB+32, "Q")
            assert u.reg_read(x.UC_X86_REG_RAX) & 255 and read(proxy+0xe0, "i")[0] == 10
            assert len(inputs) == len(outputs) == len(advances)
            if multiple:
                scene = dict(frame=frame, surfaces=surfaces, sensitivity=sensitivity, probes=probes, refreshed=refreshed)
                if solid:
                    scene["stores"] = stores
                if dense or capsules or triangles:
                    scene["history"] = snapshot(read,persistent,body,0x400)
                if solid and not frame:
                    scene["solid"] = spec
                if rotating:
                    scene["rotations"] = rotations
                if quad:
                    heights = read(orient+0x50, "4f")
                    update_tilt()
                    scene["quad"] = dict(boxes=boxes, axis=(c, s), anchors=anchors, notices=notices, heights=heights,
                                         rays=rays, stepRays=step_rays,
                                         lookups=lookups, material=read(controller+0x304, "II"), linear=read(controller+0x100, "3f"),
                                         stairs=bool(read(controller+0x218, "I")[0] & (1 << 24)), before=before,
                                         after=read(controller+0x24c, "3f"), fractions=fractions)
            else:
                normal, distance, speed, _, allow = surfaces[0]
                scene = dict(normal=normal, speed=speed, allow=allow, distance=distance)
            yield dict(position=position, velocity=velocity, old=old, dt=dt, quick=quick,
                       **scene, moving=moving, advances=advances,
                       casts=casts, inputs=inputs, outputs=outputs, result=read(phantom+0x120, "3f"),
                       final=read(proxy+0x60, "3f4x3f"), fast=bool(read(controller+0x598, "B")[0]))
        if solid or dense:
            native.call(0x10dd460, persistent)


def rotation(native):
    """Controller yaw adjustment, rotation gate, tilt composition and real phantom store."""
    from native_jump import movement_settings
    from native_movement import bits
    movement_settings(native)
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1800000
    u.mem_map(arena, 0x3000)
    hooks = []
    u.ctl_remove_cache(base+0x1065400, base+0x1065700)
    try:
        controller, wrapper, table, phantom, frame = (arena+i for i in (0x100, 0x800, 0x900, 0x1000, 0x1800))
        put(controller, "Q", base+0x1a89578)
        put(controller+0x590, "Q", wrapper)
        put(wrapper, "Q8xQ", table, phantom)
        put(table+0x140, "Q", arena)
        u.mem_write(arena, b"\x31\xc0\xc3")
        def read(at, fmt):
            return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))
        def record(u, address, size, _):
            if address == base+0x1066290:
                rotations.append(read(u.reg_read(x.UC_X86_REG_RDX), "4f"))
            else:
                assert u.reg_read(x.UC_X86_REG_RCX) == phantom
                writes.append(True)
        for at in (base+0x1066290, base+0xb65e30):
            hooks.append(u.hook_add(UC_HOOK_CODE, record, begin=at, end=at))
        rng = random.Random(78292)
        for i in range(1536):
            rotations, writes = [], []
            flags = sum(1 << bit for k, bit in enumerate((0, 17, 25, 26, 30)) if i & (1 << k))
            if i % 3:
                flags |= 0x100800
            pitch, roll = (rng.choice((0, -.5, rng.uniform(-.82, .82))) for _ in range(2))
            yaw = rng.choice((0, math.pi, -1.25, rng.uniform(-6, 6)))
            rate, time = rng.uniform(-3, 3), rng.choice((-.5, 0, .01, .05, .125))
            dt = rng.choice((.01, .05, .075))
            put(controller+0x218, "I", flags)
            put(controller+0x224, "ff", rate, time)
            put(controller+0x24c, "ff", pitch, roll)
            put(phantom+0xf0, "16f", 0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0, .125, -1.25, 3, 0)
            direct = i >= 1024
            if direct:
                q = [rng.uniform(-2, 2) for _ in range(4)]
                put(frame, "4f", *q)
                native.call(0x1066290, controller, frame)
            else:
                put(frame, "8f", dt, 0, 0, yaw, 0, 0, 0, 1)
                u.reg_write(x.UC_X86_REG_RSP, native.stack-0x208)
                u.reg_write(x.UC_X86_REG_RBP, native.stack-0x108)
                u.reg_write(x.UC_X86_REG_RSI, controller)
                u.reg_write(x.UC_X86_REG_RDI, 0)
                u.reg_write(x.UC_X86_REG_R12, 0)
                u.reg_write(x.UC_X86_REG_R13, controller+0x1e0)
                u.reg_write(x.UC_X86_REG_R14, frame)
                u.reg_write(x.UC_X86_REG_XMM12, bits(1))
                u.emu_start(base+0x1065468, base+0x106561f, count=5000)
                assert u.reg_read(x.UC_X86_REG_RIP) == base+0x106561f
            assert len(rotations) == 1 and len(writes) <= 1
            yield dict(flags=flags, pitch=pitch, roll=roll, yaw=yaw, rate=rate, time=time, dt=dt, direct=direct,
                       input=rotations[0], wrote=bool(writes), result=read(phantom+0xf0, "16f"),
                       adjusted=None if direct else read(frame+12, "f")[0], state=read(controller+0x224, "ff"))
    finally:
        for hook in hooks:
            u.hook_del(hook)
        u.ctl_remove_cache(base+0x1065400, base+0x1065700)
        u.mem_unmap(arena, 0x3000)


def finish(native):
    """Dispatch a proxy move-finish event to a registered Actor or PlayerCharacter."""
    from native_movement import bits
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1800000
    gs = u.reg_read(x.UC_X86_REG_GS_BASE)
    u.mem_map(arena, 0x6000)
    tls = base+0x369a000
    own_tls = not any(lo <= tls <= hi for lo, hi, _ in u.mem_regions())
    if own_tls:
        u.mem_map(tls, 4096)
    hooks = []
    saved = [(base+at, bytes(u.mem_read(base+at, 8))) for at in (0x17c8440, 0x31df300, 0x31df418)]
    try:
        u.reg_write(x.UC_X86_REG_GS_BASE, arena)
        put(arena+0x58, "QQ", arena+0x60, arena)
        controller, proxy, phantom, actor = arena+0x1000, arena+0x2000, arena+0x2400, arena+0x3000
        loaded, process, high, race = arena+0x4000, arena+0x4100, arena+0x4200, arena+0x4500
        registry, table, stub = arena+0x4800, arena+0x5000, arena+0x5300
        put(base+0x17c8440, "Q", stub)
        u.mem_write(stub, bytes.fromhex("b8 01000000 c3"))
        put(controller, "Q", base+0x1a89578)
        put(controller+0x10, "Q8xI", table, 1)
        put(table, "Q", actor+0xd8)
        put(controller+0x330, "Q8xQ", table, proxy)
        put(table+0x138, "Q", stub+16)
        u.mem_write(stub+16, b"\x31\xc0\xc3")
        put(controller+0x590, "Q", table+0x200)
        put(table+0x210, "Q", phantom)
        put(proxy+0x80, "Q", phantom)
        put(phantom+0x30, "Q", phantom+0xf0)
        put(actor+0x1a, "B", 0x3e)
        put(actor+0x68, "Q", loaded)
        put(loaded+0x28, "I", 16)
        put(process+8, "Q", high)
        put(high+0x250, "Q", controller)
        put(actor+0x1f8, "Q", race)
        put(base+0x31df418, "Q", registry)
        put(registry+0x40, "Q8xI", registry+0x100, 1)
        put(registry+0x108, "I", 123)
        def read(at, fmt):
            return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))
        def service(u, address, size, _):
            rva = address-base
            rcx = u.reg_read(x.UC_X86_REG_RCX)
            rdx = u.reg_read(x.UC_X86_REG_RDX)
            r8 = u.reg_read(x.UC_X86_REG_R8)
            result = 0
            if rva == 0x6b21b0:
                assert rcx == actor+0xd8 and r8 == controller+16
                event.append(read(rdx, "3f"))
                return
            if rva == 0x2f60c0:  # reference handle service
                assert rcx == actor
                put(rdx, "I", 123)
                result = rdx
            elif rva == 0x76b0b0:  # player camera mode, use loadedData
                result = 1
            elif rva in (0x2f5860, 0x685a30):  # water level and actor height
                u.reg_write(x.UC_X86_REG_XMM0, bits(water if rva == 0x2f5860 else 100))
            elif rva == 0x38cff0:
                assert rcx == 0x3a and rdx == actor
                raw, = read(r8, "f")
                effects.append(("perk", raw))
                put(r8, "f", raw*scale if override is None else override)
            elif rva == 0x6797c0:
                amount = struct.unpack("<f", struct.pack("<I", u.reg_read(x.UC_X86_REG_XMM1) & 0xffffffff))[0]
                effects.append(("damage", amount))
            elif rva == 0xccb290:
                assert r8 in (base+0x191c610, base+0x191c5f8)
                effects.append((bytes(u.mem_read(r8, 17)).split(b"\0")[0].decode(), 0))
            elif rva == 0x69bc90:
                effects.append(("reaction", 0))
            else:
                assert rva in (0xcca610, 0xcc95d0)
            u.reg_write(x.UC_X86_REG_RAX, result)
            u.reg_write(x.UC_X86_REG_RIP, stub+5)
        for rva in (0x6b21b0, 0x2f60c0, 0x76b0b0, 0x2f5860, 0x685a30, 0x38cff0, 0x6797c0,
                    0xccb290, 0x69bc90, 0xcca610, 0xcc95d0):
            hooks.append(u.hook_add(UC_HOOK_CODE, service, begin=base+rva, end=base+rva))
        rng = random.Random(38322)
        for i in range(976):
            event, effects = [], []
            player, hit, flies = i % 2 == 0, i % 5 != 0, i % 7 == 0
            cell, mesh, attached = i % 11 != 0, i % 13 != 0, i % 17 != 0
            preserve, no_sim = i % 3 == 0, i % 8 == 0
            scale = rng.choice((0, .5, 1, 2))
            water = rng.choice((-500, 69, 70, 120))
            peak = rng.choice((0, 299, 300, 301, 600, 601, 900, 2000, rng.uniform(0, 1200)))
            c, s = rng.choice(((1, 0), (0, 1), (.6, -.8)))
            offset = (.125, .25, -.5) if i % 4 else ZERO
            position = (rng.uniform(-1, 1), rng.uniform(-1, 1), 0 if i % 4 == 0 else rng.uniform(-2, 2))
            override = None
            if i >= 960:
                # Boundaries at the stock heights and adjusted player feedback threshold.
                player = i % 2 == 0
                hit = cell = mesh = attached = True
                flies = preserve = no_sim = False
                position = offset = ZERO
                water = -500
                peak = (600 if player else 300) + (0 if i < 962 else 1)
                override = (-1, 0, 1, 499, 500, 500.0000305175781, 501, 999)[(i-960)//2]
            put(phantom+0xf0, "16f", 1, 0, 0, 0, 0, c, s, 0, 0, -s, c, 0, *position, 0)
            put(controller+0xc0, "4f", *offset, 0)
            put(controller+0x240, "f", peak)
            put(controller+0x218, "I", (128 if hit else 0) | (0x20000 if no_sim else 0))
            put(base+0x31df300, "Q", actor if player else 0)
            put(actor, "Q", base+(0x19296c0 if player else 0x191b548))
            put(actor+0xd8, "Q", base+(0x192a298 if player else 0x191c0e8))
            put(actor+0x60, "Q", loaded if cell else 0)
            put(loaded+0x68, "Q", loaded if mesh else 0)
            put(actor+0xf8, "Q", process if attached else 0)
            put(race+0x108, "I", 128 if flies else 0)
            put(actor+0x54, "3f", 11, 12, 0)
            put(registry+0x130, "B", preserve)
            native.call(0x1098e20, controller)
            assert len(event) == 1 and read(controller+0x58, "Q")[0] == 0
            yield dict(player=player, hit=hit, flies=flies, cell=cell, mesh=mesh, attached=attached,
                       preserve=preserve, noSim=no_sim, scale=scale, override=override, water=water, peak=peak, axis=(c, s),
                       offset=offset, position=position, event=event[0], result=read(actor+0x54, "3f"),
                       pending=bool(read(controller+0x218, "I")[0] & 128), effects=effects)
    finally:
        for hook in hooks:
            u.hook_del(hook)
        for at, value in saved:
            u.mem_write(at, value)
        u.reg_write(x.UC_X86_REG_GS_BASE, gs)
        if own_tls:
            u.mem_unmap(tls, 4096)
        u.mem_unmap(arena, 0x6000)
