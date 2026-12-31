"""AE 1.7.104: jump requests and bhkCharacterStateJumping through the in-air handoff."""
import itertools
import struct
from unicorn import UC_HOOK_CODE, UC_PROT_READ, UC_PROT_WRITE
from unicorn import x86_const as x


def ledge_messages(native, mesh):
    """Run the edge lookup and message construction with a successful geometry query."""
    u, base, put = native.u, native.base, native.movement.put
    tris, extra, first, second, edge, msg = (mesh+256*i for i in range(1, 7))
    put(mesh+40, "Q", tris)
    put(mesh+64, "Q8xI", extra, 1)
    put(first, "QH", mesh, 0)
    put(second, "QH", mesh, 1)
    def stop(u, address, size, data):
        u.emu_stop()
    hooks = [u.hook_add(UC_HOOK_CODE, stop, begin=base+rva, end=base+rva)
             for rva in (0x11c0ebe, 0x11c0e45)]
    try:
        for slot, link, kind, water in itertools.product(range(3), (0, 1), range(4), (0, 512)):
            put(edge+16, "I", slot)
            put(tris+12, "I", link << slot)
            put(tris+28, "I", water)
            put(extra, "I", kind)
            for reg, value in ((x.UC_X86_REG_RSP, native.stack), (x.UC_X86_REG_RCX, mesh),
                               (x.UC_X86_REG_RDX, first), (x.UC_X86_REG_R8, edge), (x.UC_X86_REG_R9, second)):
                u.reg_write(reg, value)
            u.emu_start(base+0x11c0a10, base+0x11c0ad1, count=100)
            ledge = link and kind == 2
            assert u.reg_read(x.UC_X86_REG_RIP) == base+(0x11c0ad1 if ledge or water else 0x11c0ebe)
            if not (ledge or water):
                continue
            # Keep the resolved r14 across the omitted geometry checks.
            u.emu_start(base+0x11c0e0a, base+0x11c0e15, count=10)
            assert u.reg_read(x.UC_X86_REG_RIP) == base+(0x11c0e15 if ledge else 0x11c0e45)
            if ledge:
                u.reg_write(x.UC_X86_REG_RAX, msg)  # successful 32-byte allocation
                u.emu_start(base+0x11c0e1d, base+0x11c0e37, count=40)
                assert u.reg_read(x.UC_X86_REG_RIP) == base+0x11c0e37
                assert struct.unpack("<Q16xf", u.mem_read(msg, 28)) == (base+0x1ac4f70, 16)
    finally:
        for hook in hooks:
            u.hook_del(hook)


