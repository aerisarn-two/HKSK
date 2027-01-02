"""BSOffsetAnimationGenerator acquisition, private sampling and retirement."""
import base64
import itertools
import struct

from unicorn import UC_HOOK_CODE, x86_const as x

from native_spline import relocate, spline_scope
from native_tracks import Tracks, NODE, CONTEXT, CHARACTER, CHILDREN, IDENTITY, transform
from reference_audit import members, payload


def vectors(native, archive):
    with archive.open("rb") as f:
        assets = {name: payload(f, *entry) for name, entry in list(members(f))
                  if name.endswith("/weaponadjustment.hkx")}
    assert len(assets) == 3
    with spline_scope(native):
        for name, raw in sorted(assets.items()):
            for bounds, refusals, delay in itertools.product(
                    ((0, 1), (.25, .25), (1, -1), (-.25, .5)), (0, 2, 20), (0, 3)):
                yield run(native, name, raw, bounds, refusals, delay)


def run(native, name, raw, bounds, refusals, delay):
    # Keep the original seven bone indices, including those above 63.
    t = Tracks(native, [IDENTITY]*80)
    put, u = t.put, t.u
    binding = relocate(native, raw, 0x13d000)
    def read(address, fmt):
        return struct.unpack("<"+fmt, u.mem_read(address, struct.calcsize("<"+fmt)))
    mapping, tracks = read(binding+32, "QI")
    assert tracks == 7 and len(raw) < 0x3000
    bones = read(mapping, "7h")
    assert max(bones) < t.count
    clip, table, entry, output = 0x138000, 0x138400, 0x138500, 0x13b000
    service, acquire, release = 0x138600, 0x138680, 0x138690
    put(clip, "Q", native.base+0x19e3418)
    put(clip+0x70, "H", 3)
    put(CHARACTER+0x68, "Q", table)
    put(table+16, "QII", table+32, 4, 4)
    put(table+32+3*8, "Q", entry)
    put(NODE, "Q", native.base+0x1a038e8)
    put(NODE+96, "Qfff", clip, 0, *bounds)
    put(NODE+120, "QIIQII", 0x13c100, 0, tracks, 0x13c300, 0, tracks)
    put(NODE+156, "iBB", -1, 1, 0)
    put(CHILDREN, "Q", output)
    put(service, "Q24xQQ", service, acquire, release)
    u.mem_write(acquire, b"\xc3")
    u.mem_write(release, b"\xc3")
    slot = native.base+0x325bb90
    old = bytes(u.mem_read(slot, 8))
    calls = []

    def callback(uc, address, size, data):
        if address == native.base+0xbb4edc:
            assert uc.reg_read(x.UC_X86_REG_CX) == 3
            calls.append("lookup")
            return
        if address == native.base+0xbb5146:
            # BB513A has already set the empty bit. Omit only the logger.
            calls.append("warning")
            uc.reg_write(x.UC_X86_REG_RIP, native.base+0xbb50ff)
            return
        assert uc.reg_read(x.UC_X86_REG_RCX) == service and uc.reg_read(x.UC_X86_REG_RDX) == CONTEXT
        assert uc.reg_read(x.UC_X86_REG_R8) == 3
        if address == acquire:
            calls.append("acquire")
            uc.reg_write(x.UC_X86_REG_RAX, int(i >= refusals))
        else:
            calls.append("release")

    source = [transform(.4*i, .17*i, i%3) for i in range(9)]
    initial = bytearray(struct.pack("<12f", *IDENTITY)*(t.count+2))
    for bone, value in zip((-2, -1, *bones), source):
        struct.pack_into("<12f", initial, 48*(bone+2), *value)
    t.output(output)
    put(slot, "Q", service)
    hooks = [u.hook_add(UC_HOOK_CODE, callback, begin=a, end=a)
             for a in (acquire, release, native.base+0xbb4edc, native.base+0xbb5146)]
    rows = []
    try:
        for batch in ((-.1, 0, .01, .06, .25, .250001, .49, .8, 1, 1.5, .15), (.15, .16, .6, 0)):
            for i, value in enumerate(batch):
                calls.clear()
                put(entry+16, "Q", binding if i >= delay else 0)
                put(NODE+104, "f", value)
                native.call(0xbb4b70 if i else 0xbb48a0, NODE, CONTEXT, limit=200000)
                state, = read(NODE+48, "Q")
                percentage, frame, empty, ready = read(NODE+152, "fiBB")
                count, = read(NODE+144, "I")
                indices = read(0x13c300, f"{count}h")
                u.mem_write(output+80, bytes(initial))
                mask = (1 << t.count)-1
                if i % 2:
                    mask ^= 1 << bones[i % tracks]
                u.mem_write(output+176+48*t.count, mask.to_bytes(16, "little"))
                native.offset(0)
                native.call(0xbb4c80, NODE, CONTEXT, CHILDREN, output)
                result = bytearray(u.mem_read(output+80, len(initial)))
                changed = []
                for bone in bones:
                    start = 48*(bone+2)
                    if result[start:start+48] != initial[start:start+48]:
                        changed.append([bone, struct.unpack_from("<12f", result, start)])
                        result[start:start+48] = initial[start:start+48]
                assert result == initial
                assert u.mem_read(output+176+48*t.count, 16) == mask.to_bytes(16, "little")
                last = i == len(batch)-1
                if last:
                    native.call(0xbb4940, NODE, CONTEXT)
                    assert not any(read(NODE+128, "I12xI16xB"))
                rows.append(dict(value=value, available=i >= delay, admitted=i >= refusals, last=last,
                                 state=state, percentage=percentage, frame=frame, empty=empty, ready=ready,
                                 indices=indices, calls=calls.copy(), invalid=bones[i % tracks] if i % 2 else -1,
                                 changed=changed))
    finally:
        for hook in hooks:
            u.hook_del(hook)
        u.mem_write(slot, old)
    return dict(name=name, asset=base64.b64encode(raw).decode(), bones=bones, source=source,
                bounds=bounds, rows=rows)
