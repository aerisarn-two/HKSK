"""Sparse normal local poses through 59528, 59952 and interrupted effects."""
import base64
import itertools
import json
import struct
from native_tracks import Tracks, transform, CONTEXT, NODE, IDENTITY, OUTPUT


class EffectProbe:
    """Run the active clip/effect generations on the actual 58510 stack."""
    collect = True
    arena = 0x9d0000

    def __init__(self, tracks, graph, clips, overlays):
        from native_blender import overlay_assets
        from native_tree import blender_node
        self.tracks, self.graph, self.clips = tracks, graph, clips
        tracks.u.mem_map(self.arena, 0x4000)
        self.assets = overlay_assets(tracks.put, overlays, self.arena)
        self.parent = self.arena+0x1000
        self.inputs = self.arena+0x1400
        self.body = self.arena+0x1600
        self.world = .5 if len(overlays[0][1]) == 4 else 0
        blender_node(tracks.native, self.parent, [0, 0], 0, [1, self.world])
        tracks.put(self.parent+120, "I", 2)
        tracks.put(self.parent+148, "I", 2)
        tracks.put(self.parent+288, "4B", 1, 0, 1, 0)
        tracks.put(self.parent+448, "f", 1)
        tracks.put(self.parent+576, "f", .625)
        tracks.output(self.body, [IDENTITY]*6)

    def begin(self):
        pass

    def snapshot(self):
        from native_machine import SM, CLONES
        t = self.tracks
        def read(p, fmt):
            return struct.unpack("<"+fmt, t.u.mem_read(p, struct.calcsize("<"+fmt)))
        records, count = read(read(self.graph+0x98, "Q")[0], "QI")
        saved = bytes(t.u.mem_read(OUTPUT, 512))
        t.put(CONTEXT+8, "Q", self.graph)
        length = t.visit(SM, .025, 0x133000, .625, .625*self.world)
        inherited = [read(OUTPUT+0x108+32*i, "4f") for i in range(length)]
        t.put(CONTEXT+8, "Q", 0)
        t.u.mem_write(OUTPUT, saved)
        t.u.mem_write(self.arena+0x2000, bytes(0x2000))
        outputs = {}
        t.native.offset(0)
        for i in range(count):
            node, = read(records+144*i+0x58, "Q")
            output = self.arena+0x2000+i*512
            t.output(output)
            if node in self.clips:
                t.native.call(0xae87d0, node, CONTEXT, 0, output)
            elif node in CLONES:
                source, dest = read(node+96, "QQ")
                t.put(self.inputs, "QQ", outputs[dest], outputs[source])
                t.native.call(0xb1b9c0, node, CONTEXT, self.inputs, output)
            else:
                assert node == SM and i == count-1
                t.put(self.inputs, "QQ", self.body, child)
                t.native.call(0xb01df0, self.parent, CONTEXT, self.inputs, output)
                return [t.result(child), t.result(output), self.world, inherited]
            outputs[node] = child = output
        raise AssertionError("Missing state machine")

    def close(self):
        self.tracks.u.mem_unmap(self.arena, 0x4000)


def temporal(native):
    from native_machine import graph_steps
    for kinds, dense, sync, schedule in itertools.product(
            ("AAAA", "AAAN", "ANAA", "NAAA", "NAAN", "AANN"), (False, True), (False, True),
            ((1, 3, 5), (1, 1, 1), (0, 9, 18))):
        maps = [[0, 2], [1, 2], [3, 0], [1, 3]] if not dense else [[0, 1, 2, 3]]*4
        overlays = [(kind == "A", mapping) for kind, mapping in zip(kinds, maps)]
        specs = [(1, 1, [(0, .125), (1, .5)]), (1.5, 1, [(0, .2), (1, .875)])]*2
        frames = [([1]*schedule.count(i), .0625) for i in range(28)]
        yield graph_steps(native, [(.125, 5), (.625, 10)], frames, [0]*4, seconds=.5, mode=1,
                          sync=specs, flags=[2 if sync else 0]*4, overlays=overlays)


def interleaved(native):
    """Interleaved animation data with fewer transform tracks than output bones."""
    for n in (4, 33, 46):
        ref = [transform(.4 + i*.12, 0) for i in range(n)]
        for mapping, mirror, fill, additive, i in itertools.product(
                ([], [n-1], [n-1, 0], [1, n-1, 2]), (False, True), (False, True), (False, True), range(5)):
            indices = mapping or list(range(n-1))
            keys = [transform(.013*j, .087*j, j%3, -1 if j%4 else 1) for j in range(5*len(indices))]
            args = dict(keys=keys, mapping=indices, implicit=not mapping, time=(0,.137,.5,.861,1)[i],
                        world=IDENTITY, delta=IDENTITY, scale=(1,.7,1.4,.51,1)[i], additive=additive, fill=fill)
            if mirror:
                args["pairs"] = [0, *range(n-1, 0, -1)]
            yield dict(**args, reference=ref, result=Tracks(native, ref).clip(**args))


