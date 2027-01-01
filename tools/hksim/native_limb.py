"""BSLimbIKModifier: real BB8930, service scale and pose writeback."""
import itertools
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_machine import STUB
from native_tracks import CHARACTER, CONTEXT, IDENTITY, NODE, OUTPUT, Tracks, transform
from native_twist import skeleton


def vectors(native):
    u = native.u
    address = native.base + 0x32664f8
    collision = native.base + 0x21a3e00
    old = [(p, bytes(u.mem_read(p, 8))) for p in (address, collision)]
    service = 0x13b000
    batch, graph, actor, world, group = (service+i for i in (0x80, 0x100, 0x500, 0x600, 0x800))
    put = native.movement.put

    def point(p):
        return struct.unpack("<3f", u.mem_read(p, 12))

    def query(u, ip, size, data):
        # Supply allocator, actor group, cell world, broadphase and world
        # query. Run both Skyrim service methods and the scratch destructor.
        pc = ip-native.base
        arg = u.reg_read(x.UC_X86_REG_RDX)
        if pc == 0x5527fb:
            u.reg_write(x.UC_X86_REG_RAX, batch)
            resume = 0x55282d
        elif pc == 0x5528b2:
            put(arg, "I", 0xabc00008)
            u.reg_write(x.UC_X86_REG_RAX, arg)
            resume = pc+5
        elif pc == 0x5528ca:
            u.reg_write(x.UC_X86_REG_RAX, world)
            resume = pc+5
        elif pc in (0x5528e6, 0x552912, 0x552925):
            u.reg_write(x.UC_X86_REG_RAX, {0x5528e6: 0, 0x552912: world,
                                          0x552925: 0 if mode == "refused" else 128}[pc])
            resume = pc+6
        elif pc == 0x5529b2:
            bounds.extend([point(arg), point(arg+16)])
            resume = pc+6
        elif pc == 0x552ca6:
            assert bounds and struct.unpack("<Q", u.mem_read(group+0x1d0+43*8, 8))[0] == 0x10002200e
            fraction = hits[len(rays)]
            rays.append([point(arg), point(arg+16), struct.unpack("<I", u.mem_read(arg+36, 4))[0]])
            if fraction is not None:
                put(arg+48, "5f", 0, 0, -1, 0, fraction)
                put(u.reg_read(x.UC_X86_REG_RBP)-0x50, "Q", actor)
            resume = pc+6
        else:
            assert pc == 0x552e8d and u.reg_read(x.UC_X86_REG_RCX) == batch
            resume = pc+5
        u.reg_write(x.UC_X86_REG_RIP, native.base+resume)

    hooks = [u.hook_add(UC_HOOK_CODE, query, begin=native.base+i, end=native.base+i)
             for i in (0x5527fb, 0x5528b2, 0x5528ca, 0x5528e6, 0x552912, 0x552925, 0x5529b2, 0x552ca6, 0x552e8d)]
    try:
        for start, gain, rotated, limit in itertools.product((0, 1, 3), (.01, .25, 1), (False, True), (15, 90)):
            end = start+4
            parents = list(range(-1, end))
            pose = [transform(.15*i, .13*(i+1) if rotated else 0, i % 3) for i in range(end+1)]
            for i, t in enumerate(pose):
                t[:3] = [.5*i, -18-i, 2-i]
                t[8:11] = [1]*3
            frame = transform(.75, .37, 1) if rotated else IDENTITY
            t = Tracks(native, pose)
            skeleton(put, parents)
            put(CHARACTER+0x180, "II", len(pose), len(pose))
            put(CHARACTER+0x60, "Q", service+64)
            put(service+80, "4f", 0, 0, 1, 0)
            put(service, "Q", native.base+0x18eab58)
            put(collision, "Q", group)
            put(CHARACTER+0x58, "Q", graph)
            put(graph+0x30, "Q", graph+0x100)
            put(graph+0x310, "Q", actor)
            put(actor+0x1a, "B", 0x3e)
            put(actor+0x60, "Q", actor)
            put(world+0x88, "Q", world)
            put(STUB+32, "Q", native.machine_scratch)
            settings = [start, end, limit, gain, .75, 12]
            put(NODE+80, "ffhhfff", limit, 2, start, end, gain, .75, 12)
            native.call(0xbb8860, NODE, CONTEXT)
            assert not any(u.mem_read(NODE+84, 4))
            rows = []
            for mode, dt, hits in [
                ("absent", .03, []), ("refused", .04, []), ("miss", 0, [None]*5),
                ("hit", .033, [None, .98, None, .95, .97]), ("hit", .0625, [.99, .9, .8, None, .8]),
                ("absent", .02, []), ("refused", .02, []), ("miss", .016, [None]*5),
                ("hit", 0, [None, None, .25, .6, .5]), ("hit", .1, [.6, None, None, None, None]),
                ("miss", .125, [None]*5), ("miss", .25, [None]*5)]:
                bounds, rays = [], []
                put(address, "Q", 0 if mode == "absent" else service)
                t.output(OUTPUT, [frame, IDENTITY, *pose])
                native.call(0xbb8920, NODE, CONTEXT, xmm2=dt)
                native.call(0xbb8930, NODE, CONTEXT, OUTPUT, limit=200000)
                assert len(rays) == len(hits)
                angle, = struct.unpack("<f", u.mem_read(NODE+84, 4))
                rows.append(dict(mode=mode, dt=dt, hits=hits, bounds=bounds, rays=rays,
                                 angle=angle, tracks=t.result()["tracks"]))
            native.call(0xbb8870, NODE, CONTEXT)
            assert not any(u.mem_read(NODE+104, 4))
            yield dict(parents=parents, pose=pose, world=frame, settings=settings, rows=rows)
    finally:
        for hook in hooks:
            u.hook_del(hook)
        for p, data in old:
            u.mem_write(p, data)
