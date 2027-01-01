"""BF1210 / BF0FE0: persistent hierarchy controller with active bodies."""
import struct
from contextlib import ExitStack
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_tracks import transform


def motion_state(get, m):
    return dict(body=get(m+0x20, "36f"), velocity=get(m+0xe0, "3f4x3f"),
                delta=get(m+0xb0, "4f"), phase=get(m+17, "B")[0],
                history=[(*get(m+0x100+j*16, "4f"), *get(m+0x120+j*4, "I"),
                          *get(m+18+j*2, "H")) for j in range(2)])


def angular_stream(native, get, stream, scratch, count, seed):
    """Prebuilt Jacobians. Byte zero of the first float also carries the
    opcode; use the actual packed axis for the differential."""
    put = native.movement.put
    groups, cursor, results = [], stream, scratch
    for j in range(1+seed%3):
        first = 1+(seed+j)%count
        second = (first+1)%(count+1)
        if j == 0 and seed%2:
            first, second = second, first
        put(cursor, "B3xHH", 1, first, second)
        cursor += 32
        rows = []
        for k in range(1+(seed//3+2*j)%5):
            n = seed+3*j+k
            op = 12+(n if seed%5 else seed+j)%4
            put(cursor, "8f", .3+.02*k, -.6, .25, .17+.02*j, -.42, .35, -.55, .25*(n%9-4))
            put(cursor, "B", op)
            extra = {12: (), 13: (.125, .375, .6), 14: (.25*(n%4),),
                     15: (.17, -.23, .125*(n%3-1), .65, .35)}[op]
            put(cursor+32, f"{len(extra)}f", *extra)
            nr = (1, 1, 2, 3)[op-12]
            put(results, f"{nr}f", *(.03125*(n%5-2), 1, .2)[:nr])
            rows.append(dict(op=op, axes=get(cursor, "8f"), extra=get(cursor+32, f"{len(extra)}f"),
                             initial=get(results, f"{nr}f")))
            results += nr*4
            cursor += (32, 48, 48, 64)[op-12]
        groups.append(dict(first=first, second=second, rows=rows))
    put(cursor, "B", 0)
    return groups, (results-scratch)//4


def motor_data(native, get, slot, motor, seed):
    put = native.movement.put
    kind = (1, 2, 1, 3, 1, 0)[seed%6]
    put(slot, "Q", motor if kind else 0)
    put(motor+16, "B", kind)
    put(motor+24, "6f", -12, (0, 2.3, 300, 41)[seed//3%4], .25+.2*(seed%4),
        .18*(seed%6), .6+seed%5, .15*(seed%4))
    if kind == 2:
        put(motor+40, "I", seed//5%2)
    if kind == 3:
        put(motor+32, "ff", (3, 5000, 1e6)[seed//6%3], .25*(seed%7))
    return dict(motor=kind, settings=get(motor+24, "6f" if kind == 1 else "4f"),
                use_target=bool(get(motor+40, "B")[0]))


def hinge_atoms(native, get, data, runtime, seed):
    """Construct an actual limited hinge."""
    put = native.movement.put
    native.call(0xb64410, data)
    assert get(data+0xc4, "3H") == (64, 68, 16)
    assert [get(data+i, "H")[0] for i in (32, 176, 192, 216, 228, 244, 248)] == [2, 23, 18, 17, 14, 12, 5]
    enabled = seed//6%4 != 0
    native.call(0xb64c60, data, 0, int(enabled))
    motor = motor_data(native, get, data+0xd0, data+0x140, seed)
    put(data+0xcc, "f", .23*(seed%23-11))
    put(data+0xe0, "f", (0, 2.5, 550)[seed%3])
    put(data+0xe6, "B", seed%7 != 0)
    put(data+0xe8, "3f", -.17*(1+seed%5), .21*(seed%7), .17*(seed%6))
    for k in range(5):
        put(runtime+k*8, "ff", .3*k, .22*(k+seed%17-8))
    put(runtime+20, "f", 1.15*(seed%13-6))
    put(runtime+64, "B3xf", seed//7%2, .37*(seed%11-5))
    return dict(enabled=enabled, **motor, target=get(data+0xcc, "f")[0],
                torque=get(data+0xe0, "f")[0], limited=bool(get(data+0xe6, "B")[0]),
                limits=get(data+0xe8, "3f"), prior=get(runtime+64, "B3xf"))


def ragdoll_atoms(native, get, data, runtime, motors, seed):
    put = native.movement.put
    native.call(0xb64e80, data)
    assert get(data+0xc4, "2H") == (96, 100)
    assert [get(data+i, "H")[0] for i in (32, 176, 192, 288, 300, 320, 340, 360)] == [2, 23, 19, 17, 15, 16, 16, 5]
    enabled = seed//5%4 != 0
    native.call(0xb65880, data, 0, int(enabled))
    controls = [motor_data(native, get, data+0x100+8*j, motors+j*64, seed+5*j) for j in range(3)]
    put(data+0x190, "4f", *transform(0, .13*(seed%47-23), seed%3)[4:8])
    native.call(0xaa3f40, data+0xd0, data+0x190)
    put(data+0x128, "f", (0, 2, 50, 500)[seed%4])
    put(data+0x146, "B", 56 if seed%3 else 0)
    for k in range(12):
        put(runtime+k*8, "ff", .075*k, .13*(k+seed%17-8))
    put(runtime+96, "3Bxfff", *((seed>>k)&1 for k in range(3)), *(.31*((seed+k)%13-6) for k in range(3)))
    put(runtime+112, "f", .11*(seed%11))
    return dict(enabled=enabled, controls=controls, target=get(data+0xd0, "12f"),
                torque=get(data+0x128, "f")[0], prior=get(runtime+96, "3Bx4f"),
                limits=[get(data+i, "3f") for i in (0x134, 0x148, 0x15c)], stabilize=bool(seed%3))


def contact_atoms(native, get, atom, seed, mode):
    """Atom 25 with supplied points, properties and manifold history."""
    from native_movement import bits
    put = native.movement.put
    friction = mode in ("friction", "rolling")
    paired = mode in ("paired", "pairedLimits") or (friction and seed%3 == 1)
    count = 2+seed%4 if paired else 1+seed%5
    capacity = min(5, count+seed//5%2)
    stride = (32, 40, 48)[seed//3%3]
    length = 48+capacity*(32+stride)
    put(atom, "4H2xB", 25, length, count, capacity, stride)
    if friction:
        put(atom+16, "HHf", 4 if seed%3 else 0, seed//3%3, .125*(1+seed%5))
        put(atom+32, "4f", 2, .015*(seed%7-3), -.03, .04)
        if mode == "rolling":
            put(atom+24, "4H", *(bits(v) >> 16 for v in
                ((.01, .125, 1, 2)[seed%4], .75, .035*(seed%9-4), -.11)))
    points = []
    for j in range(count):
        k = seed*7+j
        point = atom+48+j*32
        props = atom+48+capacity*32+j*stride
        normal = ((0,0,1), (0,-1,0), (.6,0,.8), (-.8,.6,0), (1,0,0))[k%5]
        if paired and (j%2 and seed%3 or seed%7 == 0):
            normal = points[-1]["point"][3:6] if j else (0,0,1)
        distance = (-.2, -.03125, 0, .002, .1, .5)[k%6]
        if friction and seed%7 == 3:
            normal = (0, 0, (-1)**j)
        flat = friction and seed%13 == 0
        put(point, "8f", 0 if flat else .05*(k%13-6), 0 if flat else .25*j, -.3, 0, *normal, distance)
        code = (0, 0, 1, 24, 53, 95)[k//3%6]
        impulse = .1*(k%7)
        if friction and count == 1 and seed%4:
            impulse = (0.25, 2, 100)[seed%4-1]
        put(props, "2f", impulse, .13*(k%9-4))
        flags = 8 if k%11 == 0 else 0
        if paired:
            code = (1, 24, 53, 95)[k%4] if mode == "pairedLimits" and (seed//4+j//2) & (1 << (j%2)) else 0
            if j%2:
                flags |= 2
        put(props+18, "BB", code, flags)
        if friction:
            coefficient = (0, 2, 24, 55, 75, 120)[k%6]
            put(props+16, "B", coefficient)
        put(props+24, "f", (0, -.01, -.125, -.75, .02)[k//4%5])
        points.append(dict(point=get(point, "3f4x4f"), prior=get(props, "2f16xf"),
                           disabled=bool(k%11 == 0), limit=get(native.base+0x19ba8c0+4*code, "f")[0] if code else None))
        if friction:
            points[-1]["coefficient"] = get(native.base+0x19ba8c0+4*coefficient, "f")[0]
    if paired:
        for j, p in enumerate(points):
            p["paired"] = bool(j%2)
    config = dict(points=points, capacity=capacity, stride=stride)
    if friction:
        config["manifold"] = get(atom+16, "HHf8x4f")
        if mode == "rolling":
            config["rolling"] = get(atom+24, "4H")
    return length, config


def angular_atoms(native, get, segment, arena, rsp, stream, scratch, count, seed, mode):
    """Execute both priority traversals and the C1F070/C243C0 atom compilers."""
    u, put = native.u, native.movement.put
    ragdoll = mode == "ragdoll"
    contact = mode in ("contact", "paired", "pairedLimits", "friction", "rolling")
    hinge, socket = mode in ("hinge", "socket", "ragdoll"), mode in ("socket", "ragdoll")
    table, query = arena+0x300, arena+0x4500
    island, fixed, entries = arena+0x900, arena+0x3900, arena+0x4600
    bodies = [fixed]+[get(table+8*j, "Q")[0] for j in range(count)]
    put(fixed+0x170, "16f", *(float(i in (0, 5, 10)) for i in range(16)))
    for body in bodies:
        put(body+0x100, "QH", 0, 0)
    # B6E3DB fills query input from solver info, including the microstep duration.
    u.reg_write(x.UC_X86_REG_RCX, arena+0x4000)
    u.reg_write(x.UC_X86_REG_R15, arena+0x200)
    u.reg_write(x.UC_X86_REG_RSP, query-0x50)
    segment(0xb6e3db, 0xb6e4ce)
    u.reg_write(x.UC_X86_REG_RSP, rsp)
    inputs = []
    for j in range(1+seed%(3 if ragdoll or mode == "rolling" else 4 if mode == "friction" else 5)):
        owner = 1+(seed//5+j*3)%count
        other = (owner+1)%(count+1)
        first, second = (owner, other) if (seed+j)%2 else (other, owner)
        priority = (seed+3*j)%7
        atom, runtime = arena+0x5000+j*0x200, arena+0x6000+j*0x100
        u.mem_write(atom, bytes(512))
        u.mem_write(runtime, bytes(256))
        cursor = atom
        if hinge:
            data = atom
            config = (ragdoll_atoms(native, get, data, runtime, arena+0x6600+j*256, seed+19*j)
                      if ragdoll else hinge_atoms(native, get, data, runtime, seed+19*j))
            atom += 32
        local = []
        if not contact and (hinge or (seed+j)%3):
            put(atom, "H", 2)
            for h in range(2):
                p = atom+16+h*64
                q = transform(0, .11*(seed+5*j+h), h)[4:8]
                if ragdoll and seed%8 == 0:
                    q = (0, 0, 0, 1)
                put(p+48, "4f", *q)
                native.call(0xaa3f40, p, p+48)
                if socket:
                    put(p+48, "4f", -.03*(j+1), .17*h, .07*(seed%5-2), 0)
                local.append(get(p, "16f" if socket else "12f"))
            cursor += 144
        if contact:
            length, config = contact_atoms(native, get, atom, seed+19*j, mode)
            slots = 0
        elif hinge:
            length, slots = 0xd8, 5
            if socket:
                length, slots = (0x158, 12) if ragdoll else (0xe8, 8)
                ball = data+(0x168 if ragdoll else 0xf8)
                code = (0, 1, 24, 48, 56)[(seed+j)%5]
                bound = (None, .015625, 2, None, 300, 0)[(seed+3*j)%6]
                put(ball+4, "B", code)
                if bound is not None:
                    put(ball+8, "f", bound)
                config.update(bound=bound, factor=get(native.base+0x19ba8c0+4*code, "f")[0])
        else:
            axis = (seed//3+j)%3
            kind = (12, 13, 13, 13)[(seed//7+j)%4]
            locks = 2 if kind == 12 else 1+(seed//7+j-1)%4
            put(cursor, "HBB", kind, axis, locks)
            cursor += 4
            friction = 1+(seed//4+j)%3
            start = (seed+j)%(4-friction)
            enabled = (seed+j)%6 != 0
            put(cursor, "HBBB3xf", 17, enabled, start, friction, (0, .37, 5, 700)[(seed//6+j)%4])
            length, slots = cursor+12-atom, locks+friction
            for k in range(slots):
                put(runtime+k*8, "ff", -.3*j, .17*(k+j-2))
            config = dict(kind=kind, axis=axis, locks=locks, start=start, friction=friction,
                          enabled=enabled, torque=get(cursor+8, "f")[0])
        body = bodies[owner]
        n = get(body+0x108, "H")[0]
        entry = entries+0x140*(owner-1)+64*n
        put(body+0x100, "QH", entry-64*n, n+1)
        put(entry, "4QHBB12xQ", atom-16, bodies[first], bodies[second], atom,
            length, 0, priority, runtime)
        inputs.append(dict(owner=owner, first=first, second=second, priority=priority, local=local,
            **config, history=get(runtime, f"{2*slots}f")))
    # Restore the registers live at B88D04 after the independent setup calls.
    for reg, value in ((x.UC_X86_REG_RSP, rsp), (x.UC_X86_REG_RBP, rsp+0x100),
                       (x.UC_X86_REG_RBX, table), (x.UC_X86_REG_RDI, count), (x.UC_X86_REG_R12, island),
                       (x.UC_X86_REG_R13, stream+0x800), (x.UC_X86_REG_R14, query),
                       (x.UC_X86_REG_R15, scratch), (x.UC_X86_REG_RCX, 0), (x.UC_X86_REG_RDX, 0)):
        u.reg_write(reg, value)
    put(island+0x1c, "I", 128)
    u.mem_write(stream, bytes(0x800))
    segment(0xb88d04, 0xb8918f)
    groups, cursor, results = [], stream, scratch
    while get(cursor, "B")[0]:
        header, first, second, runtime = get(cursor, "H2xHHQ")
        index = (runtime-arena-0x6000)//256
        if contact:
            index = (runtime-arena-0x5000)//512
            config = inputs[index]
            assert header == 1+256*config["stride"]
            assert runtime == arena+0x5030+512*index+32*config["capacity"]
        else:
            assert header == 0x801
        cursor += 32
        rows = []
        while (op := get(cursor, "B")[0]) not in (0, 1):
            if op == 25:
                assert get(cursor+72, "Q")[0] == arena+0x5010+512*index
                assert get(cursor+80, "H")[0] == config["rolling"][0]
                rows.append(dict(op=op, rolling=get(cursor, "17f"), initial=get(results, "3f")))
                cursor += 96
                results += 12
                continue
            if op in (23, 24):
                offset, nr = (96, 3) if op == 23 else (128, 4)
                assert get(cursor+offset+(8 if op == 23 else 16), "Q")[0] == arena+0x5010+512*index
                rows.append(dict(op=op, friction=get(cursor, "24f"), spin=get(cursor+96, "8f") if op == 24 else None,
                    gains=get(cursor+offset, f"{nr-1}f"), initial=get(results, f"{nr}f")))
                cursor += 112 if op == 23 else 160
                results += 4*nr
                continue
            if op == 21:
                for k in range(2):
                    rows.append(dict(op=op, linear=get(cursor+48*k, "12f"), initial=get(results+4*k, "f")))
                rows[-2]["cross"] = get(cursor+96, "f")[0]
                cursor += 112
                results += 8
                continue
            if op in (5, 6, 17, 19):
                rows.append(dict(op=op, linear=get(cursor, "12f"), initial=get(results, "f")))
                cursor += 48
                results += 4
                continue
            if op == 3:
                cursor += 16
                continue
            assert op in (12, 13, 14, 15), (hex(cursor), op)
            nr = (1, 1, 2, 3)[op-12]
            ne = (0, 3, 1, 5)[op-12]
            rows.append(dict(op=op, axes=get(cursor, "8f"), extra=get(cursor+32, f"{ne}f"),
                             initial=get(results, f"{nr}f")))
            results += nr*4
            cursor += (32, 48, 48, 64)[op-12]
        groups.append(dict(first=first, second=second, rows=rows, index=index))
        if contact:
            groups[-1]["properties"] = runtime
    assert len(groups) == len(inputs)
    return inputs, groups, (results-scratch)//4


def accumulators(native, solve=False, angular=False, *, arena=0x1f60000, batches=384):
    """Run the B889C0 boundaries with supplied velocities or the real
    C12E20 iteration loop and an empty or angular constraint stream."""
    import math
    from native_movement import bits
    u, base, put = native.u, native.base, native.movement.put
    info, step, table, output = arena, arena+0x200, arena+0x300, arena+0x400
    contact = angular in ("contact", "paired", "pairedLimits", "friction", "rolling")
    socket = angular in ("socket", "ragdoll") or contact
    atoms = angular in ("atoms", "hinge") or socket
    if atoms:
        info = arena+0x42c0
    rsp = native.stack-0x1208
    rbp = rsp+0x100
    def get(p, fmt):
        return struct.unpack("<"+fmt, u.mem_read(p, struct.calcsize("<"+fmt)))

    def segment(start, end):
        u.emu_start(base+start, base+end, count=500000)
        assert u.reg_read(x.UC_X86_REG_RIP) == base+end

    def record(a):
        return dict(header=get(a, "BB2xIf"), velocity=get(a+16, "3f4x3f"),
                    inverse=get(a+48, "4f"), basis=get(a+64, "12f"), center=get(a+112, "3f"))

    with ExitStack() as stack:
        u.mem_map(arena, 0x7000)
        stack.callback(u.mem_unmap, arena, 0x7000)
        if atoms:
            u.ctl_remove_cache(base+0xb6e3db, base+0xb6e4d4)
            stack.callback(u.ctl_remove_cache, base+0xb6e3db, base+0xb6e4d4)
        if solve:
            u.mem_map(base+0x3271000, 4096)
            stack.callback(u.mem_unmap, base+0x3271000, 4096)
            def observe(u, at, size, _):
                if at == base+0xc16813:
                    passes.append(dict(results=get(scratch, f"{size_results}f"),
                        velocities=[get(output+128*j+32, "3f") for j in range(count+1)]))
                    if socket:
                        passes[-1]["linear"] = [get(output+128*j+16, "3f") for j in range(count+1)]
                    return
                for j, row in enumerate(rows):
                    a = output+128*(j+1)
                    row["iterations"].append(get(a+16, "3f4x3f20x3f4x3f"))
            at = base+0xc16884
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, observe, begin=at, end=at))
            if angular:
                at = base+0xc16813
                stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, observe, begin=at, end=at))
        for i in range(batches):
            count = 1+i%8
            start, dt = (i%32)*.0625, (.015625, .03125, .0625)[i%3]
            put(step, "4f", start, start+dt, dt, 1/dt)
            flags = (i//2%4, i//3%2)
            put(info+0x125, "BB", *flags)
            rows = []
            u.mem_write(output, b"\x3d"*(128*(count+2)))
            for j in range(count):
                k = i*13+7*j
                kind = (i//8+j)%8
                if solve:
                    kind = (2, 3, 4, 5, 6, 7)[(i//8+j)%6]
                m = arena+0x1150+0x300*j
                put(table+8*j, "Q", m-0x150)
                put(m-0x58, "I", 128*(j+1) if i%2 else 0)
                u.mem_write(m, bytes(0x140))
                put(m+16, "BBHH", kind, (0, 3, 15, 255)[k%4], k%67, (k//5)%66)
                q = transform(0, -.05*k, j%3)[4:8]
                if i%3:
                    q = [math.sin(.13*k), math.cos(.015*k), math.sin(.02*k), .78]
                    length = math.sqrt(sum(x*x for x in q))
                    q = [x/length for x in q]
                if angular == "ragdoll" and i%8 == 0:
                    q = (0, 0, 1, 0) if i%16 else (0, 0, 0, 1)
                put(m+0x60, "20f", .25*k, -.3*j, .13, start-(k%7-2)*dt,
                    .1, .2*k, -.75*j, (0, 8, 32, 128)[k%4],
                    *transform(0, .03*k, k%3)[4:8], *q,
                    .1, .15*j, -.3, 0)
                put(m+0x50, "4f", .2*j, .1*k, .25, 0)
                if socket:
                    put(m+0x50, "4f", .2*j, .1*(k%5), .25, 0)
                    put(m+0x60, "3f", .25*j, -.03*j, .13)
                    put(m+0x70, "3f", .1, .2*(k%4), -.075*j)
                native.call(0xaa3f40, m+0x20, m+0x90)
                put(m+0xd0, "4f", .5+.07*(k%13), .7, 2.75, .3)
                put(m+0xe0, "8f", .17*k, .5, -j, 0, -.33*j, .1*k, .2, 0)
                if solve:
                    speed = (0, .03125, .25, 1, 4, 21, 1e6)[k%7]
                    if socket:
                        speed = min(speed, 33)
                    put(m+0xe0, "8f", speed, .04*j, -.3*speed, 0, .5*speed, -speed, .01*j, 0)
                factors = ((0, .125, 2, 128)[k%4], .25*(k%6), (0, .5, 1, 1.25)[k%4], .5*(k%5-1))
                linear_limit, angular_limit = (31*k+7)%256, (47*k+5)%256
                put(m+0xc0, "f3H3B", .75, *(bits(v)>>16 for v in factors[:3]), linear_limit, angular_limit, j%5)
                put(m+0x132, "H", bits(factors[3])>>16)
                put(info+0x74+28*(j%5), "ffHH", 1, 1e5, 0x3e80, 0x4100)
                rows.append(dict(kind=kind, factors=factors, inverse=get(m+0xd0, "4f"), quality=j%5,
                    limits=[get(base+0x19ba8c0+4*b, "f")[0] for b in (linear_limit, angular_limit)],
                    initial=motion_state(get, m)))
            for reg, value in ((x.UC_X86_REG_RSP, rsp), (x.UC_X86_REG_RBP, rbp), (x.UC_X86_REG_R10, 0)):
                u.reg_write(reg, value)
            put(rsp+0x68, "Q", output)
            put(rbp+0x800, "QQQQ", step, info, 0, arena+0x900)
            put(rbp+0x830, "QI", table, count)
            segment(0xb88c35, 0xb88d04)
            assert get(output+128*(count+1), "B") == (3,)
            fixed = record(output)
            for j, row in enumerate(rows):
                m, a = arena+0x1150+0x300*j, output+128*(j+1)
                assert get(m-0x58, "I") == (128*(j+1),)
                if row["kind"] == 1:
                    assert u.mem_read(a, 128) == b"\x3d"*128
                row.update(acc=record(a), damped=get(m+0xe0, "3f4x3f"))
                if solve:
                    row["iterations"] = []
                    continue
                k = i*13+7*j
                # Final velocities and separate sweep sums are independent.
                speed = (0, .5, 2, 13, 70, 1e6)[k%6]
                put(a+16, "8f", .7*j, -i, .75, 0, -j, .7, i*.25, 0)
                put(a+64, "8f", -speed, j, .3, 0, .25, speed*2, -.12*k, 0)
            extra = {}
            if solve:
                n = (1, 2, 3, 4, 7, 8)[(i+i//8)%6]
                put(info, "f", (0, .25, 1, 2)[i%4])
                put(info+16, "4f", .125*dt/n, 0, -9.81*dt/n, 0)
                put(info+48, "4f", *[(.5, 1, 1.25)[i//4%3]]*4)
                put(info+64, "4f", *[(1, 2, .8)[i//5%3]]*4)
                put(info+0x114, "IIff", n, 1+i%3, 1/(1+i%3), 1/n)
                for j in range(5):
                    put(info+0x64+28*j, "4f", .25*j, .5, .25+.125*j, .03125*j)
                stream, scratch = arena+0x3000, arena+0xb00
                if angular:
                    passes = []
                    put(info+8, "f", .7)
                    if atoms:
                        if angular == "hinge" or socket:
                            put(info+4, "f", (0, .05, .6, 1, .95)[i%5])
                            extra["limitGain"] = get(info+4, "f")[0]
                        if socket:
                            put(info+0x50, "f", (.5, .99, 1, 2)[i%4])
                            extra["exportScale"] = get(info+0x50, "f")[0]
                        put(info+0x54, "f", .31+.09*(i%4))
                        if angular in ("friction", "rolling"):
                            put(info+0x58, "ff", (.5, .99, 1, 2)[i//3%4], (0, .1, .6, 1)[i%4])
                            extra["friction"] = get(info+0x58, "ff")
                        put(info+0x10c, "ff", dt/n, n/dt)
                        put(rbp-0x80, "Q", scratch)
                        put(rsp+0x50, "Q", stream)
                        inputs, groups, size_results = angular_atoms(native, get, segment, arena, rsp, stream, scratch,
                            count, i, angular)
                        extra.update(atoms=inputs, tau=get(info+0x54, "f")[0])
                    else:
                        groups, size_results = angular_stream(native, get, stream, scratch, count, i)
                    extra.update(groups=groups, passes=passes, repeats=1+i%3, damping=get(info+8, "f")[0])
                put(rbp-0x80, "Q", scratch)
                put(rsp+0x50, "Q", stream)
                segment(0xb8918f, 0xb891b2)
                assert u.reg_read(x.UC_X86_REG_EAX) == 1
                assert all(len(r["iterations"]) == n for r in rows)
                if angular:
                    assert len(passes) == n*(1+i%3)
                if atoms:
                    segment(0xb89232, 0xb89247)
                    if contact:
                        extra["contacts"] = []
                        for k in range(get(stream, "I")[0]):
                            flag, c, props = get(stream+16+32*k, "I4xQQ")
                            j = (c+16-arena-0x5000)//512
                            first_prop = arena+0x5030+512*j+32*inputs[j]["capacity"]
                            assert flag == 0x10000
                            extra["contacts"].append([j, (props-first_prop)//inputs[j]["stride"]])
                    elif socket:
                        extra["breaches"] = [(get(stream+24+32*j, "Q")[0]+16-arena-0x5000)//512
                                             for j in range(get(stream, "I")[0])]
                    for j, entry in enumerate(inputs):
                        entry["runtime"] = get(arena+0x6000+256*j, f"{len(entry['history'])}f")
                        if contact:
                            p = arena+0x5030+j*512+32*entry["capacity"]
                            entry["runtime"] = [get(p+k*entry["stride"], "2f16xf") for k in range(len(entry["points"]))]
                            if angular in ("friction", "rolling"):
                                entry["solved"] = get(arena+0x5010+j*512, "HHf8x4f")
                            if angular == "rolling":
                                entry["rolled"] = get(arena+0x5018+j*512, "4H")
                        elif angular == "ragdoll":
                            entry["saved"] = get(arena+0x6060+256*j, "3Bx4f")
                        elif angular in ("hinge", "socket"):
                            entry["saved"] = get(arena+0x6040+256*j, "B3xf")
                extra["solver"] = dict(steps=n, gravity=get(info+16, "3f"), threshold=get(info, "f")[0],
                    scale=get(info+48, "f")[0], inverse=get(info+64, "f")[0],
                    classes=[get(info+0x64+28*j, "4f") for j in range(5)])
            for j, row in enumerate(rows):
                a = output+128*(j+1)
                row.update(final=get(a+16, "3f4x3f"), sums=get(a+64, "3f4x3f"))
                if solve:
                    row["orientation"] = get(a+96, "4f")
            u.reg_write(x.UC_X86_REG_R13, count)
            segment(0xb89247, 0xb89275)
            for j, row in enumerate(rows):
                row["result"] = motion_state(get, arena+0x1150+0x300*j)
            yield dict(start=start, dt=dt, flags=flags, rows=rows,
                       minimum=u.reg_read(x.UC_X86_REG_EAX), fixed=fixed, **extra)


def free_motion(native, thin=False, timed=False):
    """B6E5A5, the no-constraint island. Keep both deactivation histories."""
    from native_movement import bits
    u, base, put = native.u, native.base, native.movement.put
    world = 0x1f60000
    island, table, info = world+0x800, world+0x900, world+0x2c0
    def get(p, fmt):
        return struct.unpack("<"+fmt, u.mem_read(p, struct.calcsize("<"+fmt)))

    def state(m):
        return motion_state(get, m)

    def segment(start, end):
        u.emu_start(base+start, base+end, count=50000)
        assert u.reg_read(x.UC_X86_REG_RIP) == base+end

    def packed(f):
        return bits(f) >> 16

    def decoded(h):
        return struct.unpack("<f", struct.pack("<I", h << 16))[0]

    with ExitStack() as stack:
        u.mem_map(world, 0x6000)
        stack.callback(u.mem_unmap, world, 0x6000)
        # WorldClock runs through B6CE46. Discard its longer translation
        # before stopping there, and the short one before full steps resume.
        u.ctl_remove_cache(base+0xb6cdb0, base+0xb6cee0)
        stack.callback(u.ctl_remove_cache, base+0xb6cdb0, base+0xb6cee0)
        if thin:
            def observe(u, at, size, _):
                if at == base+0xb83d0e:
                    momentum.append(get(u.reg_read(x.UC_X86_REG_RSP)+0x50, "3f"))
                else:
                    restored.append(get(u.reg_read(x.UC_X86_REG_RSI), "3f"))
            for r in (0xb83d0e, 0xb840c8):
                stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, observe, begin=base+r, end=base+r))
        if timed:
            from native_registration import listener, WorldClock
            registry, arena = stack.enter_context(listener(native))
            wrapper, tls = arena+0x10000, arena+0x30000
            stack.callback(u.reg_write, x.UC_X86_REG_GS_BASE, u.reg_read(x.UC_X86_REG_GS_BASE))
            u.reg_write(x.UC_X86_REG_GS_BASE, tls)
            put(tls+0x10, "Q", 0x100000)
            put(tls+0x58, "Q", tls+0x100)
            put(tls+0x100, "Q", tls+0x200)
            put(tls+0x968, "I", 23)
            native.call(0x104fa60, wrapper, registry)
            stack.callback(native.call, 0xce0ed0, wrapper+0xc530)
            clock = WorldClock(native, stack, wrapper, world, get, integrate=True)
            clock.free_islands(stack, [island])

            def observe(u, at, size, _):
                if at == base+0xb6e5aa:
                    passes.append(dict(flags=get(info+0x125, "3B"), minimum=u.reg_read(x.UC_X86_REG_EAX),
                                       states=list(map(state, motions))))
                else:
                    clears.append((motions.index(u.reg_read(x.UC_X86_REG_RCX)), int(at == base+0xb4f5f0)))
            for r in (0xb6e5aa, 0xb4f5d0, 0xb4f5f0):
                stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, observe, begin=base+r, end=base+r))
        for i in range(48 if timed else 96):
            motions = [world+0x3150+0x300*j for j in range(6 if timed else 1+i%6)]
            put(island+0x60, "QI", table, len(motions))
            put(world+0x20, "4f", .2*(i%3), -.125, -9.81, 0)
            settings = []
            for j, m in enumerate(motions):
                u.mem_write(m, bytes(0x140))
                put(table+8*j, "Q", m-0x150)
                k = i+7*j
                kind = 6 if thin else (1, 2, 3, 4, 5, 7)[(i//2+j)%6]
                if timed:
                    kind = (4, 4, 4, 1, 6, 7)[j]
                    put(m, "Q", base+0x19eb528)
                    put(m-0x20, "Q", island)
                    ref = world+0x5000+j*0x100
                    layer = (None, -1, 8, 32, 33, 9, 0x120, 0x81)[k%8]
                    put(m-0x138, "Q", 0 if layer is None else ref)
                    put(ref+0x10, "Q", 0 if layer == -1 else ref+0x20)
                    put(ref+0x6c, "I", (layer or 0) & 0xffffffff)
                    if layer == -1:
                        layer = None
                phase = (0, 3, 8, 15, 255)[k%5]
                put(m+16, "BBHH", kind, phase, (13*k)%80, (17*k)%80)
                q = transform(0, .13*k, k%3)[4:8]
                put(m+0x70, "16f", j, i*.02, .25, 0, *q, *q, .17, -.032*j, .25, 0)
                native.call(0xaa3f40, m+0x20, m+0x90)
                put(m+0x50, "4f", j, i*.02, .25, 0)
                speed = (0, 1, 17, 103, 1e6)[k%5]
                put(m+0xe0, "8f", speed, .12*j, -speed*.3, 0, .5, speed*2, -.03*i, 0)
                linear, angular = (31*k+7)%256, (47*k+5)%256
                values = list(map(packed, (.32*(k%5), .21*(k%4), (0, .3, 1, 1.75)[k%4], (1, 0, .73, -1)[k%4])))
                put(m+0xc0, "f3H3B", .4+j*.25, *values[:3], linear, angular, j)
                put(m+0x132, "H", values[3])
                if kind == 6:
                    put(m+0xd0, "4f", .3+.05*(k%11), 1.3, (.125, 1, 3.75)[k%3], 1)
                distance = (.0001, .03125, 1e4)[k%3]
                threshold = packed((.0001, .25, 2.5)[(i+j)%3])
                put(info+0x74+28*j, "ffHH", distance, distance*2, threshold, threshold)
                settings.append(dict(kind=kind, factors=list(map(decoded, values)),
                    limits=[get(base+0x19ba8c0+4*b, "f")[0] for b in (linear, angular)],
                    radius=get(m+0xc0, "f")[0], distance=get(info+0x74+28*j, "ff"),
                    threshold=decoded(threshold), initial=state(m)))
                if kind == 6:
                    settings[-1]["inverseInertia"] = get(m+0xd0, "3f")
                if timed:
                    settings[-1]["layer"] = layer
            rows = []
            if timed:
                tolerance = (0, .0001, .00390625)[i%3]
                clock.start(i%2, 0, 0, tolerance)
                put(info+0x125, "3B", 0, 0, 0)
                for frame in range(24):
                    clears, passes = [], []
                    velocity = []
                    for j, m in enumerate(motions[:3]):
                        a = (0, .001, -.001, .0010001, -.02, .25, -2)[(frame+i+j)%7]
                        b = (.5, .001, 0, -.0010001)[(frame+i+j)%4]
                        put(m+0xe0, "8f", a, .0001, 0, 0, 0, b, -.0009, 0)
                        velocity.append(get(m+0xe0, "3f4x3f"))
                    timing = clock.run((.004, .03125, .055, .0078125)[(i+frame)%4], (.016, 1/60, .03125)[i%3])
                    assert len(passes) == len(timing["steps"])
                    rows.append(dict(timing=timing, passes=passes, velocity=velocity, clears=clears,
                                     states=list(map(state, motions))))
                yield dict(gravity=get(world+0x20, "3f"), settings=settings, tolerance=tolerance, rows=rows)
                continue
            sim = world+0xb00
            put(sim+0x28, "f", (0, .03125, 24, 1024)[i%4])
            for frame in range(24):
                momentum, restored = [], []
                # B6CE19 rounds the subtraction before the reciprocal.
                u.reg_write(x.UC_X86_REG_RSP, native.stack-0x88)
                u.reg_write(x.UC_X86_REG_RBX, sim)
                u.reg_write(x.UC_X86_REG_XMM6, bits((.016, .03125, .02)[(i+frame)%3]))
                segment(0xb6cdfc, 0xb6ce46)
                step = get(native.stack-0x68, "4f")
                put(world+0x2b0, "4f", *step)
                put(sim+0x28, "f", step[1])
                put(info+0x125, "BB", frame//4%2, frame//16%2)
                for reg, value in ((x.UC_X86_REG_RSP, native.stack-0x88), (x.UC_X86_REG_R15, world+0x2b0),
                                   (x.UC_X86_REG_RAX, world), (x.UC_X86_REG_RCX, info),
                                   (x.UC_X86_REG_RBX, island), (x.UC_X86_REG_RSI, world)):
                    u.reg_write(reg, value)
                segment(0xb6e261, 0xb6e273)
                segment(0xb6e57d, 0xb6e5aa)
                rows.append(dict(times=step[:2], flags=get(info+0x125, "BB"),
                                 minimum=u.reg_read(x.UC_X86_REG_EAX), states=list(map(state, motions))))
                if thin:
                    assert len(momentum) == len(restored) == len(motions)
                    rows[-1].update(momentum=momentum, restored=restored)
            yield dict(gravity=get(world+0x20, "3f"), settings=settings, rows=rows)


def reactivate(native, driver, instance, character, setup, world, output, bodies, spec, get, stack):
    """ACA320 with attached bodies, live and saved animation and controller replacement."""
    from native_machine import STUB
    from native_ragdoll import commands, sample
    u, base, put = native.u, native.base, native.movement.put
    context, current, previous, other = (world+j for j in (0x300, 0x400, 0x500, 0x600))
    put(context, "Q", character)
    put(context+0x38, "Q", world)
    put(character+0x90, "Q", current)
    put(world+0xf8, "I", 1)
    put(instance+8, "HH", 0x50, 2)
    u.mem_write(other, bytes(u.mem_read(instance, 0x50)))
    for p in (base+0x325a808, STUB+32, 0x121090):
        stack.callback(u.mem_write, p, bytes(u.mem_read(p, 8)))
    put(base+0x325a808, "Q", world+0x700)
    put(0x121090, "Q", STUB+8)
    p = output+16
    u.mem_write(p, sample(native, 4, [commands(4, 0)[1]], raw=True))
    root, local = [p+get(p+20+j*16, "h")[0] for j in (0, 2)]

    def watch(u, at, size, _):
        if at == base+0xb5c280:
            op, b = get(u.reg_read(x.UC_X86_REG_RDX), "B7xQ")
            assert op == 23 and u.reg_read(x.UC_X86_REG_RCX) == world
            row["refresh"].append(bodies.index(b))
            u.reg_write(x.UC_X86_REG_RIP, STUB+8)
        elif at == base+0xac9965:
            row["mapped"] = [get(u.reg_read(x.UC_X86_REG_R15)+48*j, "12f") for j in range(4)]
        elif at == base+0xbf45a0:
            row["from"] = [get(u.reg_read(x.UC_X86_REG_RDX)+48*j, "12f") for j in range(4)]
        else:
            row["calls"].append(at-base)

    for r in (0xb5c280, 0xac9965, 0xbf45a0, 0xbf4310, 0xbf0bb0, 0xbf0ed0):
        stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, watch, begin=base+r, end=base+r))
    for i in range(384):
        step = i%8
        if not step:
            put(STUB+32, "Q", native.machine_scratch)
            put(driver+0x98, "Q", 0)
        active = step != 5
        saved = bool((i//3)%2)
        dt = (.03125, 0, -.125, .016, .02)[i%5]
        scale = (.5, 1, 1.25, 2)[i%4]
        identity = int(step in (2, 3, 5, 6))
        put(driver+0x88, "Q", (instance, other)[identity])
        put(driver+0xc4, "B", active)
        put(driver+0xa8, "QI", previous if saved else 0, 3)
        put(driver+0x20, "12f", *transform(.23*i, -.13*i, (i+1)%3))
        put(setup+0xa0, "f", scale)
        put(root, "12f", *transform(.12*i, .05*i, i%3))
        prefix = (i//2)%4
        put(p+0x32, "h", prefix)
        for j in range(3):
            put(local+48*j, "12f", *transform(.03*i+j, -.01*i, j))
            put(current+48*j, "12f", *transform(.17*i-j, -.035*i, j))
            put(previous+48*j, "12f", *transform(.3*j, .021*i, (j+1)%3))
        row = dict(step=step, active=active, identity=identity, dt=dt, scale=scale, saved=saved,
                   root=get(root, "12f"), prior=get(driver+0x20, "12f"),
                   locals=[get(local+48*j, "12f") for j in range(prefix)],
                   current=[get(current+48*j, "12f") for j in range(3)],
                   previous=[get(previous+48*j, "12f") for j in range(3)],
                   calls=[], refresh=[], initial=[])
        if not i:
            reference = get(get(setup+0x20, "Q")[0]+0x38, "Q")[0]
            row.update(mapper=spec, reference=[get(reference+48*j, "12f") for j in range(3)])
        for j, b in enumerate(bodies):
            put(b+16, "Q", world)
            put(b+0x130, "Q", world)
            put(b+0x150, "Q", base+0x19eb900)
            put(b+0x160, "B", 1)
            put(b+0x1bc, "f", i*.1+j)
            put(b+0x1f0, "4f", .1*j, .125, -.25, 0)
            row["initial"].append(get(b+0x1bc, "f48x3f"))
        native.call(0xaca320, driver, context, output, xmm3=dt, limit=500000)
        controller = get(driver+0x98, "Q")[0]
        assert get(driver+0xc4, "B")[0] == 0
        row.update(owner=(instance, other).index(get(controller+0x58, "Q")[0]),
                   refs=[get(a+10, "H")[0] for a in (instance, other)],
                   history=[get(get(controller+0x48, "Q")[0]+64*j, "3f4x4f3f4x3f") for j in range(4)],
                   frames=[get(b+0x170, "36f") for b in bodies],
                   velocities=[get(b+0x230, "3f4x3f") for b in bodies])
        if step == 7:
            native.call(0xbf0ed0, controller)
            assert row["calls"].pop() == 0xbf0ed0
            assert all(get(a+10, "H")[0] == 2 for a in (instance, other))
        yield row


def controllers(native):
    """BF0BB0 constructor, first default step and BF0ED0 teardown."""
    from native_machine import STUB
    u, base, put = native.u, native.base, native.movement.put
    c = 0x1f50000
    instance, rig, array, parents, mapping, root, local, island = (
        c+i for i in (0x100, 0x200, 0x300, 0x400, 0x500, 0x700, 0x800, 0x4c00))

    def get(p, fmt="Q"):
        return struct.unpack("<"+fmt, u.mem_read(p, struct.calcsize("<"+fmt)))

    with ExitStack() as stack:
        u.mem_map(c, 0x5000)
        stack.callback(u.mem_unmap, c, 0x5000)
        for p in (base+0x325a808, STUB+32):
            stack.callback(u.mem_write, p, bytes(u.mem_read(p, 8)))
        put(base+0x325a808, "Q", island+64)
        put(island+0x32, "B", 4)
        put(instance+0x40, "Q", rig)
        put(instance+8, "HH", 0x50, 2)
        for i in range(256):
            put(STUB+32, "Q", native.machine_scratch)
            count = (1, 3, 5, 9, 19)[i%5]
            depth = i//5%4
            bones, tree = [], []
            for j in range(count):
                if j == 0:
                    p = -1
                else:
                    p = bones.index((j-1)//2 if i%2 else j-1)
                for _ in range(depth if j == count-1 or j%3 == 0 else 0):
                    tree.append(p)
                    p = len(bones)
                    bones.append(-1)
                tree.append(p)
                bones.append(j)
            if not depth:
                bones = bones[1:]+bones[:1]
            elif i%3 == 0 and count > 2:
                tree.append(bones.index(0))
                bones.append(count-1)
            bodies = [c+0x1000+j*0x300 for j in range(count)]
            put(instance+0x10, "QI", array, count)
            put(instance+0x30, "QI", mapping, len(bones))
            put(rig+24, "QI", parents, len(tree))
            put(rig+48, "I", len(tree))
            put(mapping, f"{len(bones)}i", *bones)
            put(array, f"{count}Q", *bodies)
            put(parents, f"{len(tree)}h", *tree)
            put(root, "12f", *transform(.1*i, -.075*i, i%3))
            for j in range(len(bones)):
                put(local+48*j, "12f", *transform(.23*j, .17*j+.012*i, j%3, (-1)**j))
            row = dict(tree=tree, mapping=bones, root=get(root, "12f"), bodies=[],
                       locals=[get(local+48*j, "12f") for j in range(len(bones))])
            for j, b in enumerate(bodies):
                put(b+0x130, "Q", island)
                put(b+0x150, "Q", base+0x19eb900)
                put(b+0x160, "B", 1)
                put(b+0x1a0, "4f", j, i*.02, .25, 0)
                put(b+0x1c0, "4f", j, i*.02-.125, .375, 0)
                put(b+0x1e0, "8f", *transform(0, .025*i-.13*j, (i+j)%3)[4:8], .25, .1*j, .01, 0)
                put(b+0x230, "8f", .3*j, .2*i, -1, 0, i*.01, -.4, .11*j, 0)
                row["bodies"].append(get(b+0x1a0, "3f20x3f20x7f52x3f4x3f"))
            native.call(0xbf0bb0, c, instance)
            assert get(instance+10, "H") == (3,) and get(c+0x58) == (instance,)
            assert get(c+0x20, "I4xQQ") == (count, array, get(c+0x60)[0])
            assert get(c+8, "I") == (1,) and get(c+0x10, "QI") == (0, 0)
            assert get(c+0x38, "QQ") == (0, 0) and get(c+0x50, "I") == (count,)
            history = get(c+0x48)[0]
            row.update(parents=get(get(c+0x30)[0], f"{count}h"), default=get(get(c)[0], "12f"),
                       initial=[get(history+64*j, "3f4x4f3f4x3f") for j in range(count)])
            for j, b in enumerate(bodies):
                put(b+0x230, "3f", .12, -.3, 1)
            put(native.stack+40, "Q", 0)
            native.call(0xbf0fe0, c, r8=local, r9=root, xmm1=.03125, limit=500000)
            row.update(velocities=[get(b+0x230, "3f4x3f") for b in bodies],
                       history=[get(history+64*j, "3f4x4f3f4x3f") for j in range(count)])
            native.call(0xbf0ed0, c)
            assert get(instance+10, "H") == (2,)
            assert all(get(c+j, "QII") == (0, 0, 0x80000000) for j in (0, 16, 0x48, 0x60))
            yield row


def drive(native, driver, instance, setup, indices, world, output, bodies, joints, spec, get, stack, locked=None):
    """AC6FB0 with a persistent controller, powered joints and a world pose cache."""
    from native_ragdoll import commands, sample, transition
    u, base, put = native.u, native.base, native.movement.put
    c, cache, history = world+0x300, world+0x600, world+0x700
    put(driver+0x98, "Q", c)
    put(driver+0x70, "QII", world+256, 0, 7)
    u.mem_write(world+256, b"\xff"*128)
    put(c, "QIIQII", c+0x100, 0, 4, c+0x200, 0, 4)
    put(c+0x20, "I4xQQ", 4, indices, indices+0x280)
    put(c+0x48, "Q8xQ", history, instance)
    for j, joint in enumerate(joints):
        put(joint+0x60, "Q", joint+0x80)
        put(joint+0xb0, "Q", joint+0x240)
        put(joint+0x130, "12f", 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0)
    for b in bodies:
        put(b+16, "Q", world)
        put(b+0x130, "Q", world)
        put(b+0x150, "Q", base+0x19eb900)
        put(b+0x160, "B", 1)

    def watch(u, at, size, _):
        if at == base+0xbf1210:
            row["reset"] = True
        elif at == base+0xbf0fe0:
            p = u.reg_read(x.UC_X86_REG_R8)
            row.update(physical=[get(p+48*j, "12f") for j in range(4)],
                       basis=get(u.reg_read(x.UC_X86_REG_R9), "12f"),
                       slots=get(c+0x200, "4i"), gains=get(get(c+0x40, "Q")[0], "4f"))
        elif at == base+0xac90e0:
            row.update(power=get(u.reg_read(x.UC_X86_REG_R9), "4f"))
            if locked is not None:
                row["beforeHard"] = [get(b+0x230, "3f4x3f") for b in bodies]
                assert not locked["commands"]
        elif at == base+0xac80b2:
            row.update(active=u.reg_read(x.UC_X86_REG_EAX))
        else:
            row["blend"] = True

    for r in (0xbf1210, 0xbf0fe0, 0xac90e0, 0xac80b2, 0xac7f90):
        stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, watch, begin=base+r, end=base+r))
    for i in range(512):
        seed, step = divmod(i, 8)
        if not step:
            put(driver+0xbc, "ff8B", 0, .11, 0, 1, 1, 0, 0, 0, 0, 0)
            u.mem_write(history, bytes(256))
            for joint in joints:
                put(joint+0x1c2, "B", 0)
                put(joint+0x222, "B", 1)
                u.mem_write(joint+0x1d0, bytes(48))
        # AC6F60 clears C7/C8 and CA/CB but leaves C5, C9 and BC intact.
        put(driver+0xc7, "H", 0)
        put(driver+0xca, "H", 0)
        powered = [[], [0, 2], [1, 3], [0, 1, 2, 3]][(step+seed)%4]
        rigid = [j for j in range(4) if j not in powered or (j+i)%3 != 0]
        duration = (0, .04, .125, .5)[seed%4]
        values = [.17, .1, .6, .28, .17, 1.4, 1.8, .2, 1, .5, .03, .1, duration]
        group = [dict(kind="rigid", enable=True, indices=rigid, values=values)]
        if powered:
            group.append(commands(4, 1)[1] | dict(indices=powered))
        p = output+16
        if locked is not None:
            # Use two real modifier outputs and B1B9C0, so fractions, masks,
            # sparse targets and powered-to-rigid replacement travel together.
            rigid = [j for j in range(4) if (1+i%15) & (1 << j)]
            powered = [j for j in range(4) if (1+(i//5)%15) & (1 << j)]
            targets = [j for j in range(4) if (i//7)%16 & (1 << j)]
            group = [group[0] | dict(indices=rigid)]
            dest = [commands(4, 1)[1] | dict(indices=powered)]
            (group if i%2 else dest).append(dict(kind="key", enable=True, indices=[i%4],
                targets=[[j, True, *transform(i*.01+j, .12*i, j%3)[:8]] for j in targets]))
            if i%3 == 0:
                group, dest = dest, group
            weight = (0, .125, .375, .5, .625, .75, .875, 1)[(step+seed)%8]
            if not weight and i%3 == 0:
                # The replacement clears the only powered track at zero;
                # that endpoint enters release rather than active drive.
                weight = .0625
            blob, mix = transition(native, 4, sample(native, 4, group, raw=True),
                                   sample(native, 4, dest, raw=True), weight)
            locked.update(commands=[], operations=[], changes=[])
            # All bodies start dynamic. Conversion is queued while velocity
            # writes still use the current motion objects.
            put(world+0x200, "I", seed%16)
            for b in bodies:
                put(b+0x4a, "B", 3)
        else:
            blob = sample(native, 4, group, raw=True)
        u.mem_write(p, blob)
        root, local = [p+get(p+20+j*16, "h")[0] for j in (0, 2)]
        put(root, "12f", *transform(i*.18, -.07*i, i%3))
        for j in range(3):
            put(local+48*j, "12f", *transform(i*.03+j, j*.16+i*.005, j))
        scale = (.5, 1, 1.25, 2)[i%4]
        put(setup+0xa0, "f", scale)
        cached = seed%3 != 0 and step != 6
        put(driver+0x90, "Q", cache if cached else 0)
        row = dict(step=step, group=group, scale=scale, dt=(.03125, .02, .016)[i%3],
                   root=get(root, "12f"), locals=[get(local+48*j, "12f") for j in range(3)],
                   bodies=[], reset=False, blend=False)
        if not i:
            row["mapper"] = spec
        for j, b in enumerate(bodies):
            put(cache+48*j, "12f", *transform(j+.037*i, .13*i+j, j%3))
            put(b+0x1a0, "4f", j+.01*i, i*.02, .25, 0)
            put(b+0x1c0, "4f", j+.01*i, i*.02-.125, .375, 0)
            put(b+0x1e0, "8f", *transform(0, .025*i-.13*j, (i+j)%3)[4:8], .25, .1*j, .01, 0)
            put(b+0x230, "8f", .3*j, .2*step, -1, 0, i*.01, -.4, .11*j, 0)
            row["bodies"].append(get(b+0x1a0, "3f20x3f20x7f52x3f4x3f"))
        if cached:
            row["cache"] = [get(cache+48*j, "12f") for j in range(4)]
        if locked is not None:
            row.update(dest=dest, weight=weight, fractions=mix["fractions"], mask=seed%16)
        native.call(0xac6fb0, driver, r8=setup, r9=output, xmm1=row["dt"], limit=500000)
        if locked is not None:
            row.update(**locked, qualities=[get(b+0x4a, "B")[0] for b in bodies])
        assert get(c+0x40, "Q")[0] == 0
        row.update(elapsed=get(driver+0xbc, "f")[0], flags=get(driver+0xc5, "7B"),
                   velocities=[get(b+0x230, "3f4x3f") for b in bodies],
                   history=[get(history+64*j, "3f4x4f3f4x3f") for j in range(4)],
                   joints=[(get(j+0x1c2, "B")[0], get(j+0x1d0, "12f")) for j in joints])
        yield row


def hierarchy(native):
    u, base, put = native.u, native.base, native.movement.put
    c = 0x1f50000
    instance, rig, array, parents, mapping, slots, gains, errors, palette, history, root, local, island = (
        c+i for i in (0x100, 0x200, 0x300, 0x380, 0x400, 0x480, 0x500, 0x580,
                      0x600, 0x800, 0xb00, 0xc00, 0xf00))

    def get(p, fmt):
        return struct.unpack("<"+fmt, u.mem_read(p, struct.calcsize("<"+fmt)))

    def inspect(u, at, size, _):
        if at == base+0xc4536b:
            p = u.reg_read(x.UC_X86_REG_RBP)
            row["world"] = [get(p+96*j+48, "12f") for j in range(count)]
            row["targets"] = [get(p+96*j, "3f4x4f") if index != -1 else None
                              for j, index in enumerate(indices)]
        elif at == base+0xc45de8:
            row["slerps"] += 1
        else:
            j = bodies.index(u.reg_read(x.UC_X86_REG_RCX)-0x150)
            row["writes"].append((j, at == base+0xb4f5f0))

    with ExitStack() as stack:
        u.mem_map(c, 0x3000)
        stack.callback(u.mem_unmap, c, 0x3000)
        for r in (0xc4536b, 0xc45de8, 0xb4f5d0, 0xb4f5f0):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, inspect, begin=base+r, end=base+r))
        put(c, "QIIQ", palette, 3, 3, slots)
        put(c+0x48, "Q8xQ", history, instance)
        put(instance+0x40, "Q", rig)
        put(island+0x32, "B", 4)
        for seed in range(128):
            count = (3, 5, 7, 9)[seed%4]
            bodies = [c+0x1000+j*0x300 for j in range(count)]
            parent = [-1]+[(j-1)//2 if seed%3 else j-1 for j in range(1, count)]
            bones = list(range(count))
            if seed%5 in (1, 2):
                bones = [(j+1)%count for j in bones]
            if seed%5 >= 2:
                bones.insert(1, -1)
                if seed%5 == 4:
                    bones.append(seed%count)
            put(c+0x20, "I4xQQ", count, array, parents)
            put(instance+0x10, "QI", array, count)
            put(instance+0x30, "QI", mapping, len(bones))
            put(rig+48, "I", len(bones))
            put(mapping, f"{len(bones)}i", *bones)
            put(array, f"{count}Q", *bodies)
            put(parents, f"{count}h", *parent)
            for step in range(6):
                i = 6*seed+step
                reset = step == 0 or step == 4 and seed%2 == 0
                scaled = i%4 != 0
                default = i%7 == 0
                dt = (.016, .03125, .02, .125)[i%4]
                indices = [0 if default else ((i+3*j)%4)-1 for j in range(count)]
                put(c+0x18, "I", 0 if default else count)
                put(slots, f"{count}i", *indices)
                put(gains, f"{count}f", *[(.25, 0, 1, .7, 1.25)[(i+j)%5] if scaled else 1 for j in range(count)])
                put(errors, f"{count}f", *([-7]*count))
                put(root, "12f", *transform(.1*i, -.075*i, step%3))
                for j in range(len(bones)):
                    put(local+48*j, "12f", *transform(.23*j+.05*step, .17*j+.012*i, j%3, (-1)**(step+j)))
                for j in range(3):
                    put(palette+48*j, "12f", (.0, .35, 1)[j], .11*j, .6, .28, .17,
                        (1.4, 20, 200)[j], (1.8, 3, 40)[j], (0, .2, .75)[(i+j)%3],
                        (1, 3, 90)[j], (.5, 4, 30)[j], (.03, 1, 10)[j], (.1, 1, 5)[j])
                row = dict(step=step, reset=reset, dt=dt, root=get(root, "12f"), indices=indices,
                           gains=get(gains, f"{count}f"), locals=[get(local+48*j, "12f") for j in range(len(bones))],
                           controls=[get(palette+48*j, "12f") for j in range(3)], bodies=[], writes=[], slerps=0)
                if not step:
                    row.update(parents=parent, mapping=bones)
                for j, b in enumerate(bodies):
                    put(b+0x130, "Q", island)
                    put(b+0x150, "Q", base+0x19eb900)
                    put(b+0x160, "B", 1)
                    put(b+0x1a0, "4f", j+.01*i, i*.02, .25, 0)
                    put(b+0x1c0, "4f", j+.01*i, i*.02-.125, .375, 0)
                    put(b+0x1e0, "8f", *transform(0, .025*i-.13*j, (i+j)%3)[4:8], .25, .1*j, .01, 0)
                    put(b+0x230, "8f", .3*j, .2*step, -1, 0, i*.01, -.4, .11*j, 0)
                    row["bodies"].append(get(b+0x1a0, "3f20x3f20x7f52x3f4x3f"))
                if reset:
                    native.call(0xbf1210, c)
                native.call(0xbf1240, c, gains if scaled else 0)
                put(native.stack+40, "Q", errors if i%3 else 0)
                native.call(0xbf0fe0, c, r8=local, r9=root, xmm1=dt, limit=500000)
                native.call(0xbf1240, c, 0)
                assert get(c+0x38, "QQ") == (0 if default else slots, 0)
                row["history"] = [get(history+64*j, "3f4x4f3f4x3f") for j in range(count)]
                row["velocities"] = [get(b+0x230, "3f4x3f") for b in bodies]
                if i%3:
                    row["errors"] = get(errors, f"{count}f")
                yield row
