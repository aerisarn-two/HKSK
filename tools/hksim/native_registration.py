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


def dispatch(native, world, start, end, delta=.03125):
    u, base = native.u, native.base
    for reg, value in ((x.UC_X86_REG_R14, world), (x.UC_X86_REG_RBX, world+0xc5a0),
                       (x.UC_X86_REG_RBP, 0), (x.UC_X86_REG_RSP, native.stack-0x88),
                       (x.UC_X86_REG_XMM8, bits(.625)), (x.UC_X86_REG_XMM7, bits(delta))):
        u.reg_write(reg, value)
    u.emu_start(base+start, base+end, count=500000)
    assert u.reg_read(x.UC_X86_REG_RIP) == base+end


class WorldClock:
    """104AF64 through the end of serial pre-step dispatch. Supply lock
    services and broadphase maintenance. Optionally run the island solver."""
    def __init__(self, native, stack, world, physics, get, integrate=False, stop_before_late=False, *, simulation=None):
        u, base, put = native.u, native.base, native.movement.put
        self.native, self.get, self.world, self.physics = native, get, world, physics
        self.sim = physics+0x1000 if simulation is None else simulation
        self.stop = base+(0x104b2e0 if integrate and not stop_before_late else 0x104b173)
        # A longer cached translation can run past emu_start's stop PC.
        # The late callback starts at the same address after integration.
        self.running = False
        def stop(u, at, size, _):
            if self.running:
                u.emu_stop()
        stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, stop, begin=self.stop, end=self.stop))
        self.visits, self.steps = [], []
        u.mem_map(base+0x3271000, 4096)
        stack.callback(u.mem_unmap, base+0x3271000, 4096)
        for r in (0x20d1748, 0x20d1750):
            stack.callback(u.mem_write, base+r, bytes(u.mem_read(base+r, 4)))
        put(physics+0x10, "Q", self.sim)
        put(physics+0x70, "Q", physics+0x2000)
        put(physics+0xc8, "Q", physics+0x2200)
        put(physics+0x288, "Q", physics+0x2400)
        put(self.sim+24, "Q", physics)
        put(physics+0x2000, "Q", physics+0x2100)
        put(physics+0x2120, "Q", physics+0x2800)
        u.mem_write(physics+0x2800, b"\x31\xc0\xc3")

        def watch(u, at, size, _):
            if at == base+0xbc9810:
                def scalar(reg):
                    return struct.unpack("<f", struct.pack("<I", u.reg_read(reg) & 0xffffffff))[0]
                self.visits.append((scalar(x.UC_X86_REG_XMM1), scalar(x.UC_X86_REG_XMM2),
                                    *get(self.sim+0x24, "ff")))
            else:
                if at == base+0xb6e1b0:
                    self.steps.append(get(u.reg_read(x.UC_X86_REG_RDX), "4f"))
                    if integrate:
                        return
                u.reg_write(x.UC_X86_REG_RIP, physics+0x2800)
        for r in (0xaa2af0, 0xaa2b50, 0xb6e1b0, 0xbc9810):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, watch, begin=base+r, end=base+r))

    def free_islands(self, stack, islands, refit=False, sweep=False):
        """Real B6E1B0 scan, supplied solver memory availability and
        optional B67210 body refit, no collision detection."""
        native, world = self.native, self.physics
        u, base, put = native.u, native.base, native.movement.put
        put(world+0x3d4, "I", 4)
        put(world+0x3e0, "f", .25)
        put(world+0x40, "QI", world+0x700, len(islands))
        for i, island in enumerate(islands):
            put(world+0x700+8*i, "Q", island)
            put(island+0x20, "Q", world)
            put(island+0x32, "B", 4)
        stack.callback(u.mem_write, base+0x325bb70, bytes(u.mem_read(base+0x325bb70, 8)))
        put(base+0x325bb70, "Q", world+0x2900)
        put(world+0x2900, "Q", world+0x2a00)
        put(world+0x2a38, "Q", world+0x2810)
        u.mem_write(world+0x2810, b"\xb8\x01\x00\x00\x00\xc3")
        def skip(u, at, size, _):
            u.reg_write(x.UC_X86_REG_RIP, world+0x2800)
        for r in (0xb67210, 0xb6de30, 0x10d5600):
            if refit and r == 0xb67210:
                continue
            if sweep and r in (0xb6de30,0x10d5600):
                continue
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, skip, begin=base+r, end=base+r))

    def maintenance(self, stack, bodies, target, limit, record):
        """Snapshot every sweep immediately after B80D60, before dirty
        islands wake, sleep or consolidate. Include inactive bodies."""
        native, get = self.native, self.get
        manager = self.physics+0x2000
        native.call(0xb80a30,manager)
        native.movement.put(manager+16,"ff",target,limit)
        def watch(u,at,size,_):
            step = get(u.reg_read(x.UC_X86_REG_RBX),"4f")
            assert step == get(self.physics+0x2b0,"4f")
            times = [get(b+0x1bc,"f")[0] for b in bodies]
            record(dict(step=step,bases=times))
        at = native.base+0xb80b32
        stack.callback(native.u.hook_del,native.u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))

    def start(self, continuous, current, discrete, tolerance):
        put = self.native.movement.put
        put(self.sim, "Q", self.native.base+(0x1a96198 if continuous else 0x19f4930))
        put(self.sim+0x24, "5f", current, discrete, 0, -1, tolerance)

    def run(self, interval, fixed):
        u, base, put = self.native.u, self.native.base, self.native.movement.put
        put(base+0x20d1748, "f", interval)
        put(base+0x20d1750, "f", fixed)
        self.visits.clear()
        self.steps.clear()
        for reg, value in ((x.UC_X86_REG_R14, self.world), (x.UC_X86_REG_R13, self.physics),
                           (x.UC_X86_REG_R12, 1), (x.UC_X86_REG_RBP, 0),
                           (x.UC_X86_REG_RSP, self.native.stack-0x208),
                           (x.UC_X86_REG_XMM8, bits(1)), (x.UC_X86_REG_XMM7, 0)):
            u.reg_write(reg, value)
        self.running = True
        try:
            u.emu_start(base+0x104af64, self.stop, count=2000000)
        finally:
            self.running = False
        assert u.reg_read(x.UC_X86_REG_RIP) == self.stop
        assert self.get(self.physics+0x130, "I") == (0,)
        return dict(interval=interval, fixed=fixed, before=self.visits.copy(), steps=self.steps.copy(),
                    times=self.get(self.sim+0x24, "4f"))


