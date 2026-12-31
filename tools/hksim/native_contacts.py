"""63088–94: real listener clones, registration, contact callbacks and graph updates."""
import itertools
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_machine import QUEUE, SM, graph_steps
from native_modifiers import Probe
from native_tracks import CHARACTER, CONTEXT


ARENA = 0xa60000


class ContactProbe(Probe):
    def __init__(self, native, graph, states, spec):
        u, put = native.u, native.movement.put
        self.wrappers, self.names, self.rows = [], {}, []
        self.graph = graph
        gates, nodes = [], {SM, *states}
        put(SM + 0x7c, "i", -1)
        # The Skyrim interface queues registrations for 43680. Select
        # BB1C70's synchronous route to the very same register/remove calls.
        assert not any(u.mem_read(native.base+0x3267370, 8))
        u.mem_write(ARENA, bytes(0x10000))
        rag, driver = ARENA+256, ARENA+512
        put(CHARACTER+48, "Q", driver)
        put(driver+136, "Q", rag)
        put(CONTEXT+56, "Q", ARENA)
        put(rag+48, "Q", ARENA+1024)
        put(rag+16, "Q", ARENA+1280)
        self.mapping = spec["bodyMap"]
        assert len(self.mapping) <= 48
        put(ARENA+1024, f"{len(self.mapping)}i", *self.mapping)
        self.bodies = [ARENA+4096+1024*i for i in range(len(self.mapping))]
        for i, body in enumerate(self.bodies):
            put(ARENA+1280+8*i, "Q", body)
            put(body+8, "HH", 768, 2)
            put(body+0x290, "QHH", body+768, 0, 0x8008)
        for i, state in enumerate(states):
            root = 0x134010+i*0x400
            u.mem_write(root, bytes(0x3f0))
            self.wrappers.append(root)
            node, array = root+128, root+320
            nodes.update((root, node))
            self.names[node] = str(i)
            put(node, "Q", native.base+0x1a03038)
            put(node+72, "B", 1)
            event = spec["contactEvent"]
            put(node+88, "i", event+i if event >= 0 else -1)
            bones = spec["contactBones"]
            put(node+104, "Q", array)
            put(array+48, "QII", array+64, len(bones), len(bones))
            put(array+64, f"{len(bones)}h", *bones)
            child = node
            if "gate" in spec:
                child = root+0x380
                gates.append(child)
                nodes.add(child)
                put(child, "Q", native.base+0x19e0040)
                put(child+40, "B", 1)
                put(child+48, "Q", 1)
                put(child+72, "B", 1)
                put(child+80, "QiiB", node, *spec["gate"])
            put(root, "Q", native.base+0x19de798)
            put(root+40, "B", 1)
            put(root+72, "QQ", child, state)
        super().__init__(native, None, [], gates)
        self.clone_nodes(graph, nodes, self.names, 2)
        at = native.base+0xbb2370
        self.hooks.append(u.hook_add(UC_HOOK_CODE, self.observe_update, begin=at, end=at))

    def observe_update(self, u, address, size, data):
        node = u.reg_read(x.UC_X86_REG_RCX)
        ctx = u.reg_read(x.UC_X86_REG_RDX)
        queue, = struct.unpack("<Q", u.mem_read(ctx+24, 8))
        ptr, count = struct.unpack("<QI", u.mem_read(node+120, 12))
        bodies = [self.bodies.index(p) for p in struct.unpack(f"<{count}Q", u.mem_read(ptr, 8*count))] if count else []
        event, = struct.unpack("<i", u.mem_read(node+88, 4))
        hit = u.mem_read(node+112, 1)[0]
        self.rows.append([self.names[node], bodies, hit, event if hit and event >= 0 else None,
                          int(bool(queue) and queue != QUEUE)])

    def begin(self, points):
        super().begin()
        self.rows.clear()
        u, put = self.native.u, self.native.movement.put
        # Stock local IDs extend past the standard fixture's 100 entries.
        put(self.graph+0x640, "QII", ARENA+0xe000, 256, 256)
        for a, b, distance in points:
            pair = [self.bodies[self.mapping[i]] if i >= 0 else ARENA+2048 for i in (a, b)]
            put(ARENA+8, "QQ", *pair)
            put(ARENA+40, "Q", ARENA+128)
            put(ARENA+156, "f", distance)
            for body in pair:
                if body not in self.bodies:
                    continue
                ptr, count = struct.unpack("<QH", u.mem_read(body+0x290, 10))
                assert int.from_bytes(u.mem_read(body+10, 2), "little") == 2 + sum(
                    bool(any(u.mem_read(ptr+8*i, 8))) for i in range(count))
                for j in range(count):
                    listener, = struct.unpack("<Q", u.mem_read(ptr+8*j, 8))
                    if listener:
                        assert listener-80 in self.clones
                        self.native.call(0xbb2470, listener, ARENA)

    def snapshot(self):
        return [self.rows.copy(), self.events.copy()]


