"""Run ACE720 on the saved generator topology, including linked graph nodes."""
from collections import Counter
import json
from pathlib import Path
import struct
import sys

from unicorn import UC_PROT_EXEC, UC_PROT_READ
from unicorn.x86_const import UC_X86_REG_EAX
from native_check import Native, PE, TLS
from native_machine import HEAP, STUB, allocator
from native_nested import discover


TABLES = {
    "hkbStateMachine": 0x19e37f0, "hkbClipGenerator": 0x19e3418,
    "hkbManualSelectorGenerator": 0x19de528, "hkbBlenderGenerator": 0x19de110,
    "hkbPoseMatchingGenerator": 0x19de8b0, "hkbModifierGenerator": 0x19de798,
    "hkbBehaviorGraph": 0x19c09f0, "hkbBehaviorReferenceGenerator": 0x19ddfc0,
    "BSBoneSwitchGenerator": 0x1a03348, "BSCyclicBlendTransitionGenerator": 0x1a03548,
    "BSOffsetAnimationGenerator": 0x1a038e8, "hkbReferencePoseGenerator": 0x19dea60,
    "BSSynchronizedClipGenerator": 0x1a02df8, "BGSGamebryoSequenceGenerator": 0x19fb808,
    "hkbBlendingTransitionEffect": 0x19e2d88, "hkbGeneratorTransitionEffect": 0x19e2fa0,
}


