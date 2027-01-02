"""Synthetic, fully populated hkbGeneratorOutput fixtures for the AE differential check."""
import hashlib
import itertools
import json
import math
import struct


IDENTITY = [0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 0]
NODE, CONTEXT, CHARACTER, REFERENCE = 0x135000, 0x135100, 0x135200, 0x135400
CHILDREN, STATES, INPUTS, OUTPUT = 0x136000, 0x136080, 0x136100, 0x137000


def transform(i, angle, axis=2, sign=1):
    q = [0, 0, 0, sign * math.cos(angle / 2)]
    q[axis] = sign * math.sin(angle / 2)
    return [i, 1-i, i*.25, 0, *q, 1+i*.01, 1, 1-i*.02, 0]


class Tracks:
    def __init__(self, native, reference):
        self.native = native
        self.u = native.u
        self.count = len(reference)
        assert 0 < self.count <= 127
        self.u.mem_write(NODE, bytes(0xb000))
        self.put(CONTEXT, "Q", CHARACTER)
        self.put(CHARACTER + 0x50, "Q", CHARACTER + 0x100)
        self.put(CHARACTER + 0x120, "Q", CHARACTER + 0x140)
        self.put(CHARACTER + 0x178, "Q", REFERENCE)
        self.put(CHARACTER + 0x88, "QQ", REFERENCE - 48, REFERENCE)
        self.put(REFERENCE - 48, "12f", *IDENTITY)
        for i, t in enumerate(reference):
            self.put(REFERENCE + 48*i, "12f", *t)

    def put(self, address, fmt, *values):
        self.u.mem_write(address, struct.pack("<" + fmt, *values))

    def graph(self, nodes):
        graph, infos = 0x131000, 0x132000
        self.u.mem_write(graph, bytes(0x3000))
        self.put(CHARACTER + 0x58, "Q", graph)
        self.put(graph + 0x12c, "B", 1)
        self.put(graph + 0x98, "QQ", graph + 0x200, graph + 0x210)
        self.put(graph + 0x200, "Q", infos)
        self.put(graph + 0x210, "QII", graph + 0x300, len(nodes), 7)
        self.u.mem_write(graph + 0x300, b"\xff"*128)
        for i, node in enumerate(nodes):
            self.put(graph + 0x300 + 16*((node >> 4) & 7), "QQ", node, i)
            self.put(infos + 144*i + 0x58, "Q", node)
            self.put(infos + 144*i + 0x88, "B", 1)

    def retire(self, targets, done, detached=-1):
        # 59398 walks the actual effect stack, then 59384 rewires the survivor.
        n = len(targets)
        effects = [OUTPUT + 0x110*i for i in range(n)]
        self.graph(effects)
        machine = 0x134000
        self.u.mem_write(machine, bytes(0x1000))
        self.put(machine + 0xb0, "QII", CHILDREN, n, n)
        self.put(machine + 0x90, "QII", machine + 0x200, n, n)
        self.put(machine + 0xa8, "Q", machine + 0x300)
        self.put(machine + 0x300, "QII", machine + 0x400, n, 7)
        self.u.mem_write(machine + 0x400, b"\xff"*128)
        for i, effect in enumerate(effects):
            state = machine + 0x500 + i*0x80
            self.put(machine + 0x200 + i*8, "Q", state)
            self.put(machine + 0x400 + 16*i, "QQ", i, i)
            self.put(state + 0x50, "QQ", machine + 0x900, REFERENCE + i*16)
            self.put(state + 0x68, "I", i)
            self.put(machine + 0x910, "Q", machine + 0xa00)
            self.put(effect, "Q", self.native.base + 0x19e2d88)
            self.put(effect + 0x60, "QQ", effects[i-1] if i and i != detached else REFERENCE - 16,
                     REFERENCE + targets[i]*16)
            self.put(effect + 0x80, "ff", 0 if done & (1 << i) else .3, .2)
            self.put(CHILDREN + 40*i, "Q24xI", effect, targets[i])
        self.native.call(0xaf88c0, machine, CONTEXT)
        left = int.from_bytes(self.u.mem_read(machine + 0xb8, 4), "little")
        if left:
            assert int.from_bytes(self.u.mem_read(CHILDREN, 8), "little") == effects[n-left]
            if left < n:
                rewired = int.from_bytes(self.u.mem_read(effects[n-left]+0x60, 8), "little")
                assert rewired == REFERENCE + targets[n-left-1]*16
        return dict(targets=targets, done=done, detached=detached, retired=n-left)

    def modifiers(self, order, enabled, offset, driver_count):
        # A wrapper over a child output and an ordered list of two IK controls.
        nodes = [0x138400 + 0x110*i for i in range(3)]
        self.graph(nodes)
        self.put(NODE + 0x48, "Q", nodes[0])
        self.put(nodes[0], "Q", self.native.base + 0x19e0e00)
        self.put(nodes[0] + 0x42, "B5xB", 2, 1)
        self.put(nodes[0] + 0x50, "QII", CHILDREN, 2, 2)
        self.put(CHILDREN, "QQ", *(nodes[1+i] for i in order))
        gains = [[(i*12+j+1)/32 for j in range(12)] for i in range(2)]
        feedback = [[i, i+.5, -i, 1, .2*i, i % 2, (i+1) % 2] for i in range(driver_count)]
        self.put(CHARACTER + 0x40, "Q", 0x139000)
        self.put(0x139010, "QII", 0x139100, driver_count, driver_count)
        for i, row in enumerate(feedback):
            self.put(0x139100 + i*48, "4f24xfBB", *row)
        for i, node in enumerate(nodes[1:]):
            self.put(node, "Q", self.native.base + 0x19e03e8)
            self.put(node + 0x42, "B5xB", 2, (enabled >> i) & 1)
            self.put(node + 0x50, "12fQII", *gains[i], 0x13a000 + i*256, 4, 4)
        self.put(INPUTS, "Q", OUTPUT + 4096)
        for address in (OUTPUT, OUTPUT + 4096):
            p = address + 16
            self.put(address, "Q", p)
            self.put(p, "II", 512, 12)
            self.put(p + 0xc0, "hhhhf", 12, 12, 256, 4, .5)
        self.put(OUTPUT + 4096 + 272, "12f", *([.125]*12))
        self.native.offset(offset)
        self.native.call(0xb03d40, NODE, CONTEXT, INPUTS, OUTPUT)
        legs = [[struct.unpack("<4f16xfBB", self.u.mem_read(0x13a000 + i*256 + j*48, 38))
                 for j in range(4)] for i in range(2)]
        return dict(order=order, enabled=enabled, offset=offset, gains=gains, feedback=feedback, legs=legs,
                    output=struct.unpack("<12f", self.u.mem_read(OUTPUT + 272, 48)),
                    fraction=struct.unpack("<f", self.u.mem_read(OUTPUT + 216, 4))[0])

    def output(self, address, values=None, additive=False):
        n = self.count
        assert n <= 52 or (values is None and (address == 0x13b000 or 0x1040000 <= address < 0x1050000))
        p = address + 16
        self.put(address, "QQ", p, 0)
        self.put(p, "II", 160 + n*48 + 16, 3)
        for i, size in enumerate((1, 1, n)):
            self.put(p + 16*(1+i), "hhhhfBB", size, size, 64 + i*48, 48, 1,
                     int(i == 2 and additive), 1)
        if values is not None:
            assert len(values) == n + 2
            for i, t in enumerate(values):
                self.put(p + 64 + 48*i, "12f", *t)
            # The bit after the final bone selects the dense path.
            self.put(p + 160 + n*48, "Q", (1 << (n+1)) - 1)

    def result(self, address=OUTPUT):
        p = address + 16
        rows = [struct.unpack("<12f", self.u.mem_read(p + 64 + 48*i, 48)) for i in range(self.count + 2)]
        return dict(tracks=rows, additive=bool(self.u.mem_read(p + 0x3c, 1)[0] & 1),
                    valid=int.from_bytes(self.u.mem_read(p + 160 + self.count*48, 8), "little"))

    def weights(self, keys, at, flags, master):
        n = len(keys)
        self.put(NODE + 0x4c, "fffhH", at, -1, 1, master, flags)
        self.put(NODE + 0x60, "QIIQIIQII", CHILDREN, n, n, STATES, n, n, STATES + 32, 0, n)
        for i, key in enumerate(keys):
            desc = 0x136200 + i*0x180
            self.put(CHILDREN + i*8, "Q", desc)
            self.put(desc + 0x40, "f", key)
        self.native.call(0xb027f0, NODE)
        values = [self.native.call(0xb236f0, NODE, i) for i in range(n)]
        active = list(self.u.mem_read(STATES, 2*n)[::2])
        assert sum(active) == int.from_bytes(self.u.mem_read(NODE + 0x94, 4), "little")
        return dict(keys=keys, at=at, flags=flags, master=master, values=values, active=active)

    def mirror_x(self, pairs):
        # Already initialized identity reference rig with i-1 as parent.
        n = len(pairs)
        mirror = 0x13d000
        self.put(CHARACTER+0x148, "Q", mirror)
        self.put(mirror+16, "QQQI4xQ", mirror+128, 0, mirror+512, n, mirror+1024)
        self.put(mirror+128, f"{n}h", *pairs)
        self.put(mirror+512, f"{n}h", *range(-1, n-1))
        for i in range(n+1):
            self.put(mirror+1024+16*i, "4f", 1, 0, 0, 0)

    def clip(self, keys, mapping, time, world, delta, scale, duration=1, data=0x139000, pairs=None,
             additive=False, fill=False, implicit=False):
        clip, control, binding, anim = 0x138000, 0x138200, 0x138400, 0x138600
        n = len(mapping)
        if pairs:
            self.mirror_x(pairs)
        self.put(clip+115, "B", (4 if pairs else 0) | (8 if fill else 0))
        self.put(clip + 0x88, "Q", control)
        self.put(clip + 0xb0, "12f", *delta)
        self.put(clip + 0xf0, "f", time)
        self.put(control + 0x38, "Q", binding)
        self.put(binding + 0x18, "Q", anim)
        if not implicit:
            self.put(binding + 0x20, "QII", binding+128, n, n)
            self.put(binding + 128, f"{n}h", *mapping)
        self.put(binding + 0x40, "B", additive)
        self.put(anim, "Q8xIfI", self.native.base + 0x1a0b998, 1, duration, n)
        self.put(anim + 0x38, "QII", data, len(keys), len(keys))
        self.u.mem_write(data, b"".join(struct.pack("<12f", *t) for t in keys))
        self.put(CHARACTER + 0x22, "h", -1)
        self.put(CHARACTER + 0x140, "Q", 0x138800)
        self.put(0x1388a8, "f", scale)
        self.put(REFERENCE - 48, "12f", *world)
        self.output(OUTPUT)
        self.native.offset(0)
        self.native.call(0xae87d0, clip, CONTEXT, 0, OUTPUT)
        return self.result()

    def sample(self, time):
        self.put(0x1380f0, "f", time)
        self.native.offset(0)
        self.native.call(0xae87d0, 0x138000, CONTEXT, 0, OUTPUT)
        pose = OUTPUT + 176
        valid = int.from_bytes(self.u.mem_read(pose + 48*self.count, 8), "little")
        dense = (1 << (self.count + 1)) - 1
        if valid & dense != dense:
            raise ValueError("Incomplete native pose")
        return self.u.mem_read(pose, 48*self.count)

    def cache(self, times, points, rotations, implicit, t):
        for i, values in enumerate((points, rotations)):
            data = 0x138000 + 4096*i
            n = len(times)
            self.put(NODE + 16*i, "QII", data | int(implicit), n, n)
            for j, v in enumerate(values):
                self.put(data + 4*(3+i)*j, f"{3+i}f", *v)
            self.put(data + 4*(3+i)*n, f"{n}e", *times)
            self.native.call((0x53ff70, 0x53ffc0)[i], NODE, r8=OUTPUT + i*16, xmm1=t)
        return [t, *struct.unpack("<3f4x4f", self.u.mem_read(OUTPUT, 32))]

    def clock(self, duration, start, rate, loop, steps, reference=None, scale=1, fractions=None, flags=0,
              crop=(0, 0), enforced=0):
        clip, control, binding, anim = 0x138000, 0x138200, 0x138400, 0x138600
        self.put(clip, "Q", self.native.base + 0x19e3418)
        self.put(clip + 0x58, "5f", *crop, start, rate, enforced)
        self.put(clip + 0x72, "B", 2 if fractions else loop)
        self.put(clip + 0x73, "B", flags)
        if fractions:
            self.put(clip + 0x6c, "f", start/duration)
            self.put(clip + 0xf8, "f", start/duration)
        self.put(clip + 0x88, "Q", control)
        self.put(control, "Q", self.native.base + 0x1a09e38)
        self.put(control + 0x38, "Q", binding)
        self.put(control + 0x68, "i", 2)  # AE7CF3 -> BF5D09, maxCycles
        self.put(binding + 0x18, "Q", anim)
        self.put(anim, "Q8xIf", self.native.base + 0x1a0b998, 1, duration)
        if reference:
            frame = 0x13b000
            self.put(anim + 0x20, "Q", frame)
            self.put(frame, "Q8x4f4ff4xQII", self.native.base + 0x1a0c048, 0,0,1,0, 0,1,0,0,
                     duration, frame + 128, len(reference), len(reference))
            for i, sample in enumerate(reference):
                self.put(frame + 128 + 16*i, "4f", *sample)
            self.put(CHARACTER + 0x140, "Q", 0x138c00)
            self.put(0x138ca8, "f", scale)
        triggers, queue = 0x139000, 0x13a000
        self.put(CONTEXT + 8, "Q", 0x138800)
        self.put(CONTEXT + 24, "Q", queue)
        self.put(0x138888, "Q", 0x138a00)
        self.put(0x138a40, "QII", 0x138b00, 8, 8)
        self.put(0x138b00 + 4*6, "I", 1)  # silent
        cues = [(0, 0), (duration/4, 0), (duration, 0), (0, 1),
                (duration/2, 1), (duration*1.5, 1), (duration/4, 0)]
        self.put(clip + 0x50, "Q", triggers)
        self.put(triggers + 0x10, "QII", triggers+64, len(cues), len(cues))
        for i, (t, once) in enumerate(cues):
            self.put(triggers + 64 + i*32, "f4xI13xB", t, i, once)
        self.native.call(0xaeb420, clip)
        initial, = struct.unpack("<f", self.u.mem_read(clip + 0xf0, 4))
        result = []
        for i, dt in enumerate(steps):
            if fractions:
                self.put(clip + 0x6c, "f", fractions[i])
            self.put(queue, "QIIII", queue + 64, 128, 0, 0, 0)
            self.native.call(0xae8210, clip, CONTEXT, xmm2=dt)
            time, elapsed = struct.unpack("<ff", self.u.mem_read(clip + 0xf0, 8))
            assert time == struct.unpack("<f", self.u.mem_read(control + 0x10, 4))[0]
            count = int.from_bytes(self.u.mem_read(queue + 20, 4), "little")
            events = [int.from_bytes(self.u.mem_read(queue + 64 + i*24, 4), "little") for i in range(count)]
            motion = struct.unpack("<12f", self.u.mem_read(clip + 0xb0, 48))
            row = [time, elapsed, self.u.mem_read(clip + 0x104, 1)[0], events, motion]
            if loop == 3:
                row.append(self.u.mem_read(clip + 0x106, 1)[0])
            result.append(row)
        return dict(duration=duration, start=start, rate=rate, loop=loop, steps=steps, cues=cues, result=result,
                    reference=reference, scale=scale, fractions=fractions, flags=flags, crop=crop, initial=initial,
                    enforced=enforced)

    def bound_clip(self, binding, time, output=OUTPUT):
        self.put(0x138088, "Q", 0x138200)
        self.put(0x1380b0, "12f", *IDENTITY)
        self.put(0x1380f0, "f", time)
        self.put(0x138238, "Q", binding)
        self.put(CHARACTER+0x22, "h", -1)
        self.put(CHARACTER+0x140, "Q", 0x138800)
        self.put(0x1388a8, "f", 1)
        self.output(output)

    def reentry(self, loop, start, rate, at, modes, dt, keys=None, binding=None, crop=(0, 0)):
        clip, control, effect = 0x138000, 0x138200, NODE + 16
        if binding:
            self.bound_clip(binding, at)
        else:
            self.clip(keys, list(range(self.count)), at, IDENTITY, IDENTITY, 1)
        self.graph([clip, effect])
        self.native.info(0x132000, 1, [], at)
        self.put(0x13204d, "B", int(loop == 1))
        self.put(0x132085, "B", 1)
        self.put(clip, "Q", self.native.base + 0x19e3418)
        self.put(clip + 0x58, "4f", *crop, start, rate)
        self.put(clip + 0x72, "B", loop)
        self.put(clip + 0xe0, "QII", 0x13b000, 0, 2)
        self.put(control, "Q", self.native.base + 0x1a09e38)
        self.put(control + 0x10, "f", at)
        self.put(control + 0x9c, "ff", *crop)
        self.put(control + 0x68, "i", 2)
        self.put(effect, "Q", self.native.base + 0x19e2d88)
        self.put(effect + 0x60, "QQ", clip, clip)
        rows = []
        for i in range(16):
            if i < len(modes):
                mode, seconds = modes[i]
                self.put(effect + 0x48, "B", mode)
                self.put(effect + 0x50, "f", seconds)
                self.put(effect + 0x88, "B", 1)
                # Enter UpdateSync with the re-entry bit still pending.
                self.native.call(0xb1ba30, effect, CONTEXT)
                assert self.u.mem_read(effect + 0x88, 1)[0] == 0
            self.native.call(0xae8210, clip, CONTEXT, xmm2=dt)
            self.native.offset(0)
            self.native.call(0xae87d0, clip, CONTEXT, 0, OUTPUT, limit=500000 if binding else 50000)
            count, = struct.unpack("<I", self.u.mem_read(clip + 0xe8, 4))
            echoes = [struct.unpack("<fff", self.u.mem_read(0x13b000 + j*16, 12)) for j in range(count)]
            local, elapsed = struct.unpack("<ff", self.u.mem_read(clip + 0xf0, 8))
            rows.append(dict(local=local, elapsed=elapsed, echoes=echoes, pose=self.result()))
        return dict(loop=loop, start=start, rate=rate, at=at, modes=modes, dt=dt, keys=keys, rows=rows, crop=crop)

    def collect(self, children, offset, flags):
        # Enter the recursive graph visitor with preallocated visited and output arrays.
        nodes = [0x138000 + 0x210*i for i in range(len(children))]
        self.graph(nodes)
        self.put(NODE, "Q", self.native.base + 0x19de110)
        self.put(NODE + 0x5a, "H", flags)
        self.put(NODE + 0x60, "QII", CHILDREN, len(nodes), len(nodes))
        for i, (node, (time, rate, weight, world, mirror)) in enumerate(zip(nodes, children)):
            desc = 0x136200 + i*0x180
            self.put(CHILDREN + i*8, "Q", desc)
            self.put(desc + 0x30, "Q8xff", node, weight, world)
            self.put(node, "Q", self.native.base + 0x19e3418)
            self.put(node + 0x64, "f", rate)
            self.put(node + 0x73, "B", 4 if mirror else 0)
            self.put(node + 0x88, "Q", node + 0x180)
            self.put(node + 0x190, "f", time)
        n = self.visit(NODE, offset)
        assert n <= len(nodes)
        rows = [struct.unpack("<ffffB", self.u.mem_read(OUTPUT + 0x108 + i*32, 17)) for i in range(n)]
        return dict(children=children, offset=offset, flags=flags, rows=rows)

    def effect_entries(self, layers, offset, shared=False):
        # Use unique low address bits in graph()'s eight-bucket pointer map.
        nodes = [0x138000 + 0x210*i for i in range(len(layers) + 1)]
        effects = [0x139040 + 0x110*i for i in range(len(layers))]
        self.graph(nodes + effects)
        for i, node in enumerate(nodes):
            self.put(node, "Q", self.native.base + 0x19e3418)
            self.put(node + 0x64, "f", 1 + i*.25)
            self.put(node + 0x88, "Q", node + 0x180)
            # Each transition is admitted .125 s after the preceding one.
            age = layers[max(0, i-1)][0]
            self.put(node + 0x190, "f", .125*i + age * (1 + i*.25))
        for i, (age, remaining, curve, flags) in enumerate(layers):
            effect = effects[i]
            self.put(effect, "Q", self.native.base + 0x19e2d88)
            self.put(effect + 0x58, "HBB", flags, 0, curve)
            self.put(effect + 0x60, "QQ", effects[i-1] if i else nodes[0], nodes[0] if shared else nodes[i+1])
            self.put(effect + 0x80, "ff", remaining, age)
        n = self.visit(effects[-1], offset)
        rows = [struct.unpack("<ffffB", self.u.mem_read(OUTPUT + 0x108 + i*32, 17)) for i in range(n)]
        return dict(layers=layers, offset=offset, rows=rows, shared=shared)

    def event_mask(self, mode, project, same):
        self.put(NODE + 0x49, "BB", mode, project)
        self.put(NODE + 0x60, "QQ", CHILDREN, CHILDREN if same else CHILDREN + 16)
        self.put(STATES, "QII", STATES + 16, 0, 2)
        self.put(CHILDREN + 64, "Q", STATES)
        self.native.call(0xb1b7f0, NODE, 1, CHILDREN + 64)
        count, = struct.unpack("<I", self.u.mem_read(STATES + 8, 4))
        assert count == (1 if same else 2)
        return [mode, project, same, *self.u.mem_read(STATES + 24, 16*count)[::16]]

    def visit(self, root, offset, scratch=0x13c000, pose=1, motion=1):
        options, visitor, weights, seen = scratch, scratch + 0x100, scratch + 0x200, scratch + 0x300
        self.u.mem_write(seen, bytes(0x400))
        self.put(options, "fQ", offset, 1)
        self.put(visitor, "QQ", self.native.base + 0x1a08ea0, OUTPUT)
        self.put(OUTPUT + 8, "QIII", OUTPUT + 0x100, 8, 0, 0)
        self.put(weights, "ffI", pose, motion, 0)
        self.put(seen + 0xc, "IIIQ8xQ", 32, 32, 32, 1, seen + 0x100)
        self.put(self.native.stack + 40, "QQ", weights, seen)
        self.native.call(0xc436b0, CONTEXT, options, visitor, root)
        return int.from_bytes(self.u.mem_read(OUTPUT + 0x18, 4), "little")

    def blender(self, children, threshold=0, flags=0, subtract=False):
        n = len(children)
        assert 1 <= n <= 8
        self.put(NODE + 0x48, "f", threshold)
        self.put(NODE + 0x5a, "HB", flags, subtract)
        self.put(NODE + 0x60, "QIIQII", CHILDREN, n, n, STATES, n, n)
        self.put(NODE + 0x94, "I", n)
        self.put(NODE + 0x9d, "B", subtract)
        for i, child in enumerate(children):
            desc = 0x136200 + i*0x180
            data = OUTPUT + 0x1000*(i+1)
            self.put(CHILDREN + i*8, "Q", desc)
            self.put(STATES + i*2, "BB", 1, 0)
            self.put(INPUTS + i*8, "Q", data)
            self.output(data, child["tracks"], child.get("additive", False))
            if "valid" in child:
                self.put(data + 176 + self.count*48, "Q", child["valid"])
            self.put(desc + 0x40, "ff", child["weight"], child.get("world", 1))
            mask = child.get("mask", [])
            if mask:
                # Keep long masks out of the following descriptor. Each
                # synthetic input has a private 4 KiB output page.
                weights = data + 0xe00 if len(mask) > 60 else desc + 0x90
                assert len(mask) <= 128
                self.put(desc + 0x38, "Q", desc + 0x50)
                self.put(desc + 0x80, "QII", weights, len(mask), len(mask))
                self.put(weights, f"{len(mask)}f", *mask)
        self.output(OUTPUT)
        self.native.call(0xb01df0, NODE, CONTEXT, INPUTS, OUTPUT)
        return self.result()

    def transition(self, inputs, age, remaining, curve=0, flags=0, same=False, offset=0, mode=0, reenter=False,
                   validity=None, additive=(False, False)):
        self.put(NODE + 0x48, "B", mode)
        self.put(NODE + 0x88, "B", reenter)
        self.put(NODE + 0x58, "HBB", flags, 0, curve)
        self.put(NODE + 0x60, "QQ", CHILDREN, CHILDREN if same else CHILDREN + 16)
        self.put(NODE + 0x80, "ff", remaining, age)
        self.put(STATES, "QII", STATES + 16, 0, 2)
        self.put(CHILDREN + 64, "Q", STATES)
        self.native.call(0xb1b7f0, NODE, 1, CHILDREN + 64)
        size = int.from_bytes(self.u.mem_read(STATES + 8, 4), "little")
        assert size == (1 if same else 2)
        for i in range(size):
            node, reset = struct.unpack("<QxB", self.u.mem_read(STATES + 16*(1+i), 10))
            assert node == CHILDREN + (0 if same or i else 16)
            assert reset == int(reenter and mode == 2 and i == 0)
            address = OUTPUT + 0x1000*(i+1)
            self.put(INPUTS + i*8, "Q", address)
            self.output(address, inputs[i], additive[i])
            if validity is not None:
                self.put(address + 176 + self.count*48, "Q", validity[i])
        self.output(OUTPUT)
        self.native.offset(offset)
        self.native.call(0xb1b9c0, NODE, CONTEXT, INPUTS, OUTPUT)
        return self.result()


