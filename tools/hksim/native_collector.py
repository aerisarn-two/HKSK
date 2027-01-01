"""1.7.104 bhkCharacterPointCollector body history and listener delivery."""
from contextlib import contextmanager, ExitStack
import random
import struct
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


class DensePoints:
    """Supply repeated leaf contacts on a few unkeyed bodies. Each offer
    executes 10DD570 inside the running integration, including AA3780."""
    def __init__(self, native, scene, stack):
        self.native, self.scene = native, scene
        self.persistent = scene.controller+0x350
        self.point = scene.arena+0x800
        self.resume = scene.stub+32
        self.pending = []
        u, put = native.u, native.movement.put
        # B9E85E allocates per-point scratch in addition to the two arrays.
        # Reserve a larger contiguous TLS slab for the dense schedules.
        tls = 0x121000
        stack.callback(u.mem_write,tls+8,bytes(u.mem_read(tls+8,40)))
        stack.callback(u.mem_write,tls+0x1000,bytes(u.mem_read(tls+0x1000,0x5000)))
        put(tls+8,"QQQQ",scene.arena+0x5d00,0x5000,tls+0x1000,tls+0x6000)
        u.mem_write(self.resume,b"\xc3")
        shape = scene.arena+0x900
        put(shape+24,"I",4)
        put(scene.phantom+32,"QI",shape,0xffffffff)
        for i in range(4):
            put(scene.body+i*0x400+32,"QI",shape,0xffffffff)
        for addr in (self.resume,native.base+0xb9eb19,native.base+0xb9f1df):
            scene.hooks.append(u.hook_add(UC_HOOK_CODE,self.observe,begin=addr,end=addr))

    def begin(self, seed, frame):
        self.seed, self.frame, self.casts = seed, frame, []

    def cast(self, start, end, near, surfaces):
        u, scene = self.native.u, self.scene
        self.sp = u.reg_read(x.UC_X86_REG_RSP)
        self.sweep = u.reg_read(x.UC_X86_REG_R9)
        assert not self.pending and near in (0,self.persistent)
        count = (5,7,8,9,15,16,17,31,32,33,63,64,65)[(self.seed+5*self.frame+len(self.casts))%13]
        hits = []
        for i in range(count):
            j = (i+self.seed)%len(surfaces)
            normal = surfaces[j][0]
            closing = sum((a-b)*c for a,b,c in zip(start,end,normal))
            gap = (.025,.05,.0625)[(i//3)%3] if near else None
            fraction = None
            if closing > 0:
                fraction = (.25,(i%5)*.125, (count-i)/128, ((i*29+7)%127)/128)[self.seed//13%4]
            # Distinct position tags identify tied candidates after sorting.
            hits.append((j,gap,fraction))
            for ptr,d in ((near,gap),(self.sweep,fraction)):
                if d is not None:
                    self.pending.append((ptr,i,j,normal,d))
        self.casts.append(dict(query=(bool(near),start,end),dense=hits,sorted=[]))
        self.pending.reverse()
        self.next(u)

    def next(self,u):
        read, put = self.scene.read, self.native.movement.put
        if self.pending:
            collector,i,j,n,d = self.pending.pop()
            put(self.point,"8f16xQQ",i,j,0,0,*n,d,self.scene.phantom+32,self.scene.body+0x400*j+32)
            put(self.sp-48,"Q",self.resume)
            u.reg_write(x.UC_X86_REG_RSP,self.sp-48)
            u.reg_write(x.UC_X86_REG_RCX,collector)
            u.reg_write(x.UC_X86_REG_RDX,self.point)
            u.reg_write(x.UC_X86_REG_RIP,self.native.base+0x10dd570)
        else:
            caps = []
            for collector in (self.persistent,self.sweep):
                ptr,count,capacity = read(collector+16,"QII")
                assert (ptr == collector+32) == (capacity == 0x80000008)
                caps.append((count,capacity&0x3fffffff))
            self.casts[-1]["capacity"] = caps
            u.reg_write(x.UC_X86_REG_RSP,self.sp)

    def observe(self,u,at,size,_):
        if at == self.resume:
            self.next(u)
            return
        ptr,count = self.scene.read(self.sweep+16,"QI")
        self.casts[-1]["sorted"] = [int(self.scene.read(ptr+64*j,"f")[0]) for j in range(count)]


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


def triangle_rays(native):
    """Unkeyed hkpTriangleShape, including exact plane and edge boundaries."""
    from native_proxy import proxy_scene
    rng = random.Random(0xb445a0)
    with proxy_scene(native, False) as scene:
        shape, frame, ray, out, flag = (scene.arena+i for i in (0x800,0x900,0xa00,0xb00,0xc00))
        put, read = native.movement.put, scene.read
        for i in range(4096):
            def vector():
                return tuple(rng.uniform(-2,2) for _ in range(3))
            c, s = ((1,0),(.6,.8),(0,1),(.8,-.6))[i%4]
            put(frame,"16f", c,s,0,0, -s,c,0,0, 0,0,1,0, *vector(),0)
            radius = (0,.025,.125)[i%3]
            extra = (0,.0625,.1)[i//3%3]
            if i < 1024:
                vertices = [(0,0,0),(1,0,0),(0,1,0)]
                if i%2:
                    vertices.reverse()
                x0 = (0,.5,1,-.0001,-.000101,1.0001,-.000099,.75)[i//2%8]
                y0 = (0,.25,.5,1)[i//16%4]
                start = (x0,y0,(1,0,-1,0)[i//64%4])
                end = (x0,y0,(-1,1,0,0)[i//256%4])
            else:
                vertices = [vector() for _ in range(3)]
                start = vector()
                end = vector() if i%4 == 0 else tuple(sum(v[j] for v in vertices)*(2/3)-start[j] for j in range(3))
            extrusion = vector() if i%3 == 2 else (0,0,0)
            put(shape,"Q16xI4xf",native.base+0x19ea130,3,radius)
            for j,v in enumerate([*vertices,extrusion]):
                put(shape+48+16*j,"4f",*v,0)
            native.call(0xb444d0,shape,frame,0,out,xmm2=extra)
            bounds = read(out,"3f4x3f")
            limit = (1,.5,.75,1)[i//5%4]
            put(ray,"8f",*start,0,*end,0)
            put(out+16,"f12xI",limit,42)
            put(out+64,"I",0)
            native.call(0xb445a0,shape,flag,ray,out)
            hit = read(out,"3f4xf") if read(flag,"B")[0] else None
            assert not hit or read(out+32,"I") == (0xffffffff,)
            yield dict(shape=read(shape+48,"3f4x3f4x3f4x3f"),radius=radius,extra=extra,
                       frame=read(frame,"3f4x3f4x3f4x3f"),bounds=bounds,ray=read(ray,"3f4x3f"),limit=limit,hit=hit)


def triangle_points(native):
    """Two linked collectors. Interleave starts and sweeps, recording the
    entire output after every call, including calls rejecting a back face."""
    from native_proxy import proxy_scene
    rng = random.Random(0x10ddad0)
    with proxy_scene(native, False) as scene, history_heap(native,scene):
        put, read, base = native.movement.put, scene.read, native.base
        start, sweep = scene.controller+0x350, scene.arena+0x5000
        shape, frame, point = (scene.arena+i for i in (0x800,0x900,0xa00))
        native.call(0x10dd3d0,sweep,start)
        put(scene.phantom+32,"QI",shape,0xffffffff)
        for i in range(4):
            body = scene.body+256*i
            put(body+32,"QI4xQ",shape,0xffffffff,frame)
            put(body+64,"b7xB3xI",-32,1,1)
        def points(collector):
            ptr,count = read(collector+16,"QI")
            return [(read(ptr+64*j+56,"I")[0],read(ptr+64*j+40,"I")[0]) for j in range(count)]
        for i in range(512):
            native.call(0x10dd880,start)
            native.call(0x10dd880,sweep)
            for j in range(16):
                second = j%2 if i%2 else j//8
                collector = sweep if second else start
                c,s = ((1,0),(.6,.8),(0,1),(.8,-.6))[i//8%4]
                put(frame,"16f", c,0,-s,0, 0,1,0,0, s,0,c,0, 1,-2,3,0)
                vertices = [(0,0,0),(1,0,0),(0,1,0)]
                if i%7 == 0:
                    vertices = [tuple(rng.uniform(-1,1) for _ in range(3)) for _ in range(3)]
                elif i%11 == 0:
                    vertices.reverse()
                elif i%13 == 0:
                    vertices[1] = vertices[0]
                triangle = rng.randrange(5) != 0
                put(shape,"Q16xI",base+(0x19ea130 if triangle else 0x19e6e00),3 if triangle else 4)
                for k,v in enumerate(vertices):
                    put(shape+48+16*k,"4f",*v,0)
                position = tuple(rng.randrange(-2,3)/4 for _ in range(3))
                normal = rng.choice(((s,0,c),(-s,0,-c),(0,1,0),(0,0,1),(.6,0,.8),
                                     (.008726535,0,.999961913),(.00872,0,.999962)))
                body = rng.randrange(4)
                target = scene.body+256*body+32
                put(target+8,"I",j)
                put(point,"8f16xQQ",*position,0,*normal,j/16,scene.phantom+32,target)
                score = None
                if triangle:
                    native.call(0x10941a0,shape,frame,point+16)
                    score = struct.unpack("<f",struct.pack("<I",native.u.reg_read(x.UC_X86_REG_XMM0)&0xffffffff))[0]
                native.call(0x10dd570,collector,point)
                yield dict(index=j,second=second,body=body,vertices=read(shape+48,"3f4x3f4x3f") if triangle else None,
                           frame=read(frame,"3f4x3f4x3f4x3f"),point=read(point,"3f4x4f"),score=score,
                           points=points(collector))
        native.call(0x10dd460,sweep)
        native.call(0x10dd460,start)
