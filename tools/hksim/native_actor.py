"""Ordinary actor controller call and Fall/Land requests on 1.7.104."""
from contextlib import contextmanager
import itertools
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x


@contextmanager
def actor_frame(native, actor, controller, synthetic=False, air_actions=None, graph_keys=None):
    """689971..689E0C. The isolated matrix starts after the scene query
    and supplies the controller result; strides run 1064D20.
    """
    u, base, put = native.u, native.base, native.movement.put
    objects, stub = 0x1820000, 0x1821000
    sp = native.stack - 0x198
    u.mem_map(objects, 0x2000)
    # Full movement-worker runs translate through 689E0C. Discard those
    # blocks before using this shorter stop address for isolated strides.
    u.ctl_remove_cache(base+0x689370, base+0x68a445)
    u.mem_write(stub, b"\xc3")
    saved = [(base+at, bytes(u.mem_read(base+at, 8))) for at in (0x31df300, 0x3275608)]
    put(actor+0x28, "I", 10)
    put(objects+0xbf9, "BB", 1, 1)
    put(objects+0x1e8, "QQ", *(air_actions or (objects+0x800, objects+0x810)))
    assert bytes(u.mem_read(base+0x1804270, 10)) == b"VelocityZ\0"
    put(objects+0x500, "Q", base+0x1804270)
    if graph_keys:
        for offset, key in graph_keys.items():
            put(objects+offset, "Q", key)
    calls = []

    def service(u, address, size, _):
        rva = address-base
        rcx, rdx = u.reg_read(x.UC_X86_REG_RCX), u.reg_read(x.UC_X86_REG_RDX)
        result = 0
        if rva == 0x65c480:
            result = objects+0x900
        elif rva == 0x14e68f0:
            assert rdx == objects+0x900
            result = refresh
        elif rva == 0x1064d20:
            assert rcx == controller and rdx == sp+0x70
            calls.append(("controller", struct.unpack("<8fB", u.mem_read(rdx, 33))))
            if not synthetic:
                return
            mode, velocity, result = supplied
            put(controller+0x200, "i", mode)
            put(controller+0x98, "f", velocity)
        elif rva in (0x1544f0, 0x1c8530):
            result = objects
        elif rva == 0x555650:
            assert rcx == actor+0x38 and rdx == objects+0x500
            value, = struct.unpack("<f", u.mem_read(u.reg_read(x.UC_X86_REG_R8), 4))
            calls.append(("VelocityZ", value))
            if graph_keys:
                return
        elif rva == 0x17eed0:
            result = stub+16
        elif rva == 0x78db80:
            if air_actions:
                return
            table, source, target, action, priority = struct.unpack("<QQQQI", u.mem_read(rcx, 36))
            assert (table, source, target, priority) == (base+0x18058f8, actor, 0, 2)
            calls.append(("npc", {objects+0x800: 57, objects+0x810: 58}[action]))
        elif rva == 0x7ae440:
            assert u.reg_read(x.UC_X86_REG_R8) == 2
            calls.append(("player", rdx))
        else:
            raise AssertionError(hex(rva))
        u.reg_write(x.UC_X86_REG_RAX, result)
        u.reg_write(x.UC_X86_REG_RIP, stub)

    def step(frame, clock, player=False, output=None):
        nonlocal supplied, refresh
        supplied = output
        calls.clear()
        put(base+0x31df300, "Q", actor if player else 0)
        put(base+0x3275608, "f", clock)
        dt, pitch, roll, yaw, refresh = struct.unpack("<4f16xB", u.mem_read(frame, 33))
        if synthetic:
            u.mem_write(sp+0x70, bytes(u.mem_read(frame, 33)))
        else:
            put(actor+0x48, "3f", pitch, roll, yaw)
            put(sp+0x1b8, "B", player)
            u.reg_write(x.UC_X86_REG_XMM8, struct.unpack("<I", struct.pack("<f", dt))[0])
            u.reg_write(x.UC_X86_REG_R13, actor+0x48)
            u.reg_write(x.UC_X86_REG_RBX, player)
        u.mem_write(sp+0x40, bytes(u.mem_read(frame+16, 12)))
        for reg, value in ((x.UC_X86_REG_RSP, sp), (x.UC_X86_REG_RBP, sp+0x100),
                           (x.UC_X86_REG_RDI, actor), (x.UC_X86_REG_RSI, controller),
                           (x.UC_X86_REG_R14, 0), (x.UC_X86_REG_R15, 0)):
            u.reg_write(reg, value)
        u.emu_start(base+(0x689a09 if synthetic else 0x689971), base+0x689e0c, count=1000000)
        assert u.reg_read(x.UC_X86_REG_RIP) == base+0x689e0c
        assert struct.unpack("<I", u.mem_read(actor+0x28, 4)) == (10,)
        assert calls[0][0] == "controller"
        return calls[0][1], calls[1:]

    supplied = refresh = None
    hooks = [u.hook_add(UC_HOOK_CODE, service, begin=base+rva, end=base+rva)
             for rva in (0x65c480, 0x14e68f0, 0x1064d20, 0x1544f0, 0x555650, 0x1c8530,
                         0x17eed0, 0x78db80, 0x7ae440)]
    try:
        yield step
    finally:
        for hook in hooks:
            u.hook_del(hook)
        for at, value in saved:
            u.mem_write(at, value)
        u.ctl_remove_cache(base+0x689370, base+0x68a445)
        u.mem_unmap(objects, 0x2000)


def actions(native):
    u, put = native.u, native.movement.put
    actor, c, frame = 0x1800000, 0x1801000, 0x1802000
    u.mem_map(actor, 0x3000)
    try:
        with actor_frame(native, actor, c, True) as run:
            for player, before, pending, after, vz, status in itertools.product(
                    (False, True), range(3), (False, True), range(3), (-3.5, 0, .001), (0, 2, 3)):
                old = {0: 2.125, 2: -1.75, 3: 0}[status]
                put(c+0x200, "i", before)
                put(c+0x21c, "i", 1 if pending else 11)
                put(c+0x98, "f", old)
                put(frame, "8fB", .033, 0, 0, .35, 1, 2, 3, 0, 1)
                _, calls = run(frame, .016, player, (after, vz, status))
                yield dict(player=player, before=before, pending=pending, after=after,
                           old=old, vz=vz, status=status, calls=calls)
    finally:
        u.mem_unmap(actor, 0x3000)
