"""Exercise Skyrim's binary tagfile reader on extracted Havok resources."""
from pathlib import Path
import argparse
import json
import struct

from unicorn import UC_HOOK_CODE, UC_PROT_READ, UC_PROT_WRITE, UC_PROT_EXEC
from unicorn import x86_const as x

from native_check import Native, PE, TLS


class Reader:
    def __init__(self, exe):
        pe = PE(exe)
        self.native = n = Native(exe)
        u, b, put = n.u, n.base, n.movement.put
        assert b+0x1a18de8 in pe.rtti_vftables("hkBinaryTagfileReader")
        assert pe.qword(b+0x1a18de8+24) == b+0xc68420
        assert b+0x1a172e0 in pe.rtti_vftables("hkDataWorldDict")
        assert b+0x1a1b928 in pe.rtti_vftables("hkMemoryStreamReader")
        for start, size in ((0xc5a000, 0xa000), (0xc68000, 0x3000), (0xcba000, 4096),
                            (0xcc0000, 4096), (0x1a17000, 8192)):
            off = pe.va2off(b+start)
            u.mem_map(b+start, size, UC_PROT_READ | UC_PROT_EXEC)
            u.mem_write(b+start, pe.d[off:off+size])
        # Refcount of the shared empty name and single-threaded allocator.
        u.mem_protect(b+0x20c8000, 4096, UC_PROT_READ | UC_PROT_WRITE)
        stub = 0x120500
        u.mem_map(0x2000000, 0x100000)
        u.mem_write(stub, b"\xc3"*8)
        put(stub+64, "6Q", stub, stub+1, stub+2, stub+3, stub+4, stub+5)
        put(b+0x20bce08, "Q", stub+64)
        put(b+0x325a808, "Q", stub+128)
        put(TLS+0x50, "Q", TLS+0x80)
        put(TLS+0x80, "Q", stub+64)

        def allocate(u, address, size, data):
            slot = address-stub
            if slot in (2, 4):
                return
            assert slot in (1, 3, 5)
            param = u.reg_read(x.UC_X86_REG_RDX)
            length = param if slot == 1 else self.read(param if slot == 3 else u.reg_read(x.UC_X86_REG_R9), "I")
            start = self.cursor
            self.cursor += (length+15) & ~15
            assert self.cursor <= 0x2100000
            if slot == 5:
                old = u.reg_read(x.UC_X86_REG_R8D)
                if old:
                    u.mem_write(start, bytes(u.mem_read(param, min(length, old))))
            u.reg_write(x.UC_X86_REG_RAX, start)
        u.hook_add(UC_HOOK_CODE, allocate, begin=stub, end=stub+5)

    def read(self, addr, fmt="Q"):
        return struct.unpack("<"+fmt, self.native.u.mem_read(addr, struct.calcsize("<"+fmt)))[0]

    def load(self, path):
        n = self.native
        world, stream, result, raw = 0x2000000, 0x2000100, 0x2000200, 0x2001000
        data = path.read_bytes()
        assert len(data) < 0x80000
        self.cursor = (raw+len(data)+15) & ~15
        n.u.mem_write(world, bytes(0x100000))
        n.u.mem_write(raw, data)
        n.call(0xc5b870, world)
        n.call(0xcba4d0, stream, raw, len(data), 1)
        n.call(0xc68420, 0, result, stream, world, limit=50000000)
        assert self.read(stream+24, "I") == len(data) and self.read(result)
        return self.snapshot(self.read(result))

    def snapshot(self, root):
        """Walk the completed hkDataWorldDict, independently of the input bytes."""
        q, base = self.read, self.native.base
        seen, schemas = {}, {}

        def text(address):
            if not address:
                return None
            raw = bytes(self.native.u.mem_read(address, 1024))
            assert b"\0" in raw
            return raw.split(b"\0", 1)[0].decode()

        def schema(c):
            if c not in schemas:
                assert q(c) == base+0x1a17618
                fields = dict(schema(q(c+40))[1]) if q(c+40) else {}
                for i in range(q(c+72, "I")):
                    at = q(c+64)+40*i
                    fields[text(q(at))] = q(at+24, "I")
                schemas[c] = text(q(q(c+24)+16)), fields
            return schemas[c]

        def obj(a):
            if not a:
                return None
            if a in seen:
                return {"ref": seen[a]}
            assert q(a) == base+0x1a17680
            seen[a] = len(seen)
            name, fields = schema(q(a+16))
            row = {"type": name, "id": seen[a], "fields": {}}
            for i in range(q(a+32, "I")):
                at = q(a+24)+16*i
                key, value = text(q(at)), q(at+8)
                kind = fields[key]
                if kind & 16:
                    result = array(value, kind-16)
                elif kind in (8, 9):
                    result = obj(value)
                elif kind == 10:
                    result = text(value)
                elif kind == 4:
                    result = [q(value+4*j, "i") for j in range(4)]
                else:
                    assert kind in (1, 2, 3)
                    result = q(at+8, "i")
                row["fields"][key] = result
            return row

        def array(a, kind):
            data, count = q(a+16), q(a+24, "I")
            if kind == 9:
                # hkDataArrayDict stores structs as parallel arrays, even
                # for members omitted from the serialized presence mask.
                assert q(a) == base+0x1a18718
                name, fields = schema(q(a+32))
                rows = [{"type": name, "fields": {}} for _ in range(q(a+40, "I"))]
                for i in range(count):
                    at = data+16*i
                    key = text(q(at))
                    values = array(q(at+8), fields[key])
                    for row, value in zip(rows, values, strict=True):
                        row["fields"][key] = value
                return rows
            if kind == 2:
                assert q(a) == base+0x1a17750 and not data
                data, count = q(a+24), q(a+32, "I")
            if kind in (1, 2, 3):
                fmt = "B" if kind == 1 else "i"
                return [q(data+i*struct.calcsize(fmt), fmt) for i in range(count)]
            if kind in (4, 6):
                width = q(a+40, "I")
                assert width == (kind-3)*4 and count % width == 0
                return [[q(data+4*j, "i") for j in range(i, i+width)] for i in range(0, count, width)]
            assert kind in (8, 10), (hex(q(a)-base), kind)
            return [(obj if kind == 8 else text)(q(data+8*i)) for i in range(count)]

        return obj(root)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    parser.add_argument("meshes", type=Path)
    args = parser.parse_args()
    reader = Reader(args.exe)
    for path in sorted(args.meshes.rglob("*")):
        if path.suffix.lower() not in (".hkt", ".hkx"):
            continue
        with path.open("rb") as stream:
            if stream.read(8) != bytes.fromhex("1e0db0cacefa11d0"):
                continue
        try:
            print(json.dumps(dict(path=str(path.relative_to(args.meshes)), root=reader.load(path))))
        except Exception as exc:
            raise RuntimeError(path) from exc
