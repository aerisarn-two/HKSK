"""1.7.104 hkp3AxisSweep: single insertion/removal, batched updates and
handle queries. The caller supplies world bounds and the 32-bit grid."""
from contextlib import contextmanager, ExitStack
import random
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_foot_cast import provider, tilt_scene
from native_machine import STUB


@contextmanager
def sweep(native, bounds, grid, *, live=False):
    arena = 0x1e40000
    u, put = native.u, native.movement.put
    cursor = bytes(u.mem_read(STUB+32, 8))
    u.mem_map(arena, 0x10000)
    try:
        if not live:
            put(STUB+32, "Q", native.machine_scratch)
        p = arena+0x200
        put(p, "8f", *bounds[:3], 0, *bounds[3:], 0)
        native.call(0xc07770, arena, p, p+16, 0)
        assert struct.unpack("<i", u.mem_read(arena+0xf0, 4))[0] == 0
        for i, v in enumerate(grid):
            put(p+16*i, "4f", *v, 0)
        native.call(0xc10200, arena, p, p+16, p+32)
        yield arena
    finally:
        u.mem_write(STUB+32, cursor)
        u.mem_unmap(arena, 0x10000)


def sweeps(native):
    u, put = native.u, native.movement.put
    rng = random.Random(0xc08250)

    def read(address, fmt):
        return struct.unpack("<"+fmt, u.mem_read(address, struct.calcsize("<"+fmt)))

    for seed in range(24):
        radius = (8, 8, 8) if seed%2 else (1.75, 4.375, 12.5)
        bounds = [*(-r for r in radius), *radius]
        grid = [radius, [r+r*(seed%3)/1073676288 for r in radius],
                [1073676288/r for r in radius]]
        with sweep(native, bounds, grid) as a:
            p, handles, batch, plus, minus = (a+i for i in (0x200, 0x1000, 0x2000, 0x3000, 0x8000))
            heap = read(STUB+32, "Q")[0]
            nodes = read(a+0xb0, "Q")[0]
            axes = [read(a+0xc0+16*i, "Q")[0] for i in range(3)]
            live, ops = {}, []

            def pairs(address):
                ptr, n = read(address, "Qi")
                assert 0 <= n <= 1024
                return [[(v-handles)//16 for v in read(ptr+16*i, "QQ")] for i in range(n)]

            def box(j):
                if j%11 == 0:
                    return bounds
                if j%11 == 1:
                    return [0]*6
                mid = [rng.choice((-1, 1))*rng.uniform(1, 2) if j%11 == 2 else
                       rng.randrange(-8, 9)/32766 if j%11 == 3 else rng.uniform(-.6, .6) for _ in radius]
                size = [rng.choice((0, .00001, .1, .25, .6)) for _ in radius]
                return [r*(m+sign*s) for sign in (-1, 1) for r, m, s in zip(radius, mid, size)]

            def run(op, ids):
                put(STUB+32, "Q", heap)
                for address in (plus, minus):
                    put(address, "Qii", address+16, 0, 1024)
                volumes = []
                for i, j in enumerate(ids):
                    h = handles+16*j
                    put(batch+8*i, "Q", h)
                    if op in ("add", "move"):
                        v = box(len(ops)+i)
                        put(p+32*i, "8f", *v[:3], 0, *v[3:], 0)
                        volumes.append(read(p+32*i, "3f4x3f"))
                if op == "add":
                    native.call(0xc08250, a, h, p, plus)
                    live[j] = h
                elif op == "remove":
                    native.call(0xc09300, a, h, minus)
                    del live[j]
                elif op == "query":
                    native.call(0xc0ce00, a, h, plus)
                else:
                    put(native.stack+40, "QQ", plus, minus)
                    native.call(0xc0a2f0, a, batch, p, len(ids), limit=500000)
                order = sorted(live, key=lambda i: read(live[i], "I")[0])
                assert [read(live[i], "I")[0] for i in order] == list(range(1, len(order)+1))
                endpoints = []
                for i in ids if volumes else ():
                    slot = read(live[i], "I")[0]
                    y, z, Y, Z, x, X = read(nodes+slot*24, "6H")
                    values = []
                    for axis, pos in zip(axes*2, (x, y, z, X, Y, Z)):
                        key, owner = read(axis+4*pos, "HH")
                        assert owner == slot
                        values.append(key)
                    endpoints.append(values)
                ops.append([op, ids, volumes, endpoints, pairs(plus), pairs(minus), order])

            count = (6, 31, 32, 33, 48, 65)[seed%6]
            for i in range(count):
                run("add", [i])
            for i in range(48):
                if i%6 == 1:
                    run("remove", [rng.choice(list(live))])
                elif i%6 == 4:
                    run("add", [count+i])
                elif i%6 in (0, 3):
                    run("query", [rng.choice(list(live))])
                else:
                    run("move", rng.sample(list(live), min(len(live), (1, 3, 5)[i//3%3])))
            for i in rng.sample(list(live), len(live)):
                run("remove", [i])
            yield dict(bounds=bounds, grid=grid, ops=ops)


def cancel_pairs(native):
    """C03D90: one-to-one cancellation versus counted addition groups."""
    rng = random.Random(0xc03d90)
    with sweep(native, [-8]*3+[8]*3, [[8]*3, [8]*3, [134209536]*3]) as a:
        u, put = native.u, native.movement.put
        h = a+0x1000
        heap, = struct.unpack("<Q", u.mem_read(STUB+32, 8))
        for i in range(128):
            put(h+16*i, "I", 128-i)
        for step in range(192):
            put(STUB+32, "Q", heap)
            n = (0, 1, 31, 32, 33, 48, 64, 96)[step%8]
            m = (31, 32, 33, 64, 81, 0)[step//8%6]
            def pair():
                return rng.sample(range(6 if step//48%2 else 128), 2)
            added = [pair() for _ in range(n)]
            removed = [rng.choice(added)[::-1] if added and i%3 else pair() for i in range(m)]
            for ptr, pairs in ((a+0x3000, added), (a+0x5000, removed)):
                put(ptr, "Qii", ptr+16, len(pairs), 128)
                for i, (x, y) in enumerate(pairs):
                    put(ptr+16+16*i, "QQ", h+16*x, h+16*y)
            native.call(0xc03d90, a+0x3000, a+0x5000, limit=500000)
            def result(ptr):
                length, = struct.unpack("<I", u.mem_read(ptr+8, 4))
                assert length <= 128
                return [[(x-h)//16, (y-h)//16] for x, y in struct.iter_unpack("<QQ", u.mem_read(ptr+16, length*16))]
            yield [added, removed, result(a+0x3000), result(a+0x5000)]


def refresh(native, moving=False):
    """66CEA0 through the real world filter refresh, sweep, cache, then
    tilt and foot rays. Supply world access, listener and agent services."""
    u, base, put = native.u, native.base, native.movement.put
    bounds = [-8]*3+[8]*3
    grid = [[8]*3, [8]*3, [134209536]*3]
    with ExitStack() as stack:
        prepare, trace, cached, read = stack.enter_context(provider(native))
        db = read(base+0x325bb88, "Q")[0]
        wrapper, phantom, service, group, ptr = (db+i for i in (0x1800, 0x1900, 0x2000, 0x2400, 0x2900))
        dispatcher, tls, world, array, objects = (db+i for i in (0x5000, 0x6000, 0x7000, 0x8000, 0x9800))
        agent, listener, stub = db+0x3500, db+0x3600, db+0x3700
        page = base+0x369a000
        if not any(lo <= page <= hi for lo, hi, _ in u.mem_regions()):
            u.mem_map(page, 4096)
            stack.callback(u.mem_unmap, page, 4096)
        assert read(page+0x278, "I")[0] == 0
        stack.callback(u.reg_write, x.UC_X86_REG_GS_BASE, u.reg_read(x.UC_X86_REG_GS_BASE))
        u.reg_write(x.UC_X86_REG_GS_BASE, tls)
        put(tls+0x58, "Q", tls+0x100)
        put(tls+0x100, "Q", tls+0x200)
        put(tls+0x968, "I", 0x55)
        put(phantom, "Q", base+0x19f4688)
        put(phantom+0x10, "Q", world)
        put(phantom+0x20, "Q", db+0x3200)
        put(db+0x3218, "I", 5)
        put(db+0x1000+0x218, "I", 1 << 18)
        put(wrapper, "Q", db+0x3900)
        put(db+0x3900+0x138, "QQ", db+0x310, db+0x306)
        put(service, "Q", db+0x3b00)
        put(db+0x3b00+0x140, "Q", stub)
        put(world+0xc8, "QQ", db+0x3000, group)
        put(world+0x418, "I", 64)
        put(group+0x10, "Q", base+0x1a82618)
        put(db+0x3000, "Q", dispatcher)
        put(dispatcher+0xab0, "Q", stub+16)
        put(agent, "Q", agent+8)
        put(agent+8+0x38, "QQ", stub+32, stub+33)
        put(phantom+0xd0, "QI", listener, 1)
        put(listener, "QQQQ", listener+8, listener+16, stub+48, stub+32)
        if moving:
            put(world+0x41c, "I", 64)
            put(world+0xa0, "Q", db+0x7800)
            put(db+0x7800+8*(2*8+1), "Q", db+0x7b00)
            put(db+0x7b00, "Q", base+0x19f4f98)
            for i, vector in enumerate(grid):
                put(db+0x3030+i*16, "4f", *vector, 0)
        for i, value in enumerate((world, agent)):
            u.mem_write(stub+i*16, b"\x48\xb8"+struct.pack("<Q", value)+b"\xc3")
        u.mem_write(stub+32, b"\xc3\xc3")
        u.mem_write(stub+48, bytes.fromhex("488b4208 0fb64030 894210 c3"))
        changes, motion = [], {}

        def watch(u, at, size, _):
            if at == base+0xb66c20:
                changes.append(["agents", -1])
                return
            if at == base+0xb6f9f0:
                motion["box"] = read(u.reg_read(x.UC_X86_REG_RDX), "3f4x3f")
                return
            if at == base+0xc03d90:
                motion["raw"] = [read(u.reg_read(reg)+8, "I")[0] for reg in
                                 (x.UC_X86_REG_RCX, x.UC_X86_REG_RDX)]
                return
            if at in (base+0xc04200, base+0xc042b0):
                motion["add" if at == base+0xc04200 else "remove"] = u.reg_read(x.UC_X86_REG_R8D)
                return
            if at == base+0x107c570:
                if not motion:
                    return
                other = u.reg_read(x.UC_X86_REG_R9)
                op = "pair"
            elif at == base+0xb66cc6:
                other = u.reg_read(x.UC_X86_REG_R8)
                op = "update"
            else:
                other = u.reg_read(x.UC_X86_REG_RDX)
                op = {0xb5d5a0: "pair", 0xb66850: "add", 0xb66a50: "remove"}[at-base]
            assert read(tls+0x968, "I")[0] == (0x55 if motion else 0x30)
            assert read(world+0xf8, "I")[0] == 1
            changes.append([op, (other-objects-32)//256])

        extra = (0xb6f9f0, 0xc03d90, 0xc04200, 0xc042b0, 0x107c570) if moving else ()
        for r in (0xb66c20, 0xb66cc6, 0xb5d5a0, 0xb66850, 0xb66a50, *extra):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, watch, begin=base+r, end=base+r))
        for seed in range(32):
            native.call(0x107cbd0, group, limit=120000)
            spec = tilt_scene(seed, False)
            spec["shapes"] *= 10 if moving and seed%2 else 5
            spec["shapes"] = [(mask, (*m[:9], m[9]+(1.5 if (j+seed)%7 == 0 else 0), *m[10:]), box)
                              for j, (mask, m, box) in enumerate(spec["shapes"])]
            if moving:
                spec["shapes"] = [(mask, (*m[:9], m[9]+(j//5-2)*.33, m[10]+(j%3-1)*.23, m[11]), box)
                                  for j, (mask, m, box) in enumerate(spec["shapes"])]
                tolerance = (.01, .04, 0, .125)[seed%4]
                capsule = (.15+.025*(seed%3), .13, .52, .26, -.07, -.46, .21)
                put(db+0x3010, "f", tolerance)
                put(db+0x3200, "Q", base+0x19e7248)
                put(db+0x3220, "f12x8f", capsule[0], *capsule[1:4], 0, *capsule[4:], 0)
                put(phantom+0xf0, "16f", 1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,0)
                spec.update(capsule=read(db+0x3220, "f12x3f4x3f"), tolerance=read(db+0x3010, "f")[0])
            prepare(spec)
            put(phantom+0x1a0, "QiiB", array, 0, 64, 0)
            put(phantom+0x49, "b", -36)
            rows, volumes = [], []
            with sweep(native, bounds, grid) as a:
                put(world+0x88, "Q", a)
                for j in range(-1, len(spec["shapes"])):
                    body = phantom if j == -1 else objects+256*j
                    if j == -1:
                        limits = [-.25]*3+[.25]*3
                    else:
                        put(body+0x40, "b", -32)
                        put(body+0x48, "Bb", 1, -36)
                        # Conservative supplied AABBs for the oriented boxes.
                        center = spec["shapes"][j][1][9:]
                        limits = [v+s for s in (-.875, .875) for v in center]
                    if moving:
                        native.call(0xb3b840 if j == -1 else 0xb37190, read(body+32, "Q")[0],
                                    body+(0xf0 if j == -1 else 128), 0, ptr, xmm2=tolerance*.5)
                    else:
                        put(ptr, "8f", *limits[:3], 0, *limits[3:], 0)
                    volumes.append(read(ptr, "3f4x3f"))
                    put(a+0x3000, "Qii", a+0x3010, 0, 64)
                    native.call(0xc08250, a, body+0x44, ptr, a+0x3000)
                heap = read(STUB+32, "Q")[0]

                def order():
                    n = read(phantom+0x1a8, "I")[0]
                    return [(read(array+16*i+8, "Q")[0]-objects-32)//256 for i in range(n)]

                for i in range(24):
                    changes.clear()
                    trace.clear()
                    motion.clear()
                    put(STUB+32, "Q", heap)
                    # Compact a slot outside the phantom. The tail may
                    # already be cached; +24 is read again on a dirty sort.
                    removed = None
                    if not moving and i in (4, 12, 19):
                        removed = (-seed)%7 + 7*(4, 12, 19).index(i)
                        put(a+0x3000, "Qii", a+0x3010, 0, 64)
                        native.call(0xc09300, a, objects+256*removed+0x44, a+0x3000)
                        assert all(read(a+0x3018+16*n, "Q")[0] != phantom+0x44
                                   for n in range(read(a+0x3008, "I")[0]))
                    word = (0x000c001e, 0x000c001e, 0x000c801e, 0x000c801e,
                            0x000c401e, 0x0000001e, 0x8abc002c, 0x000c001e)[i%8]
                    mask = (0, 2, 1 << 30)[i//8]
                    put(group+0x3d0, "Q", mask)
                    veto = [j for j in range(len(spec["shapes"])) if (j+seed+3*i)%9 == 0]
                    for j in range(len(spec["shapes"])):
                        put(objects+256*j+0x50, "B", j in veto)
                    if moving and i%6:
                        word = read(phantom+0x4c, "I")[0]
                        t = (i+seed)%8
                        pos = ((-1.6, 1.6, .05, -.13, 1, -.32, 0, 0)[t],
                               (t%4-2)*.2, (.0, .8, -.3)[(i+seed)%3])
                        put(ptr+48, "4f", *pos, 0)
                        if i%3 == 1:
                            basis = spec["shapes"][i%5][1][:9]
                            put(ptr, "12f", *(v for k in range(3) for v in (*basis[3*k:3*k+3], 0)))
                            native.call(0xb65e30, phantom, ptr, limit=300000)
                        else:
                            put(db+0x17a8, "2f", .05, .025)
                            native.call(0xb9dda0, db+0x1700, ptr+48, limit=300000)
                        motion.update(full=i%3 == 1, frame=read(phantom+0xf0, "3f4x3f4x3f4x3f"),
                                      cached=read(phantom+0x50, "3I4x3I"))
                    else:
                        native.call(0x66cea0, wrapper, word, limit=200000)
                        assert ["agents", -1] in changes
                    assert read(phantom+0x4c, "I")[0] == word
                    assert read(tls+0x968, "I")[0] == 0x55 and not read(world+0xf8, "I")[0]
                    before, dirty = order(), read(phantom+0x1b0, "B")[0]
                    put(ptr+16, "4f", 0, 0, .75, 0)
                    native.call(0x10ca760, ptr, db+0x1000, 0, ptr+96, limit=200000)
                    height = read(ptr+104, "f")[0]
                    put(ptr, "8f", 0, 0, 24, 0, 0, 0, -16, 0)
                    put(native.stack+40, "QQ", ptr+48, ptr+64)
                    native.call(0x54af00, cached, ptr+32, ptr, ptr+16, limit=200000)
                    hit = read(ptr+48, "f12x3f") if read(ptr+32, "B")[0] else None
                    rows.append(dict(word=word, mask=mask, veto=veto, removed=removed, changes=changes.copy(), before=before,
                                     dirty=dirty, after=order(), height=height, hit=hit, trace=trace.copy()))
                    if motion:
                        rows[-1]["motion"] = motion.copy()
            yield dict(scene=spec, bounds=bounds, grid=grid, volumes=volumes, rows=rows)