def enforced_clocks(native):
    ref = [[0, 0, 0, 0], [.5, .1, 0, .4], [.25, .7, .2, 1.3]]
    for crop, rate, enforced, mode, start in itertools.product(
            ((0, 0), (.125, .25), (.2, .4)), (.6, 1.73), (.5, 1.7), (0, 1, 2), (0, .125, 1)):
        fractions = [.25, .75, .25, 0, 0, 1, 1.25, -.1, .63, .36, .8, .25] if mode == 2 else None
        yield Tracks(native, [IDENTITY]).clock(1, start, rate, int(mode == 1),
            [.125, 1/30, .65, .25, 2.25, .05]*2, ref, 1.3, fractions, crop=crop, enforced=enforced)


def cropped_clocks(native):
    # Falmer MagicFFChargeLeftHold: the authored start is slightly negative.
    yield Tracks(native, [IDENTITY]).clock(.5333333611488342, -5.960464477539063e-08, 1, 1,
        [1/30]*180, crop=(.5, 0))
    ref = [[0, 0, 0, 0], [.5, .1, 0, .4], [.25, .7, .2, 1.3]]
    for crop, rate, mode, start in itertools.product(
            ((.125, .25), (.16666670143604279, 0), (0, .2), (.2, .4), (.5, .2)),
            (.6, 1.73), (0, 1, 2), (0, .125, 1)):
        fractions = [.25, .75, .25, 0, 0, 1, 1.25, -.1, .63, .36, .8, .25] if mode == 2 else None
        yield Tracks(native, [IDENTITY]).clock(1, start, rate, int(mode == 1),
            [.125, 1/30, .65, .25, 2.25, .05]*2, ref, 1.3, fractions, crop=crop)


