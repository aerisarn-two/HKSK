"""Serial AE operation 13, active-island absorption and agent migration."""
from contextlib import ExitStack
import random
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_machine import STUB


def merges(native, cases=128, scheduling=False, operations=False):
    """Supply active islands, counted bodies, constraint headers and
    type-2 track entries. Run the real queue, sort, drain and destructor."""
    u, base, put = native.u, native.base, native.movement.put
    world = 0x2100000
    queue = world+0x1000
    simulation, callback, budget = world+0x900,world+0x980,world+0xa00

    def get(ptr, fmt="Q"):
        return struct.unpack("<"+fmt, u.mem_read(ptr, struct.calcsize("<"+fmt)))

    def operation(u,at,size,_):
        nonlocal follow
        reg = u.reg_read
        depth = get(world+0x110,"I")[0]
        if not depth: return
        if at==base+0xb7fb10:
            ptr = reg(x.UC_X86_REG_RSI)
            body = get(ptr)[0]
            assert not get(queue+8,"I")[0] and not get(queue+32,"I")[0]
            seen.append([get(ptr-8,"B")[0],index[body],depth,get(body+10,"H")[0]-2,
                         get(owner(index[body])+44,"H")[0],len(visits)])
            return
        if at==base+0xb80126:
            body = reg(x.UC_X86_REG_RCX)
            released.append([index[body],depth,get(body+10,"H")[0]-2])
            return
        body = reg(x.UC_X86_REG_RCX)
        if at==base+0xb4d3f0:
            item = [4,index[body],reg(x.UC_X86_REG_DL),reg(x.UC_X86_REG_R8B),reg(x.UC_X86_REG_R9B)]
        elif at==base+0xb56fd0:
            assert body==world
            item = [19,index[reg(x.UC_X86_REG_RDX)],reg(x.UC_X86_REG_R8B),reg(x.UC_X86_REG_R9B)]
        else:
            item = [23,index[body]]
        delivered.append(item)
        # Supply terminal handlers. Some issue another request before
        # returning. Use the actual enqueue path and recursive B80139.
        if follow < len(children):
            kind,j,*args = children[follow]
            ptr = world+0xc00
            put(ptr,"B7xQ"+"B"*len(args),kind,bodies[j],*args)
            u.reg_write(x.UC_X86_REG_RCX,world)
            u.reg_write(x.UC_X86_REG_RDX,ptr)
            u.reg_write(x.UC_X86_REG_RIP,base+0xb5c280)
            follow += 1
        else:
            u.reg_write(x.UC_X86_REG_RIP,STUB+8)

    def watch(u, at, size, _):
        if at in (base+0xaa2af0,base+0xaa2b50):
            u.reg_write(x.UC_X86_REG_RIP,STUB+8)
        elif at == base+0xb7fa83:
            visits.append([index[u.reg_read(r)] for r in (x.UC_X86_REG_RDI,x.UC_X86_REG_RBX)])
        elif at == base+0xb5ef36:
            decisions.append([islands.index(u.reg_read(r)) for r in (x.UC_X86_REG_RBX,x.UC_X86_REG_RDI)])
        elif at == base+0xb61bf3:
            p = u.reg_read(x.UC_X86_REG_RDI)
            cleanup.append(islands.index(p) if p else -1)
        elif at == callback:
            action = u.reg_read(x.UC_X86_REG_RCX)
            assert u.reg_read(x.UC_X86_REG_RDX) == world+0x2b0
            calls.append([islands.index(get(action+24)[0]),actions.index(action)])
        else:
            assert at == base+0xb7c190
            retired.append(islands.index(u.reg_read(x.UC_X86_REG_RCX)))

    with ExitStack() as stack:
        u.mem_map(world,0x20000)
        stack.callback(u.mem_unmap,world,0x20000)
        for addr in (base+0x325a808,0x121090,STUB+32):
            stack.callback(u.mem_write,addr,bytes(u.mem_read(addr,8)))
        put(base+0x325a808,"Q",world+0x600)
        put(0x121090,"Q",STUB+8)
        for r in (0xaa2af0,0xaa2b50,0xb7fa83,0xb5ef36,0xb7c190):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        if operations:
            assert not scheduling
            stack.callback(u.reg_write,x.UC_X86_REG_GS_BASE,u.reg_read(x.UC_X86_REG_GS_BASE))
            u.reg_write(x.UC_X86_REG_GS_BASE,world+0xd00)
            for r in (0xb7fb10,0xb80126,0xb4d3f0,0xb56fd0,0xb4dcd0):
                stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,operation,begin=base+r,end=base+r))
        if scheduling:
            for at in (base+0xb61bf3,callback):
                stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))
        for seed in range(cases):
            rng = random.Random(0xb5eef0+seed)
            u.mem_write(world,bytes(0x20000))
            put(STUB+32,"Q",native.machine_scratch)
            islands = [world+0x2000+0x400*i for i in range(2+seed%7)]
            counts = [rng.randrange(1,7) if seed%4 else 4 for _ in islands]
            bodies = [world+0x4000+0x800*i for i in range(sum(counts))]
            index = {b:i for i,b in enumerate(bodies)}
            put(world+0x40,"QII",world+0x800,len(islands),8)
            put(world+0x800,"Q"*len(islands),*islands)
            put(world+0xe8,"Q",queue)
            put(queue,"QIIQQII",queue+0x100,0,0x80000001,world,queue+0x200,0,0x80000000)
            if scheduling:
                # Active, no sleep requested. Exercise exact-size
                # action and dirty array growth, including holes.
                put(world+0x60,"QII",world+0xb00,0,0x80000001)
                put(simulation+24,"Q",world)
                put(callback-8,"Q",callback)
                u.mem_write(callback,b"\xc3")
                actions = []
            specs, start = [], 0
            for i,(p,n) in enumerate(zip(islands,counts)):
                sizes = [rng.randrange(1,64)*16, n*256, n*8, n*12]
                flags = [rng.randrange(256),rng.choice((1,5,9,13))]
                if scheduling:
                    flags = [flags[0]&0xcf,5]
                    if seed%4:
                        sizes[3] += (i+seed)%4
                specs.append([n,*sizes,*flags])
                put(p,"QH",base+0x19f5e38,0xffff)
                put(p+0x10,"4IQIHHxBB",*sizes,world,n-1,i,0xffff,*flags)
                put(p+0x54,"I",0x80000000)
                if scheduling:
                    uid = (0,0xffffffff,0x80000000,3,3)[(i+seed)%5]
                    put(bodies[start]+0x13c,"I",uid)
                    total = (0,1,79,80,81,159,160,161)[(seed+i)%8] if seed%4 else 0
                    put(p+0x28,"I",total)
                    slots = []
                    for k in range((seed+3*i)%9):
                        if (i+k+seed)%4 == 1:
                            slots.append(-1)
                            continue
                        ptr = world+0x1c000+32*len(actions)
                        put(ptr,"Q16xQ",callback-32,p)
                        slots.append(len(actions))
                        actions.append(ptr)
                    put(p+0x48,"QII",p+0x180,len(slots),0x80000000|len(slots))
                    put(p+0x180,"Q"*len(slots),*(actions[k] if k>=0 else 0 for k in slots))
                    if -1 in slots:
                        flags[0] |= 16
                        put(p+0x31,"B",flags[0])
                        specs[-1][5] = flags[0]
                    specs[-1].extend([total,uid,slots])
                put(p+0x60,"QII",p+0x100,n,0x80000000|n)
                put(p+0x100,"Q"*n,*bodies[start:start+n])
                for off,kind in ((0x78,1),(0x98,2)):
                    put(p+off,"HB5xQII",960,kind,p+0x200+off,0,0x80000000|4)
                for j,b in enumerate(bodies[start:start+n]):
                    put(b+8,"HH4xQ",0x300,2,world)
                    put(b+0x90,"QII",b+0x400,0,48)
                    put(b+0xfc,"H",j)
                    put(b+0x130,"Q",p)
                    put(b+0x160,"B",3)
                    if j:
                        put(b+0x100,"QH",b+0x300,1)
                        put(b+0x300,"Q",b+0x340)
                        put(b+0x350,"Q",p)
                start += n

            def owner(j):
                return get(bodies[j]+0x130)[0]

            def link(a,b):
                native.call(0xc07630,owner(a)+0x98)
                e = u.reg_read(x.UC_X86_REG_RAX)
                put(e,"4B",6,1,255,160)
                for k,(j,h) in enumerate(((a,b),(b,a))):
                    ptr,slot = get(bodies[j]+0x90,"QI")
                    put(ptr+16*slot,"QQ",e,bodies[h]+32)
                    put(bodies[j]+0x98,"I",slot+1)
                    put(e+4+2*k,"H",slot)
                    put(e+24+8*k,"Q",bodies[j]+32)

            def snapshot():
                active, count = get(world+0x40,"QI")
                result = []
                for i,p in enumerate(get(active,"Q"*count)):
                    assert get(p+0x2c,"H")[0] == i
                    ptr,n = get(p+0x60,"QI")
                    members = [index[b] for b in get(ptr,"Q"*n)]
                    for j,k in enumerate(members):
                        b = bodies[k]
                        assert owner(k) == p and get(b+0xfc,"H")[0] == j
                        if get(b+0x108,"H")[0]:
                            assert get(b+0x350)[0] == p
                    used,ptr,sectors = get(p+0x98,"H6xQI")
                    track = []
                    for h in range(sectors):
                        sector = get(ptr+8*h)[0]
                        for k in range(0,used if h+1 == sectors else 960,160):
                            e = sector+k
                            a,b = get(e+24,"QQ")
                            x1,x2 = get(e+4,"HH")
                            assert get(get(a+0x70)[0]+16*x1,"QQ") == (e,b)
                            assert get(get(b+0x70)[0]+16*x2,"QQ") == (e,a)
                            track.append([index[a-32],index[b-32],x1,x2])
                    result.append([islands.index(p),members,track,*get(p+16,"4I"),
                                   *get(p+0x28,"I5xBB")])
                return result

            pool = [(a,b) for a in range(len(bodies)) for b in range(a)]
            rng.shuffle(pool)
            initial, rounds = [], []
            for a,b in pool:
                if owner(a) == owner(b) and rng.randrange(4):
                    initial.append([a,b])
                    link(a,b)
            for step in range(2):
                visits,decisions,retired = [],[],[]
                if scheduling:
                    cleanup,calls,marks = [],[],[]
                    ptr,n = get(world+0x40,"QI")
                    for p in reversed(get(ptr,f"{n}Q")):
                        i = islands.index(p)
                        if get(p+0x31,"B")[0]&48 or (seed+step+i)%3 == 0:
                            for _ in range(1+(seed+i)%2):
                                native.call(0xb61ea0,world,p)
                                marks.append(i)
                cross = [(a,b) for a,b in pool if owner(a) != owner(b)]
                rng.shuffle(cross)
                added = []
                put(world+0xf8,"I",1)
                if operations:
                    seen,delivered,released = [],[],[]
                    def request(k):
                        j = (seed+k*7+step)%len(bodies)
                        return ([4,j,1 if k%2 else 4,k%2,(k//2)%2],[19,j,k%2,1-k%2],[23,j])[(seed+k)%3]
                    def enqueue(item):
                        kind,j,*args = item
                        if kind==19: native.call(0xb56fd0,world,bodies[j],*args)
                        else: native.call(0xb4d3f0 if kind==4 else 0xb4dcd0,bodies[j],*args)
                    commands = [request(k) for k in range(3+(seed+step)%14)]
                    children = [request(k+17) for k in range((seed+step)%4)]
                    put(world+0xd10,"Q",0x100000)
                    follow = 0
                    prefix = (seed+step)%(len(commands)+1)
                    for item in commands[:prefix]: enqueue(item)
                offers = 1+seed%4 if not step else 24
                if scheduling and not step and seed%4 == 0:
                    offers = 0  # equal largest budgets, no merge yet
                for a,b in cross[:offers]:
                    if rng.randrange(2):
                        a,b = b,a
                    native.call(0xb5eea0,world,bodies[a],bodies[b])
                    added.append([a,b])
                    link(a,b)
                accepted = added.copy()
                if added and seed%3 == 1:
                    a,b = added[0]
                    native.call(0xb5eea0,world,bodies[a],bodies[b])
                    accepted.append([a,b])
                ptr,n,cap = get(queue+24,"QII")
                assert n == len(accepted)
                if operations:
                    for item in commands[prefix:]: enqueue(item)
                    ptr0,count0,capacity0 = get(queue,"QII")
                    assert count0==len(commands) and get(world+0xf0,"I")[0]==count0+n
                    for k,(kind,j,*args) in enumerate(commands):
                        assert get(ptr0+40*k,"B7xQ"+"B"*len(args))==(kind,bodies[j],*args)
                else:
                    assert n == get(world+0xf0,"I")[0] and not get(queue+8,"I")[0]
                for j,(a,b) in enumerate(accepted):
                    assert get(ptr+40*j,"B7xQQ") == (13,bodies[a],bodies[b])
                refs = [get(b+10,"H")[0]-2 for b in bodies]
                # The drain rechecks both endpoints even when the offer
                # was valid. Change one gate only, after the last batch.
                blocked = []
                if step and added and seed%5:
                    j = added[0][seed%2]
                    blocked.append(j)
                    if seed%5 <= 2:
                        put(bodies[j]+16,"Q",0)
                    else:
                        put(bodies[j]+0x160,"B",5)
                if operations:
                    detached = blocked.copy() if seed%5<=2 else []
                    if step and seed%2:
                        j = next(cmd[1] for cmd in commands if cmd[0]==19)
                        put(bodies[j]+16,"Q",0)
                        if j not in detached: detached.append(j)
                        if j not in blocked: blocked.append(j)
                put(world+0xf8,"I",0)
                native.call(0xb5c3e0,world,limit=500000)
                assert not accepted or decisions or blocked
                if operations:
                    residual = get(world+0xf0,"I")[0]
                    assert not get(queue+8,"I")[0] and get(queue+12,"I")[0]==capacity0
                    if residual: native.call(0xb5c3e0,world)
                assert not any(get(world+0xf0,"3I")) and not get(world+0x110,"I")[0]
                assert not get(queue+32,"I")[0] and all(get(b+10,"H")[0] == 2 for b in bodies)
                assert retired == [d[1] for d in decisions]
                rounds.append(dict(added=added,queued=accepted,blocked=blocked,refs=refs,capacity=cap&0x3fffffff,
                                   visits=visits,merges=decisions,active=snapshot()))
                if operations:
                    rounds[-1].update(commands=commands,prefix=prefix,children=children,detached=detached,
                        seen=seen,delivered=delivered,released=released,residual=residual,storage=capacity0&0x3fffffff)
                if scheduling:
                    ptr,n = get(world+0x60,"QI")
                    dirty = [islands.index(p) if p else -1 for p in get(ptr,f"{n}Q")]
                    slots = []
                    for row in rounds[-1]["active"]:
                        p = islands[row[0]]
                        ptr,n,capacity = get(p+0x48,"QII")
                        ids = []
                        for a in get(ptr,f"{n}Q"):
                            assert not a or get(a+24)[0] == p
                            ids.append(actions.index(a) if a else -1)
                        slots.append([capacity&0x3fffffff,*ids])
                    native.call(0xb58080,world,budget)
                    peak,combined,largest = get(budget,"IIQ")
                    assert not get(world+0x68,"I")[0]
                    for row in rounds[-1]["active"]:
                        p = islands[row[0]]
                        assert get(p+0x2e,"H")[0] == 65535 and not get(p+0x31,"B")[0]&48
                    native.call(0xb6e800,simulation)
                    rounds[-1].update(marks=marks,dirty=dirty,slots=slots,cleanup=cleanup,calls=calls,
                                      budget=[peak,combined,islands.index(largest)])
            yield dict(islands=specs,initial=initial,rounds=rounds)


def splits(native, cases=256, activity=False, grouping=False, consolidate=False, watchdog=False):
    """B80A80 maintenance with no time rebase. Supply unkeyed type-2
    agents, master entries and action entity queries, not a component map."""
    u,base,put = native.u,native.base,native.movement.put
    w = 0x2100000
    p,fixed,manager,callback = w+0x1000,w+0x1800,w+0x800,w+0x900
    pool,guard,stub,sim = w+0xa00,w+0xb00,w+0xc00,w+0xd00

    def get(ptr,fmt="Q"):
        return struct.unpack("<"+fmt,u.mem_read(ptr,struct.calcsize("<"+fmt)))

    def pressure(u,at,size,_):
        nonlocal probes
        reg = u.reg_read
        if at in (base+0xaa2af0,base+0xaa2b50):
            u.reg_write(x.UC_X86_REG_RIP,stub+2)
            return
        if at==base+0xb6e2b8:
            # Stop after admission. The supplied topology has accounting
            # records but no solver atoms or body velocity buffers.
            u.reg_write(x.UC_X86_REG_RIP,base+0xb6e5fe)
            return
        minimum = get(w+0x124,"I")[0]
        if at==base+0xb58138:
            peak,total,part = get(reg(x.UC_X86_REG_RBX),"IIQ")
            trace.append(["scan",minimum,peak,total,get(part+44,"H")[0],get(part+49,"B")[0]])
        elif at==stub:
            probes += 1
            amount = reg(x.UC_X86_REG_EDX)
            ok = probes>1 and (amount<=target or probes>=cutoff)
            trace.append(["probe",minimum,amount,int(ok)])
            u.reg_write(x.UC_X86_REG_EAX,int(ok))
        elif at==stub+1:
            peak,total,part = get(reg(x.UC_X86_REG_RDX),"IIQ")
            trace.append(["reduce",minimum,peak,reg(x.UC_X86_REG_R8D)])
        elif at==base+0xb608c0:
            trace.append(["split",minimum,get(reg(x.UC_X86_REG_RDX)+44,"H")[0]])
        elif at==base+0xb7c416:
            trace.append(["connected",minimum,get(reg(x.UC_X86_REG_RDI)+44,"H")[0],reg(x.UC_X86_REG_AL)])

    def watch(u,at,size,_):
        if at == callback:
            i = actions.index(u.reg_read(x.UC_X86_REG_RCX))
            arr = u.reg_read(x.UC_X86_REG_RDX)
            members = queries[i]
            assert len(members) <= get(arr+12,"I")[0]&0x3fffffff
            put(get(arr)[0],"Q"*len(members),*(bodies[j] for j in members))
            put(arr+8,"I",len(members))
            calls.append(i)
        elif at == base+0xc125b0:
            edges.append([u.reg_read(x.UC_X86_REG_EDX),u.reg_read(x.UC_X86_REG_R8D)])
        elif at == base+0xb608c0:
            visits.append(u.reg_read(x.UC_X86_REG_RDX))
        elif at == base+0xc12900:
            ptr,count = get(u.reg_read(x.UC_X86_REG_RDX),"QI")
            remap.extend(get(ptr,f"{count}I"))
        elif at in (base+0xb6bc60,base+0xb6b930):
            part = u.reg_read(x.UC_X86_REG_RDX)
            changes.append([active.index(part),get(part+50,"B")[0],get(part+44,"H")[0]])
        elif at == base+0xc07140:
            e = u.reg_read(x.UC_X86_REG_RCX)
            warped.append(links.index([bodies.index(a-32) for a in get(e+24,"QQ")]))
        elif at == base+0xb869f4:
            tests.append(bodies.index(u.reg_read(x.UC_X86_REG_R9)))
        elif at == base+0xb62160:
            caller = get(u.reg_read(x.UC_X86_REG_RSP))[0]-base
            searches.append([active.index(u.reg_read(x.UC_X86_REG_R9)),u.reg_read(x.UC_X86_REG_R8D),
                             int(caller in (0xb5ec88,0xb5ecd1))])
        elif at == base+0xb5ef36:
            merges.append([active.index(u.reg_read(reg)) for reg in (x.UC_X86_REG_RBX,x.UC_X86_REG_RDI)])
        elif at == base+0xb61bf3:
            part = u.reg_read(x.UC_X86_REG_RDI)
            cleanup.append(active.index(part) if part else -1)
        else:
            moves.append(at-base)

    with ExitStack() as stack:
        u.mem_map(w,0x20000)
        stack.callback(u.mem_unmap,w,0x20000)
        for addr in (base+0x20bce00,0x121090,STUB+32):
            stack.callback(u.mem_write,addr,bytes(u.mem_read(addr,8)))
        put(base+0x20bce00,"Q",STUB+64)
        put(0x121090,"Q",STUB+8)
        for at in (callback,base+0xc125b0,base+0xb608c0,base+0xb603d9,base+0xb60562):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))
        if grouping:
            assert not activity
            at = base+0xc12900
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=at,end=at))
        if watchdog:
            assert grouping
            for addr,count in ((base+0x325bb70,8),(0x121008,40),(0x122000,128)):
                stack.callback(u.mem_write,addr,bytes(u.mem_read(addr,count)))
            put(base+0x325bb70,"Q",pool)
            put(0x121008,"QQQQQ",0x126000,16384,0x122000,0x126000,0)
            for at in (stub,stub+1,*(base+r for r in (0xaa2af0,0xaa2b50,0xb6e2b8,0xb58138,0xb608c0,0xb7c416))):
                stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,pressure,begin=at,end=at))
        if consolidate:
            assert activity
            for r in (0xb62160,0xb5ef36,0xb61bf3):
                stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        if activity:
            from native_linear import dispatcher
            from native_rigid import motion_state
            dispatch = dispatcher(native,stack)
            stack.callback(u.mem_write,base+0x325a808,bytes(u.mem_read(base+0x325a808,8)))
            put(base+0x325a808,"Q",w+0xb00)
            for r in (0xb6bc60,0xb6b930,0xc07140,0xb869f4):
                stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        for seed in range(cases):
            rng = random.Random(0xb60870+seed)
            n = 2+seed%23
            u.mem_write(w,bytes(0x20000))
            put(STUB+32,"Q",native.machine_scratch)
            put(w+0x30,"Q",fixed)
            put(w+0x40,"QII",w+0x500,1,32)
            put(w+0x500,"Q",p)
            put(w+0x60,"QII",w+0x600,0,32)
            put(w+0x70,"Q",manager)
            put(manager,"Q12xf",base+0x19f6350,100)
            enabled = seed%17 != 0
            put(w+0x148,"B",enabled)
            native.call(0xb7ba70,p,w)
            if consolidate:
                # Below the B5FDEA packing boundary; the later B62160
                # search can still merge several disconnected components.
                minimum = 4+seed%8 if enabled else 0
                put(w+0x124,"I",minimum)
                put(p+8,"H",65535)
            put(fixed+0x2c,"H",65535)
            put(callback-8,"Q",callback)
            u.mem_write(callback,b"\xc3")
            phase = (seed*31)%256
            flags = (0,1,2,3)[seed%4] if seed%13 == 0 else 1
            if grouping:
                flags |= (0,4,8,12)[seed//2%4]
                threshold = (0,10,11,12,13,16,19,23,32)[seed//8%9]
                deactivation = bool(seed%2)
                selection = [seed//11%4,seed//7%2]
                put(w+0x124,"i",threshold)
                put(w+0x155,"B",deactivation)
                put(w+0x3e5,"BB",*selection)
                remap,counters = [],[]
            put(p+0x30,"BB",phase,flags)
            pending = not watchdog and (activity or seed%4 == 2)
            if pending:
                native.call(0xb61da0,w,p)
            bodies = [w+0x2000+0x800*j for j in range(n+1)]
            put(p+0x60,"QII",p+0x100,n,0x80000020)
            put(p+0x100,"Q"*n,*bodies[:n])
            put(p+0xa0,"QII",p+0x200,0,0x80000010)
            for j,b in enumerate(bodies):
                put(b+0x40,"b",-32)
                put(b+0x90,"QII",b+0x300,0,32)
                put(b+0xfc,"H",j)
                put(b+0x130,"Q",fixed if j==n else p)
                put(b+0x160,"B",5 if j==n else 3)
            links,masters,queries = [],[],[]
            group = [rng.randrange(1+seed%6) for _ in range(n)]
            if (grouping or consolidate) and seed%5 == 0:
                group = list(range(n))
            if seed%7 == 0:
                group = [1]+[0]*(n-1)
            for j in range(n):
                prior = [k for k in range(j) if group[k]==group[j]]
                if prior:
                    k = rng.choice(prior)
                    route = 0 if seed%7 == 0 else rng.randrange(3)
                    if route == 0:
                        links.append([j,k])
                    elif route == 1:
                        masters.append([j,k])
                    else:
                        queries.append([n,k,j] if j%2 else [j,k,n])
                if rng.randrange(3):
                    links.append([j,n])
                if rng.randrange(4)==0:
                    masters.append([j,n])
                if consolidate and (j+seed)%3 == 0 and not any(m[0]==j and m[1]==n for m in masters):
                    masters.append([j,n])
                if grouping:
                    packed = []
                    for key in selection:
                        high = (key + rng.randrange(2))%4
                        a,b = rng.sample((0,4,5,6,7,63),2)
                        packed.append((high<<14)|(a<<7)|b)
                    counters.append(packed)
                    put(bodies[j]+0x162,"HH",*packed)
            rng.shuffle(links)
            for h,(a,b) in enumerate(links):
                native.call(0xc07630,p+0x98)
                entry = u.reg_read(x.UC_X86_REG_RAX)
                put(entry,"4B",6,1,255,160)
                if activity:
                    child = w+0x15000+64*h
                    put(entry+48,"Q",child)
                    put(child,"Q",base+0x1a1a2e8)
                for k,(i,j) in enumerate(((a,b),(b,a))):
                    ptr,slot = get(bodies[i]+0x90,"QI")
                    put(ptr+16*slot,"QQ",entry,bodies[j]+32)
                    put(bodies[i]+0x98,"I",slot+1)
                    put(entry+4+2*k,"H",slot)
                    put(entry+24+8*k,"Q",bodies[i]+32)
            usage = [1024,0,0,0,len(masters)]
            for m in masters:
                a,b = m
                body = bodies[a]
                slot = get(body+0x108,"H")[0]
                e = body+0x500+64*slot
                c = body+0x600+128*slot
                put(body+0x100,"QHH",body+0x500,slot+1,2)
                put(e,"3Q",c,body,bodies[b])
                put(c+16,"Q",p)
                put(c+96,"Q",e)
                sizes = [16*rng.randrange(1,32),rng.randrange(1,12),rng.randrange(1,16)]
                put(e+36,"3H",*sizes)
                for j,v in enumerate(sizes,1):
                    usage[j] += v
                m.extend(sizes)
            put(p+16,"4I",*usage[:4])
            put(p+40,"I",usage[4])
            actions = [w+0x11000+64*j for j in range(len(queries))]
            for a in actions:
                put(a,"Q16xQ",callback-40,p)
            put(p+0x48,"QII",p+0x300,len(actions),0x80000020)
            put(p+0x300,"Q"*len(actions),*actions)
            visits,calls,edges,moves = [],[],[],[]
            if watchdog:
                # Enter B7C320 from the real failed solver probe. No
                # external body removals: the pool eventually recovers.
                trace,probes = [],0
                target,cutoff = (0,768,1536,2560)[seed//3%4],4+seed%9
                put(w+0x78,"Q",guard)
                put(pool,"Q",pool+16)
                put(pool+72,"Q",stub)
                put(guard,"Q",guard+16)
                put(guard+56,"Q",stub+1)
                u.mem_write(stub,b"\xc3"*3)
                put(sim+24,"Q",w)
                put(sim+128,"4f",0,.125,.125,8)
                native.call(0xb6e1b0,sim,sim+128,limit=1000000)
                assert get(w+0x124,"I")[0]==threshold and not get(w+0x130,"I")[0]
                assert trace[-1][-1]==1 and trace[-1][0]=="probe"
            else:
                native.call(0xb80a80,manager,w,w+0x2b0,limit=500000)
            ptr,count = get(w+64,"QI")
            active = get(ptr,f"{count}Q")
            assert active[0] == p and (watchdog or visits in ([],[p]))
            def snapshot(slot,island):
                assert get(island+44,"H")[0] == slot
                ptr,count = get(island+96,"QI")
                members = [bodies.index(b) for b in get(ptr,f"{count}Q")]
                for j,k in enumerate(members):
                    b = bodies[k]
                    assert get(b+0x130)[0]==island and get(b+0xfc,"H")[0]==j
                    for l in range(get(b+0x108,"H")[0]):
                        e = b+0x500+64*l
                        assert get(get(e)[0]+16)[0]==island
                ptr,count = get(island+72,"QI")
                owned = [actions.index(a) for a in get(ptr,f"{count}Q")]
                assert all(get(actions[i]+24)[0]==island for i in owned)
                used,ptr,sectors = get(island+0x98,"H6xQI")
                track = []
                for h in range(sectors):
                    sector = get(ptr+8*h)[0]
                    for k in range(0,used if h+1==sectors else 960,160):
                        e = sector+k
                        a,b = get(e+24,"QQ")
                        x1,x2 = get(e+4,"HH")
                        assert get(get(a+0x70)[0]+16*x1,"QQ") == (e,b)
                        assert get(get(b+0x70)[0]+16*x2,"QQ") == (e,a)
                        track.append(links.index([bodies.index(a-32),bodies.index(b-32)]))
                return dict(bodies=members,actions=owned,track=track,usage=get(island+16,"4I8xI4xBBB"))
            result = [snapshot(slot,island) for slot,island in enumerate(active)]
            ptr,count = get(w+96,"QI")
            dirty = [active.index(i) for i in get(ptr,f"{count}Q")]
            row = dict(n=n,enabled=enabled,flags=flags,phase=phase,pending=pending,usage=usage,
                       links=links,masters=masters,queries=queries,calls=calls,edges=edges,
                       moves=moves,visited=bool(visits),active=result,dirty=dirty)
            if grouping:
                row.update(threshold=threshold,deactivation=deactivation,selection=selection,
                           counters=counters,remap=remap)
            if watchdog:
                row.update(trace=trace,target=target,cutoff=cutoff)
            if consolidate:
                row["minimum"] = minimum
            if activity:
                # The real B6095B requests are still pending. Give every
                # body a valid sweep, with occasional vetoes and UID ties.
                put(w+0x50,"QII",w+0x700,0,32)
                put(w+0xc8,"Q",w+0xd00)
                put(w+0xd00,"Q",dispatch)
                put(w+0x3e5,"3B",2,1,9)
                row["initial"] = []
                for j,b in enumerate(bodies[:n]):
                    m = b+0x150
                    uid = (seed+j)%5
                    put(b+8,"HH4xQ",0x300,2,w)
                    put(b+0x13c,"I",uid)
                    put(m,"Q8xBBHH",base+0x19eb900,3,(seed+j)%16,6,1)
                    put(m+0x60,"20f",j,1,0,.25,j,1,.5,2,0,0,0,1,0,0,0,1,0,0,0,0)
                    native.call(0xaa3f40,m+0x20,m+0x90)
                    put(m+0x50,"4f",j,1,.5,0)
                    put(m+0xc0,"f",1)
                    put(m+0xe0,"f",1 if (seed+3*j)%13 == 0 else .125)
                    row["initial"].append(dict(uid=uid,state=motion_state(get,m)))
                row["passes"] = []
                def ids(off):
                    ptr,count = get(w+off,"QI")
                    return [active.index(a) for a in get(ptr,f"{count}Q")]
                for k in range(3):
                    changes,tests,warped = [],[],[]
                    searches,merges,cleanup = [],[],[]
                    put(w+0x2b0,"f",.5+k)
                    offers = ([j for j in dirty if (seed+j)%11 == 0] if not k else
                              ids(80)[::-1] if k == 1 else sorted(ids(64)))
                    for j in offers:
                        native.call(0xb61ea0,w,active[j])
                    native.call(0xb58080,w,w+0xc00,limit=500000)
                    assert not ids(96)
                    peak,total,largest = get(w+0xc00,"IIQ")
                    row["passes"].append(dict(offers=offers,changes=changes,tests=tests,warped=warped,
                        active=ids(64),inactive=ids(80),flags=[get(part+50,"B")[0] if j in ids(64)+ids(80) else -1
                                                            for j,part in enumerate(active)],
                        budget=[peak,total,active.index(largest) if largest else -1],
                        states=[motion_state(get,b+0x150) for b in bodies[:n]]))
                    if consolidate:
                        slots = [snapshot(slot,active[j]) for off in (64,80) for slot,j in enumerate(ids(off))]
                        row["passes"][-1].update(searches=searches,merges=merges,cleanup=cleanup,slots=slots)
            yield row


def sleep(native, cases=768, agents=False):
    """Post-solve minimum -> dirty list -> B58080, then reactivation.
    Optional supplied type-2 track, no small-island consolidation."""
    from native_tracks import transform
    from native_rigid import motion_state
    u, base, put = native.u, native.base, native.movement.put
    w = 0x2100000
    active, inactive, table = w+0x800,w+0x900,w+0xa00
    islands = [w+0x1000+i*0x100 for i in range(3)]
    p = islands[1]

    def get(ptr,fmt="Q"):
        return struct.unpack("<"+fmt,u.mem_read(ptr,struct.calcsize("<"+fmt)))

    def f(x):
        return struct.unpack("<f",struct.pack("<f",x))[0]

    def watch(u,at,size,_):
        if at == base+0xb6e660:
            u.emu_stop()
        elif at == base+0xb869f4:
            tested.append(bodies.index(u.reg_read(x.UC_X86_REG_R9)))
        elif at in (base+0xc07140,base+0xb3f890):
            def scalar(reg):
                return struct.unpack("<f",struct.pack("<I",u.reg_read(reg)&0xffffffff))[0]
            old,new = scalar(x.UC_X86_REG_XMM1),scalar(x.UC_X86_REG_XMM2)
            assert u.reg_read(x.UC_X86_REG_R9) == w+0xd00
            ptr = u.reg_read(x.UC_X86_REG_RCX)
            if at == base+0xc07140:
                visits.append([entries.index(ptr),old,new])
            else:
                assert ptr == get(entries[visits[-1][0]]+48)[0] and visits[-1][1:] == [old,new]
                children.append(visits[-1][0])
        else:
            assert u.reg_read(x.UC_X86_REG_RDX) == p
            if agents and at == base+0xb6b930:
                assert len(visits) == len(entries)
            callbacks.append([at-base,get(p+44,"H")[0]])

    def snapshot():
        out = {}
        for key,ptr in (("active",w+64),("inactive",w+80)):
            array,n = get(ptr,"QI")
            out[key] = [islands.index(b) for b in get(array,f"{n}Q")]
            for slot,index in enumerate(out[key]):
                assert get(islands[index]+44,"H")[0] == slot
        out.update(flags=get(p+50,"B")[0],time=get(p+88,"f")[0],
                   states=[motion_state(get,b+0x150) for b in bodies])
        return out

    with ExitStack() as stack:
        u.mem_map(w,0x6000)
        stack.callback(u.mem_unmap,w,0x6000)
        stack.callback(u.mem_write,base+0x325a808,bytes(u.mem_read(base+0x325a808,8)))
        put(base+0x325a808,"Q",w+0x600)
        for r in (0xb869f4,0xb6bc60,0xb6b930,0xb6e660):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        if agents:
            from native_linear import dispatcher
            dispatch = dispatcher(native,stack)
            assert [get(dispatch+0x1d08+144*i)[0] for i in (1,10,12)] == [base+0xb3ca40,0,0]
            for r in (0xc07140,0xb3f890):
                stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        for seed in range(cases):
            u.mem_write(w,bytes(0x6000))
            bodies = [w+0x2000+0x400*j for j in range(1+seed%6)]
            tested,callbacks = [],[]
            put(w+64,"QIIQII",active,3,4,inactive,0,4)
            put(w+96,"QII",w+0xb00,0,4)
            put(active,"3Q",*islands)
            for i,island in enumerate(islands):
                put(island+32,"Q4xHH2xB",w,i,65535,5)
                put(island+0x68,"I",1+(seed//6+i)%6)
            put(p+0x60,"QI",table,len(bodies))
            put(table,"Q"*len(bodies),*bodies)
            time = (0,.125,.25,.375,.5,.75,1,1.25)[seed//3%8]
            put(w+0x2b0,"f",time)
            selection = [seed%4,seed//4%2,seed//8%16]
            put(w+0x3e5,"3B",*selection)
            radii = []
            for j,b in enumerate(bodies):
                m,k = b+0x150,seed+7*j
                put(b+8,"HH4xQ",0x300,2,w)
                put(b+0x130,"Q",p)
                put(m,"Q",base+0x19eb900)
                fast,slow = ((1,1),(127,0),(2,7),(7,7))[k%4]
                put(m+16,"BBHH",3,(k%16 if k%7 else 255),fast|0x8080,slow|0x4000)
                q = transform(0,.09*k,k%3)[4:8]
                r = transform(0,.09*k+.7,k%3,-1 if k%9==0 else 1)[4:8]
                put(m+0x60,"20f",j,.125,-.5,.25,j-.375,1,.75,2,*q,*r,.03125,-.0625,.125,0)
                native.call(0xaa3f40,m+0x20,m+0x90)
                put(m+0x50,"4f",j-.375,1,.75,0)
                put(m+0xb0,"4f",.1,.2,-.25,.4)
                radius = (.125,.75,1,1.5,4)[k%5]
                radii.append(radius)
                put(m+0xc0,"f",radius)
                put(m+0xe0,"8f",.5,.25,-.125,0,.25,-1,.5,0)
                peak = f(.25*(.328125+min(radius,1)**2*1.3125)-f(.1*.1))
                if seed//6%3 == 1 and j == seed//18%len(bodies):
                    peak = f(peak-2**-24)
                elif seed//6%3 == 2:
                    peak = f(peak+2**-24)
                put(m+0x10c,"f12xf",peak if fast>slow else 0,peak if fast<=slow else 0)
            minimum = (0,5,6,7,64,127)[(seed//17)%6]
            enabled = seed%11 != 0
            cancel = seed%13 == 0
            row = dict(initial=snapshot(),radii=radii,time=time,selection=selection,tested=tested,callbacks=callbacks,
                       counts=[get(a+0x68,"I")[0] for a in islands], minimum=minimum,enabled=enabled,cancel=cancel)
            if agents:
                # Preserve the non-time payload verbatim through the real
                # dispatcher and ordinary child warpTime virtual.
                entries,visits,children,spec = [],[],[],[]
                put(w+0xc8,"Q",w+0xd00)
                put(w+0xd00,"Q",dispatch)
                n = (1,5,6,7,12,13,17)[seed%7]
                put(p+0x98,"HB5xQII",160*((n-1)%6+1),2,w+0xe00,(n+5)//6,3)
                put(w+0xe00,"3Q",w+0x4000,w+0x4400,w+0x4800)
                kinds = [(1,4,5)[(seed+j)%3] for j in range(len(bodies))]
                for j in range(n):
                    e = w+0x4000+0x400*(j//6)+160*(j%6)
                    entries.append(e)
                    a = j%len(bodies)
                    first = kinds[a]
                    second = ((1,4,5) if first == 1 else (4,5))[(seed+j//len(bodies))%(3 if first==1 else 2)]
                    vt = {(1,1):0x1a1a2e8,(1,4):0x1a1a708,(1,5):0x1a1a370,(5,5):0x1a1a570}.get((first,second))
                    command,slot = (6,1) if vt else (2,12) if first==second else (4,10)
                    stamp = (time,-1,time+.125,f(time+2**-22))[(seed+j)%4]
                    u.mem_write(e,bytes([j+1])*160)
                    put(e,"4B",command,slot,255,160)
                    put(e+40,"f",stamp)
                    if vt:
                        child = w+0x5000+64*j
                        put(e+48,"Q",child)
                        put(child,"Q",base+vt)
                    spec.append([a,second,slot,stamp])
                before = [bytes(u.mem_read(e,160)) for e in entries]
                row.update(kinds=kinds,agents=spec,visits=visits,children=children)
            put(w+0x155,"B",enabled)
            for _ in range(2):
                u.reg_write(x.UC_X86_REG_RSP,native.stack-0x88)
                u.reg_write(x.UC_X86_REG_RBX,p)
                u.reg_write(x.UC_X86_REG_ESI,minimum)
                u.reg_write(x.UC_X86_REG_R12,0)
                u.emu_start(base+0xb6e640,base+0xb6e660,count=5000)
                assert u.reg_read(x.UC_X86_REG_RIP) == base+0xb6e660
            if cancel:
                native.call(0xb61ea0,w,p)
            row["pending"] = [get(w+0x68,"I")[0],get(p+50,"B")[0]]

            def prepare():
                native.call(0xb58080,w,w+0xc00)
                assert get(p+46,"H")[0] == 65535 and get(w+0x68,"I")[0] == 0
                peak,total,largest = get(w+0xc00,"IIQ")
                return dict(snapshot(),budget=[peak,total,islands.index(largest)])

            row["after"] = prepare()
            if row["after"]["inactive"]:
                put(w+0x2b0,"f",time+1.25)
                for _ in range(2):
                    native.call(0xb61ea0,w,p)
                row["awake"] = prepare()
            if agents:
                row["stamps"] = [get(e+40,"f")[0] for e in entries]
                for e,old in zip(entries,before):
                    actual = bytes(u.mem_read(e,160))
                    assert old[:40] == actual[:40] and old[44:] == actual[44:]
            yield row


def sleep_world(native, cases=24, consolidate=False, migration=False, rebase=False, pressure=False):
    """Serial B6E1B0 with three unconnected free islands. Let B838A0
    produce the inactivity minima. Offer wakes between animation frames."""
    from native_tracks import transform
    from native_rigid import motion_state
    from native_registration import listener, WorldClock
    u,base,put = native.u,native.base,native.movement.put

    def get(ptr,fmt="Q"):
        return struct.unpack("<"+fmt,u.mem_read(ptr,struct.calcsize("<"+fmt)))

    with listener(native) as (registry,arena), ExitStack() as stack:
        wrapper,w,tls = arena+0x10000,arena+0x20000,arena+0x30000
        stack.callback(u.reg_write,x.UC_X86_REG_GS_BASE,u.reg_read(x.UC_X86_REG_GS_BASE))
        u.reg_write(x.UC_X86_REG_GS_BASE,tls)
        put(tls+0x10,"Q",0x100000)
        put(tls+0x58,"Q",tls+0x100)
        put(tls+0x100,"Q",tls+0x200)
        put(tls+0x968,"I",23)
        native.call(0x104fa60,wrapper,registry)
        stack.callback(native.call,0xce0ed0,wrapper+0xc530)
        stack.callback(u.mem_write,base+0x325a808,bytes(u.mem_read(base+0x325a808,8)))
        put(base+0x325a808,"Q",w+0x600)
        if consolidate or migration:
            stack.callback(u.mem_write,0x121090,bytes(u.mem_read(0x121090,8)))
            put(0x121090,"Q",STUB+8)
        clock = WorldClock(native,stack,wrapper,w,get,integrate=True)
        islands = [w+0x3000+0x200*j for j in range(3)]
        bodies = [w+0x4000+0x400*j for j in range(6)]
        clock.free_islands(stack,islands)
        if rebase:
            epoch = (.0625,.1875)
            clock.maintenance(stack,bodies,*epoch,lambda row:maintained.append(row))

        def ids(offset):
            arr,n = get(w+offset,"QI")
            return [islands.index(p) if p else -1 for p in get(arr,f"{n}Q")]

        def watch(u,at,size,_):
            nonlocal attempt
            if at == base+0xb6e286:
                peak,total,largest = get(u.reg_read(x.UC_X86_REG_RSP)+64,"IIQ")
                passes.append(dict(budget=[peak,total,islands.index(largest) if largest else -1],
                                   active=ids(64),inactive=ids(80),solves=[]))
            elif at == w+0x2810:
                # Only the allocator decision is supplied. The dirty
                # scan and any activation changes have already happened.
                peak = u.reg_read(x.UC_X86_REG_EDX)
                assert peak == passes[-1]["budget"][0]
                attempt += 1
                ok = peak == 0 or (seed+attempt)%7 >= 2
                passes[-1].update(admit=ok,status=get(clock.sim+56,"I")[0])
                if not ok: u.reg_write(x.UC_X86_REG_RIP,w+0x2800)
            elif at == base+0xb6e5aa:
                i = islands.index(u.reg_read(x.UC_X86_REG_RBX))
                passes[-1]["solves"].append([i,u.reg_read(x.UC_X86_REG_EAX)])
            elif at == base+0xb5ef36:
                merges.append([len(passes),islands.index(u.reg_read(x.UC_X86_REG_RBX)),
                               islands.index(u.reg_read(x.UC_X86_REG_RDI))])
            elif at == base+0xb62160:
                caller = get(u.reg_read(x.UC_X86_REG_RSP))[0]-base
                searches.append([caller,islands.index(u.reg_read(x.UC_X86_REG_R9)),u.reg_read(x.UC_X86_REG_R8D)])
            else:
                changes.append([len(passes),islands.index(u.reg_read(x.UC_X86_REG_RDX)),int(at==base+0xb6b930)])

        for r in (0xb6e286,0xb6e5aa,0xb6bc60,0xb6b930):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        if pressure:
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=w+0x2810,end=w+0x2810))
        if consolidate or migration:
            for r in (0xb5ef36,0xb62160):
                stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        for seed in range(cases):
            u.mem_write(w+0x3000,bytes(0x3000))
            put(w+64,"QIIQIIQII",w+0x700,3,4,w+0x740,0,4,w+0x780,0,4)
            put(w+0x700,"3Q",*islands)
            put(w+0x155,"B",1)
            if consolidate:
                put(w+0x124,"I",3+seed%8)
                put(w+0x148,"B",1)
            if migration:
                queue = w+0x3600
                put(w+0xe8,"Q",queue)
                put(queue,"QIIQQII",queue+0x100,0,0x80000001,w,queue+0x200,0,0x80000004)
            put(w+0x3e5,"3B",0,0,0)
            put(w+0x334,"ffHH",10000,10000,0x4180,0x4180)
            counts = [1+(seed+j)%3 for j in range(3)]
            first = 0
            settings = []
            for i,(p,count) in enumerate(zip(islands,counts)):
                put(p+32,"Q4xHH2xB",w,i,65535,5)
                put(p+0x60,"QII",p+0x100,count,count)
                put(p+0x100,"Q"*count,*bodies[first:first+count])
                if consolidate or migration:
                    put(p,"QH",base+0x19f5e38,0xffff)
                    put(p+0x54,"I",0x80000000)
                    put(p+0x6c,"I",0x80000006)
                    for off,kind in ((0x78,1),(0x98,2)):
                        put(p+off,"HB5xQII",960,kind,p+0x160+kind*16,0,0x80000001)
                for j in range(first,first+count):
                    b,k = bodies[j],seed*5+j
                    m = b+0x150
                    put(b+8,"HH4xQ",0x300,2,w)
                    put(b+0xfc,"H",j-first)
                    put(b+0x130,"Q8xI",p,(0xffffffff,0,3,3)[k%4])
                    put(m,"Q",base+0x19eb900)
                    put(m+16,"BBHH",3,k%16,(seed+i)%6,0)
                    q = transform(0,.15*k,k%3)[4:8]
                    put(m+0x60,"20f",j,0,1,0,j,0,1,0,*q,*q,.25,-.0625,.5,0)
                    native.call(0xaa3f40,m+0x20,m+0x90)
                    put(m+0x50,"4f",j,0,1,0)
                    put(m+0xc0,"f3H3B",.5+i*.5,0,0,0x3f80,128,128,0)
                    put(m+0xe0,"8f",.03125*(1+j),0,0,0,0,.0625,-.125,0)
                    settings.append(dict(uid=get(b+0x13c,"I")[0],radius=get(m+0xc0,"f")[0],
                                         initial=motion_state(get,m)))
                first += count
            fixed = (.016,1/60,.03125)[seed%3]
            tolerance = (0,.0001,.00390625)[seed//3%3]
            clock.start(pressure,0,0,tolerance)
            attempt = 0
            rows = []
            offers = 0
            for frame in range(48):
                passes,changes,wake = [],[],[]
                maintained = []
                merges,searches,cancel = [],[],[]
                if consolidate and frame == 0 and seed%3 == 0:
                    for i in (1,2):
                        native.call(0xb61da0,w,islands[i])
                        native.call(0xb61ea0,w,islands[i])
                        cancel.append(i)
                queued = []
                if migration and not ids(96) and offers < 2:
                    sleeping,active = ids(80),ids(64)
                    if len(sleeping) >= 2 and (seed%2 or not active):
                        pair = sleeping[:2]
                    elif sleeping and active and (not seed%2 or frame >= 16):
                        pair = [sleeping[0],active[-1]]
                    else:
                        pair = []
                    if pair:
                        if (seed+offers)%4 >= 2:
                            pair.reverse()
                        queued = [bodies.index(get(get(islands[i]+0x60)[0])[0]) for i in pair]
                        assert not get(w+0xf8,"I")[0]
                        put(w+0xf8,"I",1)
                        native.call(0xb5eea0,w,*(bodies[j] for j in queued))
                        put(w+0xf8,"I",0)
                        native.call(0xb5c3e0,w)
                        assert not any(get(w+0xf0,"3I"))
                        offers += 1
                for i,p in enumerate(islands):
                    if (consolidate or migration) and i not in ids(64)+ids(80):
                        continue
                    if (frame+seed+3*i)%19 == 0 or frame in (18,39):
                        wake.append(i)
                        native.call(0xb61ea0,w,p)
                dt = (.004,.03125,.055,.0078125)[(frame+seed)%4]
                timing = clock.run(dt,fixed)
                assert len(passes) == len(timing["steps"])
                if rebase:
                    assert len(maintained) == len(passes)
                    for p,m in zip(passes,maintained):
                        p["maintained"] = m
                live = ids(64)+ids(80)
                rows.append(dict(interval=dt,wake=wake,changes=changes,passes=passes,dirty=ids(96),
                                 flags=[get(p+50,"B")[0] if i in live else -1 for i,p in enumerate(islands)],selection=get(w+0x3e5,"3B"),
                                 states=[motion_state(get,b+0x150) for b in bodies]))
                if pressure:
                    assert not get(clock.sim+56,"I")[0]
                    rows[-1].update(before=timing["before"],times=timing["times"])
                if consolidate or migration:
                    ownership = []
                    for b in bodies:
                        p,j = get(b+0x130)[0],get(b+0xfc,"H")[0]
                        assert get(get(p+0x60)[0]+8*j)[0] == b
                        ownership.append([islands.index(p),j,get(p+0x31,"B")[0]])
                    rows[-1].update(merges=merges,searches=searches,cancel=cancel,ownership=ownership)
                    if migration:
                        rows[-1]["queued"] = queued
            group = dict(counts=counts,settings=settings,tolerance=tolerance,fixed=fixed,
                         limit=get(base+0x19ba8c0+4*128,"f")[0],rows=rows)
            if consolidate:
                group["minimumSize"] = get(w+0x124,"I")[0]
            if rebase:
                group["epoch"] = epoch
            yield group
