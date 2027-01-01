"""AC90E0: powered palette assignment to live constraint motors."""
from contextlib import ExitStack
import struct
import math
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_tracks import transform


def hinges(native):
    """BF07E0: two joint frames, full local rotation and signed twist."""
    u, base, put = native.u, native.base, native.movement.put
    instance = 0x1f40000
    rig, joint, data, pose = (instance+i for i in (0x100, 0x200, 0x300, 0x500))

    def get(p, count=4):
        return struct.unpack(f"<{count}f", u.mem_read(p, count*4))

    def watch(u, at, size, _):
        if at == base+0xaa4d50:
            row["relative"] = get(u.reg_read(x.UC_X86_REG_RCX))
        elif at == base+0xaa4d8f:
            row["swing"] = get(u.reg_read(x.UC_X86_REG_RBX))
        else:
            row["branch"] = at-base

    with ExitStack() as stack:
        u.mem_map(instance, 4096)
        stack.callback(u.mem_unmap, instance, 4096)
        for r in (0xaa4d50, 0xaa4d8f, 0xaa4b15, 0xaa4b40, 0xaa4c40):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, watch, begin=base+r, end=base+r))
        put(instance+0x20, "QI4xQI4xQ", rig+64, 1, rig+80, 2, rig)
        put(rig+48, "I", 2)
        put(rig+64, "Q", joint)
        put(rig+80, "2i", 0, 1)
        put(joint+24, "Q", data)
        put(data, "Q", base+0x19f2d88)
        for i in range(4096):
            angle = (i%511-255)*.024
            a, b = (.071*i, -.13*i) if i%4 else (0, 0)
            for j, value in enumerate((a, b)):
                put(pose, "12f", *transform(0, value, (i//7+j)%3))
                native.call(0xaa8260, pose, data+0x30+64*j)
            if i%4 == 0:
                # Straddle both AA4A50 swing thresholds.
                angle = [0, .0447, .0448, math.pi-.0447, math.pi-.0448, math.pi, -math.pi, angle][i//4%8]
            put(pose+48, "12f", *transform(0, angle, i%3, (-1)**(i//5)))
            put(data+0xc2, "B", 1)
            row = dict(first=get(data+0x30, 12), second=get(data+0x70, 12), rotation=get(pose+64))
            native.call(0xbf07e0, instance, pose)
            row["angle"] = get(data+0xcc, 1)[0]
            yield row


def motors(native):
    u, base, put = native.u, native.base, native.movement.put
    driver = 0x1f40000
    instance, skeleton, mapping, slots, palette, ids, weights = (
        driver+i for i in (0x100, 0x200, 0x300, 0x400, 0x500, 0x600, 0x700))
    count = 12

    def get(p, fmt):
        return struct.unpack("<"+fmt, u.mem_read(p, struct.calcsize("<"+fmt)))

    def observe(u, at, size, _):
        if at == base+0xac9310:
            p = u.reg_read(x.UC_X86_REG_RDX)
            row["writes"].append(index.get(p, -1))
        else:
            row["changes"].append((constraints.index(u.reg_read(x.UC_X86_REG_RDX)), u.reg_read(x.UC_X86_REG_R8B)))

    with ExitStack() as stack:
        u.mem_map(driver, 0x10000)
        stack.callback(u.mem_unmap, driver, 0x10000)
        for r in (0xac9310, 0xb65880, 0xb64c60):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, observe, begin=base+r, end=base+r))
        put(driver+0x88, "Q", instance)
        put(instance+0x20, "QI4xQI4xQ", slots, count, mapping, count+3, skeleton)
        put(skeleton+0x30, "I", count+3)
        constraints = [driver+0x1000+i*0x500 for i in range(count)]
        for seed in range(48):
            index, layout = {}, []
            order = [-1, 0]+[1+(seed+j*5)%count for j in range(count)]+[1+seed%count]
            put(mapping, f"{len(order)}i", *order)
            for i, c in enumerate(constraints):
                k = i+seed
                rag = k%2
                data, runtime = c+0x100, c+0x400
                present = k%11 != 0
                put(slots+8*i, "Q", c if present else 0)
                put(c+0x10, "QQ", driver if k%7 else 0, data)
                put(data, "Q", base+(0x19f33d8 if rag else 0x19f2d88))
                put(data+0xc2, "B", k//2%2)
                put(data+(0x122 if rag else 0xda), "B", k//3%2)
                put(c+0x60, "Q", c+0x80 if k%5 else 0)
                put(c+0xb0, "Q", runtime if k%4 else 0)
                types = []
                for j in range(3 if rag else 1):
                    motor = c+0x300+64*j
                    kind = (1, 1, 0, 2, 1)[(k+j)%5]
                    types.append(kind)
                    put(data+(0x100 if rag else 0xd0)+8*j, "Q", motor if kind else 0)
                    put(motor+0x10, "B", kind)
                    put(motor+0x18, "6f", -10, 10, .25, 1, 2, .5)
                    index[motor] = i*3+j
                layout.append(dict(types=types, live=bool(present and k%7), runtime=bool(k%5 and k%4),
                                   enabled=k//2%2, friction=k//3%2))
            for step in range(12):
                for j in range(4):
                    put(palette+32*j, "5f", (0, 13.1, -6.3, 45)[j], .11*j, .6, 2+step*.1, .2)
                for j in range(len(order)):
                    k = step+seed+j
                    put(ids+4*j, "i", k%5-1)
                    put(weights+4*j, "f", (0, .125, 1, .8, -.3, 1.2)[(k+j)%6])
                for c in constraints:
                    u.mem_write(c+0x400, b"\x7f"*64)
                row = dict(ids=get(ids, "15i"), weights=get(weights, "15f"), changes=[], writes=[],
                           palette=[get(palette+32*j, "5f") for j in range(4)])
                if not step:
                    row.update(order=order, layout=layout)
                native.call(0xac90e0, driver, palette, ids, weights)
                row["count"] = u.reg_read(x.UC_X86_REG_EAX)
                row["result"] = []
                for c, spec in zip(constraints, layout):
                    rag = len(spec["types"]) == 3
                    cleared = bytes(u.mem_read(c+0x400, 64)).count(0)
                    assert bytes(u.mem_read(c+0x400, 64)) == bytes(cleared)+b"\x7f"*(64-cleared)
                    row["result"].append([get(c+0x1c2, "B")[0], get(c+(0x222 if rag else 0x1da), "B")[0],
                                          cleared, [get(c+0x318+64*j, "6f") for j in range(len(spec["types"]))]])
                yield row