def cropped_reentries(native, keys):
    for crop, loop, rate, at, modes in itertools.product(((.125, .25), (.2, .4)), (0, 1),
            (.6, 1.5), (.22, .58), ([(0, .5)], [(2, .5)], [(3, .5)], [(3, .5), (3, 1), (3, .75)])):
        yield Tracks(native, [IDENTITY]).reentry(loop, .125, rate, at, modes, .06, keys, crop=crop)


def extraction_clocks(native):
    for flags, rate, scale, loop in itertools.product((1, 32, 33), (.5, 1, 1.73), (.7, 1.25), (0, 1)):
        yield Tracks(native, [IDENTITY]).clock(1, .375, rate, loop,
            [.125]*13 + [.35, 1.25, .02], [[0, 0, 0, 0], [.5, .1, 0, .4], [.25, .7, .2, 1.3]],
            scale, flags=flags)


def controlled_clocks(native):
    fractions = [.25, .75, .25, 0, 0, 1, 1.25, -.1, .63, .36, .8, .25]
    for duration, start, rate, reference in itertools.product((1, 41/30), (0, .75, 1), (.6, 1.73),
            (None, [[0,0,0,0],[.5,.1,0,.4],[.25,.7,.2,1.3]])):
        yield Tracks(native, [IDENTITY]).clock(duration, duration*start, rate, 0,
            [.1, 1/30]*6, reference, 1.3, fractions)


