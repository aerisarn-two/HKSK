"""Build and dispatch Skyrim's Main prepare render list on a serial worker."""
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_movement import bits


def actor_jobs(native, dispatch=False):
    base, u, put = native.base, native.u, native.movement.put
    arena = 0x1850000
    u.mem_map(arena, 0x5000)
    handle, jobs, entries, counts, waits, stub, tls = (arena+i for i in
        (0, 0x100, 0x400, 0x800, 0x900, 0xa00, 0x1000))
    page = base+0x369a000
    own = not any(lo <= page <= hi for lo, hi, _ in u.mem_regions())
    if own:
        u.mem_map(page, 4096)
    gs = u.reg_read(x.UC_X86_REG_GS_BASE)
    u.reg_write(x.UC_X86_REG_GS_BASE, tls)
    put(tls+0x58, "Q", tls+0x100)
    put(tls+0x100, "Q", tls+0x200)
    put(tls+0x200+0x688, "I", 2)  # registered worker
    u.mem_write(stub, b"\xc3")
    saved = bytes(u.mem_read(page+0xc98, 4))
    if saved != struct.pack("<I", 2):
        put(page+0xc98, "I", 2)

    def get(at, fmt="Q"):
        return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))

    # Keep the real table and job-list builder. Supply preallocated arrays,
    # fixed strings, OS events and observers in place of the top-level jobs.
    table = base+0x20b4d90
    observed, hooks = [], []
    def observe(u, at, size, _):
        r = at-base
        if r == 0x60efcc:
            put(u.reg_read(x.UC_X86_REG_RCX), "Q", u.reg_read(x.UC_X86_REG_RDX))
        elif r == 0x60efff:
            u.reg_write(x.UC_X86_REG_RAX, handle)
        elif r == 0x60f04b:
            assert u.reg_read(x.UC_X86_REG_RCX) == handle
            put(handle, "Q", jobs)
            for offset, ptr in ((0, entries), (0x18, counts), (0x48, waits)):
                put(jobs+offset, "QI", ptr, 64)
        elif r == 0x60f05a:
            u.reg_write(x.UC_X86_REG_RAX, 0)
        elif r not in (0x60f0ff, 0xebc039):
            observed.append(r)
            if dispatch and r in (0x6e5100, 0x6e5170):
                return
            u.reg_write(x.UC_X86_REG_RIP, stub)
            return
        u.reg_write(x.UC_X86_REG_RIP, at+size)

    try:
        for r in (0x60efcc, 0x60efff, 0x60f04b, 0x60f05a, 0x60f0ff, 0xebc039):
            hooks.append(u.hook_add(UC_HOOK_CODE, observe, begin=base+r, end=base+r))
        native.call(0x60ef30, arena+0xb00, table, base+0x1906448, 0x87)
        assert get(handle+16)[0] == base+0x20b4ec0
        sequence = []
        for i in range(get(jobs+16, "I")[0]):
            fn, arg = get(entries+16*i, "QQ")
            if fn == base+0xebdea0:
                sequence.append({base+0x3301880: "signal", base+0x3301884: "wait"}[arg])
            else:
                assert arg == 0
                sequence.append(fn-base)
                hooks.append(u.hook_add(UC_HOOK_CODE, observe, begin=fn, end=fn))
        assert sequence[:5] == [0x6e50c0, 0x6e5100, "signal", "wait", 0x6e5280]
        assert sequence[sequence.index(0x6e5170)-1] == "wait"
        # EBBE30 chooses EBC170 directly when worker count +CC is zero.
        native.call(0xebb1b0, handle, limit=500000 if dispatch else 50000)
        assert observed == [r for r in sequence if isinstance(r, int)]
        groups = get(jobs+0x28, "I")[0]
        assert not any(get(counts, f"{groups}Q"))
        if dispatch:
            return
        # A second worker arriving at the first wait cannot take the next
        # task while either Actor update end or Actor movement is pending.
        for pending in (1, 2):
            put(jobs+0x90, "Q", 3)
            put(arena+0xc00, "Q4I", 0, 0, 1, 3, 0)
            put(counts, "Q", pending)
            put(waits, "I", 0)
            native.call(0xebc170, jobs, 0, arena+0xc00)
            assert get(jobs+0x90)[0] == 3 and get(waits, "I")[0] == 1
            assert u.reg_read(x.UC_X86_REG_RAX) == 4
        return dict(sequence=sequence, observed=observed, groups=groups)
    finally:
        for hook in hooks:
            u.hook_del(hook)
        u.reg_write(x.UC_X86_REG_GS_BASE, gs)
        if own:
            u.mem_unmap(page, 4096)
        elif saved != struct.pack("<I", 2):
            u.mem_write(page+0xc98, saved)
        u.mem_unmap(arena, 0x5000)


