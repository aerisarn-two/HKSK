"""689370: ordinary NPC controller input versus distant navmesh placement."""
from contextlib import ExitStack
import random
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_proxy import proxy_scene


def distant(native, filters=False, sweep=False):
    with proxy_scene(native, True) as scene:
        yield from run(native, scene, filters or sweep, sweep)


def run(native, scene, filters=False, sweep=False):
    u, base, put = native.u, native.base, native.movement.put
    c, proxy, phantom, get = scene.controller, scene.proxy, scene.phantom, scene.read
    a, s = scene.arena, scene.stub
    actor, process, middle, cell, root, viewer, timer, move = (
        a+i for i in (0x400, 0x700, 0x900, 0xc00, 0xd00, 0xe00, 0xf00, 0x300))
    race, info, mesh, vertices, triangles = (a+i for i in (0x4500, 0x4700, 0x4800, 0x4900, 0x4a00))
    saved = [(base+r, bytes(u.mem_read(base+r, size))) for r, size in (
        (0x31df300, 8), (0x31a5720, 8), (0x17c8440, 8), (0x32432d4, 16), (0x20b6c80, 1),
        (0x17c8e68, 8), (0x17c8e70, 8))]
    put(base+0x31df300, "Q", 0)
    put(base+0x31a5720, "Q", timer)
    put(base+0x17c8440, "Q", s+208)
    put(base+0x17c8e68, "Q", s+208)
    put(base+0x17c8e70, "Q", s+176)
    u.mem_write(s+208, bytes.fromhex("b8 01000000 c3"))
    u.mem_write(s+176, bytes.fromhex("31c0 c3"))
    assert get(base+0x20b6c98, "f")[0] == 2048 and get(base+0x20b6cb0, "f")[0] == 4096
    put(base+0x32432d4, "fIfI", 4096**2, 0, 2048**2, 0)
    put(actor, "Q", base+0x191b548)
    put(actor+0x38, "Q", base+0x191bec0)
    put(actor+0x60, "QQ", cell, cell)
    put(actor+0xc0, "Q", base+0x191c018)
    put(actor+0xf8, "Q", process)
    put(actor+0x1f8, "Q", race)
    put(process+8, "Q", middle)
    put(middle+0x250, "Q", c)
    put(cell+0x68, "Q", root)
    put(root, "Q", root+16)
    put(root+16+0x28, "Q", s+192)
    u.mem_write(s+192, bytes.fromhex("4889c8 c3"))
    put(timer+8, "Q", timer+0x48)
    put(timer+0x48, "Q", timer+0x60)
    put(info+0x28, "Q", mesh)
    put(mesh+8, "I4xQ", 11, vertices)
    put(mesh+0x28, "Q", triangles)
    put(triangles+16, "HHH", 1, 0, 2)
    put(c+0xc0, "4f", .125, -.25, .375, 0)
    put(c+0x21c, "i", 11)
    put(a+0x2b00, "Q", a+0x2c00)
    put(a+0x2c00+0x140, "Q", s+176)
    put(scene.table+0x138, "Q", s+176)
    if filters:
        put(a+0x2c00+0x138, "Q", s+176)
    attachment = ExitStack()
    if sweep:
        from native_stride import attach_world
        from native_machine import STUB
        put(actor+0x1a, "B", 0x3e)
        put(cell+0x28, "I", 16)
        put(a+0x2c00+0x138, "Q", s+48)
        # Controller +78 follows its +330 object's +140 to world +430.
        # The filter service instead calls +140 on that +430 object.
        put(scene.world, "Q", a+0x4100)
        put(a+0x4100+0x140, "Q", s+224)
        for j in range(2):
            put(scene.body+j*0x400+32, "Q", a+0x5500+j*256)

    def cache():
        ptr, count = get(phantom+0x1a0, "QI")
        return [bodies.index(get(ptr+16*j+8, "Q")[0]-32) for j in range(count)]

    def observe(u, at, size, _):
        r = at-base
        rcx, rdx = u.reg_read(x.UC_X86_REG_RCX), u.reg_read(x.UC_X86_REG_RDX)
        if r == 0xb6f9f0:
            assert rcx == phantom
            result["stores"].append(get(rdx, "3f4x3f"))
            return
        if r == 0x66cea0:
            assert filters and rcx == a+0x2b00
            if sweep:
                result["refresh"] = len(result["stores"]), cache()
            result["writes"].append(rdx & 0xffffffff)
            return
        if r in (0x689c78, 0x689c04):
            assert rcx == c
            result.update(route=r, frame=get(rdx, "8fB"))
            u.reg_write(x.UC_X86_REG_RIP, base+0x68a413)
            return
        if r == 0x6896ee:
            result["tested"] = True
            return
        if r in (0x6be3b2, 0x6be3fa, 0x6899e7):
            u.reg_write(x.UC_X86_REG_RAX, viewer)
        elif r in (0x6be40d, 0x6899fa):
            assert rcx == root and rdx == viewer
            u.reg_write(x.UC_X86_REG_RAX, int(visible))
        elif r == 0x6be564:
            result["lookup"] = True
            u.mem_write(rdx, bytes(64))
            if resolved:
                put(rdx+16, "Q", info)
                put(rdx+40, "H", 1)
        elif r == 0x6c0470:
            assert rcx == c+16
            result.update(route=r, event=get(rdx, "3f"))
            return
        u.reg_write(x.UC_X86_REG_RIP, at+size)

    extra = (0xb6f9f0,) if sweep else ()
    for r in (0x689c78, 0x689c04, 0x6896ee, 0x6be3b2, 0x6be3fa, 0x6899e7,
              0x6be40d, 0x6899fa, 0x6be564, 0x6c0470, 0x66cea0, *extra):
        scene.hooks.append(u.hook_add(UC_HOOK_CODE, observe, begin=base+r, end=base+r))
    try:
        rng = random.Random(38308)
        for i in range(1024):
            visible, bit18 = bool(i & 1), bool(i & 2)
            distance = (2048, 2048.25, 4096, 4096.25, 8192, 0, 2200, 5000)[i//4 % 8]
            flags = (bit18 << 18) | (i//32 % 4 << 25) | (i//128 % 2)
            enabled = i % 23 != 0
            gate = i % 17
            graph = gate != 0
            race9, state10, cell13 = gate == 1, gate == 2, gate == 3
            life9 = gate == 8
            mode = (1 if i % 2 else 2) if gate == 4 else 0
            flags |= int(gate == 5) << 17
            target, active = gate in (6, 7), gate != 7
            resolved = i % 13 != 0
            put(timer+0x18, "I4xI", active, 4 if target else 0)
            put(timer+0x98, "Q", actor if target else 0)
            put(base+0x20b6c80, "B", enabled)
            put(actor+0x204, "I", graph << 8)
            put(actor+0xc8, "I", (state10 << 10) | ((9 if life9 else 0) << 21))
            put(race+0x108, "I", race9 << 9)
            put(cell+0x10, "I", cell13 << 13)
            put(c+0x218, "I", flags)
            put(c+0x200, "I", mode)
            put(c+0x22c, "f", 1.25)
            put(c+0x24c, "ff", -.125, .33)
            put(c+0x110, "4f", 0, 0, 1, 0)
            put(c+0x90, "4f", 1, 2, 3, 0)
            put(proxy+0x70, "4f", 4, 5, 6, 0)
            put(proxy+0x28, "I", 2)
            basis = ((1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0),
                     (0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0),
                     (.6, .8, 0, 0, -.64, .48, .6, 0, .48, -.36, .8, 0))[i % 3]
            if not sweep or not i%32:
                put(phantom+0xf0, "16f", *basis, .5, 1, 2, 0)
            put(actor+0x48, "6f", 0, 0, rng.uniform(-5, 5), 10, -5, 30)
            put(viewer+0xa0, "3f", 10+distance, -5, 30+(3100 if i % 7 == 0 else 0))
            put(move, "3f", *((rng.uniform(-25, 25), rng.uniform(-32, 32), 7) if i % 11 else (0, 0, 0)))
            put(middle+0x2a8, "f", 77)
            put(vertices, "9f", *(rng.uniform(-250, 250) for _ in range(9)))
            result = dict(tested=False, lookup=False)
            if sweep:
                # Keep the new height inside the supplied sweep world.
                z = (50, 75, 120, 25)[i%4]
                put(vertices, "9f", -100,-100,z, 150,-100,z+30, -100,150,z-25)
                if not i%32:
                    attachment.close()
                    spec, bodies, _ = attach_world(native, scene, attachment, i//32, .05, .125, 1.5)
                    result["world"] = spec
                    world = get(phantom+16, "Q")[0]
                    u.mem_write(s+224, b"\x48\xb8"+world.to_bytes(8, "little")+b"\xc3")
                    heap = get(STUB+32, "Q")[0]
                put(STUB+32, "Q", heap)
                result.update(stores=[], initial=get(phantom+0xf0, "16f"))
            if filters:
                # Carry the actual filter between near and distant calls.
                # Other controller and scene inputs are reset independently.
                if not sweep and i%16 == 0:
                    put(phantom+0x4c, "I", (0x1234051e, 0xa53edf1e, 0x87008001, 0x1111011e)[i//16%4])
                attached = sweep or i%11 != 7
                put(phantom+0x18, "Q", a+0x2b00 if attached else 0)
                result.update(before=get(phantom+0x4c, "I")[0], attached=attached, writes=[])
            native.call(0x689370, actor, r8=move, xmm1=.03125, limit=200000)
            if filters:
                result["after"] = get(phantom+0x4c, "I")[0]
            assert "route" in result and get(mesh+8, "I")[0] == 11
            row = dict(**result, visible=visible, viewer=get(viewer+0xa0, "3f"), flags=flags, enabled=enabled,
                       graph=graph, race9=race9, life9=life9, state10=state10, cell13=cell13, mode=mode, target=target,
                       active=active, resolved=resolved, yaw=get(actor+0x50, "f")[0], move=get(move, "3f"),
                       vertices=get(vertices, "9f"), basis=basis, phantom=get(phantom+0xf0, "16f"),
                       normal=get(c+0x110, "3f"), tilt=get(c+0x24c, "ff"), output=get(c+0x90, "3f"),
                        previous=get(proxy+0x70, "3f"), contacts=get(proxy+0x28, "I")[0], time=get(c+0x22c, "f")[0])
            if sweep:
                row["order"] = cache()
                if i%3 == 1:
                    put(move, "3f", (i%7-3)*14, (i%9-4)*8, (35, 75, 105, 165)[i%4])
                    native.call(0x6770a0, actor, move, 1, limit=200000)
                    assert get(root+0x6c, "3f") == get(actor+0x54, "3f") == get(move, "3f")
                    row.update(relocate=get(move, "3f"), placed=get(phantom+0x120, "3f"), moved=cache())
            yield row
    finally:
        attachment.close()
        for at, data in saved:
            u.mem_write(at, data)