def offset_vectors(native):
    """BB48A0/BB4B70 cache an additive sample; BB4C80 applies it to track 2."""
    t = Tracks(native, [IDENTITY])
    t.put(NODE+80, "Q8xQ", 0x138000, 0x138400)
    t.put(INPUTS, "Q", INPUTS+32)
    t.put(INPUTS+32, "QII", CHILDREN, 0, 2)
    for kind, flags in itertools.product((0, 2), range(4)):
        t.put(NODE+66, "B", kind)
        native.call(0xbb4a30, NODE, flags, INPUTS)
        count, = struct.unpack("<I", t.u.mem_read(INPUTS+40, 4))
        children = [struct.unpack("<Q2xB", t.u.mem_read(CHILDREN+16*i, 11)) for i in range(count)]
        assert children == [(0x138000, 1), (0x138400, 0)][:1 if kind == 2 or flags & 1 else 2]
    for frames, mapping, bounds, mask in itertools.product(
            (2, 5, 11), ([], [3, 0, 4, 1]), ((0, 1), (-.25, .5), (1, 1.0000001192092896)), (63, 13)):
        t = Tracks(native, [IDENTITY]*5)
        put = t.put
        clip, binding, table, entry = 0x138000, 0x138400, 0x13b000, 0x13b100
        keys = []
        for i in range(frames):
            small = IDENTITY.copy()
            small[0] = .001 if i % 2 else -.00101
            keys.extend([transform(i, .15*i, i%3), IDENTITY, small, transform(2-i, .4*i)])
        t.clip(keys, mapping or list(range(4)), 0, IDENTITY, IDENTITY, 1, duration=1.375,
               additive=True, implicit=not mapping)
        put(clip, "Q", native.base+0x19e3418)
        put(CHARACTER+0x68, "Q", table)
        put(table+16, "QIIQ", table+32, 1, 1, entry)
        put(entry+16, "Q", binding)
        put(NODE, "Q", native.base+0x1a038e8)
        put(NODE+96, "Qfff", clip, 0, *bounds)
        put(NODE+120, "QIIQII", 0x13c000, 0, 4, 0x13c200, 0, 4)
        put(NODE+156, "iBB", -1, 1, 0)
        put(CHILDREN, "Q", OUTPUT)
        source = [transform(.4*i, .17*i, i%3) for i in range(7)]
        rows = []
        for i, value in enumerate((-.1, 0, .01, .01000001, .06, .25, .26, .49, .8, 1, 1.5, .15)):
            put(NODE+104, "f", value)
            native.call(0xbb4b70 if i else 0xbb48a0, NODE, CONTEXT)
            percentage, frame, empty, ready = struct.unpack("<fiBB", t.u.mem_read(NODE+152, 10))
            assert ready
            indices = struct.unpack("<4h", t.u.mem_read(0x13c200, 8))
            t.output(OUTPUT, source)
            put(OUTPUT+176+48*5, "Q", mask)
            native.offset(0)
            native.call(0xbb4c80, NODE, CONTEXT, CHILDREN, OUTPUT)
            rows.append(dict(value=value, percentage=percentage, frame=frame, empty=empty,
                             indices=indices, result=t.result()))
        native.call(0xbb4940, NODE, CONTEXT)
        assert all(not any(t.u.mem_read(NODE+off, size)) for off, size in ((128,4),(144,4),(161,1)))
        yield dict(frames=frames, mapping=mapping, bounds=bounds, mask=mask, source=source, keys=keys, rows=rows)


