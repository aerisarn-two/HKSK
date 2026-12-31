"""Stock 1HM attack release: initiate gate, capped transition and published spline poses."""
import base64
import json
import struct
from native_annotations import annotations, array, event_ids
from native_blender import bind_reals
from native_machine import (CLONES, QUEUE, SM, effect_registry, graph_nodes, machine,
                            machine_frames, resolved_effects)
from native_spline import reference, relocate
from native_tracks import CHARACTER, CONTEXT, REFERENCE, Tracks
from reference_audit import inspect


class Attack:
    def __init__(self, native, files):
        self.native = native
        rig, data, *animations, project = files
        base, objects, links = inspect(data)
        def read(field, fmt):
            return struct.unpack_from("<"+fmt, data, base+field)
        def text(field):
            return data[base+links[field]:].split(b"\0", 1)[0].decode()
        def entries(field, stride):
            return array(data, base, links, field, stride)
        root, = (i for i, t in objects.items() if t == "hkbStateMachine" and text(i+56) == "1HM_1stPAttackRightBehavior")
        states = [links[p] for p in entries(root+144, 8)]
        assert [read(s+104, "i")[0] for s in states] == [0, 1]
        assert all(s+64 not in links and s+72 not in links for s in states)
        edge, = entries(links[states[1]+80]+16, 72)
        effect = links[edge+32]
        event, target, _, _, priority, flags = read(edge+48, "4ihH")
        ids = event_ids(data, base, objects, links)
        assert event == ids[b"attackRelease"] and target == 0 and flags == 258 and edge+40 not in links
        assert read(root+104, "6i") == (1, -1, -1, -1, -1, -1)
        assert read(effect+90, "B")[0] == 2
        transition = (1, target, event, priority, flags, *read(edge, "ii"), *read(edge+16, "ii"), -1)
        self.tracks = t = Tracks(native, reference(rig, 99))
        u, put = native.u, t.put
        # Move the 99-bone reference out of the flat fixture's event queue.
        u.mem_write(0x1050000, bytes(u.mem_read(REFERENCE, 99*48)))
        put(CHARACTER+0x178, "Q", 0x1050000)
        put(CHARACTER+0x90, "Q", 0x1050000)
        u.mem_write(QUEUE, bytes(0x1000))
        machine(native, [transition], [], start=1, seconds=1, change=-1, capacity=32, tracks=t)
        put(QUEUE, "QIIII", QUEUE+64, 128, 0, 0, 0)
        put(CHARACTER+128, "Q", QUEUE)
        put(CHARACTER+0x22, "h", -1)
        put(CHARACTER+0x140, "Q", 0x139c00)
        put(0x139ca8, "f", 1)
        effect_registry(native)
        # B1B793 reads the project default from character+60 -> project+28.
        start, types, _ = inspect(project)
        saved, = (i for i, t in types.items() if t == "hkbProjectData")
        put(0x13f080+40, "B", project[start+saved+40])
        put(SM+0x6c, "i", -1)
        put(SM+0x7c, "i", -1)
        put(SM+0x98, "I", 2)
        graph, template = 0x131000, 0x13bd00
        self.clips = [0x13c010, 0x13c220]
        graph_nodes(native, graph, [self.clips[1], SM], self.clips, [0, 0], False, [(1, 1, [])]*2, [], True)
        gd, = (i for i, t in objects.items() if t == "hkbBehaviorGraphData")
        info = entries(gd+64, 4)
        put(graph+0x640, "QII", 0x1060000, len(info), len(info))
        put(0x1060000, f"{len(info)}I", *(read(p, "I")[0] for p in info))
        for i, (state, clip, raw) in enumerate(zip(states, self.clips, animations, strict=True)):
            put(0x138540+128*i, "QQQ", 0, 0, 0x139500+0x500*i if i else 0)
            put(0x138558+128*i, "Q", clip)
            source = links[state+88]
            assert objects[source] == "hkbClipGenerator" and not annotations(raw, ids)
            put(0x13e100-384+64*i+16, "Q", relocate(native, raw, 0x1070000+0x10000*i))
            put(clip+88, "6f", *read(source+88, "6f"))
            put(clip+114, "BB", *read(source+114, "BB"))
            cues = entries(links[source+80]+16, 32)
            assert len(cues) <= 6
            at = 0x13e800+256*i
            put(at+24, "I", len(cues))
            for j, cue in enumerate(cues):
                assert cue+16 not in links
                u.mem_write(at+64+32*j, data[base+cue:base+cue+32])
        put(template+72, "BB", *read(effect+72, "BB"))
        put(template+80, "ffHBB", *read(effect+80, "ffHBB"))
        for node, member in ((effect, "duration"), (links[states[0]+88], "playbackSpeed")):
            field, = entries(links[node+16]+16, 40)
            assert text(field) == member
        self.words, _ = bind_reals(put, graph, [template, self.clips[0]], [[80], [100]], 0x13f300)
        self.hook = resolved_effects(native)
        put(CONTEXT+8, "Q", graph)
        native.call(0xae7b20, self.clips[1], CONTEXT)
        native.call(0xb29f40, graph, CONTEXT)
        put(CONTEXT+8, "Q", 0)

    def begin(self, values):
        pass

    def close(self):
        self.native.u.hook_del(self.hook)

    def snapshot(self):
        u, put = self.native.u, self.tracks.put
        array_at, = struct.unpack("<Q", u.mem_read(0x131098, 8))
        records, count = struct.unpack("<QI", u.mem_read(array_at, 12))
        assert 2 <= count <= 4
        outputs, child = {}, None
        self.native.offset(0)
        for j in range(count):
            node, = struct.unpack("<Q", u.mem_read(records+144*j+88, 8))
            if node == SM:
                assert j == count-1 and child
                break
            child = 0x1040000+j*0x2000
            u.mem_write(child, bytes(0x2000))
            self.tracks.output(child)
            if node in self.clips:
                self.native.call(0xae87d0, node, CONTEXT, 0, child, limit=400000)
            else:
                assert node in CLONES
                source, dest = struct.unpack("<QQ", u.mem_read(node+96, 16))
                put(0x134000, "QQ", outputs[dest], outputs[source])
                self.native.call(0xb1b9c0, node, CONTEXT, 0x134000, child, limit=400000)
            outputs[node] = child
        assert node == SM
        put(0x134148, "QQ", CONTEXT, child)
        self.native.call(0xacdd80, 0, 0x134100)
        pending, = struct.unpack("<I", u.mem_read(SM+0xe8, 4))
        return [pending, base64.b64encode(u.mem_read(child+176, 48*99)).decode()]


def samples(native, assets, stream):
    files = [assets[k] for k in ("skeleton", "1hm_behavior", "1hm_attackright", "1hm_attackrightintro", "defaultmale")]
    schedules = []
    for hz, release, duration, speed in ((30, 2, .09, 1), (60, 15, .25, 1.25), (30, 7, .02, .75), (30, -1, .09, 1)):
        probe = Attack(native, files)
        frames = [([34] if i == release else [], 1/hz, [duration, speed]) for i in range(2*hz)]
        result = machine_frames(native, 0x131000, probe.clips, frames, [0, 0], 1, probe.words,
                                probe.tracks, probe, bound_effect=True)
        schedules.append([frames, result["rows"]])
    stream.write(json.dumps(["attack", [base64.b64encode(raw).decode() for raw in files], schedules],
                            allow_nan=False).encode()+b"\n")