def world_clocks(native, rebase=False):
    u, put = native.u, native.movement.put
    def get(at, fmt="Q"):
        return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))

    with listener(native) as (registry, arena), ExitStack() as stack:
        world, physics = arena+0x10000, arena+0x20000
        tls = arena+0x30000
        stack.callback(u.reg_write, x.UC_X86_REG_GS_BASE, u.reg_read(x.UC_X86_REG_GS_BASE))
        u.reg_write(x.UC_X86_REG_GS_BASE, tls)
        put(tls+0x10, "Q", 0x100000)
        put(tls+0x58, "Q", tls+0x100)
        put(tls+0x100, "Q", tls+0x200)
        put(tls+0x968, "I", 23)
        native.call(0x104fa60, world, registry)
        clock = WorldClock(native, stack, world, physics, get)
        if rebase:
            manager = physics+0x2000
            native.call(0xb80a30,manager)
            native.call(0xb80a60,manager,physics)
            assert get(manager+16,"ff") == (33.,63.) and get(clock.sim+36,"ff") == (33.,33.)
            def watch(u,at,size,_):
                if at == native.base+0xb80d60:
                    old = get(u.reg_read(x.UC_X86_REG_R8),"4f")
                    assert old == get(physics+0x2b0,"4f") == get(physics+0x2260,"4f")
                    shifts.append([len(clock.steps),*old,*get(clock.sim+36,"4f")])
                elif at == native.base+0xb6cf8e:
                    collision.append(get(u.reg_read(x.UC_X86_REG_RDX),"4f"))
                else:
                    current = get(u.reg_read(x.UC_X86_REG_RSP)+32,"4f")
                    assert current == get(physics+0x2b0,"4f") == get(physics+0x2260,"4f")
                    after.append([*current,*get(clock.sim+36,"4f")])
            for r in (0xb80d60,0xb6ce74,0xb6cf8e):
                stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=native.base+r,end=native.base+r))
        for i in range(128):
            fixed = (.016, 1/60, .015625, .03125)[i%4]
            start = (0, .00390625, 16, 1024)[i//4%4]
            lead = (0, .00390625, .015625, .0234375)[i//16%4]
            tolerance = (0, .0001, .00390625, .0078125)[(i+i//4)%4]
            if rebase:
                target,limit = ((33,63),(33,63),(8,64),(1,128))[i//16%4]
                start = limit-(0,.015625,.0625,.125)[i//4%4]
                put(manager+16,"ff",target,limit)
            clock.start(i >= 64, start, start+lead, tolerance)
            rows = []
            for frame in range(16):
                shifts,after,collision = [],[],[]
                dt = (.00390625, .0078125, fixed, fixed*2, .03125, .047, .0625, .012)[(frame+i)%8]
                rows.append(clock.run(dt, fixed))
                if rebase:
                    assert len(collision) == len(after) == len(clock.steps)
                    rows[-1].update(shifts=shifts,after=after,collision=collision)
            group = dict(current=start, discrete=start+lead, tolerance=tolerance, continuous=i >= 64, rows=rows)
            if rebase:
                group.update(target=target,limit=limit)
            yield group
        native.call(0xce0ed0, world+0xc530)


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
                    dispatch(native, world, 0x104b11e, 0x104b173)
                    yield dict(before=visits, world=wi, **snapshot())
                visits = []
                dispatch(native, world, 0x104b2e0, 0x104b32c)
                dispatch(native, world, 0x104b3e5, 0x104b40d)
                yield dict(after=visits, world=wi, **snapshot())
        for world in worlds:
            native.call(0xce0ed0, world+0xc530)


class LiveRegistration:
    """One shared world. C6 is clear: no constraint drive or pose insertion."""
    powered = False
    motors = False
    integrate = False
    body_count = 3
    def __init__(self, native, wrappers, get, stack, seed):
        from native_capture import game_units
        from native_tracks import transform
        self.native, self.wrappers, self.get, self.seed = native, wrappers, get, seed
        stack.enter_context(game_units(native))
        self.registry, arena = stack.enter_context(listener(native))
        self.world = arena+0x10000
        self.physics = arena+0x20000
        self.states = [arena+0x30000, arena+0x40000]
        u, base, put = native.u, native.base, native.movement.put
        put(wrappers[0]+0x6010, "Q", 0x100000)
        put(self.world, "QQ", arena+0x800, self.physics)
        put(arena+0x940, "Q", arena+16)
        u.mem_write(arena+16, b"\x48\x8b\x41\x08\xc3")
        put(self.physics+0x10, "Q", self.physics+64)
        for i, w in enumerate(wrappers):
            s = self.states[i]
            put(w+8, "I", 7)
            put(w+0x8680, "Q", w+0xc0)
            put(w+0x8730, "QI", s+0x200, 4)
            put(w+0x8740, "Q", s)
            put(s+0x18, "QI", s+0x100, 4)
            put(s+0x30, "I4xQI", 4, s+0x300, 4)
            put(s+0x100, "4h", -1, 0, 0, 2)
            put(s+0x200, "4i", 1, -1, 0, 2)
            for j in range(4):
                put(s+0x300+48*j, "12f", *transform(.25*(j+1), (.1+i)*j, j%3))
        self.calls = []
        self.tracks = []
        def watch(u, at, size, _):
            ptr = u.reg_read(x.UC_X86_REG_RCX)
            self.calls.append([at-base, wrappers.index(ptr-0x8600)])
            if at != base+0xaca000:
                reg = x.UC_X86_REG_R8 if at == base+0xac8b80 else x.UC_X86_REG_R9
                p = get(u.reg_read(reg))[0]
                count, offset = get(p+0x32, "hh")
                self.tracks.append(dict(world=get(p+get(p+20, "h")[0], "12f"),
                                        locals=[get(p+offset+48*j, "12f") for j in range(count)]))
                if self.powered:
                    self.tracks[-1]["controls"] = self.controls(p)
        for r in (0xaca000, 0xac8590, 0xac6fb0, 0xac8b80):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, watch, begin=base+r, end=base+r))

    def prepare(self, step, links):
        from native_tracks import transform
        self.calls.clear()
        self.tracks.clear()
        get, put = self.get, self.native.movement.put
        time = (.0625, .15625, .21875, .3125)[step % 4]
        put(self.physics+0x64, "f", time)
        inputs = []
        for i, (w, s) in enumerate(zip(self.wrappers, self.states)):
            world, _, _, first, attached = links[i]
            k = step+self.seed+3*i
            put(w+0x238, "Q", self.world if world else 0)
            put(w+0x8710, "QI", w+0x8800, self.body_count)
            put(w+0x861d, "B", k%3 != 0)
            put(w+0x8656, "B", k%5)
            put(w+0x8690, "Q", s+0x500 if k%7 else 0)
            flags = [k%2, k//2%2, 9, 1, 1] if step == 0 or k%4 != 2 else None
            if self.powered:
                put(w+0x8690, "Q", s+0x500)
                put(w+0x8650, "3h", 0, 1, 2)
                flags = [0, 0, 0, 0, 0] if not step else None
            if flags:
                put(w+0x86c7, "5B", *flags)
            bodies = []
            for j in range(self.body_count):
                addr = s+0x1000+0x300*j
                present = first if not j else self.powered or (k+j)%6 != 0
                put(w+0x8800+8*j, "Q", addr if present else 0)
                if not present:
                    bodies.append(None)
                    continue
                put(addr+0x10, "Q", self.physics if attached else 0)
                if not step or not self.integrate:
                    t = transform(.015625*k+j, k*.11, j%3)
                    # The body tail holds gravity at +282 and a contact
                    # listener array at +290. Keep transform scratch off it.
                    put(s+0x1e00, "12f", *t)
                    self.native.call(0xaa8260, s+0x1e00, addr+0x170)
                    put(addr+0x1b0, "20f", *t[:3], .125, j+k*.01, 1, .125, 8, *t[4:8],
                        *transform(0, .125*k, (j+1)%3)[4:8], .25, 0, -.125, 0)
                bodies.append(get(addr+0x170, "36f"))
            row = dict(flags=flags, bodies=bodies, cache=self.powered or bool(k%7), mode=k%5, time=time if k%3 else None)
            if not step:
                row.update(parents=get(s+0x100, "4h"), mapping=get(s+0x200, "4i"),
                           reference=[get(s+0x300+48*j, "12f") for j in range(4)])
            inputs.append(row)
        return inputs

    def finish(self, bones, events, writes):
        get, world = self.get, self.world
        n = get(self.registry+16, "I")[0]
        pending = [self.wrappers.index(w) for w in get(self.registry+24, f"{n}Q")]
        assert get(world+0xc540, "I")[0] == bool(n)
        for w in self.wrappers:
            assert get(w+8, "I")[0] == 7+(self.wrappers.index(w) in pending)
        a, b = len(events), len(writes)
        extra = {}
        dt = .03125
        if self.powered:
            # A cleared older buffer selects AC6FB0; cover its zero-step
            # branch without substituting a fake motor solve.
            if not self.motors and any(get(get(get(self.wrappers[i]+0x228)[0])[0]+0x78, "f")[0] <= 0 for i in pending):
                dt = 0
            extra.update(delta=dt, initialCache=self.caches(),
                         controls=[[self.controls(get(out)[0]) for out in get(w+0x220, "QQ")] for w in self.wrappers])
        self.before(dt, extra)
        if self.motors:
            extra["motors"] = self.snapshot()
        if self.powered:
            extra.update(pre=[get(w+0x86c7, "5B") for w in self.wrappers],
                         modes=[get(w+0x8650, "3hb") for w in self.wrappers])
        dispatch(self.native, world, 0x104b2e0, 0x104b32c)
        dispatch(self.native, world, 0x104b3e5, 0x104b40d)
        assert get(self.registry+16, "I") == get(world+0xc540, "I") == (0,)
        assert all(get(w+8, "I") == (7,) for w in self.wrappers)
        if self.powered:
            extra.update(flags=[get(w+0x86c7, "5B") for w in self.wrappers],
                         fractions=[get(w+0x86b4, "ff") for w in self.wrappers])
        return dict(**extra, pending=pending, calls=self.calls.copy(), tracks=self.tracks.copy(), events=events[a:], writes=writes[b:],
                    cache=self.caches(),
                    locals=[[get(w+0xa00+48*j, "12f") for j in range(bones)] for w in self.wrappers],
                    worlds=[get(w+0x900, "12f") for w in self.wrappers])

    def before(self, dt, extra):
        dispatch(self.native, self.world, 0x104b11e, 0x104b173, dt)

    def caches(self):
        return [[self.get(s+0x500+48*j, "12f") for j in range(4)] for s in self.states]

    def close(self):
        if self.get(self.world+0xc530)[0]:
            self.native.call(0xce0ed0, self.world+0xc530)


class PassiveRegistration(LiveRegistration):
    """Enabled driver, supplied dynamic bodies and no constraints."""
    powered = True

    def controls(self, p):
        get = self.get
        active = get(p+0x38, "f")[0] > 0
        force, mode = get(p+0x78, "f")[0], get(p+0x88, "f")[0]
        assert mode in (0, force)
        if not force:
            return [active, force]
        palette = p+get(p+0x74, "h")[0]
        return [active, force, get(p+get(p+0x84, "h")[0], "3hb") if mode else None,
                [get(palette+32*k, "5f") for k in get(palette+128, "4B")]]

    def __init__(self, native, wrappers, get, stack, seed):
        super().__init__(native, wrappers, get, stack, seed)
        from native_tracks import transform
        put = native.movement.put
        self.specs = []
        for w, s in zip(wrappers, self.states):
            put(w+0x86c6, "B", 1)
            put(w+0x8614, "3hb", 0, 1, 2, 1)
            for j in range(self.body_count):
                put(s+0x1160+0x300*j, "B", 1)
            put(w+0x418, "QI", s+0x2000, 4)
            put(w+0x428, "Q", s+0x2100)
            put(s+0x2000, "4h", -1, 0, 1, 2)
            put(s+0x28, "Q", s+0x2200)
            put(get(w+0x340)[0]+48, "4f", 0, 0, 1, 0)
            specs = {}
            for j, key in enumerate(("reverse", "forward")):
                src, dst = (s, w+0x400) if not j else (w+0x400, s)
                mapper = s+0x2400+j*0x400
                put(w+0x328+j*8, "Q", mapper)
                put(mapper+16, "QQQI", src, dst, mapper+256, 4)
                pairs = []
                for b in range(4):
                    offset = transform(.16*b, .09*b, (j+b)%3)
                    offset[2] += b*b*.25
                    put(mapper+256+64*b, "hh12x12f", b, b, *offset)
                    pairs.append((b,b,get(mapper+272+64*b, "12f")))
                specs[key] = dict(parents=get(get(src+24)[0], "4h"), target=get(get(dst+24)[0], "4h"),
                                  locks=[0]*4, pairs=pairs, missing=[], chains=[], keep=False,
                                  reference=[get(get(dst+56)[0]+48*b, "12f") for b in range(4)])
            self.specs.append(specs)

    def prepare(self, step, links):
        rows = super().prepare(step, links)
        if not step:
            for row, specs in zip(rows, self.specs):
                row.update(specs)
        return rows


class MotorRegistration(PassiveRegistration):
    """Positive full drive with dynamic bodies and two live joints."""
    motors = True
    constrained = False

    def __init__(self, native, wrappers, get, stack, seed, hinges=False):
        super().__init__(native, wrappers, get, stack, seed)
        from native_tracks import transform
        u, base, put = native.u, native.base, native.movement.put
        self.samples = []
        self.hinge = seed%2 if hinges else -1
        for w, s, spec in zip(wrappers, self.states, self.specs):
            mapping = [0, -1, 1, 2] if self.body_count == 3 else list(range(4))
            put(s+0x200, "4i", *mapping)
            # The forward mapper starts at +2800. Three pointers would
            # overwrite its source skeleton at +2810.
            put(w+0x8720, "QI", s+0x2c00, self.body_count-1)
            spec["axes"] = []
            for j in range(self.body_count-1):
                c = s+0x3000+j*0x500
                data = c+0x100
                put(s+0x2c00+8*j, "Q", c)
                put(c+0x10, "QQ", self.physics, data)
                put(c+0x28, "QQ", s+0x1300+j*0x300, s+0x1000+j*0x300)
                hinge = j == self.hinge
                if self.constrained:
                    native.call(0xb64410 if hinge else 0xb64e80, data)
                put(data, "Q", base+(0x19f2d88 if hinge else 0x19f33d8))
                put(data+(0xda if hinge else 0x122), "B", 1)
                put(c+0x60, "Q", c+0x80)
                put(c+0xb0, "Q", c+0x400)
                put(c+0x480, "12f", *transform(.3, .04*(seed+1), j))
                native.call(0xaa8260, c+0x480, data+0x30)
                spec["axes"].append(get(data+0x30, "12f"))
                if hinge:
                    put(c+0x480, "12f", *transform(.5, -.11*seed, 2))
                    native.call(0xaa8260, c+0x480, data+0x70)
                    spec.update(hinge=j, second=get(data+0x70, "12f"))
                for k in range(1 if hinge else 3):
                    motor = c+0x300+64*k
                    put(data+(0xd0 if hinge else 0x100)+8*k, "Q", motor)
                    put(motor+0x10, "B", 1)
                    put(motor+0x18, "6f", -10, 10, .25, 1, 2, .5)

        def watch(u, at, size, _):
            if at == base+0xac7cd9:
                p = u.reg_read(x.UC_X86_REG_RDX)
                self.samples.append(dict(animation=[get(p+48*j, "12f") for j in range(4)]))
            elif at == base+0xac7d45:
                p = u.reg_read(x.UC_X86_REG_R14)
                self.samples[-1]["physics"] = [get(p+48*j, "12f") for j in range(4)]
            elif at == base+0xac90e0:
                self.samples[-1]["gains"] = get(u.reg_read(x.UC_X86_REG_R9), "4f")
            elif at == base+0xac80b2:
                self.samples[-1]["active"] = u.reg_read(x.UC_X86_REG_EAX)
            else:
                raise AssertionError("Unexpected body motion change or keyframe")
        for r in (0xac7cd9, 0xac7d45, 0xac90e0, 0xac80b2, 0xb4d3f0, 0xb9a9c0):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, watch, begin=base+r, end=base+r))

    def prepare(self, step, links):
        self.samples.clear()
        return super().prepare(step, links)

    def snapshot(self):
        get = self.get
        def joint(c, j):
            if j == self.hinge:
                return dict(enabled=get(c+0x1c2, "B")[0], friction=get(c+0x1da, "B")[0],
                            settings=[get(c+0x318, "6f")], angle=get(c+0x1cc, "f")[0])
            return dict(enabled=get(c+0x1c2, "B")[0], friction=get(c+0x222, "B")[0],
                        settings=[get(c+0x318+64*k, "6f") for k in range(3)], target=get(c+0x1d0, "12f"))
        return dict(samples=self.samples.copy(),
                    joints=[[joint(s+0x3000+j*0x500, j) for j in range(self.body_count-1)] for s in self.states])


class RigidRegistration(MotorRegistration):
    """Interleave real rigid and powered writers on four dynamic bodies."""
    body_count = 4

    def controls(self, p):
        from native_ragdoll import decode
        tracks, fractions = decode(self.get, p, 4)
        return dict(active=self.get(p+0x38, "f")[0] > 0, tracks=tracks, fractions=fractions)

    def __init__(self, native, wrappers, get, stack, seed, hinges):
        super().__init__(native, wrappers, get, stack, seed, hinges)
        u, base, put = native.u, native.base, native.movement.put
        for w, s in zip(wrappers, self.states):
            c = s+0x4000
            put(w+0x8698, "Q", c)
            put(w+0x86c5, "B", 1)
            put(c, "QIIQII", c+0x100, 0, 4, c+0x200, 0, 4)
            put(c+0x20, "I4xQQ", 4, w+0x8800, s+0x100)
            put(c+0x48, "Q8xQ", c+0x300, w+0x8700)
            put(s+0x5032, "B", 4)
            for j in range(4):
                b = s+0x1000+j*0x300
                put(b+0x130, "Q", s+0x5000)
                put(b+0x150, "Q", base+0x19eb900)

        def watch(u, at, size, _):
            sample = self.samples[-1]
            if at == base+0xbf1210:
                sample["reset"] = True
            elif at == base+0xac7f90:
                sample["blend"] = True
            else:
                p = u.reg_read(x.UC_X86_REG_R8)
                sample["targets"] = [get(p+48*j, "12f") for j in range(4)]
        for r in (0xbf1210, 0xac7f90, 0xbf0fe0):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, watch, begin=base+r, end=base+r))

    def prepare(self, step, links):
        rows = super().prepare(step, links)
        put = self.native.movement.put
        for row, w, s in zip(rows, self.wrappers, self.states):
            if not step:
                # The first registered pass captures an existing physical pose.
                put(w+0x86c7, "B", 1)
                row["flags"][0] = 1
            row["velocities"] = []
            for j in range(4):
                p = s+0x1230+j*0x300
                if not step or not self.integrate:
                    put(p, "8f", .3*j, .2*step, -1, 0, self.seed*.01, -.4, .11*j, 0)
                row["velocities"].append(self.get(p, "3f4x3f"))
        return rows

    def snapshot(self):
        get = self.get
        return dict(**super().snapshot(), rigid=[
            dict(elapsed=get(w+0x86bc, "f")[0], pending=get(w+0x86c5, "B")[0],
                 history=[get(s+0x4300+64*j, "3f4x4f3f4x3f") for j in range(4)],
                 velocities=[get(s+0x1230+0x300*j, "3f4x3f") for j in range(4)])
            for w, s in zip(self.wrappers, self.states)])


class ReleaseRegistration(RigidRegistration):
    """Keep A0, A8 and the physical cache alive across full-pose graph cuts."""
    joined = False
    queued_moves = False
    def __init__(self, native, wrappers, get, stack, seed, hinges):
        super().__init__(native, wrappers, get, stack, seed, hinges)
        from native_machine import STUB
        u, base, put = native.u, native.base, native.movement.put
        self.refresh = []
        stack.callback(u.mem_write, 0x121090, bytes(u.mem_read(0x121090, 8)))
        put(0x121090, "Q", STUB+8)
        put(self.physics+0xf8, "I", 1)
        for w in wrappers:
            put(w+0x8610, "f", (.03125, .0625, .25, .5)[seed%4])

        def watch(u, at, size, _):
            op, body = get(u.reg_read(x.UC_X86_REG_RDX), "B7xQ")
            if self.joined and op == 13:
                return
            assert op == 23 and u.reg_read(x.UC_X86_REG_RCX) == self.physics
            if self.queued_moves: return
            self.refresh.append(next((i,j) for i,s in enumerate(self.states) for j in range(4)
                                     if body == s+0x1000+0x300*j))
            u.reg_write(x.UC_X86_REG_RIP, STUB+8)
        stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, watch, begin=base+0xb5c280, end=base+0xb5c280))

    def prepare(self, step, links):
        self.refresh.clear()
        caches = [self.get(w+0x8690)[0] for w in self.wrappers]
        rows = super().prepare(step, links)
        for row, w, cache in zip(rows, self.wrappers, caches):
            if not step and self.seed%4 == 0:
                # The short release is already at its deadline on entry.
                # Start with storage so the preceding capture can blend in.
                cache = self.get(w+0x8690)[0]
                self.native.movement.put(cache-8, "I", 4*48)
            self.native.movement.put(w+0x8690, "Q", cache)
            row["cache"] = bool(cache)
        return rows

    def pose(self, p):
        return [self.get(p+48*j, "12f") for j in range(4)] if p else None

    def caches(self):
        return [self.pose(self.get(w+0x8690)[0]) for w in self.wrappers]

    def snapshot(self):
        result = super().snapshot()
        for w, s, row in zip(self.wrappers, self.states, result["rigid"]):
            saved, size = self.get(w+0x86a8, "QI")
            assert not saved or size == 4
            row.update(saved=self.pose(saved), frame=self.get(w+0x8620, "12f") if saved else None,
                       reset=self.get(w+0x86c4, "B")[0], release=self.get(w+0x86c0, "f")[0],
                       bodies=[self.get(s+0x1170+0x300*j, "36f") for j in range(4)])
        return dict(**result, refresh=self.refresh.copy())

    def finish(self, bones, events, writes):
        result = super().finish(bones, events, writes)
        result["snapshot"] = [self.pose(self.get(w+0x86a0)[0]) for w in self.wrappers]
        return result


class TimedRegistration(ReleaseRegistration):
    """Run the actual marker loop around the live graphs. No solver islands:
    velocity writes survive into the next substep without moving the bodies."""
    def __init__(self, native, wrappers, get, stack, seed, hinges):
        super().__init__(native, wrappers, get, stack, seed, hinges)
        self.clock = WorldClock(native, stack, self.world, self.physics, get, self.integrate)
        self.tolerance = (0, .0001, .00390625)[seed%3]
        self.clock.start(seed%2, 0, 0, self.tolerance)
        self.passes = []
        def watch(u, at, size, _):
            self.passes.append(dict(rigid=self.snapshot()["rigid"],
                                    pre=[get(w+0x86c7, "5B") for w in wrappers],
                                    modes=[get(w+0x8650, "3hb") for w in wrappers]))
        for r in (0x104b037, 0x104b16d):
            stack.callback(native.u.hook_del, native.u.hook_add(UC_HOOK_CODE, watch, begin=native.base+r, end=native.base+r))

    def prepare(self, step, links):
        rows = super().prepare(step, links)
        self.step = step
        for row in rows:
            if row["time"] is not None:
                row["time"] = self.get(self.clock.sim+0x24, "f")[0]
        return rows

    def before(self, dt, extra):
        self.passes.clear()
        interval = (.00390625, .03125, .049, .0078125, .012, .0625, .016, .006)[(self.seed+self.step)%8]
        timing = self.clock.run(interval, (.016, 1/60, .015625, .03125)[self.seed%4])
        assert len(timing["before"]) == len(self.passes)
        del extra["delta"]
        extra.update(clock=dict(**timing, tolerance=self.tolerance), passes=self.passes.copy())


class FreeRegistration(TimedRegistration):
    """Keep all eight bodies between frames. The graph still writes motor
    targets, but neither island has solver constraints or contacts."""
    integrate = True
    refit = False
    sweep = False

    def __init__(self, native, wrappers, get, stack, seed, hinges):
        super().__init__(native, wrappers, get, stack, seed, hinges)
        put = native.movement.put
        islands = [s+0x5000 for s in self.states]
        self.solver_islands = islands
        self.clock.free_islands(stack, islands, self.refit, self.sweep)
        put(self.physics+0x20, "4f", .125, -.25, -9.81, 0)
        for island, w in zip(islands, wrappers):
            put(island+0x60, "QI", w+0x8800, 4)
        def capture(i):
            s = self.states[i]
            solved = dict(slot=i,
                bodies=[get(s+0x1170+0x300*j, "36f") for j in range(4)],
                velocities=[get(s+0x1230+0x300*j, "3f4x3f") for j in range(4)])
            if self.refit:
                solved["refit"] = [get(s+0x1050+0x300*j,"3I4B3I3B") for j in range(4)]
            if self.constrained:
                solved["runtime"] = [get(s+0x3400+j*0x500, "16fB3xf" if j == self.hinge else "24f3Bx4f")
                                     for j in range(3)]
                if "patches" in self.specs[i] and self.patches[i]:
                    solved["patches"] = [dict(manifold=get(p+16, "HHf4H4f"),
                        history=[get(p+48+32*(get(p+6, "H")[0]+j), "2f16xf") for j in range(count)])
                        for p, count in self.patches[i]]
            self.passes[-1].setdefault("solved", []).append(solved)
        def watch(u, at, size, _):
            p = u.reg_read(x.UC_X86_REG_RBX)
            if self.joined:
                self.passes[-1].setdefault("solveSizes",[]).append(get(p+0x68,"I")[0])
                if get(p+0x68,"I")[0] == 8:
                    capture(1-islands.index(p))
            capture(islands.index(p))
        at = native.base+(0xb6e63e if self.constrained else 0xb6e5aa)
        stack.callback(native.u.hook_del, native.u.hook_add(UC_HOOK_CODE, watch, begin=at, end=at))

    def prepare(self, step, links):
        rows = super().prepare(step, links)
        if not step:
            get, put = self.get, self.native.movement.put
            for row, s in zip(rows, self.states):
                row.update(gravity=get(self.physics+0x20, "3f"), free=[])
                for j in range(4):
                    m = s+0x1150+0x300*j
                    # Dynamic, deactivation disabled.
                    put(m+17, "B", 255)
                    factors = (.125*j, .25, (1, .75, .5, 1.25)[j], (1, 0, .5, 1)[j])
                    linear, angular = 92+j*8, 80+j*8
                    put(m+0xc4, "3H2B", *(bits(v) >> 16 for v in factors[:3]), linear, angular)
                    put(m+0x132, "H", bits(factors[3]) >> 16)
                    row["free"].append([*factors, *(get(self.native.base+0x19ba8c0+4*b, "f")[0]
                                                    for b in (linear, angular))])
        return rows


