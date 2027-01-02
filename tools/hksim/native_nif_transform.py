"""Verify NiTransformData loading, rotation controls and NiTransformInterpolator samples."""
import argparse
from collections import Counter
import ctypes
import json
from pathlib import Path
import struct
import sys

from unicorn import UC_HOOK_CODE, UC_PROT_EXEC, UC_PROT_READ, x86_const as x
from native_check import PE, bits
from native_nif_float import fixture


def run(exe, rows):
    arena = 0x1900000
    source, storage = arena+0x1000, arena+0x41000
    cursor = storage

    def allocate(length):
        nonlocal cursor
        start = cursor
        cursor += (length+15) & ~15
        assert cursor <= arena+0x100000
        return start

    native, _ = fixture(exe, allocator=allocate)
    pe, u, base, put = PE(exe), native.u, native.base, native.movement.put
    u.mem_map(arena, 0x100000)
    for name, table, slot, method in (("NiTransformData", 0x1a560e8, 24, 0xf70500),
                                      ("NiTransformInterpolator", 0x1a53ea0, 24, 0xf63410),
                                      ("NiTransformInterpolator", 0x1a53ea0, 37, 0xf63840)):
        assert base+table in pe.rtti_vftables(name) and pe.qword(base+table+8*slot) == base+method
    for page in (0xe5000, 0xee5000, 0xf0a000, 0xf6c000, 0xf6d000, 0xf70000, 0xf96000):
        u.mem_map(base+page, 4096, UC_PROT_READ | UC_PROT_EXEC)
        off = pe.va2off(base+page)
        u.mem_write(base+page, pe.d[off:off+4096])
    for mode, ctor, method in ((1, 0xe6cc0, 0xf91a20), (2, 0xe68c0, 0xf8f8c0), (3, 0xe7300, 0xf96400),
                               (4, 0xe5ce0, 0xf6e150), (5, 0xe70a0, 0xf93be0)):
        native.call(ctor)
        assert u.mem_read(base+0x331e0a0+mode*8, 8) == struct.pack("<Q", base+method)

    # F7075A/F70767 check each scale as a double. Classify the exponent
    # directly in the two import stubs, keeping the large key loops native.
    for offset, name, stub, code in (
            (0x17c8e70, "_isnan", arena+512, "660f2ec0 0f9ac0 0fb6c0 c3"),
            (0x17c8e68, "_finite", arena+544, "66480f7ec0 48c1e834 25ff070000 3dff070000 0f95c0 0fb6c0 c3")):
        assert pe.cstr(base+pe.qword(base+offset)+2) == name
        u.mem_write(stub, bytes.fromhex(code))
        put(base+offset, "Q", stub)
    for offset, name, stub in ((0x17c8ec0, "sinf", arena+576), (0x17c8de8, "acosf", arena+592)):
        assert pe.cstr(base+pe.qword(base+offset)+2) == name
        fn = getattr(ctypes.CDLL(None), name)
        fn.argtypes, fn.restype = [ctypes.c_float], ctypes.c_float

        def trig(uc, address, size, unused, fn=fn):
            arg, = struct.unpack("<f", struct.pack("<I", uc.reg_read(x.UC_X86_REG_XMM0) & 0xffffffff))
            uc.reg_write(x.UC_X86_REG_XMM0, bits(fn(arg)))
        put(stub, "B", 0xc3)
        put(base+offset, "Q", stub)
        u.hook_add(UC_HOOK_CODE, trig, begin=stub, end=stub)
    stream, reader = 0x1850000, 0x1850400
    data, node, output = arena, arena+128, arena+256
    put(stream+0x220, "Q", arena+384)
    put(arena+384, "Q", data)
    put(reader+24, "Q", source)
    counts, modes, paths = Counter(), Counter(), set()
    for line in rows:
        row = json.loads(line)
        control = row["path"] == "<control>"
        words = row["words"]
        mode = words[1] if words and words[0] else 0
        if not control:
            paths.add(row["path"])
            modes[mode] += 1
        cursor = storage
        raw = struct.pack(f"<{len(words)}i8ii", *words, *row["pose"], 0 if words else -1)
        assert len(raw) <= storage-source
        u.mem_write(source, raw)
        put(reader+8, "I", 0)
        if words:
            put(data, "QI52x", base+0x1a560e8, 1)
            native.call(0xf70500, data, stream, limit=5000000)
            assert u.mem_read(reader+8, 4) == struct.pack("<I", len(words)*4)
        put(node, "QI4xI60x", base+0x1a53ea0, 1, 0xff7fffff)
        native.call(0xf63410, node, stream)
        assert u.mem_read(reader+8, 4) == struct.pack("<I", len(raw))
        assert u.mem_read(node+56, 8) == struct.pack("<Q", data if words else 0)
        counts["controls" if control else "poses" if not words else "animated"] += 1
        for sample in row["samples"]:
            time, = struct.unpack("<f", struct.pack("<i", sample["time"]))
            native.call(0xf63840, node, r9=output, xmm1=time)
            valid = bool(u.reg_read(x.UC_X86_REG_AL))
            last, = struct.unpack("<i", u.mem_read(node+16, 4))
            value = list(struct.unpack("<8i", u.mem_read(output, 32)))
            indices = list(struct.unpack("<3H", u.mem_read(node+64, 6)))
            if mode == 4:
                xyz, = struct.unpack("<Q", u.mem_read(data+40, 8))
                indices.extend(struct.unpack("<3I", u.mem_read(xyz+72, 12)))
            got = valid, last, value, indices
            expected = tuple(sample[k] for k in ("valid", "last", "value", "indices"))
            assert got == expected, (row["path"], row["block"], mode, time, got, expected)
            assert u.mem_read(node+24, 32) == u.mem_read(output, 32)
            counts["controlSamples" if control else "samples"] += 1
            counts["unset"] += not valid
    assert paths and counts["samples"] and counts["controls"] == 10
    print(json.dumps(dict(scenes=len(paths), counts=counts, rotations=modes)))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    if not __debug__:
        raise RuntimeError("Run without -O: comparison assertions are required.")
    run(parser.parse_args().exe, sys.stdin)
