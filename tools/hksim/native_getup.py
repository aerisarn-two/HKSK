"""59762/63/66: initialize world-from-model, then align it to ground or world up."""
import struct
from unicorn import UC_HOOK_CODE
from native_tracks import CHARACTER, CONTEXT, IDENTITY, NODE, transform


def replay(native, mapper, settings, points, frames, up=(0, 0, 1), world_up=(0, 0, 1), mask=None, additive=False):
    from native_mapper import sample
    pose, count = mapper[1], len(mapper[2])
    bones = settings[6:]

    def run(tracks, graph, root, rag, bones, clips, arena):
        put, u = tracks.put, native.u
        def read(p, fmt):
            return struct.unpack("<"+fmt, u.mem_read(p, struct.calcsize("<"+fmt)))

        put(NODE, "Q", native.base+0x19e0830)
        put(NODE+80, "6f3h", *settings)
        put(arena+512+48, "4f", *up, 0)
        put(CHARACTER+96, "Q", root+256)
        put(root+272, "4f", *world_up, 0)
        put(rag+16, "Q", root+512)
        for j, index in enumerate(bones):
            if not 0 <= index < count:
                continue
            body = root+1024+j*1024
            put(arena+3328+4*index, "i", j)
            put(root+512+8*j, "Q", body)
            put(body+0x170, "16f", 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, *points[j], 0)

        # A get-up modifier reads the completed model but writes only track 0.
        out, data = root+128, arena+0x10000
        put(out, "Q", data)
        put(data, "II", 512+48*len(pose), 3)
        put(data+16, "4hfBB", 1, 1, 128, 48, 1, 0, 1)
        put(data+48, "4hfBB", len(pose), len(pose), 256, 48, 1, additive, 1)
        for j, local in enumerate(pose):
            put(data+256+j*48, "12f", *local)
        put(data+256+48*len(pose), "4I", *([0xffffffff]*4))
        rest = None
        if mask is not None:
            rest = [transform(.24*i, -.05*i, (i+1)%3) for i in range(len(pose))]
            put(arena+1024+56, "QII", arena+0x1d000, len(rest), len(rest))
            for i, t in enumerate(rest):
                put(arena+0x1d000+48*i, "12f", *t)
            put(data+256+48*len(pose), "I", mask)
        original = u.mem_read(data+256, 48*len(pose)+16)
        initial, rows = [], []
        at = native.base+0xb1039d
        hook = u.hook_add(UC_HOOK_CODE, lambda *_: initial.append(read(data+128, "12f")), begin=at, end=at)
        try:
            for reset, dt, generate, driver, world in frames:
                if reset:
                    native.call(0xb0fe50, NODE, CONTEXT)
                put(CHARACTER+48, "Q", rag+256 if driver else 0)
                native.call(0xb0fe70, NODE, CONTEXT, xmm2=dt)
                put(data+128, "12f", *world)
                initial.clear()
                if generate:
                    native.call(0xb10090, NODE, CONTEXT, out, limit=500000)
                    assert bool(read(data+60, "B")[0] & 1) == additive
                    assert u.mem_read(data+256, len(original)) == original
                rows.append([*read(NODE+112, "ffB"), initial[0] if initial else None, read(data+128, "12f")])
        finally:
            u.hook_del(hook)
        return dict(frames=frames, rows=rows, settings=settings, up=up, worldUp=world_up, points=points,
                    mask=mask, reference=rest)

    return sample(native, *mapper, activation=(False, [pose], bones), schedule=run)["activation"]


def settings_by_folder(archive):
    from reference_audit import inspect, members, payload
    settings = {}
    with archive.open("rb") as stream:
        for path, entry in list(members(stream)):
            if not path.endswith(".hkx"):
                continue
            data = payload(stream, *entry)
            if b"hkbGetUpModifier" not in data:
                continue
            base, objects, links = inspect(data)
            for k, tag in objects.items():
                if tag == "hkbGetUpModifier":
                    assert k+16 not in links and data[base+k+72]
                    config = struct.unpack_from("<6f3h", data, base+k+80)
                    settings.setdefault(path.split("/behaviors")[0], []).append(config)
    assert sum(map(len, settings.values())) == 46
    return settings


def cases(native, mapper, settings, synthetic=False):
    points = [[-1.125, 3.75, 4], [4, -2, 1], [1, 2, 3.625]]
    for k, params in enumerate(settings):
        frames = []
        for i in range(22):
            world = transform(.25*i, (.0, .002, .005, .87, 2, 3.14)[i % 6], (i//6) % 3)
            frames.append((i in (0, 17), .0625, i not in (2, 3, 10), i not in (6, 17), world))
        if synthetic and k == 1:
            yield replay(native, mapper, params, points, frames, up=(0, 1, 0), world_up=(.8, 0, .6))
        else:
            yield replay(native, mapper, params, points, frames)
        if synthetic:
            for additive in (False, True):
                yield replay(native, mapper, params, points, frames, mask=(0, 21, 42, 63)[k], additive=additive)