class JointRegistration(FreeRegistration):
    """Run B889C0 end to end using the same joint objects as the graph.
    Provide contiguous solver storage at entry; no contacts or refit."""
    constrained = True

    def __init__(self, native, wrappers, get, stack, seed, hinges):
        super().__init__(native, wrappers, get, stack, seed, hinges)
        put = native.movement.put
        info = self.physics+0x2c0
        steps, micro = (2, 3, 4, 6)[seed%4], 1+seed//4%2
        put(info, "3f", .01, .6, .9)
        put(info+0x30, "8f", *([1.]*8))
        put(info+0x50, "2f", 1, .6)
        put(info+0x64, "4f", 1, .5, .875, .001)
        put(info+0x114, "IIff", steps, micro, 1/micro, 1/steps)
        for s, spec in zip(self.states, self.specs):
            put(s+0x5014, "I4xI", 0x900, 128)
            spec.update(inertia=[], constraints=[], solver=dict(steps=steps, micro=micro,
                gains=get(info, "3f"), damping=get(info+0x64, "4f"), export=get(info+0x50, "2f")))
            for j in range(4):
                m = s+0x1150+0x300*j
                put(m+16, "B", 3)
                put(m+0xd0, "4f", 1+j, 1.25, 2, .5+.25*j)
                spec["inertia"].append(get(m+0xd0, "4f"))
            for j in range(3):
                c = s+0x3000+j*0x500
                data = c+0x100
                a = s+0x1300+j*0x300
                b = s+0x1000+get(s+0x102+2*j, "h")[0]*0x300
                hinge = j == self.hinge
                priority = (seed+j*3)%7
                put(c+0x30, "Q", b)
                put(a+0x100, "QH", c+0x80, 1)
                put(c+0x80, "4QHBB12xQ", c, a, b, data+32, 0xe8 if hinge else 0x158, 0, priority, c+0x400)
                put(data+0x60, "4f", -.0125*j, 0, .03, 0)
                put(data+0xa0, "4f", .01, .04*j, -.03, 0)
                torque = data+(0xe0 if hinge else 0x128)
                put(torque, "f", (0, .1, 1, 5)[(seed+j)%4])
                code = get(data+(0xfc if hinge else 0x16c), "B")[0]
                spec["constraints"].append(dict(priority=priority, torque=get(torque, "f")[0],
                    pivots=[get(data+i, "3f") for i in (0x60, 0xa0)],
                    factor=get(native.base+0x19ba8c0+4*code, "f")[0],
                    limits=[get(data+i, "3f") for i in ((0xe8,) if hinge else (0x134, 0x148, 0x15c))]))

        def storage(u, at, size, _):
            island = u.reg_read(x.UC_X86_REG_R9)
            i = self.solver_islands.index(island)
            if self.joined:
                put(u.reg_read(x.UC_X86_REG_RSP)+0x28, "QI", self.states[i]+0xb000, 0x5000)
            elif getattr(self,"capsules",False):
                put(u.reg_read(x.UC_X86_REG_RSP)+0x28, "QI", island+0x7000, 0x3000)
            else:
                put(u.reg_read(x.UC_X86_REG_RSP)+0x28, "QI", island+0x1000, 0x2000)
        at = native.base+0xb889c0
        stack.callback(native.u.hook_del, native.u.hook_add(UC_HOOK_CODE, storage, begin=at, end=at))


class SleepingRegistration(JointRegistration):
    """Keep the live graph drives. Enable type-3 deactivation on two
    articulated islands and supply independent requests between frames."""
    def __init__(self,native,wrappers,get,stack,seed,hinges):
        super().__init__(native,wrappers,get,stack,seed,hinges)
        put,w,u,base = native.movement.put,self.physics,native.u,native.base
        stack.callback(u.mem_write,base+0x325a808,bytes(u.mem_read(base+0x325a808,8)))
        put(base+0x325a808,"Q",w+0x6800)
        put(w+0x4c,"IQIIQII",2,w+0x740,0,2,w+0x780,0,2)
        put(w+0x155,"B",1)
        put(w+0x3e5,"3B",0,0,0)
        put(w+0x334,"ffHH",10000,10000,0x4180,0x4180)
        requests,offers = [],[]
        for i,p in enumerate(self.solver_islands):
            put(p+40,"IHH2xB",3,i,65535,5)
            for j in range(4):
                b = self.states[i]+0x1000+0x300*j
                put(b+8,"HH",0x300,2)
                if not self.sweep:
                    put(b+0x13c,"I",10+(seed+i)%2)
        def watch(u,at,size,_):
            if not self.clock.running:
                return
            if at == base+0xb4aff0:
                body = u.reg_read(x.UC_X86_REG_RCX)
                i,j = next((i,j) for i,s in enumerate(self.states) for j in range(4) if body == s+0x1000+j*0x300)
                offers.append([i,j,get(u.reg_read(x.UC_X86_REG_RSP))[0]-base])
                return
            if at in (base+0xb61ea0,base+0xb61e10):
                p = u.reg_read(x.UC_X86_REG_RDX)
                assert at == base+0xb61ea0 and get(u.reg_read(x.UC_X86_REG_RSP))[0] == base+0xb4b040
                i,j,_ = offers[-1]
                assert get(self.states[i]+0x1130+0x300*j)[0] == p
                requests.append(offers[-1])
                return
            row = self.passes[-1]
            if at in (base+0x104b037,base+0x104b16d):
                row["requests"] = requests.copy()
                row["offers"] = offers.copy()
                requests.clear()
                offers.clear()
            elif at == base+0xb6e286:
                peak,total,largest = get(u.reg_read(x.UC_X86_REG_RSP)+64,"IIQ")
                row.update(active=self.island_ids(64),inactive=self.island_ids(80),solved=[],
                           budget=[peak,total,self.solver_islands.index(largest) if largest else -1])
            elif at == base+0xb6e63e:
                row["solved"][-1]["minimum"] = u.reg_read(x.UC_X86_REG_EAX)
            else:
                island = u.reg_read(x.UC_X86_REG_RDX)
                key = "collisionWake" if "drained" in row else "activity"
                row.setdefault(key,[]).append([at-base,self.solver_islands.index(island)])
        for r in (0xb6e286,0xb6e63e,0xb6bc60,0xb6b930,0xb61ea0,0xb61e10,0xb4aff0,0x104b037,0x104b16d):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))

    def island_ids(self,offset):
        arr,n = self.get(self.physics+offset,"QI")
        return [self.solver_islands.index(p) if p else -1 for p in self.get(arr,f"{n}Q")]

    def prepare(self,step,links):
        from native_rigid import motion_state
        rows = super().prepare(step,links)
        get,put = self.get,self.native.movement.put
        # LiveRegistration's simple time stub aliases the dirty array.
        put(self.physics+0x60,"Q",self.physics+0x780)
        if not step:
            for i,(s,row) in enumerate(zip(self.states,rows)):
                row["sleep"] = []
                for j in range(4):
                    m = s+0x1150+0x300*j
                    if self.joined and self.sleep_before_merge:
                        # The second rig approaches the inactivity threshold
                        # after two or three real solves. Keep the first moving.
                        phase = 1 if self.seed in (1,3,9) else 2
                        put(m+17,"BHH",phase if i else 255,5 if i else 0,0)
                        put(m+0x10c,"f",1e6 if i else 0)
                    else:
                        put(m+17,"BHH",(self.seed+2*i+3*j)%16,(self.seed+2*i)%6,0)
                    if not self.refit:
                        put(m+0xc0,"f",.25+.25*j)
                    put(m+0xcc,"B",0)
                    row["sleep"].append(dict(initial=motion_state(get,m),radius=get(m+0xc0,"f")[0],
                                             uid=get(m-0x14,"I")[0]))
        return rows

    def before(self,dt,extra):
        from native_rigid import motion_state
        wake = []
        for i,p in enumerate(self.solver_islands):
            if not self.joined and ((self.step+self.seed+3*i)%17 == 0 or self.step in (19,36)):
                wake.append(i)
                self.native.call(0xb61ea0,self.physics,p)
        super().before(dt,extra)
        extra["sleep"] = dict(wake=wake,dirty=self.island_ids(96),selection=self.get(self.physics+0x3e5,"3B"),
            flags=[self.get(self.get(s+0x1130)[0]+50,"B")[0] for s in self.states],
            states=[[motion_state(self.get,s+0x1150+0x300*j) for j in range(4)] for s in self.states])


class ChangingRegistration(JointRegistration):
    """Run real contact-manager virtuals before each world marker.
    Keep the manager and its atom across graph drives and solver calls."""
    discover = False
    internal_contacts = False
    capsules = False
    moving = 1
    targets = (1,2,3,4,5,4,3,4,3,2,1,0)

    def __init__(self, native, wrappers, get, stack, seed, hinges):
        super().__init__(native, wrappers, get, stack, seed, hinges)
        u, put, world = native.u, native.movement.put, self.physics
        put(world+0x2280, "Q", world+0x3000)
        put(world+0x3070, "f", 1)
        put(world+0x318, "ff", .95, .4)
        dispatcher = world+0x4000
        put(world+0xd8, "Q", dispatcher)
        self.patches = [[], []]
        self.ids = [[], []]
        for i,(s,spec) in enumerate(zip(self.states,self.specs)):
            body, fixed, mgr = s+0x1000, s+0x8000, s+0x8400
            owner, entry = s+0x8600, s+0x8700
            for ptr in (body, fixed):
                put(ptr+0x40, "b", -32)
                put(ptr+0xd2, "Hff", bits(.125 if seed%2 else 0)>>16, .6, .125 if (seed+i)%3 else 0)
            priority = 1 if self.discover else (seed+4*i)%7
            if self.discover:
                delay = [(seed+i)%4, (seed+2*i+1)%5]
                for ptr, frames in zip((body,fixed),delay):
                    put(ptr+0xfe,"H",frames)
                spec["processDelay"] = delay
            spec["solver"]["friction"] = get(world+0x318, "ff")
            spec["patches"] = [dict(priority=priority, material=get(body+0xd2,"Hff"))]
            if self.discover:
                # B82800 inserts the master entry and slave pointer itself.
                # Reserve storage only; begin with three skeletal joints.
                put(s+0x5000,"Q",native.base+0x19f5e38)
                put(s+0x5028,"I",3)
                capacity = self.moving-1 if self.internal_contacts else self.obstacles
                put(body+0x100,"QHH",entry,0,capacity)
                put(fixed+0x110,"Qii",s+0x8800,0,self.moving)
                put(fixed+0x10,"Q",world)
                for j in range(1,self.moving):
                    child = body+0x300*j
                    c = s+0x3000+0x500*(j-1)
                    master = s+0x8800+0x100*j
                    u.mem_write(master,bytes(u.mem_read(c+0x80,64)))
                    put(c+0x60,"Q",master)
                    joint_id = 0xffffffff if (seed+j)%2 else 1
                    parent = get(c+0x30)[0]
                    parent_id = 19+(seed+i)%5
                    put(c+0x68,"I",joint_id)
                    put(parent+0x13c,"I",parent_id)
                    spec["constraints"][j-1].update(uid=joint_id,parentId=parent_id)
                    put(child+0x100,"QHH",master,1,capacity+1)
                    put(child+0xd2,"Hff",*get(body+0xd2,"Hff"))
                    put(child+0xfe,"H",delay[0])
                continue
            put(owner, "Q", owner+0x40)
            put(owner+0x58, "3Q", owner+0x80, owner+0x90, owner+0xa0)
            put(s+0x8908, "Q", owner)
            put(dispatcher+0x278c, "H", priority)
            native.call(0xb7d190, mgr, world, body, fixed)
            assert get(mgr+0xb0, "B") == (priority,)
            put(entry, "3Q", mgr+0x78, body, fixed)
            put(entry+0x23, "B", priority)

            def service(u, at, size, _, mgr=mgr, entry=entry, owner=owner, body=body):
                assert u.reg_read(x.UC_X86_REG_RDX) == mgr+0x78
                if at == owner+0x80:
                    put(mgr+0xd8, "Q", entry)
                    p = get(mgr+0x68)[0]
                    put(entry+0x18, "QH", p, get(p+2,"H")[0])
                    put(body+0x100, "QH", entry, 1)
                elif at == owner+0x90:
                    put(body+0x108, "H", 0)
                    put(mgr+0xd8, "Q", 0)
                    put(entry+0x22, "B", 0)
                else:
                    put(entry+0x22, "B", 1)
            for at in (owner+0x80, owner+0x90, owner+0xa0):
                u.mem_write(at, b"\xc3")
                stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, service, begin=at, end=at))

    def before(self, dt, extra):
        if self.discover:
            return super().before(dt,extra)
        native, get, put = self.native, self.get, self.native.movement.put
        extra["changes"] = []
        for i,s in enumerate(self.states):
            body, fixed, mgr = s+0x1000, s+0x8000, s+0x8400
            owner, config, point = s+0x8600, s+0x8800, s+0x8a00
            ids = self.ids[i]
            k = self.step+3*i+self.seed
            target = self.targets[k%len(self.targets)]
            ops = []
            while len(ids) > target:
                ident = ids.pop(k%len(ids))
                native.call(0xb7d730, mgr, ident, owner)
                ops.append(dict(remove=ident))
            while len(ids) < target:
                x0,y,z = get(body+0x1a0,"3f")
                put(point, "8f", x0+.03125*(len(ids)-2), y+.015625*(k%3), z-.125, 0,
                    0,0,1,z-.125-(0,.125,-.25)[k%3])
                put(native.stack+40, "3Q", s+0x8900, 0, point)
                put(config+0x89, "B", k%2)
                native.call(0xb7d3b0, mgr, body+32, fixed+32, config)
                ident = native.u.reg_read(x.UC_X86_REG_EAX) & 0xffff
                assert ident not in ids and ident < max(self.targets)
                ids.append(ident)
                ops.append(dict(add=get(point,"8f"), fast=k%2, result=ident))
            p = get(mgr+0x68)[0]
            assert get(p+4,"H")[0] == len(ids)
            self.patches[i] = [(p,len(ids))]
            extra["changes"].append(dict(ops=ops, before=self.properties(i)))
        super().before(dt, extra)
        for i,row in enumerate(extra["changes"]):
            row["after"] = self.properties(i)

    def properties(self, i):
        s = self.states[i]
        p, count = self.patches[i][0]
        first = p+48+32*self.get(p+6,"H")[0]
        return dict(request=self.get(s+0x8722,"B")[0], ids=self.ids[i].copy(),
            points=[self.get(first+32*j,"2f11xB4xf") for j in range(count)])


class GrowingRegistration(ChangingRegistration):
    """Keep the original root patch and grow its ID array twice."""
    targets = (1,4,8,9,13,16,19,17,14,9,7,5,2,0)

    def __init__(self, native, wrappers, get, stack, seed, hinges):
        super().__init__(native, wrappers, get, stack, seed, hinges)
        for s in self.states:
            native.movement.put(s+0x5014,"I",0x1300)

    def properties(self, i):
        row = super().properties(i)
        p = self.patches[i][0][0]
        row.update(idCapacity=self.get(self.states[i]+0x844c,"I")[0] & 0x3fffffff,
                   atomCapacity=self.get(p+6,"H")[0])
        return row