class ActorJobs:
    """One enabled process-list row and the same actor's animation handle."""
    def __init__(self, feedback, arena, ordinary):
        self.feedback, self.native = feedback, feedback.native
        self.ordinary = ordinary
        self.actor, self.row = feedback.actor, arena
        base, u, put = self.native.base, self.native.u, self.native.movement.put
        self.saved = [(base+r, bytes(u.mem_read(base+r, 8))) for r in
                      (0x3245540, 0x324f0b0, 0x3275608, 0x31a5720, 0x323042c)]
        put(base+0x3245540, "Q", self.row)
        put(base+0x324f0b0, "Q", base+0x192e6b8)  # IMovementMotionDrivenControl absent
        put(base+0x31a5720, "Q", arena+256)  # ordinary timer
        put(base+0x3275608, "f", feedback.interval)
        # Handle lookup, scene preparation and work after the graph call.
        self.hooks = [u.hook_add(UC_HOOK_CODE, self.observe, begin=base+r, end=base+r) for r in
                      (0x78990b, 0x789939, 0x789941, 0x789949, 0x789963, 0x78996e,
                       0x7977b0, 0x67c210, 0x67c380, 0x2fdeb0)]
        if ordinary:
            assert self.feedback.get(base+0x20d19f8, "B")[0]
            self.hooks.append(u.hook_add(UC_HOOK_CODE, self.observe, begin=base+0x67d142, end=base+0x67d142))

    def observe(self, u, at, size, _):
        r = at-self.native.base
        if r in (0x7977b0, 0x67c210, 0x67c380, 0x2fdeb0):
            self.trace.append(r)
            if r in (0x67c380, 0x2fdeb0):
                assert u.reg_read(x.UC_X86_REG_RCX) == self.actor
                assert u.reg_read(x.UC_X86_REG_XMM1) & 0xffffffff == bits(self.feedback.interval)
            return
        if r == 0x78990b:
            assert self.feedback.get(u.reg_read(x.UC_X86_REG_RCX), "I")[0] == 42
            self.native.movement.put(u.reg_read(x.UC_X86_REG_RDX), "Q", self.actor)
            self.native.movement.put(self.actor+0x28, "I", 11)
        elif r == 0x67d142:
            self.displacement = self.feedback.get(u.reg_read(x.UC_X86_REG_R8), "3f")
            if self.feedback.physical:
                return
        u.reg_write(x.UC_X86_REG_RIP, at+size)

    def run(self, k):
        u, base, put = self.native.u, self.native.base, self.native.movement.put
        self.trace = []
        put(self.row, "QfB", self.actor, 0 if self.ordinary else .03125, 1)
        put(self.feedback.high+0x1fc, "i", 99)
        if self.ordinary:
            return self.run_ordinary(k)
        u.reg_write(x.UC_X86_REG_RSP, self.native.stack)
        u.reg_write(x.UC_X86_REG_RCX, 0)
        u.emu_start(base+(0x789320 if k % 2 else 0x789380), base+0x67d142, count=100000)
        assert u.reg_read(x.UC_X86_REG_RIP) == base+0x67d142
        assert self.feedback.get(self.feedback.high+0x1fc, "i")[0] == -1
        displacement = self.feedback.get(u.reg_read(x.UC_X86_REG_R8), "3f")
        # Stop at the physical boundary. The next worker receives the updated
        # process, actor angles and tilt; no proxy or cell simulation here.
        self.native.call(0x7898e0, 42, limit=1200000)
        assert self.trace == [0x7977b0, 0x67c210, 0x67c380, 0x2fdeb0]
        assert self.feedback.get(self.actor+0x28, "I")[0] == 10
        return displacement

    def run_ordinary(self, k):
        # 6E5100 supplies zero. Let the worker return through 67BDB1;
        # observe the physical input at Actor +640, optionally integrating it.
        put, get = self.native.movement.put, self.feedback.get
        self.displacement = None
        global_flag = k % 3 == 1
        put(self.native.base+0x323042c, "I", int(global_flag))
        controller = get(self.feedback.middle+0x250)[0]
        initial = (int(k % 4 == 2) << 18) | (int(k % 5 == 3) << 20)
        if self.feedback.physical:
            initial = get(controller+0x218, "I")[0]
        else:
            put(controller+0x218, "I", initial)
        put(self.feedback.high+0x1f4, "f", 1)
        self.native.call(0x789320, 0, limit=1000000)
        assert get(self.feedback.high+0x1fc, "i")[0] == -1
        assert get(self.feedback.high+0x1f4, "I")[0] == 0xff7fffff
        self.feedback.data["post"] = dict(initial=initial, globalFlag=global_flag,
                                          flags=get(self.actor+0x204, "I")[0])
        if self.feedback.physical and self.feedback.physical.feet:
            self.feedback.physical.before_animation()
        self.native.call(0x7898e0, 42, limit=1200000)
        expected = [0x67c210, 0x67c380] if self.displacement is not None else []
        assert self.trace == [0x7977b0, *expected, 0x2fdeb0]
        return self.displacement

    def close(self):
        for hook in self.hooks:
            self.native.u.hook_del(hook)
        for ptr, data in self.saved:
            self.native.u.mem_write(ptr, data)


