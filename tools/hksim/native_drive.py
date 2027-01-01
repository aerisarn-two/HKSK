"""AE BCA840: choose the drive route from two actual generator outputs."""
from contextlib import ExitStack
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_machine import STUB
from native_ragdoll import commands, sample
from native_tracks import transform


def wrap_powered(native, clips, modes, forces, rigid=None):
    """Direct state writers, all four ragdoll bones."""
    put = native.movement.put
    states = []
    for i, (clip, mode) in enumerate(zip(clips, modes, strict=True)):
        if rigid and rigid[i] == "release":
            states.append(clip)
            continue
        node = 0x134010+0x300*i
        control = node+0x100
        # Foot writers use the same arena; gains overlap both optional
        # powered bone-list pointers at +70 and +80.
        native.u.mem_write(node, bytes(0x200))
        put(node, "Q", native.base+0x19de798)
        put(node+0x28, "B", 1)
        put(node+0x48, "QQ", control, clip)
        put(control+0x28, "B", 1)
        put(control+0x42, "B5xB", 2, 1)
        if rigid and rigid[i]:
            put(control, "Q", native.base+0x19e1948)
            put(control+80, "13f", *rigid[i]["values"])
        else:
            put(control, "Q", native.base+0x19e17e8)
            put(control+80, "5f", forces[i] if forces else 0, .3, 1, 2, .4)
            put(control+120, "3hb", 0, 1, 2, mode)
        states.append(node)
    return states


def extend_powered(native, address, rigid=False):
    # Track descriptors from AD8310 for a four-bone powered palette.
    p, put = address+16, native.movement.put
    put(p, "I", 1536)
    if rigid:
        put(p+0x50, "4hfBB", 4, 0, 960, 64, 0, 2, 0)
        put(p+0x60, "4hfBB", 1, 1, 1232, 4, 0, 0, 0)
    put(p+0x70, "4hfBB", 4, 0, 1280, 32, 0, 2, 0)
    put(p+0x80, "4hfBB", 1, 1, 1424, 8, 0, 0, 2)