class RefitRegistration(ChangingRegistration):
    """Keep B8928B enabled on three primitive shapes, no child AABBs."""
    refit = True

    def __init__(self, native, wrappers, get, stack, seed, hinges):
        super().__init__(native, wrappers, get, stack, seed, hinges)
        put = native.movement.put
        query = self.physics+0x2200
        put(query+0x10, "f", (0,.01,.0625)[seed%3])
        extent = (1,8,128,4096)[seed%4]
        for j in range(3):
            put(query+0x30+16*j,"4f",*[extent*(1+.25*k)+(j/32768 if j else 0)
                if j < 2 else 1073676288/(extent*(1+.25*k)) for k in range(3)],0)
        for i,(s,spec) in enumerate(zip(self.states,self.specs)):
            shapes = []
            spec["refit"] = dict(tolerance=get(query+16,"f")[0],
                grid=[get(query+48+16*j,"3f") for j in range(3)], shapes=shapes)
            for j in range(4):
                k = seed+3*i+j
                body, shape = s+0x1000+0x300*j, s+0x9000+0x100*j
                kind, vt = ((1,0x19e7178),(4,0x19e6e00),(5,0x19e7248))[k%3]
                if self.discover and j < self.moving:
                    kind, vt = (5,0x19e7248) if self.capsules else (1,0x19e7178)
                put(body+0x20, "Q", shape)
                put(body+0x210, "f", (.0625,.25,.625,1.5)[k%4])
                put(shape, "Q", native.base+vt)
                put(shape+0x18,"I",kind)
                put(shape+0x20,"f", .1875 if self.discover and j < self.moving else .03125*(1+k%4))
                put(shape+0x30,"3f4x3f", .125,.1875,.25, -.1875,.25,-.3125)
                shapes.append([kind,get(body+0x210,"f")[0],get(shape+0x20,"f")[0],
                               *get(shape+0x30,"3f4x3f")])


class SweepRegistration(RefitRegistration):
    """Discrete B6DE30: real batched broadphase update, observe both
    dispatcher calls without creating agents. Both agent tracks empty."""
    sweep = True
    linked = False
    continuous_sweep = False
    placing = None

    def __init__(self, native, wrappers, get, stack, seed, hinges):
        from native_sweep import sweep
        super().__init__(native, wrappers, get, stack, seed, hinges)
        self.clock.start(self.continuous_sweep, 0, 0, self.tolerance)
        put, u, base, world = native.movement.put, native.u, native.base, self.physics
        grid = self.specs[0]["refit"]["grid"]
        bounds = [-x for x in grid[0]] + list(grid[0])
        a = stack.enter_context(sweep(native, bounds, grid, live=True))
        put(world+0x88, "Q", a)
        put(world+0x41c, "I", 64)
        put(world+0x2a40, "Q", world+0x2810)
        handles = [s+0x1044+0x300*j for s in self.states for j in range(4)]
        if self.discover:
            handles.extend(self.obstacle(s,h)+0x44 for h in range(self.obstacles) for s in self.states)
        p, plus = a+0x200, a+0x3000
        initial = []
        for j,h in enumerate(handles):
            put(plus, "Qii", plus+16, 0, 64)
            put(p,"8f",j*.125,0,-.25,0,j*.125+.125,.25,.25,0)
            if self.discover:
                if self.internal_contacts:
                    # The initial broadphase insertion pairs are not dispatched.
                    # Give every body a distinct start interval even in the unit grid.
                    x0 = -.875+j*.21875
                    put(p,"8f",x0,-.9,-.9,0,x0+.0625,-.8,-.8,0)
                elif j < 8:
                    put(p,"8f",-.9,-.9,-.9,0,-.8,-.8,-.8,0)
                else:
                    self.place_obstacle(j,p)
            initial.append(get(p,"3f4x3f"))
            native.call(0xc08250, a, h, p, plus)
        self.specs[0]["sweep"] = dict(bounds=bounds,grid=grid,initial=initial)
        if self.continuous_sweep:
            self.specs[0]["sweep"]["expanded"] = True
        if self.linked:
            self.dispatcher(stack,handles)
        def watch(u, at, size, _):
            if at == base+0xc0b130:
                ptr = u.reg_read(x.UC_X86_REG_RDX)
                count = u.reg_read(x.UC_X86_REG_R9D)
                if self.placing is not None:
                    assert count==1 and get(ptr)[0]==handles[self.placing["body"]]
                    self.placing["bounds"] = get(u.reg_read(x.UC_X86_REG_R8),"3I4B3I3B")
                    return
                assert count == 4 or self.joined and count == 8
                batch = [handles.index(h) for h in get(ptr, f"{count}Q")]
                item = dict(batch=batch,added=[],removed=[])
                if self.continuous_sweep:
                    keys = u.reg_read(x.UC_X86_REG_R8)
                    item["expanded"] = [get(keys+32*k,"3I4x3I") for k in range(count)]
                self.passes[-1].setdefault("sweep", []).append(item)
                return
            if self.placing is not None:
                ptr = u.reg_read(x.UC_X86_REG_RDX)
                count = u.reg_read(x.UC_X86_REG_R8D)
                self.placing["removed" if at==base+0xc042b0 else "added"] = [
                    [handles.index(h) for h in get(ptr+16*k,"2Q")] for k in range(count)]
                return
            visit = self.passes[-1]
            row = visit["refresh"][-1] if getattr(self,"refreshing",False) else visit["sweep"][-1]
            if at == base+endpoints:
                nodes = get(a+0xb0)[0]
                axes = [get(a+0xc0+16*i)[0] for i in range(3)]
                row["keys"] = []
                for j in row["batch"]:
                    slot = get(handles[j],"I")[0]
                    y,z,Y,Z,x0,X = get(nodes+slot*24,"6H")
                    row["keys"].append([get(axis+4*pos,"H")[0] for axis,pos in zip(axes*2,(x0,y,z,X,Y,Z))])
                return
            ptr = u.reg_read(x.UC_X86_REG_RDX)
            count = u.reg_read(x.UC_X86_REG_R8D)
            assert count <= 64
            row["removed" if at == base+0xc042b0 else "added"] = [
                [handles.index(h) for h in get(ptr+16*k,"2Q")] for k in range(count)]
            if not self.linked:
                u.reg_write(x.UC_X86_REG_RIP, world+0x2800)
        endpoints = 0x10d4aca if self.continuous_sweep else 0xb6d6c3
        for r in (0xc0b130,endpoints,0xc042b0,0xc04200):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))


class LinkedRegistration(SweepRegistration):
    """Run the entity listener, both link lists and primitive agent
    lifetimes. Supply a manager token and defer merges and narrowphase."""
    linked = True

    def dispatcher(self, stack, handles):
        from native_linear import dispatcher
        native, get, world = self.native, self.get, self.physics
        u, base, put = native.u, native.base, native.movement.put
        table = dispatcher(native,stack)
        group, listeners, instance, factory = (world+j for j in (0x7000,0x7400,0x7600,0x7700))
        put(world+0xa0,"Q",listeners)
        put(world+0xd0,"QQ",group,table)
        put(world+0x2200,"Q",table)
        put(listeners+8*9,"Q",instance)
        put(instance,"QQ",base+0x19f5e18,world)
        put(table+0x18,"Q",factory)
        if self.discover:
            put(factory,"Q8xQ",base+0x19f6140,world)
        else:
            put(factory,"Q",factory+0x20)
            put(factory+0x38,"Q",factory+0x80)
            put(factory+0x68,"Q",world+0x2800)
            u.mem_write(factory+0x80,b"\x48\xb8"+struct.pack("<Q",factory)+b"\xc3")
        native.call(0x107cbd0,group,limit=120000)
        put(group+0x10,"Q",base+0x1a82618)
        continuous = self.seed % 3 != 0
        if self.discover:
            for layer in (4,5):
                native.call(0x107cb70,group,layer,1<<(layer if self.internal_contacts else layer+2))
            spec = self.specs[0]["sweep"]
            spec["fast"] = self.seed % 2 == 1
            put(world+0x2289,"B",spec["fast"])
        put(table+0x3500,"8f4H4B",.02,.1,9.81,30,3,4,5,6,1,3,4,5,continuous,0,0,0)
        native.call(0xb35320,table,table+0x3500)
        spec = self.specs[0]["sweep"]
        spec.update(continuous=continuous,filters=[],qualities=[],
                    matrix=get(table+0x26e0,"100B"))
        if getattr(self,"gsk",False):
            spec["gsk"] = get(table+0x2794,"3f")
        bodies = [h-36 for h in handles]
        tracks = [s+0x5098 for s in self.states]
        self.agent_tracks = tracks
        for track in tracks:
            put(track,"HB5xQii",960,2,track+0x100,0,8)
        for j,h in enumerate(handles):
            k = j+3*self.seed
            quality = (j*3+self.seed)%10
            word = (1+j//4)<<16 | (8,32,1,4,5,0x4001,44,3,8,2)[k%10] | ((j+1)<<8)
            if self.discover:
                quality = 2 if j < 8 else 0
                word = 0x20006+j%2 if j>=8 else 0x10004+j//4 if j%4 < self.moving else 0x14001
                if self.internal_contacts:
                    word = ((1+j)<<16) | (4+j//4)
            spec["filters"].append(word)
            spec["qualities"].append(quality)
            put(h+4,"BbBxI",1,-36,quality,word)
            put(h-4,"b",-32)
            put(h-20,"Q",h-0x44+0x170)
            put(h+0x4c,"Qii",world+0x8000+256*j,0,8)

        def watch(u,at,size,_):
            row = self.placing if self.placing is not None else self.passes[-1]
            reg = u.reg_read
            if at == base+0xb5eea0:
                key = "drained" if self.joined and not get(world+0xf8,"I")[0] else "merges"
                row.setdefault(key,[]).append([handles.index(reg(r)+0x44) for r in
                    (x.UC_X86_REG_RDX,x.UC_X86_REG_R8)])
                if self.joined:
                    return
            elif at == base+finished:
                i = tracks.index(reg(x.UC_X86_REG_RBP)+0x98)
                if self.obstacles != 1:
                    self.cluster(i,row)
                    return
                s = self.states[i]
                record = None
                self.patches[i] = []
                if get(tracks[i]+16,"I")[0]:
                    assert get(tracks[i],"H")[0] == 160
                    agent = get(get(tracks[i]+8)[0])[0]
                    mgr = get(agent+8)[0]
                    atom = get(mgr+0x68)[0]
                    n = get(atom+4,"H")[0]
                    assert n <= 1 and get(s+0x1108,"H")[0] == n
                    if n:
                        assert get(mgr+0xd8)[0] == s+0x8700 and get(mgr+0x88)[0] == s+0x5000
                        assert get(s+0x8700,"4Q") == (mgr+0x78,s+0x1000,s+0x8000,atom)
                        assert get(s+0x8723,"B")[0] == 1 and get(s+0x8800)[0] == mgr+0x78
                    self.patches[i] = [(atom,n)]
                    self.ids[i] = [0] if n else []
                    record = dict(point=get(atom+48,"3f4x4f") if n else None,
                                  delay=get(mgr+0x22,"H")[0],properties=self.properties(i),
                                  id=get(get(agent+48)[0]+24,"H")[0])
                else:
                    assert not get(s+0x1108,"H")[0]
                count = get(s+0x1108,"H")[0]
                assert get(s+0x8118,"I")[0] == count and get(s+0x5028,"I")[0] == 3+count
                rolling = int(self.specs[i]["patches"][0]["material"][0] != 0)
                sizes = (192+96*rolling, 3+2*rolling, 4+3*rolling)
                if count:
                    assert get(s+0x8724,"3H") == sizes
                assert get(s+0x5014,"3I") == tuple(b+count*d for b,d in zip((0x900,0,128),sizes))
                row.setdefault("discovery",[]).append(record)
                return
            elif at == base+visit:
                track = reg(x.UC_X86_REG_RDX)+(0x98 if self.continuous_sweep else 0)
                if track in tracks:
                    used, ptr, count = get(track,"H6xQI")
                    agents = []
                    for j in range(count):
                        sector = get(ptr+8*j)[0]
                        for k in range(0,used if j==count-1 else 960,160):
                            p = sector+k
                            first,second = get(p+24,"QQ")
                            indices = get(p+4,"HH")
                            for body,slot,other in ((first,indices[0],second),(second,indices[1],first)):
                                links,n = get(body+0x70,"QI")
                                assert slot<n and get(links+16*slot,"QQ") == (p,other)
                            agents.append([bodies.index(first),bodies.index(second),*indices,*get(p,"BB14xB")])
                    row.setdefault("agents",[]).append(agents)
                if self.discover or self.continuous_sweep:
                    return
            elif at == base+0xc05d80:
                p = reg(x.UC_X86_REG_RCX)
                a,b = get(p+24,"QQ")
                row.setdefault("queries",[]).append([bodies.index(a),bodies.index(b)])
                if self.discover:
                    return
            elif at == base+0xb7b480 or at == base+0xb7b4f0:
                pair = get(reg(x.UC_X86_REG_RDX),"QQ")
                row.setdefault("listeners",[]).append([int(at == base+0xb7b480),*[handles.index(h) for h in pair]])
                return
            elif at == base+0xc0589e or at == base+0xc0594a:
                entry = reg(x.UC_X86_REG_RBX)
                op, slot, quality = get(entry,"BB14xB")
                if slot == 1:
                    agent = get(entry+48)[0]
                    assert get(agent+16)[0] == get(entry+8)[0]
                    kind = {0x1a1a2e8:29,0x1a1a370:31,0x1a1a708:35,0x1a1a570:36}[get(agent)[0]-base]
                    state = [kind,*get(agent+24,"3H" if kind==36 else "H")]
                elif slot == 10:
                    state = get(entry+64,"4H4BI")
                else:
                    assert slot == 12
                    state = [*get(entry+50,"H2x"*8),*get(entry+80,"3B")]
                row.setdefault("lifetimes",[]).append([int(at==base+0xc0589e),
                    *[bodies.index(p) for p in get(entry+24,"QQ")],op,slot,quality,*state])
                return
            u.reg_write(x.UC_X86_REG_RIP,world+0x2800)
        visit,finished = (0x10d5280,0x10d57fe) if self.continuous_sweep else (0xc066e0,0xb6e021)
        for r in (0xb5eea0,visit,0xb7b480,0xb7b4f0,0xc0589e,0xc0594a):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        if self.continuous_sweep:
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+0xc05d80,end=base+0xc05d80))
        if self.discover:
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+finished,end=base+finished))


