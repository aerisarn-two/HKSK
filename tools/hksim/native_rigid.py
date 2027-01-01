"""BF1210 / BF0FE0: persistent hierarchy controller with active bodies."""
import struct
from contextlib import ExitStack
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_tracks import transform


def hierarchy(native):
    u, base, put = native.u, native.base, native.movement.put
    c = 0x1f50000
    instance, rig, array, parents, mapping, slots, gains, errors, palette, history, root, local, island = (
        c+i for i in (0x100, 0x200, 0x300, 0x380, 0x400, 0x480, 0x500, 0x580,
                      0x600, 0x800, 0xb00, 0xc00, 0xf00))

    def get(p, fmt):
        return struct.unpack("<"+fmt, u.mem_read(p, struct.calcsize("<"+fmt)))

    def inspect(u, at, size, _):
        if at == base+0xc4536b:
            p = u.reg_read(x.UC_X86_REG_RBP)
            row["world"] = [get(p+96*j+48, "12f") for j in range(count)]
            row["targets"] = [get(p+96*j, "3f4x4f") if index != -1 else None
                              for j, index in enumerate(indices)]
        elif at == base+0xc45de8:
            row["slerps"] += 1
        else:
            j = bodies.index(u.reg_read(x.UC_X86_REG_RCX)-0x150)
            row["writes"].append((j, at == base+0xb4f5f0))

    with ExitStack() as stack:
        u.mem_map(c, 0x3000)
        stack.callback(u.mem_unmap, c, 0x3000)
        for r in (0xc4536b, 0xc45de8, 0xb4f5d0, 0xb4f5f0):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, inspect, begin=base+r, end=base+r))
        put(c, "QIIQ", palette, 3, 3, slots)
        put(c+0x48, "Q8xQ", history, instance)
        put(instance+0x40, "Q", rig)
        put(island+0x32, "B", 4)
        for seed in range(128):
            count = (3, 5, 7, 9)[seed%4]
            bodies = [c+0x1000+j*0x300 for j in range(count)]
            parent = [-1]+[(j-1)//2 if seed%3 else j-1 for j in range(1, count)]
            bones = list(range(count))
            if seed%5 in (1, 2):
                bones = [(j+1)%count for j in bones]
            if seed%5 >= 2:
                bones.insert(1, -1)
                if seed%5 == 4:
                    bones.append(seed%count)
            put(c+0x20, "I4xQQ", count, array, parents)
            put(instance+0x10, "QI", array, count)
            put(instance+0x30, "QI", mapping, len(bones))
            put(rig+48, "I", len(bones))
            put(mapping, f"{len(bones)}i", *bones)
            put(array, f"{count}Q", *bodies)
            put(parents, f"{count}h", *parent)
            for step in range(6):
                i = 6*seed+step
                reset = step == 0 or step == 4 and seed%2 == 0
                scaled = i%4 != 0
                default = i%7 == 0
                dt = (.016, .03125, .02, .125)[i%4]
                indices = [0 if default else ((i+3*j)%4)-1 for j in range(count)]
                put(c+0x18, "I", 0 if default else count)
                put(slots, f"{count}i", *indices)
                put(gains, f"{count}f", *[(.25, 0, 1, .7, 1.25)[(i+j)%5] if scaled else 1 for j in range(count)])
                put(errors, f"{count}f", *([-7]*count))
                put(root, "12f", *transform(.1*i, -.075*i, step%3))
                for j in range(len(bones)):
                    put(local+48*j, "12f", *transform(.23*j+.05*step, .17*j+.012*i, j%3, (-1)**(step+j)))
                for j in range(3):
                    put(palette+48*j, "12f", (.0, .35, 1)[j], .11*j, .6, .28, .17,
                        (1.4, 20, 200)[j], (1.8, 3, 40)[j], (0, .2, .75)[(i+j)%3],
                        (1, 3, 90)[j], (.5, 4, 30)[j], (.03, 1, 10)[j], (.1, 1, 5)[j])
                row = dict(step=step, reset=reset, dt=dt, root=get(root, "12f"), indices=indices,
                           gains=get(gains, f"{count}f"), locals=[get(local+48*j, "12f") for j in range(len(bones))],
                           controls=[get(palette+48*j, "12f") for j in range(3)], bodies=[], writes=[], slerps=0)
                if not step:
                    row.update(parents=parent, mapping=bones)
                for j, b in enumerate(bodies):
                    put(b+0x130, "Q", island)
                    put(b+0x150, "Q", base+0x19eb900)
                    put(b+0x160, "B", 1)
                    put(b+0x1a0, "4f", j+.01*i, i*.02, .25, 0)
                    put(b+0x1c0, "4f", j+.01*i, i*.02-.125, .375, 0)
                    put(b+0x1e0, "8f", *transform(0, .025*i-.13*j, (i+j)%3)[4:8], .25, .1*j, .01, 0)
                    put(b+0x230, "8f", .3*j, .2*step, -1, 0, i*.01, -.4, .11*j, 0)
                    row["bodies"].append(get(b+0x1a0, "3f20x3f20x7f52x3f4x3f"))
                if reset:
                    native.call(0xbf1210, c)
                native.call(0xbf1240, c, gains if scaled else 0)
                put(native.stack+40, "Q", errors if i%3 else 0)
                native.call(0xbf0fe0, c, r8=local, r9=root, xmm1=dt, limit=500000)
                native.call(0xbf1240, c, 0)
                assert get(c+0x38, "QQ") == (0 if default else slots, 0)
                row["history"] = [get(history+64*j, "3f4x4f3f4x3f") for j in range(count)]
                row["velocities"] = [get(b+0x230, "3f4x3f") for b in bodies]
                if i%3:
                    row["errors"] = get(errors, f"{count}f")
                yield row
