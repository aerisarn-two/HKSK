"""Actor graph-variable getters, manager gate and ordinary mover dispatch."""
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_movement import bits


def install_mover(native, actor, mover, arbiter, handler, stub):
    """NPC controller with a supplied handler and the real zero-agent arbiter."""
    put = native.movement.put
    put(actor+0x150, "Q", mover)
    put(mover, "QI", native.base+0x192f0e8, 1)
    put(mover+0x18, "Q8xI", mover+0x80, 2)
    put(mover+0x80, "QQ", handler+1, arbiter+1)
    put(arbiter, "Q", native.base+0x1ac97f0)
    put(handler, "Q", handler+8)
    put(handler+0x48, "Q", stub)


def routes(native, actor, process, middle, high, controller, strings):
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1850000
    u.mem_map(arena, 0x5000)
    cache, wrapper, graph, project, table, words, manager, mover, arbiter, handler, stub, tls = (
        arena+j for j in (0, 0x100, 0x400, 0x600, 0x800, 0x900, 0xa00, 0xc00, 0x1000, 0x1300, 0x1400, 0x2000))
    gs = u.reg_read(x.UC_X86_REG_GS_BASE)
    page = base+0x369a000
    own = not any(lo <= page <= hi for lo, hi, _ in u.mem_regions())
    if own:
        u.mem_map(page, 4096)
    assert u.mem_read(page+0x278, 4) == bytes(4)
    u.reg_write(x.UC_X86_REG_GS_BASE, tls)
    put(tls+0x58, "Q", tls+0x100)
    put(tls+0x100, "Q", tls+0x200)
    saved = [(base+r, bytes(u.mem_read(base+r, size))) for r, size in ((0x17c8440, 8), (0x20c5d30, 1))]
    assert saved[1][1] == b"\x01"
    put(base+0x17c8440, "Q", stub+16)
    u.mem_write(stub+16, b"\xb8\x03\0\0\0\xc3")
    u.mem_write(stub, b"\xc3")
    put(actor+0x38, "Q", base+0x191bec0)
    put(manager+8, "I", 17)
    install_mover(native, actor, mover, arbiter, handler, stub)
    put(wrapper+0x200, "QQ", project, graph)
    put(graph+0xd8, "Q", words)
    put(graph+0x12c, "B", 1)
    put(words+0x10, "QI", words+64, 3)
    # One bucket forces all three interned names down the collision chain.
    put(project+0x7c, "I", 1)
    put(project+0x88, "Q", table+128)
    names = (0x578, 0x580, 0x508)
    for j, slot in enumerate(names):
        ptr = arena+0x1800+64*j
        put(ptr-16, "I", 0x7fff)
        u.mem_write(ptr, (b"bIsSynced\0", b"bSpeedSynced\0", b"Speed\0")[j])
        put(strings+slot, "Q", ptr)

    def floats(at, count):
        return struct.unpack(f"<{count}f", u.mem_read(at, 4*count))

    observed, queries = [], []

    def watch(u, at, size, _):
        if at == stub:
            observed.append(floats(middle+0x2a8, 1)[0])
            put(u.reg_read(x.UC_X86_REG_RDX)+0x98, "7f", *command)
        else:
            assert u.reg_read(x.UC_X86_REG_RCX) == actor+0x38
            queries.append(names.index(u.reg_read(x.UC_X86_REG_RDX)-strings))

    hooks = [u.hook_add(UC_HOOK_CODE, watch, begin=a, end=a) for a in (stub, base+0x6b61c0, base+0x6b6280)]
    try:
        for i in range(168):
            mask = i % 8
            slots = [j for j in (2, 0, 1) if mask & (1 << j)]
            for k, j in enumerate(slots):
                tail = table+24*(k+1) if k+1 < len(slots) else table+128
                put(table+24*k, "Qi4xQ", arena+0x1800+64*j, j, tail)
            put(project+0x98, "Q", table if slots else 0)
            capacity = (0, 1, 3, 5)[i//8 % 4]
            enabled = i//32 % 2 == 0
            put(base+0x20c5d30, "B", enabled)
            put(cache, "QI4xI", cache+64, capacity, 0)
            put(cache+0x28, "Q", wrapper)
            put(actor+0x48, "3f", -.4, .11, 6.26)
            put(controller+0x24c, "ff", -.4, .1)
            put(middle+0xb0, "6f", -.2, .15, .12, -.3, .375, .25)
            put(middle+0x2a8, "f", 11)
            for step in range(10):
                sit, fly = i//7 % 9, i % 7
                knock = 6 if step == 9 else (0, 0, 0, 1, 3)[i % 5]
                state = sit << 14 | fly << 18 | (i//7 % 9) << 21 | knock << 25
                put(actor+0xc8, "I", state)
                bypass = step == 7 and i % 3 == 0
                put(actor+0xcc, "I", 16 if bypass else 0)
                flag31 = step == 5 and i % 2 == 0
                put(actor+0xe8, "I", flag31 << 31)
                dt = (.03125, .055, .15)[step % 3]
                scale = (100, 73, 145)[i % 3]
                put(actor+0x98, "H", scale)
                available = step not in (4, 7)
                attached = step != 6
                put(middle+0x1a8, "QQ", manager if available else 0, cache if attached else 0)
                sync, speed_sync = (step in (2, 4, 8)), step != 3
                speed = (0, 37.5, 143.7, -2)[(step+i//3) % 4]
                put(words+64, "iif", -2 if sync else 0, 256 if speed_sync else 0, speed)
                blocked, veto = step in (1, 8), step == 3
                tilt = step in (0, 4, 5) or (step == 9 and i % 2 == 0)
                put(process+0x137, "B", blocked)
                put(controller+0x218, "I", 64 if tilt else 0)
                put(controller+0x31d, "B", veto)
                put(controller+0x314, "I", 1)
                put(high+0x418, "6f", -.5, .25, .75, .125, -.2, .4)
                command = ((.16, -.25, -.45, 28+step, .37, .1, .52),
                           (-.5, 0, 2.8, 0, -2, .5, -1), (0, 0, 0, 14, 3, 0, 0))[i % 3]
                angles, prior_tilt = floats(actor+0x48, 3), floats(controller+0x24c, 2)
                previous = (*floats(middle+0xb0, 6), floats(middle+0x2a8, 1)[0])
                observed.clear()
                queries.clear()
                u.reg_write(x.UC_X86_REG_RSP, native.stack)
                u.reg_write(x.UC_X86_REG_RCX, actor)
                u.reg_write(x.UC_X86_REG_XMM1, bits(dt))
                u.emu_start(base+0x67c380, base+0x67d142, count=100000)
                assert u.reg_read(x.UC_X86_REG_RIP) == base+0x67d142
                assert u.reg_read(x.UC_X86_REG_RCX) == actor
                assert u.mem_read(manager+8, 4) == struct.pack("<I", 17)
                assert u.mem_read(mover+8, 4) == struct.pack("<I", 1)
                count, = struct.unpack("<I", u.mem_read(cache+16, 4))
                cached = []
                for k in range(count):
                    name, ptr = struct.unpack("<QQ", u.mem_read(cache+64+16*k, 16))
                    j = (name-arena-0x1800)//64
                    assert j in range(3) and ptr == (words+64+4*j if j in slots else 0)
                    cached.append(j)
                yield dict(start=step == 0, dt=dt, angles=angles, tilt=prior_tilt, previous=previous,
                           bypass=bypass, flag31=flag31, cached=cached,
                           mask=mask, capacity=capacity, enabled=enabled, attached=attached, manager=available,
                           sync=sync, speedSync=speed_sync, speed=speed, scale=scale, state=state,
                           blocked=blocked, veto=veto, pending=tilt, command=command, queries=queries.copy(),
                           observed=observed.copy(), flags=struct.unpack("<I", u.mem_read(controller+0x218, 4))[0],
                           final=floats(actor+0x48, 3), finalTilt=floats(controller+0x24c, 2),
                           displacement=floats(u.reg_read(x.UC_X86_REG_R8), 3),
                           process=(*floats(middle+0xb0, 6), floats(middle+0x2a8, 1)[0]))
    finally:
        for hook in hooks:
            u.hook_del(hook)
        for at, value in saved:
            u.mem_write(at, value)
        u.reg_write(x.UC_X86_REG_GS_BASE, gs)
        if own:
            u.mem_unmap(page, 4096)
        u.mem_unmap(arena, 0x5000)
