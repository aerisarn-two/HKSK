"""GraphPhysicsStepListener and bhkWorld registration on AE 1.7.104."""
from contextlib import contextmanager, ExitStack
import struct
from unicorn import UC_HOOK_CODE, UC_PROT_WRITE
from unicorn import x86_const as x
from native_movement import bits


@contextmanager
def listener(native):
    """Isolate the process-wide listener. Supply heap blocks for both arrays."""
    u, base, put = native.u, native.base, native.movement.put
    address, arena = base+0x20c5b40, 0x1eb0000
    with ExitStack() as stack:
        page = address & ~4095
        flags = next(f for lo, hi, f in u.mem_regions() if lo <= page <= hi)
        u.mem_protect(page, 4096, flags | UC_PROT_WRITE)
        stack.callback(u.mem_protect, page, 4096, flags)
        stack.callback(u.mem_write, address, bytes(u.mem_read(address, 0x128)))
        u.mem_write(address+8, bytes(0x120))
        u.mem_map(arena, 0x60000)
        stack.callback(u.mem_unmap, arena, 0x60000)
        u.mem_write(arena, b"\xc3\xb8\x01\x00\x00\x00\xc3")
        stack.callback(u.mem_write, base+0x17c8440, bytes(u.mem_read(base+0x17c8440, 8)))
        put(base+0x17c8440, "Q", arena+1)
        settings = base+0x369a000
        if not any(lo <= settings <= hi for lo, hi, _ in u.mem_regions()):
            u.mem_map(settings, 4096)
            stack.callback(u.mem_unmap, settings, 4096)
            put(settings+0xc98, "I", 2)
        assert u.mem_read(settings+0xc98, 4) == struct.pack("<I", 2)
        page = base+0xcde000
        if not any(lo <= page <= hi for lo, hi, _ in u.mem_regions()):
            u.mem_map(page, 4096)
            stack.callback(u.mem_unmap, page, 4096)
        blocks = {}

        def heap(u, at, size, _):
            assert u.reg_read(x.UC_X86_REG_RCX) == base+0x369a810
            arg = u.reg_read(x.UC_X86_REG_RDX)
            if at == base+0xcde250:
                assert 0 < arg <= 4096 and not u.reg_read(x.UC_X86_REG_R8D)
                ptr = next(arena+i*4096 for i in range(1, 16) if arena+i*4096 not in blocks)
                blocks[ptr] = arg
                u.mem_write(ptr, b"\xcd"*arg)
                u.reg_write(x.UC_X86_REG_RAX, ptr)
            else:
                u.mem_write(arg, b"\xdd"*blocks.pop(arg))
            u.reg_write(x.UC_X86_REG_RIP, arena)

        for r in (0xcde250, 0xcde6a0):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, heap, begin=base+r, end=base+r))
        yield address, arena
        assert not blocks, blocks


def registrations(native):
    """Run both world dispatch loops. Wrappers have no generated output."""
    u, base, put = native.u, native.base, native.movement.put

    def get(at, fmt="Q"):
        return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))

    with listener(native) as (registry, arena), ExitStack() as stack:
        worlds = [arena+0x10000, arena+0x20000]
        wrappers = [arena+0x30000+0x300*i for i in range(96)]
        for w in wrappers:
            put(w+8, "I", 7)
        tls = arena+0x50000
        stack.callback(u.reg_write, x.UC_X86_REG_GS_BASE, u.reg_read(x.UC_X86_REG_GS_BASE))
        u.reg_write(x.UC_X86_REG_GS_BASE, tls)
        put(tls+0x10, "Q", 0x100000)
        put(tls+0x58, "Q", tls+0x100)
        put(tls+0x100, "Q", tls+0x200)
        put(tls+0x968, "I", 23)

        def observe(u, at, size, _):
            ptr = u.reg_read(x.UC_X86_REG_RCX)
            if at == base+0xbca840:
                assert u.reg_read(x.UC_X86_REG_XMM1) & 0xffffffff == bits(.625)
                assert u.reg_read(x.UC_X86_REG_XMM2) & 0xffffffff == bits(.03125)
            visits.append((wrappers.index(ptr), get(ptr+8, "I")[0]-7))

        for r in (0xbca840, 0xbcab40):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, observe, begin=base+r, end=base+r))

        def dispatch(world, start, end):
            for reg, value in ((x.UC_X86_REG_R14, world), (x.UC_X86_REG_RBX, world+0xc5a0),
                               (x.UC_X86_REG_RBP, 0), (x.UC_X86_REG_RSP, native.stack-0x88),
                               (x.UC_X86_REG_XMM8, bits(.625)), (x.UC_X86_REG_XMM7, bits(.03125))):
                u.reg_write(reg, value)
            u.emu_start(base+start, base+end, count=500000)
            assert u.reg_read(x.UC_X86_REG_RIP) == base+end

        def snapshot():
            count, = get(registry+16, "I")
            ptr, capacity, extra = get(registry+0x108, "QI4xI")
            assert count <= 30 and extra <= capacity <= 128
            slots = get(registry+24, f"{count}Q") + (get(ptr, f"{extra}Q") if extra else ())
            assert not any(get(registry+8)+get(registry+0x120))
            attached = []
            for w in worlds:
                ptr, n = get(w+0xc530, "Q8xI")
                assert n <= 1 and (not n or get(ptr) == (registry,))
                assert get(w+0xc5a0) == (0,)
                attached.append(n)
            assert get(tls+0x968, "I") == (23,)
            return dict(slots=list(map(wrappers.index, slots)), capacity=capacity, attached=attached,
                        refs=[get(w+8, "I")[0]-7 for w in wrappers])

        for i in range(32):
            count = (0, 1, 29, 30, 31, 34, 48, 96)[i % 8]
            sequence = [(i+13*j) % len(wrappers) for j in range(count)]
            for j, slot in enumerate(sequence + sequence[::-1] + sequence[:4]):
                wi = (i+j) % 2 if i & 8 else i % 2
                native.call(0xbd9ad0, registry, wrappers[slot])
                native.call(0x104fa60, worlds[wi], registry)
                yield dict(add=slot, world=wi, **snapshot())
            for wi in (i % 2, 1-i % 2):
                world = worlds[wi]
                for _ in range(i % 3):
                    visits = []
                    dispatch(world, 0x104b11e, 0x104b173)
                    yield dict(before=visits, world=wi, **snapshot())
                visits = []
                dispatch(world, 0x104b2e0, 0x104b32c)
                dispatch(world, 0x104b3e5, 0x104b40d)
                yield dict(after=visits, world=wi, **snapshot())
        for world in worlds:
            native.call(0xce0ed0, world+0xc530)