def actions(native):
    """Run 675110 including actor resolution, dispatch gates and the request store."""
    u, base, put = native.u, native.base, native.movement.put
    actor = 0x1800000
    process, high, controller, other, interaction, objects, stub = (
        actor+offset for offset in (0x400, 0x500, 0x1000, 0x2000, 0x2400, 0x3000, 0x4000))
    u.mem_map(actor, 0x5000)
    u.mem_write(stub, b"\xc3")
    put(actor+0x80, "Q", actor+0x300)
    put(actor+0xf8, "Q", process)
    put(process+8, "Q", high)
    put(high+0x250, "Q", controller)
    put(objects+0xbf8, "B", 1)
    put(objects+0x1e0, "Q", objects+0x800)
    player, force = base+0x31df300, base+0x20b6898
    saved = [(player, bytes(u.mem_read(player, 8))), (force, bytes(u.mem_read(force, 1)))]
    assert saved[1][1] == b"\0"
    def service(u, address, size, _):
        rva = address-base
        rcx, rdx = u.reg_read(x.UC_X86_REG_RCX), u.reg_read(x.UC_X86_REG_RDX)
        if rva == 0x2e6710:  # extra interaction lookup
            assert rcx == actor
            put(rdx, "Q", interaction)
            result = 1
        elif rva == 0x78c890:  # interaction partner lookup
            assert rcx == interaction
            put(rdx, "Q", other)
            result = 1
        elif rva == 0x1c8530:
            result = objects
        elif rva == 0x17eed0:
            result = stub+16  # empty fixed string
        elif rva == 0x7ae440:
            assert rdx == 0x38 and u.reg_read(x.UC_X86_REG_R8) == 2
            calls.append("player")
            result = accepted
        elif rva == 0x78db80:
            assert struct.unpack("<QQQQI", u.mem_read(rcx, 36)) == (
                base+0x18058f8, other if target == "mount" else actor, 0, objects+0x800, 2)
            calls.append("npc")
            result = accepted
        else:
            assert rva in (0xce3250, 0xce3510)
            result = 0
        u.reg_write(x.UC_X86_REG_RAX, int(result))
        u.reg_write(x.UC_X86_REG_RIP, stub)
    hooks = [u.hook_add(UC_HOOK_CODE, service, begin=base+rva, end=base+rva)
             for rva in (0xce3250, 0xce3510, 0x2e6710, 0x78c890, 0x1c8530, 0x17eed0, 0x7ae440, 0x78db80)]
    try:
        for target, scale, swim, accepted, graph, blocked in itertools.product(
                ("player", "npc", "mount", "nonMountPartner", "selfMount"),
                (35, 100, 143), *([(False, True)]*4)):
            calls = []
            put(player, "Q", actor if target == "player" else 0)
            put(force, "B", graph)
            put(actor+0x98, "H", scale)
            put(actor+0x204, "I", 2*(target == "selfMount") | 8*(blocked and target != "mount"))
            put(other+0x204, "I", 2*(target == "mount") | 8*(blocked and target == "mount"))
            put(actor+0x300+0xa9//8, "B", 2*(target in ("mount", "nonMountPartner")))
            put(actor+0x28, "I", 10)
            put(other+0x28, "I", 10)
            put(interaction+8, "I", 10)
            put(controller+0x200, "i", 5 if swim else 0)
            put(controller+0x21c, "i", 11)
            put(controller+0x23c, "f", -99)
            native.call(0x675110, actor)
            assert calls == ([] if blocked else ["player" if target == "player" else "npc"])
            assert struct.unpack("<I", u.mem_read(actor+0x28, 4)) == (10,)
            want, height = struct.unpack("<i28xf", u.mem_read(controller+0x21c, 36))
            assert want == 1 or (want, height) == (11, -99)
            yield dict(target=target, scale=scale, swim=swim, accepted=accepted, graph=graph,
                       blocked=blocked, stored=height if want == 1 else None)
    finally:
        for hook in hooks:
            u.hook_del(hook)
        for address, value in saved:
            u.mem_write(address, value)
        u.mem_unmap(actor, 0x5000)


def controller_scene(native):
    u, base, put = native.u, native.base, native.movement.put
    controller, table, world, data = 0x1801000, 0x1801400, 0x1801600, 0x1801800
    manager, state, stub = 0x1801900, 0x1801a00, 0x1801b00
    put(controller, "Q", table)
    put(controller+0x1f8, "Q", manager)
    put(manager+0x20, "Q", state)
    put(state, "Q", table)
    put(world, "Q", table)
    # Scene accessors only. Supply position, velocity and world gravity.
    u.mem_write(stub, b"\xc3")
    for offset, value in ((0x78, world), (0x138, data), (0x140, 0)):
        put(table+offset, "Q", stub+2*offset)
        u.mem_write(stub+2*offset, b"\x48\xb8"+struct.pack("<Q", value)+b"\xc3")
    for offset, source in ((0x10, data+64), (0x30, data+80)):
        put(table+offset, "Q", stub+2*offset)
        u.mem_write(stub+2*offset, b"\x48\xb8"+struct.pack("<Q", source)+bytes.fromhex("0f1000 0f1102 c3"))
    put(table+0x40, "Q", base+0x10c7cc0)
    return controller, data, state, stub


def movement_settings(native):
    """CRT up axis and the settings copy before the object loop at 3FD878."""
    u, base = native.u, native.base
    for page in (0x3337000, 0x20d1000):
        u.mem_protect(base+page, 4096, UC_PROT_READ | UC_PROT_WRITE)
    try:
        native.call(0xeb0e0)
        native.call(0xeb0f0)
        native.call(0xeb200)
        assert struct.unpack("<4f", u.mem_read(base+0x3337710, 16)) == (0, 0, -1, 0)
        assert struct.unpack("<4f", u.mem_read(base+0x3337700, 16)) == (0, 0, 1, 0)
        assert struct.unpack("<4f", u.mem_read(base+0x33376e0, 16)) == (1, 1, 0, 0)
        u.reg_write(x.UC_X86_REG_RSP, native.stack)
        u.emu_start(base+0x3fd820, base+0x3fd878, count=32)
        assert u.reg_read(x.UC_X86_REG_RIP) == base+0x3fd878
        assert u.mem_read(base+0x33376cc, 4) == struct.pack("<f", 0)
        assert u.mem_read(base+0x20d197c, 4) == struct.pack("<f", .3)
    finally:
        for page in (0x3337000, 0x20d1000):
            u.mem_protect(base+page, 4096, UC_PROT_READ)


def flight(native):
    """Call the whole InAir update with supplied support and scene samples."""
    movement_settings(native)
    u, base, put = native.u, native.base, native.movement.put
    u.mem_map(0x1801000, 4096)
    try:
        controller, data, state, _ = controller_scene(native)
        native.call(0x10c7c80, state)
        assert struct.unpack("<f", u.mem_read(state+16, 4)) == (2000,)
        def read(offset, fmt):
            return struct.unpack("<"+fmt, u.mem_read(controller+offset, struct.calcsize("<"+fmt)))
        def run(position, peak, elapsed, support, pending, velocity, steering=None):
            gravity, factor, dt = (1.25, -2, -9.81), .875, 1/30
            put(data+32, "4f", *gravity, 0)
            put(data+64, "4f", *position, 0)
            put(controller+0x88, "f", dt)
            put(controller+0x90, "4f", *velocity, 0)
            put(controller+0xe0, "4f", 9, 8, 7, 0)
            put(controller+0x200, "i", 2)
            flags = 0x2410 | (0x100 if support else 0)
            if steering:
                flags |= steering["flags"]
                put(controller+0x70, "4f", *steering["forward"], 0)
                put(controller+0xb0, "4f", *steering["velocityMod"], 0)
                put(controller+0x1c0, "4f", *steering["surface"], 0)
            put(controller+0x218, "Ii", flags, 1 if pending else 11)
            put(controller+0x230, "f", steering["acrobatics"] if steering else 0)
            put(controller+0x240, "fff", peak, elapsed, factor)
            put(controller+0x31e, "B", 0)
            distance = native.call(0x1064a70, controller)
            native.call(0x10c7cc0, state, controller)
            assert read(0x21c, "i") == (11,)
            assert read(0x218, "I") == (flags | (128 if support else 0),)
            recovery = bool(read(0x31e, "B")[0])
            if not recovery:
                assert read(0xe0, "3f") == (9, 8, 7)
            return dict(position=position, peak=peak, elapsed=elapsed, support=support, pending=pending,
                        velocity=velocity, steering=steering, gravity=gravity, factor=factor, dt=dt,
                        distance=distance, state=read(0x200, "i")[0], recovery=read(0xe0, "3f") if recovery else None,
                        output=read(0x90, "3f"), fall=read(0x240, "ff"))
        for (z, peak), elapsed, support, pending in itertools.product(
                ((0, .099999994), (0, .1), (0, .10000001), (-2, 0), (-2, -140), (4, 275), (4, 320)),
                (0, .99999994, 1, 1.00000012, 4), (False, True), (False, True)):
            yield run((1.5, -3.25, z), peak, elapsed, support, pending, (1, -3, -9))
        for forward, velocity_mod, surface, acrobatics, flags in itertools.product(
                ((0, 1, 0), (1, 0, 0), (.6, -.8, .25), (0, 0, 1), (.0001, 0, 1)),
                ((0, 0, 0), (1, -4, 50), (-5000, 8200, -450)),
                ((0, 0, 0), (.5, 2, -1.5)), (.1, 1, 4), (0, 0x800, 0x1000)):
            steering = dict(forward=forward, velocityMod=velocity_mod, surface=surface,
                            acrobatics=acrobatics, flags=flags)
            yield run((0, 0, 1), 65, .25, False, False, (-1.75, 4, -2), steering)
    finally:
        u.mem_unmap(0x1801000, 4096)


def ground_steps(native):
    """Run 10C82D0 and any immediate InAir handoff with a supplied world cast."""
    movement_settings(native)
    u, base, put = native.u, native.base, native.movement.put
    u.mem_map(0x1801000, 4096)
    hooks = []
    setting = base+0x20d2570
    saved = bytes(u.mem_read(setting, 1))
    try:
        controller, data, air, stub = controller_scene(native)
        table, world, state = controller+0x400, controller+0x600, controller+0xa60
        native.call(0x10c7c80, air)
        native.call(0x10c82a0, state)
        put(table+0x40, "Q", stub+1)
        put(table+0x198, "Q", stub+2)
        u.mem_write(stub+1, b"\xc3\xc3")
        def read(at, fmt):
            return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))
        def scene(u, address, size, _):
            rcx, rdx = u.reg_read(x.UC_X86_REG_RCX), u.reg_read(x.UC_X86_REG_RDX)
            if address == stub+1:
                assert rcx == controller
                put(rdx, "I", 0x1234)
            else:
                assert rcx == world and read(rdx+36, "I") == (0x1234,)
                casts.append([read(rdx, "3f"), read(rdx+16, "3f")])
                if hit is not None:
                    put(rdx+0x80, "Q", world)
                    put(rdx+0x38, "f", hit)
        hooks.append(u.hook_add(UC_HOOK_CODE, scene, begin=stub+1, end=stub+2))
        def run(support=True, requested=False, can_jump=False, anchor=None, enabled=True,
                normal=(0, 0, 1), flags=0, mod=(1, -3, 5), carry=0, surface=(0, 0, 0),
                velocity=(1.125, -2.25, 3.75), forward=(.6, .8, .25), acrobatics=0):
            position, gravity, dt = (0, -2, 1.75), (.125, 0, -9.81), 1/30
            initial = (-2, 1, .5)
            casts.clear()
            put(setting, "B", enabled)
            put(data+32, "4f", *gravity, 0)
            put(data+64, "4f", *position, 0)
            put(controller+0x70, "4f", *forward, 0)
            put(controller+0x88, "f", dt)
            put(controller+0x90, "4f", *velocity, 0)
            put(controller+0xa0, "4f", *initial, 0)
            put(controller+0xb0, "4f", *mod, 0)
            put(controller+0xe0, "4f", *(anchor or (0, 0, 0)), 0)
            put(controller+0x110, "4f", *normal, 0)
            put(controller+0x1c0, "4f", *surface, 0)
            put(controller+0x200, "i", 0)
            mask = flags | (0x100 if support else 0) | (0x400 if can_jump else 0)
            put(controller+0x218, "Iif", mask, 1 if requested else 11, carry)
            put(controller+0x230, "f", acrobatics)
            put(controller+0x240, "fff", 99, 0, .875)
            put(controller+0x300, "f", .6)
            put(controller+0x31e, "B", anchor is not None)
            native.call(0x10c82d0, state, controller)
            assert len(casts) <= 1
            result, = read(controller+0x218, "I")
            assert result & ~16 == mask & ~16
            return dict(position=position, gravity=gravity, dt=dt, support=support, requested=requested,
                        canJump=can_jump, anchor=anchor, enabled=enabled, hit=hit, normal=normal,
                        flags=flags, velocityMod=mod, initial=initial, carry=carry, surface=surface,
                        velocity=velocity, forward=forward, acrobatics=acrobatics, casts=casts.copy(),
                        state=read(controller+0x200, "i")[0], pending=read(controller+0x21c, "i")[0],
                        allow=bool(result & 16), recovery=bool(read(controller+0x31e, "B")[0]),
                        output=read(controller+0x90, "3f"), retained=read(controller+0xa0, "3f"),
                        fall=read(controller+0x240, "ff"))
        casts = []
        for hit, enabled, support, anchor, request, acrobatics in itertools.product(
                (None, .5, .6, .75), (False, True), (False, True),
                (None, (.9144, -2, 1.75), (.9144001, -2, 1.75), (0, -1.5, 2.25)),
                ((False, False), (True, False), (True, True)), (0, .75)):
            yield run(support, *request, anchor, enabled, acrobatics=acrobatics)
        hit = None
        for normal, flags, mod, carry, surface, velocity in itertools.product(
                ((0, 0, 1), (0, .6, .8), (-.8, 0, .6), (0, 1, 0)),
                (0, 0x800, 0x1000), ((1, -3, 5), (500, -1200, -50)),
                (0, .5), ((0, 0, 0), (1.25, -.5, .75)), ((1, 2, -3), (2, -1, 5))):
            yield run(normal=normal, flags=flags, mod=mod, carry=carry, surface=surface, velocity=velocity)
    finally:
        u.mem_write(setting, saved)
        for hook in hooks:
            u.hook_del(hook)
        u.mem_unmap(0x1801000, 4096)