def root_flags(native):
    """Same sampled clocks for every combination of sync and both root bits."""
    source, dest = [[transform(i+.2*j, .37*i+.1*j, j%3) for j in range(6)] for i in (1, 3)]
    for flags, curve, offset in itertools.product(range(8), range(4), (-.0625, 0, .125, .75)):
        options = dict(age=.125, remaining=.875, curve=curve, flags=flags, offset=offset, same=False)
        result = Tracks(native, [IDENTITY]*4).transition([dest, source], **options)
        stack = Tracks(native, [IDENTITY]).effect_entries([(.125,.875,curve,flags)], offset)
        yield dict(source=source, layers=[dict(dest=dest, result=result, **options)], stack=stack)


def reference_tracks(native):
    """B05310 copies the character's reference locals and current world frame."""
    for n in (1, 31, 32, 33, 63, 64, 65, 93, 127):
        ref = [transform(.1*i, -.03*i, i % 3, 1 if i % 2 else -1) for i in range(n)]
        t = Tracks(native, ref)
        world = [n, -5, .25, 0, 0, 0, 1, 0, 1.25, 1.25, 1.25, 0]
        t.put(REFERENCE-48, "12f", *world)
        t.put(NODE, "Q", native.base+0x19dea60)
        output = 0x13b000
        t.output(output)
        for i in range(3):
            t.put(output+40+16*i, "f", 0)
        native.call(0xb05310, NODE, CONTEXT, 0, output)
        for i in range(3):
            assert struct.unpack("<f", t.u.mem_read(output+40+16*i, 4)) == (1,)
        # A dense pose must set the extra bit even at a word boundary.
        mask = t.u.mem_read(output+176+n*48, 4*(1+n//32))
        assert all(b == 255 for b in mask)
        yield dict(reference=ref, character=world, tracks=t.result(output)["tracks"])


def long_masks(native):
    """Compare B01DF0 with and without saved weights beyond the pose."""
    for n, types, threshold in itertools.product((1, 4, 31, 32, 52), ("N", "NNN", "NA", "NS"), (0, .85)):
        ref = [transform(.4, -.4, i % 3) for i in range(n)]
        children = []
        for i, t in enumerate(types):
            mask = [[0, .25, 1, .75][(i+j) % 4] for j in range(68 if i == 2 else 72)]
            if n == 52 and types == "NNN":
                # Wisp CombatStateBlend: two facial layers and the body.
                mask = [int(j in (46, 47, 65) if i == 0 else j in (48, 67) if i == 1 else
                            j < 65 and not 45 <= j <= 48) for j in range(len(mask))]
            tracks = [transform(.25*i + .01*j, .13*i-.025*j, (i+j) % 3) for j in range(n+2)]
            children.append(dict(weight=1 if types == "NNN" else .625, world=1, additive=t == "A",
                                 mask=mask, tracks=tracks))
        subtract = types.endswith("S")
        result = Tracks(native, ref).blender(children, threshold, subtract=subtract)
        trimmed = [dict(c, mask=c["mask"][:n]) for c in children]
        assert result == Tracks(native, ref).blender(trimmed, threshold, subtract=subtract), (n, types, threshold)
        yield dict(children=children, threshold=threshold, subtract=subtract, reference=ref, result=result)


def track_vectors(native):
    weights, blends, transitions = [], [], []
    for flags in (0, 4, 8, 16, 20, 48, 56):
        keys = [.25, -.62, .8, -.2] if flags & 16 else [-.1, 1.4, .37, 0]
        for master in (-1, 3):
            for i in range(-10, 11):
                weights.append(Tracks(native, [IDENTITY]).weights(keys, i/8, flags, master))
    # Deer direction ladders are stored left, straight, right (descending).
    for angle in (90, 135, 270):
        for at in (-angle, -angle/2, 0, angle/2, angle):
            weights.append(Tracks(native, [IDENTITY]).weights([angle, 0, -angle], at, 17, -1))
    for n in (1, 4, 46):
        ref = [transform(.4, -.4, i % 3) for i in range(n)]
        def tracks(k):
            return [transform((k+1)*.4 + j*.01, (.17*j + k*.8) % 4, (k+j) % 3,
                              -1 if (k+j) % 4 == 0 else 1) for j in range(n+2)]
        for types in ("N", "NN", "NNNNN", "NAN", "NAA", "AA", "NS", "NNS"):
            for threshold in (0, .85):
                for masked in (False, True):
                    children = [dict(weight=[.27, .61, .38, .7, .15][i], world=[0, .6, 1, .3, 1][i],
                                     mask=([0, .25, 1, .72][:n] if masked else []),
                                     additive=t == "A", tracks=tracks(i))
                                for i, t in enumerate(types)]
                    subtract = types.endswith("S")
                    result = Tracks(native, ref).blender(children, threshold, subtract=subtract)
                    blends.append(dict(children=children, threshold=threshold, subtract=subtract,
                                       reference=ref, result=result, types=types))
        for i in range(48):
            source = tracks(0)
            layers = []
            for k in range(1, 1 + (1 if i < 24 else 3)):
                dest = tracks(k)
                options = dict(age=(i % 7)/10, remaining=.65-(i % 7)/10, curve=i % 4,
                               flags=(0, 1, 4)[i % 3], same=i in (7, 11), mode=(i//3) % 4,
                               reenter=i % 2 == 0, offset=.08 if i % 5 == 0 else 0)
                if i == 0:
                    options.update(remaining=0, offset=0)
                result = Tracks(native, ref).transition([dest, source], **options)
                layers.append(dict(dest=dest, result=result, **options))
                source = result["tracks"]
            transitions.append(dict(source=tracks(0), layers=layers))
    retirements = [Tracks(native, [IDENTITY]).retire(targets, mask, detached)
                   for targets in ([0], [0, 1, 2], [1, 0, 1], [1, 1, 0], [1, 0, 0])
                   for mask in range(1 << len(targets)) for detached in (-1, *range(1, len(targets)))]
    modifiers = [Tracks(native, [IDENTITY]).modifiers(order, enabled, offset, count)
                 for order in ([0, 1], [1, 0]) for enabled in range(4)
                 for offset in (0, .03) for count in (0, 2, 4)]
    clips, caches = [], []
    for n in (1, 4, 46):
        keys = [transform(.01*i, .03*i, i % 3, 1 if i % 4 else -1) for i in range(5*n)]
        for i in range(9):
            mapping = list(range(n))
            if i % 2:
                mapping.reverse()
            args = dict(keys=keys, mapping=mapping, time=i/8, world=transform(1, .34),
                        delta=transform(2, .54, 1), scale=(1, .7, 1.4)[i % 3])
            clips.append(dict(**args, result=Tracks(native, [IDENTITY]*n).clip(**args)))
            args["pairs"] = [0, *range(n-1, 0, -1)]
            clips.append(dict(**args, result=Tracks(native, [IDENTITY]*n).clip(**args)))
    for implicit in (False, True):
        for n, start in ((1, 1), (2, 1), (5, 1), (1, 0), (2, 0)):
            times = [(i+start)*.23333 for i in range(n)]
            points = [[i+.5, -i, .35*i] for i in range(n)]
            rotations = [[math.cos(a), 0, 0, math.sin(a)] for a in (.37, 1.51, 2.45, 4.12, 4.84)[:n]]
            fixture = Tracks(native, [IDENTITY])
            samples = [fixture.cache(times, points, rotations, implicit, i/100) for i in range(-1, 126)]
            caches.append(dict(times=times, points=points, rotations=rotations, implicit=implicit, samples=samples))
    clocks = [Tracks(native, [IDENTITY]).clock(duration, duration*fraction, rate, loop,
              [duration/4, duration/4, duration/2, duration/4, 2*duration, duration/4] + [1/30]*32,
              reference, scale)
              for duration in (1, 41/30) for fraction in (0, .75) for loop in (0, 1)
              for rate in (.0001, .6, 1, 1.73)
              for reference, scale in ((None, 1), ([[0,0,0,0],[.5,.1,0,.4],[.25,.7,.2,1.3]], .7),
                                       ([[0,0,0,0],[.5,-.4,.05,-.8],[.8,-.4,.2,-.8]], 1.3))]
    clocks.extend(controlled_clocks(native))
    clocks.extend(extraction_clocks(native))
    clocks.extend(cropped_clocks(native))
    clocks.extend(enforced_clocks(native))
    collections = [Tracks(native, [IDENTITY]).collect(
        [[.24, 2, .27, .54, 1], [.37, .4, .7, 1, 0], [.6, 1, 0, 1, 0], [.9, .8, 1.2, 0, 1]],
        offset, flags) for offset in (-.05, 0, .04, .2) for flags in (0, 4, 8, 12)]
    keys = [transform(.15*i, .53*i, i % 3, -1 if i % 2 else 1) for i in range(5)]
    reentries = [Tracks(native, [IDENTITY]).reentry(loop, .125, rate, at, modes, .06, keys)
                 for loop in (0, 1) for rate in (.6, 1.5) for at in (.05, .75)
                 for modes in ([(0, .5)], [(1, .5)], [(2, .5)], [(3, .5)], [(3, 0)],
                               [(3, .5), (3, 1), (3, .75), (3, .75)], [(3, .5), (2, .5)])]
    reentries.extend(cropped_reentries(native, keys))
    stacks = [Tracks(native, [IDENTITY]).effect_entries(
        [(.125*i, 1-.125*i, (curve+i-1) % 4, flags if i == 1 else 0)
         for i in range(depth, 0, -1)], offset)
        for depth in (1, 2, 3) for flags in (0, 1, 4) for curve in range(4)
        for offset in (-.5, 0, .03125, .6, 1)]
    stacks.extend(Tracks(native, [IDENTITY]).effect_entries([(0, .5, 0, flags)], offset, shared=True)
                  for flags in (0, 1, 2, 4) for offset in (-.05, 0, .1, .6))
    masks = [Tracks(native, [IDENTITY]).event_mask(mode, project, same)
             for mode in range(4) for project in range(4) for same in (False, True)]
    return dict(weights=weights, blends=blends, longMasks=list(long_masks(native)), referenceTracks=list(reference_tracks(native)),
                transitions=transitions, clips=clips, caches=caches,
                stacks=stacks, eventMasks=masks, rootFlags=list(root_flags(native)), offsets=list(offset_vectors(native)),
                reentries=reentries,
                clocks=clocks, collections=collections,
                retirements=retirements, modifiers=modifiers)


def bank_samples(native, directory, stream):
    """Run AE ClipGenerate on the complete authored sample arrays, with identity motion."""
    # Match the bank reader's direct decimal -> binary32 conversion. Going
    # through Python binary64 can create a tie (e.g. -3.291539343308614e-7).
    import ctypes
    import locale
    import os
    if locale.localeconv()["decimal_point"] != ".":
        raise ValueError("Bank verification requires a dot decimal separator")
    strtof = ctypes.CDLL("ucrtbase" if os.name == "nt" else None).strtof
    strtof.argtypes = (ctypes.c_char_p, ctypes.c_void_p)
    strtof.restype = ctypes.c_float
    data = (directory / "bank.json").read_bytes()
    stream.write(hashlib.sha256(data).digest())
    bank = json.loads(data)
    n = len(bank["bones"])
    if not 1 <= n <= 48:
        raise ValueError("This native fixture supports 1–48 bones")
    native.u.mem_map(0x200000, 0x400000)
    for name, entry in bank["clips"].items():
        if any(c in name for c in "/\\:"):
            raise ValueError(name)
        data = (directory / "clips" / (name + ".json")).read_bytes()
        if hashlib.sha256(data).hexdigest() != entry["sha256"]:
            raise ValueError(name)
        source = json.loads(data, parse_float=lambda value: strtof(value.encode("ascii"), None))
        frames = source["frames"]
        if len(frames) < 2 or len(frames)*n*48 > 0x400000 or any(len(f) != n for f in frames):
            raise ValueError(name)
        keys = [[*t[:3], 0, *t[3:], 1, 1, 1, 0] for frame in frames for t in frame]
        fixture = Tracks(native, [IDENTITY]*n)
        duration, = struct.unpack("<f", struct.pack("<f", source["duration"]))
        fixture.clip(keys, list(range(n)), 0, IDENTITY, IDENTITY, 1, duration, 0x200000)
        for i in range(len(frames)*2 - 1):
            time = (i//2 + .37*(i % 2)) * duration / (len(frames)-1)
            stream.write(struct.pack("<f", time))
            stream.write(fixture.sample(time))
        # Candidate dense AnimationData movement blocks, with an explicit time-zero key.
        motion = source["motion"]
        times = [struct.unpack("<f", struct.pack("<f", duration*i))[0]/(len(frames)-1)
                 for i in range(len(frames)-1)] + [duration]
        native.movement.load([dict(times=times, origin=False, xyz=[m[:3] for m in motion],
                                   wxyz=[[m[6], *m[3:6]] for m in motion])])
        for i in range(1, len(frames)):
            dt = duration / (len(frames)-1)
            step = native.movement.step([[0, times[i], 1, 1, 0]], dt, 100)
            assert step[0] == 1
            stream.write(struct.pack("<8f", times[i], dt, *step[1:]))
