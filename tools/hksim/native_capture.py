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


def _captures(native, insert=None):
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
            if insert:
                if row["instance"] and row["cache"]:
                    yield insert(driver, character, rig, cache, i, row)
                continue
            native.call(0xac6f60, driver, limit=500000)
            yield dict(**row, sampled=sampled, result=pose(cache), after=get(driver+0xc7, "5B"))
    finally:
        for hook in hooks:
            u.hook_del(hook)
        u.mem_unmap(arena, 0x10000)


def insertions(native, alignment=False):
    """AC8B80 with populated bodies, current-pose mapping and release."""
    from native_machine import STUB
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1f30000
    setup, context, rig, mapper, pairs, missing, parents, locks, ref, output = (
        arena+j for j in (0, 0x100, 0x200, 0x300, 0x400, 0x1000, 0x1100, 0x1200, 0x1600, 0x2000))
    data = output+16
    root, local = data+0x100, data+0x160

    def get(p, fmt="Q"):
        return struct.unpack("<"+fmt, u.mem_read(p, struct.calcsize("<"+fmt)))

    def pose(p, n):
        return [get(p+48*j, "12f") for j in range(n)]

    def observe(u, at, size, _):
        if at == base+0xaca66e:
            row["matched"] = pose(u.reg_read(x.UC_X86_REG_RDX), n)
        elif at == base+0xaca96f:
            row["source"] = pose(u.reg_read(x.UC_X86_REG_RCX), n)
        elif at == base+0xaca974:
            row["mapped"] = pose(u.reg_read(x.UC_X86_REG_RBP), m)
        elif at == base+0xacaa9d:
            row["blend"] = struct.unpack("<f", struct.pack("<I", u.reg_read(x.UC_X86_REG_XMM3) & 0xffffffff))[0]

    def run(driver, character, source, cache, i, inputs):
        nonlocal n, m, row
        n = len(inputs["parents"])
        if alignment and n < 3:
            return None
        m = {1: 4, 4: 7, 7: 13, 19: 46, 32: 38}[n]
        length = (m, m//2, 1, m, m-1, 0, m, m)[i % 8]
        target = [-1]+[(j-1)//2 for j in range(1, m)]
        locked = [int((i+j)%3 == 0) for j in range(m)]
        ids = [j*m//n for j in range(n)]
        gaps = [j for j in range(m) if j not in ids]
        put(character+0x50, "Q", setup)
        put(context, "Q", character)
        put(setup+0x20, "QQ", rig, mapper)
        put(mapper+16, "QQQI", source, rig, pairs, n)
        put(mapper+64, "QI", missing, len(gaps))
        # AC9DD0 does not prefill destination model space. Require all
        # unmapped bones to be reconstructed before using the release pose.
        put(mapper+128, "B", 1)
        put(missing, f"{len(gaps)}h", *gaps)
        put(rig+24, "QIIQIIQI", parents, m, m, locks, m, m, ref, m)
        put(parents, f"{m}h", *target)
        for j in range(m):
            put(locks+16*j+8, "B", locked[j])
            put(ref+48*j, "12f", *transform(j*.12, j*.023, j%3))
        for j, k in enumerate(ids):
            put(pairs+64*j, "hh12x12f", j, k, *transform(j*.042, j*.21, (i+j)%3))
        spec = dict(parents=inputs["parents"], target=target, locks=locked, missing=gaps, keep=True,
                    pairs=[(j,k,get(pairs+64*j+16, "12f")) for j,k in enumerate(ids)],
                    chains=[], reference=pose(ref, m))
        put(output, "Q", data)
        put(data, "II", 4096, 7)
        for j, count in enumerate((1, 1, length)):
            put(data+16*(j+1), "4hfBB", count, count, 256+48*j, 48, 1, 0, 1)
        prev = [(1, 0), (0, .875), (.875, .75), (0, 0)][i//3%4]
        curr = [(0, 1), (.125, 0), (.25, .375), (0, 0), (.75, .875), (1, 0)][i%6]
        put(data+0x58, "f", curr[0])
        put(data+0x78, "f", curr[1])
        put(driver+0xb4, "ff", *prev)
        put(driver+0x50, "3h", -1, -1, -1)
        put(driver+0xa0, "Q", 0)
        put(driver+0xc6, "6B", 1, i%3 != 0, i%3 != 1, 9, i%13 == 0, i%17 == 0)
        # Valid AA3A70 header on the supplied pose cache.
        put(cache-16, "QI", 0x121080, 48*n)
        put(STUB+32, "Q", native.machine_scratch)
        root_pose = transform(1+i*.012, i*.079, (i+1)%3)
        put(root, "12f", *root_pose)
        for j in range(length):
            put(local+48*j, "12f", *transform(j*.7+1, (j+i)*.17, j%3, (-1)**j))
        put(local+48*length, "Q", (1 << (length+1))-1)
        row = dict(rig=spec, input=inputs, flags=get(driver+0xc7, "5B"), previous=prev, current=curr,
                   root=get(root, "12f"), locals=pose(local, length))
        if alignment:
            forward, offsets, metadata = arena+0x3000, arena+0x3100, arena+0x3a00
            put(setup+0x30, "Q", forward)
            put(setup+0x40, "Q", metadata)
            put(metadata+0x30, "4f", 0, 0, 1, 0)
            put(forward+16, "QQQI", rig, source, offsets, n)
            put(source+0x28, "Q", arena+0x3c00)
            for j, k in enumerate(ids):
                put(offsets+64*j, "hh12x12f", k, j, *transform(-j*.031, j*.13, j%3))
                put(arena+0x3c08+16*j, "B", (j+i)%3 == 0)
            row["forward"] = dict(parents=target, target=inputs["parents"], locks=[int((j+i)%3 == 0) for j in range(n)],
                                  pairs=[(k,j,get(offsets+64*j+16, "12f")) for j,k in enumerate(ids)],
                                  keep=False, missing=[], chains=[], reference=inputs["reference"])
            indices = [i%n, (i+1)%n, (i+3)%n]
            if i%11 == 0:
                indices[i%3] = -1
            row["indices"] = indices
            put(driver+0x50, "3hb", *indices, 2)
            inputs["mode"] = 2
        native.call(0xac8b80, driver, context, output, limit=500000)
        row.update(after=get(driver+0xc7, "5B"), fractions=get(driver+0xb4, "ff"),
                   world=get(root, "12f"), result=pose(local, length), cache=pose(cache, n))
        if alignment:
            return row
        put(driver+0xc7, "BB", 0, 0)
        put(driver+0x10, "f", .25)
        row["release"] = []
        for j, elapsed in enumerate((.25,) if i%7 == 0 else (0, .0625, .15625, .25, .375)):
            put(driver+0xc0, "f", elapsed)
            put(root, "12f", *transform(j+1, .2*i, j%3))
            for b in range(length):
                put(local+48*b, "12f", *transform((b+j)*.31, .17*(i+b+j), b%3))
            entry = dict(elapsed=elapsed, root=get(root, "12f"), locals=pose(local, length))
            native.call(0xac8b80, driver, context, output, limit=500000)
            snapshot = get(driver+0xa0)[0]
            assert snapshot and get(driver+0xb4, "2f") == (0, 0)
            assert get(root, "12f") == entry["root"]
            if not j:
                row["snapshot"] = pose(snapshot, length)
            assert pose(snapshot, length) == row["snapshot"]
            row["release"].append(dict(**entry, cached=bool(get(driver+0x90)[0]), result=pose(local, length)))
        return row

    n = m = 0
    row = None
    with ExitStack() as stack:
        stack.enter_context(game_units(native))
        # 46 animation bones plus two temporary local arrays exceed 8 KiB.
        stack.callback(u.mem_write, 0x121020, bytes(u.mem_read(0x121020, 8)))
        put(0x121020, "Q", 0x126000)
        stack.callback(u.mem_write, 0x121090, bytes(u.mem_read(0x121090, 8)))
        put(0x121090, "Q", STUB+8)  # supplied cache is reused by the next schedule
        u.mem_map(arena, 0x4000)
        stack.callback(u.mem_unmap, arena, 0x4000)
        for r in (0xaca66e, 0xaca96f, 0xaca974, 0xacaa9d):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, observe, begin=base+r, end=base+r))
        yield from (v for v in _captures(native, run) if v is not None)
