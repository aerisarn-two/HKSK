"""Compare --sample-nif-bools against Skyrim's NiBoolData and both update methods."""
import argparse
from collections import Counter
import json
from pathlib import Path
import struct
import sys

from unicorn import x86_const as x
from native_nif_float import fixture
from native_movement import f32


def run(exe, rows):
    native, load = fixture(exe)
    u = native.u
    data, node, output, heap = 0x1850600, 0x1850700, 0x1850800, 0x1870000
    counts, paths, targets = Counter(), set(), set()
    for line in rows:
        row = json.loads(line)
        timeline = row["mode"] == "Timeline"
        control = row["path"] == "<control>"
        if not control:
            paths.add(row["path"])
            targets.add((row["path"], row["blend"]))
            counts[row["mode"]] += 1
            counts["keys"] += len(row["keys"])
        load(row, node, data, heap)
        for sample in row["samples"]:
            u.mem_write(output, b"\xfe")
            native.call(0xf76330 if timeline else 0xf75b20, node, r9=output, xmm1=sample["time"])
            valid = bool(u.reg_read(x.UC_X86_REG_AL))
            last, value, index, prev, raw = struct.unpack("<f4xB15xI4xIB", u.mem_read(node+16, 37))
            expected = sample["value"]
            got = valid, u.mem_read(output, 1)[0], last, value, index, prev, raw
            want = (expected is not None, int(bool(expected)), f32(sample["lastTime"]),
                    2 if expected is None else int(expected), sample["index"],
                    sample["previousIndex"], sample["previousRaw"])
            assert got == want, (row["path"], row["block"], row["mode"], sample["time"], got, want)
            counts["controlSamples" if control else "samples"] += 1
            if not control and timeline and row["keys"] and value != raw:
                counts["pulseSamples"] += 1
    assert paths and counts["controlSamples"] == 96
    print(json.dumps(dict(scenes=len(paths), targets=len(targets), counts=counts)))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    if not __debug__:
        raise RuntimeError("Run without -O: comparison assertions are required.")
    run(parser.parse_args().exe, sys.stdin)