def scheduled(native):
    from native_transform import synced
    order = actor_jobs(native)
    assert order["observed"].index(0x6e5100) < order["observed"].index(0x6e5170)
    yield from synced(native, managed=True, embedded=True, feedback=True, actions=True, prepared=True, scheduled=True)


def process_lists(native):
    """Run both real child lists inside the native outer serial worker.
    Stop at movement, animation and extra-cell work; supply handle services,
    temporary arrays, thread identity, event and allocator services."""
    base, u, put = native.base, native.u, native.movement.put
    arena = 0x1860000
    lists, timer, effect, stub = (arena+i for i in (0, 0x600, 0x700, 0x900))
    u.mem_map(arena, 0x16000)
    handles, rows = arena+0x10000, arena+0x10400
    pages = [base+i for i in (0x3220000, 0x3244000, 0x3301000)]
    for page in pages:
        u.mem_map(page, 4096)
    saved = [(base+r, bytes(u.mem_read(base+r, size)), prot)
             for r, size, prot in ((0x219e570, 8, False), (0x3230778, 8, False),
                                  (0x3245540, 24, True), (0x31a5720, 8, False),
                                  (0x3275608, 4, False), (0x20ccac8, 8, False),
                                  (0x20a54f8, 4, False),
                                  (0x17c8440, 8, False))]
    put(base+0x219e570, "Q", lists)
    put(base+0x3230778, "Q", 0)  # NPC list only
    put(base+0x31a5720, "Q", timer)
    put(base+0x17c8440, "Q", stub)
    u.mem_write(stub, bytes.fromhex("b8 01000000 c3"))
    u.mem_protect(base+0x3245000, 4096, 7)
    put(base+0x3245540, "QI4xI", rows, 160, 0)
    for j in range(2):
        handle = arena+0x1000+j*0x1000
        jobs = handle+0x100
        put(base+0x3220a30+8*j, "Q", handle)
        put(handle, "Q", jobs)
        put(jobs, "QI", arena+0x12000+j*0x2000, 384)
        for offset, ptr in ((0x18, handle+0x800), (0x48, handle+0xa00)):
            put(jobs+offset, "QI", ptr, 64)

    def get(ptr, fmt="Q"):
        return struct.unpack("<"+fmt, u.mem_read(ptr, struct.calcsize("<"+fmt)))[0]

    def service(u, at, size, _):
        r = at-base
        rcx, rdx = u.reg_read(x.UC_X86_REG_RCX), u.reg_read(x.UC_X86_REG_RDX)
        if r in (0x77cb37, 0x78a320, 0x78990b, 0x7899d6):
            actor = lookup.get(get(rcx, "I"), 0)
            if actor:
                put(actor+0x28, "I", get(actor+0x28, "I")+1)
            put(rdx, "Q", actor)
        elif r in (0x783810, 0x7838a6):
            put(rcx, "I", identities[rdx])
        elif r in (0x783759, 0x78379f):
            put(rcx-16, "QI", arena+(0x11000 if r == 0x783759 else 0x11800), 160)
        elif r == 0x77ca01:
            assert len(order) >= 127  # diagnostic only
        elif r in (0x789320, 0x7898e0, 0x7899b0):
            if r == 0x789320:
                row = rows+16*rcx
                assert get(row+8, "f") == 0 and get(row+12, "B") == 1
                rcx = identities[get(row)]
            enqueued.append([r, rcx])
            return
        elif r in (0x67bbbb, 0x789954, 0x7899e9):
            delta = struct.unpack("<f", struct.pack("<I", u.reg_read(x.UC_X86_REG_XMM1) & 0xffffffff))[0]
            visits.append([r, identities[rcx], 0 if r == 0x7899e9 else delta])
            if r == 0x67bbbb:
                u.reg_write(x.UC_X86_REG_RIP, base+0x67bdb1)
                return
        u.reg_write(x.UC_X86_REG_RIP, at+size)

    sites = (0x77cb37, 0x78a320, 0x78990b, 0x7899d6, 0x783810, 0x7838a6, 0x783759,
             0x78379f, 0x783936, 0x783994, 0x789320, 0x7898e0, 0x7899b0, 0x67bbb0,
             0x67bbbb, 0x789939, 0x789941, 0x789949, 0x789954, 0x789963, 0x78996e,
             0x7899e9, 0x6e525b, 0xebe575, 0x77ca01)
    hooks = [u.hook_add(UC_HOOK_CODE, service, begin=base+r, end=base+r) for r in sites]
    try:
        lookup, identities, actors = {}, {}, []
        for i in range(18):
            actor = arena+0x3000+i*0xa00
            process, high, cell, loaded, root = (actor+j for j in (0x200, 0x400, 0x700, 0x800, 0x900))
            key = i+101
            if i != 1:
                lookup[key] = actor
            identities[actor] = key
            put(actor, "Q", base+0x191b548)
            put(actor+0x28, "I", 12)
            flags = {3: 1 << 21, 4: 32, 5: 2048}.get(i, 0)
            extra = {6: 514, 7: 0}.get(i, 2)
            put(actor+0x10, "I", flags)
            put(actor+0xe8, "I", extra)
            put(actor+0xf8, "Q", 0 if i == 2 else process)
            put(process+0x10, "Q", high)
            put(process+0x137, "B", i in (8, 14))
            put(actor+0x60, "QQ", 0 if i == 9 else cell, 0 if i == 10 else loaded)
            put(loaded+0x68, "Q", 0 if i == 11 else root)
            put(root+0x30, "Q", 0 if i == 12 else root)
            put(cell+0x44, "B", 6 if i == 13 else 7)
            put(cell+0x10, "I", 8192 if i in (0, 3, 14, 17) else 0)
            actors.append(dict(key=key, resolved=i != 1, flags=flags, extra=extra, process=i != 2,
                               blocked=bool(get(process+0x137, "B")), root=i not in (10, 11),
                               parent=i != 12, cell=None if i == 9 else get(cell+0x44, "B"),
                               cellFlags=get(cell+0x10, "I")))
        for k in range(96):
            enqueued, visits = [], []
            order = [a["key"] for a in actors]
            pivot = k % len(order)
            order = order[pivot:]+order[:pivot]+[101]
            if k % 19 == 18:
                order = []
            if k in (4, 5, 6):
                order = (order*7)[:123+k]
            move, animate = k % 5 != 2, k % 7 != 3
            put(lists+0x1e5, "BB", move, animate)
            put(handles, f"{len(order)}I", *order)
            put(lists+0x30, "Q8xI", handles, len(order))
            dt = (0, .03125, .02, .12)[k % 4]
            ratio = ((1, 1), (.7, 1.2), (1.3, .77))[k//4 % 3]
            mode = (0, 4, 4, 4, 4, 4)[k//12 % 6]
            kind = k//12 % 6
            factor = (.33, 2.4, -1, 0)[(k+k//4) % 4]
            put(base+0x3275608, "f", dt)
            put(base+0x20ccac8, "ff", *ratio)
            fallback = .83 if k % 3 else 1
            put(base+0x20a54f8, "f", fallback)
            put(timer+0x20, "I", mode)
            put(timer+0x30, "Q", 0 if kind == 1 else effect)
            put(timer+0x98, "Q", lookup[101])
            put(effect+0x28, "Q", 0 if kind == 5 else effect+0xd0)
            put(effect+0xc8, "I", 3)
            put(effect+0x58, "I", 3 if kind == 2 else 1)
            put(effect+0xa0, "Q", 0 if kind == 3 else effect)
            put(effect+0x6c, "f", factor)
            for actor in lookup.values():
                put(actor+0x400+0x1f4, "f4xi", 2, 99)
            actor_jobs(native, dispatch=True)
            assert get(base+0x3244170, "I") == 0
            reset = [key for key, actor in lookup.items() if get(actor+0x400+0x1fc, "i") == -1]
            for key, actor in lookup.items():
                assert get(actor+0x400+0x1f4, "I") == (0xff7fffff if key in reset else bits(2))
                refs = sum(get(rows+16*j) == actor for j in range(get(base+0x3245550, "I")))
                assert get(actor+0x28, "I") == 12+refs
            yield dict(actors=actors, order=order, move=move, animate=animate, dt=dt, ratio=ratio,
                       mode=mode, effect=kind != 1, disabled=kind == 2, named=kind != 5, linked=kind != 3,
                       factor=factor, fallback=fallback,
                       target=101, enqueued=enqueued, visits=visits, reset=reset)
    finally:
        for hook in hooks:
            u.hook_del(hook)
        for ptr, data, protect in saved:
            u.mem_write(ptr, data)
            if protect:
                u.mem_protect(ptr & ~4095, 4096, 5)
        for page in pages:
            u.mem_unmap(page, 4096)
        u.mem_unmap(arena, 0x16000)