def compare(exe, rows):
    n, pe = Native(exe), PE(exe)
    allocator(n, descriptor_arena=True)
    u, put = n.u, n.movement.put
    for kind, rva in TABLES.items():
        assert n.base+rva in pe.rtti_vftables(kind)
        page = n.base + (rva & ~4095)
        if not any(a <= page <= b for a,b,_ in u.mem_regions()):
            u.mem_map(page, 4096, UC_PROT_READ | UC_PROT_EXEC)
            off = pe.va2off(page)
            u.mem_write(page, pe.d[off:off+4096])
    graph, arena, capacity = 0x131000, 0x2000000, 0x1000000
    u.mem_map(arena, capacity)
    put(TLS+8, "4Q", TLS+0x9000, 0x8000, TLS+0x1000, TLS+0x9000)

    def get(at, fmt="Q"):
        return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))

    scratch = arena+capacity-0x20000
    modifier, frozen, source, destination = scratch+32, scratch+40, scratch+48, scratch+56
    external = {-1: 0, -2: modifier, -3: frozen, -4: source, -5: destination}
    def children(at, node, flags, expected):
        # AD0519 / AF1383 reserve an upper bound. Only the count
        # published by AD05AB / AF1408 describes the returned edges.
        table, = get(at)
        reserve, visit = get(table+64, "QQ")
        n.call(reserve-n.base, at, flags)
        hint = u.reg_read(UC_X86_REG_EAX)
        assert hint < 8000
        put(scratch, "QIIQQ", scratch+64, 0, hint, scratch, 0)
        if hint:
            u.mem_write(scratch+64, bytes(16*hint))
        n.call(visit-n.base, at, flags, scratch+16)
        start, length = get(scratch, "QI")
        assert start == scratch+64 and length <= hint
        actual = [list(get(start+16*i, "Q4B")) for i in range(length)]
        want = [[external[i] if i < 0 else ptr[i], *fields] for i, *fields in expected]
        assert actual == want, (project, node["kind"], at, flags, actual, want)
        counts.update(queries=1, edges=length, spare=hint-length, sync=sum(e[3] for e in actual),
                      suppressed=sum(e[1] for e in actual), reset=sum(e[2] for e in actual),
                      zeroDelta=sum(e[4] for e in actual))

    totals = {"controls": Counter(), "actors": Counter()}
    for row in map(json.loads, rows):
        project, nodes = row["project"], row["nodes"]
        counts = totals["controls" if project.startswith("control-") else "actors"]
        ptr = [arena+320*i for i in range(len(nodes))]
        cursor = arena+320*len(nodes)
        u.mem_write(arena, bytes(320*len(nodes)))
        put(graph+128, "Q", ptr[0])
        put(graph+176, "Q", 0)
        put(STUB+32, "Q", HEAP)
        for at, node in zip(ptr, nodes):
            kind = node["kind"]
            edges = [ptr[i] for i in node["edges"]]
            put(at, "Q", n.base+TABLES[kind])
            if kind in ("hkbBehaviorGraph", "hkbBehaviorReferenceGenerator", "hkbModifierGenerator",
                        "BSCyclicBlendTransitionGenerator", "hkbGeneratorTransitionEffect", "BSSynchronizedClipGenerator"):
                put(at+(128 if kind == "hkbBehaviorGraph" else 80), "Q", *edges)
                if node["modifier"]:
                    put(at+72, "Q", modifier)
            elif kind == "BSOffsetAnimationGenerator":
                put(at+80, "Q8xQ", *edges)
            elif kind == "hkbManualSelectorGenerator":
                put(at+72, "QII", cursor, len(edges), len(edges))
                put(at+89, "b", node["slot"])
                put(cursor, f"{len(edges)}Q", *edges)
                cursor += 8*len(edges)
            elif edges:
                machine, switch = kind == "hkbStateMachine", kind == "BSBoneSwitchGenerator"
                if switch:
                    put(at+80, "Q", edges.pop(0))
                offset = 144 if machine else 88 if switch else 96
                put(at+offset, "QII", cursor, len(edges), len(edges))
                data = cursor+8*len(edges)
                assert data+128*len(edges) <= arena+capacity
                u.mem_write(data, bytes(128*len(edges)))
                for i, child in enumerate(edges):
                    desc = data+128*i
                    put(cursor+8*i, "Q", desc)
                    put(desc+(88 if machine else 48), "Q", child)
                    if machine:
                        put(desc+104, "ifB", 100-i, 1, 1)
                cursor = data+128*len(edges)
                if machine:
                    put(at+0x102, "H", 2*node["slot"])
                    if node["effect"] >= 0:
                        put(at+176, "QII", cursor, 1, 1)
                        put(cursor, "Q", ptr[node["effect"]])
                        cursor += 40
                        counts["playing"] += 1
                    for j, targets in enumerate(node["effects"]):
                        if not targets:
                            continue
                        put(at+160 if j == len(edges) else data+128*j+80, "Q", cursor)
                        put(cursor+16, "QII", cursor+32, len(targets), len(targets))
                        cursor += 32
                        u.mem_write(cursor, bytes(72*len(targets)))
                        for k in targets:
                            if k >= 0:
                                put(cursor+32, "Q", ptr[k])
                                counts["effects"] += 1
                            cursor += 72
                elif not switch:
                    put(at+88, "hH", node["master"], node["flags"])
                    membership = [bool(node["flags"] & 8 or i == node["master"] or w)
                                  for i,w in enumerate(node["weights"])]
                    put(at+112, "Q", cursor)
                    put(at+148, "I", sum(membership))
                    for enabled in membership:
                        put(cursor, "H", enabled)
                        cursor += 2
                    cursor = (cursor+7) & ~7
            assert cursor <= scratch
        for at, node in zip(ptr, nodes):
            children(at, node, 2, node["saved"])
            if node["crossing"]:
                put(at+144, "Q", frozen)
                put(at+168, "B", 2)
            if play := node["playback"]:
                put(at+72, "3B", 2 if play["reset"] else 1, play["events"], play["fallback"])
                target = source if play["same"] else destination
                if node["kind"] == "hkbBlendingTransitionEffect":
                    put(at+88, "H", play["flags"])
                    put(at+96, "QQ", source, target)
                    put(at+136, "B", play["reset"])
                else:
                    put(at+104, "QQ", source, target)
                    put(at+136, "BxB2xB", 2, play["reset"], play["stage"])
            children(at, node, 1, node["live"])
            if node["crossing"]:
                put(at+168, "B", 0)
        discover(n, graph, limit=30000000)
        table, = get(graph+176)
        data, count = get(table+16, "QI")
        assert count == len(row["descriptors"]), (project, count, len(row["descriptors"]))
        for i, d in enumerate(row["descriptors"]):
            node, lookup, parent, slot = get(data+48*i, "Q24xQii")
            assert (node, parent, slot) == (ptr[d["node"]], d["parent"], d["slot"]), (project, i, d, node, parent, slot)
            width = len(d["targets"])
            actual = list(get(get(lookup)[0], f"{width}i")) if lookup else [-1]*width
            assert actual == d["targets"], (project, i, actual, d)
            counts["states"] += width
            counts["targets"] += sum(v >= 0 for v in actual)
        counts.update(graphs=1, descriptors=count, nodes=len(nodes))
    assert totals["actors"]["graphs"] and totals["controls"]["graphs"]
    return totals


if __name__ == "__main__":
    print(json.dumps(compare(Path(sys.argv[1]), sys.stdin)))
