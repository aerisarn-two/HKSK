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
    for page in (0xee0000, 0xee2000, 0xefc000, 0xf0b000, 0xf99000, 0xfe0000, 0x1570000,
                 0xeec000, 0xf02000, 0xf03000, 0xfd3000, 0xef1000, 0x1b5c000,
                 0x26d000, 0xefe000, 0xf09000, 0xf0c000):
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
    # Unmodeled controllers in a particle chain are not emitter instances.
    u.mem_write(stub+4, b"\x31\xc0\xc3")
    put(controller+2*8, "Q", stub+4)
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

    # Keep slot 44's entry thunk and the isolated slot 47. Select the
    # actual slot 48 independently: several NiNode subclasses override it.
    world_tables, world_order, bound_tables, bound_order = {}, [], {}, []
    particles = ("NiParticleSystem", "BSStripParticleSystem")
    for name, table in tables.items():
        if name.endswith("Property"):
            continue
        method = {"NiBillboardNode": 0xf02f60, "BSValueNode": 0xfd36e0, "NiCamera": 0xef1770}.get(
            name, 0xf99e20 if name in particles else 0xeebf40)
        assert any(pe.qword(v+48*8) == base+method for v in pe.rtti_vftables(name)), name
        dest = start+0x3000+len(world_tables)*512
        u.mem_write(dest, bytes(u.mem_read(table, 400)))
        put(dest+48*8, "Q", base+method)
        world_tables[name] = dest
        bound = pe.qword(pe.rtti_vftables(name)[0]+47*8)-base
        assert bound in (0xefc810, 0xf0c600, 0xef1950, 0xee2920, 0xf02ed0)
        full = start+0x6000+len(bound_tables)*512
        u.mem_write(full, bytes(u.mem_read(dest, 400)))
        put(full+47*8, "Q", base+bound)
        # F9971A walks every ancestor (including billboard nodes) until
        # slot 5 supplies the nearest BSFadeNode.
        put(full+5*8, "Q", pe.qword(pe.rtti_vftables(name)[0]+5*8))
        if bound == 0xefc810:
            put(full+54*8, "Q", pe.qword(pe.rtti_vftables(name)[0]+54*8))
        if name in particles:
            table = pe.rtti_vftables(name)[0]
            assert pe.qword(table+56*8) == base+0xf99500 and pe.qword(table+57*8) == base+0xf99510
            for ptr in (dest, full):
                # Slot 56 tail-calls 57. Reproduce the time store at F996FB
                # while the full modifier chain is outside this scene probe.
                put(ptr+56*8, "QQ", base+0xf99500, start+96)
            u.mem_write(start+96, bytes.fromhex("f30f11898c010000c3"))
        bound_tables[name] = full

    def composed(uc, address, size, unused):
        ptr = uc.reg_read(x.UC_X86_REG_RCX)
        # Object-space particles tail-call EEBF40; count them there.
        if ptr in ids and (address != base+0xf99f40 or uc.mem_read(ptr+0x192, 1)[0]):
            world_order.append(ids[ptr])

    for method in (0xeebf40, 0xf02f60, 0xf99f40):
        u.hook_add(UC_HOOK_CODE, composed, begin=base+method, end=base+method)

    skin_models = {}

    def bounded(uc, address, size, reg):
        obj = uc.reg_read(reg)
        if obj in ids:
            bound_order.append(ids[obj])

    def model_bound(uc, address, size, unused):
        index = ids[uc.reg_read(x.UC_X86_REG_RDI)]
        skin_models[index] = list(struct.unpack("<4i", uc.mem_read(uc.reg_read(x.UC_X86_REG_RSP)+32, 16)))

    u.hook_add(UC_HOOK_CODE, model_bound, begin=base+0xefc8cb, end=base+0xefc8cb)

    # EE24D0 accumulates child bounds inline, never via the billboard's
    # slot 47. For BSOrderedNode the override then replaces the result.
    for method, reg in ((0xee2655, x.UC_X86_REG_RDI), (0xefc810, x.UC_X86_REG_RCX),
                        (0xf0c600, x.UC_X86_REG_RCX), (0xef1950, x.UC_X86_REG_RCX)):
        u.hook_add(UC_HOOK_CODE, bounded, reg, begin=base+method, end=base+method)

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
    arena = start+0x9000
    assert pe.qword(pe.rtti_vftables("NiNode")[0]+61*8) == base+0xee28e0
    put(bound_tables["NiNode"]+61*8, "Q", base+0xee28e0)

    def bind(row, live, targets, worlds=None, bounds=None, alloc=None):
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
        if worlds:
            by_id = {obj["id"]: obj for obj in objects}
            parents = {child: obj["id"] for obj in objects for child in obj["children"] if child is not None}
            assert {s["id"] for s in worlds} == set(parents) | {row["root"]}
            for item in worlds:
                index = item["id"]
                p = pointers[index]
                kind = by_id[index]["type"]
                put(p, "Q", (bound_tables if bounds is not None else world_tables)[kind])
                put(p+48, "Q", pointers.get(parents.get(index), 0))
                if index in targets and any(u.mem_read(p+72, 52)):
                    assert u.mem_read(p+72, 52) == struct.pack("<13i", *item["local"])
                put(p+72, "13i", *item["local"])
                native.call(0xef5b60, p+0x7c)
                native.call(0xef5b60, p+0xb0)
                if kind in particles:
                    put(p+0x192, "B", item["worldSpace"])
                if kind == "BSValueNode":
                    put(p+0x128, "B", item["valueFlags"])

        if bounds is not None:
            for item in bounds:
                index = item["id"]
                p = pointers[index]
                if "ordered" in item:
                    put(p+0x128, "4iB", *item["ordered"], item["enabled"])
                    u.reg_write(x.UC_X86_REG_RSI, p)
                    u.reg_write(x.UC_X86_REG_RSP, native.stack)
                    u.emu_start(base+0x157030b, base+0x1570346, count=20)
                    assert u.reg_read(x.UC_X86_REG_RIP) == base+0x1570346
                    continue
                if by_id[index]["type"] == "NiTriShape":
                    data = alloc(48)
                    put(p+0x120, "Q", data)
                    put(data+24, "4i", *item["sphere"])
                    assert not item["skin"]
                    continue
                put(p+0x110, "4i", *item["sphere"])
                skin = item["skin"]
                if not skin:
                    continue
                # F097D9 builds a palette of pointers into live world
                # transforms, not copies of the final per-frame values.
                instance, data = alloc(64), alloc(96)
                n = len(skin["bones"])
                bones, links = alloc(88*n), alloc(8*n)
                put(p+0x130, "Q", instance)
                put(instance+16, "Q8xQ8xQ", data, pointers[skin["root"]], links)
                put(data+24, "13i", *skin["transform"])
                put(data+80, "QI", bones, n)
                for i, bone in enumerate(skin["bones"]):
                    target = bone["target"]
                    put(links+8*i, "Q", 0 if target is None else pointers[target]+0x7c)
                    put(bones+88*i+52, "4i", *bone["sphere"])

        parent = start+0x800
        put(parent, "Q504xQ", bound_tables["NiNode"], pointers[row["root"]])
        put(parent+0x118, "Q2xH", parent+512, 1)

        def update(step, checks=(), time=None, world=None, bound=None):
            calls.clear()
            entries.clear()
            world_order.clear()
            bound_order.clear()
            skin_models.clear()
            if world:
                put(base+0x33363f4, "I", world["counter"])
                if world.get("parent") is not None:
                    put(parent+0x7c, "13i", *world["parent"])
                    put(pointers[row["root"]]+48, "Q", parent)
            put(context, "fI", time if time is not None else step.get("frame", .25), step.get("input", 1))
            for check in checks:
                advance(check)
            native.call(0xee0930, pointers[row["root"]], context, limit=5000000)
            assert not pending, (step.get("frame"), list(pending))
            if world:
                assert world_order == [v["id"] for v in world["visits"]], (step["frame"], world_order)
                for v in world["visits"]:
                    p = pointers[v["id"]]
                    got = struct.unpack("<26iI", u.mem_read(p+0x7c, 104)+u.mem_read(p+0x104, 4))
                    assert got == (*v["current"], *v["previous"], v["stamp"]), (
                        step["frame"], by_id[v["id"]]["type"], v, got)
            if bound:
                if bound.get("parent") is not None:
                    assert u.mem_read(parent+0xe4, 16) == struct.pack("<4i", *bound["parent"]), step["frame"]
                assert bound_order == [v["id"] for v in bound["visits"]], (step["frame"], bound_order)
                for v in bound["visits"]:
                    p = pointers[v["id"]]
                    assert skin_models.get(v["id"]) == v["skinModel"], (step["frame"], v, skin_models.get(v["id"]))
                    got = struct.unpack("<4iI", u.mem_read(p+0xe4, 20))
                    assert got[:4] == tuple(v["sphere"]) and bool(got[4] & (1 << 22)) == v["unchanged"], (
                        step["frame"], by_id[v["id"]]["type"], v, got)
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


