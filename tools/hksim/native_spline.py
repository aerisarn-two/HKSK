"""AE sampleTracks against the original spline blocks, including float tracks."""
import base64
import json
import struct

from unicorn import x86_const as x

from native_movement import f32
from reference_audit import inspect, members, payload


def samples(native, archive, stream):
    u, base = native.u, native.base
    arena, out, floats, data = 0x1000000, 0x1004000, 0x1008000, 0x1010000
    gs = u.reg_read(x.UC_X86_REG_GS_BASE)
    u.mem_map(arena, 0x110000)
    u.mem_map(base + 0x3272000, 4096)
    u.mem_map(base + 0x369a000, 4096)
    # Win64 TLS slot 0, with the C5382B function-local scale initialized.
    u.reg_write(x.UC_X86_REG_GS_BASE, arena)
    u.mem_write(arena + 0x58, struct.pack("<QQ", arena + 0x60, arena))
    u.mem_write(base + 0x3272f84, bytes(u.mem_read(base + 0x1a162c8, 4)))
    count = 0
    try:
        with archive.open("rb") as source:
            for name, entry in list(members(source)):
                if not name.endswith(".hkx"):
                    continue
                raw = payload(source, *entry)
                if b"hkaSplineCompressedAnimation" not in raw:
                    continue
                start, objects, links = inspect(raw)
                for i, kind in objects.items():
                    if kind != "hkaSplineCompressedAnimation":
                        continue
                    body = bytearray(raw[start:])
                    assert len(body) <= 0x100000
                    struct.pack_into("<Q", body, i, base + 0x1a0bb88)
                    for field in (88, 104, 152):
                        struct.pack_into("<Q", body, i+field, data + links[i+field])
                    duration, bones, curves = struct.unpack_from("<fII", body, i+20)
                    frames, blocks, width = struct.unpack_from("<III", body, i+56)
                    assert 0 < bones <= 256 and curves <= 256
                    u.mem_write(data, bytes(body))
                    times = [0, duration]
                    for block in range(blocks):
                        first = (width-1)*block
                        length = min(width-1, frames-1-first)
                        times.append(f32(duration * (first + .3712345*length) / (frames-1)))
                        if block:
                            times.extend(f32(duration * (first + delta) / (frames-1))
                                         for delta in (-.001, 0, .001))
                    rows = []
                    for t in times:
                        u.mem_write(native.stack+40, struct.pack("<Q", floats))
                        u.mem_write(out, b"\x55" * (48*bones))
                        u.mem_write(floats, b"\x55" * (4*curves))
                        native.call(0xc4ca00, data+i, r8=out, r9=floats, xmm1=t, limit=2000 + 3000*(bones+curves))
                        result = u.mem_read(out, 48*bones) + u.mem_read(floats, 4*curves)
                        rows.append([t, base64.b64encode(result).decode()])
                    stream.write(json.dumps([name, base64.b64encode(raw).decode(), rows]).encode()+b"\n")
                    count += 1
        assert count == 6126, count
    finally:
        u.reg_write(x.UC_X86_REG_GS_BASE, gs)
        u.mem_unmap(base + 0x369a000, 4096)
        u.mem_unmap(base + 0x3272000, 4096)
        u.mem_unmap(arena, 0x110000)
