"""Build and dispatch Skyrim's Main prepare render list on a serial worker."""
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_movement import bits


def actor_jobs(native):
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
        assert sequence[:4] == [0x6e50c0, 0x6e5100, "signal", "wait"]
        assert sequence[sequence.index(0x6e5170)-1] == "wait"
        # EBBE30 chooses EBC170 directly when worker count +CC is zero.
        native.call(0xebb1b0, handle)
        assert observed == [r for r in sequence if isinstance(r, int)]
        groups = get(jobs+0x28, "I")[0]
        assert not any(get(counts, f"{groups}Q"))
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
    def __init__(self, feedback, arena):
        self.feedback, self.native = feedback, feedback.native
        self.actor, self.row = feedback.actor, arena
        base, u, put = self.native.base, self.native.u, self.native.movement.put
        self.saved = [(base+r, bytes(u.mem_read(base+r, 8))) for r in
                      (0x3245540, 0x324f0b0, 0x3275608, 0x31a5720)]
        put(base+0x3245540, "Q", self.row)
        put(base+0x324f0b0, "Q", base+0x192e6b8)  # IMovementMotionDrivenControl absent
        put(base+0x31a5720, "Q", arena+256)  # ordinary timer
        put(base+0x3275608, "f", .03125)
        # Handle lookup, scene preparation and work after the graph call.
        self.hooks = [u.hook_add(UC_HOOK_CODE, self.observe, begin=base+r, end=base+r) for r in
                      (0x78990b, 0x789939, 0x789941, 0x789949, 0x789963, 0x78996e,
                       0x7977b0, 0x67c210, 0x67c380, 0x2fdeb0)]

    def observe(self, u, at, size, _):
        r = at-self.native.base
        if r in (0x7977b0, 0x67c210, 0x67c380, 0x2fdeb0):
            self.trace.append(r)
            if r in (0x67c380, 0x2fdeb0):
                assert u.reg_read(x.UC_X86_REG_RCX) == self.actor
                assert u.reg_read(x.UC_X86_REG_XMM1) & 0xffffffff == bits(.03125)
            return
        if r == 0x78990b:
            assert self.feedback.get(u.reg_read(x.UC_X86_REG_RCX), "I")[0] == 42
            self.native.movement.put(u.reg_read(x.UC_X86_REG_RDX), "Q", self.actor)
            self.native.movement.put(self.actor+0x28, "I", 11)
        u.reg_write(x.UC_X86_REG_RIP, at+size)

    def run(self, k):
        u, base, put = self.native.u, self.native.base, self.native.movement.put
        self.trace = []
        put(self.row, "QfB", self.actor, .03125, 1)
        put(self.feedback.high+0x1fc, "i", 99)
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