def support_steps(native):
    """10657FA through 106592E with the real three controller state handlers."""
    movement_settings(native)
    u, base, put = native.u, native.base, native.movement.put
    u.mem_map(0x1801000, 4096)
    hooks = []
    timer = bytes(u.mem_read(native.tls+8, 8))
    try:
        controller, data, air, stub = controller_scene(native)
        table, orient = controller+0x400, controller+0x700
        ground, jumping = controller+0xa60, controller+0xa90
        for ctor, state in ((0x10c7c80, air), (0x10c82a0, ground), (0x10c8000, jumping)):
            native.call(ctor, state)
        put(controller+0x910, "QQ", ground, jumping)
        put(controller+0x190, "Q", orient)
        put(orient, "Q", orient+16)
        put(orient+32, "Q", stub)
        for i, offset in enumerate((0x68, 0x58, 0x40, 0x198), 1):
            put(table+offset, "Q", stub+i)
        u.mem_write(stub+1, b"\xc3"*4)
        put(native.tls+8, "Q", native.tls+0x1000)  # full profiling buffer
        def read(offset, fmt):
            return struct.unpack("<"+fmt, u.mem_read(controller+offset, struct.calcsize("<"+fmt)))
        def supply(u, address, size, _):
            rcx = u.reg_read(x.UC_X86_REG_RCX)
            if address == stub+1:  # output of CheckSupportImpl
                assert rcx == controller
                flags, = read(0x218, "I")
                assert flags & 0x10200 == 0x10000
                put(controller+0x218, "I", flags | (0x200 if potential else 0))
                put(controller+0x1a0, "I", surface)
            elif address == stub+2:  # integration boundary
                assert rcx == controller
                at_integrate.append(read(0x21c, "i")[0])
                u.reg_write(x.UC_X86_REG_RAX, 1)
            elif address == stub+3:
                put(u.reg_read(x.UC_X86_REG_RDX), "I", 0x1234)
            else:
                assert address == stub+4
                casts.append(1)  # no hit
        hooks.append(u.hook_add(UC_HOOK_CODE, supply, begin=stub+1, end=stub+4))
        def before_state(u, address, size, _):
            before.append(read(0x218, "I")[0])
        hooks.append(u.hook_add(UC_HOOK_CODE, before_state, begin=base+0x1065889, end=base+0x1065889))
        def bits(value):
            return struct.unpack("<I", struct.pack("<f", value))[0]
        def step():
            before.clear()
            at_integrate.clear()
            casts.clear()
            for reg, value in ((x.UC_X86_REG_RSP, native.stack-0x208), (x.UC_X86_REG_RSI, controller),
                               (x.UC_X86_REG_R12, controller+0x90), (x.UC_X86_REG_R13, controller+0x1e0),
                               (x.UC_X86_REG_XMM7, 0), (x.UC_X86_REG_XMM12, bits(1)),
                               (x.UC_X86_REG_XMM13, bits(.05)), (x.UC_X86_REG_R15, 0)):
                u.reg_write(reg, value)
            u.emu_start(base+0x10657fa, base+0x1065938, count=4000)
            assert u.reg_read(x.UC_X86_REG_RIP) == base+0x1065938
            assert len(before) == len(at_integrate) == 1 and read(0x21c, "i") == (11,)
            return dict(before=before[0], after=read(0x218, "I")[0], state=read(0x200, "i")[0],
                        atIntegrate=at_integrate[0], casts=len(casts), output=read(0x90, "3f"), fall=read(0x240, "ff"))
        before, at_integrate, casts = [], [], []
        put(data+32, "4f", 0, 0, -9.81, 0)
        put(controller+0x70, "4f", 0, 1, 0, 0)
        put(controller+0x88, "f", 1/30)
        put(controller+0xb0, "4f", 1, -3, 0, 0)
        put(controller+0x300, "f", .6)
        contact = list(itertools.product(range(3), (False, True), (False, True)))
        starts = [(0, False, False, False), (0, False, True, False), (0, False, True, True),
                  (1, False, False, False), (2, True, False, False), (2, False, False, False)]
        for (mode, launched, requested, can_jump), (surface, potential, veto), normal, velocity in itertools.product(
                starts, contact, ((0, 0, 1), (.8, 0, .6), (0, .8660254, .5)),
                ((0, 0, 0), (0, 0, 1), (-1, 2, -3), (1, 0, -.125), (0, .8, -.6),
                 (-1, 0, .125), (1, 0, .05), (1, 0, .051))):
            put(controller+0x200, "i", mode)
            put(controller+0x218, "Ii", 0x300 | (0x2000 if launched else 0) | (0x400 if can_jump else 0), 11)
            put(controller+0x240, "fff", 150, 0, 1)
            put(controller+0x31c, "BBB", veto, 0, 0)
            put(controller+0x110, "4f", *normal, 0)
            put(controller+0x90, "4f", *velocity, 0)
            put(data+64, "4f", 0, 0, 2, 0)
            put(data+80, "4f", *velocity, 0)
            if mode == 1 or requested:
                native.call(0x10645e0, controller, xmm1=64)
                if mode == 1:
                    put(controller+0x21c, "i", 11)
            yield dict(mode=mode, jumping=launched, requested=requested, canJump=can_jump,
                       surface=surface, potential=potential, veto=veto, normal=normal, velocity=velocity, **step())
    finally:
        for hook in hooks:
            u.hook_del(hook)
        u.mem_write(native.tls+8, timer)
        u.mem_unmap(0x1801000, 4096)


