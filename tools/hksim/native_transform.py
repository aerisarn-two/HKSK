"""BSTransformDeltaEvent and the bIsSynced branch of Actor movement, 1.7.104."""
import math
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_movement import bits


def synced(native):
    """Supply graph query services and event transforms. Execute the whole
    6B1AB0 sink, then 67C380 through the call to Actor slot +640."""
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1840000
    u.mem_map(arena, 0x5000)
    actor, process, middle, high, controller, graph, cell, event, stubs, strings, player = (
        arena+i for i in (0, 0x400, 0x600, 0xa00, 0x1000, 0x1500, 0x1600, 0x1700, 0x2000, 0x2400, 0x3000))
    put(actor, "Q", base+0x191b548)
    put(actor+0x1a, "B", 0x3e)
    put(actor+0x38, "Q", graph)
    put(actor+0x60, "QQ", cell, cell)
    put(actor+0xd0, "Q", base+0x191c0d0)
    put(actor+0xf8, "Q", process)
    put(actor+0x148, "Q", arena+0x1800)
    put(arena+0x1808, "Q", actor)  # 792040: no registered flight movement handler
    put(process+8, "QQ", middle, high)
    put(middle+0x250, "Q", controller)
    put(cell+0x44, "B", 7)
    put(cell+0x28, "B", 16)
    put(strings+0x578, "Q", base+0x1804388)
    put(graph+0x10, "Q", stubs+16)  # no secondary graph-manager work
    put(graph+0x90, "Q", stubs+1)
    u.mem_write(stubs, b"\xc3"*16+b"\x31\xc0\xc3")
    saved = [(base+at, bytes(u.mem_read(base+at, 8))) for at in
             (0x3230778, 0x17c8e38, 0x17c8e70, 0x17c8e68)]
    put(base+0x3230778, "Q", player)
    for j, at in enumerate((0x17c8e38, 0x17c8e70, 0x17c8e68)):
        put(base+at, "Q", stubs+2+j)

    def floats(at, count):
        return struct.unpack(f"<{count}f", u.mem_read(at, 4*count))

    def flags():
        return struct.unpack("<I", u.mem_read(controller+0x218, 4))[0]

    queries = []

    def service(u, at, size, _):
        if at == stubs+1:
            assert u.reg_read(x.UC_X86_REG_RCX) == actor+0x38 and u.reg_read(x.UC_X86_REG_RDX) == strings+0x578
            put(u.reg_read(x.UC_X86_REG_R8), "B", 1)
            queries.append(at)
            u.reg_write(x.UC_X86_REG_RAX, 1)
        elif at == stubs+2:
            a, b = [struct.unpack("<f", struct.pack("<I", u.reg_read(r) & 0xffffffff))[0]
                    for r in (x.UC_X86_REG_XMM0, x.UC_X86_REG_XMM1)]
            u.reg_write(x.UC_X86_REG_XMM0, bits(math.atan2(a, b)))
        elif at in (stubs+3, stubs+4):
            v, = struct.unpack("<d", struct.pack("<Q", u.reg_read(x.UC_X86_REG_XMM0) & (2**64-1)))
            u.reg_write(x.UC_X86_REG_RAX, int(math.isnan(v) if at == stubs+3 else math.isfinite(v)))
        else:
            u.reg_write(x.UC_X86_REG_RAX, strings if at == base+0x1544f0 else 0)
            u.reg_write(x.UC_X86_REG_RIP, stubs)

    hooks = [u.hook_add(UC_HOOK_CODE, service, begin=at, end=at) for at in
             [*(stubs+j for j in range(1, 5)), base+0x1544f0, base+0x6abb10, base+0x687c20,
              base+0xce3250, base+0xce3510, base+0x1573e0]]
    try:
        u.ctl_remove_cache(base+0x67c380, base+0x67d150)
        for i in range(252):
            put(actor+0x48, "3f", (-1.4, .4, 1.5, 0)[i%4], .23, (0, .87, 5.98)[i//4 % 3])
            put(controller+0x24c, "ff", -.4, .1)
            put(high+0x418, "6f", -.5, .25, .75, .125, -.2, .4)
            put(middle+0xb0, "6f", 0, 0, 0, 0, .375, 0)
            put(middle+0x2a8, "f", 11)
            put(controller+0x218, "I", 0)
            sit, fly = i//7 % 9, i % 7
            life = (sit+fly) % 9 if i >= 126 else 0
            knock = (1, 2, 3, 4, 5, 7)[i % 6] if i >= 189 else 0
            state = sit << 14 | fly << 18 | life << 21 | knock << 25
            put(actor+0xc8, "I", state)
            for step in range(8):
                dt = (1/30, .117, .55)[(step+i) % 3]
                no_sim = (step in (1, 2, 5)) != (i//63 % 2 == 1)
                blocked = step == 4 or (step == 0 and i % 2 == 0)
                veto = (i+step) % 7 == 0
                put(controller+0x218, "I", int(no_sim) << 17)
                put(process+0x137, "B", blocked)
                put(controller+0x31d, "B", veto)
                put(controller+0x314, "I", 1)
                angles, tilt = floats(actor+0x48, 3), floats(controller+0x24c, 2)
                before = floats(high+0x418, 6)
                previous = (*floats(middle+0xb0, 6), floats(middle+0x2a8, 1)[0])
                events = []
                for j in range((1, 1, 0, 2, 1, 1, 1, 0)[step]):
                    k = (step+i+j) % 6
                    xyz = ((0, 0, 0), (1e-6, 0, 0), (0, 0, -.2), (-.75, 4, .5),
                           (1, -3, .7), (0, 1.01e-6, 0))[k]
                    rx, ry, rz = ((0, 0, .25), (.27, -.5, -.8), (-.4, .6, .13))[k % 3]
                    native.call(0xedf900, event, xmm1=rz, xmm2=rx, xmm3=ry)
                    put(event+0x24, "4f", *xyz, 1)
                    native.call(0x6b1ab0, actor+0xd0, event)
                    events.append(dict(transform=floats(event, 12), stored=floats(high+0x418, 6), flags=flags()))
                queries.clear()
                u.reg_write(x.UC_X86_REG_RSP, native.stack)
                u.reg_write(x.UC_X86_REG_RCX, actor)
                u.reg_write(x.UC_X86_REG_XMM1, bits(dt))
                u.emu_start(base+0x67c380, base+0x67d142, count=50000)
                assert u.reg_read(x.UC_X86_REG_RIP) == base+0x67d142 and queries == [stubs+1]
                assert u.reg_read(x.UC_X86_REG_RCX) == actor
                yield dict(start=step == 0, angles=angles, tilt=tilt, dt=dt, noSim=no_sim, blocked=blocked,
                           veto=veto, state=state, before=before, previous=previous, events=events,
                           stored=floats(high+0x418, 6), flags=flags(), final=floats(actor+0x48, 3),
                           finalTilt=floats(controller+0x24c, 2), displacement=floats(u.reg_read(x.UC_X86_REG_R8), 3),
                           process=(*floats(middle+0xb0, 6), floats(middle+0x2a8, 1)[0]))
    finally:
        u.ctl_remove_cache(base+0x67c380, base+0x67d150)
        for hook in hooks:
            u.hook_del(hook)
        for at, value in saved:
            u.mem_write(at, value)
        u.mem_unmap(arena, 0x5000)
