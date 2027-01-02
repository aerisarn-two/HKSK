"""Replay --sample-nif-visits through NiAVObject::Update and real downward passes."""
import argparse
from collections import Counter
import json
from pathlib import Path
import struct
import sys

from unicorn import UC_HOOK_CODE, UC_PROT_EXEC, UC_PROT_READ, x86_const as x
from native_check import Native, PE


def prepare(native, pe):
    base, u, put = native.base, native.u, native.movement.put
    for page in (0xee0000, 0xee2000, 0xefc000, 0xf0b000, 0xf99000, 0xfe0000, 0x1570000):
        if any(a <= base+page <= b for a, b, _ in u.mem_regions()):
            continue
        u.mem_map(base+page, 4096, UC_PROT_READ | UC_PROT_EXEC)
        off = pe.va2off(base+page)
        u.mem_write(base+page, pe.d[off:off+4096])
    methods = {
        0xee24d0: "NiNode BSFadeNode NiBillboardNode BSValueNode BSBlastNode",
        0x1570720: "BSOrderedNode", 0xfe0040: "BSDamageStage", 0xee0b30: "NiCamera",
        0xefc6e0: "BSTriShape BSDynamicTriShape BSSubIndexTriShape", 0xf0b010: "NiTriShape",
        0xf99a30: "NiParticleSystem BSStripParticleSystem",
        0xef26b0: "BSEffectShaderProperty BSLightingShaderProperty NiAlphaProperty",
    }
    start = 0x3000000
    u.mem_map(start, 0x800000)
    context, stub, callback, controller = start, start+64, start+80, start+128
    u.mem_write(stub, b"\xc3")
    u.mem_write(callback, b"\xc3")
    put(controller+39*8, "Q", callback)
    tables, entries, calls, ids = {}, [], [], {}
    for i, (method, types) in enumerate(methods.items()):
        table = start+0x1000+i*512
        slot = 38 if method == 0xef26b0 else 44
        for name in types.split():
            assert any(pe.qword(v+slot*8) == base+method for v in pe.rtti_vftables(name)), name
            tables[name] = table
        # Record inherited culling once per virtual entry (some overrides
        # then call their base pass). Isolate world transforms and bounds.
        thunk = table+416
        u.mem_write(thunk, b"\x48\xb8"+struct.pack("<Q", base+method)+b"\xff\xe0")
        put(table+slot*8, "Q", thunk)
        put(table+47*8, "QQ", stub, stub)
        if slot == 44:
            def entered(uc, address, size, unused):
                assert uc.reg_read(x.UC_X86_REG_RDX) == context
                entries.append([ids[uc.reg_read(x.UC_X86_REG_RCX)], uc.reg_read(x.UC_X86_REG_R8D)])
            u.hook_add(UC_HOOK_CODE, entered, begin=thunk, end=thunk)

    pending = {}

    def dispatched(uc, address, size, unused):
        assert uc.reg_read(x.UC_X86_REG_RDX) == context
        calls.append(ids[uc.reg_read(x.UC_X86_REG_RCX)])

    def returned(uc, address, size, unused):
        # All three loops preserve the current controller in RBX. Check a
        # target before the next controller can overwrite it or its context.
        c = uc.reg_read(x.UC_X86_REG_RBX)
        if c in pending:
            advance(pending.pop(c))

    def advance(check):
        pair = next(check, None)
        if pair is not None:
            c, method = pair
            table, = struct.unpack("<Q", u.mem_read(c, 8))
            assert u.mem_read(table+39*8, 8) == struct.pack("<Q", base+method)
            assert c not in pending
            pending[c] = check

    for call in (0xee2509, 0xee0b69, 0xef26d9):
        u.hook_add(UC_HOOK_CODE, dispatched, begin=base+call, end=base+call)
        u.hook_add(UC_HOOK_CODE, returned, begin=base+call+6, end=base+call+6)
    arena = start+0x4000

    def bind(row, live, targets):
        objects = row["objects"]
        pointers = {obj["id"]: targets.get(obj["id"], arena+i*512) for i, obj in enumerate(objects)}
        ids.clear()
        ids.update((p, index) for index, p in pointers.items())
        ptr = arena+len(objects)*512
        for obj in objects:
            p = pointers[obj["id"]]
            if obj["id"] in targets:
                # Retain loaded flags and the particle modifier list.
                put(p, "Q", tables[obj["type"]])
            else:
                put(p, "Q504x", tables[obj["type"]])
                put(p+0xf4, "I", obj["flags"])
            if obj["type"] in ("NiParticleSystem", "BSStripParticleSystem"):
                put(p+0x192, "B", 1)  # supplied world-space particle system
            link = p+24
            for index in obj["controllers"]:
                if index in live:
                    c = live[index]
                else:
                    c = ptr
                    put(c, "Q64x", controller)
                    ptr += 80
                put(link, "Q", c)
                ids[c] = index
                link = c+64
            put(link, "Q", 0)
            children = obj["children"]
            if children:
                put(p+0x118, "Q2xH", ptr, len(children))
                for child in children:
                    put(ptr, "Q", pointers.get(child, 0))
                    ptr += 8
            else:
                offset = 0x110 if obj["type"] == "NiTriShape" else 0x120
                put(p+offset, "QQ", pointers.get(obj["alpha"], 0), pointers.get(obj["shader"], 0))
        assert ptr < start+0x800000
        def update(step, checks=(), time=None):
            calls.clear()
            entries.clear()
            put(context, "fI", time if time is not None else step.get("frame", .25), step.get("input", 1))
            for check in checks:
                advance(check)
            native.call(0xee0930, pointers[row["root"]], context, limit=2000000)
            assert not pending, (step.get("frame"), list(pending))
            if "entries" in step:
                assert entries == step["entries"], (row["path"], step["input"], entries, step["entries"])
            else:
                assert [i for i, culled in entries if culled] == step["culled"], step["frame"]
            assert calls == step["calls"], (step.get("frame"), calls, step["calls"])
            assert u.mem_read(context+4, 4) == struct.pack("<I", step["output"])
            return entries, calls
        return update
    return context, bind


def run(exe, rows):
    _, bind = prepare(Native(exe), PE(exe))
    counts = Counter()
    for line in rows:
        row = json.loads(line)
        update = bind(row, {}, {})
        for step in row["steps"]:
            entries, calls = update(step)
            counts["passes"] += 1
            counts["objects"] += len(entries)
            counts["inheritedCull"] += sum(e[1] for e in entries)
            counts["calls"] += len(calls)
            counts["deferred"] += step["output"] != step["input"]
        counts["scenes"] += 1
    assert counts["scenes"] and counts["calls"]
    print(json.dumps(counts))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    if not __debug__:
        raise RuntimeError("Run without -O: comparison assertions are required.")
    run(parser.parse_args().exe, sys.stdin)
