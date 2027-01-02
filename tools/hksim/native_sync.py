"""SE BSSynchronizedClipGenerator: native event maps and private child calls."""
from collections import Counter
import json
from pathlib import Path
import struct
import sys

from unicorn import UC_PROT_EXEC, UC_PROT_READ
from native_check import Native, PE
from native_machine import HEAP, STUB, allocator


class Fixture:
    def __init__(self, exe):
        pe = PE(exe)
        n = self.n = Native(exe)
        allocator(n)
        u, base = n.u, n.base
        self.put = n.movement.put
        self.node = 0x1900000
        self.strings = self.node + 0x10000
        u.mem_map(self.node, 0x100000)
        for page in (0x1a02000, 0xbbc000):
            if not any(a <= base+page <= b for a,b,_ in u.mem_regions()):
                u.mem_map(base+page, 4096, UC_PROT_READ | UC_PROT_EXEC)
                off = pe.va2off(base+page)
                u.mem_write(base+page, pe.d[off:off+4096])
        table = base+0x1a02df8
        assert table in pe.rtti_vftables("BSSynchronizedClipGenerator")
        for slot, method in ((4, 0xbb0910), (5, 0xbb0c80), (7, 0xbb0b90), (23, 0xbb11f0)):
            assert pe.qword(table+8*slot) == base+method
        assert pe.cstr(pe.qword(base+0x20c59e8)) == "NPC"
        assert pe.cstr(pe.qword(base+0x20c59f0)) == "PairEnd"
        assert pe.cstr(base+pe.qword(base+0x17c9120)+2) == "strncmp"

    def reset(self, names, prefix):
        node, put, u = self.node, self.put, self.n.u
        put(STUB+32, "Q", HEAP)
        u.mem_write(node, bytes(0x10000))
        put(node, "Q", self.n.base+0x1a02df8)
        cursor = self.strings+0x10000

        def string(s):
            nonlocal cursor
            data = s.encode("ascii")+b"\0"
            ptr = cursor
            cursor += (len(data)+1) & ~1
            assert cursor <= self.strings+0x50000
            u.mem_write(ptr, data)
            return ptr

        put(node+0x58, "Q", 0 if prefix is None else string(prefix))
        assert len(names) <= 4096
        put(self.strings+16, "QII", self.strings+64, len(names), len(names))
        for i, name in enumerate(names):
            put(self.strings+64+8*i, "Q", string(name) | (i&1))

    def get(self, ptr, fmt):
        return struct.unpack("<"+fmt, self.n.u.mem_read(ptr, struct.calcsize("<"+fmt)))

    def symbols(self, count):
        # A nonidentity permutation lets the same two maps exercise
        # both orientations of hkbEventQueue's translation byte.
        ptr = self.node+0x60000
        table, values = ptr+0x10000, ptr+0x100
        self.n.u.mem_write(table, b"\xff"*0x20000)
        self.put(ptr+16, "QIIQII", values, count, count, table, 0, 8191)
        for i in range(count):
            key = (i+3) % count
            self.put(values+i*4, "i", key)
            self.n.call(0xaa6a60, ptr+32, 0, key+1, i)
        return ptr

    def events(self, rows):
        counts = Counter()
        files = set()
        for row in map(json.loads, rows):
            names = row["names"]
            count = len(names)
            self.reset(names, row["prefix"])
            self.n.call(0xbb15e0, self.node, self.strings, limit=50000000)
            address, = self.get(self.node+0x120, "Q")
            table, size, mask = self.get(address, "QIi")
            pairs = dict(self.get(table+i*16, "qq") for i in range(mask+1))
            pairs.pop(-1, None)
            assert len(pairs) == size
            assert [pairs.get(i, -1) for i in range(count)] == row["targets"], (row["path"], row["prefix"], pairs)
            counts["tables"] += 1
            if row["path"] is not None:
                files.add(row["path"])
                counts["stockNodes"] += row["nodes"]
                counts["stockNames"] += count
                counts["stockMappings"] += size
            symbols = self.symbols(count)
            queue, data = self.node+0x800, self.node+0xa0000
            start = count//2
            for case in row["cases"]:
                for inverse in range(2 if case["mapped"] else 1):
                    self.put(queue, "QiiiiQB", data, count, start, start, count,
                             symbols if case["mapped"] else 0, inverse)
                    for i in range(count):
                        self.put(data+24*((start+i)%count), "i4xQQ", i, 100+i, 200+i)
                    self.n.call(0xbb1750, self.node, case["previous"], queue, limit=5000000)
                    head, _, length = self.get(queue+12, "iii")
                    assert length == len(case["output"]), (row["path"], case["previous"], length)
                    for i, (target, source) in enumerate(case["output"]):
                        assert self.get(data+24*((head+i)%count), "i4xQQ") == (target, 100+source, 200+source)
                    counts["queues"] += 1
                    counts["processed"] += count-case["previous"]
                    counts["retained"] += length
        assert counts["tables"]
        counts["stockFiles"] = len(files)
        return counts


if __name__ == "__main__":
    print(json.dumps(Fixture(Path(sys.argv[1])).events(sys.stdin)))
