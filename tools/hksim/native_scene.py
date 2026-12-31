"""BDFA20 local NiTransform writes, including flattened and aliased slots."""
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