def wide_clips(native):
    """Unmapped source tracks past the output width still affect frame stride."""
    for bones, tracks in ((7, 19), (10, 19), (31, 32), (32, 35), (33, 37)):
        ref = [transform(.4 + i*.12, 0) for i in range(bones)]
        keys = [transform(.013*j, .087*j, j%3, -1 if j%4 else 1) for j in range(5*tracks)]
        for fill, additive, time in itertools.product((False, True), (False, True), (0, .137, .5, .861, 1)):
            args = dict(keys=keys, mapping=list(range(tracks)), implicit=True, time=time,
                        world=IDENTITY, delta=IDENTITY, scale=1, additive=additive, fill=fill)
            result = Tracks(native, ref).clip(**args)
            assert result["valid"] & ((1 << (bones+1))-1) == (1 << (bones+1))-1
            yield dict(**args, reference=ref, result=result)


def vectors(native):
    for n in (4, 33, 46):
        def tracks(k):
            return [transform((k+1)*.43 + j*.01, (.17*j + k*.8) % 4, (k+j) % 3,
                              -1 if (k+j) % 4 == 0 else 1) for j in range(n+2)]

        reference = tracks(4)[2:]
        full = (1 << (n+1))-1
        a, b = [sum(1 << i for i in range(n) if i % 4 in slots) for slots in ((0, 1), (1, 2))]
        for pair, weight, masked, threshold in itertools.product(
                ((a,b), (b,a), (full,b), (a,full), (0,b), (a,0), (a,), (a,b,1 << (n-1))),
                (0, 1.1920928955078125e-7, .23, 1), (False, True), (0, .72)):
            children = [dict(tracks=tracks(i), valid=v, weight=weight if i == 0 else .6,
                             mask=([0, .4, 1, .2] if masked else [])) for i, v in enumerate(pair)]
            result = Tracks(native, reference).blender(children, threshold)
            yield dict(children=children, threshold=threshold, reference=reference, result=result)

        for kinds, bits, weights, masked in itertools.product(
                ("NA", "AN", "AA", "NAA", "NAN", "AAA"),
                ((a,b,a), (full,b,a), (a,full,b), (0,b,full), (a,(full >> 1)^a,b)),
                ((1,.375,.63), (.3,0,.7), (0,.67,.23), (0,0,0), (.3,2**-23,.11)),
                (False, True)):
            children = [dict(tracks=tracks(i), valid=bits[i], weight=weights[i], additive=k == "A",
                             mask=([0, .4, 1, .2] if masked else [])) for i, k in enumerate(kinds)]
            threshold = .72 if masked else 0
            result = Tracks(native, reference).blender(children, threshold)
            yield dict(children=children, threshold=threshold, reference=reference, result=result, overlays=kinds)

        for pair, age, curve in itertools.product(
                ((a,b), (b,a), (full,b), (a,full), (0,b), (a,0), (0,0), (a,full >> 1 ^ a)),
                (0, .17, .5, 1), range(4)):
            source, valid = tracks(0), pair[0]
            layers = []
            for i, bits in enumerate((pair[1], a, b)):
                dest = tracks(i+1)
                options = dict(age=age, remaining=1-age, curve=curve, flags=(0, 1, 4)[i])
                result = Tracks(native, reference).transition([dest, source], validity=[bits,valid], **options)
                layers.append(dict(dest=dest, valid=bits, result=result, **options))
                source, valid = result["tracks"], result["valid"]
            yield dict(source=tracks(0), valid=pair[0], layers=layers)


