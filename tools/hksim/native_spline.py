"""AE sampleTracks against the original spline blocks, including float tracks."""
import base64
from contextlib import contextmanager
import json
import struct

from unicorn import x86_const as x

from native_movement import f32
from native_tracks import Tracks, IDENTITY, CONTEXT, OUTPUT
from reference_audit import inspect, members, payload


def relocate(native, raw, data, capacity=0x10000):
    start, objects, links = inspect(raw)
    anim, = (i for i, t in objects.items() if t == "hkaSplineCompressedAnimation")
    binding, = (i for i, t in objects.items() if t == "hkaAnimationBinding")
    body = bytearray(raw[start:])
    struct.pack_into("<Q", body, anim, native.base + 0x1a0bb88)
    for field in (88, 104, 152):
        struct.pack_into("<Q", body, anim+field, data + links[anim+field])
    # C4CD50 uses the per-track offset tables for selective sampling.
    for field in (120, 136):
        if anim+field in links:
            struct.pack_into("<Q", body, anim+field, data + links[anim+field])
    struct.pack_into("<Q", body, binding+24, data+anim)
    if binding+32 in links:
        struct.pack_into("<Q", body, binding+32, data+links[binding+32])
    assert len(body) <= capacity
    native.u.mem_write(data, bytes(body))
    return data+binding


def reference(rig, n):
    start, objects, links = inspect(rig)
    skel, = (i for i, t in objects.items() if t == "hkaSkeleton" and
             struct.unpack_from("<I", rig, start+i+64)[0] == n)
    return list(struct.iter_unpack("<12f", rig[start+links[skel+56]:][:48*n]))


def dragon(native, assets, stream):
    """Unfilled clip output, then the actual graph's fill and normalization pass."""
    assert len(assets["flight"]) == 13
    assert "meshes/actors/dragon/animations/dlc01/special_waterdiveexit.hkx" in assets["flight"]
    rig = assets["dragon"]
    ref = reference(rig, 84)
    output, job = 0x13b000, 0x13d000
    for name, raw in sorted(assets["flight"].items()):
        binding = relocate(native, raw, 0x1010000)
        anim, = struct.unpack("<Q", native.u.mem_read(binding+24, 8))
        duration, tracks = struct.unpack("<fI", native.u.mem_read(anim+20, 8))
        assert tracks == 83
        rows = []
        for i in range(9):
            time = f32(duration*i/8)
            f = Tracks(native, ref)
            f.bound_clip(binding, time, output)
            native.offset(0)
            native.call(0xae87d0, 0x138000, CONTEXT, 0, output, limit=300000)
            local = output+176
            assert int.from_bytes(native.u.mem_read(local+48*84, 16), "little") == (1 << 83)-1
            f.put(job+0x48, "QQ", CONTEXT, output)
            native.call(0xacdd80, 0, job)
            assert int.from_bytes(native.u.mem_read(local+48*84, 12), "little") == (1 << 96)-1
            rows.append([time, 1, base64.b64encode(native.u.mem_read(local, 48*84)).decode()])
        stream.write(json.dumps(["publish", name, base64.b64encode(rig).decode(),
                                 base64.b64encode(raw).decode(), 84, rows]).encode()+b"\n")


def fill(native, assets, stream):
    """AE8BCA flag 8: normal reference bones vs additive identity."""
    for key, names, n in (("draugr", ("mtidle", "2hmidle", "2gsidle"), 84),
                          ("riekling", ("lip_dst", "lip_th"), 86),
                          ("rig", ("wolf_face_offset",), 50)):
        rig = assets[key]
        ref = reference(rig, n)
        for name in names:
            raw = assets[name]
            binding = relocate(native, raw, 0x1010000)
            anim, = struct.unpack("<Q", native.u.mem_read(binding+24, 8))
            duration, tracks = struct.unpack("<fI", native.u.mem_read(anim+20, 8))
            rows = []
            for i in range(9):
                time = f32(duration*i/8)
                for flags in (0, 8):
                    # The normal 0x137000 output would overlap the clip at 0x138000.
                    output = 0x13b000
                    f = Tracks(native, ref)
                    f.bound_clip(binding, time, output)
                    f.put(0x138073, "B", flags)
                    scale = (1, .75, 1.25)[i%3]
                    f.put(0x1388a8, "f", scale)
                    native.offset(0)
                    native.call(0xae87d0, 0x138000, CONTEXT, 0, output, limit=300000)
                    local = output+176
                    bits = int.from_bytes(native.u.mem_read(local+48*n, 16), "little") & ((1 << (n+1))-1)
                    if flags or tracks == n:
                        assert bits == (1 << (n+1))-1
                    else:
                        assert not bits >> n and bits.bit_count() == tracks
                    if flags:
                        rows.append([time, scale, base64.b64encode(native.u.mem_read(local, 48*n)).decode()])
            stream.write(json.dumps(["fill", name, base64.b64encode(rig).decode(),
                                     base64.b64encode(raw).decode(), n, rows]).encode()+b"\n")


