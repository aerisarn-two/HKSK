"""Compile text with AE 60024, evaluate through 60025 and hkbExpressionCondition."""
import math
import random
import re
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_machine import HEAP, STUB
from native_tracks import CONTEXT, IDENTITY, Tracks
from native_movement import bits, unary_float


NAMES, SOURCE, CONDITION = 0x900000, 0x901000, 0x902000
RESULT, WORDS, INFO = 0x903000, 0x903100, 0x903200
GRAPH = 0x131000
GUARDS = ("0", "1", "state == 0", "state != 0", "cond(state, state - 1, 0)", "state == 2 || 0")


def imports(native):
    """CRT string and math imports, in addition to the ones used by Movement."""
    u = native.u
    u.mem_map(NAMES, 0x4000)
    native.movement.put(native.base + 0x20bce00, "Q", STUB + 64)

    def text(ptr):
        return bytes(u.mem_read(ptr, 512)).split(b"\0", 1)[0]

    def crt(u, address, size, iat):
        ptr = u.reg_read(x.UC_X86_REG_RCX)
        if iat == 0x17c8a40:
            at = text(ptr).find(text(u.reg_read(x.UC_X86_REG_RDX)))
            u.reg_write(x.UC_X86_REG_RAX, 0 if at < 0 else ptr + at)
        elif iat == 0x17c8c90:
            number, = struct.unpack("<Q", struct.pack("<d", float(text(ptr))))
            u.reg_write(x.UC_X86_REG_XMM0, number)
        elif iat == 0x17c8de8:
            unary_float(u, address, size, math.acos)
        else:
            a, b = [struct.unpack("<f", struct.pack("<I", u.reg_read(reg) & 0xffffffff))[0]
                    for reg in (x.UC_X86_REG_XMM0, x.UC_X86_REG_XMM1)]
            u.reg_write(x.UC_X86_REG_XMM0, bits(math.pow(a, b)))

    for i, iat in enumerate((0x17c8a40, 0x17c8c90, 0x17c8de8, 0x17c8e88)):
        addr = 0x120500 + i*16
        native.movement.put(native.base + iat, "Q", addr)
        u.mem_write(addr, b"\xc3")
        u.hook_add(UC_HOOK_CODE, crt, iat, begin=addr, end=addr)


def compile_condition(native, source, variables, address=CONDITION):
    """59511 constructs both name maps and a compiled expression set."""
    u, put = native.u, native.movement.put
    tracks = Tracks(native, [IDENTITY])
    tracks.graph([])
    put(CONTEXT + 8, "Q", GRAPH)
    put(GRAPH + 0x88, "Q", INFO)
    put(INFO + 0x78, "Q", NAMES)
    assert len(variables) < 32
    put(NAMES + 0x30, "QII", NAMES + 0x80, len(variables), len(variables))
    for i, name in enumerate(variables):
        raw = name.encode("ascii")
        assert len(raw) < 64
        ptr = NAMES + 0x800 + i*64
        u.mem_write(ptr, raw + b"\0")
        put(NAMES + 0x80 + i*8, "Q", ptr)
    raw = source.encode("ascii")
    assert len(raw) < (512 if address == CONDITION else 224)
    source_ptr = SOURCE if address == CONDITION else address + 32
    u.mem_write(source_ptr, raw + b"\0")
    put(address, "Q8xQQ", native.base + 0x19ddbb0, source_ptr, 0)
    try:
        native.call(0xb00f90, address, CONTEXT, limit=5000000)
    except RuntimeError as err:
        raise RuntimeError(source) from err
    compiled, = struct.unpack("<Q", u.mem_read(address + 24, 8))
    tokens, count = struct.unpack("<QI", u.mem_read(compiled + 16, 12))
    assert 0 <= count <= 128, source
    for _, kind, op in struct.iter_unpack("<fBB2x", u.mem_read(tokens, count*8)):
        if kind == 1:
            native.operators.add(op)
    return compiled, count


def guards(native):
    imports(native)
    native.operators = set()
    native.conditions = []
    native.movement.put(STUB + 32, "Q", HEAP)
    for i, text in enumerate(GUARDS):
        address = CONDITION + 0x200 + 0x100*i
        _, count = compile_condition(native, text, ["state"], address)
        assert 0 < count <= 128
        native.conditions.append(address)
    # Keep the compiled streams alive across all scratch resets.
    return struct.unpack("<Q", native.u.mem_read(STUB + 32, 8))[0]


