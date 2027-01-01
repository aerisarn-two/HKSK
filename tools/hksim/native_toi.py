"""Serial continuous simulation queue, AE 1.7.104. Supply narrowphase
output and intercept only the two accepted-event response routines."""
from contextlib import ExitStack
import math
import random
import struct

from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x


def queues(native, cases=192):
    u,base,put = native.u,native.base,native.movement.put
    def get(p,fmt="Q"):
        return struct.unpack("<"+fmt,u.mem_read(p,struct.calcsize("<"+fmt)))
    def scalar(reg):
        return struct.unpack("<f",struct.pack("<I",u.reg_read(reg)&0xffffffff))[0]
    arena = 0x2180000
    world,sim,table,output = arena,arena+0x1000,arena+0x2000,arena+0x6000
    track,records,manager = arena+0xa000,arena+0xb000,arena+0xc000
    maintenance,step,stub = sim+0x200,sim+0x300,sim+0x400
    bodies = [arena+0xd000+0x400*j for j in range(8)]
    rng = random.Random(0x10d6020)

    def pending():
        return [get(records+144*j,"f36xI") for j in range(get(sim+72,"I")[0])]

    def watch(u,at,size,_):
        reg = u.reg_read
        assert get(world+0xf8,"I")[0] == 1
        if at == stub:
            arg = reg(x.UC_X86_REG_RDX)
            source = get(arg,"I")[0]
            observer = (reg(x.UC_X86_REG_RCX)-stub-64)//8
            a,b,mgr = get(arg+8,"3Q")
            point,prop = get(arg+40,"QQ")
            speed,rotate,keys = get(arg+64,"3Q")
            j = get(prop,"I")[0]
            p = prop-40
            assert source in (0,1,2) and get(arg+32,"I")[0] == 0
            assert get(arg+56,"3B") == (0,0,0) and get(arg+88,"QQ") == (0,0)
            assert (point,speed,keys) == (p+112,p+4,p+72)
            assert (a,b,mgr) == get(p+16,"3Q")
            flags = get(prop+19,"B")[0]
            assert flags&1
            calls.append([j,(p-records)//144,source,observer,flags,get(speed,"f")[0],
                          get(rotate,"f")[0],get(point+28,"f")[0]])
            if observer == 0:
                put(speed,"f",get(speed,"f")[0]+.0625)
                put(rotate,"f",get(rotate,"f")[0]-.03125)
            elif observer == 1:
                put(point+28,"f",get(point+28,"f")[0]+.125)
            elif observer == 2 and source == 0 and j%5 == 0:
                put(prop+19,"B",flags^8)
            return
        p = reg(x.UC_X86_REG_R8)
        j = get(p+40,"I")[0]
        assert reg(x.UC_X86_REG_RCX) == sim and reg(x.UC_X86_REG_RDX) == world
        assert get(p,"f")[0] == get(sim+36,"f")[0]
        assert get(world+0x2b0,"4f") == get(world+0x860,"4f")
        assert bytes(u.mem_read(p+72,28)) == bytes(range(j,j+28))
        assert get(p+112,"7f") == tuple(float(j+k) for k in range(7))
        accepted.append([j,int(at == base+0x10d6d90),get(p+59,"B")[0],get(p+4,"f")[0],
                         get(p+140,"f")[0],scalar(x.UC_X86_REG_XMM3),
                         get(reg(x.UC_X86_REG_RSP)+40,"f")[0],*get(world+0x2b0,"4f")])
        u.reg_write(x.UC_X86_REG_RIP,stub+1)

    with ExitStack() as stack:
        for addr,size in ((arena,0x10000),(base+0x3271000,4096)):
            u.mem_map(addr,size)
            stack.callback(u.mem_unmap,addr,size)
        put(world+16,"Q",sim)
        put(world+0xc8,"Q8xQ",world+0x800,table)
        put(world+0x15c,"f",.375)
        put(sim,"Q16xQ",base+0x1a96198,world)
        put(maintenance+16,"ff",33,63)
        u.mem_write(stub,b"\xc3\xc3")
        put(stub+16,"Q",stub)
        for i in range(4):
            put(stub+64+8*i,"Q",stub+16)
        put(world+0x258,"Q",stub+96)
        for i,b in enumerate(bodies):
            put(b+16,"Q",world)
            put(b+64,"b",-32)
            put(b+0x290,"Q",stub+160+i*16)
            put(stub+160+i*16,"QQ",stub+80,stub+88)
        for at in (stub,base+0x10d6d90,base+0x10d70c0):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))
        for seed in range(cases):
            shift = seed%2 == 0
            start = 63. if shift else 33.
            put(sim+36,"5fI",start,start,.125,-1,0,0)
            put(sim+64,"QII",records,0,0x80000018)
            put(sim+104,"I",0)
            put(world+0x260,"I",4)
            put(stub+96,"4Q",stub+64,0,stub+72,stub+64)
            ids = [rng.choice([0,2,2,3,0x80000000,0xffffffff]) for _ in bodies]
            for b,uid in zip(bodies,ids):
                put(b+0x13c,"I",uid)
                put(b+0x298,"H",2)
            inputs = []
            for j in range(1+seed%24):
                a,b = rng.sample(range(8),2)
                t = start+rng.randrange(9)/64
                simple = rng.randrange(2)
                flags = rng.choice([0,2,8,16])
                head = rng.choice([0,0,26,30])
                mgr = manager+j*0xa0
                put(mgr,"Q",base+0x19f6168)
                put(mgr+0x98,"Q",mgr+0x80 if head else 0)
                put(mgr+0x80,"H",head)
                quality = 1+j%6
                put(table+0x2764+64*quality,"B",simple)
                put(track+8,"QB7xQQ",mgr,quality,bodies[a]+32,bodies[b]+32)
                put(output+0x3010,"10f",*range(j,j+7),-.25*j,t,-j-.5)
                put(output+0x3050,"I15xB",j,flags)
                u.mem_write(output+0x3070,bytes(range(j,j+28)))
                native.call(0x10d5be0,sim,output,track)
                p = records+144*j
                assert get(p,"ffB7xQQQ") == (t,-j-.5,simple,bodies[a],bodies[b],mgr)
                assert u.mem_read(p+40,60) == u.mem_read(output+0x3050,60)
                assert u.mem_read(p+112,32) == u.mem_read(output+0x3010,32)
                inputs.append([a,b,t,simple,flags,head])
            if shift:
                put(step,"4f",start,start+.125,.125,8)
                native.call(0xb80d60,maintenance,world,step)
                assert get(sim+48,"f")[0] == -1
            put(sim+40,"f",33.125)
            rows = []
            for end in (33.,33.03125,33.0625,33.09375,33.125):
                calls,accepted = [],[]
                put(sim+48,"f",end)
                native.call(0x10d59b0,sim,limit=250000)
                assert get(world+0xf8,"I")[0] == 0 and not u.reg_read(x.UC_X86_REG_EAX)
                rows.append(dict(end=end,calls=calls,accepted=accepted,pending=pending(),
                                 current=get(sim+36,"f")[0],count=get(sim+104,"I")[0]))
            yield dict(ids=ids,shift=shift,inputs=inputs,rows=rows)