def history(exe, rows):
    native = Native(exe)
    context, _ = prepare(native, PE(exe))
    u, put = native.u, native.movement.put
    node, parent = context+0x9000, context+0x9200
    counts = Counter()
    for line in rows:
        row = json.loads(line)
        mode = row["mode"]
        method = {"Ordinary": 0xeebf40, "Billboard": 0xf02f60, "BillboardWorldZ": 0xfd36e0,
                  "WorldSpaceParticle": 0xf99f40}[mode]
        put(node, "512x")
        put(node+0x7c, "26i", *row["current"], *row["previous"])
        put(node+0x104, "I", row["stamp"])
        put(node+0x128, "B", mode == "BillboardWorldZ")
        put(node+0x192, "B", mode == "WorldSpaceParticle")
        for step in row["steps"]:
            put(native.base+0x33363f4, "I", step["counter"])
            put(context+4, "I", step["context"])
            put(node+0xf4, "I", step["flags"])
            if step["reset"]:
                put(node+0x109, "B", 0x40)
            if step["parent"]:
                put(node+48, "Q", parent)
                put(parent+0x7c, "13i", *step["parent"])
            put(node+72, "13i", *step["local"])
            native.call(method, node, context)
            assert u.mem_read(node+0x7c, 104) == struct.pack("<26i", *step["current"], *step["previous"]), (mode, step)
            assert u.mem_read(node+0x104, 4) == struct.pack("<I", step["stamp"])
            assert bool(u.mem_read(node+0x109, 1)[0] & 0x40) == step["resetPrevious"]
            out = parent+512
            native.call(0x6bdfd0, node+0x7c, out)
            assert u.mem_read(out, 52) == struct.pack("<13i", *step["inverse"]), (mode, step)
            put(node+0xe4, "4iI", *step["a"], step["before"])
            put(node+0x110, "4i", *step["b"])
            native.call(0xefc810, node)
            assert u.mem_read(node+0xe4, 20) == struct.pack("<4iI", *step["geometry"], step["after"]), (mode, step)
            put(out, "4i", *step["a"])
            native.call(0xefeca0, out, node+0x110)
            assert u.mem_read(out, 16) == struct.pack("<4i", *step["merged"]), (mode, step)
            counts[mode] += 1
    assert counts
    print(json.dumps(counts))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    parser.add_argument("--history", action="store_true", help="read --sample-world-history")
    if not __debug__:
        raise RuntimeError("Run without -O: comparison assertions are required.")
    args = parser.parse_args()
    (history if args.history else run)(args.exe, sys.stdin)
