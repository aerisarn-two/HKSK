"""Serial continuous simulation queue, AE 1.7.104. Supply narrowphase
output and intercept only the two accepted-event response routines."""
from contextlib import ExitStack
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


def responses(native, cases=2048):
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
        for r in (0xc27bc0,0xc27e45,0xb6c6b0,0xb6f3db):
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
            rotation = (0,.125,.25,.5)[i//8%4]
            normal = ((0,0,1),(0,.6,.8),(.8,0,-.6),(-1,0,0))[i//7%4]
            codes = [(0,25,44,52,68)[i//15%5],(0,20,38,64,100,128)[i//11%6],(0,1,39,58,77,120,255)[i//5%7]]
            put(event,"ff",time,speed)
            put(event+56,"4B",*codes,1)
            put(event+112,"3f4x4f",*vector(1),*normal,-.125)
            put(out,"QII",out+16,0,0x80000002)
            row.update(time=time,speed=get(event+4,"f")[0],rotation=rotation,codes=codes,
                       point=get(event+112,"3f4x4f"))
            native.call(0xb7dcf0,mgr,event,0,out,xmm2=rotation)
            row["selected"] = [bodies.index(b) for b in get(out+16,"Q"*get(out+8,"I")[0])]
            row["final"] = [get(b+0x230,"3f4x3f") for b in bodies]
            yield row
