"""AC6F60: pre-registration capture into the allocated ragdoll pose."""
import math
import struct
from contextlib import contextmanager, ExitStack
from unicorn import UC_HOOK_CODE, UC_PROT_WRITE
from unicorn import x86_const as x
from native_tracks import transform


@contextmanager
def game_units(native):
    """5499F6 -> AC8FE0. Other isolated tests supply preconverted translations."""
    u, base = native.u, native.base
    with ExitStack() as stack:
        for r in (0x20be160, 0x325bb84):
            page = (base+r) & ~4095
            flags = next(flags for low, high, flags in u.mem_regions() if low <= page <= high)
            u.mem_protect(page, 4096, flags | UC_PROT_WRITE)
            stack.callback(u.mem_protect, page, 4096, flags)
            stack.callback(u.mem_write, base+r, bytes(u.mem_read(base+r, 4)))
        scale, = struct.unpack("<f", u.mem_read(base+0x17f423c, 4))
        assert scale == 69.99124908447266
        native.call(0xac8fe0, xmm0=scale)
        assert u.mem_read(base+0x20be160, 4) == struct.pack("<f", scale)
        assert u.mem_read(base+0x325bb84, 4) == struct.pack("<f", 1/scale)
        yield


def captures(native):
    with game_units(native):
        yield from _captures(native)


def _captures(native):
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1ea0000
    driver, character, frame, instance, bodies, mapping, rig, parents, world, reference, cache, storage = (
        arena+n for n in (0, 0x100, 0x200, 0x300, 0x400, 0x600, 0x700, 0x800, 0x900, 0x1000, 0x2000, 0x3000))

    def get(at, fmt):
        return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))

    def pose(p):
        return [get(p+48*j, "12f") for j in range(count)]

    def observe(u, at, size, _):
        if at == base+0xaca0ea:
            row["raw"] = pose(u.reg_read(x.UC_X86_REG_RSI))
        elif at == base+0xaca1df:
            row["basis"] = get(u.reg_read(x.UC_X86_REG_R8), "12f")
        elif at == base+0xaca21c:
            row["locals"] = pose(u.reg_read(x.UC_X86_REG_R9))
        elif at == base+0xc022df:
            index, offset = divmod(u.reg_read(x.UC_X86_REG_RBX)-storage-0x1b0, 0x300)
            assert not offset and 0 <= index < count
            sampled.append([index])
        elif at == base+0xc02312:
            sampled[-1].append(get(u.reg_read(x.UC_X86_REG_RDI), "16f"))

    u.mem_map(arena, 0x10000)
    hooks = [u.hook_add(UC_HOOK_CODE, observe, begin=base+r, end=base+r)
             for r in (0xaca0ea, 0xaca1df, 0xaca21c, 0xc022df, 0xc02312)]
    try:
        put(driver+0x80, "Q", character)
        put(character+0x88, "Q", frame)
        put(instance+0x40, "Q", rig)
        put(world+0x10, "Q", world+64)
        for i in range(512):
            count = (1, 4, 7, 19, 32)[(i+i//10) % 5]
            ancestry = [-1]+[(j-1)//2 if i % 3 else j-1 for j in range(1, count)]
            order = [(j+i) % count if (i+j) % 4 else -1 for j in range(count)]
            put(rig+0x18, "QI", parents, count)
            put(rig+0x30, "I4xQI", count, reference, count)
            put(parents, f"{count}h", *ancestry)
            put(instance+0x10, "QI", bodies, count)
            put(instance+0x30, "QI", mapping, count)
            put(mapping, f"{count}i", *order)
            mode = (i//2) % 5
            interpolate = bool(i & 1)
            time = (0, .125, .21875, .25, .3125, .5)[i//3 % 6]
            put(world+64+0x24, "f", time)
            put(driver+0x1d, "B", interpolate)
            put(driver+0x56, "B", mode)
            put(driver+0x88, "QQ", instance if i % 29 else 0, cache if i % 31 else 0)
            put(driver+0xc7, "5B", int(i % 7 != 0), int(i % 3 != 0), 9, 1, 1)
            flags = get(driver+0xc7, "5B")
            t = transform(i % 8, i*.017, i % 3)
            t[8:11] = [(1, .6, 1.25, 2, 0, -1)[i//5 % 6]]*3
            put(frame, "12f", *t)
            samples = []
            for j in range(count):
                put(reference+48*j, "12f", *transform((j+1)*.25, (i+j)*.025, j % 3))
                address = storage+0x300*j
                available = not j or (j+i) % 11 != 0
                put(bodies+8*j, "Q", address if available else 0)
                if not available:
                    samples.append(None)
                    continue
                put(address+0x10, "Q", world if i % 13 else 0)
                angle = (i*3+j)*.077
                q = [math.cos(angle)*.6, math.sin(angle)*.6, math.sin(angle*.37)*.8, math.cos(angle*.37)*.8]
                put(address+0x280, "12f", j+.5, i*.025, -j*.45, 0, *q, 1, 1, 1, 1)
                native.call(0xaa8260, address+0x280, address+0x170)
                other = transform(j, angle+.45, j % 3, (-1)**j)[4:8]
                put(address+0x1b0, "20f", j, i*.1, .125, .125, j+.75, i*.1+.5, -.4, 8,
                    *q, *other, .13, -.25, .3, 0)
                samples.append(get(address+0x170, "36f"))
            u.mem_write(cache, bytes(48*count))
            sampled = []
            row = dict(parents=ancestry, reference=pose(reference), mapping=order, bodies=samples,
                       character=get(frame, "12f"), mode=mode, interpolate=interpolate,
                       time=time if i % 13 else None, flags=flags, instance=bool(i % 29), cache=bool(i % 31))
            native.call(0xac6f60, driver, limit=500000)
            yield dict(**row, sampled=sampled, result=pose(cache), after=get(driver+0xc7, "5B"))
    finally:
        for hook in hooks:
            u.hook_del(hook)
        u.mem_unmap(arena, 0x10000)