class SphereRegistration(LinkedRegistration):
    """Unscripted sphere support, from the broadphase to the next solve."""
    discover = True
    obstacles = 1

    @staticmethod
    def obstacle(s,h):
        return s+0x8000 if h == 0 else s+0xa000+0x500*h

    def place_obstacle(self,j,p):
        native, get, seed = self.native, self.get, self.seed
        base, put = native.base, native.movement.put
        h, i = divmod(j-8,2)
        s = self.states[i]
        fixed = self.obstacle(s,h)
        shape = fixed+0x300
        if h:
            put(fixed+0x10,"Q",self.physics)
            put(fixed+0x110,"Qii",fixed+0x400,0,self.moving)
            put(fixed+0xd2,"Hff",*get(s+0x80d2,"Hff"))
            put(fixed+0xfe,"H",get(s+0x80fe,"H")[0])
        put(fixed+0x20,"Q",shape)
        put(fixed+0x130,"Q",s+0x9800)
        put(s+0x982c,"H",0xffff)
        put(fixed+0x160,"B",5)
        offset = ((0,0,0),(.25,-.1875,.125),(-.125,.25,-.125))[h]
        center = (.3125+offset[0],.125+.125*(seed%4)+offset[1],(-.25,0,.1875)[seed%3]+offset[2])
        put(fixed+0x170,"16f",.8,.6,0,0,-.6,.8,0,0,0,0,1,0,*center,0)
        kind,vt,radius = ((1,0x19e7178,.375),(4,0x19e6e00,.0625),
                          (5,0x19e7248,.25))[(seed//2+j-8)%3]
        if getattr(self,"gsk",False):
            kind,vt,radius = 4,0x19e6e00,.0625
        elif self.capsules:
            kind,vt,radius = 5,0x19e7248,.25
        put(shape,"Q16xI4xf",base+vt,kind,radius)
        put(shape+0x30,"3f4x3f",.3125,.25,.1875,-.3125,-.25,-.1875)
        if kind == 5 and self.capsules and h:
            sign = 1 if h == 1 else -1
            put(shape+0x30,"3f4x3f",.125*sign,0,.3125*sign,-.125*sign,0,-.3125*sign)
        native.call(get(base+vt+56)[0]-base,shape,fixed+0x170,r9=p,xmm2=get(self.physics+0x2210,"f")[0]*.5)
        target = dict(frame=get(fixed+0x170,"16f"),shape=[kind,0,radius,*get(shape+0x30,"3f4x3f")])
        if self.obstacles == 1:
            self.specs[i]["obstacle"] = target
        else:
            target["uid"] = 20+((seed+2*h)%3 if seed%3 else 0)
            put(fixed+0x13c,"I",target["uid"])
            self.specs[i].setdefault("obstacles",[]).append(target)


class ClusterRegistration(SphereRegistration):
    """Multiple live obstacles on one root. Track order and constraint
    order are independent. Compare the latter both here and at solve."""
    obstacles = 3

    def cluster(self,i,row):
        get, s = self.get, self.states[i]
        island = self.solver_islands[i]
        track = island+0x98
        bodies = [s+0x1000+0x300*j for j in range(4)]
        if self.joined and get(island+0x68,"I")[0] == 8:
            self.patches[1-i] = []
            bodies.extend(self.states[1-i]+0x1000+0x300*j for j in range(4))
            assert tuple(bodies) == get(get(island+96)[0],"8Q")
        global_ids = [(4*i+j)%8 for j in range(len(bodies))]
        partners = bodies if self.internal_contacts else [self.obstacle(s,h) for h in range(self.obstacles)]
        order, reverse, attached = [], [], {}
        self.patches[i] = []
        for j,body in enumerate(bodies):
            entries,count = get(body+0x100,"QH")
            for k in range(count):
                entry = entries+64*k
                constraint, owner, other, atom = get(entry,"4Q")
                assert owner == body and get(constraint+0x60)[0] == entry
                if j%4 and constraint == self.states[global_ids[j]//4]+0x3000+0x500*(j%4-1):
                    assert get(entry+0x30)[0] == constraint+0x400
                    order.append([j,-1])
                    continue
                assert get(constraint+0x10)[0] == island and get(constraint+0x68,"I")[0] == 0xffffffff
                h = partners.index(other)
                index = get(entry+0x3a,"H")[0]
                assert get(get(other+0x110)[0]+8*index)[0] == constraint
                n = get(atom+4,"H")[0]
                assert 1 <= n <= (4 if getattr(self,"gsk",False) else 3 if self.capsules else 1)
                attached[j,h] = entry
                order.append([j,h])
                self.patches[i].append((atom,n))
        assert get(island+0x28,"I")[0] == len(order) == len(attached)+3*(len(bodies)//4)
        for h,other in enumerate(partners):
            ptr,count = get(other+0x110,"QI")
            joints = self.specs[i].get("jointSlaves",[[]]*len(partners))[h]
            for k,child in enumerate(joints):
                c = get(ptr+8*k)[0]
                assert c == s+0x3000+0x500*(child-1) and get(get(c+0x60)[0]+0x3a,"H")[0] == k
            contacts = [bodies.index(get(get(ptr+8*k)[0]+0x28)[0]) for k in range(len(joints),count)]
            assert sorted(contacts) == [j for j in range(len(bodies)) if (j,h) in attached]
            reverse.append([*[-j for j in joints],*contacts])
        contacts = []
        # Track traversal follows active slots, not the original rig index.
        for k,e in enumerate(row["agents"][-1]):
            agent = get(get(track+8)[0]+8*(k//6))[0]+160*(k%6)
            mgr = get(agent+8)[0]
            atom = get(mgr+0x68)[0]
            n = get(atom+4,"H")[0]
            j = bodies.index(get(mgr+0xa0)[0])
            h = partners.index(get(mgr+0xa8)[0])
            assert e[0] == global_ids[j] and e[1] == (global_ids[h] if self.internal_contacts else 8+2*h+i)
            assert bool(n) == ((j,h) in attached)
            entry = get(mgr+0xd8)[0]
            assert entry == attached.get((j,h),0)
            if e[5]==10 or get(get(agent+48)[0])[0] == self.native.base+0x1a1a570:
                ids = [get(agent+82+8*t,"H")[0] for t in range(n)] if e[5]==10 else get(get(agent+48)[0]+24,"3H")
                table,length = get(mgr+0x40,"QI")
                slots = get(table,f"{length}B")
                active = [slots.index(t) for t in range(n)]
                assert sorted(active) == sorted(v for v in ids if v != 65535)
                props = atom+48+32*get(atom+6,"H")[0]
                contacts.append(dict(features=ids,delay=get(mgr+0x22,"H")[0],
                    geometry=[get(atom+48+32*t,"3f4x4f") for t in range(n)],properties=dict(
                    request=get(entry+0x22,"B")[0] if n else 0,ids=active,
                    points=[get(props+32*t,"2f11xB4xf") for t in range(n)])))
                if e[5]==10:
                    assert n==get(agent+78,"B")[0]
                    contacts[-1].update(plane=get(agent+40,"f4x4f"),cache=get(agent+64,"4H4B"))
                continue
            contacts.append(dict(id=get(get(agent+48)[0]+24,"H")[0],delay=get(mgr+0x22,"H")[0],
                point=get(atom+48,"3f4x4f") if n else None,properties=dict(
                request=get(entry+0x22,"B")[0] if n else 0,ids=[0] if n else [],
                points=[get(atom+80,"2f11xB4xf")] if n else [])))
        if "materials" in self.specs[i]:
            for record,e in zip(contacts,row["agents"][-1]):
                entry = attached.get((global_ids.index(e[0]),global_ids.index(e[1])))
                if entry:
                    atom = get(entry+24)[0]
                    n,capacity = get(atom+4,"HH")
                    record["codes"] = [get(atom+64+32*(capacity+k),"BB") for k in range(n)]
        if self.moving == 1:
            row.setdefault("cluster",[]).append(dict(order=[h for j,h in order if not j],contacts=contacts))
        else:
            row.setdefault("cluster",[]).append(dict(order=order,contacts=contacts,reverse=reverse))


class ArticulatedRegistration(ClusterRegistration):
    """Four active spheres, each with its own constraint list. Fixed
    partners share all their reverse links across the skeleton."""
    moving = 4


class CapsuleRegistration(ArticulatedRegistration):
    """C84B20 retains three feature IDs independently of manager slots."""
    capsules = True


class ContinuousLinksRegistration(LinkedRegistration):
    continuous_sweep = True


class ContinuousSupportRegistration(CapsuleRegistration):
    continuous_sweep = True


class MovedRegistration(ContinuousSupportRegistration):
    """Run B4DCD0 immediately during graph reactivation. Each transform
    can destroy contacts before this callback's constrained solve."""
    def __init__(self,native,wrappers,get,stack,seed,hinges):
        super().__init__(native,wrappers,get,stack,seed,hinges)
        put,w,base = native.movement.put,self.physics,native.base
        put(w+0xf8,"I",int(self.queued_moves))
        self.specs[0]["sweep"]["moved"] = True
        bodies = [s+0x1000+j*0x300 for s in self.states for j in range(4)]
        bodies += [self.obstacle(s,h) for h in range(self.obstacles) for s in self.states]
        moves = []
        def watch(u,at,size,_):
            reg = u.reg_read
            if at==base+0xb4dd15:
                j = bodies.index(reg(x.UC_X86_REG_RCX))
                assert self.placing is None and j<8
                self.refresh.append(divmod(j,4))
                self.placing = dict(body=j,invalidated=[],added=[],removed=[],
                    states=[get(p+0x170,"36f")+get(p+0x230,"3f4x3f") for p in bodies[j//4*4:j//4*4+4]])
                if self.queued_moves:
                    assert get(reg(x.UC_X86_REG_RSP)+0x48)[0]==base+0xb7feaa
                    self.placing["queue"] = [get(w+0x110,"I")[0],get(w+0xf0,"I")[0],
                        *[get(p+10,"H")[0]-2 for p in bodies[:8]]]
            elif at==base+0xc07070:
                a,b = get(reg(x.UC_X86_REG_RCX)+24,"QQ")
                self.placing["invalidated"].append([bodies.index(a-32),bodies.index(b-32)])
            elif at==w+0x2810:
                if get(reg(x.UC_X86_REG_RSP))[0]!=base+0xb6d7f4: return
                self.placing["reserve"] = [reg(x.UC_X86_REG_EDX),len(self.placing.get("listeners",[])),
                                           len(self.placing.get("lifetimes",[]))]
            elif at==base+0xb4dde5:
                if self.placing is None: return
                assert not get(w+0xf8,"I")[0] and "bounds" in self.placing
                moves.append(self.placing)
                self.placing = None
                # The previous narrowphase snapshot may point at freed atoms.
                i = moves[-1]["body"]//4
                self.patches[i] = []
                for j,body in enumerate(bodies[4*i:4*i+4]):
                    ptr,n = get(body+0x100,"QH")
                    for k in range(n):
                        constraint,atom = get(ptr+64*k,"Q16xQ")
                        if j and constraint==self.states[i]+0x3000+0x500*(j-1): continue
                        count = get(atom+4,"H")[0]
                        assert 1<=count<=3
                        self.patches[i].append((atom,count))
            elif moves:
                self.passes[-1]["moves"] = moves.copy()
                moves.clear()
        for at in (w+0x2810,*(base+r for r in (0xb4dd15,0xc07070,0xb4dde5,0x104b037,0x104b16d))):
            stack.callback(native.u.hook_del,native.u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))


class GskSupportRegistration(ContinuousSupportRegistration):
    """Discrete quality within a continuous world, with the real slot-10
    track, contact manager and constrained solver."""
    gsk = True


class SleepingSupportRegistration(SleepingRegistration,CapsuleRegistration):
    """Observe suspended capsule agents between the last narrowphase
    and the first post-wake solve, before any new collision queries."""
    def __init__(self,native,wrappers,get,stack,seed,hinges):
        super().__init__(native,wrappers,get,stack,seed,hinges)
        u,base = native.u,native.base
        bodies = [s+0x1000+0x300*j for s in self.states for j in range(4)]
        bodies += [self.obstacle(s,h) for h in range(self.obstacles) for s in self.states]
        def watch(u,at,size,_):
            entry = u.reg_read(x.UC_X86_REG_RCX)
            a,b = [bodies.index(p-32) for p in get(entry+24,"QQ")]
            manager = get(entry+8)[0]
            atom = get(manager+0x68)[0]
            n,capacity = get(atom+4,"HH")
            props = atom+48+32*capacity
            child = get(entry+48)[0]
            self.passes[-1].setdefault("warped",[]).append(dict(pair=[a,b],
                features=get(child+24,"3H" if get(child)[0] == base+0x1a1a570 else "H"),
                delay=get(manager+0x22,"H")[0],
                history=[get(props+32*k,"2f16xf") for k in range(n)]))
        at = base+0xc07140
        stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))

    def cluster(self,i,row):
        super().cluster(i,row)
        row["cluster"][-1]["usage"] = self.get(self.solver_islands[i]+16,"4I8xI5xBB")

    def short_epochs(self,stack,seed):
        bodies = [s+0x1000+0x300*j for s in self.states for j in range(4)]
        epoch = (.0625,(.125,.1875,.25)[seed%3])
        self.specs[0]["epoch"] = epoch
        self.clock.maintenance(stack,bodies,*epoch,lambda row:self.passes[-1].update(maintained=row))
        def watch(u,at,size,_):
            def scalar(reg):
                return struct.unpack("<f",struct.pack("<I",u.reg_read(reg)&0xffffffff))[0]
            self.passes[-1]["warped"][-1]["times"] = [scalar(x.UC_X86_REG_XMM1),scalar(x.UC_X86_REG_XMM2)]
        at = self.native.base+0xc07140
        stack.callback(self.native.u.hook_del,self.native.u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))


class SleepingMovedRegistration(MovedRegistration,SleepingSupportRegistration):
    """Keep actual deactivation and observe the inactive-body slot of
    the world post-simulation listeners, with and without auto-wake."""
    def __init__(self,native,wrappers,get,stack,seed,hinges):
        super().__init__(native,wrappers,get,stack,seed,hinges)
        put,w,base = native.movement.put,self.physics,native.base
        stub = w+0x6300
        put(w+0x156,"B",seed%2)
        self.specs[0]["sweep"]["autoWake"] = bool(seed%2)
        native.u.mem_write(stub,b"\xc3")
        put(stub+24,"QQ",w+0x2800,stub)
        for i in range(3): put(stub+64+8*i,"Q",stub+16)
        put(stub+128,"3Q",*(stub+64+8*i for i in range(3)))
        put(w+0x208,"QII",stub+128,3,3)
        def watch(u,at,size,_):
            reg = u.reg_read
            body = reg(x.UC_X86_REG_RDX)
            j = self.placing["body"]
            assert body==self.states[j//4]+0x1000+0x300*(j%4)
            assert get(w+0xf8,"I")[0]==1
            island = get(body+0x130)[0]
            self.placing.setdefault("notices",[]).append([(reg(x.UC_X86_REG_RCX)-stub-64)//8,
                get(island+50,"B")[0],*get(body+0x162,"HH"),get(w+0x68,"I")[0]])
        stack.callback(native.u.hook_del,native.u.hook_add(UC_HOOK_CODE,watch,begin=stub,end=stub))


class SharedMovedRegistration(SleepingMovedRegistration):
    """Alternate marker and inactive-body edits to the same +208 slots."""
    def __init__(self,native,wrappers,get,stack,seed,hinges):
        super().__init__(native,wrappers,get,stack,seed,hinges)
        put,w = native.movement.put,self.physics
        stub = w+0x6300
        slots = stub+128
        def observer(i): return stub+64+8*i
        self.specs[0]["sweep"]["sharedListeners"] = True
        self.notifications = []
        native.u.mem_write(stub+1,b"\xc3")
        put(stub+24,"Q",stub+1)
        for i in (3,4): put(observer(i),"Q",stub+16)
        put(w+0x214,"I",5)
        def watch(u,at,size,_):
            slot = (u.reg_read(x.UC_X86_REG_RCX)-observer(0))//8
            n = get(w+0x210,"I")[0]
            marker = at==stub+1
            self.notifications.append([int(marker),slot,n,len(self.clock.visits)])
            if marker:
                assert u.reg_read(x.UC_X86_REG_RDX)==w
                if slot==2 and get(slots+8)[0]==observer(1):
                    put(slots+8,"Q",0)
                    put(slots+n*8,"Q",observer(3))
                    put(w+0x210,"I",n+1)
                elif slot==4:
                    assert get(slots+8*(n-1))[0]==observer(4)
                    put(w+0x210,"I",n-1)
            elif slot==3 and get(slots+8*(n-1))[0]==observer(3):
                if n>1: put(slots,"Q",0)
                put(slots+n*8,"Q",observer(4))
                put(w+0x210,"I",n+1)
        stack.callback(native.u.hook_del,native.u.hook_add(UC_HOOK_CODE,watch,begin=stub,end=stub+1))

    def before(self,dt,extra):
        self.notifications.clear()
        super().before(dt,extra)
        extra["notifications"] = self.notifications.copy()


class QueuedMovedRegistration(SleepingMovedRegistration):
    """Supply an outer lock during the graph listener and release it
    before integration. Use the actual operation-23 queue and FIFO drain."""
    queued_moves = True

    def __init__(self,native,wrappers,get,stack,seed,hinges):
        super().__init__(native,wrappers,get,stack,seed,hinges)
        put,w,base = native.movement.put,self.physics,native.base
        self.specs[0]["sweep"]["queuedMoves"] = True
        queue = w+0x6000
        put(w+0xe8,"Q",queue)
        put(queue,"QIIQ",queue+0x80,0,0x80000008,w)
        draining = False
        def watch(u,at,size,_):
            nonlocal draining
            if draining:
                assert not any(get(w+0xf0,"3I")) and not get(queue+8,"I")[0] and not get(w+0x110,"I")[0]
                assert all(get(s+0x100a+0x300*j,"H")[0]==2 for s in self.states for j in range(4))
                put(w+0xf8,"I",1)
                draining = False
                return
            count = get(w+0xf0,"I")[0]
            assert get(w+0xf8,"I")[0]==1 and count==get(queue+8,"I")[0]
            if count:
                draining = True
                put(w+0xf8,"I",0)
                sp = u.reg_read(x.UC_X86_REG_RSP)-8
                put(sp,"Q",at)
                u.reg_write(x.UC_X86_REG_RSP,sp)
                u.reg_write(x.UC_X86_REG_RCX,w)
                u.reg_write(x.UC_X86_REG_RIP,base+0xb5c3e0)
        for at in (base+0x104b029,base+0x104b165):
            stack.callback(native.u.hook_del,native.u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))


class PressureRegistration(SleepingSupportRegistration):
    """Keep live drives, capsule contacts and both articulated solvers
    through status-1 retries. Only refuse solver memory (+38)."""
    continuous_sweep = True

    def __init__(self,native,wrappers,get,stack,seed,hinges):
        super().__init__(native,wrappers,get,stack,seed,hinges)
        if not self.queued_moves: self.short_epochs(stack,seed)
        self.specs[0]["pressure"] = seed
        attempts = 0
        def watch(u,at,size,_):
            nonlocal attempts
            if get(u.reg_read(x.UC_X86_REG_RSP))[0]!=native.base+0xb6e299:
                return
            attempts += 1
            row = self.passes[-1]
            peak = u.reg_read(x.UC_X86_REG_EDX)
            assert peak==row["budget"][0]
            ok = self.queued_moves or peak==0 or (seed+attempts)%9>=2
            row.update(admit=ok,status=get(self.clock.sim+56,"I")[0])
            if not ok: u.reg_write(x.UC_X86_REG_RIP,self.physics+0x2800)
        at = self.physics+0x2810
        stack.callback(native.u.hook_del,native.u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))


class RecoveryRegistration(PressureRegistration):
    """Fail selected nonempty addition batches, then let B57A30
    reconstruct the missing links before retrying collision."""
    filtering = False

    def __init__(self,native,wrappers,get,stack,seed,hinges):
        super().__init__(native,wrappers,get,stack,seed,hinges)
        self.specs[0]["retry"] = True
        w,base,put = self.physics,native.base,native.movement.put
        bodies = [s+0x1000+j*0x300 for s in self.states for j in range(4)]
        bodies += [self.obstacle(s,h) for h in range(self.obstacles) for s in self.states]
        calls = 0
        self.refreshing = False
        def watch(u,at,size,_):
            nonlocal calls
            reg = u.reg_read
            if at==base+0xb56fd0 and not self.refreshing: return
            if at==w+0x2810 and get(reg(x.UC_X86_REG_RSP))[0]!=base+0x10d4cc3: return
            row = self.passes[-1]
            flag = base+0x3271428
            if at==w+0x2810:
                amount = reg(x.UC_X86_REG_EDX)
                row["sweep"][-1]["reserve"] = [amount,len(row.get("listeners",[])),len(row.get("lifetimes",[]))]
                if amount and not self.queued_moves:
                    calls += 1
                    if (calls+seed)%7==0:
                        row["failed"] = True
                        put(flag,"I",1)
                        u.reg_write(x.UC_X86_REG_RIP,w+0x2800)
            elif at==base+0xb57a30:
                # The drive fixture holds an outer lock to capture
                # operation 23. Supply the unlocked world on retry.
                assert get(w+0xf8,"I")[0]==get(flag,"I")[0]==1
                assert reg(x.UC_X86_REG_EDX)==0 and reg(x.UC_X86_REG_R8D)==1
                put(flag,"I",0)
                put(w+0xf8,"I",0)
                self.refreshing = True
                row["refresh"] = []
                if self.filtering:
                    # Supplied external changes between failure and retry.
                    # Alternate blocked layers, keyframed quality and
                    # ordinary capsule routes without moving the handles.
                    row["routes"] = []
                    for j,body in enumerate(bodies[:8]):
                        mode = (j+seed+calls//7)%4
                        word = 0x14001 if mode==0 else 0x10004+j//4
                        quality = 1 if mode==1 else 2
                        put(body+0x4a,"BxI",quality,word)
                        row["routes"].append([word,quality])
            elif at==base+0xb56fd0:
                row["refresh"].append(dict(body=bodies.index(reg(x.UC_X86_REG_RDX)),retained=[],added=[]))
            elif at==base+0xc05c10:
                assert self.refreshing
                a,b = get(reg(x.UC_X86_REG_RCX)+24,"QQ")
                row["refresh"][-1]["retained"].append([bodies.index(a-32),bodies.index(b-32)])
            elif at==base+0xb5744a:
                assert self.refreshing
                entry = reg(x.UC_X86_REG_RCX)
                a,b = get(entry+24,"QQ")
                atom = get(get(entry+8)[0]+0x68)[0]
                row["refresh"][-1].setdefault("discard",[]).append(
                    [bodies.index(a-32),bodies.index(b-32),get(atom+4,"H")[0]])
            elif at==base+0xb6dcc8:
                assert self.refreshing and not get(w+0xf8,"I")[0]
                self.refreshing = False
                put(w+0xf8,"I",1)
            else:
                row["collision"] = get(reg(x.UC_X86_REG_RDX),"4f")
                row["collisionStatus"] = get(self.clock.sim+56,"I")[0]
        for at in (w+0x2810,*(base+r for r in (0xb57a30,0xb56fd0,0xc05c10,0xb5744a,0xb6dcc8,0x10d5600))):
            stack.callback(native.u.hook_del,native.u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))


class FilterRecoveryRegistration(RecoveryRegistration):
    filtering = True


class FailedMovedRegistration(QueuedMovedRegistration,RecoveryRegistration):
    """Only refuse B6D7F0. C1ECA0 writes the global flag. As in the
    collision-only fixture supply memory recovery on entry to B57A30."""
    def __init__(self,native,wrappers,get,stack,seed,hinges):
        super().__init__(native,wrappers,get,stack,seed,hinges)
        w,base = self.physics,native.base
        flag = base+0x3271428
        calls = 0
        def watch(u,at,size,_):
            nonlocal calls
            if at==w+0x2810:
                if get(u.reg_read(x.UC_X86_REG_RSP))[0]!=base+0xb6d7f4: return
                if u.reg_read(x.UC_X86_REG_EDX):
                    calls += 1
                    if (calls+seed)%3==0:
                        self.placing["refused"] = True
                        u.reg_write(x.UC_X86_REG_RIP,w+0x2800)
            elif at==base+0xb6d806:
                assert self.placing["refused"] and get(flag,"I")[0]==1
            elif at==base+0xb4dd94:
                self.placing["memory"] = get(flag,"I")[0]
            elif at==base+0x104b173:
                self.passes[-1]["memory"] = get(flag,"I")[0]
            elif get(flag,"I")[0]:
                self.passes[-1]["failed"] = True
        for at in (w+0x2810,*(base+r for r in (0xb6d806,0xb4dd94,0x104b173,0xb6cf94))):
            stack.callback(native.u.hook_del,native.u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))


class ListenerRegistration(CapsuleRegistration):
    """Mutable hkpContactListener callbacks during actual agent visits."""
    def __init__(self,native,wrappers,get,stack,seed,hinges):
        super().__init__(native,wrappers,get,stack,seed,hinges)
        u, put, world = native.u, native.movement.put, self.physics
        bodies = [s+0x1000+0x300*j for s in self.states for j in range(4)]
        bodies += [self.obstacle(s,h) for h in range(self.obstacles) for s in self.states]
        vt = world+0x3300
        solve, added, removed, process = range(vt+64,vt+128,16)
        put(vt,"Q24x3Q",solve,added,removed,process)
        u.mem_write(solve,b"\xc3")
        for index,body in enumerate(bodies+[world]):
            ptr = world+0x3400+16*index
            put(ptr,"2Q",vt,ptr)
            if body == world:
                put(body+0x258,"QI",ptr+8,1)
            else:
                put(body+0x290,"QH",ptr+8,1)
        self.specs[0]["sweep"]["edits"] = True
        offer = 0
        def watch(u,at,size,_):
            nonlocal offer
            arg = u.reg_read(x.UC_X86_REG_RDX)
            observer = (u.reg_read(x.UC_X86_REG_RCX)-world-0x3400)//16
            events = self.passes[-1].setdefault("edits",[])
            if at == process:
                a,b,source,out = get(arg,"4Q")
                a,b = bodies.index(a-32),bodies.index(b-32)
                assert source == (0 if observer == len(bodies) else bodies[observer])
                mgr = get(arg+0x820)[0]
                atom = get(mgr+0x68)[0]
                props = atom+48+32*get(atom+6,"H")[0]
                row = [2,a,b,observer]
                for j,p in enumerate(range(out+16,get(out)[0],48)):
                    prop = get(arg+32+8*j)[0]
                    ident = get(p+32,"I")[0]
                    slot = get(get(mgr+64)[0]+ident,"B")[0]
                    assert prop == props+32*slot
                    distance = get(p+28,"f")[0]
                    row.extend([ident,*get(prop+16,"BB"),distance,get(atom+48+32*slot+28,"f")[0]])
                    if observer == a:
                        put(prop+16,"B",34+j)
                        put(p+28,"f",distance-.00390625*(j+1))
                events.append(row)
                return
            mgr = get(arg+64 if at == added else arg+40)[0]
            a,b = [bodies.index(body) for body in get(mgr+0xa0,"QQ")]
            if at == added:
                ident,delay = get(arg+88,"HH")
                prop = get(arg+48)[0]
                events.append([0,a,b,observer,ident,*get(prop+16,"BB"),delay,get(arg+60,"I")[0]])
                if observer == len(bodies):
                    offer += 1
                    put(arg+60,"I",int(offer%4 == 0))
                    put(arg+90,"H",offer%3)
                    put(prop+16,"BB",24+offer%16,16 if offer%2 else 0)
                elif observer == b and offer%7 == 0:
                    put(arg+60,"I",0)
            else:
                events.append([1,a,b,observer,get(arg,"H")[0],*get(get(arg+8)[0]+16,"BB")])
        for at in (added,removed,process):
            u.mem_write(at,b"\xc3")
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))


class ResponseRegistration(ListenerRegistration):
    """Edit speed, material and geometry at B8D310, after discovery."""
    def __init__(self,native,wrappers,get,stack,seed,hinges):
        super().__init__(native,wrappers,get,stack,seed,hinges)
        u, put, world = native.u, native.movement.put, self.physics
        self.specs[0]["sweep"]["responses"] = True
        for spec in self.specs:
            spec["solver"]["impact"] = get(world+0x3070,"f")[0]
        bodies = [s+0x1000+0x300*j for s in self.states for j in range(4)]
        bodies += [self.obstacle(s,h) for h in range(self.obstacles) for s in self.states]
        count = impacts = 0
        def watch(u,at,size,_):
            nonlocal count, impacts
            if at == native.base+0xb8ac70:
                impacts += 1
                return
            if at == native.base+0xb6e63e:
                self.passes[-1]["solved"][-1]["responseImpacts"] = impacts
                impacts = 0
                return
            arg = u.reg_read(x.UC_X86_REG_RDX)
            a,b,mgr = get(arg+8,"3Q")
            a,b = bodies.index(a),bodies.index(b)
            observer = (u.reg_read(x.UC_X86_REG_RCX)-world-0x3400)//16
            source = get(arg,"I")[0]
            assert observer == (a,b,len(bodies))[source]
            p,prop = get(arg+40,"QQ")
            slot = (p-get(mgr+0x68)[0]-48)//32
            speed = get(arg+64)[0]
            flags = get(prop+19,"B")[0]
            d = get(p+28,"f")[0]
            self.passes[-1].setdefault("responses",[]).append([a,b,observer,slot,*get(arg+56,"3B"),
                *get(prop+16,"BB"),flags,d,get(speed,"f")[0] if speed else None])
            if source == 2:
                count += 1
                put(prop+16,"BB",28+count%15,64 if count%3 else 32)
                put(p+28,"f",d+.001953125)
                if speed:
                    put(speed,"f",(-2,-.5,.25)[count%3])
            elif source == 0:
                put(prop+19,"B",(flags & ~8) | (8 if count%9 == 0 else 0))
                if speed and count%5 == 0:
                    put(speed,"f",-1.5)
        for at in (world+0x3340,native.base+0xb8ac70,native.base+0xb6e63e):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))


