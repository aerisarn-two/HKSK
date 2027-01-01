"""Serial AE operation 13, active-island absorption and agent migration."""
from contextlib import ExitStack
import random
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_machine import STUB


def merges(native, cases=128, scheduling=False):
    """Supply active islands, counted bodies, constraint headers and
    type-2 track entries. Run the real queue, sort, drain and destructor."""
    u, base, put = native.u, native.base, native.movement.put
    world = 0x2100000
    queue = world+0x1000
    simulation, callback, budget = world+0x900,world+0x980,world+0xa00

    def get(ptr, fmt="Q"):
        return struct.unpack("<"+fmt, u.mem_read(ptr, struct.calcsize("<"+fmt)))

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
                assert n == len(accepted) == get(world+0xf0,"I")[0] and not get(queue+8,"I")[0]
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
                put(world+0xf8,"I",0)
                native.call(0xb5c3e0,world,limit=500000)
                assert not accepted or decisions or blocked
                assert not any(get(world+0xf0,"3I")) and not get(world+0x110,"I")[0]
                assert not get(queue+32,"I")[0] and all(get(b+10,"H")[0] == 2 for b in bodies)
                assert retired == [d[1] for d in decisions]
                rounds.append(dict(added=added,queued=accepted,blocked=blocked,refs=refs,capacity=cap&0x3fffffff,
                                   visits=visits,merges=decisions,active=snapshot()))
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
