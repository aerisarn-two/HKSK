"""1.7.104 bhkCharacterPointCollector body history and listener delivery."""
from contextlib import contextmanager, ExitStack
import random
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x


@contextmanager
def history_heap(native, scene):
    """Supply raw aligned blocks only. Execute CE0A20, CE1250, CE12E0,
    CE0980 and CE1470, including copies, compaction and destruction."""
    u, base, read = native.u, native.base, scene.read
    pool = 0x1e70000
    assert read(base+0x369ac98, "I") == (2,)
    with ExitStack() as stack:
        # AA26B0 / AA2770, single-threaded reference manager.
        stack.callback(u.mem_write, base+0x325a808, bytes(u.mem_read(base+0x325a808, 8)))
        native.movement.put(base+0x325a808, "Q", scene.arena+0x5e00)
        u.mem_map(pool, 0x10000)
        stack.callback(u.mem_unmap, pool, 0x10000)
        page = base+0xcde000
        if not any(lo <= page <= hi for lo, hi, _ in u.mem_regions()):
            u.mem_map(page, 4096)
            stack.callback(u.mem_unmap, page, 4096)
        blocks = {}
        def service(u, at, size, _):
            assert u.reg_read(x.UC_X86_REG_RCX) == base+0x369a810
            arg = u.reg_read(x.UC_X86_REG_RDX)
            if at == base+0xcde250:
                assert u.reg_read(x.UC_X86_REG_R8D) == 16 and arg in (320,640,1280,2560)
                ptr = next(p for p in range(pool, pool+0x10000, 4096) if p not in blocks)
                blocks[ptr] = arg
                u.mem_write(ptr, b"\xcd"*arg)
                u.reg_write(x.UC_X86_REG_RAX, ptr)
            else:
                u.mem_write(arg, b"\xdd"*blocks.pop(arg))
            u.reg_write(x.UC_X86_REG_RIP, scene.stub+17)
        for at in (base+0xcde250, base+0xcde6a0):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, service, begin=at, end=at))
        yield
        assert not blocks, blocks


def snapshot(read, collector, body, stride):
    ptr, capacity, count = read(collector+0x228, "QI4xI")
    assert count <= capacity <= 32
    rows = []
    for i in range(count):
        entry = ptr+80*i
        root, key = read(entry+64, "QI")
        index, rem = divmod(root-body-32, stride)
        assert not rem
        rows.append((index, read(entry, "I")[0], *read(entry+16, "3f4x4f"), read(entry+56, "I")[0], key))
    return capacity, rows


def histories(native):
    """Persistent start collector. Vary parent chains, repeated leaf keys,
    filtered candidates and layer-specific callback sinks independently."""
    from native_proxy import proxy_scene
    u, base, put = native.u, native.base, native.movement.put
    rng = random.Random(0x10dd8a0)
    with proxy_scene(native, False) as scene, history_heap(native, scene):
        read, arena, body = scene.read, scene.arena, scene.body
        collector, source, table, stub = scene.controller+0x350, scene.phantom, scene.table, scene.stub
        point, shape, leaf = arena+0x800, arena+0x900, arena+0xa00
        sink = 0x1e80000
        u.mem_map(sink, 0xd000)
        try:
            put(shape+24, "I", 4)
            put(table+56, "QQ", stub+32, stub+48)
            u.mem_write(stub+32, b"\xc3")
            u.mem_write(stub+48, b"\xc3")
            put(sink, "Q", table)
            put(sink+0xc5c0, "Q", sink)
            put(source+16, "Q", scene.world)
            put(scene.world+0x430, "Q", sink)
            put(leaf, "QI4xQQ", shape, 0, 0, source+32)
            for i in range(16):
                obj = body+256*i
                put(obj+8, "HH", 256, 1)
                put(obj+16, "Q", scene.world)
                put(obj+32, "QI4xQQ", shape, 0xffffffff, 0, 0)
                put(obj+64, "b7xB", -32, 1 if i%3 else 2)
                put(obj+96, "QI4xQQ", shape, 0, 0, obj+32)
                put(obj+128, "QI4xQQ", shape, 0, 0, obj+96)
            def callback(u, at, size, _):
                assert u.reg_read(x.UC_X86_REG_RCX) == sink
                p = u.reg_read(x.UC_X86_REG_RDX)
                assert read(p+32,"Q") == (source+32,)
                calls.append((int(at == stub+48), (read(p+48,"Q")[0]-body-32)//256,
                              *read(p,"3f4x4f"), read(p+40,"I")[0], read(p+56,"I")[0]))
            for at in (stub+32, stub+48):
                scene.hooks.append(u.hook_add(UC_HOOK_CODE, callback, begin=at, end=at))
            for i in range(32):
                if i:
                    native.call(0x10dd3d0, collector, 0)
                for k in range(24):
                    enabled = k%7 != 4
                    layers = [0x10000 | (1,14,16,30)[(j+k+i)%4] for j in range(16)]
                    for j, layer in enumerate(layers):
                        put(body+256*j+0x4c, "I", layer)
                    put(sink+0xc5c0, "Q", sink if enabled else 0)
                    calls, offers, accepted = [], [], []
                    ids = list(range(16)) if k == 0 else [rng.randrange(16) for _ in range(rng.randrange(18))]
                    for j, index in enumerate(ids):
                        if j%5 == 0:
                            native.call(0x10dd880, collector)
                        target = body+256*index
                        child = target+(32,96,128)[(j+k)%3]
                        put(leaf+8, "I", 100*k+j)
                        if child != target+32:
                            put(child+8, "I", 1000*i+50*k+j)
                        put(point,"8f16xQQ", i,k,j,0, 0,0,1,(j-3)*.125, leaf, child)
                        count = read(collector+24,"I")[0]
                        native.call(0x10dd570, collector, point)
                        offers.append((index,*read(point,"3f4x4f"),read(leaf+8,"I")[0],read(child+8,"I")[0],
                                       *read(target+0x48,"B3xI")))
                        if read(collector+24,"I")[0] > count:
                            entry = read(collector+16,"Q")[0]+64*count
                            assert read(entry+32,"QI") == (source+32,0)
                            assert read(entry+48,"QI") == (target+32,offers[-1][9])
                            accepted.append(j)
                    before = snapshot(read,collector,body,256)
                    native.call(0x10dd8a0, collector, limit=50000)
                    assert read(collector+24,"I") == (0,)
                    after = snapshot(read,collector,body,256)
                    refs = [read(body+256*j+10,"H")[0]-1 for j in range(16)]
                    yield dict(frame=k,layers=layers,enabled=enabled,offers=offers,accepted=accepted,
                               before=before,after=after,calls=calls,refs=refs)
                native.call(0x10dd460, collector)
                assert all(read(body+256*j+10,"H")[0] == 1 for j in range(16))
        finally:
            u.mem_unmap(sink, 0xd000)