def wolf(native, assets, stream):
    """Two normal recovery clips and a shared, sparsely bound additive clip."""
    data = 0x1010000
    names = ("getupleft", "getupright", "wolf_face_offset")
    files = [assets[name] for name in names]
    bindings = [relocate(native, raw, data+0x10000*i) for i, raw in enumerate(files)]
    def generate(binding, time):
        f = Tracks(native, [IDENTITY]*50)
        f.bound_clip(binding, time)
        native.offset(0)
        native.call(0xae87d0, 0x138000, CONTEXT, 0, OUTPUT, limit=200000)
        return f.result()
    rows = []
    for side in range(2):
        for i in range(25):
            t, u = f32(i * 1.7333333492279053 / 24), f32(min(.3999999761581421, .16666670143604279+i/60))
            source = generate(bindings[side], t)
            face = generate(bindings[2], u)
            assert source["valid"] == (1 << 51)-1 and not source["additive"]
            assert face["valid"].bit_count() == 15 and face["additive"]
            for weight, mask in ((1, []), (.375, [j%4/4 for j in range(50)]), (1, [0]*50)):
                children = [dict(source, weight=1), dict(face, weight=weight, world=0, mask=mask)]
                result = Tracks(native, [IDENTITY]*50).blender(children)
                rows.append([side, t, u, weight, mask, source, face, result])
    from native_mapper import unpack
    from native_recovery import replay
    rig, character, behavior = (assets[key] for key in ("rig", "character", "behavior"))
    mapper, = (m for m in unpack(rig) if len(m[0]) == 50)
    start, objects, links = inspect(character)
    mask, = (i for i, t in objects.items() if t == "hkbBoneWeightArray" and i+48 in links)
    weights = struct.unpack_from("<50f", character, start+links[mask+48])
    assert sum(weights) == 15
    frames = []
    events = {2: [66], 23: [64], 48: [66], 73: [64], 78: [66]}
    for i in range(100):
        # Rounded anchors from the two mapped activation poses.
        points = ([[.2, -19, 11], [28, -37, 11], [29, -30, 3]] if i < 24 or i >= 72 else
                  [[-.2, -19, 11], [-29, -30, 3], [-28, -37, 11]])
        frames.append([int(34 <= i < 66), events.get(i, []), f32(1/30),
                       points, [.25, 0, 0]])
    left, right, offset = bindings
    start, objects, links = inspect(behavior)
    from native_annotations import annotations, array, event_ids
    events = event_ids(behavior, start, objects, links)
    tags = [annotations(raw, events) for raw in files]
    assert list(map(len, tags)) == [4, 5, 0]
    cues = {}
    for i, t in objects.items():
        if t != "hkbClipGenerator":
            continue
        name = behavior[start+links[i+56]:].split(b"\0", 1)[0].decode()
        if i+80 not in links:
            cues[name] = []
            continue
        cues[name] = [struct.unpack_from("<f4xi12xB", behavior, start+entry)
                      for entry in array(behavior, start, links, links[i+80]+16, 32)]
    names = ("ReanimateLeft", "Wolf face offset", "ReanimateRight", "GetUpLeft", "GetUpRight", "Death")
    mapped, playback = replay(native, [mapper[1]]*6, frames, mapper, [0, 11, 10], [cues[n] for n in names],
                              groups=[[1, 1]]*4, face=weights, crop=(.16666670143604279, 0),
                              bindings=[left, offset, right, left, right],
                              annotations=[tags[i] for i in (0, 2, 1, 0, 1)])
    assert len(mapped) == 6 and len(playback) == len(frames)
    echoes = [Tracks(native, [IDENTITY]*50).reentry(loop, .125, 1, 1.57, modes, f32(1/30), binding=left)
              for loop in (0, 1) for modes in ([(3, .4)], [(3, .4), (3, .25)])]
    files.extend([rig, character, behavior])
    stream.write(json.dumps(["wolf", [base64.b64encode(raw).decode() for raw in files], rows, frames, mapped, playback, echoes],
                            allow_nan=False).encode()+b"\n")


@contextmanager
def spline_scope(native):
    u, base = native.u, native.base
    arena = 0x1000000
    gs = u.reg_read(x.UC_X86_REG_GS_BASE)
    u.mem_map(arena, 0x110000)
    u.mem_map(base + 0x3272000, 4096)
    u.mem_map(base + 0x369a000, 4096)
    # Win64 TLS slot 0, with the C5382B function-local scale initialized.
    u.reg_write(x.UC_X86_REG_GS_BASE, arena)
    u.mem_write(arena + 0x58, struct.pack("<QQ", arena + 0x60, arena))
    u.mem_write(base + 0x3272f84, bytes(u.mem_read(base + 0x1a162c8, 4)))
    try:
        yield
    finally:
        u.reg_write(x.UC_X86_REG_GS_BASE, gs)
        u.mem_unmap(base + 0x369a000, 4096)
        u.mem_unmap(base + 0x3272000, 4096)
        u.mem_unmap(arena, 0x110000)


