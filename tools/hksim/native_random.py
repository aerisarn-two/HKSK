"""AF8D30 and AF5A90: weighted state entry and random transition events."""
import itertools
import struct
from native_annotations import array
from native_machine import machine
from reference_audit import inspect, members, payload


def saved(archive):
    with archive.open("rb") as stream:
        for path, entry in list(members(stream)):
            if not path.startswith("meshes/actors/") or not path.endswith(".hkx"):
                continue
            data = payload(stream, *entry)
            if b"hkbStateMachine\0" not in data:
                continue
            base, objects, links = inspect(data)
            def read(address, fmt):
                return struct.unpack_from("<"+fmt, data, base+address)
            for node, kind in objects.items():
                if kind != "hkbStateMachine":
                    continue
                start, _, event = read(node+104, "iii")
                random_start = read(node+134, "B")[0] == 2
                if not random_start and event == -1:
                    continue
                states, edges = [], []
                def copy_edges(source, field):
                    if event < 0 or field not in links:
                        return
                    for e in array(data, base, links, links[field]+16, 72):
                        trigger, target = read(e+48, "ii")
                        priority, flags = read(e+64, "hH")
                        assert e+40 not in links and flags & ~0xf00 == 0
                        edges.append((source, target, trigger, priority, flags, -1, -1, -1, -1, -1))
                for field in array(data, base, links, node+144, 8):
                    state = links[field]
                    key, weight, enabled = read(state+104, "ifB")
                    assert enabled and state+16 not in links
                    states.append((key, weight))
                    copy_edges(key, state+80)
                copy_edges(-1, node+160)
                name = data[base+links[node+56]:].split(b"\0", 1)[0].decode()
                yield dict(path=path, name=name, states=states, randomStart=random_start, event=event), start, edges


def vectors(native, archive=None):
    # Include draws of exactly 0, 1/4, 1/2, 1 after the uint-to-float conversion.
    seeds = [((x-1013904223)*pow(1664525, -1, 2**32)) % 2**32
             for x in (0, 1 << 30, 1 << 31, 0xffffffff)] + [37, 59406]
    for seed, weights, disabled, case in itertools.product(seeds,
            ([1]*4, [0, 1, 3, 0], [0]*4, [.3, .7, .125, .125]), (-1, 2), range(6)):
        spec = dict(states=list(enumerate(weights)), event=9, randomStart=case != 5, seed=seed)
        def edge(target, source=-1, event=1, priority=0, flags=0, condition=-1):
            return (source, target, event, priority, flags | (2048 if source < 0 else 0), 5, 6, 7, 8, condition)
        edges = [
            [edge(i) for i in range(4)],
            [edge(1, flags=128), edge(2, flags=32), edge(3, event=9, flags=128)],
            [edge(0, flags=512), edge(1, priority=5), edge(3, priority=1)],
            [edge(0, flags=1), edge(1, flags=2), edge(2, condition=0), edge(3, condition=1)],
            [edge(1, flags=4), edge(0), edge(2, flags=16), edge(3)],
            [edge(2, 0, priority=4), edge(1, 0), edge(3), edge(1), edge(0, 1)],
        ][case]
        frames = [([9], .125), ([9], .125), ([5, 9], .125), ([7], .125), ([6, 9], .125), ([9], .125)]
        yield machine(native, edges, frames, disabled=disabled, seconds=.25 if case == 4 else 0, choice=spec)
    if archive:
        layouts = list(saved(archive))
        assert len(layouts) == 201 and sum(c["event"] >= 0 for c, _, _ in layouts) == 32
        for spec, start, edges in layouts:
            # Isolate the saved choice tables from child generators and effects.
            frames = [([spec["event"]], .125)]*6 if spec["event"] >= 0 else []
            for seed in seeds:
                yield machine(native, edges, frames, start=start, choice=dict(spec, seed=seed))
