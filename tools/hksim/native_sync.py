"""SE BSSynchronizedClipGenerator: native event maps and private child calls."""
from collections import Counter
import json
from pathlib import Path
import struct
import sys

from unicorn import UC_HOOK_CODE, UC_PROT_EXEC, UC_PROT_READ, x86_const as x
from native_check import Native, PE, STACK, TLS
from native_machine import HEAP, STUB, allocator
from native_spline import relocate, spline_scope
from native_tracks import Tracks, IDENTITY, CONTEXT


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
        cursor = self.strings+0x40000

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

    def bindings(self, rows):
        # A combined pose can be wider than the default 8 KiB slab.
        # Also relocate the timer stream (+8); C4CD13 writes to it
        # after decoding and before B1D750 scatters the sampled pose.
        self.put(TLS+8, "4Q", TLS+0x9000, 0x8000, TLS+0x1000, TLS+0x9000)
        with spline_scope(self.n):
            return self.check_bindings(rows, Path(sys.argv[3]).resolve())

    def check_bindings(self, rows, meshes):
        counts = Counter()
        n, put, node = self.n, self.put, self.node
        rig, source, animation, child, control, mark, stub = (node+i*512 for i in range(1,8))
        bones, tracks, names = node+0x10000, node+0x20000, node+0x30000
        out = 0x13b000
        marks = []

        def capture(u, pc, length, unused):
            assert u.reg_read(x.UC_X86_REG_RCX) == anim
            assert u.reg_read(x.UC_X86_REG_XMM1) & 0xffffffff == 0
            assert u.reg_read(x.UC_X86_REG_R9D) == 1
            assert self.get(u.reg_read(x.UC_X86_REG_RSP)+40, "Q") == (mark,)
            marks.append(self.get(u.reg_read(x.UC_X86_REG_R8), "H")[0])

        n.u.hook_add(UC_HOOK_CODE, capture, begin=stub, end=stub)
        n.u.hook_add(UC_HOOK_CODE, capture, begin=n.base+0xc4cd50, end=n.base+0xc4cd50)
        for row in map(json.loads, rows):
            counts["nodes"] += row.get("nodes", 0)
            if row.get("missing"):
                counts["missing"] += row["nodes"]
                continue
            self.reset([], row["prefix"])
            prefix, = self.get(node+0x58, "Q")
            cursor = names
            anim, binding = animation, source
            if "asset" in row:
                path = (meshes / row["asset"]).resolve()
                assert path.is_relative_to(meshes)
                binding = relocate(n, path.read_bytes(), 0x1010000, 0x100000)
                anim, = self.get(binding+24, "Q")
                assert self.get(anim+24, "I") == (row["transforms"],)
                assert self.get(binding+40, "I") == (row["original"],)
            for ptr, array, field, stride in ((rig, bones, "bones", 16), (anim, tracks, "tracks", 24)):
                strings = row[field]
                assert len(strings)*stride <= 65536
                put(ptr+40, "QII", array, len(strings), len(strings))
                for i, name in enumerate(strings):
                    raw = (name or "").encode("ascii")+b"\0"
                    put(array+i*stride, "Q", cursor | (i&1))
                    n.u.mem_write(cursor, raw)
                    cursor += (len(raw)+1) & ~1
            assert cursor < self.strings+0x40000
            width, size = row["transforms"], len(row["bones"])
            put(animation, "Q", stub+16)
            put(stub, "B", 0xc3)
            put(stub+16+48, "Q", stub)
            put(animation+24, "I", width)
            put(source+24, "Q8xI", animation, row["original"])
            n.call(0xbbc840, rig, binding, prefix, limit=20000000)
            private = n.u.reg_read(x.UC_X86_REG_RAX)
            obj, array, length = self.get(private+24, "QQI")
            assert obj == anim and length == len(row["trackToBone"]), (row.get("name"), length)
            assert self.get(private+56, "I") == (0,)
            if length:
                assert list(self.get(array, f"{length}h")) == row["trackToBone"], row.get("name")
            counts["bindings"] += 1
            counts["mapWords"] += length
            counts["implicit"] += length == 0
            put(node+0x50, "Q", child)
            put(child+0x88, "Q", control)
            put(control+56, "Q", private)
            marks.clear()
            n.call(0xbb1300, node, 0, mark, limit=500000)
            assert n.u.reg_read(x.UC_X86_REG_AL) == bool(marks)
            assert marks == ([] if row["markTrack"] == -1 else [row["markTrack"]]), row.get("name")
            counts["markSamples"] += len(marks)
            if marks and "asset" in row:
                assert list(self.get(mark, "3i4x7i")) == row["mark"], (row["asset"], row["markTrack"])
                counts["splineMarks"] += 1
            for frame in row.get("frames", []):
                t = Tracks(n, [IDENTITY]*size)
                t.bound_clip(binding, frame["time"], out)
                n.call(0xbfd590, 0x138200, private)
                assert n.u.mem_read(0x138200+0x18, 8) != bytes(8)
                n.offset(0)
                n.call(0xae87d0, 0x138000, CONTEXT, 0, out, limit=1500000)
                output = out+176
                valid = int.from_bytes(n.u.mem_read(output+48*size, 4*(1+size//32)), "little") & ((1 << (size+1))-1)
                if frame.get("rejected"):
                    assert any(valid >> i & 1 and any(w & 0x7f800000 == 0x7f800000
                        for w in self.get(output+48*i, "3i4x7i")) for i in range(size)), row["name"]
                    counts["nonfinite"] += 1
                    continue
                assert valid == sum(1 << i for i in frame["valid"]) | (frame["dense"] << size)
                for i, t in enumerate(frame["output"]):
                    assert list(self.get(output+48*i, "3i4x7i")) == t, (row["name"], i)
                counts["scatters"] += 1
                counts["locals"] += size
                counts["written"] += len(frame["valid"])
        assert counts["bindings"]
        return counts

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
    fixture = Fixture(Path(sys.argv[1]))
    run = {"--bindings": fixture.bindings, "--events": fixture.events}
    print(json.dumps(run[sys.argv[2] if len(sys.argv) > 2 else "--events"](sys.stdin)))
