"""10D70C0 with real default resources, impact selection and reintegration.
Use primitive bodies with optional ball sockets and no agents. Supply the
TLS solver allocation and pair dispatch. Retain the same broadphase
handles between independent impact inputs."""
from contextlib import ExitStack
import random
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_rigid import motion_state
from native_tracks import transform
from native_sweep import sweep


def full(native, cases=1024, detach=False, sockets=False, contact=False, budgets=False):
    u,base,put = native.u,native.base,native.movement.put
    def get(p,fmt="Q"):
        return struct.unpack("<"+fmt,u.mem_read(p,struct.calcsize("<"+fmt)))
    w,tls = 0x2180000,0x121000
    sim,resource,mgr,event,stub = [w+i for i in (0x800,0x900,0xa00,0xc00,0xe00)]
    bodies = [w+0x1000+i*0x400 for i in range(4)]
    handles = [b+0x44 for b in bodies]+[w+0x16000+16*k for k in range(8)]
    island,inputs,records,buffer = w+0x2000,w+0x2400,w+0x3000,w+0x4000
    table,instances,entries = w+0x18000,w+0x1b000,w+0x1c000
    atom = w+0x1c600
    contact = contact or budgets
    sockets = sockets or contact
    count = 3 if sockets else 2
    workspace = None
    rng = random.Random(0x10d70c0)
    def vector(r):
        return [rng.uniform(-r,r) for _ in range(3)]
    def indices(p,n):
        return [bodies.index(b) for b in get(p,"Q"*n)]
    def watch(u,at,size,_):
        nonlocal workspace
        reg = u.reg_read
        a,b,c = (reg(r) for r in (x.UC_X86_REG_RCX,x.UC_X86_REG_RDX,x.UC_X86_REG_R8))
        if at==stub:
            assert get(b,"I")[0]==requested
            put(b,"I",allocated)
            u.reg_write(x.UC_X86_REG_RAX,buffer+offset)
            return
        if at==base+0x110766d:
            p = reg(x.UC_X86_REG_RBX)
            assert get(p,"6I")== (3,1000,1000,1000,3,4)
            put(p,"6I",*row["resources"])
            put(p+48,"Q",w+0x1c900)
            return
        if at==base+0xb6b0a0 and get(b+32,"I")[0]!=1: return
        assert get(w+0xf8,"I")[0]==2,hex(at-base)
        if at==stub+1:
            assert (b,c)==(buffer+offset,allocated)
            row["calls"].append("free")
            if detach:
                # Inject only the change in membership at the resource
                # callback, not the world's entity-removal implementation.
                for j,body in enumerate(bodies[:2]):
                    assert get(body+10,"H")[0]==2+int(j in row["selected"])
                    if mask & (1<<j): put(body+16,"Q",0)
        elif at in (base+0xaa2870,base+0xaa2890,base+0x10d76b3,base+0x10d7694):
            if a not in bodies: return
            j = bodies.index(a)
            if at==base+0x10d7694:
                row["calls"].append("test"+str(j))
            else:
                retain = at==base+0xaa2870
                assert get(a+10,"H")[0]==(2 if retain else 3)
                row["calls"].append(("retain" if retain else "drop")+str(j))
        elif at==base+0x10d7a70:
            assert get(a,"6I")==tuple(row.get("resources",(3,1000,1000,1000,3,4)))
            assert get(a+32,"I")[0]==requested
            row["layout"] = [get(b+i)[0]-buffer for i in (24,32,56,72,104,136,176)]
            row["times"] = get(get(b)[0],"4f")+get(get(b+16)[0],"5f")
            row["factors"] = get(get(b+16)[0]+32,"3f")
            if contact: workspace = b
        elif at==base+0x10d7c69:
            p,n = get(reg(x.UC_X86_REG_RBP)+0x1a0,"QI")
            row["selected"] = indices(p,n)
            row["impact"] = [get(body+0x230,"3f4x3f") for body in bodies[:2]]
        elif at==base+0x10d8b10:
            row["waves"].append(indices(*get(reg(x.UC_X86_REG_R9),"QI")))
        elif at in (base+0x10d7e9b,base+0x10d7ebe,base+0x10d7ed9,base+0x10d7ef0,base+0x10d7f00):
            gate = (0x10d7e9b,0x10d7ebe,0x10d7ed9,0x10d7ef0,0x10d7f00).index(at-base)
            row["gate"] = gate
        elif at in (base+0x10d8131,base+0x10d82e1):
            critical = at==base+0x10d82e1
            assert reg(x.UC_X86_REG_EAX)==int(not critical)
            row["failures"].append(5 if critical else row["gate"])
            if row["hold"]: u.reg_write(x.UC_X86_REG_EAX,2)
        elif at==base+0x10d94d0:
            row["held"] = True
        elif at==base+0xb89f34:
            end = get(reg(x.UC_X86_REG_RSP)+0x140)[0]
            if reg(x.UC_X86_REG_RDI)==mgr+120:
                first = get(reg(x.UC_X86_REG_R15)+reg(x.UC_X86_REG_R13)+0x50)[0]
                assert get(first,"B3xHH")== (1,1,2)
                p = first+32
                normals = []
                while len(normals)<12*points:
                    op = get(p,"B")[0]
                    assert op in (17,21)
                    normals.extend(get(p,"24f" if op==21 else "12f"))
                    p += 112 if op==21 else 48
                row["compiled"].append([len(row["sockets"]),normals])
                row["friction"] = get(p,"B")[0] if p<end else 0
                assert end-p=={0:0,23:112,24:160}[row["friction"]]
                return
            assert get(end-176,"B")[0]==1
            row["compiled"].append([(reg(x.UC_X86_REG_RDI)-instances)//512,get(end-144,"36f")])
        elif at==base+0xb8a470:
            row["passes"].append(b)
        elif at==base+0x10d81e1:
            row["passes"].append(2)
        elif at==base+0x1107690:
            p,n = get(b,"QI")
            for j in range(n):
                record,point,props = get(p+24*j,"3Q")
                if record==mgr+120:
                    slot = (point-atom-48)//32
                    assert 0<=slot<points and props==properties+slot*32
                    row["reports"].append([len(row["sockets"]),slot])
                    continue
                assert not point and not props
                row["reports"].append((record-instances)//512)
        elif at==base+0xb6b0a0:
            if get(b+24)[0]==mgr and get(b+32,"I")[0]==1:
                speed = get(b+64)[0]
                row["notices"].append([(get(b+40)[0]-atom-48)//32,get(speed,"f")[0] if speed else None])
        elif at==base+0xc1ab60:
            assert not active
            active.append(reg(x.UC_X86_REG_R9))
        elif at in (base+0xb8a503,base+0x10d81e6):
            if active:
                scratch = active.pop()
                n = (get(workspace+0xb8)[0]-scratch)//4
                row["scratch"].append(get(scratch,f"{n}f"))
        elif at==base+0x10d8459:
            row["affected"] = indices(reg(x.UC_X86_REG_R9),get(reg(x.UC_X86_REG_RSP)+32,"I")[0])
        elif at==base+0x10d8469:
            row["flags"] = get(get(b)[0],"3B")
        elif at==base+0xb6c6b0:
            row["calls"].append("breach")
        elif at==base+0xb7f200:
            row["calls"].append("invalidate"+str(bodies.index(a)))
        elif at==base+0xb7db50:
            row["calls"].append(get(c,"I")[0])
        elif at==base+0xc0b130:
            count = reg(x.UC_X86_REG_R9D)
            assert [handles.index(h) for h in get(b,f"{count}Q")]==row["bounds"]
            row["expanded"] = [get(c+32*k,"3I4x3I") for k in range(count)]
        elif at==base+0x10d4aca:
            nodes = get(broad+0xb0)[0]
            axes = [get(broad+0xc0+16*k)[0] for k in range(3)]
            row["keys"] = []
            for j in row["bounds"]:
                slot = get(handles[j],"I")[0]
                y,z,Y,Z,x0,X = get(nodes+slot*24,"6H")
                row["keys"].append([get(axis+4*p,"H")[0] for axis,p in zip(axes*2,(x0,y,z,X,Y,Z))])
        elif at in (base+0xc042b0,base+0xc04200):
            name = "removed" if at==base+0xc042b0 else "added"
            row["calls"].append(name)
            row[name] = [[handles.index(h) for h in get(b+16*k,"2Q")] for k in range(c)]
            u.reg_write(x.UC_X86_REG_RIP,stub+2)
        elif at==stub+3:
            row["calls"].append("reserve")
            row["bytes"] = b
            u.reg_write(x.UC_X86_REG_EAX,int(available))
        elif at==base+0x10d76f6:
            if fail: put(base+0x3271428,"I",1)
        elif at in (base+0x10d4790,base+0x10d63d0):
            batch = indices(b,c)
            if at==base+0x10d4790:
                row["bounds"] = batch
                row["calls"].append("bounds")
            else:
                assert batch==row["bounds"]
                row["calls"].append("query")
    with ExitStack() as stack:
        for addr,size in ((w,0x1d000 if sockets else 0x18000),(base+0x3271000,4096)):
            u.mem_map(addr,size)
            stack.callback(u.mem_unmap,addr,size)
        stack.callback(u.reg_write,x.UC_X86_REG_GS_BASE,u.reg_read(x.UC_X86_REG_GS_BASE))
        u.reg_write(x.UC_X86_REG_GS_BASE,w+0x17000)
        stack.callback(u.mem_write,base+0x325a808,bytes(u.mem_read(base+0x325a808,8)))
        put(base+0x325a808,"Q",w+0x17100)
        for p,size in ((tls+8,40),(tls+0x68,8),(tls+0x1000,0x4000)):
            stack.callback(u.mem_write,p,bytes(u.mem_read(p,size)))
        put(tls+8,"QQQQ",tls+0x5000,16384,tls+0x1000,tls+0x5000)
        put(tls+0x68,"Q",stub+16)
        u.mem_write(stub,b"\xc3"*4)
        put(stub+16,"Q",stub+32)
        put(stub+56,"QQ",stub,stub+1)
        stack.callback(u.mem_write,base+0x325bb70,bytes(u.mem_read(base+0x325bb70,8)))
        put(base+0x325bb70,"Q",stub+80)
        put(stub+80,"Q",stub+96)
        put(stub+160,"Q",stub+3)
        if detach:
            for r in (0xaa2870,0xaa2890,0x10d76b3,0x10d7694):
                stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        if budgets:
            put(island+32,"Q",w)
            for r in (0x110766d,0x10d7e9b,0x10d7ebe,0x10d7ed9,0x10d7ef0,0x10d7f00,0x10d8131,0x10d82e1,0x10d94d0):
                stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        if contact:
            active = []
            put(inputs+128,"Q",w+0x1c800)
            for r in (0xb6b0a0,0xc1ab60,0xb8a503,0x10d81e6):
                stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        if sockets:
            put(inputs,"Q",table)
            for r in (0x10d8b10,0xb89f34,0xb8a470,0x10d81e1,0x10d8459,0x10d8469,0x1107690):
                stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        for at in (stub,stub+1,stub+3,*(base+r for r in (0x10d7a70,0x10d7c69,0xb6c6b0,0xb7f200,
                   0xb7db50,0x10d4790,0x10d63d0,0xc0b130,0x10d4aca,0xc042b0,0xc04200,0x10d76f6))):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))
        put(w+16,"Q",sim)
        put(w+0xc8,"Q",inputs)
        put(w+0x288,"Q",w+0x2800)
        put(inputs+16,"f",.0625)
        for i,v in enumerate((16,16.00003,67104768)):
            put(inputs+48+i*16,"3f",v,v,v)
        grid = [get(inputs+48+16*i,"3f") for i in range(3)]
        broad = stack.enter_context(sweep(native,[-16]*3+[16]*3,grid))
        put(w+0x88,"Q",broad)
        put(w+0x41c,"I",64)
        initial = []
        for j,h in enumerate(handles):
            p,plus = broad+0x200,broad+0x3000
            xyz = [(.625 if j&(1<<axis) else -.625) for axis in range(3)] if j>=4 else [j*.25-.5]*3
            put(p,"8f",*(x-.1875 for x in xyz),0,*(x+.1875 for x in xyz),0)
            initial.append(get(p,"3f4x3f"))
            put(plus,"Qii",plus+16,0,64)
            native.call(0xc08250,broad,h,p,plus)
        put(sim,"Q16xQ",base+0x1a96198,w)
        put(sim+96,"Q",resource)
        put(resource,"Q",base+0x1a97f80)
        put(mgr,"Q",base+0x19f6168)
        put(mgr+24,"Q8xQ",w,base+0x19f6090)
        put(mgr+0x60,"Q",mgr+0x78)
        put(mgr+0xa0,"QQ",*bodies[:2])
        put(event+16,"3Q",*bodies[:2],mgr)
        for i in range(cases):
            kinds = ((3,3),(3,4),(3,5),(4,3),(5,3),(3,3),(3,3),(3,3))[i%8]
            if sockets: kinds = (3,3,3)
            moving = [b for b,k in zip(bodies,kinds) if k!=5]
            put(island+0x60,"QI",island+0x100,len(moving))
            put(island+0x100,"Q"*len(moving),*moving)
            fail = i%11==0
            available = i%5!=0
            put(base+0x3271428,"I",0)
            scale = (.5,.75,1,1.25)[i%4]
            if contact: scale = 1/(1+i%4)
            put(w+0x2c0+0x11c,"f",scale)
            requested = rng.randrange(8192,65520)
            if budgets:
                mode = i%17
                if mode==0: requested = 3008
                if mode in (1,2): requested = 3680
            allocated = (requested+255)&~255
            offset = i%16
            put(resource+20,"I",requested)
            start = (0,1,33,62)[i//8%4]
            dt = (.016,1/60,.03125,.125)[i//32%4]
            put(sim+40,"ff",start+dt,dt)
            end,dt = get(sim+40,"ff")
            time = start+(end-start)*(i%17)/17
            put(event,"ff",time,-rng.uniform(.1,14))
            time,speed = get(event,"ff")
            rotation = (0,.125,.25,.5)[i//7%4]
            put(w+0x15c,"f",rotation)
            put(sim+36,"5fI",start,end,dt,end,0,0)
            put(sim+104,"I",0)
            codes = [(0,25,44,52,68)[i//15%5],(0,20,38,64,100,128)[i//11%6],(0,0,39,58,77,120,255)[i//5%7]]
            put(event+56,"4B",*codes,1)
            put(event+112,"3f4x4f",*vector(1),0,.6,.8,-.125)
            row = dict(kinds=kinds,bodies=[],inverse=[],limits=[],calls=[],bounds=[],requested=requested,
                       scale=scale,factorsIn=[],fail=fail,available=available,
                       offset=offset,time=time,end=end,dt=dt,speed=speed,rotation=rotation,codes=codes,
                       point=get(event+112,"3f4x4f"))
            if not i: row["initial"] = initial
            if budgets:
                res = [3,3,3,4,3,4]
                if mode in (3,4): res[1] = mode-2
                if mode in (5,6,7): res[2] = mode-5
                if mode in (8,9,10,11): res[3] = mode-8
                if mode in (12,13,14): res[0] = mode-8
                if mode>=15: res[4:] = [i%5,i%5]
                weights = [.3333]*3
                if mode in (1,2): weights[i%3] = .03 if mode==1 else .185
                put(w+0x1c900,"3f",*weights)
                row.update(resources=res,weights=get(w+0x1c900,"3f"),hold=bool(i//17%2),failures=[],held=False)
            if detach:
                mask = i//8%4
                row["detach"] = mask
            for j,(b,kind) in enumerate(zip(bodies,(*kinds[:2],3,5))):
                m,shape = b+0x150,b+0x300
                put(b+8,"HH4xQ",0x300,2,w)
                put(b+32,"Q",shape)
                put(b+64,"b",-32)
                put(shape,"Q16xI4xf",base+0x19e7178,1,.25)
                put(b+0x50,"8I",*([0]*8))
                put(b+0xfc,"H",moving.index(b) if b in moving else 0)
                put(b+0x130,"Q4xI",island+0x200 if kind==5 else island if j<count else island+0x300,j+1)
                put(m,"Q8xBB",base+{3:0x19eb900,4:0x19eb528,5:0x19eb738}[kind],kind,i%16)
                if j>=count: continue
                q = transform(0,.1*(i%13+j),(i+j)%3)[4:8]
                p = vector(1)
                target = p if kind==5 else vector(1)
                inv = 0 if kind==5 else 1/(end-start)
                put(m+0x60,"20f",*p,start,*target,inv,*q,
                    *(q if kind==5 else transform(0,.1*j,(i+j)%3)[4:8]),*vector(.125),0)
                native.call(0xaa3f40,m+32,m+0x90)
                put(m+0x50,"4f",*target,0)
                put(m+0xb0,"4f",*vector(.375),.5)
                limits = ((255,255),(90,72),(112,101))[i//5%3]
                factors = ((0,.125,1,16)[(i+j)%4],(0,.25,1.5)[(i+j)%3],(.5,1,1.25)[(i//3+j)%3])
                row["factorsIn"].append(factors)
                words = [struct.unpack("<I",struct.pack("<f",v))[0]>>16 for v in factors]
                put(m+0xc0,"f3H3B",.75,*words,*limits,0)
                put(m+0xd0,"4f",*((.75+j,.5,1.25,1-.25*j) if kind==3 else (0,0,0,0)))
                put(m+0xe0,"3f4x3f",*(vector(10)+vector(3) if kind!=5 else [0]*6))
                row["bodies"].append(motion_state(get,m))
                row["inverse"].append(get(m+0xd0,"4f"))
                row["limits"].append([get(base+0x19ba8c0+4*k,"f")[0] for k in limits])
            if sockets:
                row.update(sockets=[],compiled=[],waves=[],passes=[],affected=[],reports=[],factorsOut=[.25,.125,.0625])
                for j,f in enumerate(row["factorsOut"]): put(table+0x2784+64*(3+j),"f",f)
                allowed = rng.choice((.01,.25,1,4,16))
                for j,b in enumerate(moving):
                    put(b+0x88,"f",allowed)
                    put(b+0x100,"QHH",entries+256*j,0,3)
                    put(b+0x110,"QII",entries+256*j+192,0,3)
                row["allowed"] = get(moving[0]+0x88,"f")[0]
                for k,(a,b) in enumerate([(0,1),(1,2),(2,0)][:2+i%2]):
                    if rng.randrange(2): a,b = b,a
                    owner = rng.randrange(2)
                    priority = rng.randrange(3,6)
                    master,slave = (moving[b],moving[a]) if owner else (moving[a],moving[b])
                    rec = instances+512*k
                    data,runtime = rec+128,rec+256
                    native.call(0xb65b50,data)
                    native.call(0xb65cd0,data,1)
                    put(data+48,"3f4x3f",*vector(.25),*vector(.25))
                    code = rng.choice((0,24,48,56))
                    put(data+100,"B",code)
                    limit = rng.choice((None,None,.25,2,16))
                    if limit is not None: native.call(0xb65c50,data,xmm1=limit)
                    ptr,n = get(master+0x100,"QH")
                    entry = ptr+64*n
                    put(master+0x108,"H",n+1)
                    put(entry,"4QHBB3HB5xQ",rec,moving[a],moving[b],data+32,80,0,priority,176,3,3,owner,runtime)
                    put(rec+24,"Q",data)
                    put(rec+56,"B",priority)
                    put(rec+96,"Q",entry)
                    ptr,n = get(slave+0x110,"QI")
                    put(ptr+8*n,"Q",rec)
                    put(slave+0x118,"I",n+1)
                    row["sockets"].append(dict(a=a,b=b,master=moving.index(master),priority=priority,
                        anchors=get(data+48,"3f4x3f"),factor=get(base+0x19ba8c0+4*code,"f")[0],limit=limit))
            if contact:
                row.update(notices=[],scratch=[],microsteps=1+i%4)
                put(w+0x1c870,"f",.25)
                owner = i//3%2
                priority = 3+i%3
                master,slave = moving[owner],moving[1-owner]
                points = 1+i//5%3
                properties = atom+48+32*points
                size = 48+64*points
                u.mem_write(atom,bytes(size))
                put(atom,"4H2xB",25,size,points,points,32)
                put(atom+16,"HHf8x4f",4,i%3,.25,.125,.015,-.03,.04)
                patch = row["contact"] = dict(master=owner,priority=priority,points=[],manifold=get(atom+16,"HHf8x4f"))
                for j in range(points):
                    p = atom+48+32*j
                    code = (0,24,55,75)[(i+j)%4]
                    restitution = (0,24,38,64,100)[(i//2+j)%5]
                    flags = int((i//3+j)%3!=0)+2*int(j==1)
                    put(p,"3f4x4f",*vector(.5),0,.6,.8,-.0125*(1+j))
                    put(properties+32*j,"2f8x4B4xf",.125*(1+j),-.003125*j,code,restitution,0,flags,.005*(j-1))
                    patch["points"].append(dict(point=get(p,"3f4x4f"),prior=get(properties+32*j,"2f16xf"),
                        coefficient=get(base+0x19ba8c0+4*code,"f")[0],fresh=bool(flags&1),restitution=restitution))
                ptr,n = get(master+0x100,"QH")
                entry = ptr+64*n
                put(master+0x108,"H",n+1)
                put(entry,"4QHBB3HB5xQ",mgr+120,*moving[:2],atom,size,1,priority,
                    (192,304,352)[points-1],2+points+int(points>1),3+points+int(points>1),owner,0)
                put(mgr+104,"Q",atom)
                put(mgr+144,"Q",mgr+40)
                put(mgr+176,"B",priority)
                put(mgr+216,"Q",entry)
                ptr,n = get(slave+0x110,"QI")
                put(ptr+8*n,"Q",mgr+120)
                put(slave+0x118,"I",n+1)
            put(sim+64,"QII",records,6,0x80000006)
            for k,(a,b) in enumerate(((0,1),(2,3),(2,1),(0,2),(3,2))):
                manager = w+0x15000+k*0x100
                put(manager,"Q16xQ",base+0x19f6168,w)
                put(manager+0xa0,"QQ",bodies[a],bodies[b])
                put(records+144*k,"f",end)
                put(records+144*k+16,"3QI",bodies[a],bodies[b],manager,k+1)
            u.mem_write(records+144*5,bytes(u.mem_read(event,144)))
            native.call(0x10d4310,sim,limit=250000)
            if contact:
                patch.update(final=[get(properties+32*j,"2f16xf") for j in range(points)],
                    friction=get(atom+16,"HHf8x4f"))
            assert get(w+0xf8,"I")[0]==0 and all(get(b+10,"H")[0]==2 for b in bodies)
            status = get(sim+56,"I")[0]
            assert status==u.reg_read(x.UC_X86_REG_EAX)==3*get(base+0x3271428,"I")[0]
            assert get(sim+104,"I")[0]==1 and get(sim+36,"f")[0]==(time if status else end)
            row["failed"] = bool(status)
            row["pending"] = [get(records+144*k+40,"I")[0] for k in range(get(sim+72,"I")[0])]
            row["final"] = [motion_state(get,b+0x150) for b in bodies[:count]]
            row["refit"] = [get(b+0x50,"3I4B3I3B") for b in bodies[:count]]
            yield row