def responses(native, cases=2048, separating=False):
    """Run the real manager slot 18. Retain the two mixed velocities
    evaluated against sweep motion before B6F414 selects bodies."""
    from native_rigid import motion_state
    from native_tracks import transform
    u,base,put = native.u,native.base,native.movement.put
    def get(p,fmt="Q"):
        return struct.unpack("<"+fmt,u.mem_read(p,struct.calcsize("<"+fmt)))
    world = 0x2180000
    mgr,event,out = world+0x800,world+0xa00,world+0xc00
    bodies = [world+0x1000,world+0x1400]
    rng = random.Random(0xb6f2f0)
    def vector(r):
        return [rng.uniform(-r,r) for _ in range(3)]
    def watch(u,at,size,_):
        reg = u.reg_read
        if at == base+0xc27bc0:
            row["impulse"] = get(reg(x.UC_X86_REG_RDX),"3f")
        elif at == base+0xc27e45:
            row["sliding"] = True
        elif at == base+0xc27d21:
            row["skipped"] = True
        elif at == base+0xb6c6b0:
            assert reg(x.UC_X86_REG_R8D) == 1
            assert get(reg(x.UC_X86_REG_RDX),"HH4x3Q") == (2,1,mgr+0x78,event+40,event+112)
            row["breach"] = True
        else:
            row["mixed"] = get(reg(x.UC_X86_REG_RBP)-9,"3f")
    with ExitStack() as stack:
        for addr,size in ((world,0x2000),(base+0x3271000,4096)):
            u.mem_map(addr,size)
            stack.callback(u.mem_unmap,addr,size)
        for r in (0xc27bc0,0xc27e45,0xc27d21,0xb6c6b0,0xb6f3db):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        put(mgr,"Q",base+0x19f6168)
        put(mgr+24,"Q8xQ",world,base+0x19f6090)
        put(mgr+0x60,"Q",mgr+0x78)
        put(mgr+0xa0,"QQ",*bodies)
        put(event+16,"3Q",*bodies,mgr)
        for i in range(cases):
            kinds = ((3,3),(3,4),(3,5),(4,3),(5,3),(3,3),(3,3),(3,3))[i%8]
            row = dict(kinds=kinds,bodies=[],inverse=[])
            for j,(b,kind) in enumerate(zip(bodies,kinds)):
                m = b+0x150
                put(b+16,"Q",world)
                put(m,"Q8xB",base+{3:0x19eb900,4:0x19eb528,5:0x19eb738}[kind],kind)
                q = transform(0,.1*(i%17+j),(i+j)%3)[4:8]
                start = vector(1)
                end = start if kind==5 else vector(1)
                inv = 0 if kind==5 else (8,16,32)[(i+j)%3]
                put(m+0x60,"20f",*start,.75,*end,inv,*q,*q,0,0,0,0)
                native.call(0xaa3f40,m+32,m+0x90)
                put(m+0x50,"4f",*end,0)
                put(m+0xb0,"4f",*vector(.375),.5)
                put(m+0xd0,"4f",*((.75+j,.5,1.25,1-.25*j) if kind==3 else (0,0,0,0)))
                put(m+0xe0,"3f4x3f",*(vector(10)+vector(3) if kind!=5 else [0]*6))
                row["bodies"].append(motion_state(get,m))
                row["inverse"].append(get(m+0xd0,"4f"))
            time = .75+(i%13)/128
            speed = -rng.uniform(.1,14)
            if separating:
                # C27D47 compares actual motion to the supplied speed
                # before testing the independent 0.1 correction.
                speed = (0,.05,.099999994,.1,.10000001,.25,1,-speed)[i//8%8]
                if i < 64:
                    # Axis-aligned exact equality exercises JBE at C27D4A.
                    for j,(b,kind) in enumerate(zip(bodies,kinds)):
                        vx = (speed if j==0 else -speed) if kind==3 and (not j or kinds[0]!=3) else 0
                        put(b+0x230,"8f",vx,0,0,0,0,0,0,0)
                        row["bodies"][j] = motion_state(get,b+0x150)
            rotation = (0,.125,.25,.5)[i//8%4]
            normal = ((0,0,1),(0,.6,.8),(.8,0,-.6),(-1,0,0))[i//7%4]
            if separating and i < 64:
                normal = (1,0,0)
            codes = [(0,25,44,52,68)[i//15%5],(0,20,38,64,100,128)[i//11%6],(0,1,39,58,77,120,255)[i//5%7]]
            put(event,"ff",time,speed)
            put(event+56,"4B",*codes,1)
            put(event+112,"3f4x4f",*vector(1),*normal,-.125)
            put(out,"QII",out+16,0,0x80000002)
            row.update(time=time,speed=get(event+4,"f")[0],rotation=rotation,codes=codes,
                       point=get(event+112,"3f4x4f"))
            native.call(0xb7dcf0,mgr,event,0,out,xmm2=rotation)
            if separating:
                assert ("skipped" in row) != ("impulse" in row)
            row["selected"] = [bodies.index(b) for b in get(out+16,"Q"*get(out+8,"I")[0])]
            row["final"] = [get(b+0x230,"3f4x3f") for b in bodies]
            yield row


def simple(native, cases=128, moved=False, nested=False, fixed_moves=False):
    """10D4310 with real simple responses, removal notices and both
    recollision passes. Supply C05D80 outputs, retaining native enqueue."""
    from native_linear import dispatcher
    from native_machine import STUB
    from native_rigid import motion_state
    from native_tracks import transform
    u,base,put = native.u,native.base,native.movement.put
    def get(p,fmt="Q"):
        return struct.unpack("<"+fmt,u.mem_read(p,struct.calcsize("<"+fmt)))
    w = 0x2180000
    sim,inputs,island,stub = w+0x800,w+0xa00,w+0xc00,w+0xe00
    output,records,entries,managers = w+0x1000,w+0x5000,w+0x7000,w+0x9000
    bodies = [w+0xc000+0x400*i for i in range(9)]
    observers,slots = w+0xf500,w+0xf600
    qualities = [3]*6+[6,0,0]
    def emit(p,j,time):
        put(p+0x3010,"10f",.25*j,-.5,.75,0,0,.6,.8,-.25,time,-2-j*.125)
        put(p+0x3050,"I12x4B",j,44,64,39 if j%4==0 else 0,8 if j%7==0 else 0)
    def watch(u,at,size,_):
        reg = u.reg_read
        a = reg(x.UC_X86_REG_RCX)
        b = reg(x.UC_X86_REG_RDX)
        depth = get(w+0xf8,"I")[0]
        if at == stub:
            assert depth == 1
            calls.append(["confirm",get(get(b+48)[0],"I")[0],get(b,"I")[0]])
        elif at == stub+1:
            assert depth == (1 if moved else 2) and get(b,"H")[0]==65535
            prop,left,right,source,mgr,owner = get(b+8,"6Q")
            j = get(prop,"I")[0]
            assert (left,right) == get(mgr+0xa0,"QQ") and owner==island
            calls.append(["remove",j,(left,right,0).index(source)])
        elif at == base+0xb6c6b0:
            assert depth == 2
            calls.append(["breach",get(get(b+16)[0],"I")[0]])
        elif at == base+0xb7f200:
            calls.append(["freeze",bodies.index(a)])
        elif at == base+0xc07070:
            calls.append(["invalidate",(a-entries)//160])
        elif moved and at in (base+0xaa2af0,base+0xaa2b50):
            u.reg_write(x.UC_X86_REG_RIP,STUB+8)
        elif moved and at==base+0xb6da60:
            i = bodies.index(get(b)[0])
            assert depth==1 and reg(x.UC_X86_REG_R8D)==1 and get(reg(x.UC_X86_REG_RSP)+40,"I")[0]==7
            calls.append(["reset",i])
            if nested:
                snapshots.append([get(w+0x110,"I")[0],get(w+0xf0,"I")[0],get(queue+8,"I")[0],
                                  *[get(p+10,"H")[0]-2 for p in bodies[:7]]])
        elif moved and at==base+0x10d5f40:
            assert get(b+0x50,"I12xI")==(1,0)
            calls.append(["cancel",bodies.index(b)])
        elif moved and at==stub+3:
            assert depth==1 and reg(x.UC_X86_REG_R9D)==1
            i = bodies.index(get(b)[0]-0x44)
            ptr = reg(x.UC_X86_REG_R8)
            assert u.mem_read(ptr,32)==u.mem_read(bodies[i]+0x50,32)
            calls.append(["refit",i])
            bounds.append(get(ptr,"3I4B3I3B"))
        elif moved and at==stub+4:
            assert depth==1 and b==0
            calls.append(["flush",0])
            if nested and len(bounds)<=len(children):
                # Supply a world +90 callback which requests another
                # placement while the parent's lock is still held.
                u.reg_write(x.UC_X86_REG_RCX,bodies[children[len(bounds)-1]])
                u.reg_write(x.UC_X86_REG_RIP,base+0xb4dcd0)
        elif fixed_moves and at==stub+5:
            assert depth==1 and b in bodies[7:]
            index = (a-observers)//8
            calls.append(["inactive",bodies.index(b),index])
            # Remove a not-yet-visited observer and append another. The
            # new slot is outside this visit's original reverse cursor.
            if index==3 and get(slots+8)[0]==observers+8:
                put(slots+8,"Q",0)
                put(slots+32,"Q",observers+32)
                put(w+0x210,"I",5)
            if index==4: put(slots,"Q",0)
        elif fixed_moves and at==base+0xb4dcd0:
            if not get(a+16)[0]: calls.append(["detached",bodies.index(a)])
        elif at == base+0xaa26b0:
            if a in bodies:
                calls.append(["retain",bodies.index(a)])
        elif at == base+0xaa2770:
            if a in bodies:
                calls.append(["release",bodies.index(a)])
        elif at == base+0xc05d80:
            j = (a-entries)//160
            p = reg(x.UC_X86_REG_R8)
            quality = get(a+16,"B")[0]
            assert get(p+8)[0] == island and b == inputs
            assert get(inputs+40,"I")[0] == int(quality!=1)
            assert get(inputs+112)[0] == table+0x2750+64*(quality if depth==2 else 1)
            assert depth in (1,2)
            calls.append(["early" if depth==2 else "late",j])
            if depth==2 and j%2==seed%2:
                emit(p,j+64,1.125)
            u.reg_write(x.UC_X86_REG_RIP,stub+2)
        else:
            assert at == base+0x10d70c0
            raise AssertionError("Unexpected full TOI")

    with ExitStack() as stack:
        u.mem_map(w,0x10000)
        stack.callback(u.mem_unmap,w,0x10000)
        stack.callback(u.reg_write,x.UC_X86_REG_GS_BASE,u.reg_read(x.UC_X86_REG_GS_BASE))
        u.reg_write(x.UC_X86_REG_GS_BASE,w+0xf000)
        stack.callback(u.mem_write,STUB+32,bytes(u.mem_read(STUB+32,8)))
        stack.callback(u.mem_write,base+0x325a808,bytes(u.mem_read(base+0x325a808,8)))
        put(base+0x325a808,"Q",w+0xf100)
        table = dispatcher(native,stack)
        put(table+0x3500,"8f4H4B",.02,.1,9.81,30,3,4,5,6,1,3,4,5,1,0,0,0)
        native.call(0xb35320,table,table+0x3500)
        assert [get(table+0x2760+64*i,"IB") for i in (1,2,3)] == [(0,0),(1,1),(1,0)]
        assert [get(table+0x1d00+144*i)[0] for i in (10,12)] == [0,0]
        u.mem_write(stub,b"\xc3"*3)
        put(stub+16,"Q",stub+32)
        put(stub+32,"Q",stub)
        put(stub+72,"Q",stub+1)
        put(stub+88,"Q",stub+16)
        put(w+0x258,"QI",stub+88,1)
        put(w+0x288,"Q",w+0xf200)
        put(w+16,"Q",sim)
        put(w+0xc8,"Q8xQ",inputs,table)
        put(w+0x15c,"f",.25)
        put(inputs,"Q",table)
        put(island+0x68,"I",7)
        put(sim,"Q16xQ",base+0x1a96198,w)
        if moved:
            # Operation 23: real reset, removal and discrete bounds update.
            # The sweep endpoint consumes the batch but emits no crossings.
            queue = w+0xe800
            put(w+0xf010,"Q",0x100000)
            put(w+0xe8,"Q",queue)
            put(w+0x88,"QQ",stub+128,stub+128)
            put(stub+128,"Q",stub+144)
            put(stub+144+0x60,"Q",stub+3)
            put(stub+144+0x28,"Q",stub+4)
            u.mem_write(stub+3,b"\xc3\xc3")
            put(inputs+16,"f",.0625)
            for j,f in enumerate((16,16.00003,67104768)):
                put(inputs+48+16*j,"4f",f,f,f,0)
            for at in (stub+3,stub+4,*(base+r for r in (0xaa2af0,0xaa2b50,0xb6da60,0x10d5f40))):
                stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))
            if fixed_moves:
                u.mem_write(stub+5,b"\xc3")
                put(observers+64+16,"Q",stub+5)
                for i in range(5): put(observers+8*i,"Q",observers+64)
                for at in (stub+5,base+0xb4dcd0):
                    stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))
        for at in (stub,stub+1,base+0xb6c6b0,base+0xb7f200,base+0xc07070,base+0xaa26b0,
                   base+0xaa2770,base+0xc05d80,base+0x10d70c0):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))
        for seed in range(cases):
            rng = random.Random(0x10d6d90+seed)
            calls = []
            continuous = not moved or seed%4<2
            if moved:
                put(sim,"Q",base+(0x1a96198 if continuous else 0x19f4930))
            put(STUB+32,"Q",native.machine_scratch)
            put(sim+36,"5fI",1,1.125,.125,1.09375,0,0)
            put(sim+64,"QII",records,0,0x80000030)
            put(sim+104,"I",0)
            capacity = (8,16,32)[seed%3]
            native.call(0xaa69f0,sim+80,w+0xf300,16*capacity)
            ids = rng.sample(range(1,1024),len(bodies))
            if seed%3==0:
                ids[2] = ids[1]
            initial = []
            def vector(r):
                return [rng.uniform(-r,r) for _ in range(3)]
            for i,b in enumerate(bodies):
                put(b+8,"HH4xQ",0x300,2,w)
                put(b+64,"b",-32)
                put(b+0x4a,"B",qualities[i])
                put(b+0xfc,"H",i)
                put(b+0x130,"Q4xI",island if i<7 else island+128,ids[i])
                put(b+0x290,"QH",stub+88,1)
                if moved:
                    put(island+0x32,"B",5)
                    put(b+0x20,"Q",b+0x300)
                    put(b+0x30,"Q",b+0x170)
                    put(b+0x210,"f",.75)
                    put(b+0x300,"Q16xI4xf12x3f",base+0x19e6e00,4,.05,1,1,1)
                m = b+0x150
                fixed = i>=7
                put(m,"Q8xB",base+(0x19eb738 if fixed else 0x19eb900),5 if fixed else 3)
                q = transform(0,.1*(seed%17+i),i%3)[4:8]
                start = vector(1)
                end = start if fixed else vector(1)
                put(m+0x60,"20f",*start,1,*end,0 if fixed else 8,*q,
                    *transform(0,.1*i,i%3)[4:8],*vector(.125),0)
                native.call(0xaa3f40,m+32,m+0x90)
                put(m+0x50,"4f",*end,0)
                put(m+0xb0,"4f",*vector(.375),.5)
                put(m+0xd0,"4f",*((0,0,0,0) if fixed else (.75,.5,1.25,1)))
                put(m+0xe0,"3f4x3f",*([0]*6 if fixed else vector(10)+vector(3)))
                initial.append(motion_state(get,m))
            pairs = [(i,k) for i in range(6) for k in range(i+1,9) if k>=7 or rng.randrange(3)]
            rng.shuffle(pairs)
            links = [[] for _ in bodies]
            offers = []
            for j,(i,k) in enumerate(pairs):
                a,b = bodies[i],bodies[k]
                quality = get(table+0x26e0+10*qualities[i]+qualities[k],"B")[0]
                entry,mgr = entries+160*j,managers+256*j
                put(mgr,"Q",base+0x19f6168)
                put(mgr+24,"Q8xQ",w,base+0x19f6090)
                put(mgr+0x60,"Q",mgr+0x78)
                put(mgr+0xa0,"QQ",a,b)
                put(entry,"BBxBHHQB7xQQ",*((2,12) if quality==1 else (4,10)),160,
                    len(links[i]),len(links[k]),mgr,quality,a+32,b+32)
                put(entry+40,"f4x4f",1.125,1,2,3,4)
                links[i].append((entry,b+32))
                links[k].append((entry,a+32))
                if quality==1 or not continuous: continue
                t = 1+rng.randrange(9)/64 if quality==2 else 1.109375
                emit(output,j,t)
                native.call(0x10d5be0,sim,output,entry)
                offers.append([j,t])
            for i,row in enumerate(links):
                addr = w+0xb200+256*i
                put(bodies[i]+0x90,"QII",addr,len(row),0x80000010)
                for j,pair in enumerate(row):
                    put(addr+16*j,"QQ",*pair)
            calls = []
            extra = {}
            if moved:
                order = [rng.randrange(7) for _ in range(1+seed%5)]
                locked = seed%2
                bounds = []
                if fixed_moves:
                    order = [7,8,7,8]
                    detached = 8 if seed%3==0 else -1
                    keys = [rng.getrandbits(32) for _ in bodies]
                    if seed%3==1: keys[1:4] = [keys[0]]*3
                    if seed%3==2: keys = [0]*len(keys)
                    for b,key in zip(bodies,keys): put(b+0x44,"I",key)
                    flags = (0,4,0,8)[seed//4%4]
                    put(island+128+0x32,"B",flags)
                    put(w+0x156,"B",seed//2%2)
                    put(w+0x208,"QII",slots,4,0x80000005)
                    put(slots,"4Q",observers,observers+8,0,observers+24)
                    extra.update(keys=keys,fixedFlags=flags,autoWake=bool(seed//2%2),detached=detached)
                    if not locked and detached>=0: put(bodies[detached]+16,"Q",0)
                if nested:
                    snapshots = []
                    children = [order[0]]+[rng.randrange(7) for _ in range(seed%4)]
                    blocked = bool(locked and seed%8>=4)
                    put(w+0x100,"B",blocked)
                    extra.update(children=children,blocked=blocked,snapshots=snapshots)
                put(queue,"QIIQ",queue+0x80,0,0x80000008,w)
                put(w+0xf8,"I",locked)
                for i in order:
                    native.call(0xb4dcd0,bodies[i],limit=500000)
                if locked:
                    if fixed_moves and detached>=0: put(bodies[detached]+16,"Q",0)
                    put(w+0xf8,"I",0)
                    native.call(0xb5c3e0,w,limit=1000000)
                if nested:
                    extra["residual"] = get(w+0xf0,"I")[0]
                    put(w+0x100,"B",0)
                    if extra["residual"]: native.call(0xb5c3e0,w)
                    assert not get(w+0x110,"I")[0]
                assert not get(queue+8,"I")[0] and not get(w+0xf0,"I")[0]
                if fixed_moves:
                    n = get(w+0x210,"I")[0]
                    extra["listeners"] = [(p-observers)//8 if p else -1 for p in get(slots,f"{n}Q")]
                    assert len(bounds)==len(order)-order.count(detached)
                    for i in (7,8):
                        assert [get(p+6,"H")[0] for p,_ in links[i]]==list(range(len(links[i])))
                else:
                    assert len(bounds)==len(order)+(len(children) if nested else 0)
                extra.update(order=order,locked=locked,bounds=bounds,continuous=continuous)
            else:
                native.call(0x10d4310,sim,limit=500000)
                assert not u.reg_read(x.UC_X86_REG_EAX)
            assert get(w+0xf8,"I")[0]==0
            assert all(get(b+10,"H")[0]==2 for b in bodies)
            assert not get(sim+88,"I")[0]&0x7fffffff
            cache = [get(entries+j*160+40,"f4x4f") for j in range(len(pairs))]
            yield dict(ids=ids,qualities=qualities,initial=initial,pairs=pairs,offers=offers,calls=calls,
                       capacity=capacity,retained=get(sim+92,"I")[0]+1,
                       final=[motion_state(get,b+0x150) for b in bodies],cache=cache,
                       pending=[get(records+144*j,"f36xI") for j in range(get(sim+72,"I")[0])],**extra)


def frames(native, cases=64, memory=False):
    """Run 104AF64 with a persistent TOI queue. Optionally run B6E1B0
    with supplied accounting and memory availability, no body solve."""
    from native_registration import listener, WorldClock
    u,base,put = native.u,native.base,native.movement.put
    def get(p,fmt="Q"):
        return struct.unpack("<"+fmt,u.mem_read(p,struct.calcsize("<"+fmt)))
    def scalar(reg):
        return struct.unpack("<f",struct.pack("<I",u.reg_read(reg)&0xffffffff))[0]
    with listener(native) as (registry,arena), ExitStack() as stack:
        world,w,tls = arena+0x10000,arena+0x20000,arena+0x30000
        stack.callback(u.reg_write,x.UC_X86_REG_GS_BASE,u.reg_read(x.UC_X86_REG_GS_BASE))
        u.reg_write(x.UC_X86_REG_GS_BASE,tls)
        put(tls+16,"Q",0x100000)
        put(tls+88,"Q",tls+256)
        put(tls+256,"Q",tls+512)
        put(tls+0x968,"I",23)
        native.call(0x104fa60,world,registry)
        clock = WorldClock(native,stack,world,w,get,integrate=memory,stop_before_late=True)
        sim,flag = clock.sim,base+0x3271428
        records,mgr,stub,a,b = [w+i for i in (0x3000,0x5000,0x5200,0x6000,0x6400)]
        if memory:
            clock.free_islands(stack,[],sweep=True)
            island,watchdog = w+0x800,w+0x900
            native.call(0xb7ba70,island,w)
            put(island+0x70,"Q",a)
            put(island+0x68,"I",1)
            put(w+0x700,"Q",island)
            put(watchdog,"Q",watchdog+16)
            put(watchdog+40,"QQQ",stub+7,stub+4,stub+5)
            put(w+0x2a38,"QQ",stub+6,stub+8)
            u.mem_write(stub+4,b"\xc3"*5)
            router = 0x121000
            stack.callback(u.mem_write,router+8,bytes(u.mem_read(router+8,40)))
            stack.callback(u.mem_write,router+0x1000,bytes(u.mem_read(router+0x1000,128)))
            put(router+8,"QQQQQ",router+0x5000,16384,router+0x1000,router+0x5000,0)
        native.call(0xb80a30,w+0x2000)
        put(w+0x2010,"ff",33,63)
        put(w+0x3d4,"I8xf",4,.25)
        put(mgr,"Q16xQ",base+0x19f6168,w)
        put(mgr+0xa0,"QQ",a,b)
        for body in (a,b):
            put(body+16,"Q",w)
            put(body+64,"b",-32)
            put(body+0x160,"B",3)
        u.mem_write(stub,b"\xc3"*4)
        put(stub+24,"Q",stub)
        for j in range(3): put(stub+64+8*j,"Q",stub+16)
        put(w+0x228,"Q",stub+128)
        # World post-simulation listeners use a separate array, with
        # a live count adjustment during the reverse traversal.
        put(stub+40,"Q",stub+2)
        for j in range(5): put(stub+192+8*j,"Q",stub+32)
        slots = stub+256
        put(w+0x208,"Q",slots)
        reports = w+0x7000
        put(w+0x288,"Q",reports)
        put(w+0x1d8,"QI",stub+320,1)
        put(stub+320,"Q",stub+328)
        put(stub+328,"Q",stub+336)
        put(stub+368,"Q",stub+3)
        def violation(index):
            n = get(reports,"I")[0]
            assert n<128
            put(reports+8+n*8,"Q",reports+0x800+8*index)
            put(reports,"I",n+1)
        def watch(u,at,size,_):
            nonlocal collision,solved,probes,reserves
            reg = u.reg_read
            arg = reg(x.UC_X86_REG_R8)
            status = get(sim+56,"I")[0]
            count = get(sim+72,"I")[0]
            if at==stub:
                events.append(["post",(reg(x.UC_X86_REG_RCX)-stub-64)//8,status,get(sim+32,"B")[0],
                               get(sim+40,"f")[0],*get(arg,"4f")])
            elif at==stub+2:
                i = (reg(x.UC_X86_REG_RCX)-stub-192)//8
                size = get(w+0x210,"I")[0]
                events.append(["marker",i,size,status,count,get(sim+104,"I")[0],*get(sim+36,"4f")])
                if frame==0 and i==3:
                    if seed%4==0:
                        u.mem_write(slots,bytes(u.mem_read(slots+8,32)))
                        put(w+0x210,"I",4)
                    elif seed%4==1:
                        put(slots+16,"Q",0)
                    elif seed%4==2:
                        put(slots+40,"Q",stub+224)
                        put(w+0x210,"I",6)
                    else:
                        put(w+0x210,"I",4)
            elif at==stub+3:
                events.append(["pivot",(reg(x.UC_X86_REG_RDX)-reports-0x800)//8,get(reports,"I")[0],
                               status,*get(sim+36,"2f")])
            elif at in (base+0x104b01b,base+0x104b157):
                events.append(["before",scalar(x.UC_X86_REG_XMM1),scalar(x.UC_X86_REG_XMM2),
                               *get(sim+36,"2f"),status,get(reports,"I")[0]])
            elif at==base+0xb6ce74 and not memory:
                events.append(["integrate",*get(reg(x.UC_X86_REG_RSP)+32,"4f")])
            elif at==base+0xb6e281:
                # Expose an active slot only for the budget scan and
                # watchdog. Use a single connected body, no splitting.
                put(w+0x48,"I",1)
                put(island+20,"III",16*(seed+frame+1),0,3*frame)
                put(island+40,"I",seed*4)
            elif at==base+0xb58090:
                events.append(["prepare",status,get(island+20,"I")[0]])
            elif at==stub+6:
                probes += 1
                ok = (probes+seed)%9 >= (5 if guarded else 2)
                events.append(["probe",reg(x.UC_X86_REG_EDX),status,get(sim+32,"B")[0],int(ok),
                               *get(w+0x2b0,"4f")])
                u.reg_write(x.UC_X86_REG_EAX,int(ok))
            elif at==stub+5:
                p = reg(x.UC_X86_REG_RDX)
                peak,total,largest = get(p,"IIQ")
                assert largest==island and peak==total
                events.append(["reduce",peak,arg])
                put(island+20,"I",get(island+20,"I")[0]//32*16)
            elif at==stub+4:
                events.append(["recover",status,count,get(reports,"I")[0]])
            elif at==stub+7:
                u.reg_write(x.UC_X86_REG_EAX,1024*(seed+frame+1))
            elif at==stub+8:
                reserves += 1
                ok = (reserves+seed)%3!=0
                events.append(["reserve",reg(x.UC_X86_REG_EDX),status,int(ok)])
                u.reg_write(x.UC_X86_REG_EAX,int(ok))
            elif at in (base+0xb6e2b8,base+0xb6e5f6):
                put(w+0x48,"I",0)
                if at==base+0xb6e2b8:
                    events.append(["integrate",*get(w+0x2b0,"4f"),status])
            elif at==base+0xb57a30:
                events.append(["refresh",status,count])
                if memory and guarded: assert not get(flag,"I")[0]
                else: put(flag,"I",0)
            elif at==base+0xb7db50:
                events.append(["remove",get(arg,"I")[0],count])
            elif at in (base+0xb6cf94,base+0xb6dd28):
                start,end,dt,inv = get(w+0x2260,"4f")
                assert (start,end,dt,inv)==get(w+0x2b0,"4f")
                collision += 1
                violation(0)
                fail = (collision+seed)%7 in (0,1) or (memory and seed%8==4 and collision<=12)
                events.append(["collide",start,end,dt,inv,status,int(fail)])
                for j,fraction in enumerate((.875,.25,1.,.5)[:2 if fail else 4]):
                    assert count<32
                    p = records+144*count
                    put(p,"ffB7x3QI",start+dt*fraction,-1,0,a,b,mgr,4*collision+j)
                    count += 1
                put(sim+72,"I",count)
                if fail: put(flag,"I",1)
            elif at==base+0x10d70c0:
                solved += 1
                violation(1)
                fail = (solved+seed)%13==0
                events.append(["resolve",get(arg+40,"I")[0],get(arg,"f")[0],
                               scalar(x.UC_X86_REG_XMM3),get(sim+40,"f")[0],int(fail)])
                if fail: put(flag,"I",1)
                u.reg_write(x.UC_X86_REG_RIP,stub+1)
            elif at==base+0x10d4610:
                events.append(["shift",scalar(x.UC_X86_REG_XMM1),count])
        extra = (stub+4,stub+5,stub+6,stub+7,stub+8,base+0xb6e281,base+0xb58090,
                 base+0xb6e2b8,base+0xb6e5f6) if memory else ()
        for at in (*extra,stub,stub+2,stub+3,*(base+r for r in (0x104b01b,0x104b157,0xb6ce74,0xb57a30,0xb7db50,
                0xb6cf94,0xb6dd28,0x10d70c0,0x10d4610))):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))
        for seed in range(cases):
            probes,reserves,guarded = 0,0,seed%8>=4
            if memory: put(w+0x78,"Q",watchdog if guarded else 0)
            start = (0,33,62.96875,63)[seed%4]
            tolerance = (0,.0001,.00390625)[seed//4%3]
            clock.start(True,start,start,tolerance)
            put(sim+32,"B",1)
            put(sim+56,"I",0)
            put(sim+64,"QII",records,0,0x80000020)
            put(sim+104,"I",0)
            put(reports,"I",0)
            put(w+0x230,"I",4)
            put(stub+128,"4Q",stub+64,0,stub+72,stub+80)
            put(w+0x210,"I",5)
            put(slots,"5Q",stub+192,0,stub+200,stub+208,stub+216)
            collision,solved,rows = 0,0,[]
            for frame in range(16):
                events = []
                interval = (.00390625,.012,.016,.047,.015625,.0625)[(frame+seed)%6]
                fixed = (.016,1/60,.015625,.03125)[(seed//3+frame//3)%4]
                timing = clock.run(interval,fixed)
                assert get(sim+56,"I")[0]==get(flag,"I")[0]==0
                assert get(sim+104,"I")[0]==solved
                rows.append(dict(interval=interval,fixed=fixed,events=events,times=timing["times"],
                    pending=[get(records+144*j,"f36xI") for j in range(get(sim+72,"I")[0])]))
            yield dict(start=start,tolerance=tolerance,rows=rows,**(dict(guarded=guarded) if memory else {}))
        native.call(0xce0ed0,world+0xc530)


def limits(native, cases=96):
    """Run 10D5600 and 10D4310, including B6DCB0 retries. Isolate
    track traversal with empty entity arrays and supplied C05D80 results.
    Raise the global failure flag in a response or a retry query."""
    u,base,put = native.u,native.base,native.movement.put
    def get(p,fmt="Q"):
        return struct.unpack("<"+fmt,u.mem_read(p,struct.calcsize("<"+fmt)))
    w = 0x2180000
    sim,inputs,stub,step = w+0x800,w+0xa00,w+0xc00,w+0xe00
    table,records,entries,mgr = w+0x1000,w+0x4000,w+0x6000,w+0x9000
    first,second = w+0xa000,w+0xa400
    flag = base+0x3271428
    def snapshot():
        return dict(current=get(sim+36,"f")[0],status=get(sim+56,"I")[0],count=get(sim+104,"I")[0],
                    pending=[get(records+144*j,"f36xI") for j in range(get(sim+72,"I")[0])],events=events)
    def watch(u,at,size,_):
        nonlocal solved
        reg = u.reg_read
        rcx = reg(x.UC_X86_REG_RCX)
        rdx = reg(x.UC_X86_REG_RDX)
        arg = reg(x.UC_X86_REG_R8)
        if at == stub:
            assert reg(x.UC_X86_REG_R8D)==0xf0323454 and rdx==1
            assert bytes(u.mem_read(reg(x.UC_X86_REG_R9),20))==b"TOI event queue full"
            events.append(["full",get(sim+72,"I")[0]])
        elif at == stub+1:
            assert get(rdx,"H")[0]==65535 and get(w+0xf8,"I")[0]==0
            events.append(["cancel",get(get(rdx+8)[0],"I")[0],get(sim+72,"I")[0]])
        elif at == base+0x10d70c0:
            assert get(w+0xf8,"I")[0]==1
            solved += 1
            events.append(["resolve",get(arg+40,"I")[0]])
            if solved == stop:
                put(flag,"I",1)
            u.reg_write(x.UC_X86_REG_RIP,stub+2)
        elif at == base+0xc05d80:
            j = (rcx-entries)//160
            assert get(w+0xf8,"I")[0]==1 and rdx==inputs
            assert get(arg+0x3030,"I")[0]==0x7f7fffee
            assert get(arg+8)[0] == owners[j]
            events.append(["query",j])
            if attempt==2 and j==fail:
                put(flag,"I",1)
            elif times[attempt][j]!=-1:
                put(arg+0x3030,"ff",times[attempt][j],-1)
                put(arg+0x3050,"I15xB",j+64*attempt,0)
            u.reg_write(x.UC_X86_REG_RIP,stub+2)
        elif at == base+0x10d5600:
            events.append(["collision",*get(rdx,"4f")])
        elif at == base+0x10d4790:
            assert arg==0 and get(w+0xf8,"I")[0]==1
            k = parts.index(rdx)
            events.append(["bounds",k])
            if attempt==2 and fail== -2-k:
                put(flag,"I",1)
        else:
            assert at==base+0xb57a30 and rdx==0 and arg==1
            events.append(["refresh",get(sim+72,"I")[0]])
    with ExitStack() as stack:
        for address,size in ((w,0x10000),(base+0x3271000,4096)):
            u.mem_map(address,size)
            stack.callback(u.mem_unmap,address,size)
        for r,value in ((0x325a808,w+0xf000),(0x325a898,stub+16)):
            stack.callback(u.mem_write,base+r,bytes(u.mem_read(base+r,8)))
            put(base+r,"Q",value)
        stack.callback(u.reg_write,x.UC_X86_REG_GS_BASE,u.reg_read(x.UC_X86_REG_GS_BASE))
        u.reg_write(x.UC_X86_REG_GS_BASE,w+0xf100)
        u.mem_write(stub,b"\xc3"*4)
        put(stub+16,"Q",stub+32)
        put(stub+56,"Q",stub)
        put(stub+80,"Q",stub+96)
        put(stub+96,"Q",stub+3)
        put(stub+136,"Q",stub+1)
        put(stub+152,"Q",stub+80)
        put(w+0x258,"QI",stub+152,1)
        put(w+0x288,"Q",w+0xf200)
        put(w+16,"Q",sim)
        put(w+0xc8,"Q8xQ",inputs,table)
        put(w+0x3d4,"I8xf",4,.25)
        put(inputs,"Q",table)
        put(table+0x2820,"I",1)
        put(sim,"Q16xQ",base+0x1a96198,w)
        put(mgr,"Q",base+0x19f6168)
        put(mgr+24,"Q",w)
        put(mgr+0xa0,"QQ",first,second)
        for body in (first,second):
            put(body+16,"Q",w)
            put(body+64,"b",-32)
            put(body+0x160,"B",3)
        for at in (stub,stub+1,base+0x10d70c0,base+0xc05d80,base+0x10d5600,base+0x10d4790,base+0xb57a30):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))
        for seed in range(cases):
            rng = random.Random(0x10d5be0+seed)
            capacity = (0,1,2,4,7,9,16,24)[seed%8]
            stop = 1+seed//8%3
            fail = rng.randrange(6) if seed//8%2 else -1
            parts = [w+0xb000+k*0x400 for k in range(1+seed%3)]
            if seed//8%4==3:
                fail = -2-seed%len(parts)
            put(w+64,"QI",w+0x500,len(parts))
            put(w+0x500,"Q"*len(parts),*parts)
            owners,tracks = [],[]
            for k,part in enumerate(parts):
                put(part+0x60,"QI",part,0)
                lengths = [rng.randrange(6,11),rng.randrange(5)]
                tracks.append(lengths)
                for n,off,kind in zip(lengths,(0x98,0x78),(2,1)):
                    sectors = (n+5)//6
                    addr = part+256+kind*32
                    put(part+off,"HB5xQI",160*((n-1)%6+1),kind,addr,sectors)
                    for j in range(sectors):
                        put(addr+j*8,"Q",entries+160*(len(owners)+6*j))
                    for j in range(n):
                        p = entries+160*len(owners)
                        put(p,"4B4xQB7xQQ",4,10,0,160,mgr,3,first+32,second+32)
                        owners.append(part)
            times = [[1+rng.randrange(9)/64 if rng.randrange(6) else -1 for _ in owners] for _ in range(4)]
            put(sim+36,"5fI",1,1.125,.125,1.09375,0,0)
            put(sim+64,"QII",records,0,0x80000000|capacity)
            put(sim+104,"I",0)
            put(step,"4f",1,1.125,.125,8)
            attempt,solved,events = 0,0,[]
            put(flag,"I",0)
            native.call(0x10d5600,sim,step,limit=500000)
            rows = [snapshot()]
            for attempt in range(1,4):
                events = []
                put(flag,"I",0)
                native.call(0x10d4310,sim,limit=500000)
                assert get(w+0xf8,"I")[0]==0 and get(sim+56,"I")[0]==u.reg_read(x.UC_X86_REG_EAX)
                rows.append(snapshot())
                if not rows[-1]["status"]: break
                for j,t in enumerate(times[attempt+1]):
                    if t!=-1 and t<rows[-1]["current"]:
                        times[attempt+1][j]=rows[-1]["current"]
            assert not rows[-1]["status"]
            yield dict(capacity=capacity,stop=stop,fail=fail,tracks=tracks,times=times,rows=rows)


def planes(native, cases=256):
    """Command 4 on capsule/box pairs. Keep the start-time transforms,
    GSK search, cache, separating plane and predictive dispatch native.
    Stop at the actual TOI search and final manifold routines."""
    from native_linear import dispatcher
    from native_tracks import transform
    u,base,put = native.u,native.base,native.movement.put
    def get(p,fmt="Q"):
        return struct.unpack("<"+fmt,u.mem_read(p,struct.calcsize("<"+fmt)))
    def scalar(reg):
        return struct.unpack("<f",struct.pack("<I",u.reg_read(reg)&0xffffffff))[0]
    arena = 0x2180000
    inputs,entry,output,init = arena,arena+256,arena+4096,arena+512
    bodies = (arena+0x800,arena+0xc00)
    stub = arena+0x700
    def watch(u,at,size,_):
        p = u.reg_read(x.UC_X86_REG_RCX)
        if at == base+0xc2f850:
            row["start"] = [get(get(q+16)[0],"16f") for q in get(p,"QQ")]
        elif at == base+0xc2f410:
            row["process"] = get(p+112,"f12x4f")
        else:
            if at == base+0xc9b230:
                row["search"] = [scalar(x.UC_X86_REG_XMM1),scalar(x.UC_X86_REG_XMM2),
                                 scalar(x.UC_X86_REG_XMM3)]
            else:
                assert at == base+0xc9a890
                row["manifold"] = True
            u.reg_write(x.UC_X86_REG_RIP,stub)
    with ExitStack() as stack:
        u.mem_map(arena,0x5000)
        stack.callback(u.mem_unmap,arena,0x5000)
        stack.callback(u.reg_write,x.UC_X86_REG_GS_BASE,u.reg_read(x.UC_X86_REG_GS_BASE))
        u.reg_write(x.UC_X86_REG_GS_BASE,arena+0x4800)
        u.mem_write(stub,b"\xc3")
        table = dispatcher(native,stack)
        assert [get(table+1440+off)[0] for off in (0x1cc0,0x1d10,0x1d18)] == [
            base+r for r in (0xc2f390,0xc2f850,0xc2f410)]
        for r in (0xc2f850,0xc2f410,0xc9b230,0xc9a890):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        put(inputs,"Q",table)
        put(init,"QQ",*bodies)
        for seed in range(cases):
            rng = random.Random(0xc05d80+seed)
            levels = [rng.randrange(2,9) for _ in range(4)]
            put(table+0x3500,"8f4H4B",.02,.1,9.81,30,*levels,1,3,4,5,1,0,0,0)
            native.call(0xb35320,table,table+0x3500)
            u.mem_write(entry,bytes(160))
            quality = 2+seed%5
            put(entry,"4B12xB7xQQf",4,10,0,160,quality,*bodies,-1)
            shapes = []
            for i,(b,kind,vt) in enumerate(zip(bodies,(5,4),(0x19e7248,0x19e6e00))):
                shape = b+0x300
                put(b,"Q8xQ",shape,b+0x100)
                put(b+104,"f",rng.uniform(.025,.25))
                put(shape,"Q16xI4xf",base+vt,kind,rng.uniform(.025,.125))
                put(shape+48,"3f4x3f",.125,.1875,.25,-.1875,.25,-.3125)
                shapes.append([kind,get(b+104,"f")[0],get(shape+32,"f")[0],*get(shape+48,"3f4x3f")])
            rows = []
            previous = [None,None]
            for j in range(8):
                start = 1+j*.125
                end = start+.125
                q = 1 if j==6 and seed%2 or j==4 and seed%4==0 else quality
                force = j==3 and seed%3==0
                if j in (2,4,7):
                    start += (.03125,.0625,.09375)[(seed+j)%3]
                tolerance = (.01,.05,.1,.25)[seed%4]
                put(inputs+16,"f",tolerance)
                put(inputs+96,"4fQ",start,end,end-start,1/(end-start),table+0x2750+64*q)
                row = dict(step=get(inputs+96,"3f"),tolerance=get(inputs+16,"f")[0],quality=q,
                           force=force,motions=[])
                for i,b in enumerate(bodies):
                    frame = b+0x100
                    fixed = i==1 and seed%3==0
                    def vector(r):
                        return [rng.uniform(-r,r) for _ in range(3)]
                    pos = vector(.25)
                    if not i:
                        pos[0] += (.65,.9,1.25,2)[seed//4%4]
                    target = pos if fixed else [x+d for x,d in zip(pos,vector(.75))]
                    angle = rng.uniform(-1,1)
                    delta = 0 if fixed else rng.uniform(-.75,.75)
                    a = transform(0,angle,(seed+i)%3)[4:8]
                    z = transform(0,angle+delta,(seed+i+seed//8%2)%3)[4:8]
                    if seed%2 and previous[i]:
                        pos,a = previous[i]
                    if fixed:
                        target,z = pos,a
                    previous[i] = target,z
                    put(frame+64,"25f",*pos,1+j*.125,*target,0 if fixed else 8,*a,*z,
                        *vector(.03125),0,0,0,0,abs(delta),rng.uniform(.25,.75))
                    native.call(0xc023c0,frame+64,0,frame,xmm1=end)
                    row["motions"].append(get(frame,"41f"))
                if not j:
                    native.call(0xaa4460,init+48,bodies[0]+256,bodies[1]+256)
                    native.call(0xc2f390,init,entry,entry+64)
                    initial = get(entry+64,"4H3B")
                put(entry+75,"B",16 if force else 0)
                native.call(0xc05d80,entry,inputs,output)
                row.update(plane=get(entry+40,"f4x4f"),cache=get(entry+64,"4H3B"))
                rows.append(row)
            yield dict(levels=levels,shapes=shapes,initial=initial,rows=rows)


def reductions(native, cases=2048):
    """C99EB0 when all four old points passed verification. Exercise
    ties, duplicate positions and the alternative depth comparison."""
    u,base,put = native.u,native.base,native.movement.put
    def get(p,fmt="Q"):
        return struct.unpack("<"+fmt,u.mem_read(p,struct.calcsize("<"+fmt)))
    arena = 0x2180000
    mgr,stub,output,points,cache = [arena+i for i in (0x100,0x200,0x300,0x400,0x600)]
    def watch(u,at,size,_):
        if at==base+0xc9a61d:
            row["depth"] = True
        elif at==base+0xc99ef7:
            row["choice"] = u.reg_read(x.UC_X86_REG_EAX)
        else:
            assert u.reg_read(x.UC_X86_REG_RCX)==mgr
            if at==base+0xb7d3b0:
                row["events"].append(row["id"])
                u.reg_write(x.UC_X86_REG_EAX,row["id"])
            else:
                row["events"].append(u.reg_read(x.UC_X86_REG_EDX)&65535)
            u.reg_write(x.UC_X86_REG_RIP,stub)
    with ExitStack() as stack:
        u.mem_map(arena,4096)
        stack.callback(u.mem_unmap,arena,4096)
        u.mem_write(stub,b"\xc3")
        for r in (0xb7d3b0,0xb7d730,0xc99ef7,0xc9a61d):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        put(mgr,"Q",base+0x19f6168)
        put(cache,"4H3B",16,0,7,6,2,2,0xf2)
        rng = random.Random(0xc9a3a0)
        for seed in range(cases):
            row = dict(id=65535 if seed%3==0 else 37,events=[],points=[])
            put(arena,"4B",2,5,4,0)
            put(arena+36,"7H",16,0,0,1,2,3,4)
            for i in range(4):
                put(arena+4+i*8,"BBH4B",2,2,10+i,0,16,48+16*i,32+16*i)
            for i in range(5):
                x0,y,z = [rng.uniform(-1,1) for _ in range(3)]
                if seed%8==0: y,z = 0,0
                if seed%8==1: x0,y,z = ((0,0,0),(1,0,0),(0,1,0),(1,1,0),(.5,.5,0))[i]
                if seed%8==2 and i==4: x0,y,z = row["points"][seed//8%4][:3]
                if seed%8==3: x0,y,z = 0,0,0
                gap = rng.uniform(-.25,.04) if seed%5 else -.03125
                p = points+48*i
                put(p,"3f4x4fI",x0,y,z,0,0,1,gap,10+i)
                row["points"].append(get(p,"3f16xf"))
            put(output,"QQ",points+192,0)
            put(native.stack+40,"6Q",output,cache,points+192,points,mgr,0)
            native.call(0xc99eb0,arena,arena+0x800,arena+0x900,arena+0xa00)
            result = u.reg_read(x.UC_X86_REG_EAX)
            count = get(arena+2,"B")[0]
            assert count==(3 if result==6 else 4)
            row.update(result=result,stored=[],output=[])
            for i in range(count):
                p = arena+4+8*i
                row["stored"].append([get(p+2,"H")[0],*[get(arena+4+8*count+(o>>3),"H")[0]
                    for o in get(p+4,"4B")]])
                row["output"].append(get(points+48*i,"3f16xfI"))
            yield row


def manifolds(native, cases=512):
    """Persistent discrete command-4 tracks. Only manager add/remove are
    supplied; record solver output order separately from feature order."""
    from native_linear import dispatcher
    from native_tracks import transform
    u,base,put = native.u,native.base,native.movement.put
    def get(p,fmt="Q"):
        return struct.unpack("<"+fmt,u.mem_read(p,struct.calcsize("<"+fmt)))
    arena = 0x2180000
    inputs,entry,output,init = arena,arena+256,arena+4096,arena+512
    bodies = (arena+0x800,arena+0xc00)
    mgr,stub = arena+0x400,arena+0x700
    def watch(u,at,size,_):
        if at==base+0xb7d3b0:
            p = get(u.reg_read(x.UC_X86_REG_RSP)+56)[0]
            row["events"].append([row["id"],*get(p,"3f4x4f")])
            u.reg_write(x.UC_X86_REG_EAX,row["id"])
        elif at==base+0xb7d730:
            row["events"].append([u.reg_read(x.UC_X86_REG_EDX)&65535])
        else:
            row.setdefault("calls",[]).append(hex(at-base))
            return
        u.reg_write(x.UC_X86_REG_RIP,stub)
    with ExitStack() as stack:
        u.mem_map(arena,0x5000)
        stack.callback(u.mem_unmap,arena,0x5000)
        stack.callback(u.reg_write,x.UC_X86_REG_GS_BASE,u.reg_read(x.UC_X86_REG_GS_BASE))
        u.reg_write(x.UC_X86_REG_GS_BASE,arena+0x4800)
        u.mem_write(stub,b"\xc3")
        table = dispatcher(native,stack)
        for r in (0xb7d3b0,0xb7d730,0xc9a890,0xc99170,0xc99320,0xc9a310,0xc9a3a0,0xc2f990):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        put(mgr,"Q",base+0x19f6168)
        put(inputs,"Q8xf",table,.05)
        put(init,"QQ",*bodies)
        put(table+0x3500,"8f4H4B",.02,.1,9.81,30,3,4,5,6,1,3,4,5,1,0,0,0)
        native.call(0xb35320,table,table+0x3500)
        quality = table+0x2790
        for seed in range(cases):
            if seed >= 256:
                put(quality+4,"3f",.008,.022,(0,.015)[seed%2])
            rng = random.Random(0xc99320+seed)
            u.mem_write(entry,bytes(160))
            put(entry,"4B4xQB7xQQf",4,10,0,160,mgr,1,*bodies,-1)
            shapes = []
            for i,(b,kind,vt) in enumerate(zip(bodies,(5,4),(0x19e7248,0x19e6e00))):
                shape = b+0x300
                put(b,"Q8xQ",shape,b+0x100)
                put(shape,"Q16xI4xf",base+vt,kind,rng.uniform(.065,.14))
                put(shape+48,"3f4x3f",.25,.25,.375,-.1875,.03125,-.3125)
                shapes.append([kind,.05,get(shape+32,"f")[0],*get(shape+48,"3f4x3f")])
            rows = []
            y,z = rng.uniform(-.35,.35),rng.uniform(-.45,.45)
            angles = [rng.uniform(-1,1) for _ in bodies]
            previous = [None,None]
            for j in range(16):
                start = 1+j*.125
                put(inputs+96,"4fQ",start,start+.125,.125,8,quality)
                put(output,"QQ",output+16,0)
                row = dict(id=65535 if (seed+j)%13==0 else 10+j,events=[],motions=[])
                for i,b in enumerate(bodies):
                    frame = b+256
                    shift = 0 if j%4==1 else rng.uniform(-.085,.085)
                    angles[i] += shift
                    q = transform(0,angles[i],(seed+i)%3)[4:8]
                    pos = [0,0,0] if i else [.48+.075*math.sin(j),y+.08*j-.5,z+.12*math.cos(j)]
                    if not i and j in (7,15): pos[0] = 2
                    old,a = previous[i] or (pos,q)
                    previous[i] = pos,q
                    put(frame+64,"25f",*old,start,*pos,8,*a,*q,0,0,0,0,0,0,0,abs(shift),.85)
                    native.call(0xc023c0,frame+64,0,frame,xmm1=start+.125)
                    row["motions"].append(get(frame,"41f"))
                if not j:
                    native.call(0xaa4460,init+48,bodies[0]+256,bodies[1]+256)
                    native.call(0xc2f390,init,entry,entry+64)
                if seed >= 256:
                    put(entry+75,"B",128 if seed%4<2 else 0)
                native.call(0xc05d80,entry,inputs,output,limit=500000)
                count = get(entry+78,"B")[0]
                assert count==get(entry+2,"B")[0] and get(output)[0]==output+16+48*count
                stored = []
                for k in range(count):
                    p = entry+80+8*k
                    na,nb,idx = get(p,"BBH")
                    stored.append([idx,na,nb,*[get(entry+80+8*count+(off>>3),"H")[0]
                        for off in get(p+4,f"{na+nb}B")]])
                row.update(plane=get(entry+40,"f4x4f"),cache=get(entry+64,"4H3B"),stored=stored,
                           output=[get(output+16+48*k,"3f4x4fI") for k in range(count)])
                rows.append(row)
            scene = dict(shapes=shapes,quality=get(quality+4,"3f"),rows=rows)
            if seed >= 256: scene["retry"] = seed%4<2
            yield scene


def casts(native, cases=2048, integrated=False, listeners=False, clocked=False, full=False, managed=False,
          critical=False, budgets=False):
    """Run actual predictive C05D80 through C9B230, B7D9F0 and 10D5BE0.
    Optionally edit discovery events. In integrated mode traverse the island track,
    handle simple TOIs and recheck frozen bodies. Supply the discrete
    manager's ID and process callback; otherwise skip the end manifold.
    Clocked runs integrate a free capsule and update its broadphase handle
    with an already attached fixed-box link across four frame markers.
    In full mode the manager rejects discrete points so the real impact
    and immediate recollision passes run without solver constraints.
    Managed runs use B7D190 and real constraint storage, including
    the deferred simple point or full solver passes. Critical cases
    exercise the third stream and its additional velocity checks. Budget
    schedules supply resource limits and optional freeze decisions."""
    from native_linear import dispatcher
    from native_tracks import transform
    from native_rigid import motion_state
    from native_machine import STUB
    u,base,put = native.u,native.base,native.movement.put
    def get(p,fmt="Q"):
        return struct.unpack("<"+fmt,u.mem_read(p,struct.calcsize("<"+fmt)))
    def scalar(reg):
        return struct.unpack("<f",struct.pack("<I",u.reg_read(reg)&0xffffffff))[0]
    arena = 0x2180000
    inputs,entry,output,init = arena,arena+256,arena+4096,arena+512
    bodies = (arena+0x800,arena+0xc00)
    mgr,stub = arena+0x400,arena+0x700
    world,sim,record = arena+0x5000,arena+0x5800,arena+0x5900
    island = world+0x600
    def cache():
        return dict(plane=get(entry+40,"f4x4f"),cache=get(entry+64,"4H3B"))
    def manager_state():
        atom = get(mgr+0x68)[0]
        n = get(atom+4,"H")[0]
        assert int(n!=0)==get(left+0x108,"H")[0]==get(right+0x118,"I")[0]==get(island+0x28,"I")[0]
        state = dict(delay=get(mgr+0x22,"H")[0],usage=get(island+0x10,"4I"))
        if n:
            assert get(mgr+0xd8)[0]==world+0x3500
            props = atom+48+32*get(atom+6,"H")[0]
            state.update(point=get(atom+48,"3f4x4f"),props=get(props,"2f8x4B4xf"),
                         master=get(world+0x3522,"BB3H"))
            if n>1:
                assert full
                state["extra"] = [[get(atom+48+32*j,"3f4x4f"),get(props+32*j,"2f8x4B4xf")] for j in range(1,n)]
        return state
    owners = (bodies[0]-32,bodies[1]-32,0)
    def notify(u,at,size,_):
        index = (u.reg_read(x.UC_X86_REG_RCX)-stub-96)//8
        p = u.reg_read(x.UC_X86_REG_RDX)
        if at==stub+2:
            assert get(p,"H")[0]==65535
            prop,left,right,source,manager,owner = get(p+8,"6Q")
            assert (left,right,manager,owner)==(*owners[:2],mgr,island)
            row["events"].append([index,owners.index(source),*get(prop,"60B")])
            return
        source,point,features,prop = get(p+24,"4Q")
        assert get(p,"QQI")==(*bodies,0)
        assert get(p+64,"3Q")== (mgr,inputs,output)
        row["events"].append([index,owners.index(source),*get(p+56,"fI"),*get(p+88,"f"),
                              *get(point,"3f4x4f"),*get(prop,"60B")])
        na,nb = get(features+8,"BB")
        row["feature"] = [na,nb,*get(features,f"{na+nb}H")]
        put(p+56,"f",get(p+56,"f")[0]*.5+index/4)
        put(p+88,"f",get(p+88,"f")[0]+.125)
        put(point+4,"f",get(point+4,"f")[0]+(index+1)/32)
        put(point+16,"f",get(point+16,"f")[0]-.25)
        put(point+28,"f",get(point+28,"f")[0]+.03125)
        put(prop+16,"B",(get(prop+16,"B")[0]+index+1)%256)
        put(prop+19,"B",get(prop+19,"B")[0]^(1<<index))
        put(prop+56,"I",0x12340000+index)
        if index==row["reject"]: put(p+60,"I",1)
        if index==row["restore"]: put(p+60,"I",0)
    solving = None
    def watch(u,at,size,_):
        nonlocal solving
        if at==stub+1:
            assert get(u.reg_read(x.UC_X86_REG_RDX),"I")[0]==32768
            u.reg_write(x.UC_X86_REG_RAX,world+0x5000)
        elif at==base+0x110766d:
            p = u.reg_read(x.UC_X86_REG_RBX)
            assert get(p,"6I")== (3,1000,1000,1000,3,4)
            put(p,"6I",*row["limits"])
            put(world+0x4100,"3f",*row["weights"])
            put(p+48,"Q",world+0x4100)
        elif at==base+0xb8a6f0:
            p = u.reg_read(x.UC_X86_REG_RDX)
            assert get(p+160,"6B")== (0,0,0,0,1,2)
            visit = row["queries"][-1]
            visit["storage"] = [get(p+i)[0]-world-0x5000 for i in (24,32,64,96,128,168,176)]
            visit["constraints"] = u.reg_read(x.UC_X86_REG_R9D)
        elif at in (base+0x10d7ebe,base+0x10d7ed9,base+0x10d7ef0,base+0x10d7f00):
            visit = row["queries"][-1]
            visit["gate"] = (0x10d7ebe,0x10d7ed9,0x10d7ef0,0x10d7f00).index(at-base)
        elif at==base+0x10d8131:
            assert u.reg_read(x.UC_X86_REG_EAX)==1
            row["queries"][-1]["exhausted"] = manager_state()
            if row["freeze"]: u.reg_write(x.UC_X86_REG_EAX,2)
        elif at==base+0x10d82e1:
            assert u.reg_read(x.UC_X86_REG_EAX)==0
            if row["freeze"]: u.reg_write(x.UC_X86_REG_EAX,2)
        elif at==base+0x10d94d0:
            row["queries"][-1]["freeze"] = True
        elif at==base+0x10d744f:
            visit = row["queries"][-1]
            assert not u.reg_read(x.UC_X86_REG_EAX)
            visit["response"] = motion_state(get,bodies[0]+0x130)
            visit["after"] = manager_state()
        elif at==base+0xc05d80:
            assert u.reg_read(x.UC_X86_REG_RCX)==entry
            p = u.reg_read(x.UC_X86_REG_RDX)
            level = (get(p+112)[0]-table-0x2750)//64
            assert get(table+0x2760+64*level,"I")[0]==int(level!=7)
            assert get(table+0x2754+64*level,"3f")==get(table+0x2794,"3f")
            row["queries"].append(dict(level=level,step=get(p+96,"4f"),
                before=cache(),
                state=motion_state(get,bodies[0]+0x130)))
        elif at in (base+0xb8d4f4,base+0xb8d7ff):
            p = u.reg_read(x.UC_X86_REG_RDX)
            assert get(p+32,"I")[0]==1
            slot = (get(p+40)[0]-get(mgr+0x68)[0]-48)//32
            speed = get(p+64)[0]
            row["queries"][-1].setdefault("confirm",[]).append(
                [slot,*get(p+56,"3B"),get(speed,"f")[0] if speed else None])
        elif at==base+0xc1ab60:
            p = u.reg_read(x.UC_X86_REG_RDX)
            acc = u.reg_read(x.UC_X86_REG_R8)+128
            scratch = u.reg_read(x.UC_X86_REG_R9)
            assert get(p,"B3xHH")== (1,1,0) and solving is None
            n = get(get(mgr+0x68)[0]+4,"H")[0]
            visit = row["queries"][-1]
            if "solve" not in visit:
                visit["solve"] = dict(manager=manager_state(),passes=[],center=get(acc+112,"3f"),
                    linear=[get(p+32+48*k+16*(k//2),"12f") for k in range(n)])
                assert get(p+32,"B")[0]==(17 if n==1 else 21) and n in (1,2,3)
                if n>=2: visit["solve"]["cross"] = get(p+128,"f")[0]
                if n==3: assert get(p+144,"B")[0]==17
                visit["solve"]["friction"] = get(p+32+48*n+16*(n//2),"B")[0]
                if visit["solve"]["friction"]:
                    fp = p+32+48*n+16*(n//2)
                    visit["solve"]["gains"] = get(fp+(96 if n==1 else 128),"2f" if n==1 else "3f")
            solving = acc,scratch,n
        elif at in (base+0xb8a503,base+0x10d81e6):
            if solving:
                acc,scratch,n = solving
                row["queries"][-1]["solve"]["passes"].append(get(acc+16,"3f4x3f")+get(scratch,f"{n}f"))
                solving = None
        elif at==base+0x10d93b5:
            p = u.reg_read(x.UC_X86_REG_RDX)
            ptr = u.reg_read(x.UC_X86_REG_R8)
            count = u.reg_read(x.UC_X86_REG_R9D)
            row["queries"][-1]["solve"].setdefault("tests",[]).append(dict(
                duration=scalar(x.UC_X86_REG_XMM0),allowed=get(p+16,"f")[0],
                factor=get(table+0x2784+64*5,"f")[0],speed=get(ptr,f"{count}f")))
        elif at==base+0x10d93ba:
            slot = u.reg_read(x.UC_X86_REG_EAX)
            row["queries"][-1]["solve"]["tests"][-1]["slot"] = -1 if slot==0xffffffff else slot
        elif at==base+0x10d9270:
            assert not get(u.reg_read(x.UC_X86_REG_RDX)+8,"I")[0]
        elif at==base+0x1107690:
            ptr,count = get(u.reg_read(x.UC_X86_REG_RDX),"QI")
            slot = row["queries"][-1]["solve"]["tests"][-1]["slot"]
            atom = get(mgr+0x68)[0]
            assert count==1 and slot>=0
            assert get(ptr,"3Q")== (mgr+0x78,atom+48+32*slot,atom+48+32*(get(atom+6,"H")[0]+slot))
            row["queries"][-1]["solve"]["failed"] = True
        elif at==base+0x10d5be0:
            p = u.reg_read(x.UC_X86_REG_RDX)
            row["offers"].append(get(p+0x3030,"2f")+get(p+0x3010,"3f4x4f"))
        elif at==base+0xc0b130:
            assert u.reg_read(x.UC_X86_REG_R9D)==1
            if full and "expanded" in row:
                row["refits"].append(get(u.reg_read(x.UC_X86_REG_R8),"3I4x3I"))
                return
            row["expanded"] = get(u.reg_read(x.UC_X86_REG_R8),"3I4x3I")
            row["solved"] = motion_state(get,bodies[0]+0x130)
        elif at in (base+0xc042b0,base+0xc04200):
            assert not u.reg_read(x.UC_X86_REG_R8D)
            u.reg_write(x.UC_X86_REG_RIP,stub)
        elif at==base+0xb6cf94:
            assert "add" not in row
            row.update(cache())
            if get(sim+72,"I")[0]:
                row.update(hit=get(record,"ffB")+get(record+112,"3f4x4f"),properties=get(record+40,"60B"))
        elif at==base+0xc9a890:
            if integrated:
                row["ends"].append(get(inputs+96,"4f"))
                return
            u.reg_write(x.UC_X86_REG_RIP,stub)
        elif at==base+0xb7d3b0:
            addr = get(u.reg_read(x.UC_X86_REG_RSP)+56)[0]
            if full: row["queries"][-1]["add"] = get(addr,"3f4x4f")
            else: row["add"] = get(addr,"3f4x4f")
            if managed: return
            u.reg_write(x.UC_X86_REG_EAX,row["id"])
            u.reg_write(x.UC_X86_REG_RIP,stub)
        elif at==base+0xb7d840:
            row["process"] = True
            if full: row["queries"][-1]["process"] = True
            if managed: return
            u.reg_write(x.UC_X86_REG_RIP,stub)
        elif at==base+0xc9b230:
            row["search"] = True
        elif at==base+0xc9b751:
            row["steps"].append(scalar(x.UC_X86_REG_XMM8))
        elif at==base+0xc9ba47:
            row["refine"].append(scalar(x.UC_X86_REG_XMM7))
        elif at==base+0xc9bc26:
            row["local"].append(get(u.reg_read(x.UC_X86_REG_RBP)-112,"7f"))
        elif at==base+0xc9b6f5:
            row.setdefault("angular",[]).append(get(u.reg_read(x.UC_X86_REG_RBP)+64,"f")[0])
        else:
            row.setdefault("calls",[]).append(hex(at-base))
    with ExitStack() as stack:
        u.mem_map(arena,0x7000)
        stack.callback(u.mem_unmap,arena,0x7000)
        stack.callback(u.reg_write,x.UC_X86_REG_GS_BASE,u.reg_read(x.UC_X86_REG_GS_BASE))
        u.reg_write(x.UC_X86_REG_GS_BASE,arena+0x4800)
        u.mem_write(stub,b"\xc3")
        if clocked:
            from native_registration import listener, WorldClock
            from native_sweep import sweep
            from native_movement import bits
            assert integrated
            registry,scene = stack.enter_context(listener(native))
            wrapper,world,tls = scene+0x10000,scene+0x20000,scene+0x30000
            u.reg_write(x.UC_X86_REG_GS_BASE,tls)
            put(tls+16,"Q",0x100000)
            put(tls+88,"Q",tls+256)
            put(tls+256,"Q",tls+512)
            put(tls+0x968,"I",23)
            native.call(0x104fa60,wrapper,registry)
            stack.callback(native.call,0xce0ed0,wrapper+0xc530)
            clock = WorldClock(native,stack,wrapper,world,get,integrate=True)
            sim,island = clock.sim,world+0x800
            clock.free_islands(stack,[island],refit=True,sweep=True)
            put(world+32,"4f",.125,-.25,-9.81,0)
            grid = [(v,)*3 for v in (16,16.00003,67104768)]
            for i,v in enumerate(grid): put(inputs+48+16*i,"3f",*v)
            broad = stack.enter_context(sweep(native,[-16]*3+[16]*3,grid))
            put(world+0x88,"Q",broad)
            put(world+0x41c,"I",64)
            put(world+0x2a40,"Q",world+0x2810)
            put(broad+0x3000,"Qii",broad+0x3010,0,64)
            put(broad+0x200,"8f",-1,-1,-1,0,1,1,1,0)
            native.call(0xc08250,broad,bodies[0]+36,broad+0x200,broad+0x3000)
            cursor = get(STUB+32)[0]
            native.call(0xb80a30,world+0x2000)
            put(world+0x2010,"ff",33,63)
            for r in (0xc0b130,0xc042b0,0xc04200,0xb6cf94):
                stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        if full:
            assert clocked
            router = 0x121000
            for p,size in ((router+8,40),(router+0x68,8),(router+0x1000,0x4000)):
                stack.callback(u.mem_write,p,bytes(u.mem_read(p,size)))
            put(router+8,"QQQQ",router+0x5000,16384,router+0x1000,router+0x5000)
            put(router+0x68,"Q",stub+16)
            u.mem_write(stub+1,b"\xc3")
            put(stub+16,"Q",stub+32)
            put(stub+56,"QQ",stub+1,stub)
            put(sim+96,"Q",world+0x4000)
            put(world+0x4000,"Q12xI",base+0x1a97f80,32768)
            for at in (stub+1,base+0xc05d80,base+0x10d5be0):
                stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))
            if managed:
                for at in (base+0xc1ab60,base+0xb8a503,base+0xb8d4f4,base+0xb8d7ff):
                    stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))
                if critical:
                    for r in (0x10d81e6,0x10d9270,0x10d93b5,0x10d93ba,0x1107690):
                        stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
                if budgets:
                    for r in (0x110766d,0xb8a6f0,0x10d7ebe,0x10d7ed9,0x10d7ef0,0x10d7f00,
                              0x10d8131,0x10d82e1,0x10d94d0,0x10d744f):
                        stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        table = dispatcher(native,stack)
        put(inputs,"Q",table)
        put(inputs+16,"f",.05)
        put(init,"QQ",*bodies)
        put(mgr,"Q16xQ",base+0x19f6168,world)
        put(mgr+104,"Q",mgr+128)
        put(mgr+160,"QQ",*(b-32 for b in bodies))
        put(sim+24,"Q",world)
        put(world+0xd8,"Q",table)
        if listeners:
            assert not integrated
            u.mem_write(stub+1,b"\xc3\xc3")
            put(stub+64,"QQ",stub+1,stub+2)
            for i in range(6):
                put(stub+96+8*i,"Q",stub+32)
            for at in (stub+1,stub+2):
                stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,notify,begin=at,end=at))
            put(output+8,"Q",island)
        if integrated:
            stack.callback(u.mem_write,base+0x325a808,bytes(u.mem_read(base+0x325a808,8)))
            stack.callback(u.mem_write,STUB+32,bytes(u.mem_read(STUB+32,8)))
            put(base+0x325a808,"Q",world+(0x3000 if clocked else 0x1000))
            put(world+0x288,"Q",world+0x1100)
            put(world+16,"Q",sim)
            put(world+64,"QI",world+0x500,1)
            put(world+0x500,"QQ",island,entry)
            put(world+0x510,"Q",bodies[0]-32)
            put(island+0x60,"QI",world+0x510,1)
            put(world+0xc8,"Q",inputs)
            put(world+0x15c,"f",.25)
            put(world+0x3d4,"I8xf",4,.25)
            put(island+0x98,"HB5xQI",160,2,world+0x508,1)
            put(sim,"Q",base+0x1a96198)
            put(mgr+40,"Q",base+0x19f6090)
            put(mgr+0x60,"Q",mgr+0x78)
            for i,b in enumerate(bodies):
                body = b-32
                put(body+8,"HH4xQ",0x300,2,world)
                put(body+0x4a,"B",0 if i else 3)
                put(body+0x130,"Q4xI",island+0x100*i,i+1)
                addr = world+0x1200+32*i
                put(body+0x90,"QII",addr,1,0x80000001)
                put(addr,"QQ",entry,bodies[1-i])
                put(body+0x150,"Q8xB",base+(0x19eb738 if i else 0x19eb900),5 if i else 3)
                put(body+0x220,"4f",*((0,0,0,0) if i else (.75,.5,1.25,1)))
            for r in (0xb7d3b0,0xb7d840):
                stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        for r in (0xc9b230,0xc9a890,0xc9b751,0xc9ba47,0xc9bc26,0xc9b6f5,0xc9ae20,0xc9c970,0xb7d9f0):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        if critical: assert full and managed
        if budgets: assert critical
        for schedule in range(cases):
            # Sweep one naturally failing pair over level counts and
            # friction coefficients to cover early retry success too.
            vary = critical and not budgets and schedule>=512
            seed = 342 if vary else schedule
            if budgets and schedule>=320: seed = (342,9,504)[(schedule-320)//32]
            rng = random.Random(0xc9b230+seed)
            grazing = seed >= 1024
            levels = [rng.randrange(3,8) for _ in range(4)]
            if vary: levels[3] = 3+(schedule-512)%5
            speed = (30,60,150)[seed%3]
            put(table+0x3500,"8f4H4B",.02,.1,9.81,speed,*levels,1,3,4,5,1,0,0,0)
            native.call(0xb35320,table,table+0x3500)
            quality = 2 if integrated else 2+seed%5
            if full:
                quality = 3+seed//4%(2 if managed else 4)
                if critical: quality += 2
                if budgets and schedule<320: quality = 3+schedule//16%4
                put(bodies[0]-32+0x4a,"B",(9,4,5,8)[quality-3])
            start = (0,1,33,61.25)[seed%4]
            if clocked and seed%4==3: start = 63
            end = start+((.03125,.0625) if grazing else (.125,.0625))[seed//4%2]
            put(inputs+96,"4fQ",start,end,end-start,1/(end-start),table+0x2750+64*quality)
            put(output+0x3030,"I",0x7f7fffee)
            put(sim+64,"QII",record,0,0x80000001)
            u.mem_write(entry,bytes(160))
            put(entry,"4B4xQB7xQQf",4,10,0,160,mgr,quality,*bodies,-1)
            row = dict(levels=levels,speed=speed,quality=quality,step=[start,end],shapes=[],materials=[],
                       motions=[],steps=[],refine=[],local=[])
            if budgets:
                # Exercise the native checks, not synthetic return codes.
                mode = schedule%16
                limits = [3,1,1,1,3,4]
                weights = [.3333]*3
                if mode<3: limits[mode+1] = 0
                elif mode<6: limits[0] = 4+mode-3
                elif mode<10: weights[min(quality,5)-3] = (.0095,.0096,.015,.0174)[mode-6]
                elif mode<12: weights[2] = (.5845,.5837)[mode-10]
                else: limits[4:] = (mode-11,mode-12)
                put(world+0x4100,"3f",*weights)
                row.update(limits=limits,weights=get(world+0x4100,"3f"),freeze=bool(schedule//16%2))
            if listeners:
                row.update(events=[],reject=seed%8,restore=seed//8%8)
                for i,addr in enumerate((world+0x258,owners[0]+0x290,owners[1]+0x290)):
                    ptr = stub+144+i*24
                    put(ptr,"3Q",stub+96+16*i,0,stub+104+16*i)
                    put(addr,"QII",ptr,3,0x80000003)
            if integrated:
                put(STUB+32,"Q",cursor if clocked else native.machine_scratch)
                put(sim+36,"5fI",start,end,end-start,-1,0,0)
                put(sim+104,"I",0)
                native.call(0xaa69f0,sim+80,world+0x1300,128)
                row.update(ends=[],id=65535 if seed%7==0 else seed%127)
                if full: row.update(queries=[],offers=[],refits=[],id=65535)
            for i,(b,kind,vt) in enumerate(zip(bodies,(5,4),(0x19e7248,0x19e6e00))):
                shape,frame = b+0x300,b+(0x150 if integrated else 0x100)
                put(b,"Q8xQ8xb",shape,frame,-32)
                put(b+104,"f",rng.uniform(.025,.15))
                put(b-32+0xd4,"ff",rng.uniform(.1,1.25),rng.uniform(0,1))
                row["materials"].append(get(b-32+0xd4,"ff"))
                put(shape,"Q16xI4xf",base+vt,kind,rng.uniform(.065,.145))
                put(shape+48,"3f4x3f",.25,.25,.375,-.1875,.03125,-.3125)
                row["shapes"].append([kind,get(b+104,"f")[0],get(shape+32,"f")[0],*get(shape+48,"3f4x3f")])
                fixed = i==1 and (integrated or seed%2==0)
                def vector(r):
                    return [rng.uniform(-r,r) for _ in range(3)]
                pos = vector(.08 if i else .45)
                target = vector(.15 if i else .65)
                if not i:
                    pos[0] += 1.65
                    target[0] -= rng.uniform(.25,1.6)
                    if integrated:
                        target[0] = -1.75
                    if grazing:
                        pos[0] = rng.uniform(.72,1.05)
                        pos[1] = rng.uniform(.1,.45)
                        target = [rng.uniform(.1,.85),rng.uniform(0,.65),rng.uniform(-.45,.45)]
                elif fixed:
                    target = pos
                axis = (seed//5+i)%3
                angle = rng.uniform(-1,1)
                delta = 0 if fixed or seed%8<4 else rng.uniform(-.35,.35)
                if grazing and not fixed:
                    delta = rng.uniform(-1.25,1.25)
                a = transform(0,angle,axis)[4:8]
                z = transform(0,angle+delta,axis)[4:8]
                omega = [0,0,0]
                omega[axis] = delta
                put(frame+64,"25f",*pos,start,*target,0 if fixed else 1/(end-start),*a,*z,
                    *vector(.03125),0,*omega,abs(delta),.75)
                native.call(0xc023c0,frame+64,0,frame,xmm1=end)
                row["motions"].append(get(frame,"41f"))
                if integrated and not i:
                    put(frame+0xc0,"3f4x3f",*[(x-y)/(end-start) for x,y in zip(target,pos)],
                        *[x/(end-start) for x in omega])
                    if clocked:
                        put(frame+80,"4f",*pos,0)
                        put(frame+112,"4f",*a)
                        put(frame+144,"4f",0,0,0,0)
                        native.call(0xc023c0,frame+64,0,frame,xmm1=start)
                        factors = (.125*(seed%4),.25,1,.25*(seed%5))
                        put(frame-15,"B",255)
                        put(frame+0xa4,"3H2B",*(bits(f)>>16 for f in factors[:3]),128,96)
                        put(frame+0x112,"H",bits(factors[3])>>16)
                        row["motions"][0] = get(frame,"41f")
                        row["settings"] = [*factors,*(get(base+0x19ba8c0+4*j,"f")[0] for j in (128,96))]
                    row["initial"] = motion_state(get,frame-32)
            if managed:
                assert clocked
                if full:
                    put(inputs+128,"Q",world+0x3700)
                    put(world+0x3770,"f",1)
                    put(world+0x318,"ff",.95,.4)
                    micro = 1+seed%2
                    put(world+0x3d8,"If",micro,1/micro)
                    row["micro"] = micro
                left,right = owners[:2]
                put(island,"Q",base+0x19f5e38)
                put(island+0x10,"4I",0,0,0,0)
                put(island+0x28,"I",0)
                put(island+0x12c,"H",65535)
                put(left+0x100,"QHH",world+0x3500,0,4)
                put(right+0x110,"QII",world+0x3600,0,4)
                put(left+0xfe,"H",seed%5)
                put(right+0xfe,"H",seed//5%4)
                put(inputs+0x89,"B",seed%2)
                if seed%3==0: put(left+0xd8,"f",0)
                if vary: put(left+0xd4,"f",.01+((schedule-512)//5)*.075)
                row["materials"][0] = get(left+0xd4,"ff")
                u.mem_write(mgr,bytes(0x100))
                native.call(0xb7d190,mgr,world,left,right)
                row.update(id=0,managed=[],fast=seed%2,delays=[seed%5,seed//5%4],priority=get(mgr+0xb0,"B")[0])
            native.call(0xaa4460,init+48,*(get(b+16)[0] for b in bodies))
            native.call(0xc2f390,init,entry,entry+64)
            if integrated:
                if clocked:
                    clock.start(True,start,start,0)
                    row["frames"] = []
                    splits = ((4,4,4,4),(1,1,1,13),(2,2,2,10),(1,2,1,12))[seed//8%4]
                    for j,units in enumerate(splits):
                        timing = clock.run((end-start)*units/16,(end-start) if not j else .016)
                        assert len(timing["steps"])==int(not j)
                        row["frames"].append(dict(timing,
                            pending=get(sim+72,"I")[0],processed=get(sim+104,"I")[0],points=get(entry+2,"B")[0],
                            motion=motion_state(get,bodies[0]+0x130),**cache()))
                        if managed:
                            row["managed"].append(manager_state())
                else:
                    put(world+0x2b0,"4f",*get(inputs+96,"4f"))
                    native.call(0x10d5280,sim,island,inputs,limit=500000)
                    assert "add" not in row
                    row.update(cache())
                    if get(sim+72,"I")[0]:
                        row.update(hit=get(record,"ffB")+get(record+112,"3f4x4f"),properties=get(record+40,"60B"))
                    native.call(0x10d4310,sim,limit=500000)
                    assert not u.reg_read(x.UC_X86_REG_EAX)
                assert not get(sim+72,"I")[0]
                assert get(sim+104,"I")[0]==(len(row["offers"]) if full else int("hit" in row))
                row.update(after=cache(),final=motion_state(get,bodies[0]+0x130),points=get(entry+2,"B")[0])
                assert row["points"]==get(entry+78,"B")[0]
                if row["points"] and not (managed and full):
                    assert row["points"]==1 and get(entry+82,"H")[0]==row["id"]
                    ids = entry+88
                    na,nb = get(entry+80,"BB")
                    row["feature"] = [get(ids+(off>>3),"H")[0] for off in get(entry+84,f"{na+nb}B")]
                yield row
                continue
            native.call(0xc05d80,entry,inputs,output,limit=500000)
            row.update(cache())
            if get(output+0x3030,"I")[0]!=0x7f7fffee:
                native.call(0x10d5be0,sim,output,entry)
                assert get(sim+72,"I")[0]==1
                row.update(hit=get(record,"ffB")+get(record+112,"3f4x4f"),properties=get(record+40,"60B"))
            yield row
