"""hkpSimpleConstraintContactMgr lifecycle, AE 1.7.104."""
from contextlib import ExitStack
import random
import struct

from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_movement import bits


def impact_limits(native, *, modifiers=False, dynamic=False):
    """B8D310 through the immediate B6C6B0 report, before C243C0.
    One fresh point, optional modifier chain and moving second body."""
    if dynamic:
        modifiers = True
    u, put, base = native.u, native.movement.put, native.base
    def get(p,fmt="Q"):
        return struct.unpack("<"+fmt,u.mem_read(p,struct.calcsize("<"+fmt)))
    arena = 0x1f60000
    mgr, world, query, entry = arena,arena+0x200,arena+0x600,arena+0x700
    data, constraint = mgr+0x28,mgr+0x78
    atom, first, fixed, acc, zero = arena+0x800,arena+0x1000,arena+0x1400,arena+0x1800,arena+0x1900
    listeners, stub = arena+0x1a00,arena+0x1b00
    point, props = atom+48,atom+80
    rng = random.Random(0xb8d663)
    with ExitStack() as stack:
        u.mem_map(arena,0x2000)
        stack.callback(u.mem_unmap,arena,0x2000)
        u.mem_map(base+0x3271000,4096)
        stack.callback(u.mem_unmap,base+0x3271000,4096)
        if modifiers:
            u.mem_map(base+0x3265000,4096)
            stack.callback(u.mem_unmap,base+0x3265000,4096)
            put(first+0x170,"12f",.8,.6,0,0,-.6,.8,0,0,0,0,1,0)
            put(fixed+0x170,"12f",1,0,0,0,0,.8,.6,0,0,-.6,.8,0)
        put(data,"Q",base+0x19f6090)
        put(data+0x38,"QQ",constraint,atom)
        put(constraint+0x18,"Q",data)
        put(constraint+0x28,"QQ",first,fixed)
        put(constraint+0x60,"Q",entry)
        put(query,"f",.0078125)
        put(query+0x30,"QQ",acc,zero)
        put(query+0x70,"Q",constraint)
        put(atom,"4H2xB",25,112,1,1,32)
        put(world+0xc8,"Q",world+0x300)
        put(world+0x380,"Q",world+0x380)
        put(world+0x3f0,"f",1)
        put(world+0x268,"QI",listeners,4)
        put(listeners,"4Q",listeners+48,0,listeners+64,listeners+64)
        put(listeners+48,"Q",listeners+80)
        put(listeners+64,"Q",listeners+80)
        put(listeners+88,"Q",stub)
        u.mem_write(stub,b"\xc3")
        for body,slot,kind in ((first,acc,3),(fixed,zero,3 if dynamic else 5)):
            put(body+0x10,"Q",world)
            put(body+0x160,"B",kind)
            put(slot+0x40,"12f",1,0,0,0,0,1,0,0,0,0,1,0)
        def watch(u,at,size,_):
            reg = u.reg_read
            if at == stub:
                ptr = reg(x.UC_X86_REG_RDX)
                assert reg(x.UC_X86_REG_R8D) == 1
                assert get(ptr,"HH4x3Q") == (1,1,constraint,props,point)
                result["reports"].append((reg(x.UC_X86_REG_RCX)-listeners-48)//16)
            elif at == base+0xc27bc0:
                result["impulse"] = get(reg(x.UC_X86_REG_RDX),"3f")
            elif at == base+0xc27e45:
                result["sliding"] = True
            else:
                result["speed"] = get(reg(x.UC_X86_REG_RSP)+0x58,"f")[0]
        for at in (stub,base+0xc27bc0,base+0xc27e45,base+0xb8d549):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))
        for i in range(2048):
            code = (38,39,64,128)[i%4] if i<128 else (39,64,96,128)[i%4]
            cap = (0,1,40,47,63,78,100,255)[i//4%8]
            mu = (0,22,40,52,68)[i//32%5]
            def vector(r):
                return [rng.uniform(-r,r) for _ in range(3)]
            pos,linear,angular = vector(1),vector(10),vector(3)
            linear[2] = -rng.uniform(2,20)
            if i<128:
                angular = [0]*3
                linear[2] = (-.9999999403953552,-1,-1.0000001192092896,-2)[i//32]
            put(point,"3f4x4f",*pos,0,0,1,-.125)
            put(props,"2f8x4B4xf",.25,.375,mu,code,cap,1,-.5)
            put(entry+0x22,"B",1)
            put(first+0x22c,"f3f4x3f",.5,*linear,*angular)
            put(acc+16,"3f4x3f4x4f",*linear,*angular,1,1.25,2,.5)
            result = dict(position=get(point,"3f"),initial=get(acc+16,"3f4x3f"),codes=[mu,code,cap],reports=[])
            if modifiers:
                # The body frames need not match the sampled accumulator bases.
                kinds = ((26,),(27,),(29,),(31,),(26,27,29,31),(31,29,27,26),
                         (29,31,26),(31,26,29),(26,31,27),(27,26,31),(29,26,31,27),(27,29),
                         (30,26),(26,30,31),(26,31,26),(29,26,29,26))[(i+i//16)%16]
                if dynamic and i%5 == 0:
                    kinds = ()
                basis = (1,0,0,0,0,.8,-.6,0,0,.6,.8,0) if i%3 else (1,0,0,0,0,1,0,0,0,0,1,0)
                put(acc+64,"12f",*basis)
                result.update(chain=[],frame=get(first+0x170,"12f"),basis=get(acc+64,"12f"))
                ptr = arena+0xc00
                put(constraint+32,"Q",ptr if kinds else 0)
                for j,kind in enumerate(kinds):
                    put(ptr,"H22xQ",kind,ptr+0x60 if j+1<len(kinds) else atom)
                    if kind == 26:
                        put(ptr+48,"4f",(0,.25,.6,1)[(i//12+j)%4],0,0,0)
                    elif kind == 27:
                        factors = (.7,.7,.7) if i//12%2 else (.25,.75,1.5)
                        put(ptr+48,"8f",*factors,(.25,1,1.5)[i//24%3],1,1,1,1)
                    else:
                        put(ptr+48,"8f",*vector(.5),0,*vector(.5),0)
                    result["chain"].append([kind,*get(ptr+48,"4f")])
                    if dynamic and kind in (27,31):
                        if kind == 27:
                            put(ptr+64,"4f",1.25,.25,1.5,.75)
                        result["chain"][-1].extend(get(ptr+64,"4f"))
                    ptr += 0x60
                put(zero+16,"8f",*([0]*8))
                if i%5:
                    put(point+16,"3f",0,.6,.8)
                result["normal"] = get(point+16,"3f")
            if dynamic:
                # Body angular velocities feed B53110. B8AC70 reads the
                # separately supplied accumulator orientations and velocities.
                other,spin,center = vector(7),vector(2),vector(.75)
                mass = (.25,.375,1,1.125)[i%4]
                put(fixed+0x22c,"f3f4x3f",mass,*other,*spin)
                put(zero+16,"3f4x3f4x4f",*other,*spin,1.75,.625,1,mass)
                put(zero+64,"12f",.8,0,.6,0,0,1,0,0,-.6,0,.8,0)
                put(zero+112,"3f",*center)
                result.update(second=get(zero+16,"3f4x3f4x4f12f3f"),secondFrame=get(fixed+0x170,"12f"))
            native.call(0xb8d310,data,query,atom,2)
            assert get(entry+0x22,"B")[0] == 0 and not get(props+19,"B")[0]
            result.update(history=get(props,"2f16xf"),velocity=get(acc+16,"3f4x3f"))
            if dynamic:
                result.update(body=get(first+0x230,"3f4x3f"),otherBody=get(fixed+0x230,"3f4x3f"),
                    otherVelocity=get(zero+16,"3f4x3f"))
            elif modifiers:
                assert get(zero+32,"3f") == (0,)*3
                result["fixed"] = get(zero+16,"3f")
                result["body"] = get(first+0x230,"3f4x3f")
            else:
                assert result["velocity"] == get(first+0x230,"3f4x3f")
            yield result


def capsule_features(native):
    """C94190 with the three C84B20 distance sentinels. World endpoints
    include coincident, antiparallel, near-axis and exact threshold cases."""
    rng = random.Random(0xc94190)
    a = native.stack+72
    b, out = a+32, a+64
    put = native.movement.put
    def get(p,fmt):
        return struct.unpack("<"+fmt,native.u.mem_read(p,struct.calcsize("<"+fmt)))
    for i in range(4096):
        tolerance = (0,.03125,.125,.25)[i//8%4]
        ra,rb = .125,.25
        x,y,z = (rng.uniform(-1,1) for _ in range(3))
        first = (-.5,0,0,.5,0,0)
        if i%8 == 0:
            offset = (0,2**-26,2**-13,ra+rb+tolerance)[i//32%4]
            second = (-.25,offset,0,.25,offset,0)
        elif i%8 == 1:
            second = (0,-.5,0,0,.5,0)
        elif i%8 < 5:
            u = (.5,.25,1)[i%8-2]
            second = (x-u,y*.5,0,x+u,y*.5+rng.choice((0,.0001,.25,.5)),z*.125)
        else:
            first = (x,y,z,-x,-y,-z)
            second = tuple(rng.uniform(-1,1) for _ in range(6))
        if i//128%2:
            first = (*first[3:],*first[:3])
        put(a,"3f4x3f4x3f4x3f4x",*first,*second)
        for j in range(3):
            put(out+32*j,"28xf",tolerance)
        put(native.stack+40,"Q",out)
        native.call(0xc94190,a,r8=b,xmm1=ra,xmm3=rb)
        yield dict(a=(*get(a,"3f4x3f"),ra),b=(*get(b,"3f4x3f"),rb),tolerance=tolerance,
                   points=[get(p,"3f4x4f") if get(p+28,"f")[0]<tolerance else None
                           for p in (out,out+32,out+64)])


def coefficients(native):
    p = native.stack+64
    for i, value in enumerate(struct.unpack("<256f", native.u.mem_read(native.base+0x19ba8c0,1024))):
        codes = []
        for word in (bits(value)-1 if i else 0, bits(value), bits(value)+1):
            native.movement.put(p, "I", word)
            native.call(0xaa4190, p+4, p)
            codes.append(native.u.mem_read(p+4,1)[0])
        yield [value, *codes]


def lifetimes(native, *, growth=False, listeners=False):
    """Execute the constructor and add/remove virtuals. Supply the atom
    heap, constraint owner services, listener policies and collision input."""
    u, put, base = native.u, native.movement.put, native.base
    def get(p, fmt="Q"):
        return struct.unpack("<"+fmt, u.mem_read(p, struct.calcsize("<"+fmt)))

    arena = 0x1f60000
    manager, world, owner = arena+0x100, arena+0x300, arena+0x700
    first, second = arena+0x1000, arena+0x1400
    config, output, point, entry = arena+0x1800, arena+0x1900, arena+0x1a00, arena+0x1b00
    heap, listener, dispatcher = arena+0x800, arena+0x900, arena+0x3000
    alloc, free, attach, detach, request, added, removed = range(arena, arena+112, 16)
    id_alloc, id_resize, id_free = arena+112,arena+128,arena+144
    with ExitStack() as stack:
        size = 0x11000 if growth else 0x7000
        u.mem_map(arena, size)
        stack.callback(u.mem_unmap, arena, size)
        stack.callback(u.mem_write, native.tls+0x58, bytes(u.mem_read(native.tls+0x58, 8)))
        put(native.tls+0x58, "Q", heap)
        put(heap, "3Q", heap, alloc, free)
        put(owner, "Q", owner+0x40)
        put(owner+0x58, "3Q", attach, detach, request)
        put(listener, "Q", listener+0x10)
        put(listener+0x30, "QQ", added, removed)
        put(listener+8, "Q", listener)
        put(world+0x258, "QI", listener+8, 1)
        put(world+0xd8, "Q", dispatcher)
        put(output+8, "Q", owner)
        if listeners:
            for i in range(6):
                put(listener+64+16*i,"Q",listener+16)
        def contacts(at,arg):
            observer = (u.reg_read(x.UC_X86_REG_RCX)-listener-64)//16
            source = get(arg+(24 if at == added else 32))[0]
            which = (first,second,0).index(source)
            assert observer//2 == which
            if at == added:
                ident, delay = get(arg+88,"HH")
                props = get(arg+48)[0]
                notices.append([observer,ident,*get(props+16,"BBB"),delay,get(arg+60,"I")[0]])
                if observer == 5:
                    put(arg+90,"H",k%6)
                    put(props+16,"BBB",24+k%20,0 if k%3 else 64,40 if k%4 else 0)
                    if reject:
                        put(arg+60,"I",1)
                if observer == 1 and k%5 == 0:
                    put(arg+60,"I",0)
                    put(arg+90,"H",7)
                    put(props+16,"BBB",48,32,0)
                if observer == 3 and k%7 == 0:
                    put(arg+60,"I",1)
            else:
                ident = get(arg,"H")[0]
                props = get(arg+8)[0]
                notices.append([observer,ident,*get(props+16,"BBB")])
            if observer == 5:
                events.append(["add",ident,get(arg+56,"f")[0]] if at == added else ["remove",ident])
        blocks = {}
        if growth:
            allocator = base+0x20bce08
            stack.callback(u.mem_write,allocator,bytes(u.mem_read(allocator,8)))
            put(allocator,"Q",heap+64)
            put(heap+88,"3Q",id_alloc,id_free,id_resize)
            def ids_heap(u, at, size, _):
                reg = u.reg_read
                old, length = get(manager+0x40,"Q4xI")
                if at == id_free:
                    assert (reg(x.UC_X86_REG_RDX),reg(x.UC_X86_REG_R8D)) == (old,length)
                    return
                initial = at == id_alloc
                arg = reg(x.UC_X86_REG_RDX if initial else x.UC_X86_REG_R9)
                assert initial == (length == 0x80000008)
                assert get(arg,"I")[0] == 2*(length & 0x3fffffff) <= 256
                ptr = arena+(0x1d00 if old == arena+0x1c00 else 0x1c00)
                if not initial:
                    assert (reg(x.UC_X86_REG_RDX),reg(x.UC_X86_REG_R8D)) == (old,length)
                    u.mem_write(ptr,bytes(u.mem_read(old,length)))
                u.reg_write(x.UC_X86_REG_RAX,ptr)
            for at in (id_alloc,id_resize,id_free):
                u.mem_write(at,b"\xc3")
                stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,ids_heap,begin=at,end=at))
        def watch(u, at, size, _):
            arg = u.reg_read(x.UC_X86_REG_RDX)
            if at == alloc:
                pages = (7,12) if growth else (2,6)
                ptr = next(arena+i*4096 for i in pages if arena+i*4096 not in blocks)
                assert 0 < arg <= (0x5000 if growth else 4096)
                blocks[ptr] = arg
                u.mem_write(ptr, b"\xcd"*arg)
                u.reg_write(x.UC_X86_REG_RAX, ptr)
            elif at == free:
                assert blocks.pop(arg) == u.reg_read(x.UC_X86_REG_R8D)
            elif listeners and at in (added,removed):
                contacts(at,arg)
            elif at == added:
                events.append(["add", get(arg+88,"H")[0], get(arg+56,"f")[0]])
                if growth:
                    put(get(arg+48)[0]+18,"B",cap)
                if reject:
                    put(arg+60, "I", 1)
            elif at == removed:
                events.append(["remove", get(arg,"H")[0]])
            else:
                assert arg == manager+0x78
                if at == attach:
                    events.append(["attach"])
                    put(arg+0x60, "Q", entry)
                    p = get(manager+0x68)[0]
                    put(entry+0x18, "QH", p, get(p+2,"H")[0])
                elif at == detach:
                    events.append(["detach"])
                    put(arg+0x60, "Q", 0)
                else:
                    assert u.reg_read(x.UC_X86_REG_R8D) == 1
                    events.append(["request"])
        for at in (alloc, free, attach, detach, request, added, removed):
            u.mem_write(at, b"\xc3")
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, watch, begin=at, end=at))

        rng = random.Random(0xb7d3b0)
        for seed in ((0,1,7,15) if growth else range(64)):
            blocks.clear()
            u.mem_write(manager, bytes(0x100))
            u.mem_write(owner+16, bytes(16))
            u.mem_write(entry, bytes(64))
            materials = []
            for i, body in enumerate((first, second)):
                put(body+0x40, "b", -32)
                put(body+0x139, "B", (seed >> (2*i))%4)
                put(body+0xd2, "Hff", bits(rng.random()) >> 16,
                    rng.choice((0,.009,.01,.217,.5,1,1.3,3,200)), (seed >> 4)*.125 if seed%3 else 0)
                put(body+0x22c, "f", .25*(i+1))
                materials.append([*get(body+0xd2,"Hff"), get(body+0x139,"B")[0], get(body+0x22c,"f")[0]])
            priority = seed%7
            put(dispatcher+0x278c, "H", priority)
            native.call(0xb7d190, manager, world, first, second)
            assert get(manager+0xb0, "B") == (priority,)
            if listeners:
                arrays = []
                for side,addr in enumerate((first+0x290,second+0x290,world+0x258)):
                    items = [2*side,-1,2*side,2*side+1] if side == 2 or seed & (1<<side) else [-1] if seed & 4 else []
                    ptr = listener+0x100+64*side
                    put(addr,"QI" if side == 2 else "QH",ptr,len(items))
                    put(ptr,f"{len(items)}Q",*(0 if i < 0 else listener+64+16*i for i in items))
                    arrays.append(items)
            rows, live = [], []
            limit = get(get(manager+0x68)[0]+12,"H")[0]
            depth = limit+2 if growth else 8
            offers = {0:(limit-2,1), 2:(-1,), 3:(3-limit,), 17:(3,-2,-1)} if growth else {}
            for k in range(2*depth+32):
                events = []
                notices = []
                reservations = []
                for delta in offers.get(k,()):
                    native.call(0xb7d6f0,manager,delta & 0xffffffff)
                    reservations.append([delta,u.reg_read(x.UC_X86_REG_EAX),get(manager+32,"H")[0]])
                if k < depth or (k < depth+32 and (not live or len(live) < depth and rng.random() < .5)):
                    reject = k >= depth and rng.random() < .2
                    flip = rng.randrange(2)
                    fast = rng.randrange(2)
                    put(config+0x89, "B", fast)
                    inputs, keys = [], []
                    for i, body in enumerate((first,second)):
                        put(body+0x1c0, "3f", *[rng.uniform(-1,1) for _ in range(3)])
                        put(body+0x230, "3f4x3f", *[rng.uniform(-8,8) for _ in range(6)])
                        inputs.append([*get(body+0x1c0,"3f"), *get(body+0x230,"3f4x3f")])
                        leaf = body+0x300
                        key = rng.choice((0xffffffff, rng.randrange(256)))
                        put(leaf+8, "I12xQ", key, body+32)
                        put(body+40, "I", 100+i)
                        keys.append([key,100+i])
                    put(point, "8f", k, rng.random(), rng.random(), 0, 0, .6, .8, rng.uniform(-.1,.1))
                    put(native.stack+40, "3Q", output, 0, point)
                    a,b = (second,first) if flip else (first,second)
                    cap = 40 if k%5 == 0 else 0
                    native.call(0xb7d3b0, manager, a+0x300, b+0x300, config)
                    result = u.reg_read(x.UC_X86_REG_EAX) & 0xffff
                    if result != 65535:
                        live.append(result)
                    op = dict(add=get(point, "8f"), fast=fast, reject=reject, flip=flip,
                              inputs=inputs, keys=keys, result=result)
                    if growth:
                        op["cap"] = cap
                elif live:
                    ident = live.pop(rng.randrange(len(live)))
                    native.call(0xb7d730, manager, ident, owner)
                    op = dict(remove=ident)
                else:
                    break
                p = get(manager+0x68)[0]
                count, capacity, ka,kb,stride,limit = get(p+4,"HHBBB1xH")
                assert count == len(live) and p in blocks and len(blocks) == 1
                assert not count or get(entry+0x18, "QH") == (p,get(p+2,"H")[0])
                ids = list(u.mem_read(get(manager+0x40)[0], get(manager+0x48,"I")[0]))
                slots = []
                for j in range(count):
                    q = p+48+capacity*32+stride*j
                    slots.append([get(p+48+32*j,"f")[0], *get(q,"2f8x4B4xf"), *get(q+32,f"{ka+kb}I")])
                rows.append(dict(**op, events=events, ids=ids, slots=slots, capacity=capacity,
                    size=get(p+2,"H")[0], limit=limit, stats=get(owner+16,"4I"),
                    manifold=get(p+16,"HHfH")))
                if growth:
                    rows[-1].update(reservations=reservations,idCapacity=get(manager+0x4c,"I")[0],
                        allocation=blocks[p])
                if listeners:
                    rows[-1].update(notices=notices,delay=get(manager+34,"H")[0],
                        counts=[get(a,"H")[0] for a in (first+0x298,second+0x298,world+0x260)])
            if growth:
                assert not live
                native.call(0xb7ded0,manager+0x28)
                assert not blocks and get(manager+0x40,"QII") == (0,0,0x80000000)
            yield dict(materials=materials, rows=rows, **(dict(listeners=arrays) if listeners else {}))