def routes(native):
    u, base, put = native.u, native.base, native.movement.put
    w = 0x1f20000
    driver, instance, rig, world, data = (w+i for i in (0x400, 0x500, 0x600, 0x800, 0x1000))
    current, older, temp = (w+i for i in (0x2000, 0x4000, 0x6000))

    def get(ptr, fmt="Q"):
        return struct.unpack("<"+fmt, u.mem_read(ptr, struct.calcsize("<"+fmt)))

    def observe(u, at, size, _):
        rcx = u.reg_read(x.UC_X86_REG_RCX)
        if at == base+0xbd72c0:
            put(rcx, "QB", temp+16, 1)
            u.reg_write(x.UC_X86_REG_RIP, STUB+8)
        elif at == base+0xbda2c0:
            row["scans"].append([current, older, 0].index(rcx))
        elif at == base+0xaca320:
            row["initialize"] = True
        elif at == base+0xb5c280:
            assert rcx == world+0x200
            op, body, motion, active, update = get(u.reg_read(x.UC_X86_REG_RDX), "B7xQ3B")
            assert (op, motion, active, update) == (4, 1, 1, 0)
            row["dynamic"].append(bodies.index(body))
            u.reg_write(x.UC_X86_REG_RIP, STUB+8)
        elif at == base+0xb64290:
            row["changes"].append([constraints.index(rcx), u.reg_read(x.UC_X86_REG_DL)])
            u.reg_write(x.UC_X86_REG_RIP, STUB+8)
        else:
            assert rcx == driver
            output = u.reg_read(x.UC_X86_REG_R9)
            p = get(output)[0]
            row.update(full=at == base+0xac6fb0, blended=output != current,
                       fractions=[get(p+24+16*i, "f")[0] for i in range(4, 10)])

    with ExitStack() as stack:
        u.mem_map(w, 0x10000)
        stack.callback(u.mem_unmap, w, 0x10000)
        assert get(base+0x20c5c70, "B") == (0,)
        for r in (0xbd72c0, 0xbda2c0, 0xac6fb0, 0xac8590, 0xaca320, 0xb5c280, 0xb64290):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, observe, begin=base+r, end=base+r))
        put(w+0xf0, "Q", driver)
        put(w+0x110, "Q", data)
        put(data+0x20, "Q", data+0x100)
        put(data+0x130, "I", 3)
        put(w+0x148, "QQ", data+0x200, data+0x300)
        for i in range(4):
            put(data+0x200+i*0x100, "12f", *transform(i+1, .2*i))
        put(world, "QQ", world+32, world+0x200)
        put(world+0x2f8, "I", 1)  # locked world: queue motion changes
        put(world+32+0x140, "Q", world+16)
        u.mem_write(world+16, b"\x48\x8b\x41\x08\xc3")
        put(driver+0x80, "QQ", w+0xc0, instance)
        put(driver+0x14, "3hb", 7, 8, 9, 1)
        put(instance+0x40, "Q", rig)
        bodies = [w+0x8000+i*0x300 for i in range(4)]
        constraints = [w+0x9000+i*0x100 for i in range(6)]
        put(instance+0x10, "QI", data+0x600, 4)
        put(data+0x600, "4Q", *bodies)
        put(instance+0x20, "QI", data+0x700, 6)
        put(data+0x700, "6Q", *constraints)
        put(rig+0x28, "Q", data+0x800)
        for i, body in enumerate(bodies):
            put(body+0x10, "Q", world+0x200)
        for count in (4, 7, 19):
            a, z = commands(count, 1), commands(count, 0)
            p = z[1]
            groups = [[a[0] | dict(enable=False)], [p], [a[1]], [p, a[1]], [p, a[0]],
                      [p, z[2]], [a[0]], [a[2]], [a[1] | dict(weights=[0]*count)],
                      [p | dict(mode=[1, 2, 3, 3])], [p | dict(values=[-.125, 1, 2, 3, 4])],
                      [p | dict(indices=None)], [a[1] | dict(weights=[0]*(count-1))]]
            bank = [sample(native, count, group, raw=True) for group in groups]
            put(rig+0x30, "I", count)
            put(instance+0x30, "QI", data+0xa00, count)
            for j in range(len(bank)):
                for k in range(-2, len(bank)):
                    for step in range(4):
                        n = j*37 + k*11 + step
                        enabled = step != 0
                        dt = (0, 0, -.125, .03125)[step]
                        # The positive full drive into motors is a separate fixture.
                        if step == 3 and not (j in (1, 8, 9, 11) and k in (-1, 1, 8, 9, 11)
                                               or j in (0, 7) and k in (-1, 0, 7)):
                            continue
                        weights = [(.25, .75, 0, 1)[n%4], (0, 1, .125)[n%3]]
                        t = (0, .375, 1)[n//3%3]
                        put(w+0x220, "QQffQ", current, older if k != -1 else 0, *weights, world)
                        for slot, blob in ((current, bank[j]), (older, bank[max(k, 0)]), (temp, bank[0])):
                            put(slot, "Q", slot+16)
                            u.mem_write(slot+16, blob)
                        if k == -2:
                            put(older+16+0x38, "f", 0)
                        put(STUB+32, "Q", native.machine_scratch)
                        put(driver+0x50, "3hb", 1, 2, 3, 0)
                        put(driver+0xa8, "QI", data+0xb00 if n%2 else 0, 3 if n%2 else 0)
                        put(driver+0xc0, "f8B", .125, 0, 0, enabled, 0, 0, 9, n%2, n//2%2)
                        row = dict(count=count, current=groups[j], older=groups[max(k, 0)] if k != -1 else None,
                                   cleared=k == -2,
                                   enabled=enabled, dt=dt, weights=weights, t=t, scans=[], initialize=False,
                                   flags=get(driver+0xc7, "5B"), dynamic=[], changes=[])
                        # The driver skips bodies with nonzero entries in +70.
                        kinds = [(1, 4, 5, 4)[(i+n)%4] for i in range(4)]
                        protected = (n//2)%5
                        u.mem_write(data+0xc00, b"\xff"*128)
                        put(driver+0x70, "QII", data+0xc00, int(protected < 4), 7)
                        if protected < 4:
                            body = bodies[protected]
                            put(data+0xc00+16*((body >> 4)*0x9e3779b1 & 7), "QQ", body, 1)
                        mapping = [(i+n)%4 if i < 4 and (i+n)%5 else -1 for i in range(count)]
                        locked = [(i+n//4)%2 for i in range(count)]
                        put(data+0xa00, f"{count}i", *mapping)
                        for i, flag in enumerate(locked):
                            put(data+0x808+16*i, "B", flag)
                        for body, kind in zip(bodies, kinds):
                            put(body+0x160, "B", kind)
                        links = []
                        for i, c in enumerate(constraints):
                            first, second = i%4, (i+1+i//4)%4
                            on = (n//3+i)%2
                            put(c+0x10, "Q", world+0x200)
                            put(c+0x20, "QQQ", 0 if on else c+0x80, bodies[first], bodies[second])
                            put(c+0x80, "H", 30)
                            links.append((first, second, on))
                        if dt > 0:
                            row.update(kinds=kinds, mapping=mapping, locked=locked, links=links, protected=protected)
                        native.call(0xbca840, w, r9=temp, xmm1=t, xmm2=dt, limit=500000)
                        row.update(after=get(driver+0xc7, "5B"), reset=get(driver+0xc4, "2B"),
                                   elapsed=get(driver+0xc0, "f")[0], mode=get(driver+0x50, "3hb"))
                        if row["reset"][0]:
                            dest, length = get(driver+0xa8, "QI")
                            assert length == 3 and u.mem_read(dest, 144) == u.mem_read(data+0x300, 144)
                            assert u.mem_read(driver+32, 48) == u.mem_read(data+0x200, 48)
                            row["character"] = [get(data+0x200, "12f")] + [
                                get(data+0x300+48*i, "12f") for i in range(length)]
                            row["release"] = [get(driver+32, "12f")] + [
                                get(dest+48*i, "12f") for i in range(length)]
                        yield row
