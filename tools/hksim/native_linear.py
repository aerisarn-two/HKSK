"""1.7.104 cached hkpIterativeLinearCastAgent with native closest-point queries."""
import math
import random
import struct
from contextlib import ExitStack
from unicorn import UC_HOOK_CODE, UC_PROT_WRITE
from unicorn import x86_const as x


def dispatcher(native, stack):
    """104AB4E and 104D647: standard agents followed by the world extension.
    No optional application hooks. Supply storage for the alternate types."""
    from native_machine import STUB
    u, base, put = native.u, native.base, native.movement.put
    # C87403 frees the retired sphere-box agent through the TLS router.
    stack.callback(u.mem_write, 0x121090, bytes(u.mem_read(0x121090, 8)))
    put(0x121090, "Q", STUB+8)
    table = 0x1e60000
    u.mem_map(table, 0x4000)
    stack.callback(u.mem_unmap, table, 0x4000)
    assert u.mem_read(base+0x3262a50, 24) == bytes(24)
    # C336FD sets the collection-agent registration flag.
    page = base+0x3271000
    if any(lo <= page <= hi for lo,hi,_ in u.mem_regions()):
        stack.callback(u.mem_write, page, bytes(u.mem_read(page, 4096)))
    else:
        u.mem_map(page, 4096)
        stack.callback(u.mem_unmap, page, 4096)
    native.call(0xb34430, table, limit=500000)
    put(table+0x2958, "Qii", table+0x3000, 0, 64)
    native.call(0xc2e590, table, limit=6000000)
    native.call(0xc7b460, table, limit=6000000)
    assert struct.unpack("<I", u.mem_read(table+0x2a0, 4)) == (47,)
    assert struct.unpack("<I", u.mem_read(table+0x2960, 4)) == (18,)
    for first, second, slot, create in ((1,4,35,0xc87280), (1,5,31,0xc82560),
                                        (5,5,36,0xc84a40), (5,4,27,0xc79a50), (5,3,38,0xc859a0)):
        assert u.mem_read(table+0x2b0+32*first+second, 1)[0] == slot
        assert struct.unpack("<Q", u.mem_read(table+0xab0+40*slot, 8)) == (base+create,)
    return table