class ImpactRegistration(CapsuleRegistration):
    """Execute the pre-Jacobian impact response on fresh capsule points."""
    def __init__(self,native,wrappers,get,stack,seed,hinges):
        super().__init__(native,wrappers,get,stack,seed,hinges)
        put, u, base = native.movement.put,native.u,native.base
        threshold = (0,.25,1,4)[seed%4]
        put(self.physics+0x3070,"f",threshold)
        for i,s in enumerate(self.states):
            spec = self.specs[i]
            spec["solver"]["impact"] = threshold
            bodies = [s+0x1000+0x300*j for j in range(4)]
            fixed = [self.obstacle(s,h) for h in range(self.obstacles)]
            for ptr in bodies+fixed:
                put(ptr+0xd8,"f",(38,39,64,96,128)[(seed+i)%5]/128)
            spec["patches"][0]["material"] = get(bodies[0]+0xd2,"Hff")
        impacts = []
        def watch(u,at,size,_):
            reg = u.reg_read
            if at == base+0xb8ac70:
                ptr = reg(x.UC_X86_REG_RDX)
                acc = get(reg(x.UC_X86_REG_RSP)+48)[0]
                args = get(reg(x.UC_X86_REG_R8),"6f")
                assert args[1] > .3 and args[3] < -threshold and args[4:] == (0,0)
                body = reg(x.UC_X86_REG_R9)
                impacts.append(dict(body=get(body+0xfc,"H")[0] if self.joined else ((body&65535)-0x1000)//0x300,
                    point=get(ptr,"3f4x4f"),args=args[:4],initial=get(acc+16,"3f4x3f4x4f12f3f")))
            elif at == base+0xc27e45:
                impacts[-1]["sliding"] = True
            elif at == base+0xc27bc0:
                impacts[-1]["impulse"] = get(reg(x.UC_X86_REG_RDX),"3f")
            elif at == base+0xb8d634:
                body = reg(x.UC_X86_REG_R13)
                acc = get(reg(x.UC_X86_REG_R12)+48)[0]
                impacts[-1].update(world=get(body+0x230,"3f4x3f"),core=get(acc+32,"3f"))
                if self.internal_contacts:
                    second = reg(x.UC_X86_REG_R14)
                    other = get(reg(x.UC_X86_REG_R12)+56)[0]
                    assert get(other+16,"3f") == get(second+0x230,"3f")
                    impacts[-1].update(otherWorld=get(second+0x230,"3f4x3f"),otherCore=get(other+32,"3f"))
            else:
                solved = self.passes[-1]["solved"][-1]
                solved["impacts"] = impacts.copy()
                impacts.clear()
        for r in (0xb8ac70,0xc27e45,0xc27bc0,0xb8d634,0xb6e63e):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))


class InternalRegistration(ImpactRegistration):
    """Same-island capsule discovery. Slave lists contain contact entries
    only, as the supplied skeleton joints have master storage only."""
    internal_contacts = True
    obstacles = 0

    def __init__(self,native,wrappers,get,stack,seed,hinges):
        super().__init__(native,wrappers,get,stack,seed,hinges)
        put = native.movement.put
        self.specs[0]["sweep"]["internal"] = True
        for i,(s,spec) in enumerate(zip(self.states,self.specs)):
            spec["entities"] = []
            if seed%3 == 0:
                spec["patches"][0]["material"] = (*spec["patches"][0]["material"][:2],0.)
            for j in range(4):
                body = s+0x1000+0x300*j
                put(body+0x110,"Qii",s+0x9400+0x40*j,0,3)
                put(body+0xd8,"f",spec["patches"][0]["material"][2])
                uid = 20+(seed+i+2*j)%3
                put(body+0x13c,"I",uid)
                spec["entities"].append(uid)
            for j,c in enumerate(spec["constraints"]):
                c["parentId"] = spec["entities"][get(s+0x102+2*j,"h")[0]]


