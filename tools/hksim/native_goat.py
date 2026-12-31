"""StandingIdleBehavior -> NonCombatIdle_BFR -> stock goat call and shake."""
import base64
import json
import struct
from native_annotations import annotations, array, event_ids, install
from native_blender import bind_reals
from native_machine import (CLONES, QUEUE, SM, effect_registry, graph_nodes, machine,
                            machine_frames, resolved_effects)
from native_nested import CHILD, Probe, id_table, reference as link_graph
from native_spline import reference, relocate
from native_tracks import CHARACTER, CONTEXT, Tracks
from reference_audit import inspect


class Goat(Probe):
    linked = True
    collect = True

    def __init__(self, native, files):
        rig, data, *animations, parent, project = files
        outer = event_ids(parent, *inspect(parent))
        base, objects, links = inspect(data)
        def read(field, fmt):
            return struct.unpack_from("<"+fmt, data, base+field)
        def text(field):
            return data[base+links[field]:].split(b"\0", 1)[0].decode()
        def entries(field, stride):
            return array(data, base, links, field, stride)
        ids = event_ids(data, base, objects, links)
        root, = (i for i, t in objects.items() if t == "hkbBehaviorGraph")
        saved = links[root+128]
        assert text(saved+56) == "NonCombatIdleBehavior_Goat"
        assert read(saved+104, "6i") == (0, -1, -1, -1, -1, -1)
        assert read(saved+72, "i") == (-1,)
        states = {read(links[p]+104, "i")[0]: links[p] for p in entries(saved+144, 8)}
        self.tracks = t = Tracks(native, reference(rig, 56))
        u, put = native.u, t.put
        graph, sub = 0x131000, 0x941010
        machine(native, [], [], change=-1, tracks=t)
        # Isolate the standing noncombat state. No combatStanceStart in this route.
        put(SM+0x6c, "i", -1)
        put(SM+0x7c, "i", -1)
        put(SM+0x98, "I", 1)
        put(QUEUE, "QIIII", QUEUE+64, 128, 0, 0, 0)
        put(CHARACTER+128, "Q", QUEUE)
        put(CHARACTER+0x22, "h", -1)
        put(CHARACTER+0x140, "Q", 0x139c00)
        put(0x139ca8, "f", 1)
        effect_registry(native)
        start, types, _ = inspect(project)
        settings, = (i for i, k in types.items() if k == "hkbProjectData")
        put(0x13f080+40, "B", project[start+settings+40])
        self.clips = [0x13c010+0x210*i for i in range(3)]
        graph_nodes(native, graph, [SM], self.clips, [0]*3, [1, 0, 0], [(1, 1, [])]*3, [], False)
        mapping = dict(outer)
        ref = link_graph(native, graph, CHILD, [mapping.setdefault(k, len(mapping)) for k in ids], None)
        put(0x138540, "QQQQ", 0, 0, 0, ref)
        put(graph+0xb8, "Q", 0x94b000)
        id_table(native, 0x94b000, range(len(outer)))
        # Child graph event flags and local trigger IDs remain in child order.
        gd, = (i for i, k in objects.items() if k == "hkbBehaviorGraphData")
        info = entries(gd+64, 4)
        put(sub+0x88, "Q", sub+0x600)
        put(sub+0x640, "QII", sub+0x700, len(info), len(info))
        put(sub+0x700, f"{len(info)}I", *(read(p, "I")[0] for p in info))
        u.mem_write(CHILD-16, bytes(4096))
        put(CHILD, "Q", native.base+0x19e37f0)
        put(CHILD+40, "B", 1)
        put(CHILD+72, "i", -1)
        put(CHILD+104, "7i", 0, -1, -1, -1, -1, -1, -1)
        put(CHILD+133, "B", 32)
        put(CHILD+252, "i", -1)
        put(CHILD+144, "QIIQQ", CHILD+0x110, 3, 3, 0x139000, CHILD+0x130)
        put(CHILD+0x130, "QII", CHILD+0x150, 3, 7)
        u.mem_write(CHILD+0x150, b"\xff"*128)
        for i in range(4):
            put(CHILD+0xb0+16*i, "QII", CHILD+0x800+128*i, 0, 3)
        for i, (key, clip, raw) in enumerate(zip((0, 2, 6), self.clips, animations, strict=True)):
            state = CHILD+0x200+i*0x200
            put(CHILD+0x110+8*i, "Q", state)
            put(CHILD+0x150+16*i, "QQ", key, i)
            put(state+88, "Q", clip)
            put(state+104, "ifB", *read(states[key]+104, "ifB"))
            if states[key]+72 in links:
                event, = entries(links[states[key]+72]+16, 16)
                put(state+72, "Q", state+128)
                put(state+144, "QIIi", state+160, 1, 1, read(event, "i")[0])
            source = links[states[key]+88]
            assert objects[source] == "hkbClipGenerator"
            put(0x13e100-384+64*i+16, "Q", relocate(native, raw, 0x1070000+0x10000*i))
            put(clip+88, "6f", *read(source+88, "6f"))
            put(clip+114, "BB", *read(source+114, "BB"))
            cues = entries(links[source+80]+16, 32)
            at = 0x13e800+256*i
            put(at+24, "I", len(cues))
            for j, cue in enumerate(cues):
                assert cue+16 not in links
                u.mem_write(at+64+32*j, data[base+cue:base+cue+32])
            # AE7EA5 maps annotation slots from character to local IDs.
            install(put, i, annotations(raw, mapping))
        # Keep the saved wildcard order and the three exercised destinations.
        edges = [e for e in entries(links[saved+160]+16, 72) if read(e+52, "i")[0] in (0, 2, 6)]
        assert len(edges) == 3
        put(0x139010, "QII", 0x139020, len(edges), len(edges))
        templates = []
        for i, edge in enumerate(edges):
            template = 0x13bc00+256*i
            templates.append(template)
            effect = links[edge+32]
            a = 0x139020+72*i
            assert edge+40 not in links
            u.mem_write(a, data[base+edge:base+edge+72])
            put(a+32, "Q", template)
            put(template, "Q", native.base+0x19e2d88)
            put(template+72, "BB", *read(effect+72, "BB"))
            put(template+80, "ffHBB", *read(effect+80, "ffHBB"))
            binding, = entries(links[effect+16]+16, 40)
            assert text(binding) == "duration" and read(binding+28, "i")[0] == 4
        # SlowBlend is private to the child. Supply its saved initial value.
        values, = (i for i, k in objects.items() if k == "hkbVariableValueSet")
        slow, = read(links[values+16]+16, "f")
        words, _ = bind_reals(put, graph, templates, [[80]]*3, 0x13f300)
        # All three pre-resolved bindings address the same word.
        for i in range(3):
            put(0x13f300+1024+256*i+64+28, "i", 0)
        put(words, "f", slow)
        u.mem_write(sub+0x620, bytes(u.mem_read(graph+0x620, 16)))
        super().__init__(native, None, False)
        self.begin()
        self.hooks.append(resolved_effects(native))
        put(CONTEXT+8, "Q", graph)
        native.call(0xb29f40, graph, CONTEXT)
        put(CONTEXT+8, "Q", 0)

    def snapshot(self):
        u, put = self.native.u, self.tracks.put
        array_at, = struct.unpack("<Q", u.mem_read(0x131098, 8))
        records, count = struct.unpack("<QI", u.mem_read(array_at, 12))
        assert count in (5, 7)
        outputs, child = {}, None
        self.native.offset(0)
        for j in range(count):
            node, owner = struct.unpack("<QQ", u.mem_read(records+144*j+88, 16))
            put(CONTEXT+8, "Q", owner)
            output = 0x1040000+j*0x2000
            u.mem_write(output, bytes(0x2000))
            self.tracks.output(output)
            if node in self.clips:
                function = 0xae87d0
            elif node in CLONES:
                source, dest = struct.unpack("<QQ", u.mem_read(node+96, 16))
                put(0x1060000, "QQ", outputs[dest], outputs[source])
                function = 0xb1b9c0
            else:
                put(0x1060000, "Q", child)
                function = {SM: 0xaf3710, CHILD: 0xaf3710, 0x941010: 0xacc560, 0x940010: 0xae7230}[node]
            self.native.call(function, node, CONTEXT, 0x1060000, output, limit=400000)
            outputs[node] = child = output
        assert node == SM
        put(CONTEXT+8, "Q", 0)
        put(0x1060148, "QQ", CONTEXT, child)
        self.native.call(0xacdd80, 0, 0x1060100)
        return [*super().snapshot(), base64.b64encode(u.mem_read(child+176, 48*56)).decode()]


def samples(native, assets, stream):
    files = [assets[k] for k in ("skeleton", "noncombatidle", "mt_idle", "idle-goatcall", "idleshake",
                                  "quadrupedbehavior", "goatproject")]
    native.u.mem_map(0x940000, 0x10000)
    try:
        probe = Goat(native, files)
        events = {2: [95], 40: [31], 60: [249], 90: [31]}
        frames = [(events.get(i, []), 1/30) for i in range(110)]
        result = machine_frames(native, 0x131000, probe.clips, frames, [0]*3, 1, None, probe.tracks, probe)
        stream.write(json.dumps(["goat", [base64.b64encode(raw).decode() for raw in files], frames, result["rows"]],
                                allow_nan=False).encode()+b"\n")
    finally:
        native.u.mem_unmap(0x940000, 0x10000)
