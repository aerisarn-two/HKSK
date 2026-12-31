"""Flag 4: character mirror creation and per-track reflection in AE 59257."""
import base64
import itertools
import json
import posixpath
import struct

from unicorn import UC_PROT_READ, UC_PROT_WRITE
from unicorn import x86_const as x

from native_machine import STUB
from native_movement import f32
from native_spline import relocate
from native_tracks import Tracks, CHARACTER, CONTEXT, IDENTITY
from reference_audit import inspect, members, payload


def clocks(native):
    """AEA55F uses the parent of bone zero for both frames, independent of the rig's pairs."""
    reference = [[0, 0, 0, 0], [.5, .1, -.2, .4], [.25, .7, .3, 1.3]]
    for mode, flags, rate, scale in itertools.product((0, 1, 3), (4, 5, 36), (-1, 1.5), (.75, 1)):
        f = Tracks(native, [IDENTITY])
        f.mirror_x([0])
        yield f.clock(1, .125, rate, mode, [.125, 1/30, .65, .25]*4, reference, scale, flags=flags)


def initialize(native):
    # Execute the 24 quaternion stores between the CRT guard and footer.
    u, base = native.u, native.base
    u.mem_protect(base+0x3270000, 4096, UC_PROT_READ | UC_PROT_WRITE)
    u.emu_start(base+0xbfcfac, base+0xbfd103, count=128)
    assert u.reg_read(x.UC_X86_REG_RIP) == base+0xbfd103
    u.mem_protect(base+0x3270000, 4096, UC_PROT_READ)


def character(native, data, rig):
    start, objects, links = inspect(data)
    info, = (i for i, t in objects.items() if t == "hkbMirroredSkeletonInfo")
    axis = struct.unpack_from("<4f", data, start+info+16)
    count, = struct.unpack_from("<I", data, start+info+40)
    pairs = struct.unpack_from(f"<{count}h", data, start+links[info+32]) if count else []
    start, objects, links = inspect(rig)
    n, skel = max((struct.unpack_from("<I", rig, start+i+48)[0], i)
                  for i, t in objects.items() if t == "hkaSkeleton")
    assert count in (0, n)
    parents = struct.unpack_from(f"<{n}h", rig, start+links[skel+24])
    ref = list(struct.iter_unpack("<12f", rig[start+links[skel+56]:][:48*n]))
    f = Tracks(native, ref)
    f.put(STUB+32, "Q", native.machine_scratch)
    setup, skeleton, settings = CHARACTER+0x100, CHARACTER+0x140, 0x139000
    f.put(skeleton+24, "QIIQI", settings+512, n, n, 0, n)
    f.put(settings+512, f"{n}h", *parents)
    f.put(setup+64, "Q", 0x138800)
    f.put(0x1388a0, "Q", settings)
    f.put(settings+16, "4fQII", *axis, settings+64, count, count)
    if pairs:
        f.put(settings+64, f"{count}h", *pairs)
    native.call(0xaffeb0, setup, limit=500000)
    mirror, = struct.unpack("<Q", native.u.mem_read(setup+72, 8))
    mapping, _, _, size, axes = struct.unpack("<QQQQQ", native.u.mem_read(mirror+16, 40))
    assert size == n
    assert struct.unpack(f"<{n}h", native.u.mem_read(mapping, 2*n)) == (pairs or tuple(range(n)))
    return f, n, list(struct.iter_unpack("<4f", native.u.mem_read(axes, (n+1)*16)))


def samples(native, archive, stream):
    initialize(native)
    with archive.open("rb") as source:
        files = dict(members(source))
        characters, clips, overlays = {}, {}, {}
        for path, entry in files.items():
            if not path.startswith("meshes/actors/") or not path.endswith(".hkx"):
                continue
            parent = path.split("/")[-2]
            if "/animations/" in path:
                raw = payload(source, *entry)
                if b"hkaAnimationBinding" in raw:
                    base, objects, _ = inspect(raw)
                    if any(t == "hkaAnimationBinding" and raw[base+i+64] == 1 for i, t in objects.items()):
                        overlays.setdefault(path.split("/animations/")[0], []).append((path, path))
                continue
            if not parent.startswith(("characters", "behaviors")):
                continue
            raw = payload(source, *entry)
            if b"hkbMirroredSkeletonInfo" not in raw and b"hkbClipGenerator" not in raw:
                continue
            base, objects, links = inspect(raw)
            root = path.rsplit("/", 2)[0]
            def text(field):
                return raw[base+links[field]:].split(b"\0", 1)[0].decode()
            def asset(field):
                return posixpath.normpath(root+"/"+text(field).lower().replace("\\", "/"))
            for i, t in objects.items():
                if t == "hkbCharacterStringData" and b"hkbMirroredSkeletonInfo" in raw:
                    characters[path] = (raw, asset(i+168))
                if t == "hkbClipGenerator" and raw[base+i+115] & 4:
                    key = root, "wolf" in parent
                    clips.setdefault(key, []).append((text(i+56), asset(i+72)))
        assert sum(map(len, clips.values())) == 200
        assert sum(map(len, overlays.values())) == 21
        encode = lambda data: base64.b64encode(data).decode()
        for path, (data, skeleton) in sorted(characters.items()):
            rig = payload(source, *files[skeleton])
            f, n, axes = character(native, data, rig)
            rows = []
            root, folder, _ = path.rsplit("/", 2)
            # Flag 4 is a controlled input on additive bindings, not a saved flag.
            for name, asset in clips.get((root, "wolf" in folder), []) + overlays.get(root, []):
                raw = payload(source, *files[asset])
                binding = relocate(native, raw, 0x1010000)
                anim, = struct.unpack("<Q", native.u.mem_read(binding+24, 8))
                duration, tracks = struct.unpack("<fI", native.u.mem_read(anim+20, 8))
                additive = native.u.mem_read(binding+64, 1)[0]
                assert tracks <= n and additive == int(name == asset)
                phases = []
                out = 0x13b000
                for fraction in (0, .125, .3712345, .75, 1):
                    time = f32(duration*fraction)
                    f.bound_clip(binding, time, out)
                    f.put(0x138073, "B", 4)
                    native.offset(0)
                    native.call(0xae87d0, 0x138000, CONTEXT, 0, out, limit=500000)
                    assert native.u.mem_read(out+76, 1)[0] & 1 == additive
                    local = out+176
                    mask = int.from_bytes(native.u.mem_read(local+48*n, 16), "little") & ((1 << (n+1))-1)
                    phases.append([time, hex(mask), encode(native.u.mem_read(local, 48*n))])
                rows.append([name, encode(raw), phases, additive])
            stream.write(json.dumps(["mirror", path, encode(rig), encode(data), n, axes, rows]).encode()+b"\n")