class JoinedRegistration(InternalRegistration):
    """Two active rigs. Only inter-rig pairs pass the filter. Service
    operation 13 at B6DF68 before running the live capsule agents."""
    joined = True

    def __init__(self,native,wrappers,get,stack,seed,hinges):
        super().__init__(native,wrappers,get,stack,seed,hinges)
        put, world, u, base = native.movement.put,self.physics,native.u,native.base
        self.specs[0]["sweep"]["joined"] = True
        for layer in (4,5):
            native.call(0x107cb70,world+0x7000,layer,1<<(9-layer))
        queue = world+0x6000
        put(world+0xe8,"Q",queue)
        put(queue,"QIIQQII",queue+0x100,0,0x80000001,world,queue+0x200,0,0x80000010)
        stack.callback(u.mem_write,base+0x325a808,bytes(u.mem_read(base+0x325a808,8)))
        put(base+0x325a808,"Q",world+0x6800)
        for i,s in enumerate(self.states):
            p = s+0x5000
            put(p+8,"H",0xffff)
            put(p+0x2c,"HH",i,0xffff)
            put(p+0x32,"B",5)
            put(p+0x54,"I",0x80000000)
            put(p+0x6c,"I",0x80000004)
            put(p+0x78,"HB5xQII",960,1,p+0x200,0,0x80000001)
            for j in range(4):
                b = s+0x1000+j*0x300
                put(b+0xfc,"H",j)
                put(b+0x11c,"I",4)
                if j:
                    put(s+0x3000+0x500*(j-1)+0x10,"Q",p)

        enter,leave = (0x10d5600,0x10d5912) if self.continuous_sweep else (0xb6de30,0xb6e19a)
        def watch(u,at,size,_):
            # The drive fixture holds an outer lock to observe operation
            # 23. Supply the unlocked world at collision entry.
            if at == base+0xb6e286:
                first,n = get(world+0x40,"QI")
                active = get(first,f"{n}Q")
                peak,total,largest = get(u.reg_read(x.UC_X86_REG_RSP)+64,"IIQ")
                self.passes[-1]["budget"] = [peak,total,active.index(largest) if largest else -1]
            elif at == base+0xb6e295:
                assert u.reg_read(x.UC_X86_REG_EDX) == self.passes[-1]["budget"][0]
            elif at == base+enter:
                assert get(world+0xf8,"I")[0] == 1
                put(world+0xf8,"I",0)
            else:
                assert not any(get(world+0xf0,"3I"))
                put(world+0xf8,"I",1)
        for r in (0xb6e286,0xb6e295,enter,leave):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))

    def cluster(self,i,row):
        super().cluster(i,row)
        p = self.solver_islands[i]
        row["cluster"][-1]["usage"] = self.get(p+16,"4I8xI5xBB")


class MixedRegistration(InternalRegistration):
    """Same-island ordinary primitives with asymmetric materials. The
    sphere becomes the first endpoint even on a capsule-led crossing."""
    def __init__(self,native,wrappers,get,stack,seed,hinges):
        super().__init__(native,wrappers,get,stack,seed,hinges)
        put = native.movement.put
        for i,(s,spec) in enumerate(zip(self.states,self.specs)):
            spec["materials"] = []
            for j in range(4):
                k = (seed+i+j)%4
                body = s+0x1000+0x300*j
                if k >= 2:
                    shape = get(body+32)[0]
                    put(shape,"Q16xI",native.base+0x19e7178,1)
                    spec["refit"]["shapes"][j][0] = 1
                put(body+0xd2,"Hff",bits((0,.0625,.125,.25)[k])>>16,
                    (.25,.0625,.75,1)[k],(0, .375, .75, 1)[(seed+2*i+j)%4])
                put(body+0xfe,"H",(seed+i+3*j)%5)
                spec["materials"].append([*get(body+0xd2,"Hff"),get(body+0xfe,"H")[0]])


class SleepingInternalRegistration(SleepingSupportRegistration, MixedRegistration):
    """Keep automatic sphere/capsule self-contacts on each sleeping rig."""


class JoinedMixedRegistration(JoinedRegistration, MixedRegistration):
    """Keep the original track owner when C055D0 puts the sphere first."""


class WarmRegistration(JoinedMixedRegistration):
    """Enable both internal layers, but only one inter-rig pair. Its
    crossing occurs after both islands have already solved contacts."""
    def __init__(self,native,wrappers,get,stack,seed,hinges):
        super().__init__(native,wrappers,get,stack,seed,hinges)
        put, world = native.movement.put,self.physics
        spec = self.specs[0]["sweep"]
        # Body 0 on the first rig and 2 on the second are the bridge.
        spec["layers"] = [0x50,0xa0,0xd0,0xe0]
        for layer,mask in enumerate(spec["layers"],4):
            native.call(0x107cb70,world+0x7000,layer,mask)
        for i,j in ((0,0),(1,2)):
            body = self.states[i]+0x1000+0x300*j
            spec["filters"][4*i+j] += 2
            put(body+0x4c,"I",spec["filters"][4*i+j])

        def watch(u,at,size,_):
            row = self.passes[-1]
            island = get(self.states[0]+0x1130)[0]
            if "drained" not in row or u.reg_read(x.UC_X86_REG_RDX) != island+(0 if self.continuous_sweep else 0x98):
                return
            # After C05AA0, before any agent can refresh its points.
            records = row["retained"] = []
            ptr,count = get(island+0x60,"QI")
            assert count == 8
            for j,body in enumerate(get(ptr,"8Q")):
                assert get(body+0x130)[0] == island and get(body+0xfc,"H")[0] == j
                first,n = get(body+0x100,"QH")
                for k in range(n):
                    entry = first+64*k
                    c,a,b,atom = get(entry,"4Q")
                    assert a == body and get(c+0x10)[0] == island and get(c+0x60)[0] == entry
                    if get(atom,"H")[0] != 25:
                        continue
                    size,capacity = get(atom+4,"HH")
                    props = atom+48+32*capacity
                    records.append(dict(pair=[j,get(b+0xfc,"H")[0]],manifold=get(atom+16,"HHf4H4f"),
                        history=[get(props+32*t,"2f16xf") for t in range(size)]))
            assert len(records)+6 == get(island+0x28,"I")[0]
        at = native.base+(0x10d5280 if self.continuous_sweep else 0xc066e0)
        stack.callback(native.u.hook_del,native.u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))


class SleepingBridgeRegistration(SleepingSupportRegistration,WarmRegistration):
    """Run operation 13 with deactivation enabled on the receiving rig."""
    sleep_before_merge = True


class SleepingPairRegistration(SleepingBridgeRegistration):
    """Keep both sets of histories enabled in the merged solver."""
    sleep_before_merge = False


class SeparateRegistration(WarmRegistration):
    """Run default maintenance before the solver. Retain the original
    drivers, but follow newly allocated islands through repeated joins."""
    def __init__(self,native,wrappers,get,stack,seed,hinges):
        from native_machine import STUB
        super().__init__(native,wrappers,get,stack,seed,hinges)
        put,world,u,base = native.movement.put,self.physics,native.u,native.base
        stack.callback(u.mem_write,base+0x20bce00,bytes(u.mem_read(base+0x20bce00,8)))
        put(base+0x20bce00,"Q",STUB+64)
        put(world+0x2000,"Q12xf",base+0x19f6350,100)
        put(world+0x148,"B",1)
        put(world+0x4c,"I",0x80000002)
        self.specs[0]["sweep"]["separate"] = True
        for s,spec in zip(self.states,self.specs):
            # Distribute the supplied joint budget across real master
            # entries, since B6011A transfers these words on a split.
            put(s+0x5010,"I",768)
            for j,c in enumerate(spec["constraints"]):
                entry = get(s+0x3060+0x500*j)[0]
                c["sizes"] = [768,0,42+int(j!=0)]
                put(entry+36,"3H",*c["sizes"])

        def watch(u,at,size,_):
            row = self.passes[-1]
            if "recovery" in row:
                row = row["recovery"]
            if at == base+0xb608c0:
                row.setdefault("checks",[]).append(get(u.reg_read(x.UC_X86_REG_RDX)+44,"H")[0])
                return
            if at == base+0xb5ff62:
                row["split"] = True
                return
            # Keep hook indices relative to the original graph drivers.
            # Active order and even the first rig of a joined pair can
            # change after a sleep, wake or subsequent absorption.
            parts = []
            for offset in (64,80):
                ptr,n = get(world+offset,"QI")
                for slot,p in enumerate(get(ptr,f"{n}Q")):
                    assert get(p+44,"H")[0] == slot
                    parts.append(p)
            self.solver_islands[:] = [None,None]
            self.agent_tracks[:] = [None,None]
            row["maintenance"] = []
            if "split" in row:
                assert len(parts) == 2
                self.patches = [[],[]]
            for p in parts:
                ptr,count = get(p+96,"QI")
                i = self.states.index(get(ptr)[0]-0x1000)
                assert count == 8//len(parts) and self.solver_islands[i] is None
                self.solver_islands[i] = p
                self.agent_tracks[i] = p+0x98
                row["maintenance"].append(get(p+16,"4I8xI4xBBB"))
                for j,b in enumerate(get(ptr,f"{count}Q")):
                    assert b == self.states[(i+j//4)%2]+0x1000+0x300*(j%4)
                    assert get(b+0x130)[0] == p and get(b+0xfc,"H")[0] == j
                    if "split" not in row:
                        continue
                    entries,length = get(b+0x100,"QH")
                    for k in range(length):
                        entry = entries+64*k
                        c,a,other,atom = get(entry,"4Q")
                        assert a == b and get(c+16)[0] == get(other+0x130)[0] == p and get(c+96)[0] == entry
                        if get(atom,"H")[0] == 25:
                            self.patches[i].append((atom,get(atom+4,"H")[0]))
            if isinstance(self,SleepingRegistration):
                row["owners"] = [self.island_ids(64),self.island_ids(80)]
            if at==base+0xb7c3b4:
                row.setdefault("partitions",[]).append([row.pop("owners"),row.pop("maintenance")])
        for r in (0xb608c0,0xb5ff62,0xb6ce74,0xb7c3b4):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))


class SleepingSeparateRegistration(SleepingSupportRegistration,SeparateRegistration):
    """Run maintenance and deactivation together, including reversed joins."""
    sleep_before_merge = False


class GroupedRegistration(SleepingSeparateRegistration):
    """Keep the live joint and contact constraints through both B5F3D0
    component grouping and B61B50 preparation-time consolidation."""
    def __init__(self,native,wrappers,get,stack,seed,hinges):
        super().__init__(native,wrappers,get,stack,seed,hinges)
        minimum = (9,11,13,16,19,24)[seed%6]
        native.movement.put(self.physics+0x124,"I",minimum)
        self.specs[0]["sweep"]["minimum"] = minimum
        base = native.base

        def watch(u,at,size,_):
            row = self.passes[-1]
            if at == base+0xc12900:
                ptr,count = get(u.reg_read(x.UC_X86_REG_RDX),"QI")
                row.get("recovery",row).setdefault("remap",[]).extend(get(ptr,f"{count}I"))
            elif at == base+0xb62160:
                caller = get(u.reg_read(x.UC_X86_REG_RSP))[0]-base
                i = self.solver_islands.index(u.reg_read(x.UC_X86_REG_R9))
                row.setdefault("searches",[]).append([i,u.reg_read(x.UC_X86_REG_R8D),
                                                     int(caller in (0xb5ec88,0xb5ecd1))])
            elif "budget" not in row:
                # The combined master lists are already needed by this
                # step's solver, before narrowphase refreshes them.
                a,b = [self.solver_islands.index(u.reg_read(reg)) for reg in (x.UC_X86_REG_RBX,x.UC_X86_REG_RDI)]
                row["consolidation"] = [a,b]
                self.patches[a].extend(self.patches[b])
                self.patches[b] = []
        for r in (0xc12900,0xb62160,0xb5ef36):
            stack.callback(native.u.hook_del,native.u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))


class RebasedRegistration(GroupedRegistration):
    """Short maintenance epochs exercise repeated shifts during live drives."""
    def __init__(self,native,wrappers,get,stack,seed,hinges):
        super().__init__(native,wrappers,get,stack,seed,hinges)
        self.short_epochs(stack,seed)


class GuardedRegistration(RebasedRegistration):
    """Run B7C320 on the live peak rig and keep the resulting owners
    through B889C0, collision, graph readback and publication."""
    def __init__(self,native,wrappers,get,stack,seed,hinges):
        super().__init__(native,wrappers,get,stack,seed,hinges)
        w,u,base,put = self.physics,native.u,native.base,native.movement.put
        self.specs[0]["guarded"] = seed
        guard,stub = w+0x2b00,w+0x2c00
        put(w+0x78,"Q",guard)
        put(guard,"Q",guard+16)
        put(guard+40,"3Q",stub,stub+1,stub+2)
        put(w+0x2a38,"Q",stub+3)
        u.mem_write(stub,b"\xc3"*4)
        for addr,count in ((0x121008,40),(0x122000,128)):
            stack.callback(u.mem_write,addr,bytes(u.mem_read(addr,count)))
        put(0x121008,"QQQQQ",0x126000,16384,0x122000,0x126000,0)
        steps = probes = 0
        def watch(u,at,size,_):
            nonlocal steps,probes
            row = self.passes[-1]
            reg = u.reg_read
            minimum = get(w+0x124,"I")[0]
            if at==stub:
                steps += 1
                probes = 0
                u.reg_write(x.UC_X86_REG_EAX,1024)
                row["guard"] = []
            elif at==stub+1:
                raise AssertionError("Unexpected general memory refusal")
            elif at==stub+2:
                row["guard"].append(["reduce",minimum,get(reg(x.UC_X86_REG_RDX),"I")[0],reg(x.UC_X86_REG_R8D)])
            elif at==stub+3:
                probes += 1
                amount = reg(x.UC_X86_REG_EDX)
                ok = not amount or probes>=5+(seed+steps)%4
                row["guard"].append(["probe",minimum,amount,int(ok)])
                u.reg_write(x.UC_X86_REG_EAX,int(ok))
            elif at==base+0xb7c320:
                row["recovery"] = {}
            elif at==base+0xb7c416:
                row["guard"].append(["connected",minimum,get(reg(x.UC_X86_REG_RDI)+44,"H")[0],reg(x.UC_X86_REG_AL)])
            elif at==base+0xb58138:
                peak,total,part = get(reg(x.UC_X86_REG_RBX),"IIQ")
                row["guard"].append(["scan",minimum,peak,total,*get(part+44,"H3xB")] if part
                                    else ["scan",minimum,peak,total,-1,0])
            else:
                assert minimum==self.specs[0]["sweep"]["minimum"]
                row["admitted"] = [self.island_ids(64),self.island_ids(80)]
        for at in (stub,stub+1,stub+2,stub+3,*(base+r for r in (0xb7c320,0xb7c416,0xb58138,0xb6e2b8))):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))


class ContinuousGuardedRegistration(GuardedRegistration):
    continuous_sweep = True


class StorageRegistration(MixedRegistration):
    """Relocate actual B82800 master and slave arrays during discovery.
    Start with borrowed buffers, then use the exact-size scratch heap."""
    def __init__(self,native,wrappers,get,stack,seed,hinges):
        super().__init__(native,wrappers,get,stack,seed,hinges)
        u, put, base = native.u, native.movement.put, native.base
        bodies = []
        for i,(s,spec) in enumerate(zip(self.states,self.specs)):
            spec["reserved"] = []
            if (seed+i)%2:
                # Seed the parent's +110 list with the existing joint
                # constraints in child order before any new attachments.
                spec["jointSlaves"] = [[] for _ in range(4)]
                for child in range(1,4):
                    c = s+0x3000+0x500*(child-1)
                    parent = get(c+0x30)[0]
                    j = (parent-s-0x1000)//0x300
                    children = spec["jointSlaves"][j]
                    put(get(c+0x60)[0]+0x3a,"H",len(children))
                    put(get(parent+0x110)[0]+8*len(children),"Q",c)
                    children.append(child)
                    put(parent+0x118,"I",len(children))
            for j in range(4):
                body = s+0x1000+0x300*j
                bodies.append(body)
                master = max(int(j>0),(seed+i+j)%4 if seed%3 else 0)
                slave = max(get(body+0x118,"I")[0], (seed+i+j)%3 if seed%3 else 0)
                put(body+0x10a,"H",0x8000|master)
                put(body+0x11c,"I",0x80000000|slave)
                spec["reserved"].append([master,slave])

        pending = {}
        def watch(u,at,size,_):
            reg = u.reg_read
            if at in (base+0xb83390,base+0xb82c75):
                master = at == base+0xb83390
                arr = reg(x.UC_X86_REG_RCX if master else x.UC_X86_REG_RDX)
                j = bodies.index(arr-(0x100 if master else 0x110))
                ptr,count,cap = get(arr,"QHH" if master else "QII")
                assert count == (cap & (0x3fff if master else 0x3fffffff))
                assert reg(x.UC_X86_REG_R8D) == (64 if master else 8)
                if master:
                    assert reg(x.UC_X86_REG_EDX) == max(1,count*2)
                pending[master] = (j,arr,ptr,count)
            else:
                master = at == base+0xb83395
                if master not in pending:
                    return
                j,arr,ptr,count = pending.pop(master)
                new,n,cap = get(arr,"QHH" if master else "QII")
                assert n == count and cap == max(1,count*2) and new != ptr
                assert u.mem_read(new,n*(64 if master else 8)) == u.mem_read(ptr,n*(64 if master else 8))
                self.passes[-1].setdefault("growth",[]).append([j,int(master),count,cap])
        for r in (0xb83390,0xb83395,0xb82c75,0xb82c7a):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))

    def cluster(self,i,row):
        super().cluster(i,row)
        bodies = [self.states[i]+0x1000+0x300*j for j in range(4)]
        row["cluster"][-1]["capacity"] = [[self.get(b+0x10a,"H")[0]&0x3fff,
            self.get(b+0x11c,"I")[0]&0x3fffffff] for b in bodies]