def corner_world(native, scene, stack, seed, origin, surfaces, table, *, grazing=False, capsules=False,
                 triangles=False):
    """Attach a sphere or capsule proxy and two to four oriented targets.
    Let B66850 select and create each persistent agent."""
    from native_stride import attach_cache
    spec, a, world, inputs, _ = attach_cache(native, scene, stack, seed)
    base, put = native.base, native.movement.put
    read, phantom = scene.read, scene.phantom
    spec.update(epsilon=(.001, .01, .05)[seed%3], iterations=(1, 4, 8)[seed//3%3])
    if grazing:
        spec.update(epsilon=0, iterations=8)
    put(inputs+0x90, "Q", inputs+0x100)
    put(inputs+0x100, "fi", spec["epsilon"], spec["iterations"])
    put(inputs, "Q", table)
    put(world+0xd8, "Q", table)
    if triangles:
        spec["weld"] = bool(seed//8 % 2)
        put(inputs+8,"I",spec["weld"])
    if triangles or capsules and seed//8 % 2:
        # Alternate whole sets of eight corner layouts.
        axis = ((0,.375,0), (.25,0,0), (.125,-.125,.25))[seed//16%3]
        spec["capsule"] = (*axis, *(-v for v in axis), .25)
    for j in range(-1, len(surfaces)):
        if j == -1:
            obj, shape, frame = phantom, scene.arena+0x2a00, phantom+0xf0
            geometry = spec.get("capsule", (.25,))
        else:
            obj, shape = scene.body+0x400*j, scene.arena+0x4800+j*0x100
            frame = obj+0x170
            normal, distance, _, layer, _ = surfaces[j]
            nx, ny, nz = normal
            if ny == 0:
                x_axis, y_axis = (nz, 0, -nx), (0, 1, 0)
            else:
                x_axis, y_axis = (1, 0, 0), (0, nz, -ny)
            half = (1, 1, .475) if seed%3 == 0 else (.21, .3, .475)
            if grazing:
                half = (1, 1, .625 if ny else .475)
            geometry = (*half, .025)
            reach = half[2]+.275
            if triangles:
                w = (.25,.375,.5,1)[(seed//3+j)%4]
                verts = [(-w,-w,0),(w,-w,0),(0,w,0)]
                if (seed+j)%7 == 0:
                    verts.reverse()
                info,mode = weld_settings(seed+17*j)
                geometry = (*verts[0],*verts[1],*verts[2],.025,info,mode)
                reach = .275 + abs(sum(q*n for q,n in zip(spec["capsule"],normal)))
            elif capsules:
                radius = (.125,.25,.5)[(seed+j)%3]
                axis = ((.75,0,0), (0,.375,0), (.125,.125,0))[(seed//3+j)%3]
                geometry = (*axis, *(-v for v in axis), radius)
                reach = radius+.25
                if "capsule" in spec:
                    reach += abs(sum(q*n for q,n in zip(spec["capsule"],normal)))
            center = tuple(p-n*(distance+reach) for p, n in zip(origin, normal))
            put(frame, "16f", *x_axis, 0, *y_axis, 0, *normal, 0, *center, 0)
            put(obj+0x49, "b", -36)
            spec["shapes"].append((layer, read(frame, "3f4x3f4x3f4x3f"), geometry))
        if len(geometry) == 1:
            native.call(0xb3a8f0, shape, xmm1=.25)
        elif len(geometry) == 7:
            put(a+0x400, "8f", *geometry[:3], 0, *geometry[3:6], 0)
            native.call(0xb3b6e0, shape, a+0x400, a+0x410, xmm3=geometry[6])
        elif len(geometry) == 12:
            put(shape, "Q16xI4xf4xHBB", base+0x19ea130, 3, *geometry[9:], 0)
            for k in range(3):
                put(shape+48+16*k, "4f", *geometry[k*3:k*3+3], 0)
            put(shape+96, "4f", 0,0,0,0)
        else:
            put(a+0x400, "4f", *geometry[:3], 0)
            native.call(0xb36fe0, shape, a+0x400, xmm2=.025)
        put(obj+32, "QI4xQ", shape, 0xffffffff, frame)
        kind = read(shape+0x18, "I")[0]
        assert kind == {1:1, 4:4, 7:5, 12:3}[len(geometry)]
        native.call({1:0xb3a9c0, 3:0xb444d0, 4:0xb37190, 5:0xb3b840}[kind], shape, frame, 0, a+0x200,
                    xmm2=spec["tolerance"]*.5)
        put(a+0x3000, "Qii", a+0x3010, 0, 64)
        native.call(0xc08250, a, obj+0x44, a+0x200, a+0x3000)
    native.call(0xb57710, world, phantom, 1, limit=200000)
    return spec


def capsule_box_seeds(native, contacts=False, *, ties=False):
    """Actual B66850 pair creation, including the first GSK support pair."""
    from native_machine import STUB
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1e50000
    phantom, body, capsule, box, fa, fb, inputs, world, cache = (
        arena+j*512 for j in range(9))
    rng = random.Random(0xc95760)
    if ties and not contacts:
        raise ValueError("Tetrahedron comparison requires contacts")

    def read(at, fmt):
        return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))

    def observe(u, at, size, _):
        if at == base+0xc95760:
            relative.append(read(u.reg_read(x.UC_X86_REG_R9), "3f4x3f4x3f4x3f"))
        else:
            directions.append(read(u.reg_read(x.UC_X86_REG_RDX), "3f"))

    def features(p):
        na, nb = read(p, "ii")
        return [[read(p+offset+16*j+12, "H")[0] for j in range(count)]
                for offset,count in ((0x20,na), (0xe0,nb))]

    def contact(u, at, size, _):
        sp = u.reg_read(x.UC_X86_REG_RSP)
        if at == base+0xc95b84:
            sample["passes"].append([features(u.reg_read(x.UC_X86_REG_RBX))])
        elif at == base+0xc96278:
            p = u.reg_read(x.UC_X86_REG_RBX)
            if u.reg_read(x.UC_X86_REG_EDX) == 0:
                sample["passes"][-1].extend([features(p), read(p+0x120, "3f"), read(p+0x174, "i")[0]])
        elif at == base+0xc98fd0:
            sample["nearTie"] = True
        elif at == base+0xc95cdc:
            tie = sample.pop("nearTie", False)
            drop = u.reg_read(x.UC_X86_REG_EAX)
            sample.setdefault("tetra", []).append((len(sample["passes"])-1, tie, -1 if drop == 0xffffffff else drop))
        elif at == base+0xc97d30:
            sample["penetration"] = True
            sample["supports"] = []
            sample["hulls"] = []
            sample["walk"] = []
        elif at == base+0xcc4c40:
            a, b, delta, count = read(sp+40, "QQQI")
            sample["seed"] = [(read(a+16*j+12, "H")[0], read(b+16*j+12, "H")[0],
                               read(delta+16*j, "3f")) for j in range(count)]
        elif at == base+0xcc6280:
            direction = read(u.reg_read(x.UC_X86_REG_RDX), "3f")
            offset = read(u.reg_read(x.UC_X86_REG_RCX)+0x30, "3f")
            sample["supports"].append([direction, offset])
        elif at == base+0xcc635e:
            p = u.reg_read(x.UC_X86_REG_RBP)
            sample["supports"][-1].extend([read(p+28, "H")[0], read(p+44, "H")[0], read(p, "3f")])
        elif at == base+0xcc8d50:
            p = u.reg_read(x.UC_X86_REG_RCX)+32
            sample["hulls"].append([(read(p+j*64+28, "H")[0], read(p+j*64+44, "H")[0],
                                     read(p+j*64, "3f")) for j in range(4)])
        elif at == base+0xcc5fc0:
            face = u.reg_read(x.UC_X86_REG_RBX)
            sample["walk"].append([read(p, "3f") for p in read(face+16, "Q24xQ24xQ")])
        elif at == base+0xcc6055:
            face = u.reg_read(x.UC_X86_REG_RBX)
            sample["face"] = [(read(p+28, "H")[0], read(p+44, "H")[0], read(p, "3f"))
                              for p in read(face+16, "Q24xQ24xQ")]
            sample["normal"] = read(face, "3f")
        elif at == base+0xc97f30:
            sample["status"] = u.reg_read(x.UC_X86_REG_EAX)
        elif at == base+0xc9671b:
            sample["axis"] = read(u.reg_read(x.UC_X86_REG_RBX)+0x120, "3f")
        elif at == base+0xc9787f:
            assert u.reg_read(x.UC_X86_REG_EAX) == 0
            na, nb = read(sp+64, "ii")
            assert (na,nb) in ((1,1), (2,1), (1,2), (1,3), (2,2))
            sample["features"] = features(sp+0x40)
            sample["changed"] = bool(read(sp+0x54, "i")[0])
            sample["plane"] = read(sp+0x30, "4f")
            if na == nb == 2:
                sample["edge"] = read(sp+0x170, "3f")
        else:
            assert u.reg_read(x.UC_X86_REG_RCX) == arena+0x1400
            sample["hit"] = read(u.reg_read(x.UC_X86_REG_RDX), "3f4x4f")

    with ExitStack() as stack:
        table = dispatcher(native, stack)
        u.mem_map(arena, 8192)
        stack.callback(u.mem_unmap, arena, 8192)
        stack.callback(u.mem_write, STUB+32, bytes(u.mem_read(STUB+32, 8)))
        if contacts:
            # 15A7F70 checks the stack limit during penetration resolution.
            stack.callback(u.reg_write, x.UC_X86_REG_GS_BASE, u.reg_read(x.UC_X86_REG_GS_BASE))
            u.reg_write(x.UC_X86_REG_GS_BASE, arena+0x1800)
            put(arena+0x1810, "Q", 0x100000)
            for r in (0xc95b84, 0xc96278, 0xc97d30, 0xcc4c40, 0xcc6280, 0xcc635e, 0xcc6055,
                      0xcc8d50, 0xcc5fc0, 0xc97f30, 0xc9671b, 0xc9787f, 0xb3b650, 0xc98fd0, 0xc95cdc):
                stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, contact, begin=base+r, end=base+r))
        for r in (() if contacts else (0xc95760, 0xb3b730, 0xb37060)):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, observe, begin=base+r, end=base+r))
        put(world+0xc8, "Q8xQ", inputs, table)
        put(inputs, "Q", table)
        put(phantom, "Q8xQ", base+0x19f4688, world)
        put(phantom+32, "QI4xQ", capsule, 0xffffffff, fa)
        put(body+32, "QI4xQ", box, 0xffffffff, fb)
        put(phantom+0x88, "f", .125)
        put(body+0x88, "f", .25)
        bases = [(1,0,0,0, 0,1,0,0, 0,0,1,0), (0,1,0,0, -1,0,0,0, 0,0,1,0),
                 (.6,.8,0,0, -.64,.48,.6,0, .48,-.36,.8,0), (1,0,0,0, 0,.8,.6,0, 0,-.6,.8,0)]
        for i in range(576 if ties else 2048):
            put(STUB+32, "Q", native.machine_scratch)
            put(phantom+0x1a0, "QiiB", cache, 0, 4, 0)
            start = ((0,.5,.25), (0,0,.625), (.25,.25,.25), (.21,-.37,.65))[i//16%4]
            end = tuple(-v for v in start)
            half = ((.5,.5,.5), (.25,.75,.375), (.525,.35,.245))[i//64%3]
            origin = (0,0,0) if i < 256 else (2.125,-.625,1.25)
            target = ((0,0,0), (-.5,-.5,-.5), (0,1,0), (-.25,0,.25))[i//64] if i < 256 else \
                tuple(v+rng.uniform(-2,2) for v in origin)
            if ties:
                # Warm point/triangle cache (0,1,6). The new support is
                # corner 2. Rank the planes x+y=0 and z=1 almost equally.
                half = (1,1,1)
                target = (0,0,0)
                t = (.0625,.125,.25,.5)[i//3%4]
                dx = (.125,.375,.625,.875)[i//12%4]
                ratio = (.94,.96,.98,1,1.04,1.06)[i//48%6]
                origin = (dx,-dx-math.sqrt(2)*t*ratio,1+t)
                start = (0,0,0)
                end = (0,-.5,.5) if i < 288 else (.125,-.25,0)
            put(fa, "16f", *bases[0 if ties else i%4], *origin, 0)
            put(fb, "16f", *bases[0 if ties else i//4%4], *target, 0)
            put(cache+128, "12f", *start, 0, *end, 0, *half, 0)
            native.call(0xb3b6e0, capsule, cache+128, cache+144, xmm3=.25)
            native.call(0xb36fe0, box, cache+160, xmm2=.025)
            relative, directions = [], []
            native.call(0xb66850, phantom, body+32)
            agent, candidate = read(cache, "QQ")
            assert candidate == body+32 and read(agent, "Q") == (base+0x1a1ee58,)
            assert read(agent+0x24, "4f")[:2] == (-1, .125)
            row = dict(a=read(fa, "3f4x3f4x3f4x3f"), b=read(fb, "3f4x3f4x3f4x3f"),
                       start=start, end=end, half=half)
            if contacts:
                if ties:
                    cycle = (0,1,6)
                    row["warm"] = (0, *cycle[i%3:], *cycle[:i%3], 1, 3)
                    put(agent+0x18, "4H2B", *row["warm"])
                row["samples"] = []
                for j, offset in enumerate(((0,0,0), (.025,-.075,.125), (-.25,.25,-.375), (0,0,0))):
                    if ties and j > 0:
                        break
                    put(fa+48, "3f", *(a+b for a,b in zip(origin,offset)))
                    put(inputs+16, "f", (2, .075, 0, .5)[j])
                    put(arena+0x1400, "Qf", base+0x19568f0, 1e30)
                    put(native.stack+40, "Q", arena+0x1400)
                    sample = dict(position=read(fa+48, "3f"), tolerance=read(inputs+16, "f")[0], passes=[])
                    native.call(0xcc29a0, agent, phantom+32, body+32, inputs, limit=500000)
                    sample["cache"] = read(agent+0x18, "4H4B")
                    row["samples"].append(sample)
            else:
                assert len(relative) == 1 and len(directions) == 2
                row.update(relative=relative[0], directions=directions, seed=read(agent+0x18, "4H4B"))
            yield row


def welding_table(native, stack, info):
    """Run the default world configuration and C05380 with the two
    fields copied by 2D0920 and consumed at B53683."""
    u, base = native.u, native.base
    addr = base+0x3262a70
    page = addr & ~4095
    flags = next(flags for lo,hi,flags in u.mem_regions() if lo <= addr <= hi)
    u.mem_protect(page,4096,flags | UC_PROT_WRITE)
    stack.callback(u.mem_protect,page,4096,flags)
    stack.callback(u.mem_write, addr, bytes(u.mem_read(addr, 32*24)))
    assert not any(u.mem_read(addr+31*24, 24))
    native.call(0xb4dfa0,info)
    angles = struct.unpack("<2f", u.mem_read(info+0xa0,8))
    assert angles == struct.unpack("<2f",struct.pack("<2I",0x3f0624dd,0x3f32b021))
    native.call(0xc05380,xmm0=angles[0],xmm1=angles[1])
    return struct.unpack("<186f",u.mem_read(addr,31*24))


def weld_settings(i):
    # Three five-bit edge indices. Alternate uniform and independent codes.
    code = (i//3)%32
    mode = (0,4,5)[i%3]
    return (code*1057 if i//96%2 == 0 else (i*977)&0x7fff), mode


def capsule_triangles(native, *, weld=False):
    """C84F40 / C85210. Observe the four-plane coordinates,
    rejection paths and both distance slots before choosing a point."""
    from native_machine import STUB
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1e50000
    a,b,capsule,triangle,fa,fb,inputs,out = (arena+j*256 for j in range(8))
    rng = random.Random(0xc94b90)
    def read(at,fmt):
        return struct.unpack("<"+fmt,u.mem_read(at,struct.calcsize("<"+fmt)))
    def observe(u,at,size,_):
        sp = u.reg_read(x.UC_X86_REG_RSP)
        if at == base+0xc94de3:
            sample["planes"] = read(sp+48,"8f")
        elif at in (base+0xc94e81,base+0xc94ef7,base+0xc951c2,base+0xc953c1):
            sample["route"] = at-base
        elif at in (base+0xc85161,base+0xc85452):
            sample["weld"] = [u.reg_read(x.UC_X86_REG_EAX),read(sp+0x50,"4f")]
        elif at == base+0xc95377:
            ptr = u.reg_read(x.UC_X86_REG_RBP)
            slots = read(ptr+0x118,"Q")[0]
            keys = u.reg_read(x.UC_X86_REG_RBX)
            sample["features"] = [read(keys+8*i+2, "H"*read(keys+8*i,"B")[0]) for i in range(2)]
            sample["points"] = [read(slots+32*i,"3f4x4f") if read(slots+32*i+28,"f")[0]<1e18 else None
                                for i in range(2)]
        else:
            assert u.reg_read(x.UC_X86_REG_RCX) == out
            point = u.reg_read(x.UC_X86_REG_RDX)
            sample["hit"] = read(point,"3f4x4f")
            assert read(point+32,"4f") == sample["hit"][3:]
    with ExitStack() as stack:
        table = dispatcher(native,stack)
        assert read(table+0xac0+40*38,"QQ") == (base+0xc85210,base+0xcc2120)
        u.mem_map(arena,4096)
        stack.callback(u.mem_unmap,arena,4096)
        stack.callback(u.mem_write, STUB+32,bytes(u.mem_read(STUB+32,8)))
        if weld:
            values = welding_table(native,stack,arena+0xd00)
        for r in (0xc94de3,0xc94e81,0xc94ef7,0xc951c2,0xc953c1,0xc95377,0xb3b650,0xc85161,0xc85452):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,observe,begin=base+r,end=base+r))
        put(a,"QI4xQ",capsule,0xffffffff,fa)
        put(b,"QI4xQ",triangle,0xffffffff,fb)
        put(triangle,"Q16xI",base+0x19ea130,3)
        put(inputs,"Q",table)
        bases = [(1,0,0,0, 0,1,0,0, 0,0,1,0), (0,1,0,0, -1,0,0,0, 0,0,1,0),
                 (.6,.8,0,0, -.64,.48,.6,0, .48,-.36,.8,0), (1,0,0,0, 0,.8,.6,0, 0,-.6,.8,0)]
        for i in range(4096):
            put(STUB+32,"Q",native.machine_scratch)
            def vector(r):
                return tuple(rng.uniform(-r,r) for _ in range(3))
            verts = [(-1,-1,0),(1,-1,0),(0,1,0)] if i<2048 else [vector(1) for _ in range(3)]
            for j,v in enumerate(verts):
                put(triangle+48+16*j,"4f",*v,0)
            put(triangle+32,"f",(0,.025,.125)[i//7%3])
            if i<1024:
                loc = ((0,0,0),(-1,-1,0),(0,-1,0),(0,1,0),(.5,0,0),(.5,.5,0),(0,0,.25),(0,0,-.25))[i%8]
                axis = ((0,0,.5),(.5,0,0),(0,.5,0),(.5,.5,.5),(.25,0,.25),(0,.5,.125),
                        (2,0,.5),(0,2,.75))[i//8%8]
            else:
                loc,axis = vector(1),vector(.875)
            put(arena+0x900,"8f",*axis,0,*(-v for v in axis),0)
            native.call(0xb3b6e0,capsule,arena+0x900,arena+0x910,xmm3=(.25,.125,.4)[i//17%3])
            put(fa,"16f",*bases[0 if i<512 else i//64%4],*loc,0)
            put(fb,"16f",*bases[0 if i<1024 else i%4],*((0,0,0) if i<1024 else vector(.5)),0)
            put(inputs+16,"f",(0,.075,.5,2)[i//19%4])
            if weld:
                info,mode = weld_settings(i)
                put(triangle+40,"HBB",info,mode,0)
                put(inputs+8,"II",1,i//96%2)
            native.call(0xc859a0,a,b,inputs,0)
            agent = u.reg_read(x.UC_X86_REG_RAX)
            assert read(agent,"Q") == (base+0x1a1a5f8,)
            routes = []
            for static in (False,True):
                sample = dict(route=0)
                put(out,"Qf",base+0x19568f0,1e30)
                if static:
                    native.call(0xc85210,a,b,inputs,out)
                else:
                    put(native.stack+40,"Q",out)
                    native.call(0xc84f40,agent,a,b,inputs)
                routes.append(sample)
            assert routes[0] == routes[1], (i,routes)
            if weld:
                sample.update(info=info,mode=mode,force=bool(i//96%2))
                if not i:
                    sample["table"] = values
            yield dict(a=read(fa,"3f4x3f4x3f4x3f"),b=read(fb,"3f4x3f4x3f4x3f"),vertices=read(triangle+48,"3f4x3f4x3f"),
                       capsule=read(capsule+48,"3f4x3f")+read(capsule+32,"f"),radius=read(triangle+32,"f")[0],
                       tolerance=read(inputs+16,"f")[0],cache=read(agent+32,"5f"),**sample)


def cast_boundaries(native):
    """Supply closest results at the two cast ABIs; keep both native collectors."""
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1e50000
    agent, a, b, sphere, box, fa, fb, inputs, config, sweep, start, point = (
        arena+j*256 for j in range(12))

    def read(at, fmt):
        return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))

    def watch(u, at, size, _):
        if at == base+0xb3b650:
            target = u.reg_read(x.UC_X86_REG_RCX)
            if target in (start, sweep):
                p = u.reg_read(x.UC_X86_REG_RDX)
                assert read(p+48, "QQ") == (a, b)
                emitted.append((int(target == sweep), read(p, "3f4x4f")))
            return
        if at in (base+0xcc238b, base+0xcc1f95):
            # With no iterations, +8 can select the untouched temporary normal.
            put(u.reg_read(x.UC_X86_REG_RBP)-(0x40 if static else 0x30), "3f", *scratch)
            return
        body = u.reg_read(x.UC_X86_REG_RCX if static else x.UC_X86_REG_RDX)
        query = u.reg_read(x.UC_X86_REG_R8 if static else x.UC_X86_REG_R9)
        collector = u.reg_read(x.UC_X86_REG_R9) if static else read(u.reg_read(x.UC_X86_REG_RSP)+40, "Q")[0]
        assert read(query+8, "II") == (weld, 1)
        j = len(samples)
        samples.append([read(read(body+16, "Q")[0]+48, "3f"), read(query+16, "f")[0], None])
        if j == missing:
            # Vary the unused normal; the initialized distance still rejects the miss.
            put(collector+0x50, "3f", *scratch)
            u.reg_write(x.UC_X86_REG_RIP, arena+0xf00)
            return
        distance = gap if j == 0 else (.125 if j == 1 and repeat else -.015625)
        geometric = (1,0,0) if not j else (.8,.6,0)
        reported = (0,0,1) if not j else (0,1,0)
        put(point, "12fQQ", j,2,3,0, *reported,distance, *geometric,distance, body,b)
        samples[-1][2] = read(point, "3f4x7f")
        u.reg_write(x.UC_X86_REG_RCX, collector)
        u.reg_write(x.UC_X86_REG_RDX, point)
        u.reg_write(x.UC_X86_REG_RIP, base+0xb3b650)

    with ExitStack() as stack:
        u.mem_map(arena, 4096)
        stack.callback(u.mem_unmap, arena, 4096)
        u.mem_write(arena+0xf00, b"\xc3")
        put(inputs, "Q", dispatcher(native, stack))
        put(agent, "Q", base+0x1a1a708)
        put(a, "Q8xQ", sphere, fa)
        put(b, "Q8xQ", box, fb)
        put(sphere+24, "I", 1)
        put(box+24, "I", 4)
        put(fa, "16f", 1,0,0,0, 0,1,0,0, 0,0,1,0, 1,2,3,0)
        put(inputs+0x60, "6fQ", -2,0,0,0, .01,2,config)
        for r in (0xc86a90, 0xc86da0, 0xb3b650, 0xcc238b, 0xcc1f95):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, watch, begin=base+r, end=base+r))
        for i in range(1536):
            static, weld, repeat = bool(i&1), bool(i&2), bool(i&4)
            budget = (0,1,2,3)[i//8%4]
            gap = (-.0625,.03125,.25,1.25)[i//32%4]
            missing = (-1,0,1,2)[i//128%4]
            scratch = ((0,0,-1),(-1,0,0),(1,0,0))[i//512]
            put(inputs+8, "I4xf", weld, .5)
            put(config, "fi", .0625, budget)
            for ptr in (start,sweep):
                put(ptr, "Qf", base+0x19568f0, 1)
                put(ptr+48, "Q", 0)
            samples, emitted = [], []
            if static:
                put(native.stack+40, "Q", start)
                native.call(0xcc2120, a, b, inputs, sweep)
            else:
                put(native.stack+40, "QQ", sweep, start)
                native.call(0xcc1d30, agent, a, b, inputs)
            yield dict(static=static, weld=weld, budget=budget, scratch=scratch,
                       samples=samples, emitted=emitted)


def static_casts(native):
    for pair in ("sphereBox", "capsules", "sphereCapsule", "capsuleBox"):
        yield from linear_casts(native, pair, static=True)
    yield from linear_casts(native, "capsuleBox", static=True, inside=True)


def linear_casts(native, pair="sphereBox", *, inside=False, static=False, weld=False):
    """Run the instance or dispatcher cast and capture each intermediate transform."""
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1e50000
    agent, a, b, sphere, box, fa, fb, inputs, config, sweep, start = (
        arena+j*256 for j in range(11))
    closest, table = {"sphereBox": (0xc86a90, 0x1a1a708), "capsules": (0xc84390, 0x1a1a570),
                      "sphereCapsule": (0xc81c70, 0x1a1a370), "capsuleBox": (0xcc29a0, 0x1a1ee58),
                      "capsuleTriangle": (0xc84f40, 0x1a1a5f8)}[pair]
    rng = random.Random(closest)
    if static:
        closest, slot = {"sphereBox": (0xc86da0, 35), "capsules": (0xc84590, 36),
                         "sphereCapsule": (0xc81ff0, 31), "capsuleBox": (0xcc2b00, 27),
                         "capsuleTriangle": (0xc85210, 38)}[pair]
    if inside and pair != "capsuleBox":
        raise ValueError("Core penetration requires a capsule and a box")

    def read(at, fmt):
        return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))

    def watch(u, at, size, _):
        if at == base+closest:
            body = u.reg_read(x.UC_X86_REG_RCX if static else x.UC_X86_REG_RDX)
            query = u.reg_read(x.UC_X86_REG_R8 if static else x.UC_X86_REG_R9)
            assert read(query+12, "I") == (1,)
            samples.append([read(read(body+16, "Q")[0]+48, "3f"), read(query+16, "f")[0], None])
        elif at == base+0xcc2a58:
            samples[-1].append(read(agent+0x18, "4H4B"))
        elif at == base+0xc97d30:
            assert inside
            geometry["penetration"] = True
        elif at == base+0xc9491f:
            p = u.reg_read(x.UC_X86_REG_RSP)+0x50
            samples[-1].append((u.reg_read(x.UC_X86_REG_EAX), read(p, "3f4x3f4xf")))
        elif at in (base+0xc81d6e, base+0xc820ef):
            p = u.reg_read(x.UC_X86_REG_RSP)+0x20
            samples[-1].append((u.reg_read(x.UC_X86_REG_EAX), read(p, "3f")))
        else:
            target = u.reg_read(x.UC_X86_REG_RCX)
            point = u.reg_read(x.UC_X86_REG_RDX)
            value = read(point, "3f4x4f")
            if target in (start, sweep):
                assert read(point+48, "QQ") == (a, b)
                emitted.append([int(target == sweep), value])
            else:
                assert samples[-1][2] is None
                samples[-1][2] = value
                if weld:
                    assert read(point+32, "4f") == value[3:]

    with ExitStack() as stack:
        u.mem_map(arena, 4096)
        stack.callback(u.mem_unmap, arena, 4096)
        if inside:
            stack.callback(u.reg_write, x.UC_X86_REG_GS_BASE, u.reg_read(x.UC_X86_REG_GS_BASE))
            u.reg_write(x.UC_X86_REG_GS_BASE, arena+0xe00)
            put(arena+0xe10, "Q", 0x100000)
        if static:
            dispatch = dispatcher(native, stack)
            put(inputs, "Q", dispatch)
            assert read(dispatch+0xac0+40*slot, "QQ") == (base+closest, base+0xcc2120)
        if weld:
            assert pair == "capsuleTriangle"
            welding_table(native,stack,arena+0xd00)
        for r in (closest, 0xb3b650, 0xc9491f, 0xc81d6e, 0xc820ef, 0xcc2a58, 0xc97d30):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, watch, begin=base+r, end=base+r))
        put(agent, "Q", base+table)
        put(a, "Q8xQ", sphere, fa)
        put(b, "Q8xQ", box, fb)
        put(box, "Q16xI", base+0x19e6e00, 4)
        put(inputs+0x78, "Q", config)
        identity = (1,0,0,0, 0,1,0,0, 0,0,1,0)
        tilt = (1,0,0,0, 0,.8,.6,0, 0,-.6,.8,0)
        for i in range(4096):
            basis = (identity, (0,1,0,0, -1,0,0,0, 0,0,1,0),
                     (.6,.8,0,0, -.64,.48,.6,0, .48,-.36,.8,0))[i%3]
            origin = (0,0,0) if i%3 == 0 else (3.25, -5, .375)
            half = (.5, .5, .5) if i%4 == 0 else (.625, .75, .375)
            radius = (.25, .0625, .4)[i//7%3]
            convex = (0, .025, .125)[i//13%3]
            tolerance = (0, .075, .125, .5)[i//11%4]
            extra = (0, .01, .125)[i//17%3]
            early = (1, .5, .875, 1, 0)[i//19%5]
            epsilon = (.001, .01, .125, 0)[i//23%4]
            iterations = (1, 2, 4, 8)[i//29%4]
            collect = i%5 != 3
            mode = i%16
            if mode < 4:
                local = [(0,0,0), half, (-half[0],0,0), (0,half[1],half[2])][mode]
                end = tuple(-v for v in local)
            elif mode < 8:
                gap = (0, tolerance, epsilon, .25)[mode-4]
                local = (half[0]+radius+convex+gap, 0, 0)
                end = (local[0]-(extra, gap, gap*2, 1)[i//16%4], 0, 0)
            else:
                local = tuple(rng.uniform(-1.75, 1.75) for _ in range(3))
                extent = (.35, .875, 1.5, 2)[mode%4]
                end = tuple(rng.uniform(-extent, extent) for _ in range(3))

            def world(v):
                return tuple(origin[j]+sum(basis[4*k+j]*v[k] for k in range(3)) for j in range(3))

            geometry = dict(half=half, radius=radius, convex=convex)
            moving = identity
            if pair == "capsuleBox":
                # Either force the midpoint into the core or keep the
                # shaft outside while still allowing surface overlaps.
                moving = (identity, tilt, basis)[i//3%3]
                axis = ((0,.5,0), (.375,0,.25), (0,0,.625), (.21,-.37,.65))[i//9%4]
                put(arena+0xc00, "8f", *axis, 0, *(-v for v in axis), 0)
                put(arena+0xc20, "4f", *half, 0)
                native.call(0xb3b6e0, sphere, arena+0xc00, arena+0xc10, xmm3=radius)
                native.call(0xb36fe0, box, arena+0xc20, xmm2=convex)
                geometry["a"] = read(sphere+48, "3f4x4f")
                geometry["moving"] = tuple(v for j,v in enumerate(moving) if j%4 != 3)
                along = sum(axis[k]*moving[4*k+j]*basis[j] for k in range(3) for j in range(3))
                gap = (.025, radius+convex, radius+convex+tolerance, .5, 1, 1.5)[i//36%6]
                sign = 1 if i%2 else -1
                local = tuple(rng.uniform(-h*.975,h*.975) for h in half) if inside else (
                    sign*(half[0]+abs(along)+gap), *local[1:])
                if mode < 4:
                    end = (-local[0], *local[1:])
                elif mode < 8:
                    end = (local[0]-sign*(extra, gap, gap*2, 1)[mode-4], 0, 0)
            elif pair == "capsuleTriangle":
                moving = (identity, tilt, basis)[i//3%3]
                axis = ((0,.5,0), (.375,0,.25), (0,0,.625), (.21,-.37,.65))[i//9%4]
                put(arena+0xc00, "8f", *axis, 0, *(-v for v in axis), 0)
                native.call(0xb3b6e0, sphere, arena+0xc00, arena+0xc10, xmm3=radius)
                put(box, "Q16xI4xf6xB", base+0x19ea130, 3, convex, 6)
                vertices = [(0,-1,-1),(0,1,-1),(0,0,1)] if i<2048 else [
                    tuple(rng.uniform(-1,1) for _ in range(3)) for _ in range(3)]
                for j,v in enumerate(vertices):
                    put(box+48+16*j,"4f",*v,0)
                if not static:
                    native.call(0xc93f60, box+48, agent+32)
                if 4 <= mode < 8:
                    local = (radius+convex+gap, 0, 0)
                    end = (-1, 0, 0)
                geometry = dict(a=read(sphere+48,"3f4x4f"), vertices=read(box+48,"3f4x3f4x3f"),
                                convex=convex, moving=tuple(v for j,v in enumerate(moving) if j%4 != 3))
                if weld:
                    info,mode = weld_settings(i)
                    put(box+40, "HBB", info, mode, 0)
                    geometry.update(info=info,mode=mode)
            elif pair != "sphereBox":
                # Coincident, parallel, antiparallel, near-parallel and
                # crossed shafts, then oblique frames and endpoint contacts.
                axis = ((0,.5,0), (0,-.5,0), (.5,0,0), (.0001,.5,0),
                        (.001,.5,0), (0,0,.5), (.31,-.42,.51), (.5,.5,.5))[i//16%8]
                other = (0,.5,0) if i//128%2 == 0 else axis
                moving = basis if i%16 < 8 else (identity if i%2 else basis)
                if mode <= 2:
                    local = ((0,0,0), (0,.25,0), (0,1,0))[mode]
                    end = (.125, 0, -.5)
                radius_b = (.125, .25, .375)[i//13%3]
                if 4 <= mode < 8:
                    local = (radius+radius_b+gap, 0, 0)
                    end = (local[0]-(extra, gap, gap*2, 1)[i//16%4], 0, 0)
                geometry = {}
                for key, shape, direction, r in (("a", sphere, axis, radius), ("b", box, other, radius_b)):
                    if key == "a" and pair == "sphereCapsule":
                        native.call(0xb3a8f0, shape, xmm1=r)
                        geometry["radius"] = r
                        continue
                    put(arena+0xc00, "8f", *direction, 0, *(-v for v in direction), 0)
                    native.call(0xb3b6e0, shape, arena+0xc00, arena+0xc10, xmm3=r)
                    geometry[key] = read(shape+48, "3f4x4f")
                geometry["moving"] = tuple(v for j,v in enumerate(moving) if j%4 != 3)
            else:
                native.call(0xb3a8f0, sphere, xmm1=radius)
                put(box+32, "f12x3f", convex, *half)
            put(fa, "16f", *moving, *world(local), 0)
            put(fb, "16f", *basis, *origin, 0)
            if pair == "capsuleBox" and not static:
                native.call(0xcc2ef0, agent, a, b)
                assert read(agent, "Q") == (base+table,)
            put(inputs+8, "I4xf", 1 if weld else i//5%2, tolerance)
            put(inputs+0x60, "3f", *(y-x for x, y in zip(world(local), world(end))))
            path = read(inputs+0x60, "3f")
            put(inputs+0x70, "ff", extra, math.sqrt(sum(v*v for v in path)))
            put(config, "fi", epsilon, iterations)
            for ptr, limit in ((start, 1e30), (sweep, early)):
                put(ptr, "Qf", base+0x19568f0, limit)
                put(ptr+48, "Q", 0)
            samples, emitted = [], []
            if static:
                geometry["static"] = True
                put(native.stack+40, "Q", start if collect else 0)
                native.call(0xcc2120, a, b, inputs, sweep, limit=500000 if inside else 50000)
            else:
                put(native.stack+40, "QQ", sweep, start if collect else 0)
                native.call(0xcc1d30, agent, a, b, inputs, limit=500000 if inside else 50000)
            if inside:
                assert geometry["penetration"] and len(samples) == 1
            yield dict(frame=read(fb, "3f4x3f4x3f4x3f"), **geometry,
                       tolerance=tolerance, path=path, extra=extra, length=read(inputs+0x74, "f")[0],
                       collect=collect, epsilon=epsilon, iterations=iterations, early=early,
                       samples=samples, emitted=emitted)
