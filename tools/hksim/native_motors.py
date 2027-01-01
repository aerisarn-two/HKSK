"""AC90E0: powered palette assignment to live constraint motors."""
from contextlib import ExitStack
import struct
import math
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_tracks import transform


def conversions(native, cases=128, linked=False, contacts=False, predictive=False, crossings=False, solving=False,
                timed=False, simple=False, full=False, multiple=False):
    """Unlocked B4D3F0 and real operation-4 drains. Optionally keep the
    actual sweep, fixed partners, managers and agent track across requests."""
    from native_machine import STUB
    from native_rigid import motion_state
    u, base, put = native.u, native.base, native.movement.put
    world = 0x1f40000
    body, queue, sweep = world+0x1000, world+0x2000, world+0x3000
    m = body+0x150
    island = world+0x900
    bodies = [body]+[world+0x4000+0x500*i for i in range(4)]
    handles = [b+0x44 for b in bodies]
    assert not contacts or linked
    assert not predictive or contacts
    assert not crossings or predictive
    assert not solving or contacts and not predictive
    assert not timed or solving
    continuous = simple or full
    assert not continuous or timed and not (simple and full)
    assert not multiple or full

    def get(p,fmt="Q"):
        return struct.unpack("<"+fmt,u.mem_read(p,struct.calcsize("<"+fmt)))

    def state(ptr):
        radius,linear,angular,time,v,w,activity = get(ptr+0xc0,"f3H3B")
        return dict(motion_state(get,ptr),kind=get(ptr+16,"B")[0],inverse=get(ptr+0xd0,"4f"),
                    gravity=get(ptr+0x132,"H")[0],params=[radius,linear,angular,time,
                    get(base+0x19ba8c0+4*v,"f")[0],get(base+0x19ba8c0+4*w,"f")[0],activity])

    def snapshot():
        s = get(m+0x128)[0]
        result = dict(state(m),quality=get(body+0x4a,"B")[0])
        if s:
            assert get(s+8,"HH")== (65535,1)
            result["saved"] = dict(state(s),quality=get(m+0x130,"H")[0])
        return result

    def agent(p):
        a,b = get(p+24,"QQ")
        assert a==body+32
        return [bodies.index(b-32),*get(p,"BB14xB")]

    def support():
        count = get(body+0x108,"H")[0]
        assert count==get(island+0x28,"I")[0]
        result = dict(usage=get(island+16,"4I"),links=[])
        for j in range(get(body+0x98,"I")[0]):
            entry = get(get(body+0x90)[0]+16*j)[0]
            partner = agent(entry)[0]
            mgr = get(entry+8)[0]
            atom = get(mgr+0x68)[0]
            n,capacity = get(atom+4,"HH")
            assert n==get(entry+78,"B")[0]
            assert int(n!=0)==get(bodies[partner]+0x118,"I")[0]
            points = []
            slot = -1
            if n:
                master = get(mgr+0xd8)[0]
                slot = (master-get(body+0x100)[0])//64
                assert 0<=slot<count and get(master,"4Q")== (mgr+0x78,body,bodies[partner],atom)
                assert get(get(bodies[partner]+0x110)[0])[0]==mgr+0x78
                for k in range(n):
                    point = atom+48+32*k
                    points.append([*get(point,"3f4x4f"),*get(point+32*capacity,"2f8x4B4xf")])
            result["links"].append(dict(partner=partner,delay=get(mgr+0x22,"H")[0],slot=slot,
                                         priority=get(mgr+0xb0,"B")[0],points=points))
            if solving and n:
                result["links"][-1]["friction"] = get(atom+16,"HHf4H4f")
        return result

    def collide(i,delta=.03125):
        start = 33+i*.03125
        step = (start,start+delta,delta,1/delta)
        put(inputs+96,"4f",*step)
        put(world+0x2b0,"4f",*step)
        put(world+0x8024,"3f",*step[:3])
        put(world+0xf8,"I",1)
        native.call(0x10d5280,world+0x8000,island,inputs,limit=2000000)
        put(world+0xf8,"I",0)
        assert delta==.125 or not get(world+0x8048,"I")[0]
        return support()

    def pending():
        return [get(world+0x8100+144*j+40,"B")[0] for j in range(get(world+0x8048,"I")[0])]

    def impact(p):
        a,b,mgr = get(p+16,"3Q")
        assert a==body and get(mgr+0xa0,"QQ")== (a,b)
        assert any(get(get(get(body+0x90)[0]+16*j)[0]+8)[0]==mgr for j in range(get(body+0x98,"I")[0]))
        return [bodies.index(b),*get(p,"2fB"),*get(p+112,"3f4x4f")]

    def impacts():
        return [impact(world+0x8100+144*j) for j in range(get(world+0x8048,"I")[0])]

    def integrate():
        nonlocal outer
        # B6E1B0 selects the free or constrained path from live membership.
        # Publish the refitted sweep before revisiting the actual manifolds.
        info = world+0x2c0
        steps,micro = (2,3,4,6)[seed//2%4],1+seed//8%2
        put(info,"3f",.01,.6,.9)
        put(info+0x30,"8f",*([1.]*8))
        put(info+0x50,"4f",1,.6,.95,.4)
        put(info+0x64,"4f",1,.5,.875,.001)
        put(info+0x114,"IIff",steps,micro,1/micro,1/steps)
        put(world+32,"4f",.125,-9.81,-.25,0)
        put(world+0x40,"QII",world+0x700,1,1)
        put(world+0x700,"Q",island)
        put(island+0x60,"QII",world+0x710,1,1)
        put(world+0x710,"Q",body)
        result = dict(steps=steps,micro=micro,gravity=get(world+32,"3f"),frames=[])
        if timed:
            result.update(start=33.3125,tolerance=(0,.0001,.00390625)[seed%3])
            clock.start(True,result["start"],result["start"],result["tolerance"])
            native.call(0xaa69f0,clock.sim+80,world+0x1800,128)
        if continuous:
            put(world+0x15c,"f",.25)
            put(clock.sim+64,"QII",world+0x8100,0,0x80000010)
            put(clock.sim+104,"I",0)
            for k,b in enumerate(bodies):
                put(b+0x88,"f",.0625)
                if k:
                    pos = (k*.125,0,0)
                    put(b+0x1b0,"20f",*pos,33.3125,*pos,0,0,0,0,1,0,0,0,1,0,0,0,0)
                    put(b+0x210,"f",.75)
            quality = (9,4,5,8)[seed//2%4] if full else 3
            level = get(table+0x26e0+10*quality,"B")[0]
            result.update(simple=simple,levels=get(table+0x3510+4*(min(level,5)-2),"f")[0],
                          speed=get(table+0x350c,"f")[0])
            if full: result["class"] = level
            if multiple: result["multiple"] = True
        for j in range(15):
            events.clear()
            target = 4 if j==3 else 1 if j==5 else 0
            if target:
                native.call(0xb4d3f0,body,target,1,0,limit=500000)
            if continuous and j==8:
                # The single-support control keeps the other three
                # broadphase handles present but filters their layer.
                if full and not multiple: native.call(0x107cae0,group,4,4,0)
                put(body+0x4a,"B",quality)
                native.call(0xb56fd0,world,body,0,1,limit=500000)
            # Two steps out, two back, then let the new contacts settle.
            # Only supply velocities; every transform comes from integration.
            if j in (8,10,12):
                speed = (32+seed%5*2) * {8:1,10:-1,12:0}[j]
                put(m+0xe0,"3f",.125,speed,-.125)
            frame = dict(target=target,before=snapshot(),masters=get(body+0x108,"H")[0])
            if continuous:
                frame.update(hits=[],rechecks=[])
                if j==8: frame["quality"] = quality
                if full: frame["responses"] = []
            if j in (8,10,12): frame["linear"] = get(m+0xe0,"3f")
            if timed:
                outer = frame
                frame.update(passes=[],clears=[])
                interval = (.004,.055,.016,.0078125,.0625,.03125,.004,.046875)[(seed+j)%8]
                fixed = (.03125,.016,1/60)[seed//3%3]
                frame["timing"] = clock.run(interval,fixed)
                assert len(frame["passes"])==len(frame["timing"]["steps"])
                if continuous:
                    frame.update(pending=impacts(),processed=get(clock.sim+104,"I")[0],contacts=support())
                else: assert not get(clock.sim+72,"I")[0]
                frame.update(final=snapshot(),events=events.copy())
                result["frames"].append(frame)
                outer = None
                continue
            start = 33.3125+j*.03125
            put(inputs+96,"4f",start,start+.03125,.03125,32)
            native.call(0xb6e1b0,world+0x8000,inputs+96,limit=1000000)
            frame.update(after=snapshot(),selection=get(world+0x3e5,"3B"),solved=support())
            put(world+0xf8,"I",1)
            put(native.stack+40,"Q",0)  # no parallel completion flag
            native.call(0x10d4790,world+0x8000,world+0x710,1,world,limit=500000)
            put(world+0xf8,"I",0)
            frame.update(published=support(),collided=collide(10+j),events=events.copy())
            result["frames"].append(frame)
        return result

    def cross(result,center,end,q):
        # Stress the two destruction paths with the original queue still
        # populated. Do not drain synthetic stale records through a manager.
        side = 1 if seed%2 else -1
        edge = (.3125+side*(1.125+.0625*(seed//2%10)),0,.125)
        far = (.3125+side*3,0,.125)
        old = {get(world+0x8100+144*j+32)[0] for j in range(len(result["offers"]))}
        result["crossings"] = []
        for i,(a,b) in enumerate(((edge,edge),(far,far),(far,edge),(center,end))):
            start = 33.4375+i*.125
            put(m+0x60,"20f",*a,start,*b,8,*q,*q,0,0,0,0)
            put(m+0xe0,"3f",*(8*(y-x) for x,y in zip(a,b)))
            native.call(0xc023c0,m+0x60,0,m+0x20,xmm1=start+.125)
            put(body+0x50,"I12xI",1,0)
            put(world+0x2b00,"Q",body)
            events.clear()
            put(world+0xf8,"I",1)
            put(native.stack+40,"Q",0)
            native.call(0x10d4790,world+0x8000,world+0x2b00,1,world,limit=500000)
            put(world+0xf8,"I",0)
            result["crossings"].append(dict(state=state(m),events=events.copy(),after=support(),pending=pending()))
        n = len(pending())
        result["again"] = collide(26,.125)
        result["fresh"] = []
        for j in range(n,len(pending())):
            p = world+0x8100+144*j
            a,b,mgr = get(p+16,"3Q")
            assert a==body and mgr not in old and get(mgr+0xa0,"QQ")== (a,b)
            result["fresh"].append([bodies.index(b),*get(p,"2f"),*get(p+112,"3f4x4f")])
            put(p+40,"B",j)

    def impact_filter():
        # A fresh sweep after the last conversion. Keep the actual four
        # new agents, including their initial support caches and managers.
        center = (seed%10*.0625,1.75,.125)
        end = (center[0],-.25 if seed%3==0 else -1.5,center[2])
        q = transform(0,seed*.047,seed%3)[4:8]
        put(m+0x60,"20f",*center,33.3125,*end,8,*q,*q,0,0,0,0)
        put(m+0xc0,"f",.75)
        put(m+0xe0,"8f",0,8*(end[1]-center[1]),0,0,0,0,0,0)
        native.call(0xc023c0,m+0x60,0,m+0x20,xmm1=33.4375)
        for j,b in enumerate(bodies):
            put(b+0x88,"f",.0625)
            if j:
                pos = (j*.125,0,0)
                put(b+0x1b0,"20f",*pos,33.3125,*pos,0,0,0,0,1,0,0,0,1,0,0,0,0)
                put(b+0x210,"f",.75)
        put(world+0x8040,"QII",world+0x8100,0,0x80000010)
        result = dict(state=state(m),collided=collide(10,.125),offers=[],copies=[],visits=[])
        n = get(world+0x8048,"I")[0]
        for j in range(n):
            p = world+0x8100+144*j
            a,b,mgr = get(p+16,"3Q")
            assert a==body and get(mgr+0xa0,"QQ")== (a,b)
            result["offers"].append([bodies.index(b),*get(p,"2f"),*get(p+112,"3f4x4f")])
            put(p+40,"B",j)
        # Deliberately duplicate records and add controls with identical
        # endpoints but a different manager. Label every slot independently.
        for j in range(n*2):
            source = (j+seed)%n
            p = world+0x8100+144*(n+j)
            u.mem_write(p,bytes(u.mem_read(world+0x8100+144*source,144)))
            put(p+40,"B",n+j)
            if j%2: put(p+32,"Q",world+0x8c00)
            result["copies"].append([source,bool(j%2)])
        put(world+0x8048,"I",3*n)
        if crossings: cross(result,center,end,q)
        for layer,quality,mode in ((4+2*(seed%2),9,seed//2%2),(0,2,seed//4%2)):
            if layer: native.call(0x107cae0,group,4,layer,0)
            put(body+0x4a,"B",quality)
            events.clear()
            native.call(0xb56fd0,world,body,mode,1,limit=500000)
            result["visits"].append(dict(layer=layer,quality=quality,mode=mode,events=events.copy(),
                                         after=support(),pending=pending()))
        put(world+0x8048,"I",0)
        native.call(0x107cae0,group,4,4,1)
        return result

    outer = None
    def watch(u,at,size,_):
        reg = u.reg_read
        if at in (base+0xaa2af0,base+0xaa2b50):
            u.reg_write(x.UC_X86_REG_RIP,STUB+8)
        elif at==base+0xb56fd0:
            if not get(world+0xf8,"I")[0]:
                assert reg(x.UC_X86_REG_RDX)==body
                events.append([19,reg(x.UC_X86_REG_R8B),reg(x.UC_X86_REG_R9B),
                               get(m+16,"B")[0],get(body+0x4a,"B")[0],get(body+10,"H")[0]-2])
        elif at==base+0xb6a420:
            events.append([1])
        elif at==base+0xb68560:
            events.append([2])
        elif at==base+0xb57117:
            events.append([3])
        elif at==base+0xb61784:
            events.append([4])
        elif at==base+0xc04200:
            p = reg(x.UC_X86_REG_RDX)
            for j in range(reg(x.UC_X86_REG_R8D)):
                a,b = get(p+16*j,"QQ")
                assert a==handles[0]
                events.append([6,handles.index(b)])
        elif at==base+0xb7b480:
            a,b = get(reg(x.UC_X86_REG_RDX),"QQ")
            assert a==handles[0]
            events.append([7,handles.index(b)])
        elif at in (base+0xc0589e,base+0xc0594a):
            entry = reg(x.UC_X86_REG_RBX)
            events.append([8 if at==base+0xc0589e else 9,*agent(entry)])
            if contacts and at==base+0xc0594a:
                events[-1].append(get(get(get(entry+8)[0]+0x68)[0]+4,"H")[0])
        elif at==base+0xc05c10:
            assert reg(x.UC_X86_REG_R8)==island
            events.append([10,*agent(reg(x.UC_X86_REG_RCX))])
        elif at==base+0x10d46d0:
            events.append([11,agent(reg(x.UC_X86_REG_RDX))[0],*pending()])
        elif at==base+0x10d4760:
            events.append([12,*pending()])
        elif at==base+0xb7db50:
            assert continuous and outer is not None
            a,b = get(reg(x.UC_X86_REG_RCX)+0xa0,"QQ")
            assert a==body
            events.append([18,bodies.index(b),get(clock.sim+72,"I")[0],get(reg(x.UC_X86_REG_R8)+19,"B")[0]])
        elif at==base+0xc0b130:
            assert reg(x.UC_X86_REG_R9D)==1
            events.append([13,*get(reg(x.UC_X86_REG_R8),"3I4x3I")])
        elif at==base+0xb7b4f0:
            a,b = get(reg(x.UC_X86_REG_RDX),"QQ")
            assert a==handles[0]
            events.append([14,handles.index(b)])
        elif at==world+0x2810:
            events.append([15,reg(x.UC_X86_REG_EDX)])
        elif at==base+0xb889c0:
            assert reg(x.UC_X86_REG_R9)==island
            put(reg(x.UC_X86_REG_RSP)+40,"QI",world+0x9000,0x4000)
            events.append([16])
        elif at==base+0xb838a0:
            events.append([17])
        elif at==base+0x10d574c:
            outer["passes"].append(dict(after=snapshot(),selection=get(world+0x3e5,"3B"),
                                        solved=support(),interval=get(inputs+96,"4f")))
        elif at==base+0xb6e1b0:
            assert not impacts()
        elif at==base+0x10d57f9:
            outer["passes"][-1]["published"] = support()
        elif at==base+0x10d57fe:
            outer["passes"][-1]["collided"] = support()
            if continuous: outer["passes"][-1]["pending"] = impacts()
        elif at in (base+0x10d6d90,base+0x10d70c0):
            outer["hits"].append(impact(reg(x.UC_X86_REG_R8)))
            if full: outer["responses"].append(dict(queries=[],tests=[],passes=0))
        elif at==world+0x2f00:
            assert get(reg(x.UC_X86_REG_RDX),"I")[0]==32768
            u.reg_write(x.UC_X86_REG_RAX,world+0xe000)
        elif at==base+0xc1ab60:
            if outer is not None and outer["responses"] and "after" not in outer["responses"][-1]:
                outer["responses"][-1]["passes"] += 1
        elif at==base+0x10d93b5:
            count = reg(x.UC_X86_REG_R9D)
            outer["responses"][-1]["tests"].append(dict(
                duration=struct.unpack("<f",struct.pack("<I",reg(x.UC_X86_REG_XMM0)&0xffffffff))[0],
                allowed=get(reg(x.UC_X86_REG_RDX)+16,"f")[0],speed=get(reg(x.UC_X86_REG_R8),f"{count}f")))
            if multiple:
                constraint = get(reg(x.UC_X86_REG_RDX))[0]
                outer["responses"][-1]["tests"][-1].update(
                    partner=bodies.index(get(constraint+0x30)[0]),reporting=bool(reg(x.UC_X86_REG_RDI)))
        elif at==base+0x10d93ba:
            slot = reg(x.UC_X86_REG_EAX)
            outer["responses"][-1]["tests"][-1]["slot"] = -1 if slot==0xffffffff else slot
        elif at==base+0x1107690:
            ptr,count = get(reg(x.UC_X86_REG_RDX),"QI")
            if multiple:
                reports = []
                for j in range(count):
                    constraint,point,prop = get(ptr+24*j,"3Q")
                    atom = get(constraint-16)[0]
                    slot = (point-atom-48)//32
                    assert 0<=slot<get(atom+4,"H")[0] and prop==point+32*get(atom+6,"H")[0]
                    reports.append([bodies.index(get(constraint+0x30)[0]),slot])
                outer["responses"][-1]["reports"] = reports
            else: assert count==1
            outer["responses"][-1]["failed"] = True
        elif at==base+0x10d76f1:
            assert reg(x.UC_X86_REG_R8D)==1
            outer["responses"][-1].update(refit=snapshot(),solved=support())
        elif at==base+0x10d76f6:
            outer["responses"][-1]["published"] = support()
        elif at==base+0x10d771e:
            outer["responses"][-1].update(after=support(),pending=impacts())
        elif at==base+0x10d6810:
            outer["rechecks"].append(dict(motion=snapshot(),links=[],interval=get(inputs+96,"4f")))
        elif at==base+0xc05d80:
            if outer is not None and outer["rechecks"] and "after" not in outer["rechecks"][-1]:
                outer["rechecks"][-1]["links"].append(agent(reg(x.UC_X86_REG_RCX))[0])
            if full and outer is not None and outer["responses"] and "after" not in outer["responses"][-1]:
                p = reg(x.UC_X86_REG_RDX)
                outer["responses"][-1]["queries"].append(dict(partner=agent(reg(x.UC_X86_REG_RCX))[0],
                    quality=(get(p+112)[0]-table-0x2750)//64,interval=get(p+96,"4f"),motion=snapshot()))
        elif at==base+0x10d4349:
            if outer["rechecks"] and "after" not in outer["rechecks"][-1]:
                outer["rechecks"][-1]["after"] = support()
        elif at in (base+0x104b238,base+0x104b27a):
            outer["clears"].append(at==base+0x104b27a)
        else:
            assert at==base+0xb4c373 and reg(x.UC_X86_REG_R8D)==320
            events.append([5])

    with ExitStack() as stack:
        u.mem_map(world,0x9000)
        stack.callback(u.mem_unmap,world,0x9000)
        for addr in (base+0x325a808,0x121090,STUB+32):
            stack.callback(u.mem_write,addr,bytes(u.mem_read(addr,8)))
        put(base+0x325a808,"Q",world+0x600)
        put(0x121090,"Q",STUB+8)
        stack.callback(u.reg_write,x.UC_X86_REG_GS_BASE,u.reg_read(x.UC_X86_REG_GS_BASE))
        u.reg_write(x.UC_X86_REG_GS_BASE,world+0x800)
        put(world+0x810,"Q",0x100000)
        if timed:
            from native_registration import listener, WorldClock
            registry,arena = stack.enter_context(listener(native))
            wrapper,tls = arena+0x10000,arena+0x30000
            u.reg_write(x.UC_X86_REG_GS_BASE,tls)
            put(tls+16,"Q",0x100000)
            put(tls+88,"Q",tls+256)
            put(tls+256,"Q",tls+512)
            put(tls+0x968,"I",23)
            native.call(0x104fa60,wrapper,registry)
            stack.callback(native.call,0xce0ed0,wrapper+0xc530)
            clock = WorldClock(native,stack,wrapper,world,get,integrate=True,simulation=world+0x8000)
            queue = world+0x2c00
            for r in (0x10d574c,0x10d57f9,0x10d57fe,0x104b238,0x104b27a):
                stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
            if continuous:
                for r in (0xb6e1b0,0xb7db50,0x10d6d90,0x10d6810,0xc05d80,0x10d4349):
                    stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
            if full:
                router = 0x121000
                for p,size in ((router+8,40),(router+0x68,8),(router+0x1000,0x4000)):
                    stack.callback(u.mem_write,p,bytes(u.mem_read(p,size)))
                put(router+8,"QQQQ",router+0x5000,16384,router+0x1000,router+0x5000)
                put(router+0x68,"Q",world+0x2f10)
                u.mem_write(world+0x2f00,b"\xc3")
                put(world+0x2f10,"Q",world+0x2f20)
                put(world+0x2f38,"QQ",world+0x2f00,STUB+8)
                put(clock.sim+96,"Q",world+0x2e00)
                put(world+0x2e00,"Q12xI",base+0x1a97f80,32768)
                u.mem_map(world+0xe000,32768)
                stack.callback(u.mem_unmap,world+0xe000,32768)
                for at in (world+0x2f00,*(base+r for r in (0x10d70c0,0x10d76f1,0x10d76f6,0x10d771e,
                                                          0xc1ab60,0x10d93b5,0x10d93ba,0x1107690))):
                    stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))
        locks = () if timed else (0xaa2af0,0xaa2b50)
        for r in (*locks,0xb56fd0,0xb6a420,0xb68560,0xb57117,0xb61784,0xb4c373):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        put(world+0xe8,"Q",queue)
        put(queue,"QIIQ",queue+0x80,0,0x80000008,world)
        put(world+0x88,"Q",sweep)
        put(sweep,"Q",sweep+8)
        put(sweep+8+0x98,"Q",STUB+8)
        if linked:
            from native_linear import dispatcher
            from native_sweep import sweep as axis_sweep
            table = dispatcher(native,stack)
            put(world+16,"Q",world+0x8000)
            put(world+0x8000,"Q16xQ",base+0x1a96198,world)
            put(island+32,"Q",world)
            put(world+0xb20,"Q",world)
            group, listeners, instance, factory, inputs = (world+j for j in (0x7000,0x7400,0x7600,0x7700,0x7800))
            put(world+0xa0,"Q",listeners)
            put(world+0xc8,"QQQ",inputs,group,table)
            put(inputs,"Q8xf",table,.05)
            put(listeners+8*9,"Q",instance)
            put(instance,"QQ",base+0x19f5e18,world)
            put(table+0x18,"Q",factory)
            put(factory,"Q8xQ",base+0x19f6140,world)
            native.call(0x107cbd0,group,limit=120000)
            put(group+0x10,"Q",base+0x1a82618)
            put(table+0x3500,"8f4H4B",.02,.1,9.81,150 if continuous else 30,3,4,5,6,1,3,4,5,1,0,0,0)
            native.call(0xb35320,table,table+0x3500)
            for r in (0xc04200,0xb7b480,0xc0589e,0xc0594a,0xc05c10):
                stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
            if predictive:
                for r in (0x10d46d0,0x10d4760,0xb7db50):
                    stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
            grid = [(v,)*3 for v in (8,8,134209536)]
            if crossings or solving:
                for i,v in enumerate(grid): put(inputs+48+16*i,"3f",*v)
                put(world+0x41c,"I",64)
                stack.callback(u.mem_write,base+0x325bb70,bytes(u.mem_read(base+0x325bb70,8)))
                put(base+0x325bb70,"Q",world+0x2900)
                put(world+0x2900,"Q",world+0x2a00)
                put(world+0x2a40,"Q",world+0x2810)
                u.mem_write(world+0x2810,b"\xb8\x01\x00\x00\x00\xc3")
                for addr in (base+0xc0b130,base+0xb7b4f0,world+0x2810):
                    stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=addr,end=addr))
            if solving:
                u.mem_map(world+0x9000,0x4000)
                stack.callback(u.mem_unmap,world+0x9000,0x4000)
                put(world+0x2a38,"Q",world+0x2810)
                put(world+0x288,"Q",world+0x2400)
                put(inputs+128,"Q",world+0x2600)
                put(world+0x2670,"f",1)
                for r in (0xb889c0,0xb838a0):
                    stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
            sweep = stack.enter_context(axis_sweep(native,[-8]*3+[8]*3,grid))
            put(world+0x88,"Q",sweep)
            for j,h in enumerate(handles):
                put(sweep+0x3000,"Qii",sweep+0x3010,0,64)
                put(sweep+0x200,"8f",j*.125-1,-1,-1,0,j*.125+1,1,1,0)
                native.call(0xc08250,sweep,h,sweep+0x200,sweep+0x3000)
            cursor = get(STUB+32)[0]
        for seed in range(cases):
            if solving and seed:
                # Reset only the reused sweep between independent worlds.
                for ptr in (sweep+0x3000,sweep+0x4000): put(ptr,"Qii",ptr+16,0,64)
                put(sweep+0x200,"8f",-1,-1,-1,0,1,1,1,0)
                put(native.stack+40,"QQ",sweep+0x3000,sweep+0x4000)
                put(sweep+0x2000,"Q",handles[0])
                native.call(0xc0a2f0,sweep,sweep+0x2000,sweep+0x200,1,limit=500000)
            u.mem_write(body,bytes(0x300))
            put(STUB+32,"Q",cursor if linked else native.machine_scratch)
            put(body+8,"HH4xQ",0x300,2,world)
            quality = 2 if contacts else 2+seed%(8 if linked else 5)
            put(body+0x4a,"B",quality)
            put(body+0x130,"Q",world+0x900)
            keyed = not contacts and seed%8==7
            put(m,"QHH4xB",base+(0x19eb528 if keyed else 0x19eb900),65535,1,4 if keyed else 3)
            if not keyed: put(m+0xd0,"4f",.125,.75,1.5,.25)
            put(m+0x132,"H",(0,0x3f00,0x3f80,0xbf80)[seed%4])
            if linked:
                native.call(0x107cae0,group,4,6,0)
                put(island+0x31,"BB",2,5)
                put(island+0x98,"HB5xQii",960,2,world+0x6000,0,8)
                put(world+0xb2c,"H",65535)
                if contacts:
                    uids = [1]+[(j+seed)%4+10 if seed%3==0 else 0x80000001 if (j+seed)%2 else 7
                                for j in range(4)]
                    put(island,"Q",base+0x19f5e38)
                    put(island+16,"4I",0,0,0,0)
                    put(island+0x28,"I",0)
                    put(body+0x100,"QHH",world+0x6800,0,4)
                    put(inputs+0x89,"B",seed%2)
                for j,b in enumerate(bodies):
                    shape = b+0x300
                    capsule = j==0 or not contacts and j%2==0
                    put(b+16,"Q",world)
                    put(b+32,"Q8xQ",shape,b+0x170)
                    put(b+64,"b3xIBbBxI",-32,j+1,1,-36,0 if j else quality,
                        0x20006 if j==4 else 0x20004 if j else 0x10004)
                    put(b+0x90,"QII",world+0x6100+j*128,0,8)
                    put(shape,"Q16xI4xf",base+(0x19e7248 if capsule else 0x19e6e00),5 if capsule else 4,.125)
                    put(shape+0x30,"3f4x3f",.25,.25,.5,-.25,-.25,-.5)
                    if contacts:
                        put(b+0xd4,"2f",.5,.25)
                        put(b+0xfe,"H",2)
                        put(b+0x13c,"I",uids[j])
                        if j:
                            put(b+0x110,"QII",b+0x400,0,1)
                            put(b+0x150,"Q",base+0x19eb738)
                    if j:
                        put(b+0x130,"Q",world+0xb00)
                        put(b+0x160,"B",5)
                        put(b+0x170,"16f",1,0,0,0,0,1,0,0,0,0,1,0,j*.125,0,0,0)
            rows = []
            for i,kind in enumerate((1,4,4,1,3,4,1,4,3)):
                k = seed*11+i
                selection = (k%4,(k//5)%2,(k*7)%16)
                put(world+0x3e5,"3B",*selection)
                put(m+17,"BHH",(0,3,7,9,15,255)[k%6],(29*k)%65536,(71*k)%65536)
                q = transform(0,k*.037,k%3)[4:8]
                put(m+0x50,"24f",k*.01,.5,2,0,1,2,-3,33,k*.01,1,2,60,0,0,0,1,*q,.2,-.25,.875,0)
                if contacts:
                    center = (.125+.03125*(seed%9),.48+.03125*(seed%7)+i*.00390625,.125)
                    put(m+0x50,"24f",*center,0,*center,33,*center,32,*q,*q,0,0,0,0)
                native.call(0xaa3f40,m+0x20,m+0x90)
                put(m+0xb0,"4f",.25,.75,.03*k,.5)
                if contacts: put(m+0xb0,"4f",0,0,0,0)
                put(m+0xc0,"f3H3B",.5+i,0x3e00,0x3d00+i,0x3f80,k%256,k*3%256,k%4)
                put(m+0xe0,"8f",k*.1,i,-3,0,.4,.3,-k*.05,0)
                put(m+0x100,"8fII",k,2,3,4,5,6,k+.5,8,0xabcdef00+k,0x85432100+k)
                if solving and i==8:
                    put(m+17,"B",255)
                    put(m+0xc0,"f3H3B",.875,0x3e00,0x3d00,0x3f80,128,96,0)
                    put(m+0xe0,"8f",.25,-.375,.5,0,.125,.25,-.5,0)
                events = []
                if linked and i==0:
                    native.call(0xb56fd0,world,body,0,1,limit=500000)
                    native.call(0x107cae0,group,4,6,1)
                    if contacts:
                        first = collide(0)
                    elif seed//8%2:
                        put(body+0x4a,"B",9)
                        native.call(0xb56fd0,world,body,seed//16%2,seed//32%2,limit=500000)
                initial = events
                locked = bool((seed+i)%2)
                extra = not contacts and locked and kind==4 and seed%3!=0
                mode = (seed//2+i)%2
                before = snapshot()
                events = []
                put(world+0xf8,"I",int(locked))
                native.call(0xb4d3f0,body,kind,1,mode,limit=500000)
                if locked:
                    if extra:
                        put(body+0x4a,"B",9)
                        native.call(0xb56fd0,world,body,0,1)
                    put(world+0xf8,"I",0)
                    native.call(0xb5c3e0,world,limit=500000)
                assert get(body+10,"H")== (2,) and not any(get(world+0xf0,"3I"))
                rows.append(dict(before=before,kind=kind,mode=mode,selection=selection,locked=locked,
                                  extra=extra,events=events,after=snapshot()))
                if linked:
                    if not i: rows[-1].update(initial=initial,quality=quality,change=not contacts and bool(seed//8%2),
                                              refresh=[seed//16%2,seed//32%2])
                    if contacts:
                        if not i: rows[-1].update(first=first,fast=bool(seed%2),uids=uids,gsk=get(table+0x2794,"3f"))
                        rows[-1].update(converted=support(),collided=collide(i+1))
                    links,n = get(body+0x90,"QI")
                    track = get(get(island+0xa0)[0])[0] if n else 0
                    assert not n or get(island+0x98,"H")[0]==160*n
                    slots = []
                    for j in range(n):
                        p,other = get(links+j*16,"QQ")
                        assert get(p+4,"HH")== (j,0) and get(other+0x70)[0] and get(get(other+0x70)[0])[0]==p
                        assert (p-track)%160==0 and 0<=(p-track)//160<n
                        slots.append([*agent(p),(p-track)//160])
                    rows[-1].update(links=slots,flags=get(island+0x31,"B")[0])
            if contacts:
                events = []
                if solving: rows[-1]["solve"] = integrate()
                events.clear()
                if full and get(body+0x4a,"B")[0]==9:
                    native.call(0x107cae0,group,4,6,0)
                    rows[-1]["disable"] = 6
                    if multiple: native.call(0x107cae0,group,4,4,0)
                put(world+0xf8,"I",1)
                put(body+0x4a,"B",9)
                native.call(0xb56fd0,world,body,0,1)
                put(world+0xf8,"I",0)
                native.call(0xb5c3e0,world,limit=500000)
                rows[-1].update(replace=events,replaced=support())
                if continuous: assert not impacts()
                if full: native.call(0x107cae0,group,4,4,1)
                if predictive:
                    events = []
                    rows[-1]["cast"] = impact_filter()
            yield rows


def hard_drive(native, locked=False, rigid=False, queued=False, live=False, timed=False):
    """AC6FB0: missing powered assignments and sparse explicit targets."""
    from native_capture import game_units
    from native_machine import STUB
    from native_ragdoll import commands, sample
    from native_rigid import motion_state
    from native_movement import bits
    u, base, put = native.u, native.base, native.movement.put
    driver = 0x1f40000
    instance, character, setup, source, rig, mapper, pairs, indices, world, output = (
        driver+j for j in (0x100, 0x200, 0x300, 0x400, 0x500, 0x600, 0x700, 0x800, 0x1000, 0x2000))
    bodies = [driver+0x3000+0x300*j for j in range(4)]
    joints = [driver+0x4000+0x300*j for j in range(3)]

    def get(p, fmt="Q"):
        return struct.unpack("<"+fmt, u.mem_read(p, struct.calcsize("<"+fmt)))

    def segment(start,end):
        u.emu_start(base+start,base+end,count=50000)
        assert u.reg_read(x.UC_X86_REG_RIP)==base+end

    def integrate():
        # One positive substep. Keep the rounded interval distinct from
        # AC6FB0's delta; use the same gravity product and selection update.
        u.reg_write(x.UC_X86_REG_RSP,native.stack-0x88)
        u.reg_write(x.UC_X86_REG_RBX,sim)
        u.reg_write(x.UC_X86_REG_XMM6,bits(dt))
        segment(0xb6cdfc,0xb6ce46)
        step = get(native.stack-0x68,"4f")
        put(sim+0x28,"f",step[1])
        put(world+0x2b0,"4f",*step)
        for reg,value in ((x.UC_X86_REG_R15,world+0x2b0),(x.UC_X86_REG_RAX,world),
                          (x.UC_X86_REG_RCX,world+0x2c0),(x.UC_X86_REG_RBX,island),(x.UC_X86_REG_RSI,world)):
            u.reg_write(reg,value)
        segment(0xb6e261,0xb6e273)
        u.reg_write(x.UC_X86_REG_RCX,world)
        segment(0xb6e384,0xb6e3d7)
        segment(0xb6e57d,0xb6e5aa)
        capture(step)

    def capture(step):
        row.update(times=step[:2],minimum=u.reg_read(x.UC_X86_REG_EAX),selection=get(world+0x3e5,"3B"),
                   states=[motion_state(get,b+0x150) for b in bodies],
                   converted=[(*get(b+0x160,"B"),*get(b+0x4a,"B"),*get(b+0x220,"4f"),
                               *get(b+0x282,"H"),*get(b+0x280,"H")) for b in bodies])

    def marker(u,at,size,_):
        # Supply one sampled hard-drive pose for the entire frame. Redirect
        # the pre-step listener, then drain before integration. On a zero
        # callback AC7061 still runs but C4 is clear and no setters run.
        nonlocal row
        reg = u.reg_read
        if at==base+0xbc9810:
            dt = clock.visits[-1][1]
            assert not get(world+0xf8,"I")[0]
            row = dict(dt=dt,commands=[],operations=[],changes=[],drain=[])
            if dt: frame["passes"].append(row)
            else: row["before"] = [motion_state(get,b+0x150) for b in bodies]
            put(world+0xf8,"I",1)
            sp = reg(x.UC_X86_REG_RSP)-0x30
            put(sp,"Q",after)
            for r,value in ((x.UC_X86_REG_RSP,sp),(x.UC_X86_REG_RCX,driver),(x.UC_X86_REG_XMM1,bits(dt)),
                            (x.UC_X86_REG_R8,setup),(x.UC_X86_REG_R9,output),(x.UC_X86_REG_RIP,base+0xac6fb0)):
                u.reg_write(r,value)
        elif at==after:
            row.update(qualities=[get(b+0x4a,"B")[0] for b in bodies],
                       velocities=[get(b+0x230,"3f4x3f") for b in bodies])
            assert get(queue+8,"I")[0]==len(row["operations"])==get(world+0xf0,"I")[0]
            if not row["dt"]:
                assert not row["commands"] and not row["operations"] and not row["changes"]
                assert row["before"]==[motion_state(get,b+0x150) for b in bodies]
            put(world+0xf8,"I",0)
            u.reg_write(x.UC_X86_REG_RSP,reg(x.UC_X86_REG_RSP)+0x28)
            u.reg_write(x.UC_X86_REG_RCX,world)
            u.reg_write(x.UC_X86_REG_RIP,base+0xb5c3e0)
        elif at==base+0xb6e5aa:
            assert not get(queue+8,"I")[0] and all(get(b+10,"H")[0]==2 for b in bodies)
            capture(get(world+0x2b0,"4f"))
        elif at==base+0x104b173:
            for j,b in enumerate(bodies):
                ref = world+0x5000+256*j
                layer = frame["layers"][j]
                put(b+24,"Q",ref if layer is not None else 0)
                put(ref+16,"Q",ref+32)
                put(ref+0x6c,"I",layer or 0)
        else:
            frame["clears"].append([bodies.index(reg(x.UC_X86_REG_RCX)),int(at==base+0x104b27a)])

    def watch(u, at, size, _):
        if queued and at in (base+0xaa2af0,base+0xaa2b50):
            u.reg_write(x.UC_X86_REG_RIP,STUB+8)
            return
        if queued and at in (base+0xb4d3f0,base+0xb56fd0):
            if get(world+0xf8,"I")[0]: return
            reg = u.reg_read
            if at==base+0xb4d3f0:
                body = reg(x.UC_X86_REG_RCX)
                op = [4,bodies.index(body),reg(x.UC_X86_REG_DL),reg(x.UC_X86_REG_R8B),reg(x.UC_X86_REG_R9B)]
            else:
                assert reg(x.UC_X86_REG_RCX)==world
                body = reg(x.UC_X86_REG_RDX)
                op = [19,bodies.index(body),reg(x.UC_X86_REG_R8B),reg(x.UC_X86_REG_R9B),0]
            row["drain"].append([*op,get(body+10,"H")[0]-2,get(body+0x4a,"B")[0],*get(body+0x230,"3f4x3f")])
            if not live: u.reg_write(x.UC_X86_REG_RIP,STUB+8)
            return
        if at == base+0xb5c280:
            assert u.reg_read(x.UC_X86_REG_RCX) == world
            op, body, kind, a, b = get(u.reg_read(x.UC_X86_REG_RDX), "B7xQ3B")
            assert (op == 4 and (a, b) == (1, 0)) or (op, kind, a) == (19, 0, 1)
            row["operations"].append((op, bodies.index(body), kind))
            if not queued: u.reg_write(x.UC_X86_REG_RIP, STUB+8)
            return
        if at == base+0xb64290:
            row["changes"].append((joints.index(u.reg_read(x.UC_X86_REG_RCX)), u.reg_read(x.UC_X86_REG_DL)))
            u.reg_write(x.UC_X86_REG_RIP, STUB+8)
            return
        assert at == base+0xb9a9c0, "Unexpected body conversion"
        command = [bodies.index(u.reg_read(x.UC_X86_REG_R9)),
                   get(u.reg_read(x.UC_X86_REG_RCX), "3f"), get(u.reg_read(x.UC_X86_REG_RDX), "4f")]
        if locked:
            command.append(u.reg_read(x.UC_X86_REG_EBX))
        row["commands"].append(command)

    with ExitStack() as stack:
        stack.enter_context(game_units(native))
        u.mem_map(driver, 0x5000)
        stack.callback(u.mem_unmap, driver, 0x5000)
        if timed:
            assert live
            from native_registration import listener, WorldClock
            registry,arena = stack.enter_context(listener(native))
            wrapper,world = arena+0x10000,arena+0x20000
        if locked:
            stack.callback(u.reg_write, x.UC_X86_REG_GS_BASE, u.reg_read(x.UC_X86_REG_GS_BASE))
            u.reg_write(x.UC_X86_REG_GS_BASE, world+0x800)
            put(world+0x810, "Q", 0x100000)
            put(world+0xf8, "I", 1)
            put(driver+0x58, "Q", world+0x200)
        for r in ((0xb5c280, 0xb64290, 0xb9a9c0) if locked else (0xb4d3f0, 0xb9a9c0)):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, watch, begin=base+r, end=base+r))
        if queued:
            assert locked and not rigid
            for addr in (base+0x325a808,0x121090):
                stack.callback(u.mem_write,addr,bytes(u.mem_read(addr,8)))
            put(base+0x325a808,"Q",world+0x600)
            put(0x121090,"Q",STUB+8)
            queue = world+0x400
            put(world+0xe8,"Q",queue)
            put(queue,"QIIQ",queue+0x80,0,0x80000008,world)
            for b in bodies: put(b+8,"HH",0x300,2)
            for r in (0xaa2af0,0xaa2b50,0xb4d3f0,0xb56fd0):
                stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        if live:
            assert queued
            stack.callback(u.mem_write,STUB+32,bytes(u.mem_read(STUB+32,8)))
            for lo,hi in ((0xb6cdb0,0xb6cee0),(0xb6e240,0xb6e600)):
                u.ctl_remove_cache(base+lo,base+hi)
                stack.callback(u.ctl_remove_cache,base+lo,base+hi)
            sim,island,sweep = world+0x900,world+0xa00,world+0xb00
            put(world+0x88,"Q",sweep)
            put(sweep,"Q",sweep+8)
            put(sweep+8+0x98,"Q",STUB+8)
            put(island+0x32,"B",4)
            put(island+0x60,"QI",indices,4)
            put(world+0x20,"4f",.1,-.125,-9.81,0)
            put(world+0x334,"ffHH",.125,.25,0x3e00,0x3e00)
            if timed:
                tls = arena+0x30000
                u.reg_write(x.UC_X86_REG_GS_BASE,tls)
                put(tls+16,"Q",0x100000)
                put(tls+88,"Q",tls+256)
                put(tls+256,"Q",tls+512)
                put(tls+0x968,"I",23)
                native.call(0x104fa60,wrapper,registry)
                stack.callback(native.call,0xce0ed0,wrapper+0xc530)
                clock = WorldClock(native,stack,wrapper,world,get,integrate=True)
                clock.free_islands(stack,[island])
                put(world+0xf8,"I",0)
                after = world+0x5500
                u.mem_write(after,b"\xc3")
                for at in (after,*(base+r for r in (0xbc9810,0xb6e5aa,0x104b173,0x104b238,0x104b27a))):
                    stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,marker,begin=at,end=at))
        put(driver+0x80, "QQ", character, instance)
        put(character+0x50, "Q", setup)
        put(character+0x88, "Q", setup+0x80)
        put(setup+0x20, "Q8xQ", source, mapper)
        put(instance+0x10, "QI4xQI4xQI4xQ", indices, 4, indices+32, 0, indices+64, 4, rig)
        put(indices, "4Q", *bodies)
        put(indices+64, "4i", 0, 1, 2, 3)
        if locked or rigid:
            put(instance+0x28, "I", 3)
            put(indices+32, "3Q", *joints)
            for j, c in enumerate(joints):
                put(c+0x10, "QQ", world, c+0x100)
                put(c+0x28, "QQ", bodies[j+1], bodies[j])
                put(c+0x80, "H", 30)
                put(c+0x100, "Q", base+0x19f33d8)
        put(mapper+16, "QQQI", source, rig, pairs, 3)
        put(mapper+64, "QI", indices+80, 1)
        put(indices+80, "h", 3)
        put(mapper+128, "B", 1)
        for j in range(3):
            put(pairs+64*j, "hh12x12f", j, j, *transform(j*.6, .35*j, j))
        for i, (s, parents) in enumerate(((source, [-1, 0, 1]), (rig, [-1, 0, 0, 2]))):
            p = indices+128+i*0x200
            put(s+24, "QIIQIIQI", p, len(parents), len(parents), p+32, len(parents), len(parents),
                p+128, len(parents))
            put(p, f"{len(parents)}h", *parents)
            for j in range(len(parents)):
                put(p+128+48*j, "12f", *transform(.23*j, .11*j, j%3))
        spec = dict(parents=[-1, 0, 1], target=[-1, 0, 0, 2], locks=[0]*4, keep=True, chains=[], missing=[3],
                    pairs=[(j,j,get(pairs+64*j+16, "12f")) for j in range(3)],
                    reference=[get(indices+0x300+48*j, "12f") for j in range(4)])
        if locked:
            spec["locks"] = [0, 1, 0, 1]
            for j, value in enumerate(spec["locks"]):
                put(indices+0x2a8+16*j, "B", value)
        put(output, "Q", output+16)
        put(world+0x32, "B", 4)
        if rigid == "reactivate":
            from native_rigid import reactivate
            yield from reactivate(native, driver, instance, character, setup, world, output, bodies, spec, get, stack)
            return
        if rigid:
            from native_rigid import drive
            row = {} if locked else None
            yield from drive(native, driver, instance, setup, indices, world, output, bodies, joints, spec, get, stack, row)
            return
        for i in range(512):
            assigned = [j for j in range(4) if (i%15+1) & (1 << j)]
            explicit = [j for j in range(4) if (i//7)%16 & (1 << j)]
            protected = i//3%6
            group = [commands(4, 1)[1] | dict(indices=assigned)]
            if locked:
                group[0]["values"][0] = 0
            if explicit or i%2:
                group.append(dict(kind="key", enable=True, indices=[i%4],
                                  targets=[[j, True, *transform(i*.01+j, .12*i, j%3)[:8]] for j in explicit]))
            u.mem_write(output+16, sample(native, 4, group, raw=True))
            if live:
                # sample resets the track allocator each time. Keep saved
                # dynamic motions beyond that temporary output.
                if i%32==0: cursor = native.machine_scratch+0x10000
                assert get(STUB+32,"Q")[0] <= native.machine_scratch+0x10000
                put(STUB+32,"Q",cursor)
            p = output+16
            root, local = [p+get(p+20+j*16, "h")[0] for j in (0, 2)]
            put(root, "12f", *transform(i*.18, -.07*i, i%3))
            for j in range(3):
                put(local+48*j, "12f", *transform(i*.03+j, j*.16+i*.005, j))
            scale = (.5, 1, 1.25, 2)[i%4]
            put(setup+0xa0, "f", scale)
            if not timed or i%32==0:
                put(driver+0xc4, "8B", 0, 0, 1, 0, 0, 0, 0, 0)
            table = world+(0xd00 if live else 256)
            put(driver+0x70, "QII", table, int(protected < 4), 7)
            u.mem_write(table, b"\xff"*128)
            if protected < 4:
                b = bodies[protected]
                put(table+16*((b >> 4)*0x9e3779b1 & 7), "QQ", b, 1)
            dt = (.03125, .02, .016)[i%3]
            row = dict(group=group, protected=protected, dt=dt, scale=scale, root=get(root, "12f"),
                       locals=[get(local+48*j, "12f") for j in range(3)], sweeps=[], commands=[])
            if not i:
                row["mapper"] = spec
            count = 4
            if locked:
                count = 4 if live else 4-i//32%3
                put(instance+0x18, "I", count)
                put(instance+0x28, "I", 0 if live else count-1)
                mapping = [(j+i)%count if (j+i//4)%6 else -1 for j in range(4)]
                if i%7 == 0:
                    mapping[3] = mapping[0]
                put(indices+64, "4i", *mapping)
                mask = i//5%16
                put(world+0x200, "I", mask)
                row.update(mapping=mapping, mask=mask, kinds=[], operations=[], changes=[], links=[])
                for j, c in enumerate([] if live else joints[:count-1]):
                    enabled = (i//8+j)%2
                    put(c+0x20, "Q", 0 if enabled else c+0x80)
                    row["links"].append((j+1, j, enabled))
            if live and i%32==0:
                put(sim+0x28,"f",(0,33,1024,.125)[i//32%4])
                put(world+0x3e5,"3B",0,0,0)
                row["initial"] = []
                for j,b in enumerate(bodies):
                    u.mem_write(b+0x150,bytes(0x140))
                    put(b+16,"Q",world)
                    put(b+0x130,"Q",island)
                    put(b+0x4a,"B",3)
                    put(b+0x150,"QHH4xBB",base+0x19eb900,65535,1,3,(i//32+j)%16)
                    put(b+0x1c0,"4f",j,i*.02,-.3,0)
                    put(b+0x1e0,"8f",*transform(0,.029*i,j%3)[4:8],.25,.1*j,.01,0)
                    native.call(0xaa3f40,b+0x170,b+0x1e0)
                    put(b+0x210,"f3H3B",.5,0x3e00,0x3d00,0x3f80,128,112,0)
                    put(b+0x220,"4f",.125,.75,1.5,.25)
                    put(b+0x282,"H",0x3f00)
                    row["initial"].append(motion_state(get,b+0x150))
                row["limits"] = [get(base+0x19ba8c0+4*j,"f")[0] for j in (128,112)]
            for j, b in enumerate(bodies[:count]):
                if live:
                    row["kinds"].append(get(b+0x160,"B")[0])
                    row["sweeps"].append(get(b+0x1c0,"3f20x7f"))
                    continue
                keyed = j not in assigned or j in explicit
                if locked:
                    keyed = bool((i//2) & (1 << j))
                    row["kinds"].append(4 if keyed else 1)
                    put(b+0x4a, "B", 3)
                put(b+16, "Q", world)
                put(b+0x130, "Q", world)
                put(b+0x150, "Q", base+(0x19eb528 if keyed else 0x19eb900))
                put(b+0x160, "B", 4 if keyed else 1)
                put(b+0x1c0, "4f", j, i*.02, -.3, 0)
                put(b+0x1e0, "8f", *transform(0, .029*i, j%3)[4:8], .25, .1*j, .01, 0)
                put(b+0x230, "8f", *([0]*8))
                row["sweeps"].append(get(b+0x1c0, "3f20x7f"))
            if timed:
                if i%32==0:
                    start = (0,33,1024,.125)[i//32%4]
                    tolerance = (0,.0001,.00390625)[i//32%3]
                    clock.start(i//32%2,start,start,tolerance)
                    row.update(start=start,tolerance=tolerance)
                frame = row
                for key in ("commands","changes","operations","links","kinds","sweeps","dt"):
                    del frame[key]
                frame.update(passes=[],clears=[],layers=[(None,8,32,33,9,0x120,0x81)[(i+3*j)%7] for j in range(4)])
                frame["timing"] = clock.run((.004,.03125,.055,.0078125)[i%4],(.016,1/60,.03125)[i//32%3])
                frame["flags"] = get(driver+0xc7,"5B")
                frame["final"] = [motion_state(get,b+0x150) for b in bodies]
                for b in bodies: put(b+24,"Q",0)
                cursor = get(STUB+32,"Q")[0]
                assert len(frame["passes"])==len(frame["timing"]["steps"])
                yield frame
                continue
            native.call(0xac6fb0, driver, r8=setup, r9=output, xmm1=dt, limit=500000)
            if locked:
                row["qualities"] = [get(b+0x4a, "B")[0] for b in bodies[:count]]
                assert row["kinds"] == [get(b+0x160, "B")[0] for b in bodies[:count]]
            row.update(velocities=[get(b+0x230, "3f4x3f") for b in bodies[:count]], flags=get(driver+0xc7, "5B"))
            if queued:
                row["drain"] = []
                assert get(queue+8,"I")[0]==len(row["operations"])==get(world+0xf0,"I")[0]
                # The protected map at world+100 is dead after AC6FB0.
                put(world+0x110,"I",0)
                put(world+0xf8,"I",0)
                native.call(0xb5c3e0,world)
                assert not get(queue+8,"I")[0] and all(get(b+10,"H")[0]==2 for b in bodies)
                if live:
                    integrate()
                    cursor = get(STUB+32,"Q")[0]
                put(world+0xf8,"I",1)
            yield row


def keyframes(native):
    """B9A9C0 with real motion setters and an already active island."""
    u, base, put = native.u, native.base, native.movement.put
    body = 0x1f40000
    target, island = body+0x400, body+0x500

    def get(p, count):
        return struct.unpack(f"<{count}f", u.mem_read(p, count*4))

    u.mem_map(body, 4096)
    try:
        put(body+0x130, "Q", island)
        put(island+0x32, "B", 4)
        put(body+0x150, "Q", base+0x19eb528)
        put(body+0x160, "B", 4)
        for i in range(4096):
            angle = (i%179-89)*.039
            start = transform(0, angle, i%3)
            end = transform(0, .071*(i%97), (i+1)%3, (-1)**i)
            if i%5 == 0:
                delta = (0, math.pi, 1e-8, .0001, .001, -.003, -.9)[i//5%7]
                end = transform(0, angle+delta, i%3, (-1)**i)
            put(body+0x1c0, "4f", (i%30-15)*.37, i*.013, -.75, 4)
            put(body+0x1e0, "4f", *start[4:8])
            put(body+0x1f0, "4f", .1*(i%7), -.125, (i%19)*.024, 0)
            put(target, "8f", i*.017, (i%37-18)*.4, .25, 0, *end[4:8])
            inverse = (60, 32, 0, .125, 17.75)[i//7%5]
            row = dict(center=get(body+0x1c0, 3), rotation=get(body+0x1e0, 4),
                       offset=get(body+0x1f0, 3), target=get(target, 8), inverse=inverse)
            native.call(0xb9a9c0, target, target+16, r9=body, xmm2=inverse)
            yield dict(**row, linear=get(body+0x230, 3), angular=get(body+0x240, 3))
    finally:
        u.mem_unmap(body, 4096)


def hinges(native):
    """BF07E0: two joint frames, full local rotation and signed twist."""
    u, base, put = native.u, native.base, native.movement.put
    instance = 0x1f40000
    rig, joint, data, pose = (instance+i for i in (0x100, 0x200, 0x300, 0x500))

    def get(p, count=4):
        return struct.unpack(f"<{count}f", u.mem_read(p, count*4))

    def watch(u, at, size, _):
        if at == base+0xaa4d50:
            row["relative"] = get(u.reg_read(x.UC_X86_REG_RCX))
        elif at == base+0xaa4d8f:
            row["swing"] = get(u.reg_read(x.UC_X86_REG_RBX))
        else:
            row["branch"] = at-base

    with ExitStack() as stack:
        u.mem_map(instance, 4096)
        stack.callback(u.mem_unmap, instance, 4096)
        for r in (0xaa4d50, 0xaa4d8f, 0xaa4b15, 0xaa4b40, 0xaa4c40):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, watch, begin=base+r, end=base+r))
        put(instance+0x20, "QI4xQI4xQ", rig+64, 1, rig+80, 2, rig)
        put(rig+48, "I", 2)
        put(rig+64, "Q", joint)
        put(rig+80, "2i", 0, 1)
        put(joint+24, "Q", data)
        put(data, "Q", base+0x19f2d88)
        for i in range(4096):
            angle = (i%511-255)*.024
            a, b = (.071*i, -.13*i) if i%4 else (0, 0)
            for j, value in enumerate((a, b)):
                put(pose, "12f", *transform(0, value, (i//7+j)%3))
                native.call(0xaa8260, pose, data+0x30+64*j)
            if i%4 == 0:
                # Straddle both AA4A50 swing thresholds.
                angle = [0, .0447, .0448, math.pi-.0447, math.pi-.0448, math.pi, -math.pi, angle][i//4%8]
            put(pose+48, "12f", *transform(0, angle, i%3, (-1)**(i//5)))
            put(data+0xc2, "B", 1)
            row = dict(first=get(data+0x30, 12), second=get(data+0x70, 12), rotation=get(pose+64))
            native.call(0xbf07e0, instance, pose)
            row["angle"] = get(data+0xcc, 1)[0]
            yield row


def motors(native):
    u, base, put = native.u, native.base, native.movement.put
    driver = 0x1f40000
    instance, skeleton, mapping, slots, palette, ids, weights = (
        driver+i for i in (0x100, 0x200, 0x300, 0x400, 0x500, 0x600, 0x700))
    count = 12

    def get(p, fmt):
        return struct.unpack("<"+fmt, u.mem_read(p, struct.calcsize("<"+fmt)))

    def observe(u, at, size, _):
        if at == base+0xac9310:
            p = u.reg_read(x.UC_X86_REG_RDX)
            row["writes"].append(index.get(p, -1))
        else:
            row["changes"].append((constraints.index(u.reg_read(x.UC_X86_REG_RDX)), u.reg_read(x.UC_X86_REG_R8B)))

    with ExitStack() as stack:
        u.mem_map(driver, 0x10000)
        stack.callback(u.mem_unmap, driver, 0x10000)
        for r in (0xac9310, 0xb65880, 0xb64c60):
            stack.callback(u.hook_del, u.hook_add(UC_HOOK_CODE, observe, begin=base+r, end=base+r))
        put(driver+0x88, "Q", instance)
        put(instance+0x20, "QI4xQI4xQ", slots, count, mapping, count+3, skeleton)
        put(skeleton+0x30, "I", count+3)
        constraints = [driver+0x1000+i*0x500 for i in range(count)]
        for seed in range(48):
            index, layout = {}, []
            order = [-1, 0]+[1+(seed+j*5)%count for j in range(count)]+[1+seed%count]
            put(mapping, f"{len(order)}i", *order)
            for i, c in enumerate(constraints):
                k = i+seed
                rag = k%2
                data, runtime = c+0x100, c+0x400
                present = k%11 != 0
                put(slots+8*i, "Q", c if present else 0)
                put(c+0x10, "QQ", driver if k%7 else 0, data)
                put(data, "Q", base+(0x19f33d8 if rag else 0x19f2d88))
                put(data+0xc2, "B", k//2%2)
                put(data+(0x122 if rag else 0xda), "B", k//3%2)
                put(c+0x60, "Q", c+0x80 if k%5 else 0)
                put(c+0xb0, "Q", runtime if k%4 else 0)
                types = []
                for j in range(3 if rag else 1):
                    motor = c+0x300+64*j
                    kind = (1, 1, 0, 2, 1)[(k+j)%5]
                    types.append(kind)
                    put(data+(0x100 if rag else 0xd0)+8*j, "Q", motor if kind else 0)
                    put(motor+0x10, "B", kind)
                    put(motor+0x18, "6f", -10, 10, .25, 1, 2, .5)
                    index[motor] = i*3+j
                layout.append(dict(types=types, live=bool(present and k%7), runtime=bool(k%5 and k%4),
                                   enabled=k//2%2, friction=k//3%2))
            for step in range(12):
                for j in range(4):
                    put(palette+32*j, "5f", (0, 13.1, -6.3, 45)[j], .11*j, .6, 2+step*.1, .2)
                for j in range(len(order)):
                    k = step+seed+j
                    put(ids+4*j, "i", k%5-1)
                    put(weights+4*j, "f", (0, .125, 1, .8, -.3, 1.2)[(k+j)%6])
                for c in constraints:
                    u.mem_write(c+0x400, b"\x7f"*64)
                row = dict(ids=get(ids, "15i"), weights=get(weights, "15f"), changes=[], writes=[],
                           palette=[get(palette+32*j, "5f") for j in range(4)])
                if not step:
                    row.update(order=order, layout=layout)
                native.call(0xac90e0, driver, palette, ids, weights)
                row["count"] = u.reg_read(x.UC_X86_REG_EAX)
                row["result"] = []
                for c, spec in zip(constraints, layout):
                    rag = len(spec["types"]) == 3
                    cleared = bytes(u.mem_read(c+0x400, 64)).count(0)
                    assert bytes(u.mem_read(c+0x400, 64)) == bytes(cleared)+b"\x7f"*(64-cleared)
                    row["result"].append([get(c+0x1c2, "B")[0], get(c+(0x222 if rag else 0x1da), "B")[0],
                                          cleared, [get(c+0x318+64*j, "6f") for j in range(len(spec["types"]))]])
                yield row