class ContactRegistration(JointRegistration):
    """Two persistent support patches per island. Supply planar point
    geometry at solver entry, preserving all native property writes."""
    callbacks = False

    def __init__(self, native, wrappers, get, stack, seed, hinges):
        super().__init__(native, wrappers, get, stack, seed, hinges)
        put, u = native.movement.put, native.u
        info = self.physics+0x2c0
        put(info+0x58, "ff", .95, .4)
        self.patches = []
        for i, (s, spec) in enumerate(zip(self.states, self.specs)):
            spec["solver"]["friction"] = get(info+0x58, "ff")
            spec["patches"] = []
            fixed = s+0x8000
            put(fixed+0xf8, "I", 0)
            patches = []
            for h, owner in enumerate((0, 1+(seed+i)%3)):
                k = seed+3*i+5*h
                count, priority = 1+k%3, k%7
                body = s+0x1000+0x300*owner
                c = s+0x8400+0x400*h
                entry, atom = c+0x80, c+0x100
                if owner:
                    old = get(body+0x100)[0]
                    u.mem_write(entry, bytes(u.mem_read(old, 64)))
                    put(get(old)[0]+0x60, "Q", entry)
                put(body+0x100, "QH", entry, 1+bool(owner))
                entry += 64*bool(owner)
                put(c+0x28, "QQ", body, fixed)
                length = 48+count*64
                put(entry, "4QHBB12xQ", c, body, fixed, atom, length, 0, priority, 0)
                put(atom, "4H2xB", 25, length, count, count, 32)
                put(atom+16, "HHfH", 4, k%3, 0, bits(.125 if k%4 else 0) >> 16)
                if self.callbacks:
                    put(atom+18, "H", 3)
                    put(c+0x60, "Q", entry)
                    put(c+0x18, "Q", c+0x228)
                    put(c+0x268, "Q", atom)
                points = []
                for j in range(count):
                    props = atom+48+32*(count+j)
                    coef = (24, 35, 44, 49)[(k+j)%4]
                    paired = j == 1 and k%2
                    put(props, "f", .125*j)
                    put(props+16, "B2xB", coef, 2 if paired else 0)
                    points.append(dict(offset=[.0625*(j-1), .03125*(j%2), -.125], paired=bool(paired),
                        coefficient=get(native.base+0x19ba8c0+4*coef, "f")[0], impulse=get(props, "f")[0]))
                    if self.callbacks:
                        restitution = (0, 1, 10, 25, 38)[(k+j)%5]
                        put(props+17, "B", restitution)
                        points[-1]["restitution"] = restitution
                spec["patches"].append(dict(owner=owner, priority=priority, height=(0, .125, -.25)[k%3],
                    manifold=get(atom+16, "HHf4H4f"), points=points))
                patches.append((atom,count))
            self.patches.append(patches)

        def place(u, at, size, _):
            i = self.states.index(u.reg_read(x.UC_X86_REG_R9)-0x5000)
            for (p, _), patch in zip(self.patches[i], self.specs[i]["patches"]):
                a = self.states[i]+0x1000+0x300*patch["owner"]
                origin = get(a+0x1a0, "3f")
                for j, point in enumerate(patch["points"]):
                    v = p+48+32*j
                    put(v, "4f", *(a+b for a,b in zip(origin, point["offset"])), 0)
                    put(v+16, "4f", 0, 0, 1, get(v+8, "f")[0]-patch["height"])
        at = native.base+0xb889c0
        stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, place, begin=at, end=at))


class CallbackRegistration(ContactRegistration):
    """Run B8D310 on new points and retained full-manifold callbacks.
    Record world and body observers without changing the responses."""
    callbacks = True

    def __init__(self, native, wrappers, get, stack, seed, hinges):
        super().__init__(native, wrappers, get, stack, seed, hinges)
        u, put, world = native.u, native.movement.put, self.physics
        put(world+0x2280, "Q", world+0x3000)
        put(world+0x3070, "f", 1)
        vt, stub = world+0x3300, world+0x3340
        put(vt, "Q", stub)
        u.mem_write(stub, b"\xc3")
        for j in range(4):
            put(world+0x3400+16*j, "Q", vt)
        put(world+0x258, "QI", world+0x3500, 3)
        put(world+0x3500, "3Q", world+0x3400, 0, world+0x3410)
        put(world+0x3520, "2Q", world+0x3420, world+0x3430)
        lookup = {}
        for i,s in enumerate(self.states):
            for h,(p,count) in enumerate(self.patches[i]):
                for j in range(count):
                    lookup[p+48+32*j] = (i,h,j)
        current = None
        def watch(u, at, size, _):
            nonlocal current
            if at == native.base+0xb889c0:
                i = self.states.index(u.reg_read(x.UC_X86_REG_R9)-0x5000)
                current = dict(slot=i, calls=[], fresh=[], requests=[], prepared=[])
                self.passes[-1].setdefault("callbacks", []).append(current)
                for h,(p,count) in enumerate(self.patches[i]):
                    patch = self.specs[i]["patches"][h]
                    body = self.states[i]+0x1000+0x300*patch["owner"]
                    put(body+0x290, "QH", world+0x3520, 1)
                    put(self.states[i]+0x8290, "QH", world+0x3528, 1)
                    mask = 0
                    for j in range(count):
                        props = p+48+32*(count+j)
                        assert not get(props+19, "B")[0] & 1
                        if self.step == 0 or (self.step+seed+i+h+j)%7 == 0:
                            mask |= 1 << j
                            put(props+19, "B", get(props+19, "B")[0] | 1)
                    current["fresh"].append(mask)
                    entry = get(p-0x100+0x60)[0]
                    assert not get(entry+0x22, "B")[0] & 9
                    request = int(bool(mask)) | (8 if (self.step+i+h+seed)%3 else 0)
                    put(entry+0x22, "B", request)
                    current["requests"].append(request)
            elif at == stub:
                event = u.reg_read(x.UC_X86_REG_RDX)
                listener = (u.reg_read(x.UC_X86_REG_RCX)-world-0x3400)//16
                i,h,j = lookup[get(event+40)[0]]
                assert i == current["slot"] and get(event+32, "I") == (2,)
                speed = get(event+64)[0]
                current["calls"].append([h,j,listener,get(event, "I")[0],*get(event+56,"3B"),
                    get(speed,"f")[0] if speed else None])
            else:
                p = u.reg_read(x.UC_X86_REG_RCX)
                i,h,_ = lookup[p+48]
                count = self.patches[i][h][1]
                assert not get(get(p-0x100+0x60)[0]+0x22, "B")[0] & 9
                current["prepared"].append([h,[get(p+48+32*(count+j), "2f11xB4xf") for j in range(count)]])
        for at in (native.base+0xb889c0, stub, native.base+0xc243c0):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, watch, begin=at, end=at))


class LimitedRegistration(CallbackRegistration):
    """Interleave immediate point reports and mixed socket/point batches."""
    def __init__(self, native, wrappers, get, stack, seed, hinges):
        super().__init__(native, wrappers, get, stack, seed, hinges)
        u, put, world = native.u, native.movement.put, self.physics
        threshold = (0, .25, 1, 4)[seed%4]
        put(world+0x3070, "f", threshold)
        table, stub = world+0x3800, world+0x3900
        put(table+8, "Q", stub)
        u.mem_write(stub, b"\xc3")
        for i in range(2):
            put(world+0x3600+16*i, "Q", table)
        put(world+0x268, "QI", world+0x3740, 4)
        put(world+0x3740, "4Q", world+0x3600, 0, world+0x3610, world+0x3610)
        ids = {}
        for i, (s, spec) in enumerate(zip(self.states, self.specs)):
            spec["solver"]["impact"] = threshold
            put(s+0x8160, "B", 5)
            for j, entry in enumerate(spec["constraints"]):
                c = s+0x3000+j*0x500
                ids[c] = (i,j)
                bound = (.125, 1, 3, 10)[(seed+i+j)%4]
                put(c+(0x200 if j == self.hinge else 0x270), "f", bound)
                entry["bound"] = bound
            for h,(p,count) in enumerate(self.patches[i]):
                c = p-0x100
                ids[c] = (i,h)
                put(c+0x228, "Q", native.base+0x19f6090)
                put(c+0x260, "Q", c)
                patch = spec["patches"][h]
                patch["properties"] = p+48+32*count
                for j,point in enumerate(patch["points"]):
                    k = seed+3*i+5*h+j
                    cap = (1, 24, 40, 53, 65, 78)[k%6]
                    if j == 0 and count > 1 and patch["points"][1]["paired"] and (seed+i)%4 < 2:
                        cap = 0
                    point["cap"] = cap
                    point["restitution"] = (38, 39, 64, 96, 128)[k%5]
                    put(patch["properties"]+32*j+17, "BB", point["restitution"], cap)

        def watch(u, at, size, _):
            row = self.passes[-1]["callbacks"][-1]
            reg = u.reg_read
            if at == native.base+0xb889c0:
                # Change selected first-point caps after the pair has
                # survived initial processing, including on retained points.
                for h,patch in enumerate(self.specs[row["slot"]]["patches"]):
                    if patch["points"][0]["cap"] == 0 and self.step >= 10 and seed%3:
                        put(patch["properties"]+18,"B",78)
                        row.setdefault("caps",[]).append([h,78])
                return
            if at == native.base+0xb8ac70:
                row["impacts"] = row.get("impacts",0)+1
                return
            listener = (reg(x.UC_X86_REG_RCX)-world-0x3600)//16
            batch = []
            for k in range(reg(x.UC_X86_REG_R8D)):
                flag, c, props = get(reg(x.UC_X86_REG_RDX)+32*k, "I4xQQ")
                i,j = ids[c]
                assert i == row["slot"] and flag in (0,0x10000,0x10001)
                if flag:
                    patch = self.specs[i]["patches"][j]
                    index, remainder = divmod(props-patch["properties"],32)
                    assert not remainder and 0 <= index < len(patch["points"])
                else:
                    assert not props
                    index = -1
                batch.append([flag,j,index])
            row.setdefault("breaches",[]).append([len(row["calls"]),listener,batch])
        for at in (stub,native.base+0xb8ac70,native.base+0xb889c0):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, watch, begin=at, end=at))


class MovingRegistration(LimitedRegistration):
    """Keep the supplied contacts and master lists of limitedSupport,
    but use a moving third body in this island instead of accumulator zero."""
    def __init__(self, native, wrappers, get, stack, seed, hinges):
        super().__init__(native, wrappers, get, stack, seed, hinges)
        u, put = native.u, native.movement.put
        for i,(s,spec) in enumerate(zip(self.states,self.specs)):
            owners = {p["owner"] for p in spec["patches"]}
            others = [j for j in range(4) if j not in owners]
            for h,(p,_) in enumerate(self.patches[i]):
                partner = others[(seed+i+h*(seed%2))%2]
                spec["patches"][h]["partner"] = partner
                body = s+0x1000+0x300*partner
                c = p-0x100
                put(c+0x30,"Q",body)
                put(get(c+0x60)[0]+16,"Q",body)
                put(body+0x290,"QH",self.physics+0x3528,1)
        def watch(u,at,size,_):
            row = self.passes[-1]["callbacks"][-1]
            if at == native.base+0xb8ac70:
                body = u.reg_read(x.UC_X86_REG_R9)
                other,a,b = get(u.reg_read(x.UC_X86_REG_RSP)+40,"3Q")
                s = self.states[row["slot"]]
                self.pair = ((body,a),(other,b))
                assert a != b and all(v in range(s+0x1000,s+0x1c00,0x300) for v,q in self.pair)
            else:
                row.setdefault("pairs",[]).append([
                    get(v+0x230,"3f4x3f")+get(q+16,"3f4x3f") for v,q in self.pair])
        for at in (native.base+0xb8ac70,native.base+0xb8b03a):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))


class ReportRegistration(JointRegistration):
    """Observe impulse-limit callbacks per island and pivot violations
    drained by the world after both solves. Include partially full queues."""
    def __init__(self, native, wrappers, get, stack, seed, hinges):
        super().__init__(native, wrappers, get, stack, seed, hinges)
        u, put, world = native.u, native.movement.put, self.physics
        threshold = (0, .0001, .01, .1, 1, 100)[seed%6]
        put(world+0x3e8, "f", threshold)
        ids = {}
        for i, (s, spec) in enumerate(zip(self.states, self.specs)):
            for j, entry in enumerate(spec["constraints"]):
                c = s+0x3000+j*0x500
                ids[c] = i*3+j
                bound = (None, .015625, 2, 0, 300, .5)[(i+j+seed)%6]
                if bound is not None:
                    put(c+(0x200 if j == self.hinge else 0x270), "f", bound)
                entry["bound"] = bound
        queue = world+0x3100
        put(world+0x288, "Q", queue)
        initial = (0, 125, 126, 127, 128, 129)[seed%6]
        self.specs[0]["reports"] = dict(initial=initial, threshold=get(world+0x3e8, "f")[0])
        vtable = world+0x3800
        put(vtable+8, "Q", world+0x3900)
        put(vtable+32, "Q", world+0x3910)
        for i in range(3):
            put(world+0x3600+i*16, "Q", vtable)
        for start, offset in ((0x1d8, 0x3700), (0x268, 0x3740)):
            put(world+start, "QI", world+offset, 5)
            put(world+offset, "5Q", world+0x3600, 0, world+0x3610, world+0x3600, world+0x3620)

        def watch(u, at, size, _):
            nonlocal initial
            if at == native.base+0x104b051:
                # 104B047 clears the count. Model earlier constraints on
                # the first positive step by seeding the slots after it.
                assert get(queue, "I") == (0,)
                put(queue, "I", initial)
                for j in range(min(128, initial)):
                    put(queue+8+j*8, "Q", list(ids)[j%6])
                initial = 0
                return
            if at == native.base+0xb5c350:
                if get(u.reg_read(x.UC_X86_REG_RSP))[0] == native.base+0x10d437a:
                    assert get(queue, "I") == (0,)
                else:
                    self.passes[-1]["queued"] = get(queue, "I")[0]
                return
            if at == native.base+0x104b056:
                assert get(queue, "I") == (0,)
                return
            row = self.passes[-1]
            index = (u.reg_read(x.UC_X86_REG_RCX)-world-0x3600)//16
            p = u.reg_read(x.UC_X86_REG_RDX)
            if at == world+0x3900:
                batch = []
                for j in range(u.reg_read(x.UC_X86_REG_R8D)):
                    flag, constraint, contact = get(p+32*j, "I4xQQ")
                    assert not flag and not contact
                    batch.append(ids[constraint])
                row.setdefault("reports", []).append([index, batch])
            else:
                row.setdefault("reports", []).append([index, ids[p]])
        for at in (world+0x3900, world+0x3910):
            u.mem_write(at, b"\xc3")
        for at in (world+0x3900, world+0x3910, native.base+0xb5c350, native.base+0x104b051, native.base+0x104b056):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, watch, begin=at, end=at))
