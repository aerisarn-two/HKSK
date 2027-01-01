"""NiTransform import and publication, including flattened and aliased slots."""
import math
import struct


class Scene:
    def __init__(self, native, entries):
        self.native = native
        self.entries = entries
        put = native.movement.put
        nodes, array = entries+0x100, entries+0xc00
        put(nodes+0x130, "Q", array)
        # Direct node, inline flattened transform, forwarded node, null,
        # second direct node, direct alias and forwarded alias.
        put(array+128+0x70, "Q", nodes+0x400)
        put(array+256+0x70, "Q", nodes+0x200)
        self.targets = [0, 1, 2, -1, 3, 0, 0]
        for j, (ptr, index) in enumerate(((nodes+0x200, -1), (nodes, 0), (nodes, 1), (0, 0),
                                          (nodes+0x600, -2), (nodes+0x200, -1), (nodes, 2))):
            put(entries+16*j, "Qi", ptr, index)
        self.slots = [nodes+0x248, array, nodes+0x448, nodes+0x648]

    def reset(self):
        for i, at in enumerate(self.slots):
            self.native.movement.put(at, "13f", 1, 0, 0, 0, 1, 0, 0, 0, 1, i, 0, -i, .5+i)

    def read(self):
        return [struct.unpack("<13f", self.native.u.mem_read(at, 52)) for at in self.slots]


def scene_bones(native):
    arena = 0x1850000
    native.u.mem_map(arena, 0x3000)
    try:
        scene = Scene(native, arena+0x1000)
        scene.reset()
        for step in range(512):
            locals_ = []
            for j in range(7):
                t = 7*step+j
                q = [math.cos(t*.17), math.sin(t*.29), math.cos(t*.23), math.sin(t*.31)]
                at = arena+48*j
                native.movement.put(at, "12f", t*.7, -t, t*.12, 0, *q, 1+j, .25, 2, 0)
                locals_.append(struct.unpack("<12f", native.u.mem_read(at, 48)))
            request = (-1, 0, 1, 2, 3, 4, 5, 6, 7, 12)[step % 10]
            count = 7 if step % 3 else step % 8
            native.movement.put(arena+512, "Q8xI", scene.entries, count)
            native.call(0xbdfa20, arena, arena+512, request & 0xffffffff)
            yield dict(locals=locals_, request=request, targets=scene.targets[:count], scene=scene.read())
    finally:
        native.u.mem_unmap(arena, 0x3000)


def scene_import(native):
    """5492F0 visitor with preallocated character pose and BD3000 readback."""
    from unicorn import x86_const as x
    u, put = native.u, native.movement.put
    wrapper = 0x1850000
    pose, world, root, entry, flag, output = (wrapper+i for i in (0x300, 0x500, 0x600, 0x800, 0x810, 0x820))
    u.mem_map(wrapper, 0x3000)
    try:
        scene = Scene(native, wrapper+0x1000)
        scene.reset()
        put(wrapper+0x148, "QQ", world, pose)
        put(wrapper+0x160, "Q", scene.entries)
        def floats(at, count):
            return struct.unpack("<%df" % count, u.mem_read(at, 4*count))
        def locals_():
            return [floats(pose+48*i, 12) for i in range(7)]
        for step in range(512):
            for i in range(8):
                t = step*8+i
                put(pose+48*i if i < 7 else world, "12f", -t, t*.25, t*.75, 0,
                    math.cos(.17*t), math.sin(.29*t), math.cos(.23*t), math.sin(.31*t),
                    .75+i, 1+i, 2+i, 0)
            # Produce float32 scene matrices with the real local writer.
            put(wrapper+0x170, "I", 7)
            native.call(0xbdfa20, pose, wrapper+0x160, 7)
            if step % 4 == 0:
                # Zero trace, tied dominant diagonals and exact half turns.
                for at, basis in zip(scene.slots, ((0,0,1,1,0,0,0,1,0), (0,1,0,1,0,0,0,0,-1),
                                                   (-1,0,0,0,0,1,0,1,0), (-1,0,0,0,-1,0,0,0,1))):
                    put(at, "9f", *basis)
            source = scene.read()
            has_root, present = step % 7 != 2, step % 11 != 5
            node = source[(step//4) % 4]
            put(root+0x7c, "13f", *node)
            put(wrapper+0x218, "Q", root if has_root else 0)
            count = (step//3) % 8
            put(wrapper+0x170, "I", count)
            put(entry, "Q", wrapper if present else 0)
            put(flag, "B", step % 5 == 0)
            row = dict(scene=source, targets=scene.targets[:count], root=node if has_root else None,
                       present=present, initial=locals_(), character=floats(world, 12))
            native.call(0x5492f0, flag, entry)
            assert u.reg_read(x.UC_X86_REG_EAX) == 1
            assert u.mem_read(flag, 1)[0] == (present or step % 5 == 0)
            native.call(0xbd3000, wrapper, output)
            assert u.reg_read(x.UC_X86_REG_AL) == 1 and scene.read() == source
            yield dict(**row, locals=locals_(), world=floats(world, 12), exported=floats(output, 13))
    finally:
        u.mem_unmap(wrapper, 0x3000)
