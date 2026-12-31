"""TESObjectREFR update-data construction, Actor virtual and prediction checks."""
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x


def update_data(native):
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1850000
    u.mem_map(arena, 0xa000)
    actor, npc, race, process, middle, stamp, scene, root, frame, strings, stub, manager, group, tls = (
        arena+i for i in (0, 0x400, 0x800, 0xc00, 0x1000, 0x1400, 0x1600, 0x1800, 0x1a00,
                          0x2000, 0x2800, 0x3000, 0x3400, 0x6000))
    page = base+0x369a000
    own = not any(lo <= page <= hi for lo, hi, _ in u.mem_regions())
    if own:
        u.mem_map(page, 4096)
    gs = u.reg_read(x.UC_X86_REG_GS_BASE)
    u.reg_write(x.UC_X86_REG_GS_BASE, tls)
    put(tls+0x58, "Q", tls+0x100)
    put(tls+0x100, "Q", tls+0x200)
    saved = [(base+r, bytes(u.mem_read(base+r, 8))) for r in
             (0x31df410, 0x17c8440, 0x32432cc, 0x33363f4, 0x20b6c10, 0x20b6b98, 0x219deb8)]
    put(base+0x219deb8, "I", 0)
    put(base+0x17c8440, "Q", stub+16)
    u.mem_write(stub, b"\xc3")
    u.mem_write(stub+16, b"\xb8\x03\0\0\0\xc3")
    put(actor, "Q", base+0x191b548)
    put(actor+0x28, "I", 10)
    put(actor+0x38, "QQ", base+0x191bec0, npc)
    put(actor+0x68, "Q", scene)
    put(actor+0xf8, "Q", process)
    put(actor+0x1f8, "Q", race)
    put(npc, "Q", base+0x185ec20)
    put(npc+0x1a, "B", 0x2b)
    put(process+8, "Q", middle)
    put(stamp+8, "I", 10)
    put(base+0x31df410, "Q", group)
    put(group+8, "Q8xI", group+64, 1)
    put(group+64, "Q", group+128)
    put(group+128+32, "I4xQ", 2, group+256)
    put(group+128+112, "I", 2)
    put(group+256, "I", 55)
    put(manager+8, "I", 17)
    put(manager+0x40, "I4xQI", 2, manager+256, 2)
    put(base+0x32432cc, "fI", *struct.unpack("<f", u.mem_read(base+0x20b6bf8, 4)), 0)
    put(base+0x33363f4, "I", 7)
    keys = [base+0x1804388+i*16 for i in range(3)]
    assert [bytes(u.mem_read(k, 16)).split(b"\0")[0] for k in keys] == [
        b"bIsSynced", b"bSpeedSynced", b"bDisableInterp"]
    put(strings+0x578, "3Q", *keys)
    words = []
    for j in range(2):
        wrapper = arena+0x4000+j*0x1000
        project, graph, slots, table = (wrapper+i for i in (0x300, 0x600, 0x800, 0x900))
        put(manager+256+8*j, "Q", wrapper)
        put(wrapper+0x200, "QQ", project, graph)
        put(graph+0xd8, "Q", slots)
        put(graph+0x12c, "B", 1)
        put(slots+16, "QI", slots+64, 3)
        words.append(slots+64)
        put(project+0x7c, "I", 1)
        put(project+0x88, "Q", table+72)
        put(project+0x98, "Q", table)
        for i in range(3):
            put(table+i*24, "Qi4xQ", keys[i], i, table+(i+1)*24)

    def get(at, fmt):
        return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))

    def service(u, at, size, _):
        r = at-base
        if r == 0xbd3350:
            reads.append((u.reg_read(x.UC_X86_REG_RDX)-strings-0x578)//8)
            return
        if r == 0x17e640:
            result = u.reg_read(x.UC_X86_REG_RCX)
            put(result, "I", 42)
        else:
            result = {0x1544f0: strings, 0x671bf0: keyword, 0x65c480: root if viewer else 0,
                      0x1573e0: mounted}.get(r, 0)
        u.reg_write(x.UC_X86_REG_RAX, int(result))
        u.reg_write(x.UC_X86_REG_RIP, stub)

    hooks = [u.hook_add(UC_HOOK_CODE, service, begin=base+r, end=base+r) for r in
             (0x17e640, 0x1544f0, 0x671bf0, 0x65c480, 0x1573e0, 0xce3250, 0xce3510, 0xbd3350)]
    try:
        for i in range(1536):
            reads = []
            sit = (0, 3, 0, 0, 5, 0, 7)[i % 7]
            life = (0, 1, 2, 3, 4, 5, 6, 7, 8)[i//7 % 9]
            knock = (0, 0, 0, 6, 2)[i//63 % 5]
            keyword, viewer, mounted = i % 4 < 2, i % 11 != 0, i % 13 == 0
            flags = sum(1 << bit for bit, divisor in ((1, 17), (8, 2), (17, 5), (23, 3), (29, 19)) if i % divisor == 0)
            weapon = 9 if i % 4 < 3 else 0
            force, interacting, available = i % 8 == 3, i % 9 == 2, i % 10 != 1
            put(npc+16, "I", int(force) << 8)
            put(actor+0x204, "I", flags)
            put(actor+0xc8, "II", sit << 14 | life << 21 | knock << 25 | weapon << 28, (i % 2) << 4)
            put(group+280, "I", 42 if interacting else 56)
            put(middle+0x1a8, "Q", manager if available else 0)
            selected = i//3 % 3
            put(manager+0xb0, "I", selected)
            values = [(i//9+j*5) % 8 for j in range(2)]
            counts = [3 if i % 5 else (i//5+j) % 4 for j in range(2)]
            for ptr, mask, count in zip(words, values, counts):
                put(ptr-64+24, "I", count)
                put(ptr, "3i", *(256 if mask & (1 << k) else 0 for k in range(3)))
            jobs, predict = i % 3 != 1, i % 11 != 3
            put(base+0x20b6c10, "B", jobs)
            put(base+0x20b6b98, "B", predict)
            loaded, distant, full = i % 5 != 3, i % 4 == 1, i % 17 == 2
            put(scene+0x68, "Q", root if loaded else 0)
            put(root+0xf4, "I", distant << 20)
            put(race+0x108, "I", full << 7)
            age = (None, 0, 1, 128, -1)[i//4 % 5]
            put(middle+0x178, "Q", stamp if age is not None else 0)
            put(stamp+0x80, "I", (7-(age or 0)) & 0xffffffff)
            u.mem_write(frame, bytes(48))
            native.call(0x2fcb40, actor, frame)
            assert u.reg_read(x.UC_X86_REG_RAX) == frame
            assert get(frame+8, "4Q") == (base+0x6b2320, actor, root+0xa0 if viewer else 0, actor+0xe0)
            assert get(manager+8, "I") == (17,) and get(stamp+8, "I") == (10,)
            yield dict(sit=sit, life=life, knock=knock, flag4=bool(i % 2), keyword=keyword, mounted=mounted,
                       flags=flags, weapon=weapon, force=force, interacting=interacting, available=available,
                       selected=selected, values=values, counts=counts, jobs=jobs, predict=predict, loaded=loaded,
                       distant=distant, full=full, age=age, reads=reads, result=get(frame+0x28, "H5B"),
                       after=get(actor+0x204, "I")[0])
    finally:
        for hook in hooks:
            u.hook_del(hook)
        for ptr, data in saved:
            u.mem_write(ptr, data)
        u.reg_write(x.UC_X86_REG_GS_BASE, gs)
        if own:
            u.mem_unmap(page, 4096)
        u.mem_unmap(arena, 0xa000)
