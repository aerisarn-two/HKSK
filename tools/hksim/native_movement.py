"""AE 32703 from successful clip collection to just before array cleanup."""
import math
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x


MANAGER, PROJECT, ACTOR, RESULT = 0x600000, 0x600200, 0x600400, 0x600600
ENTRIES, BUCKETS, CLIPS, BLOCKS = 0x600800, 0x600a00, 0x600c00, 0x600e00
DATA = 0x601000
SP = 0x10f000
BP = SP + 0x100


def f32(v):
    return struct.unpack("<f", struct.pack("<f", v))[0]


def bits(v):
    return struct.unpack("<I", struct.pack("<f", v))[0]


def unary_float(u, address, size, function):
    value, = struct.unpack("<f", struct.pack("<I", u.reg_read(x.UC_X86_REG_XMM0) & 0xffffffff))
    u.reg_write(x.UC_X86_REG_XMM0, bits(function(value)))


class Movement:
    def __init__(self, native):
        self.u = u = native.u
        self.base = base = native.base
        u.mem_map(MANAGER, 0x21000)
        # api-ms-win-crt-math imports for Euler and reference-frame rotation.
        for i, (iat, function) in enumerate(((0x17c8da8, math.asin), (0x17c8eb0, math.cos), (0x17c8ec0, math.sin))):
            stub = 0x120100 + i*16
            self.put(base + iat, "Q", stub)
            u.mem_write(stub, b"\xc3")
            u.hook_add(UC_HOOK_CODE, unary_float, function, begin=stub, end=stub)
        # One-bucket pointer tables; use the game's lookups, signed movement
        # indices, reference counts and chained collision handling.
        self.put(base + 0x31e09f0, "Q", MANAGER)
        self.put(MANAGER + 0x1c, "I", 1)
        self.put(MANAGER + 0x38, "Q", MANAGER + 0x80)
        self.put(MANAGER + 0x80, "QQQ", MANAGER + 0x100, PROJECT, 1)
        self.put(PROJECT, "I", 1)
        self.put(PROJECT + 0x14, "I", 1)
        self.put(PROJECT + 0x20, "Q", 1)
        self.put(PROJECT + 0x30, "QQ", BUCKETS, BLOCKS)

    def put(self, address, fmt, *values):
        self.u.mem_write(address, struct.pack("<" + fmt, *values))

    def load(self, curves):
        assert 1 <= len(curves) <= 8
        self.put(PROJECT + 0x48, "I", len(curves))
        data = DATA
        for i, curve in enumerate(curves):
            desc = CLIPS + i*32
            self.put(BUCKETS + i*24, "QQQ", desc, desc, BUCKETS + (i+1)*24 if i+1 < len(curves) else 1)
            self.put(desc + 4, "h", i)
            for j, field in enumerate(("xyz", "wxyz")):
                values = curve[field]
                times = curve.get(field + "Times", curve.get("times"))
                assert len(values) == len(times)
                self.put(BLOCKS + 40*i + 16*j, "QII", data | int(curve["origin"]), len(times), len(times))
                raw = b"".join(struct.pack("<" + "f"*(3+j), *v) for v in values)
                raw += struct.pack("<" + "e"*len(times), *map(f32, times))
                assert data + len(raw) <= DATA + 0x20000
                self.u.mem_write(data, raw)
                data += (len(raw) + 15) & ~15

    def step(self, entries, dt, scale):
        assert len(entries) <= 8
        for i, (index, time, speed, weight, mirror) in enumerate(entries):
            self.put(ENTRIES + 32*i, "QffffB", CLIPS + index*32, speed, weight, weight, time, mirror)
        return self.consume(ENTRIES, len(entries), dt, scale)

    def consume(self, address, count, dt, scale):
        u = self.u
        self.put(SP + 0x78, "Q", address)
        self.put(BP - 0x78, "I", count)
        self.put(BP + 0xe0, "Q", MANAGER + 0x100)
        self.put(ACTOR + 0x98, "H", scale)
        self.put(RESULT + 24, "B", 0)
        for reg, value in ((x.UC_X86_REG_RSP, SP), (x.UC_X86_REG_RBP, BP), (x.UC_X86_REG_RBX, 0),
                           (x.UC_X86_REG_R12, 0), (x.UC_X86_REG_R13, ACTOR), (x.UC_X86_REG_R14, RESULT + 24),
                           (x.UC_X86_REG_RDI, RESULT), (x.UC_X86_REG_RSI, RESULT + 12),
                           (x.UC_X86_REG_XMM14, bits(dt))):
            u.reg_write(reg, value)
        end = self.base + 0x548c92
        u.emu_start(self.base + 0x5487fd, end, count=500000)
        assert u.reg_read(x.UC_X86_REG_RIP) == end and u.reg_read(x.UC_X86_REG_RSP) == SP
        assert self.u.mem_read(PROJECT, 4) == b"\x01\x00\x00\x00"
        return [u.reg_read(x.UC_X86_REG_R12B), *struct.unpack("<6f", u.mem_read(RESULT, 24))]

    def vectors(self):
        curves = []
        for i, axis in enumerate(((0, 0, 1), (.6, .8, 0), (0, -.8, .6))):
            angles = [.11, .38, 1.06, 2.1, 2.83]
            curves.append(dict(times=[(k+1)*.23333 for k in range(5)], origin=i != 1,
                               xyz=[[k*.6, i-k*k*.1, .2*k] for k in range(5)],
                               wxyz=[[math.cos(a), *(v*math.sin(a) for v in axis)] for a in angles]))
        self.load(curves)
        rows = []
        for i in range(96):
            dt = (1/30, .117, .55, 1.25)[i % 4]
            scale = (70, 100, 145)[i % 3]
            entries = [[(i+j) % 3, (i*7+j*3) % 37 / 29, (1, .35, 1.7)[j % 3],
                        (0, .17, .67, 1)[(i+j) % 4], (i//3+j) % 2] for j in range(1+i % 5)]
            if i % 7 == 0:
                entries[0][0] = 7  # absent from the project's table
            rows.append(dict(entries=entries, dt=dt, scale=scale, result=self.step(entries, dt, scale)))
        return dict(curves=curves, rows=rows)


def tweener_inputs(native, movement):
    native.movement.load(movement["curves"])
    eps = 2**-23
    patterns = ((1, 1), (eps, 0), (1, eps), (1-eps, 1-eps), (1-eps, 1-2*eps),
                (eps/2, 0), (1, .5), (0, 1), (.5, eps/2))
    for i in range(576):
        pitch = (0, eps/2, -eps, .0001, .0001220703125, -.8, .21, .65)[i % 8]
        row = movement["rows"][i % len(movement["rows"])]
        if i < 288:
            entries = [(j, t, rate, w, w, mirror) for j, t, rate, w, mirror in row["entries"]]
        else:
            pose, weight = patterns[i % len(patterns)]
            entries = [(i//9 % 3, .93, 1, pose, weight, i % 2)]
            if i % 4 == 0:
                entries.append((7 if i % 8 else 0, .73, .5, 1, 0, 0))
        yield dict(start=i % 6 == 0, end=i % 6 == 5, dt=row["dt"], scale=row["scale"],
                   pitch=pitch if i % 13 else None, enabled=i % 17 != 0, apply=i % 11 != 0, entries=entries)


def tweeners(native, inputs, route=None):
    """Run 7AAE50 with native 32703 sampling. Supply handles and the collected
    array, bypassing only construction and destruction of the borrowed entries."""
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1800000
    u.mem_map(arena, 0x3000)
    agent, actor, process, middle, high, controller, frame, output, stub = (
        arena+i for i in (0, 0x400, 0x800, 0xa00, 0xe00, 0x1400, 0x1800, 0x1900, 0x2000))
    setting = base+0x20b8278
    assert struct.unpack("<BQ", u.mem_read(setting, 1)+u.mem_read(setting+8, 8)) == (1, base+0x1931f10)
    u.mem_write(stub, b"\xc3")
    put(agent+16, "Q", agent+0x100)
    put(agent+0x100, "Q", agent+0x120)
    put(agent+0x128, "Q", stub+16)
    u.mem_write(stub+16, b"\xb8\x7b\0\0\0\xc3")
    put(actor+0x1a, "B", 0x3e)
    put(actor+0x28, "I", 10)
    put(actor+0xf8, "Q", process)
    put(process+8, "QQ", middle, high)

    def service(u, at, size, _):
        rva = at-base
        rcx, rdx = u.reg_read(x.UC_X86_REG_RCX), u.reg_read(x.UC_X86_REG_RDX)
        if rva == 0x54875e:
            bp = u.reg_read(x.UC_X86_REG_RBP)
            sp = u.reg_read(x.UC_X86_REG_RSP)
            flag, = struct.unpack("<Q", u.mem_read(bp+0xe0, 8))
            u.reg_write(x.UC_X86_REG_R14, flag)
            put(sp+0x78, "Q", ENTRIES)
            put(bp-0x78, "I", len(entries))
            put(bp+0xe0, "Q", MANAGER+0x100)
            u.reg_write(x.UC_X86_REG_RIP, base+0x5487fd)
            return
        if rva == 0x548c92:
            raw.append((*struct.unpack("<3f", u.mem_read(u.reg_read(x.UC_X86_REG_RDI), 12)),
                        *struct.unpack("<3f", u.mem_read(u.reg_read(x.UC_X86_REG_RSI), 12))))
            retained.append(u.mem_read(u.reg_read(x.UC_X86_REG_R14), 1)[0])
            u.reg_write(x.UC_X86_REG_RIP, base+0x548d00)
            return
        if rva == 0x1e5860:
            assert rcx == 123
            result = actor
        elif rva == 0x687400:
            put(rdx, "I", 123)
            result = rdx
        else:
            assert rva == 0x18ff80 and rcx == agent+0x30
            put(rdx, "Q", actor)
            put(actor+0x28, "I", struct.unpack("<I", u.mem_read(actor+0x28, 4))[0]+1)
            result = 1
        u.reg_write(x.UC_X86_REG_RAX, result)
        u.reg_write(x.UC_X86_REG_RIP, stub)

    hooks = [u.hook_add(UC_HOOK_CODE, service, begin=base+r, end=base+r)
             for r in (0x1e5860, 0x687400, 0x18ff80, 0x54875e, 0x548c92)]
    try:
        for i, row in enumerate(inputs):
            if row["start"]:
                native.call(0x7aab80, agent)
                assert u.mem_read(high+0x46d, 1)[0] == 1
            put(actor+0x204, "I", 256 if row["enabled"] else 0)
            put(setting, "B", row["apply"])
            put(middle+0x250, "Q", controller if row["pitch"] is not None or route else 0)
            put(controller+0x24c, "f", row["pitch"] or 0)
            put(frame+0x1c, "f", row["dt"])
            put(actor+0x98, "H", row["scale"])
            entries = row["entries"]
            assert len(entries) <= 8
            for j, (index, time, speed, pose, weight, mirror) in enumerate(entries):
                put(ENTRIES+32*j, "QffffB", CLIPS+index*32, speed, pose, weight, time, mirror)
            raw, retained = [], []
            if route:
                routed = route(i, row, agent, actor, middle, controller, output)
            else:
                native.call(0x7aae50, agent+0x18, frame, output)
            assert len(raw) == int(row["enabled"])
            state, = struct.unpack("<I", u.mem_read(agent+0x20, 4))
            assert u.mem_read(high+0x46d, 1)[0] == (state == 1)
            values = struct.unpack("<12f", u.mem_read(output, 48))
            if row["end"]:
                native.call(0x7aac20, agent)
                assert u.mem_read(high+0x46d, 1)[0] == 0 and not any(u.mem_read(agent+0x20, 4))
            assert struct.unpack("<I", u.mem_read(actor+0x28, 4)) == (10,)
            yield dict(routed if route else row, raw=raw[0] if raw else [0]*6, state=state,
                       retained=bool(retained and retained[0]), output=values)
    finally:
        for hook in hooks:
            u.hook_del(hook)
        put(setting, "B", 1)
        u.mem_unmap(arena, 0x3000)
