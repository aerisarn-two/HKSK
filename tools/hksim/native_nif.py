"""Replay --sample-nifs through Skyrim's sequence manager, generator and queue."""
import argparse
from collections import Counter
import json
from pathlib import Path
import sys

from native_check import Native
from native_machine import allocator
from native_movement import f32
from native_sequence import scene_fixture


def compare(native, scene, counts):
    u, put, base = native.u, native.movement.put, native.base
    with scene_fixture(native) as s:
        # A supplied wrapper with an identity event map and targetless Ni
        # sequences. Let Skyrim build the actual fixed-name manager table.
        context, character, queue, handler = (s.arena+i for i in (0x600, 0x700, 0xa000, 0x800))
        store, key_data, slots = (s.arena+i for i in (0x6000, 0x8000, 0xb000))
        put(base+0x3266508, "Q", handler)
        put(handler, "Q", base+0x18e9e18)
        put(context, "Q16xQ", character, queue)
        put(character+0x58, "Q", s.graph)
        put(s.graph+48, "Q", s.wrapper)
        put(s.wrapper+0x218, "Q", s.model)
        put(s.model+128+64, "Q", s.manager)
        assert len(scene["names"]) < 128 and len(scene["controllers"]) <= 32
        s.table(s.events+0xc8, s.events+512, list(zip(scene["names"], range(len(scene["names"])))))
        put(s.manager+0x50, "Q4H", slots+2048, 32, 0, 0, 1)
        put(s.manager+0x7c, "IIIQ8xQ", 64, 64, 64, slots+64*24, slots)
        for i, entry in enumerate(scene["controllers"]):
            c, data = store+256*i, entry["data"]
            put(c, "Q8xQ", base+0x1a525c8, s.fixed(entry["name"]))
            put(c+0x38, "QIfff", key_data, 0 if data["loop"] else 2, data["frequency"], data["start"], data["end"])
            put(c+0x78, "I", 0xff7fffff)
            put(c+0x88, "Q", s.fixed("root"))
            put(key_data+24, "I4xQ", len(data["keys"]), key_data+64)
            key_data += 64
            for key in data["keys"]:
                assert key_data+16 <= queue
                put(key_data, "f4xQ", key["time"], s.fixed(key["text"]))
                key_data += 16
            native.call(0xf501f0, s.manager, c, s.stub+768)
            assert s.read(c+0x60)[0] == s.manager
            counts["linked"] += 1
        assert s.read(s.manager+0x5a, "H")[0] == len(scene["controllers"])
        initial = bytes(u.mem_read(store, 256*len(scene["controllers"])))

        def suffix(payload):
            if not payload:
                return None
            assert s.read(payload)[0] == base+0x19dd3d8
            return s.text(s.read(payload+16)[0] & ~1).decode()

        for probe in scene["probes"]:
            # Independent activation per saved generator, including aliases.
            if initial:
                u.mem_write(store, initial)
            put(s.manager+0x60, "QII", slots+2560, 32, 0)
            put(s.wrapper+0x248, "B", 0)
            node = s.node
            u.mem_write(node, bytes(256))
            name = probe["name"].encode()
            assert len(name) < 128
            u.mem_write(s.stub+384, name+b"\0")
            put(node, "Q", base+0x19fb808)
            put(node+72, "Qb", s.stub+384, probe["mode"])
            put(node+88, "QII", s.keys, 0, 64)
            native.call(0xbaf630, node, context)
            assert len(probe["steps"]) == 5
            for index, row in enumerate(probe["steps"]):
                put(node+84, "f", row["percent"])
                put(queue, "Q4I", queue+64, 64, 0, 0, 0)
                native.call(0xbaf650, node, context, xmm2=row["delta"], limit=500000)
                c = s.read(node+48)[0]
                assert bool(c) == row["bound"] and s.read(node+104, "f?") == (f32(row["time"]), False), (name, row)
                if index == 0:
                    counts["bound" if c else "missing"] += 1
                    resolved = []
                    for j in range(s.read(node+96, "I")[0]):
                        time, event, payload = s.read(s.keys+24*j, "f4xi4xQ")
                        resolved.append((time, event, suffix(payload)))
                    expected = [(f32(k["time"]), k["id"], k["payload"]) for k in probe["resolved"]]
                    assert resolved == expected, (name, resolved, expected)
                    counts["resolved"] += len(resolved)
                if c:
                    clock = (*s.read(c+80, "fff"), s.read(c+48, "f")[0])
                    expected = tuple(f32(row["clock"][k]) for k in ("time", "accumulated", "local", "weight"))
                    assert clock == expected, (name, index, clock, expected)
                    counts["clocks"] += 1
                queued = []
                for j in range(s.read(queue+20, "I")[0]):
                    event, payload, source = s.read(queue+64+24*j, "i4xQQ")
                    assert source == node
                    queued.append(dict(id=event, payload=suffix(payload)))
                assert queued == row["events"], (name, index, queued, row)
                counts["events"] += len(queued)
                counts["updates"] += 1
            native.call(0xbaf930, node, context)
            assert s.read(node+96, "I")[0] == 0 and (not c or not s.read(c+104, "I")[0])
            counts["retired"] += 1


def run(exe, report):
    native = Native(exe)
    allocator(native)
    counts = Counter()
    skipped = Counter()
    for row in report["scenes"]:
        if row["error"]:
            skipped[row["error"]] += 1
            continue
        try:
            compare(native, row["samples"], counts)
        except Exception as exc:
            raise RuntimeError(row["path"]) from exc
        counts["scenes"] += 1
    assert counts["scenes"] == report["complete"] and counts["updates"] > 0
    print(json.dumps(dict(comparisons=counts, excluded=skipped)))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    args = parser.parse_args()
    if not __debug__:
        raise RuntimeError("Run without -O: comparison assertions are required.")
    run(args.exe, json.load(sys.stdin))
