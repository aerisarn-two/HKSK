"""10D8B10 and 10D8690 across repeated affected-body expansions.
Supply the narrowphase service and compiled constraint rows. Run the
actual link gather, master/slave walks, partitions and velocity tests."""
from contextlib import ExitStack
import random
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_machine import STUB


def frontier(native, cases=256):
    u,base,put = native.u,native.base,native.movement.put
    def get(p,fmt="Q"):
        return struct.unpack("<"+fmt,u.mem_read(p,struct.calcsize("<"+fmt)))
    w,sp = 0x2180000,0x10fff8
    inputs,solver,flags,selected,added,links = [w+i for i in (0x100,0x200,0x300,0x400,0x500,0x600)]
    store,offset,waiting,values,states = [w+i for i in (0x800,0xc00,0xd00,0xe00,0xf00)]
    bodies = [w+0x1000+i*0x400 for i in range(8)]
    acc,axes,records,masters,agents,streams,table = [w+i for i in
        (0x3000,0x3400,0x4000,0x5000,0x6000,0x7000,0x8000)]
    kinds = [3]*6+[4,5]
    def array(p,data):
        put(p,"QII",p+16,len(data),0x80000020)
        if data: put(p+16,f"{len(data)}Q",*data)
    def ids(p):
        addr,n = get(p,"QI")
        return [bodies.index(a) for a in get(addr,f"{n}Q")]
    def order():
        return [index(get(store+16+i*24)[0]) for i in range(get(store+8,"I")[0])]
    def index(ptr):
        assert records<=ptr<masters and not (ptr-records)%128
        return (ptr-records)//128
    def snapshot():
        return [get(acc+128*i+16,"3f4x3f") for i in range(8)]
    def watch(u,at,size,_):
        reg = u.reg_read
        if at==base+0x10d7820:
            p,n = reg(x.UC_X86_REG_RDX),reg(x.UC_X86_REG_R8D)
            stage["agents"] = [(v-agents)//64 for v in get(p,f"{n}Q")]
            stage["atQuery"] = get(states,"8B")
            u.reg_write(x.UC_X86_REG_RIP,w+0x80)
        elif at==base+0xc023c0:
            stage["sampled"].append(bodies.index(reg(x.UC_X86_REG_RCX)-0x1b0))
        elif at==base+0x10d88b0:
            p = reg(x.UC_X86_REG_RDX)
            speeds = get(reg(x.UC_X86_REG_R8),f"{reg(x.UC_X86_REG_R9D)}f")
            stage["tests"].append([index(get(p)[0]),speeds])
        elif at==base+0x10d88b5:
            slot = reg(x.UC_X86_REG_EAX)
            stage["tests"][-1].append(-1 if slot==0xffffffff else slot)
    with ExitStack() as stack:
        u.mem_map(w,0xc000)
        stack.callback(u.mem_unmap,w,0xc000)
        stack.callback(u.mem_write,STUB+32,bytes(u.mem_read(STUB+32,8)))
        u.mem_write(w+0x80,b"\xc3")
        for r in (0x10d7820,0xc023c0,0x10d88b0,0x10d88b5):
            stack.callback(u.hook_del,u.hook_add(UC_HOOK_CODE,watch,begin=base+r,end=base+r))
        put(w+16,"Q",w)
        put(inputs,"Q",table)
        put(solver,"QQ8xQ16xQ",values,values,acc,axes)
        put(flags,"QI",states,8)
        rng = random.Random(0x10d8690)
        def vec():
            return [rng.uniform(-1,1) for _ in range(3)]
        for seed in range(cases):
            put(STUB+32,"Q",native.machine_scratch)
            minimum = 3+seed%3
            duration = (.125,.03125,.0078125)[seed//3%3]
            put(values+8,"f",duration)
            put(inputs+96,"4f",1,1+duration,duration,1/duration)
            factors = [.25,.125,.0625]
            for j,factor in enumerate(factors): put(table+0x2784+64*(3+j),"f",factor)
            uids = rng.sample(range(1,2**32),8)
            start = [0,1] if seed%2 else [0]
            pending = [j for j in (0,1) if j not in start]
            row = dict(minimum=minimum,duration=duration,uids=uids,kinds=kinds,factors=factors,
                       members=[],start=start,agents=[],edges=[],stages=[])
            put(states,"8B",2,2,0,0,0,0,0,0)
            for j,b in enumerate(bodies):
                put(b+16,"Q",w)
                put(b+64,"b",-32)
                put(b+0xf8,"IH",128*j,j)
                put(b+0x13c,"I",uids[j])
                put(b+0x160,"B",kinds[j])
                put(b+0x1b0,"16f",*vec(),1,*vec(),8,0,0,0,1,0,0,0,1)
                put(b+0x200,"3f",*vec())
                put(b+0x230,"3f4x3f",*vec(),*vec())
                put(acc+128*j+16,"3f4x3f",*vec(),*vec())
                put(axes+48*j,"3f4x3f4x3f",*vec(),*vec(),*vec())
                row["members"].append(dict(sweep=get(b+0x1b0,"3f4x4f")+get(b+0x200,"3f"),
                    velocity=get(b+0x230,"3f4x3f"),axes=get(axes+48*j,"3f4x3f4x3f")))
            row["initial"] = snapshot()
            neighbors = [[] for _ in bodies]
            for j in range(12):
                a,b = rng.sample(range(8),2)
                level = rng.randrange(1,7)
                row["agents"].append([a,b,level])
                put(agents+64*j+16,"B",level)
                for l,r in ((a,b),(b,a)): neighbors[l].append((agents+64*j,bodies[r]+32))
            for j,body in enumerate(bodies):
                p = body+0x280
                put(body+0x90,"QII",p,len(neighbors[j]),0x8000000c)
                for k,entry in enumerate(neighbors[j]): put(p+16*k,"QQ",*entry)
            owned,reverse = [[] for _ in bodies],[[] for _ in bodies]
            pairs = [(j,j+1) for j in range(7)]+[tuple(rng.sample(range(8),2)) for _ in range(13)]
            for k,(a,b) in enumerate(pairs):
                m = rng.randrange(2)
                owner,other = (b,a) if m else (a,b)
                priority = rng.randrange(3,6)
                p = records+128*k
                put(p+56,"B",priority)
                owned[owner].append((k,m))
                reverse[other].append(p)
                stream = streams+192*k
                put(stream,"B3xHH",1,a,b)
                op = rng.choice((5,6,17,19,21))
                count = 2 if op==21 else 1
                put(stream+32,"12f",*vec(),0,*vec(),1,*vec(),1)
                put(stream+32,"B",op)
                if count==2: put(stream+80,"12f",*vec(),0,*vec(),1,*vec(),1)
                put(stream+(144 if count==2 else 80),"B",0)
                allowed = rng.choice((.01,.125,.5,2))
                row["edges"].append(dict(a=a,b=b,master=owner,priority=priority,allowed=allowed,op=op,
                    rows=[get(stream+32+48*h,"3f4x3f4x3f") for h in range(count)]))
            addr = masters
            for j,b in enumerate(bodies):
                put(b+0x100,"QHH",addr,len(owned[j]),32)
                for k,m in owned[j]:
                    edge = row["edges"][k]
                    put(records+128*k+96,"Q",addr)
                    put(addr,"3Q",records+128*k,bodies[edge["a"]],bodies[edge["b"]])
                    put(addr+42,"B",m)
                    addr += 64
                put(b+0x110,"QII",b+0x350,len(reverse[j]),20)
                if reverse[j]: put(b+0x350,f"{len(reverse[j])}Q",*reverse[j])
            array(store,[])
            put(offset,"I",0)
            batch = start
            while batch:
                stage = dict(sampled=[],tests=[])
                row["stages"].append(stage)
                array(selected,[bodies[j] for j in batch])
                array(added,[])
                array(links,[])
                put(sp+40,"3Q",flags,added,links)
                native.call(0x10d8b10,inputs,minimum,0,selected,xmm2=1.0625)
                stage.update(added=ids(added),flags=get(states,"8B"))
                p,n = get(links,"QI")
                stage["constraints"] = [index(v) for v in get(p,f"{n}Q")]
                for j in stage["constraints"]:
                    pos = get(store+8,"I")[0]
                    put(store+16+24*pos,"QQf",records+128*j,streams+192*j,row["edges"][j]["allowed"])
                    put(store+8,"I",pos+1)
                native.call(0x10d9100,store,offset,n)
                native.call(0x10d91b0,store,offset,flags)
                stage.update(order=order(),boundary=get(offset,"I")[0])
                i = 0
                while i<len(pending):
                    if pending[i] in batch:
                        pending[i] = pending[-1]
                        pending.pop()
                    else: i+=1
                pending.extend(j for j in stage["added"] if kinds[j]!=4)
                array(waiting,[bodies[j] for j in pending])
                array(selected,[])
                put(sp+40,"4Q",minimum,flags,waiting,selected)
                native.call(0x10d8690,solver,inputs,store,offset)
                assert snapshot()==row["initial"]
                batch = ids(selected)
                stage.update(next=batch,after=order(),front=get(offset,"I")[0],marked=get(states,"8B"))
                assert len(row["stages"])<=6
            native.call(0x10d9270,solver,waiting)
            row["restored"] = snapshot()
            yield row
