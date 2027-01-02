"""Replay --sample-nif-floats through NiFloatData::LoadBinary and NiFloatInterpolator."""
import argparse
from collections import Counter
import json
from pathlib import Path
import struct
import sys

from unicorn import UC_HOOK_CODE, UC_PROT_EXEC, UC_PROT_READ, x86_const as x
from native_check import Native, PE


def run(exe, rows):
    pe, native = PE(exe), Native(exe)
    u, base, put = native.u, native.base, native.movement.put
    for name, table, slot, method in (("NiFloatData", 0x181fa18, 24, 0xf60960),
                                      ("NiFloatInterpolator", 0x1a53598, 41, 0xf616a0)):
        assert base+table in pe.rtti_vftables(name) and pe.qword(base+table+8*slot) == base+method
    for page in (0xe6000, 0xe7000, 0x2a8000, 0xedc000, 0xf60000, 0xf61000, 0xf6e000,
                 0xf8d000, 0xf8e000, 0xf90000, 0xf92000, 0xf93000, 0xf94000, 0xf98000, 0x1a55000):
        u.mem_map(base+page, 4096, UC_PROT_READ | UC_PROT_EXEC)
        off = pe.va2off(base+page)
        u.mem_write(base+page, pe.d[off:off+4096])
    u.mem_map(base+0x331d000, 0x3000)
    u.mem_map(base+0x369a000, 4096)
    put(base+0x369ac98, "I", 2)
    for ctor, mode, method in ((0xe6b20, 1, 0xf90ca0), (0xe6720, 2, 0xf8e240),
                               (0xe7160, 3, 0xf94550), (0xe6f00, 5, 0xf92dc0)):
        native.call(ctor)
        assert u.mem_read(base+0x331e040+mode*8, 8) == struct.pack("<Q", base+method)

    arena = 0x1850000
    u.mem_map(arena, 0x30000)
    stream, reader, stub, data, node, output, source, heap = (
        arena+i for i in (0, 0x400, 0x500, 0x600, 0x700, 0x800, 0x10000, 0x20000))
    put(stream+0x298, "Q", reader)
    put(reader+16, "Q", stub)
    # NiBinaryStream::Read: all the scalar reads are four bytes. The game
    # advances +8 itself. Use a single bounded allocation for the key array.
    u.mem_write(stub, bytes.fromhex("488b4118 448b4108 428b0400 8902 b804000000 c3"))
    put(reader+24, "Q", source)
    u.mem_write(stub+32, b"\xff\xe0")  # indirect constructor dispatch
    put(base+0x17c93f8, "Q", stub+32)
    u.mem_map(base+0xcde000, 4096)
    u.mem_write(base+0xcde250, b"\xc3")

    def allocate(uc, address, size, unused):
        assert 0 < uc.reg_read(x.UC_X86_REG_RDX) <= 0x10000
        uc.reg_write(x.UC_X86_REG_RAX, heap)

    u.hook_add(UC_HOOK_CODE, allocate, begin=base+0xcde250, end=base+0xcde250)
    counts, modes, paths = Counter(), Counter(), set()
    for line in rows:
        row = json.loads(line)
        mode, keys = row["mode"], row["keys"]
        assert mode in (0, 1, 2, 3, 5) and bool(mode) == bool(keys)
        control = row["path"] == "<control>"
        if not control:
            paths.add(row["path"])
            modes[mode] += 1
        counts["controls" if control else "curves"] += 1
        raw = [len(keys), mode] + [v for k in keys for v in k] if keys else [0]
        assert len(raw) * 4 <= 0x10000
        u.mem_write(source, struct.pack(f"<{len(raw)}i", *raw))
        put(reader+8, "I", 0)
        put(data, "Q32x", base+0x181fa18)
        native.call(0xf60960, data, stream, limit=500000)
        assert struct.unpack("<I", u.mem_read(reader+8, 4))[0] == len(raw)*4
        assert struct.unpack("<I", u.mem_read(data+16, 4))[0] == len(keys)
        put(node, "Q8xI4xi4xQI", base+0x1a53598, 0xff7fffff, row["pose"], data if keys else 0, 0)
        for sample in row["samples"]:
            time, = struct.unpack("<f", struct.pack("<i", sample["time"]))
            put(output, "I", 0xdeadbeef)
            native.call(0xf616a0, node, r9=output, xmm1=time)
            valid = bool(u.reg_read(x.UC_X86_REG_AL))
            last, value, index = struct.unpack("<i4xi12xI", u.mem_read(node+16, 28))
            got = valid, last, value, index
            expected = tuple(sample[k] for k in ("valid", "last", "value", "index"))
            assert got == expected, (row["path"], row["block"], mode, time, got, expected)
            if valid:
                assert u.mem_read(output, 4) == struct.pack("<i", value)
            counts["controlSamples" if control else "samples"] += 1
            if not valid and not control:
                counts["unset"] += 1
    assert paths and counts["controls"] == 5
    print(json.dumps(dict(scenes=len(paths), counts=counts, modes=modes)))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    if not __debug__:
        raise RuntimeError("Run without -O: comparison assertions are required.")
    run(parser.parse_args().exe, sys.stdin)