def wide_splines(native, archive):
    """Actual 19-track source bindings on the 7- and 10-bone character rigs."""
    cross = "meshes/dlc01/weapons/crossbow/"
    repo = "meshes/dungeons/dwemer/animated/dwerepository/"
    targets = [(cross+"animationsdwarven/crossbow_"+action+".hkx", cross+"character assets/skeleton.hkx", 10)
               for action in ("release", "reload")]
    targets.append((repo+"animations/trigger01.hkx", repo+"characterassets/skeleton.hkx", 7))
    with archive.open("rb") as source, spline_scope(native):
        index = dict(members(source))
        for name, skeleton, bones in targets:
            rig = payload(source, *index[skeleton])
            raw = payload(source, *index[name])
            ref = reference(rig, bones)
            binding = relocate(native, raw, 0x1010000)
            anim, = struct.unpack("<Q", native.u.mem_read(binding+24, 8))
            duration, tracks = struct.unpack("<fI", native.u.mem_read(anim+20, 8))
            assert tracks == 19 and native.u.mem_read(binding+40, 4) == bytes(4)
            rows = []
            for i in range(33):
                time = f32(duration*i/32)
                t = Tracks(native, ref)
                t.bound_clip(binding, time)
                native.offset(0)
                native.call(0xae87d0, 0x138000, CONTEXT, 0, OUTPUT, limit=300000)
                result = t.result()
                assert result["valid"] & ((1 << (bones+1))-1) == (1 << (bones+1))-1
                rows.append([time, result["tracks"][2:]])
            yield dict(name=name, rig=base64.b64encode(rig).decode(), bones=bones,
                       asset=base64.b64encode(raw).decode(), rows=rows)


