"""Run ACE720 on the saved generator topology, including linked graph nodes."""
from collections import Counter
import json
from pathlib import Path
import struct
import sys

from unicorn import UC_PROT_EXEC, UC_PROT_READ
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

    totals = {"controls": Counter(), "actors": Counter()}
    for row in map(json.loads, rows):
        project, nodes = row["project"], row["nodes"]
        counts = totals["controls" if project.startswith("control-") else "actors"]
        ptr = [arena+256*i for i in range(len(nodes))]
        cursor = arena+256*len(nodes)
        u.mem_write(arena, bytes(256*len(nodes)))
        put(graph+128, "Q", ptr[0])
        put(graph+176, "Q", 0)
        put(STUB+32, "Q", HEAP)
        for at, node in zip(ptr, nodes):
            kind = node["kind"]
            edges = [ptr[i] for i in node["edges"]]
            put(at, "Q", n.base+TABLES[kind])
            if kind in ("hkbBehaviorGraph", "hkbBehaviorReferenceGenerator", "hkbModifierGenerator",
                        "BSCyclicBlendTransitionGenerator"):
                put(at+(128 if kind == "hkbBehaviorGraph" else 80), "Q", *edges)
            elif kind == "BSOffsetAnimationGenerator":
                put(at+80, "Q8xQ", *edges)
            elif kind == "BSSynchronizedClipGenerator":
                put(at+66, "B", 2)  # runtime private child
            elif kind == "hkbManualSelectorGenerator":
                put(at+72, "QII", cursor, len(edges), len(edges))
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