def evaluate(native, source, variables, types, inputs, stock=False):
    u, put = native.u, native.movement.put
    put(STUB + 32, "Q", native.machine_scratch)
    compiled, count = compile_condition(native, source, variables)
    if not count:
        native.call(0xb00f20, CONDITION, CONTEXT)
        assert stock and not u.reg_read(x.UC_X86_REG_AL), source
        return dict(text=source, stock=True, rejected=True)
    put(GRAPH + 0x78, "Q", RESULT + 16)
    put(INFO + 0x20, "QII", INFO + 0x80, len(types), len(types))
    put(GRAPH + 0xd8, "Q", WORDS)
    put(WORDS + 0x10, "QII", WORDS + 0x40, len(types), len(types))
    for i, kind in enumerate(types):
        put(INFO + 0x84 + 6*i, "B", kind)
    rows = []
    for i, values in enumerate(inputs):
        assert len(values) == len(types)
        for j, (kind, val) in enumerate(zip(types, values)):
            put(WORDS + 0x40 + j*4, "f" if kind == 4 else "i", val)
        seed = (0, 1, 0xffffffff, 59336)[i % 4]
        put(RESULT + 20, "I", seed)
        native.call(0xb206b0, compiled, CONTEXT, 0, RESULT)
        assert u.reg_read(x.UC_X86_REG_AL), source
        result, after = struct.unpack("<i16xI", u.mem_read(RESULT, 24))
        put(RESULT + 20, "I", seed)
        native.call(0xb00f20, CONDITION, CONTEXT)
        assert struct.unpack("<I", u.mem_read(RESULT + 20, 4))[0] == after
        rows.append([values, result, u.reg_read(x.UC_X86_REG_AL), seed, after])
    return dict(text=source, names=variables, types=types, rows=rows, stock=stock)


def corpus(archive):
    """Extract unique condition and modifier strings, following HKX fixups."""
    from reference_audit import inspect, members, payload
    sources = {}
    with archive.open("rb") as stream:
        for name, entry in list(members(stream)):
            if not name.endswith(".hkx"):
                continue
            data = payload(stream, *entry)
            if b"hkbExpression" not in data:
                continue
            base, objects, links = inspect(data)
            for src, kind in objects.items():
                if kind == "hkbExpressionDataArray":
                    count, = struct.unpack_from("<I", data, base + src + 24)
                    slots = [links[src + 16] + i*24 for i in range(count)]
                elif kind == "hkbExpressionCondition":
                    slots = [src + 16]
                else:
                    continue
                for slot in slots:
                    if slot in links:
                        pos = base + links[slot]
                        key = kind, data[pos:data.index(0, pos)].decode("ascii")
                        mode = data[base + slot + 16] if kind == "hkbExpressionDataArray" else 0
                        sources.setdefault(key, set()).add(mode)
    assert sum(kind == "hkbExpressionCondition" for kind, _ in sources) == 93
    assert len(sources) == 359
    return dict(sorted(sources.items()))


def vectors(native, archive=None):
    native.operators.clear()
    rng = random.Random(60025)
    inputs = [[a, b, c] for a in (-360, -3.75, -1, 0, .125, 1, 99.999, 100, 180)
              for b, c in ((-2.5, 0), (0, 1), (1, -1), (3.25, .75))]
    inputs += [[rng.uniform(-20, 20) for _ in range(3)] for _ in range(24)]
    sources = ["a " + op + " b" for op in "+ - * / % == != > >= < <= && ||".split()]
    sources += [f"{fn}(a)" for fn in ("sin cos acos asin sqrt fabs ceil floor sqrtInverse "
                "deg2rad rad2deg cosd sind acosd asind sign").split()]
    sources += ["+a", "-a", "!a", "rand01()", "randRange(a,b)", "pow(fabs(a)+1, 2)",
                "max(a,b)", "min(a,b)", "atan2(a,b)", "atan2d(a,b)", "clamp(a,b,c)",
                "lerp(a,b,c)", "clerp(a,b,c,-180,180)", "cond(a,b,c)",
                "cond(a,rand01(),randRange(b,c))", "a || rand01()", "a && rand01()",
                "cond((a < 100), 0, 1)", "a > b && c", "a || b && c", "a == b < c",
                "a + b * c", "a - b - c", "!!a", "!(a/b)", "(a/b)==c", "(a/b)!=c",
                "cond(a/b,b,c)", "max(a/b,c)", "min(a/b,c)", "clamp(a/b,b,c)"]
    for source in sources:
        # Native idiv faults if truncation makes the divisor zero.
        rows = [v for v in inputs if source != "a % b" or int(v[1])]
        yield evaluate(native, source, ["a", "b", "c"], [4]*3, rows)
    for kind in range(5):
        yield evaluate(native, "a", ["a"], [kind], [[n] for n in
                       (-2147483648, -32769, -257, -128, -1, 0, 1, 127, 128, 255, 32768, 2147483647)])
    assert native.operators == set(range(1, 44)), native.operators
    if archive:
        rejected = 0
        native.expression_sources = corpus(archive)
        for kind, text in native.expression_sources:
            source = text.strip()
            if kind == "hkbExpressionDataArray":
                source, = re.findall(r"^[\w.]+\s*(?:=|if\b)\s*(.+)$", source)
            variables = sorted(set(re.findall(r"\b[A-Za-z_]\w*\b", source)) -
                               {"cond", "clamp", "max", "min", "cos", "sind", "fabs"})
            rows = [[v]*len(variables) for v in (0, 1, -1, .5, 100)]
            rows += [[rng.uniform(-2, 2) for _ in variables] for _ in range(5)]
            test = evaluate(native, source, variables, [4]*len(variables), rows, True)
            if test.get("rejected"):
                assert kind == "hkbExpressionCondition" and "staggerMagnitude > .3 , < .7" in source
                rejected += 1
            yield test
        assert rejected == 1
