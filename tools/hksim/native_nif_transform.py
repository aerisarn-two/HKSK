"""Verify NiTransformData loading, rotation controls and NiTransformInterpolator samples."""
import argparse
from collections import Counter
import ctypes
import json
from pathlib import Path
import struct
import sys

from unicorn import UC_HOOK_CODE, UC_PROT_EXEC, UC_PROT_READ, x86_const as x
from native_check import PE, TLS, bits


def map_transforms(native, pe):
    arena = 0x2a00000
    source = arena+0x1000
    u, base, put = native.u, native.base, native.movement.put
    u.mem_map(arena, 0x41000)
    for name, table, slot, method in (("NiTransformData", 0x1a560e8, 24, 0xf70500),
                                      ("NiTransformInterpolator", 0x1a53ea0, 24, 0xf63410),
                                      ("NiDefaultAVObjectPalette", 0x1a4ab00, 37, 0xf00a70),
                                      ("NiMultiTargetTransformController", 0x1a52718, 39, 0xf5db00),
                                      ("NiBlendTransformInterpolator", 0x1a54ba0, 37, 0xf67d10),
                                      ("NiTransformInterpolator", 0x1a53ea0, 37, 0xf63840)):
        assert base+table in pe.rtti_vftables(name) and pe.qword(base+table+8*slot) == base+method
    for page in (0xe5000, 0xee5000, 0xf0a000, 0xf6c000, 0xf6d000, 0xf70000, 0xf96000,
                 0xf5a000, 0xf00000, 0x1a4a000, 0xf67000):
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
    put(stream+0x220, "Q", arena+384)

    def load(row, node, data):
        put(arena+384, "Q", data)
        put(reader+24, "Q", source)
        words = row["words"]
        raw = struct.pack(f"<{len(words)}i8ii", *words, *row["pose"], 0 if words else -1)
        assert len(raw) <= 0x40000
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
    return load