def controller_frames(native, adjusted=False):
    """Full 1064D20, using external velocity samples at each integration boundary."""
    movement_settings(native)
    u, base, put = native.u, native.base, native.movement.put
    gs = u.reg_read(x.UC_X86_REG_GS_BASE)
    arena = 0x1800000
    u.mem_map(arena, 0x3000)
    tls = base+0x369a000
    own_tls = not any(lo <= tls <= hi for lo, hi, _ in u.mem_regions())
    if own_tls:
        u.mem_map(tls, 4096)
    hooks = []
    try:
        assert u.mem_read(tls+0x278, 4) == bytes(4)
        u.reg_write(x.UC_X86_REG_GS_BASE, arena)
        put(arena+0x58, "QQ", arena+0x60, arena)
        controller, data, air, stub = controller_scene(native)
        table, orient = controller+0x400, controller+0x700
        ground, jumping = controller+0xa60, controller+0xa90
        frame, body = arena+0x2000, arena+0x2100
        for ctor, state in ((0x10c7c80, air), (0x10c82a0, ground), (0x10c8000, jumping)):
            native.call(ctor, state)
        put(controller+0x910, "QQ", ground, jumping)
        put(controller+0x190, "Q", orient)
        put(orient, "Q", orient+16)
        put(orient+32, "Q", stub)
        put(table+0x80, "Q", stub+0x100)
        u.mem_write(stub+0x100, b"\x48\xb8"+struct.pack("<Q", body)+b"\xc3")
        for i, offset in enumerate((0x68, 0x58, 0x60), 1):
            put(table+offset, "Q", stub+i)
        u.mem_write(stub+1, b"\xc3"*3)
        def read(offset, fmt):
            return struct.unpack("<"+fmt, u.mem_read(controller+offset, struct.calcsize("<"+fmt)))
        def scene(u, address, size, _):
            assert u.reg_read(x.UC_X86_REG_RCX) == controller
            if address == stub+1:
                checks.append(len(steps))
                put(controller+0x1a0, "I", 2)
                put(controller+0x110, "4f", 0, 0, 1, 0)
            elif address == stub+2:
                steps.append(dict(dt=read(0x88, "f")[0], velocityMod=read(0xb0, "3f"),
                                  forward=read(0x70, "3f"), output=read(0x90, "3f"),
                                  state=read(0x200, "i")[0], flags=read(0x218, "I")[0],
                                  pending=read(0x21c, "i")[0], fall=read(0x240, "ff")))
                put(data+80, "4f", -1.5, 2.25, 4, 0)
                u.reg_write(x.UC_X86_REG_RAX, 1)
            else:
                finish.append(len(steps))
        hooks.append(u.hook_add(UC_HOOK_CODE, scene, begin=stub+1, end=stub+3))
        steps, checks, finish = [], [], []
        put(data+32, "4f", 0, 0, -9.81, 0)
        put(data+64, "4f", 0, 0, 2, 0)
        put(controller+0x300, "f", .6)
        primary = itertools.product(
                (.0001, 1/30, .049999997, .05, .075, .15),
                ((0, 0, 0), (.05, 0, 0), (.051, 0, 0), (1, 2, 1), (3, 1, 0), (3, 4, 5)),
                (0, 4, 0x100000, 0x800), (0, .6, -1.125), (0, 1, 2))
        variants = itertools.product((.033, .075), ((0, 0, 0), (5, 0, 0)), (0,), (.7,), (0, 2),
                                     (False, True), (False, True), (False, True), (False, True))
        for dt, move, flags, yaw, request, fixed, force, empty, cancel in itertools.chain(
                ((*row, False, False, False, False) for row in primary), variants):
            steps.clear()
            checks.clear()
            finish.clear()
            put(frame, "8fB", dt, 0, 0, yaw, *move, 1, force)
            put(body+0x48, "B", fixed)
            put(data+80, "4f", .75, -.75 if cancel else .25, -2, 0)
            put(controller+0x110, "4f", 0, 0, 0 if empty else 1, 0)
            put(controller+0x200, "i", 0)
            put(controller+0x218, "Ii", flags | 0x100 | (0x400 if request == 2 else 0), 11)
            if adjusted:
                put(controller+0x224, "ff", -.75 if request else 1.25, .02 if cancel or request == 1 else .125)
                initial = read(0x224, "ff")
            put(controller+0x240, "fff", 150, 0, 1)
            if request:
                native.call(0x10645e0, controller, xmm1=64)
            native.call(0x1064d20, controller, frame)
            assert finish == ([len(steps)] if steps else [])
            modifier = dict(modifier=initial, remaining=read(0x224, "ff")) if adjusted else {}
            yield dict(dt=dt, move=move, flags=flags, yaw=yaw, request=request, steps=steps.copy(),
                       **modifier, fixed=fixed, force=force, empty=empty, cancel=cancel,
                       checks=checks.copy(), pending=read(0x21c, "i")[0],
                       applied=struct.unpack("<8f", u.mem_read(frame, 32)))
    finally:
        for hook in hooks:
            u.hook_del(hook)
        u.reg_write(x.UC_X86_REG_GS_BASE, gs)
        if own_tls:
            u.mem_unmap(tls, 4096)
        u.mem_unmap(arena, 0x3000)


