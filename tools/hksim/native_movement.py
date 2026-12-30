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