def samples(native, archive, stream):
    u, base = native.u, native.base
    out, floats, data = 0x1004000, 0x1008000, 0x1010000
    count = 0
    assets = {"flight": {}, "staff": {}, "sabrecat": {}, "twohand": {}, "right": {}, "attack": {}, "goat": {}, "switch": {}}
    human_masks, spider_mask = {}, {}
    with spline_scope(native):
        with archive.open("rb") as source:
            for name, entry in list(members(source)):
                if not name.endswith(".hkx"):
                    continue
                raw = payload(source, *entry)
                if name == "meshes/actors/dragon/character assets/skeleton.hkx":
                    assets["dragon"] = raw
                if name == "meshes/actors/draugr/character assets/skeleton.hkx":
                    assets["draugr"] = raw
                if name == "meshes/actors/dlc02/riekling/character assets/skeleton.hkx":
                    assets["riekling"] = raw
                folder, _, filename = name.rpartition("/")
                if (name in ("meshes/actors/character/behaviors/weapequip.hkx",
                             "meshes/actors/character/characters/defaultmale.hkx",
                             "meshes/actors/character/character assets/skeleton.hkx") or
                        folder == "meshes/actors/character/animations" and
                        filename[:-4] in ("1hm_idle", "mrh_and_mlh_forceequip", "staff_idle", "h2h_equip")):
                    human_masks[filename[:-4]] = raw
                if name.startswith("meshes/actors/dwarvenspider/") and filename[:-4] in (
                        "dwarvenspiderbehavior", "dwarvenspidercenturion", "skeleton", "attack_spin", "idle_headparts"):
                    spider_mask[filename[:-4]] = raw
                if name.startswith("meshes/actors/goat/") and filename[:-4] in (
                        "skeleton", "goatproject", "quadrupedbehavior", "noncombatidle", "mt_idle", "idle-goatcall", "idleshake"):
                    assets["goat"][filename[:-4]] = raw
                if name in ("meshes/actors/character/defaultmale.hkx",
                            "meshes/actors/character/behaviors/1hm_behavior.hkx",
                            "meshes/actors/character/character assets/skeleton.hkx",
                            "meshes/actors/character/animations/1hm_attackright.hkx",
                            "meshes/actors/character/animations/1hm_attackrightintro.hkx"):
                    assets["attack"][filename[:-4]] = raw
                if (name in ("meshes/actors/dlc02/riekling/behaviors/rieklingbehavior.hkx",
                             "meshes/actors/dlc02/riekling/character assets/skeleton.hkx") or
                        folder == "meshes/actors/dlc02/riekling/animations" and filename[:-4] in ("mt_walkl", "mt_runl")):
                    assets["right"][filename[:-4]] = raw
                if (name in ("meshes/actors/character/behaviors/0_master.hkx",
                             "meshes/actors/character/characters/defaultmale.hkx",
                             "meshes/actors/character/character assets/skeleton.hkx") or
                        folder == "meshes/actors/character/animations" and filename[:-4] in ("sneakmtidle", "mlh_equip")):
                    assets["switch"][filename[:-4]] = raw
                if (name in ("meshes/actors/character/behaviors/0_master.hkx",
                             "meshes/actors/character/character assets/skeleton.hkx") or
                        folder == "meshes/actors/character/animations" and
                        filename[:-4] in ("stf_equip", "mrh_and_mlh_forceequip", "mrh_idle")):
                    assets["staff"][filename[:-4]] = raw
                if (name in ("meshes/actors/character/behaviors/staggerbehavior.hkx",
                             "meshes/actors/character/character assets/skeleton.hkx") or
                        folder == "meshes/actors/character/animations" and filename.startswith("2hm_staggerback")):
                    assets["twohand"][filename[:-4]] = raw
                if (name in ("meshes/actors/sabrecat/behaviors/quadrupedbehavior.hkx",
                             "meshes/actors/sabrecat/character assets/skeleton.hkx") or
                        folder == "meshes/actors/sabrecat/animations" and filename.startswith("staggerback")):
                    assets["sabrecat"][filename[:-4]] = raw
                if (folder == "meshes/actors/draugr/animations" and filename[:-4] in ("mtidle", "2hmidle", "2gsidle") or
                        folder == "meshes/actors/dlc02/riekling/animations" and filename[:-4] in ("lip_dst", "lip_th", "mt_bleedout_end")):
                    assets[filename[:-4]] = raw
                if name.startswith("meshes/actors/canine/animations/"):
                    assets[name.split("/")[-1][:-4]] = raw
                if name == "meshes/actors/canine/character assets wolf/skeleton.hkx":
                    assets["rig"] = raw
                if name == "meshes/actors/canine/characters wolf/wolf.hkx":
                    assets["character"] = raw
                if name == "meshes/actors/canine/behaviors wolf/wolfbehavior.hkx":
                    assets["behavior"] = raw
                if b"hkaSplineCompressedAnimation" not in raw:
                    continue
                start, objects, links = inspect(raw)
                for i, kind in objects.items():
                    if kind != "hkaSplineCompressedAnimation":
                        continue
                    if name.startswith("meshes/actors/dragon/animations/") and i+32 in links:
                        assets["flight"][name] = raw
                    body = bytearray(raw[start:])
                    assert len(body) <= 0x100000
                    struct.pack_into("<Q", body, i, base + 0x1a0bb88)
                    for field in (88, 104, 152):
                        struct.pack_into("<Q", body, i+field, data + links[i+field])
                    duration, bones, curves = struct.unpack_from("<fII", body, i+20)
                    frames, blocks, width = struct.unpack_from("<III", body, i+56)
                    assert 0 < bones <= 256 and curves <= 256
                    u.mem_write(data, bytes(body))
                    times = [0, duration]
                    for block in range(blocks):
                        first = (width-1)*block
                        length = min(width-1, frames-1-first)
                        times.append(f32(duration * (first + .3712345*length) / (frames-1)))
                        if block:
                            times.extend(f32(duration * (first + delta) / (frames-1))
                                         for delta in (-.001, 0, .001))
                    rows = []
                    for t in times:
                        u.mem_write(native.stack+40, struct.pack("<Q", floats))
                        u.mem_write(out, b"\x55" * (48*bones))
                        u.mem_write(floats, b"\x55" * (4*curves))
                        native.call(0xc4ca00, data+i, r8=out, r9=floats, xmm1=t, limit=2000 + 3000*(bones+curves))
                        result = u.mem_read(out, 48*bones) + u.mem_read(floats, 4*curves)
                        rows.append([t, base64.b64encode(result).decode()])
                    stream.write(json.dumps([name, base64.b64encode(raw).decode(), rows]).encode()+b"\n")
                    count += 1
        assert count == 6126, count
        fill(native, assets, stream)
        dragon(native, assets, stream)
        wolf(native, assets, stream)
        import native_mirror
        native_mirror.samples(native, archive, stream)
        import native_sparse
        native_sparse.riekling(native, assets, stream)
        import native_saved_blender
        for kind in ("staff", "sabrecat", "twohand", "right", "switch"):
            native_saved_blender.samples(native, assets[kind], stream, kind)
        for kind in ("leftMask", "rightMask"):
            native_saved_blender.samples(native, human_masks, stream, kind)
        native_saved_blender.samples(native, spider_mask, stream, "headMask")
        import native_attack
        native_attack.samples(native, assets["attack"], stream)
        import native_goat
        native_goat.samples(native, assets["goat"], stream)