def vectors(native):
    u, base, put = native.u, native.base, native.movement.put
    actor, process, high, message = 0x1800000, 0x1800400, 0x1800500, 0x1800800
    u.mem_map(actor, 0x3000)
    controller, data, state, stub = controller_scene(native)
    put(actor+0xf8, "Q", process)
    put(process+8, "Q", high)
    put(high+0x250, "Q", controller)
    hooks = []
    handoff = []
    def observe(u, address, size, _):
        if address == base+0x10c7cc0:
            assert u.reg_read(x.UC_X86_REG_RCX) == state and u.reg_read(x.UC_X86_REG_RDX) == controller
            handoff.append((read(0x90, "3f"), *read(0x240, "ff")))
        else:
            # Lock operations on the synthetic actor's extra-data list.
            u.reg_write(x.UC_X86_REG_RIP, stub)
    for at in (base+0x10c7cc0, base+0xce3250, base+0xce3510):
        hooks.append(u.hook_add(UC_HOOK_CODE, observe, begin=at, end=at))
    def read(offset, fmt):
        return struct.unpack("<"+fmt, u.mem_read(controller+offset, struct.calcsize("<"+fmt)))
    def ground(can_jump):
        # 10C862D after the movement solver. Isolate the actual decision on
        # wantState=1 without synthesizing scene support or surface motion.
        put(controller+0x200, "i", 0)
        put(controller+0x218, "I", 0x110 | (0x400 if can_jump else 0))
        u.reg_write(x.UC_X86_REG_RDI, controller)
        u.reg_write(x.UC_X86_REG_RSP, native.stack-0x1f8)
        u.emu_start(base+0x10c862d, base+0x10c8652, count=64)
        assert u.reg_read(x.UC_X86_REG_RIP) == base+0x10c8652
        return read(0x200, "i")[0], read(0x21c, "i")[0]
    def request(path, scale, height, flag=False, interaction=False, accepted=True):
        put(controller+0x200, "i", int(path == "swim")*5)
        put(controller+0x21c, "i", 11)
        put(controller+0x23c, "f", -99)
        put(actor+0x98, "H", scale)
        put(actor+0x204, "I", 2 if flag else 0)
        put(actor+0x80, "Q", actor+0x300)
        put(actor+0x300+0xa9//8, "B", 2 if interaction else 0)
        if path == "message":
            native.call(0x121b2e0, message, xmm1=height)
            assert int.from_bytes(u.mem_read(message, 8), "little") == base+0x1ac4f70
            # Enter immediately after the action result. No path search.
            for reg, value in ((x.UC_X86_REG_RAX, int(accepted)), (x.UC_X86_REG_RBX, actor),
                               (x.UC_X86_REG_RDI, message), (x.UC_X86_REG_RSP, native.stack-0xa8)):
                u.reg_write(reg, value)
            u.emu_start(base+0x6a9681, base+0x6a96b5, count=100)
            assert u.reg_read(x.UC_X86_REG_RIP) == base+0x6a96b5
        else:
            native.call(0x7cf1e0, 0, actor)
        if read(0x21c, "i") == (11,):
            assert read(0x23c, "f") == (-99,)
            return None
        assert read(0x21c, "i") == (1,)
        return read(0x23c, "f")[0]
    try:
        ledge_messages(native, actor+0x2000)
        for path, flag, interaction, accepted in itertools.product(
                ("message", "animation", "swim"), (False, True), (False, True), (False, True)):
            stored = request(path, 100, 16, flag, interaction, accepted)
            yield dict(path=path, scale=100, height=16, flag=flag, interaction=interaction,
                       accepted=accepted, stored=stored)
        npc, race = actor+0x900, actor+0xc00
        put(actor+0x40, "Q", npc)
        put(npc+0x1a, "B", 0x2b)
        put(npc+0x158, "Q", race)
        put(race+0xf8, "ff", .95, 1.125)
        for path, sex, height, scale in itertools.product(("animation", "swim"), (0, 1), (.6, 1.15), (50, 133)):
            put(npc+0x38, "B", sex)
            put(npc+0x1f8, "f", height)
            yield dict(path=path, scale=scale, npc=height, race=(.95, 1.125)[sex],
                       stored=request(path, scale, 0))
        put(actor+0x40, "Q", 0)
        cases = [("message", 100, h) for h in (0, 16, 64, 113.125, -17.5)]
        cases += [(p, scale, 0) for p in ("animation", "swim") for scale in (35, 100, 143, 200)]
        for (path, scale, height), gravity, factor, velocity, z in itertools.product(
                cases, ((0, 0, -9.81), (0, 0, 0), (1.25, -2, -15.75)), (.5, 1, 1.35),
                ((0, 0, 0), (-1.25, 3.125, -12), (4, -2, 8)), (-2.75, 38.125)):
            stored = request(path, scale, height)
            put(data+32, "4f", *gravity, 0)
            put(data+64, "4f", 0, 0, z, 0)
            put(data+80, "4f", *velocity, 0)
            put(controller+0x248, "f", factor)
            assert ground(False) == (0, 1)
            assert ground(True) == (1, 11)
            dt = 1/30 if z < 0 else .015625
            put(controller+0x88, "f", dt)
            elapsed = 0 if z < 0 else .125
            put(controller+0x244, "f", elapsed)
            handoff.clear()
            native.call(0x10c8030, state, controller)
            assert len(handoff) == 1 and read(0x200, "i") == (2,) and read(0x218, "Ii") == (0x2410, 11)
            def sample(position):
                return (position, *read(0x90, "3f"), *read(0x240, "ff"))
            air = [sample(z)]
            for dz in (.125, 0, -.125):
                put(data+72, "f", z+dz)
                if dz == 0:
                    native.call(0x10645e0, controller, xmm1=128)
                native.call(0x10c7cc0, state, controller)
                assert read(0x200, "i") == (2,) and read(0x21c, "i") == (11,)
                air.append(sample(z+dz))
            yield dict(path=path, scale=scale, height=height, gravity=gravity, factor=factor,
                       velocity=velocity, z=z, stored=stored, output=handoff[0][0], fall=handoff[0][1],
                       elapsed=elapsed, launchTime=handoff[0][2], dt=dt, air=air)
    finally:
        for hook in hooks:
            u.hook_del(hook)
        u.mem_unmap(actor, 0x3000)