def saved(archive):
    from reference_audit import inspect, members, payload
    with archive.open("rb") as stream:
        files = dict(members(stream))
        for path, entry in files.items():
            if not path.endswith(".hkx"):
                continue
            data = payload(stream, *entry)
            if b"BSRagdollContactListenerModifier" not in data:
                continue
            folder = path.split("/behaviors")[0]
            maps = set()
            for name in files:
                if not name.startswith(folder+"/") or not name.endswith("/skeleton.hkx"):
                    continue
                raw = payload(stream, *files[name])
                start, types, pointers = inspect(raw)
                for rag, kind in types.items():
                    if kind == "hkaRagdollInstance":
                        n, = struct.unpack_from("<i", raw, start+rag+56)
                        maps.add(struct.unpack_from(f"<{n}i", raw, start+pointers[rag+48]))
            assert len(maps) == 1 or folder.endswith("/_1stperson")
            base, objects, links = inspect(data)
            for node, tag in objects.items():
                if tag != "BSRagdollContactListenerModifier":
                    continue
                assert data[base+node+72] and node+16 not in links and node+96 not in links
                array = links[node+104]
                assert array+16 not in links
                count, = struct.unpack_from("<i", data, base+array+56)
                event, = struct.unpack_from("<i", data, base+node+88)
                bones = struct.unpack_from(f"<{count}h", data, base+links[array+48])
                mapping = next(iter(maps), ())
                if max(bones) >= len(mapping):
                    # The first-person graph lacks a local ragdoll. The
                    # ballista names bone 13 on a 13-bone ragdoll. Never
                    # execute an unchecked native read past the mapping.
                    assert folder.endswith(("/_1stperson", "/dwarvenballistacenturion"))
                    mapping = None
                yield path, bones, event, mapping


def vectors(native, archive=None, *, strings=False):
    native.u.mem_map(ARENA, 0x10000)
    try:
        for gate, mode, event in itertools.product((None, True, False), range(4), (40, -1, 1)):
            spec = dict(contactBones=[0, 2, 4, 5], contactEvent=event, bodyMap=[3, 0, 1, 3, -1, 2], clone=True)
            if strings:
                spec["strings"] = ["paw", "", "chest", None]
            if gate is not None:
                spec["gate"] = [7, 8, gate]
            contact = (0, -1, -.125)
            points = [[], [(0, 2, -.25)], [(0, -1, 0)], [(-1, 2, .25)], [(1, -1, -1)],
                      [(0, 3, -.25)], [contact, contact], [], [(1, 2, -.01)], [contact],
                      [contact], [contact], [contact], [], [(-1, 5, -1e-10)], [contact], []]
            schedule = {0: [7], 2: [8, 7], 7: [1, 7], 9: [8, 7], 11: [8], 12: [7]}
            if event == 1:
                schedule = {0: [7], 7: [7]}
                points[7:12] = [[] for _ in range(5)]
            frames = [(schedule.get(i, []), .0625, contacts) for i, contacts in enumerate(points)]
            yield graph_steps(native, [(0, 12), (.125, 18)], frames, [0, .2, .125, .25],
                              seconds=.25 if mode else 0, mode=mode or 1, modifiers=spec)
        if archive:
            rows = list(saved(archive))
            assert len(rows) == 50
            assert sum(mapping is not None for _, _, _, mapping in rows) == 48
            for path, bones, event, mapping in rows:
                spec = dict(contactBones=bones, contactEvent=event, path=path, clone=True,
                            bodyMap=mapping or list(reversed(range(max(bones)+1))))
                a, b = bones[:2]
                frames = [([], 1/30, contacts) for contacts in (
                    [(a, b, -.5)], [(a, -1, 0)], [(-1, a, -.25), (b, -1, -.25)], [], [(a, -1, -.125)])]
                yield graph_steps(native, [], frames, [0]*4, modifiers=spec)
    finally:
        native.u.mem_unmap(ARENA, 0x10000)