def differences(native):
    """Consume the exact pass output, including the dense-path bit, in a sparse parent."""
    for n in (4, 33, 46):
        def tracks(k):
            return [transform((k+1)*.19 + j*.013, (.41*j + k*.7) % 4, (k+j) % 3,
                              -1 if (k+j) % 5 == 0 else 1) for j in range(n+2)]

        reference = tracks(4)[2:]
        full = (1 << (n+1))-1
        a = sum(1 << i for i in range(n) if i % 4 in (0,1))
        b = sum(1 << i for i in range(n) if i % 4 in (1,2))
        masks = ((a,b), (full,b), (a,full), (0,b), (a,0), (a,(full >> 1)^a), (full,full))
        for pair, w, masked, kinds in itertools.product(masks, (0,.23,1), (False,True), ("NS","NNS","NAS")):
            children = [dict(tracks=tracks(i), valid=pair[1] if k == "S" else pair[0] if not i else b,
                             weight=w if k == "S" else .45, additive=k == "A",
                             mask=([0,.4,1,.2] if masked else [])) for i,k in enumerate(kinds)]
            threshold = .67 if masked else 0
            result = Tracks(native, reference).blender(children, threshold, subtract=True)
            parent = [dict(tracks=tracks(3), valid=a, weight=1), dict(result, weight=.57)]
            nested = Tracks(native, reference).blender(parent)
            yield dict(children=children, threshold=threshold, reference=reference, result=result,
                       overlays=kinds, base=parent[0], nested=nested)
        for pair, age, kinds in itertools.product(masks, (0,.23,1), ("AAAA","AAAN","ANAA","NAAA")):
            source, valid, hint = tracks(0), pair[0], kinds[0] == "A"
            layers = []
            for i, bits in enumerate((pair[1], a, b)):
                dest, delta = tracks(i+1), kinds[i+1] == "A"
                options = dict(age=age, remaining=1-age, curve=i, flags=(0, 1, 4)[i])
                result = Tracks(native, reference).transition([dest, source], validity=[bits,valid],
                                                              additive=[delta,hint], **options)
                layers.append(dict(dest=dest, valid=bits, additive=delta, result=result, **options))
                source, valid, hint = result["tracks"], result["valid"], result["additive"]
            yield dict(source=tracks(0), valid=pair[0], additive=kinds[0] == "A", layers=layers)


def riekling(native, assets, stream):
    """Keep live output pointers across clip, blender, interrupted effects and graph publication."""
    from native_spline import reference, relocate
    files = [assets[key] for key in ("lip_dst", "lip_th", "mt_bleedout_end")]
    rig = assets["riekling"]
    ref = reference(rig, 86)
    # Keep descriptors beyond the 86-bone reference pose.
    children, states, inputs = 0x137000, 0x137080, 0x137100
    bindings = [relocate(native, raw, 0x1010000+0x10000*i) for i, raw in enumerate(files)]
    rows = []
    for kind, sequence in itertools.product(("effect", "blender"), ((0,1,2), (0,2,1), (2,1,0))):
        samples = []
        for step in range(13):
            f = Tracks(native, ref)
            native.u.mem_write(0x1040000, bytes(0xa000))
            addresses = [0x1040000+0x2000*i for i in range(5)]
            a, b, c, out, final = addresses
            age = step/32
            for i, index in enumerate(sequence):
                if i == 2 and (kind == "blender" or step < 4):
                    break
                f.bound_clip(bindings[index], age if i < 2 else age-.125, addresses[i])
                native.offset(0)
                native.call(0xae87d0, 0x138000, CONTEXT, 0, addresses[i], limit=300000)
            f.output(out)
            if kind == "blender":
                f.put(NODE+96, "QIIQII", children, 2, 2, states, 2, 2)
                f.put(NODE+148, "I", 2)
                for i, weight in enumerate((.25, .75)):
                    desc = 0x138000+i*512
                    f.put(children+8*i, "Q", desc)
                    f.put(states+2*i, "BB", 1, 0)
                    f.put(desc+56, "Qff", 0, weight, 1)
                    f.put(inputs+8*i, "Q", addresses[i])
                native.call(0xb01df0, NODE, CONTEXT, inputs, out, limit=500000)
            else:
                f.put(NODE+96, "QQ", children, children+16)
                for dest, source, output, t in ((b,a,out,age), (c,out,final,age-.125)):
                    if t < 0:
                        break
                    f.output(output)
                    f.put(NODE+128, "ff", .5-t, t)
                    f.put(inputs, "QQ", dest, source)
                    native.call(0xb1b9c0, NODE, CONTEXT, inputs, output, limit=500000)
                    out = output
            local = out+176
            bits = int.from_bytes(native.u.mem_read(local+48*86, 12), "little") & ((1<<86)-1)
            job = 0x13d000
            f.put(job+72, "QQ", CONTEXT, out)
            native.call(0xacdd80, 0, job)
            samples.append([hex(bits), base64.b64encode(native.u.mem_read(local, 48*86)).decode()])
        rows.append([kind, sequence, samples])
    stream.write(json.dumps(["sparse", [base64.b64encode(raw).decode() for raw in [rig, *files]], rows]).encode()+b"\n")