def transform_visits(native, alloc, load, sequences, source, hierarchy, objects, cleanup, counts):
    """Run F5A540 on the transform subset, then F5DB00 in the real downward pass."""
    u, base, put = native.u, native.base, native.movement.put
    c, root, palette = alloc(96), alloc(512), alloc(80)
    slots, streams = source["targets"], source["streams"]
    blends, pointers = alloc(72*len(slots)), alloc(8*len(slots))
    put(c, "QI4xH", base+0x1a52718, 1, source["flags"])
    put(c+72, "QQH", blends, pointers, len(slots))
    put(root+24, "Q", c)
    saved = {obj["id"]: obj["flags"] for obj in hierarchy["objects"]}
    for obj in source["objects"]:
        index = obj["id"]
        if index not in objects:
            p = objects[index] = alloc(512)
            put(p+0xf4, "I", saved[index])
            u.reg_write(x.UC_X86_REG_RDI, p)
            u.reg_write(x.UC_X86_REG_RSP, native.stack)
            u.emu_start(base+0xee064f, base+0xee066b, count=10)
            assert u.reg_read(x.UC_X86_REG_RIP) == base+0xee066b
        put(objects[index]+72, "13i", *obj["local"])
    # Preallocate blend storage; F5AB97 marks the linked slots as manager controlled.
    capacity = max(2, max(Counter(s["name"] for s in streams).values(), default=0))
    assert capacity < 256
    for i, index in enumerate(slots):
        put(pointers+i*8, "Q", 0 if index is None else objects[index])
        blend = blends+72*i
        put(blend, "QI", base+0x1a54ba0, 1)
        put(blend+24, "6B2xQ", 0, capacity, 0, 255, 128, 128, alloc(32*capacity))
        put(blend+52, "4I", *([0xff7fffff]*4))

    # Fixed-name identities and a one-bucket dictionary are supplied.
    # F00A70 still hashes, follows the links and compares the symbols.
    symbols = {}

    def fixed(name):
        key = name.upper()
        if key not in symbols:
            symbols[key] = alloc(16)
        return symbols[key]

    put(palette, "Q", base+0x1a4ab00)
    put(palette+28, "I", 1)
    put(palette+40, "Q", palette)
    records = alloc(24*len(source["palette"]))
    put(palette+56, "Q", records if source["palette"] else 0)
    for i, (name, index) in enumerate(source["palette"].items()):
        tail = records+24*(i+1) if i+1 < len(source["palette"]) else palette
        put(records+24*i, "QQQ", fixed(name), objects[index], tail)
    kind, curves = alloc(32), {}
    u.mem_write(kind, b"NiTransformController\0")
    for curve in source["curves"]:
        node = curves[curve["block"]] = alloc(80)
        load(curve, node, alloc(64), alloc)
    # Link only these records, preserving each sequence's previous blocks.
    for seq, (sequence, blocks, previous) in sequences.items():
        attached = [s for s in streams if s["sequence"] == seq]
        if not attached:
            continue
        ids = alloc(40*len(attached))
        put(sequence+24, "I4xQQ", len(attached), blocks, ids)
        for i, s in enumerate(attached):
            put(ids+40*i, "Q8xQ", fixed(s["name"]), kind)
            put(blocks+32*i, "Q16xBB", curves.get(s["block"], 0), 255, s["priority"])
        old_gs = u.reg_read(x.UC_X86_REG_GS_BASE)
        u.reg_write(x.UC_X86_REG_GS_BASE, TLS)
        try:
            native.call(0xf5a540, sequence, root, palette, limit=5000000)
        finally:
            u.reg_write(x.UC_X86_REG_GS_BASE, old_gs)
        for i, s in enumerate(attached):
            slot = s["selected"]
            got, = struct.unpack("<Q", u.mem_read(blocks+32*i+16, 8))
            assert got == (0 if slot is None else blends+72*slot), (seq, s, got)
            counts["unresolvedTransforms" if slot is None else "linkedTransforms"] += 1
        put(sequence+24, "I4xQQ", previous+len(attached), blocks-previous*32, 0)
    seen = []

    def sampled(uc, address, size, unused):
        i = uc.reg_read(x.UC_X86_REG_ESI)
        valid = uc.reg_read(x.UC_X86_REG_AL)
        result = struct.unpack("<8i", uc.mem_read(uc.reg_read(x.UC_X86_REG_RSP)+32, 32)) if valid else None
        seen.append((i, uc.mem_read(blends+72*i+26, 1)[0], result))

    cleanup.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, sampled, begin=base+0xf5dc26, end=base+0xf5dc26))

    def visit(step, order):
        if source["controller"] not in order:
            assert not step["visits"]
            return
        seen.clear()
        yield c, 0xf5db00
        for (i, n, result), item in zip(seen, step["visits"], strict=True):
            target = objects[item["target"]]
            assert u.mem_read(pointers+i*8, 8) == struct.pack("<Q", target)
            assert (i, n) == (item["slot"], item["inputs"])
            expected = item["value"]
            assert (result is None) == (expected is None), (step["frame"], item, result)
            if result is not None:
                # F683BA invalidates one word per absent component. The
                # rest of an invalid channel remains scratch in the caller.
                for marker, span in ((0, slice(0, 3)), (4, slice(3, 7)), (7, slice(7, 8))):
                    assert result[marker] == expected[marker], (step["frame"], item, result)
                    if result[marker] != -8388609:
                        assert list(result[span]) == expected[span], (step["frame"], item, result)
                counts["transformWrites"] += 1
                counts["multiTransform"] += n > 1
                counts["negativeScales"] += result[7] < 0 and result[7] != -8388609
            actual = list(struct.unpack("<13i", u.mem_read(target+72, 52)))
            assert actual == item["local"], (step["frame"], item, actual)
            counts["transformVisits"] += 1
    return {source["controller"]: c}, visit


def run(exe, rows):
    from native_nif_float import fixture
    arena = 0x1900000
    data, node, output = arena, arena+128, arena+256

    def allocate(length):
        nonlocal cursor
        start = cursor
        cursor += (length+15) & ~15
        assert cursor <= arena+0x100000
        return start

    native, _ = fixture(exe, allocator=allocate)
    u = native.u
    u.mem_map(arena, 0x100000)
    load = map_transforms(native, PE(exe))
    counts, modes, paths = Counter(), Counter(), set()
    for line in rows:
        row = json.loads(line)
        control = row["path"] == "<control>"
        words = row["words"]
        mode = words[1] if words and words[0] else 0
        if not control:
            paths.add(row["path"])
            modes[mode] += 1
        cursor = arena+4096
        load(row, node, data)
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
