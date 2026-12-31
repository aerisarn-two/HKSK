"""68A011: secondary landscape clamp through actual Actor +548 relocation."""
import random
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_proxy import proxy_scene


def terrain(native):
    with proxy_scene(native, True) as scene:
        u, base, put = native.u, native.base, native.movement.put
        get, c, proxy, phantom = scene.read, scene.controller, scene.proxy, scene.phantom
        actor, process, middle, loaded, root = (scene.arena+i for i in (0x400, 0x700, 0x800, 0xb00, 0xc00))
        area = 0x18b0000
        tes, grid, cell, world, land, data = (area+i for i in (0, 0x200, 0x400, 0x600, 0xc00, 0x1000))
        sp, bp = 0x10fc00, 0x10fd00
        previous = bytes(u.mem_read(base+0x32303b8, 8))
        saved = u.context_save()
        u.mem_map(area, 0x6000)

        def watch(u, at, size, _):
            r = at-base
            if r == 0x1a3a00:
                trace["cell"] = get(bp+0xb8, "f")[0], u.reg_read(x.UC_X86_REG_EDX), u.reg_read(x.UC_X86_REG_R8D)
            elif r == 0x68a05f:
                trace.update(height=get(bp+0xb8, "f")[0], success=bool(u.reg_read(x.UC_X86_REG_AL)))
            elif r == 0x2b0527:
                stack = u.reg_read(x.UC_X86_REG_RSP)
                trace["triangle"] = get(stack+0x38, "i") + get(stack+0x60, "iiiBB")
            elif r == 0x6770a0:
                assert u.reg_read(x.UC_X86_REG_RCX) == actor and u.reg_read(x.UC_X86_REG_R8B) == 1
                trace["target"] = get(u.reg_read(x.UC_X86_REG_RDX), "3f")
            else:
                assert r == 0x68a3ba
                u.emu_stop()
        try:
            for r in (0x1a3a00, 0x68a05f, 0x2b0527, 0x6770a0, 0x68a3ba):
                scene.hooks.append(u.hook_add(UC_HOOK_CODE, watch, begin=base+r, end=base+r))
            u.ctl_remove_cache(base+0x68a011, base+0x68a416)
            put(base+0x32303b8, "Q", tes)
            assert get(base+0x2079eb0, "I") == (5,)
            put(tes+0x78, "Q", grid)
            put(grid+0x10, "I4xQ", 5, grid+0x40)
            put(actor, "Q", base+0x191b548)
            put(actor+0x1a, "B", 0x3e)
            put(actor+0x60, "QQ", cell, loaded)
            put(loaded+0x28, "I", 16)
            put(loaded+0x68, "Q", root)
            put(actor+0xf8, "Q", process)
            put(process+8, "Q", middle)
            put(middle+0x250, "Q", c)
            put(c+0xc0, "4f", .125, -.25, .375, 0)
            put(land+0x30, "Q", cell)
            put(cell+0x70, "Q", land)
            put(world+0x158, "Q", world+0x300)
            put(world+0x210, "f", -312.125)
            put(world+0x510, "f", 254.25)
            put(scene.table+0x138, "Q", scene.stub+80)
            u.mem_write(scene.stub+80, b"\x31\xc0\xc3")
            rng = random.Random(13344)
            put(data+0x20, "1156f", *(rng.uniform(-350, 370) for _ in range(1156)))
            heights = get(data+0x20, "1156f")
            for i in range(2048):
                # Grid is x-major; put a single loaded cell in a varying slot.
                cx, cy = rng.randrange(-8, 9), rng.randrange(-8, 9)
                gx, gy = rng.randrange(-2, 3), rng.randrange(-2, 3)
                put(tes+0xb0, "ii", cx-gx, cy-gy)
                u.mem_write(grid+0x40, bytes(200))
                gate = i % 23
                if gate != 1:
                    put(grid+0x40+8*((gx+2)*5+gy+2), "Q", cell)
                put(tes+0xc0, "Q", int(gate == 2))
                state = i//23 % 3 + 5 if gate != 3 else i//23 % 5
                put(cell+0x44, "B", state)
                put(cell+0x40, "B", gate == 4)
                put(cell+0x128, "Q", 0 if gate == 5 else world)
                put(world+0xa0, "B", 16 if gate == 6 else 0)
                put(world+0xa2, "B", gate == 7)
                put(land+0x40, "Q", 0 if gate in (7, 8) else data)
                put(data+0x49b8, "iif", cx, cy, 123.0625)
                edges = (0, .25, 127.75, 128, 128.25, 129, 2047.75, 2048, 2048.75, 2049, 4095.75, 4096)
                a, b = (edges[i//len(edges) % len(edges)], edges[i % len(edges)]) if i < 432 else (
                    rng.uniform(0, 4096), rng.uniform(0, 4096))
                if gate == 9:
                    a = -12289
                z = (-2078, -2078.25, 0, 200, -55.25, 140)[i//23 % 6]
                put(sp+0x30, "3f", cx*4096+a, cy*4096+b, z)
                point = get(sp+0x30, "3f")
                preserve, support = gate == 10, gate == 11
                put(bp+0xa0, "B", preserve)
                put(actor+0x54, "3f", *point)
                put(root+0x6c, "3f", 1, 2, 3)
                put(c+0x218, "I", 129 | (support << 8))
                put(c+0x240, "ff", 321, .5)
                put(c+0x90, "3f", -2, 3, 5)
                put(proxy+0x60, "8f", 7, 8, 9, 0, 4, 5, 6, 0)
                put(proxy+0x28, "I", 2)
                put(phantom+0xf0, "16f", .6, .8, 0, 0, -.64, .48, .6, 0, .48, -.36, .8, 0, .5, 1, 2, 0)
                trace = {}
                for reg, value in ((x.UC_X86_REG_RSP, sp), (x.UC_X86_REG_RBP, bp),
                                   (x.UC_X86_REG_RSI, c), (x.UC_X86_REG_RDI, actor)):
                    u.reg_write(reg, value)
                u.emu_start(base+0x68a011, base+0x68a413, count=50000)
                assert u.reg_read(x.UC_X86_REG_RIP) == base+0x68a3ba
                if not i:
                    trace["samples"] = heights
                yield dict(**trace, point=point, coord=(cx, cy), state=state, interior=gate == 2, blocked=preserve,
                           supported=support, present=gate != 1, inside=gate == 4, world=gate != 5, disabled=gate == 6,
                           loaded=gate not in (7, 8), inherited=gate == 7, actor=get(actor+0x54, "3f"),
                           node=get(root+0x6c, "3f"), flags=get(c+0x218, "I")[0], fall=get(c+0x240, "ff"),
                           output=get(c+0x90, "3f"), velocity=get(proxy+0x60, "3f"), old=get(proxy+0x70, "3f"),
                           contacts=get(proxy+0x28, "I")[0], position=get(phantom+0x120, "3f"))
        finally:
            u.context_restore(saved)
            u.mem_write(base+0x32303b8, previous)
            u.mem_unmap(area, 0x6000)
            u.ctl_remove_cache(base+0x68a011, base+0x68a416)
