"""SE BSSynchronizedClipGenerator: native event maps and private child calls."""
from collections import Counter
import json
from pathlib import Path
import struct
import sys

from unicorn import UC_HOOK_CODE, UC_PROT_EXEC, UC_PROT_READ, x86_const as x
from native_check import Native, PE, STACK, TLS
from native_machine import HEAP, STUB, QUEUE, allocator, graph_nodes, graph_steps, IndexedPoseJob, effect_registry
from native_spline import relocate, spline_scope
from native_tracks import Tracks, IDENTITY, CONTEXT, CHARACTER, REFERENCE, OUTPUT


class ParticipantJob(IndexedPoseJob):
    """Run the actual child generators and C41730 over the rebuilt graph."""
    collect = clockless = True
    methods = ["acquire", "retry", "release", "present", "marks", "prediction",
               "setOffset", "leave", "enter", "interrupt"]

    def __init__(self, fixture, row, graph, clips, tracks):
        from native_tree import blender_node, selector_node
        n, node, put = fixture.n, fixture.node, fixture.put
        super().__init__(n, graph, tracks)
        self.f = fixture
        self.clips = clips
        self.visits = []
        at = n.base+0xbe1c00
        self.visit_hook = n.u.hook_add(UC_HOOK_CODE, self.visit, begin=at, end=at)
        self.clip = clips[1]
        self.live = False
        self.initial_delay = self.delay = row["delay"]
        self.payloads = []
        self.hooks = [n.u.hook_add(UC_HOOK_CODE, method, begin=n.base+rva, end=n.base+rva)
                      for rva, method in ((0xaf2940, self.delivery), (0xbb11f0, self.destination))]
        self.calls = []
        self.stub = node+2048
        scene, provider, data = node+512, node+1024, node+4096
        self.root = group = node+0x2000 if row["layout"] else node
        if row["layout"] == 1:
            selector_node(n, group, [node, clips[3]])
        elif row["layout"] == 2:
            blender_node(n, group, [node, clips[3]], 0, [1, 1])
            put(group+384+64, "f", .375)
        put(graph+0x678, "Q", fixture.strings)
        put(CHARACTER+0x22, "h", -1)
        put(CHARACTER+0x140, "Q", node+0x3000)
        put(node+0x30a8, "f", 1)
        put(CHARACTER+0x180, "I", 1)
        put(CHARACTER+0x158, "QI", data+512, 1)
        put(data+512, "h", -1)
        for i in range(len(clips)):
            put(0x13e500+128*i+56, "QII", data+96*i, 2, 2)
            for j in range(2):
                put(data+96*i+48*j, "12f", i+j, *IDENTITY[1:])
        put(node+0x28, "B", 1)
        put(node+0x42, "B", 2)
        put(node+0x50, "Q", self.clip)
        put(node+0x64, "ffxBB", .125, .125, 1, row["root"])
        put(node+0x128, "h", 1)
        put(node+0x70, "Q", scene)
        put(scene, "Q", scene+64)
        put(provider, "Q", provider+64)
        put(n.base+0x325bb90, "Q", provider)
        n.u.mem_write(self.stub, b"\xc3"*len(self.methods))
        for i in range(len(self.methods)):
            obj, slot = (provider, i+1) if i < 3 else (scene, i)
            put(obj+64+slot*8, "Q", self.stub+i)
        self.service_hook = n.u.hook_add(UC_HOOK_CODE, self.service, begin=self.stub,
                                        end=self.stub+len(self.methods)-1)
        if row["mapped"]:
            put(graph+0xb8, "Q", fixture.symbols(len(row["names"]), shift=0))
        if row["annotations"]:
            self.annotations(row, 0x13e580, 0x13e100-384+64)

    def annotations(self, row, animation, slot):
        f = self.f
        n, put, track = f.n, f.put, f.node+0x4000
        symbols = track+0x800
        put(n.base+0x20bce00, "Q", STUB+64)
        put(n.base+0x325a808, "Q", f.node+0x8000)
        put(animation+40, "QII", track, 1, 1)
        count = len(row["annotations"])
        put(track, "QQII", track+32, track+64, count, count)
        n.u.mem_write(track+32, b"root\0")
        for i, tag in enumerate(row["annotations"]):
            text = track+256+i*64
            n.u.mem_write(text, tag["text"].encode("ascii")+b"\0")
            put(track+64+i*16, "f4xQ", tag["time"], text)
        ids = {s: i for i,s in enumerate(row["names"])}

        def lookup(u, pc, length, unused):
            text = bytes(u.mem_read(u.reg_read(x.UC_X86_REG_RDX), 128)).split(b"\0", 1)[0].decode("ascii")
            u.reg_write(x.UC_X86_REG_EAX, ids.get(text, -1))

        put(symbols, "Q", symbols+64)
        put(symbols+72, "Q", symbols+128)
        put(symbols+128, "B", 0xc3)
        hook = n.u.hook_add(UC_HOOK_CODE, lookup, begin=symbols+128, end=symbols+128)
        n.call(0xbbd0a0, slot, f.get(f.node+0x58, "Q")[0], symbols)
        n.u.hook_del(hook)

    def delivery(self, u, address, size, data):
        payload, = self.f.get(u.reg_read(x.UC_X86_REG_R8)+8, "Q")
        text = self.f.get(payload+16, "Q")[0] & ~1 if payload else None
        self.payloads.append(bytes(u.mem_read(text, 64)).split(b"\0")[0].decode("ascii") if text else None)

    def destination(self, u, address, size, data):
        if self.delay:
            output, = self.f.get(u.reg_read(x.UC_X86_REG_R9), "Q")
            self.f.put(output+64, "36fQ", *IDENTITY*3, 3)

    def service(self, u, pc, length, unused):
        op = self.methods[pc-self.stub]
        if op in ("acquire", "retry", "release") and not u.reg_read(x.UC_X86_REG_R9):
            assert u.reg_read(x.UC_X86_REG_R8) != self.clip
            u.reg_write(x.UC_X86_REG_EAX, 1)
            return
        if op == "setOffset":
            assert u.reg_read(x.UC_X86_REG_XMM1) & 0xffffffff == 0
        else:
            self.calls.append(op)
        if op in ("acquire", "retry"):
            self.delay = self.initial_delay if op == "acquire" else self.delay-1
            self.f.put(self.clip+0x30, "Q", 8 if self.delay else 1)
            u.reg_write(x.UC_X86_REG_EAX, int(not self.delay))
            self.live = True
        elif op == "release":
            self.live = False
        elif op in ("marks", "present"):
            u.reg_write(x.UC_X86_REG_EAX, int(self.ready if op == "marks" else self.present))
        elif op == "prediction":
            u.reg_write(x.UC_X86_REG_XMM0, 0)

    def leaf(self, u, address, size, data):
        pass  # allow AE87D0 to sample each interleaved binding

    def visit(self, u, address, size, data):
        self.visits.append("clip"+str(self.clips.index(u.reg_read(x.UC_X86_REG_R9))))

    def begin(self, ready, present):
        self.ready, self.present = ready, present
        self.calls.clear()
        self.visits.clear()
        self.payloads.clear()

    def snapshot(self):
        self.generate()
        return dict(entries=self.visits.copy(), calls=self.calls.copy(), payloads=self.payloads.copy(),
                    local=self.f.get(self.clip+0xf0, "f")[0] if self.live and not self.delay else None,
                    output=list(self.f.get(self.output+80, "3i4x7i")), bone=list(self.f.get(self.output+176, "3i4x7i")))

    def close(self):
        self.f.put(self.native.base+0x325bb90, "Q", 0)
        self.native.u.hook_del(self.service_hook)
        self.native.u.hook_del(self.visit_hook)
        for hook in self.hooks:
            self.native.u.hook_del(hook)
        super().close()


class WrapperJob:
    """Install a synchronized state before the first BCEDB0 wrapper call."""
    def __init__(self, fixture, row):
        self.f, self.row, self.frames = fixture, row, row["frames"]
        self.job = None

    def inputs(self):
        r = self.row
        return list(zip(r["times"], r["ids"])), dict(seconds=r["seconds"], mode=r["mode"], loop=False)

    def install(self, graph, tracks, skeleton):
        f, put = self.f, self.f.put
        clips = [0x13c010+i*0x210 for i in range(4)]
        self.job = ParticipantJob(f, self.row, graph, clips, tracks)
        # Skyrim activation has already drained the initial enter notices.
        put(QUEUE+12, "III", 0, 0, 0)
        put(skeleton+0x18, "QI", f.node+0x1200, 1)
        put(0x138558+128, "Q", self.job.root)
        for i, event in enumerate(self.row["route"]):
            array = 0x139000+(i+1)*0x500
            put(array+24, "I", 1)
            put(array+80, "i", event)
        # Private authored triggers, translated in BB1750 before BCCEA0.
        put(0x13e900+72, "i", 6)
        put(0x13e900+104, "i", 8)

    def begin(self, step, world, frame):
        inputs = self.frames[step]
        self.job.begin(inputs["ready"], inputs["present"])
        self.f.put(frame+0x2a, "B", inputs["force"])
        if inputs["input"] is not None:
            self.f.put(world, "3i4x7i4x", *inputs["input"])

    def read(self, wrapper, pose, world, state, passes, event, updates, discarded):
        job, get = self.job, self.f.get
        assert len(updates) <= 1
        buf, = get(get(wrapper+0x220, "Q")[0], "Q")

        def raw(ptr):
            return list(get(ptr, "3i4x7i"))

        node = self.f.node
        return dict(state=state, passes=passes.copy(), discarded=discarded.copy(),
                    mark=[get(node+0x110, "i")[0], *get(node+0x12a, "3B")] if job.live else None,
                    calls=job.calls.copy(), elapsed=updates[0] if updates else None,
                    local=get(job.clip+0xf0, "f")[0] if job.live and not job.delay else None,
                    output=raw(buf+64), extracted=raw(buf+112), bone=raw(buf+160),
                    character=raw(world), published=raw(pose),
                    sink=list(struct.unpack("<12i", struct.pack("<12f", *event))))

    def close(self):
        if self.job:
            self.job.close()


class Fixture:
    def __init__(self, exe):
        pe = PE(exe)
        n = self.n = Native(exe)
        allocator(n)
        u, base = n.u, n.base
        self.put = n.movement.put
        self.node = 0x1900000
        self.strings = self.node + 0x10000
        u.mem_map(self.node, 0x100000)
        for page in (0x1a02000, 0xbbc000, 0xbe4000, 0xb2b000, 0xaf9000,
                     0xb2e000, 0xb2f000, 0xbc8000, 0xbfa000, 0xbe8000, 0xbe2000,
                     0x1b4000, 0xbe9000, 0xbea000, 0xbeb000):
            if not any(a <= base+page <= b for a,b,_ in u.mem_regions()):
                u.mem_map(base+page, 4096, UC_PROT_READ | UC_PROT_EXEC)
                off = pe.va2off(base+page)
                u.mem_write(base+page, pe.d[off:off+4096])
        table = base+0x1a02df8
        assert table in pe.rtti_vftables("BSSynchronizedClipGenerator")
        for slot, method in ((4, 0xbb0910), (5, 0xbb0c80), (7, 0xbb0b90), (23, 0xbb11f0)):
            assert pe.qword(table+8*slot) == base+method
        assert pe.cstr(pe.qword(base+0x20c59e8)) == "NPC"
        assert pe.cstr(pe.qword(base+0x20c59f0)) == "PairEnd"
        assert pe.cstr(pe.qword(base+0x20c59f8)) == "NPC"
        assert pe.cstr(base+pe.qword(base+0x17c9120)+2) == "strncmp"

    def reset(self, names, prefix):
        node, put, u = self.node, self.put, self.n.u
        put(STUB+32, "Q", HEAP)
        u.mem_write(node, bytes(0x10000))
        put(node, "Q", self.n.base+0x1a02df8)
        cursor = self.strings+0x40000

        def string(s):
            nonlocal cursor
            data = s.encode("ascii")+b"\0"
            ptr = cursor
            cursor += (len(data)+1) & ~1
            assert cursor <= self.strings+0x50000
            u.mem_write(ptr, data)
            return ptr

        put(node+0x58, "Q", 0 if prefix is None else string(prefix))
        assert len(names) <= 4096
        put(self.strings+16, "QII", self.strings+64, len(names), len(names))
        for i, name in enumerate(names):
            put(self.strings+64+8*i, "Q", string(name) | (i&1))

    def get(self, ptr, fmt):
        return struct.unpack("<"+fmt, self.n.u.mem_read(ptr, struct.calcsize("<"+fmt)))

    def bindings(self, rows):
        # A combined pose can be wider than the default 8 KiB slab.
        # Also relocate the timer stream (+8); C4CD13 writes to it
        # after decoding and before B1D750 scatters the sampled pose.
        self.put(TLS+8, "4Q", TLS+0x9000, 0x8000, TLS+0x1000, TLS+0x9000)
        with spline_scope(self.n):
            return self.check_bindings(rows, Path(sys.argv[3]).resolve())

    def check_bindings(self, rows, meshes):
        counts = Counter()
        n, put, node = self.n, self.put, self.node
        rig, source, animation, child, control, mark, stub = (node+i*512 for i in range(1,8))
        bones, tracks, names = node+0x10000, node+0x20000, node+0x30000
        out = 0x13b000
        marks = []

        def capture(u, pc, length, unused):
            assert u.reg_read(x.UC_X86_REG_RCX) == anim
            assert u.reg_read(x.UC_X86_REG_XMM1) & 0xffffffff == 0
            assert u.reg_read(x.UC_X86_REG_R9D) == 1
            assert self.get(u.reg_read(x.UC_X86_REG_RSP)+40, "Q") == (mark,)
            marks.append(self.get(u.reg_read(x.UC_X86_REG_R8), "H")[0])

        n.u.hook_add(UC_HOOK_CODE, capture, begin=stub, end=stub)
        n.u.hook_add(UC_HOOK_CODE, capture, begin=n.base+0xc4cd50, end=n.base+0xc4cd50)
        for row in map(json.loads, rows):
            counts["nodes"] += row.get("nodes", 0)
            if row.get("missing"):
                counts["missing"] += row["nodes"]
                continue
            self.reset([], row["prefix"])
            prefix, = self.get(node+0x58, "Q")
            cursor = names
            anim, binding = animation, source
            if "asset" in row:
                path = (meshes / row["asset"]).resolve()
                assert path.is_relative_to(meshes)
                binding = relocate(n, path.read_bytes(), 0x1010000, 0x100000)
                anim, = self.get(binding+24, "Q")
                assert self.get(anim+24, "I") == (row["transforms"],)
                assert self.get(binding+40, "I") == (row["original"],)
            for ptr, array, field, stride in ((rig, bones, "bones", 16), (anim, tracks, "tracks", 24)):
                strings = row[field]
                assert len(strings)*stride <= 65536
                put(ptr+40, "QII", array, len(strings), len(strings))
                for i, name in enumerate(strings):
                    raw = (name or "").encode("ascii")+b"\0"
                    put(array+i*stride, "Q", cursor | (i&1))
                    n.u.mem_write(cursor, raw)
                    cursor += (len(raw)+1) & ~1
            assert cursor < self.strings+0x40000
            width, size = row["transforms"], len(row["bones"])
            put(animation, "Q", stub+16)
            put(stub, "B", 0xc3)
            put(stub+16+48, "Q", stub)
            put(animation+24, "I", width)
            put(source+24, "Q8xI", animation, row["original"])
            n.call(0xbbc840, rig, binding, prefix, limit=20000000)
            private = n.u.reg_read(x.UC_X86_REG_RAX)
            obj, array, length = self.get(private+24, "QQI")
            assert obj == anim and length == len(row["trackToBone"]), (row.get("name"), length)
            assert self.get(private+56, "I") == (0,)
            if length:
                assert list(self.get(array, f"{length}h")) == row["trackToBone"], row.get("name")
            counts["bindings"] += 1
            counts["mapWords"] += length
            counts["implicit"] += length == 0
            put(node+0x50, "Q", child)
            put(child+0x88, "Q", control)
            put(control+56, "Q", private)
            marks.clear()
            n.call(0xbb1300, node, 0, mark, limit=500000)
            assert n.u.reg_read(x.UC_X86_REG_AL) == bool(marks)
            assert marks == ([] if row["markTrack"] == -1 else [row["markTrack"]]), row.get("name")
            counts["markSamples"] += len(marks)
            if marks and "asset" in row:
                assert list(self.get(mark, "3i4x7i")) == row["mark"], (row["asset"], row["markTrack"])
                counts["splineMarks"] += 1
            for frame in row.get("frames", []):
                t = Tracks(n, [IDENTITY]*size)
                t.bound_clip(binding, frame["time"], out)
                n.call(0xbfd590, 0x138200, private)
                assert n.u.mem_read(0x138200+0x18, 8) != bytes(8)
                n.offset(0)
                n.call(0xae87d0, 0x138000, CONTEXT, 0, out, limit=1500000)
                output = out+176
                valid = int.from_bytes(n.u.mem_read(output+48*size, 4*(1+size//32)), "little") & ((1 << (size+1))-1)
                if frame.get("rejected"):
                    assert any(valid >> i & 1 and any(w & 0x7f800000 == 0x7f800000
                        for w in self.get(output+48*i, "3i4x7i")) for i in range(size)), row["name"]
                    counts["nonfinite"] += 1
                    continue
                assert valid == sum(1 << i for i in frame["valid"]) | (frame["dense"] << size)
                for i, t in enumerate(frame["output"]):
                    assert list(self.get(output+48*i, "3i4x7i")) == t, (row["name"], i)
                counts["scatters"] += 1
                counts["locals"] += size
                counts["written"] += len(frame["valid"])
        assert counts["bindings"]
        return counts

    def requests(self, rows):
        n, put, get, base = self.n, self.put, self.get, self.node
        u = n.u
        for page in (0x3204000, 0x369a000, 0xbc5000, 0xecd000):
            if not any(a <= n.base+page <= b for a,b,_ in u.mem_regions()):
                u.mem_map(n.base+page, 4096)
        provider, table, wrapper, graph, project, entries, array, holder, waiting, manager = (
            base+i*1024 for i in range(1, 11))
        character = wrapper+0xc0
        tls, stub = base+0x3000, base+0x4000
        handles = [base+0x5000+512*i for i in range(9)]
        u.reg_write(x.UC_X86_REG_GS_BASE, tls)
        # Empty resource manager cache, successful existence query, supplied
        # asynchronous backend. Keep the actual lock and heap routines.
        put(n.base+0x32045f0, "Q", manager)
        put(n.base+0x17c8440, "Q", stub)
        u.mem_write(n.base+0xecd760, b"\xb0\x01\xc3")
        put(n.base+0xbc5230, "B", 0xc3)

        def start(u, address, length, data):
            first, second, i = get(u.reg_read(x.UC_X86_REG_RCX), "3I")
            assert (first, second) == (75, 43)
            assert u.reg_read(x.UC_X86_REG_RDX) == provider+32
            starts.append(i)
            if i != row["refused"]:
                put(provider+32, "Q", handles[i])
                put(handles[i]+12, "I", 0x10000065)
            u.reg_write(x.UC_X86_REG_EAX, 1 if i == row["refused"] else 6)

        def load(u, address, length, data):
            loads[handles.index(u.reg_read(x.UC_X86_REG_RCX)-64)] += 1

        u.hook_add(UC_HOOK_CODE, start, begin=n.base+0xbc5230, end=n.base+0xbc5230)
        u.hook_add(UC_HOOK_CODE, load, begin=stub+16, end=stub+16)
        counts = Counter()
        for row in map(json.loads, rows):
            self.reset([], None)
            loads = [0]*len(handles)
            u.mem_write(stub, b"\xb8\x03\x00\x00\x00\xc3")
            put(stub+16, "B", 0xc3)
            put(tls+0x58, "Q", tls+128)
            put(tls+128, "Q", tls+256)
            put(tls+256+0x768, "I", 17)
            put(CONTEXT, "Q", character)
            put(character+0x58, "Q", graph)
            put(graph+0x30, "Q", wrapper)
            put(wrapper+0x200, "Q", project)
            put(project+0x40, "Q8xI", entries, len(handles))
            put(project+0x68, "I", 1)
            put(character+0x68, "Q", holder)
            put(holder+16, "QII", array, len(handles), len(handles))
            put(manager+0x110, "QI", manager+512, 16)
            put(provider+0x38, "QII", waiting, 32, 0)
            put(provider+0x50, "QII", table, 32, 0)
            for i, h in enumerate(handles):
                put(entries+i*32, "3I", 75, 43, i)
                put(array+i*8, "Q", h+320)
                put(h+40, "Q", h+64)
                put(h+64, "Q", h+128)
                put(h+128+96, "Q", stub+16)
            for j, step in enumerate(row["frames"]):
                starts = []
                clip = base+0x8000+256*step["clip"]
                put(clip+0x70, "h", step["index"])
                before, = get(provider+32, "Q")
                if step["finish"] and before:
                    put(before+12, "I", 0x30000065)
                    counts["completions"] += 1
                action = step["action"]
                rva = {"Acquire": 0xbe8630, "Retry": 0xbe87d0, "Release": 0xbe8940}[action]
                n.call(rva, provider, CONTEXT, clip)
                assert get(provider+20, "II") == (0, 0) and get(tls+256+0x768, "I") == (17,)
                if action != "Release":
                    expected = {4: -1, 8: 0, 12: 1}[step["use"]]
                    assert u.reg_read(x.UC_X86_REG_EAX) == expected & 0xffffffff, (row["seed"], j, step)
                active, = get(provider+32, "Q")
                pending = [list(get(waiting+16*i, "I8xI"))[::-1] for i in range(get(provider+72, "I")[0])]
                ready = [list(get(table+24*i+16, "IH")) for i in range(get(provider+96, "I")[0])]
                for i, (key, users) in enumerate(ready):
                    assert get(table+24*i, "Q") == (handles[key],)
                actual = dict(starts=starts, use=get(clip+48, "Q")[0], loads=loads, waiting=pending, ready=ready,
                              active=list(get(provider+48, "IH")) if active else None,
                              counts=[get(entries+i*32+24, "I")[0] for i in range(len(handles))])
                for field, value in actual.items():
                    assert value == step[field], (row["seed"], j, action, field, value, step[field])
                for i, count in enumerate(actual["counts"]):
                    assert get(entries+32*i+16, "Q") == (handles[i] if count else 0,)
                counts[action] += 1
                counts["starts"] += len(starts)
                counts["refused"] += starts.count(row["refused"])
                counts["heapRows"] += len(pending)
                counts["readyRows"] += len(ready)
            counts["schedules"] += 1
        assert counts["schedules"]
        return counts

    def resident(self, rows):
        n, put, get, base = self.n, self.put, self.get, self.node
        u = n.u
        for page in (0x3204000, 0x369a000):
            if not any(a <= n.base+page <= b for a,b,_ in u.mem_regions()):
                u.mem_map(n.base+page, 4096)
        provider, table, wrapper, graph, project, bits, counters, array, rig, holder, original = (
            base+i*1024 for i in range(1, 12))
        private, slots = [base+0x3000, base+0x3200], [base+0x3400, base+0x3600]
        handles = [base+0x3800, base+0x3c00]
        entries = base+0x4000
        character = wrapper+0xc0
        bindings = [h+512 for h in handles]
        animations = [h+640 for h in handles]
        tls, stub, label = base+0x5000, base+0x6000, base+0x6100
        assert get(n.base+0x1a09890+8, "3Q") == tuple(n.base+r for r in (0xbe8630, 0xbe87d0, 0xbe8940))
        u.reg_write(x.UC_X86_REG_GS_BASE, tls)

        def loaded(u, address, length, data):
            loads[handles.index(u.reg_read(x.UC_X86_REG_RCX)-64)] += 1

        u.hook_add(UC_HOOK_CODE, loaded, begin=stub, end=stub)
        counts = Counter()
        for row in map(json.loads, rows):
            self.reset([], None)
            u.mem_write(base+0x10000, bytes(0x10000))
            index = row["index"]
            key = tuple(row["key"][k] for k in ("first", "second", "third"))
            loads = [0, 0]
            put(tls+0x58, "Q", tls+128)
            put(tls+128, "Q", tls+256)
            put(tls+256+0x768, "I", 17)
            put(stub, "B", 0xc3)
            put(n.base+0x325a808, "Q", base+0x8000)
            put(n.base+0x32705e0, "Q", label)
            u.mem_write(label, b"hkaAnimationContainer\0")
            # No registered runtime class: B2EF70 falls back to the
            # named variant's type string.
            put(n.base+0x3270910, "Q", label+64)
            put(label+64, "Q", label+128)
            put(label+128+32, "Q", stub+16)
            u.mem_write(stub+16, b"\x31\xc0\xc3")
            put(CONTEXT, "Q", character)
            put(character+0x58, "Q", graph)
            put(graph+0x30, "Q", wrapper)
            put(wrapper+0x200, "Q", project)
            put(project+0x40, "Q8xI", entries, index+1)
            put(entries+index*32, "3I", *key)
            put(project+0x60, "QI", 0 if index < 32 else bits, 1+index//32)
            put(project+0x130, "Q8xI", counters, 2)
            put(character+0x50, "Q", rig+128)
            put(rig+160, "Q", rig)
            put(rig+40, "QII", rig+256, 1, 1)
            put(rig+256, "Q", label)
            put(character+0x68, "Q", holder)
            put(holder+16, "QII", array, index+3, index+3)
            put(array+8*index, "3Q", original, *slots)
            put(provider+0x50, "Q8xI", table, 3)
            put(table, "Q3I", handles[1], *key[:2], key[2]+1)
            put(table+48, "Q3I", handles[1], *key)
            for i, h in enumerate(handles):
                put(private[i]+0x128, "h", index+1+i)
                put(h+12, "I", 100)
                put(h+40, "Q", h+64)
                put(h+64, "Q", h+128)
                put(h+128+96, "Q", stub)
                put(h+96, "Q", 0 if not i and row["missing"] == 1 else h+256)
                put(h+256, "QI", h+288, 1)
                put(h+296, "QQ", label, h+352)
                put(h+352+48, "QI", h+448, 0 if not i and row["missing"] == 2 else 1)
                put(h+448, "Q", bindings[i])
                put(bindings[i]+24, "Q", animations[i])
                put(animations[i]+24, "I", 1)
            for j, step in enumerate(row["frames"]):
                clip = base+0x10000+128*step["clip"]
                put(clip+0x70, "h", index)
                slot, resource = step["slot"], step["resource"]
                sync = private[slot] if slot >= 0 else 0
                if sync:
                    put(sync+0x50, "Q", clip)
                if resource >= 0:
                    put(table+24, "Q3I", handles[resource], *key)
                    n.call(0xbe8630, provider, CONTEXT, clip, sync)
                    assert u.reg_read(x.UC_X86_REG_EAX) == 1
                else:
                    n.call(0xbe8940, provider, CONTEXT, clip, sync)
                assert get(tls+256+0x768, "I") == (17,)
                owner, count = get(entries+32*index+16, "QI")
                for h in handles:
                    assert get(h+12, "I") == (100+(h == owner),)
                pointers = [get(s+16, "Q")[0] for s in slots]
                word, = get(project+0x60 if index < 32 else bits+4*(index//32), "I")
                actual = dict(loads=loads, use=get(clip+48, "Q")[0], owner=handles.index(owner) if owner else -1,
                              binding=([0]+bindings).index(get(original+16, "Q")[0])-1,
                              count=count, seen=bool(word & (1 << (index%32))),
                              counters=list(get(counters, "2B")), retained=list(map(bool, pointers)),
                              attached=[([0]+animations).index(get(p+24, "Q")[0])-1 if p else -1 for p in pointers])
                for field, value in actual.items():
                    assert value == step[field], (index, row["missing"], j, field, value, step[field])
                counts["calls"] += 1
                counts["refused"] += actual["use"] == 4
                counts["attached"] += sum(i >= 0 for i in actual["attached"])
            counts["loads"] += sum(loads)
            counts["schedules"] += 1
        assert counts["schedules"]
        return counts

    def slots(self, rows):
        counts = Counter()
        n, put, node = self.n, self.put, self.node
        u = n.u
        rig, source, anim, child, holder, original, slot, symbols = (node+i*512 for i in range(1,9))
        bones, tracks, names = node+0x10000, node+0x20000, node+0x30000
        records, stub = node+0x40000, node+0x9000
        put(n.base+0x20bce00, "Q", STUB+64)
        put(n.base+0x325a808, "Q", node+0x8000)  # single-threaded payload references

        def text(ptr):
            return bytes(u.mem_read(ptr, 128)).split(b"\0", 1)[0].decode("ascii")

        def lookup(u, pc, length, unused):
            assert u.reg_read(x.UC_X86_REG_RCX) == symbols
            name = text(u.reg_read(x.UC_X86_REG_RDX))
            requests.append(name)
            u.reg_write(x.UC_X86_REG_EAX, ids.get(name, -1))

        u.hook_add(UC_HOOK_CODE, lookup, begin=stub, end=stub)
        for row in map(json.loads, rows):
            self.reset([], row["prefix"])
            requests = []
            ids = {s: i for i,s in enumerate(row["names"])}
            cursor = names

            def string(s):
                nonlocal cursor
                p = cursor
                raw = (s or "").encode("ascii")+b"\0"
                cursor += (len(raw)+1) & ~1
                assert cursor <= records
                u.mem_write(p, raw)
                return p

            assert len(row["bones"])*16 <= 65536 and len(row["tracks"])*24 <= 65536
            put(rig+40, "QII", bones, len(row["bones"]), len(row["bones"]))
            for i, name in enumerate(row["bones"]):
                put(bones+16*i, "Q", string(name))
            put(anim+24, "I", row["transformCount"])
            put(anim+40, "QII", tracks, len(row["tracks"]), len(row["tracks"]))
            entry = records
            for i, track in enumerate(row["tracks"]):
                size = len(track["entries"])
                put(tracks+24*i, "QQII", string(track["name"]), entry, size, size)
                for tag in track["entries"]:
                    assert entry+16 <= node+0x50000
                    put(entry, "f4xQ", tag["time"], string(tag["text"]) | (i&1))
                    entry += 16
                    counts["annotations"] += 1
            put(symbols, "Q", symbols+64)
            put(symbols+72, "Q", stub)
            put(stub, "B", 0xc3)
            put(node+0x50, "Q", child)
            put(node+0x128, "h", -1)
            put(child+0x70, "h", 0)
            put(source+24, "Q", anim)
            put(original+16, "Q", source)
            put(holder+16, "QII", holder+128, 1, 2)
            put(holder+128, "Q", original)
            put(CHARACTER+0x50, "Q", CHARACTER+0x100)
            put(CHARACTER+0x120, "Q", rig)
            put(CHARACTER+0x68, "Q", holder)
            # Execute the append with an already reserved array and one
            # ordinary character slot. The callback supplies name lookup.
            n.call(0xaf9940, slot)
            for reg, value in ((x.UC_X86_REG_RSI, holder), (x.UC_X86_REG_R14, slot),
                               (x.UC_X86_REG_RDI, node), (x.UC_X86_REG_EDX, 1)):
                u.reg_write(reg, value)
            u.emu_start(n.base+0xbe49bb, n.base+0xbe49e3, count=32)
            assert self.get(node+0x128, "h") == (1,)
            assert self.get(holder+136, "Q") == (slot,) and self.get(holder+24, "I") == (2,)
            n.call(0xbbc660, CHARACTER, node, symbols, limit=20000000)
            assert u.reg_read(x.UC_X86_REG_EAX) == 1
            private, data, size = self.get(slot+16, "QQI")
            obj, array, length = self.get(private+24, "QQI")
            assert obj == anim and list(self.get(array, f"{length}h") if length else ()) == row["trackToBone"]
            assert requests == row["requests"], (row["path"], requests, row["requests"])
            assert size == len(row["tags"]), (row["path"], size)
            identity = bytes(u.mem_read(data, 24*size)) if size else b""
            for i, tag in enumerate(row["tags"]):
                when, event, payload = self.get(data+24*i, "i4xi4xQ")
                assert struct.pack("<i", when) == struct.pack("<f", tag["time"])
                assert event == tag["eventId"]
                actual = text(self.get(payload+16, "Q")[0] & ~1) if payload else None
                assert actual == tag["payload"], (tag, actual)
                counts["payloads"] += payload != 0
            n.call(0xbbc7c0, CHARACTER, node)
            assert self.get(private+24, "Q") == (0,)
            put(source+24, "Q", anim+256)
            n.call(0xbbc660, CHARACTER, node, symbols)
            assert self.get(private+24, "QQI") == (anim+256, array, length)
            assert self.get(slot+16, "QQI") == (private, data, size)
            assert not size or bytes(u.mem_read(data, 24*size)) == identity
            assert requests == row["requests"]
            counts["slots"] += 1
            counts["stock"] += row["path"] is not None
            counts["requests"] += len(requests)
            counts["resolved"] += size
        assert counts["slots"]
        return counts

    def graphs(self, rows):
        counts = Counter()
        for row in map(json.loads, rows):
            self.reset(row["names"], row["prefix"])
            frames = [(s["input"], s["delta"], s["ready"], s["present"]) for s in row["frames"]]
            result = graph_steps(self.n, list(zip(row["times"], row["ids"], strict=True)), frames,
                                 starts=[0]*4, loop=False, seconds=row["seconds"], mode=row["mode"], horizons=True,
                                 participant=lambda *args: ParticipantJob(self, row, *args))
            for i, (actual, step) in enumerate(zip(result["rows"], row["frames"], strict=True)):
                deadline, controls = result["horizons"][i+1]
                assert struct.pack("<f", deadline) == struct.pack("<f", step["deadline"]), (row["seed"], i, deadline, step["deadline"])
                assert all(k != 1 for k, _, _ in controls)
                observed = dict(state=actual[0], clocks=[dict(clip=f"clip{k}", local=v) for k,v in actual[2]],
                                queued=actual[3], before=actual[4], after=actual[5], **actual[14])
                observed["entries"] = [dict(clip=name, words=list(struct.unpack("<4i", struct.pack("<4f", *values))))
                                       for name, values in zip(observed["entries"], actual[13], strict=True)]
                for field, value in observed.items():
                    assert value == step[field], (row["seed"], i, field, value, step[field])
                counts["frames"] += 1
                counts["live"] += observed["local"] is not None
                counts["visits"] += len(actual[13])
                counts["clocks"] += len(actual[2])
                counts["events"] += len(actual[4])+len(actual[5])
                counts["payloads"] += sum(p is not None for p in observed["payloads"])
                counts.update(observed["calls"])
            counts["schedules"] += 1
        assert counts["schedules"]
        return counts

    def wrappers(self, rows):
        from native_pump import schedule
        counts = Counter()
        for row in map(json.loads, rows):
            self.reset(row["names"], row["prefix"])
            job = WrapperJob(self, row)
            actual = list(schedule(self.n, row["distance"], row["dt"], None, False, False, participant=job))
            for i, (observed, expected) in enumerate(zip(actual, job.frames, strict=True)):
                for field, value in observed.items():
                    if field in ("local", "elapsed") and expected[field] is not None:
                        expected[field], = struct.unpack("<f", struct.pack("<f", expected[field]))
                    assert value == expected[field], (row["seed"], i, field, value, expected[field])
                counts["frames"] += 1
                counts["reuse"] += observed["elapsed"] is None
                counts["zero"] += observed["elapsed"] == 0
                counts["passes"] += len(observed["passes"])
                counts["deliveries"] += sum(map(len, observed["passes"]))
                counts.update(observed["calls"])
            counts["schedules"] += 1
        assert counts["schedules"]
        return counts

    def players(self, rows):
        counts = Counter()
        n, node, put = self.n, self.node, self.put
        scene, provider, stub = node+512, node+1024, node+2048
        clip, graph, anim, data = 0x13c010, 0x131000, 0x13e500, 0x139000
        calls = []
        methods = ["acquire", "retry", "release", "present", "marks", "prediction",
                   "setOffset", "leave", "enter", "interrupt"]

        def service(u, pc, length, unused):
            nonlocal retries
            op = methods[pc-stub]
            if op != "setOffset":
                calls.append(op)
            if op in ("acquire", "retry", "release"):
                assert u.reg_read(x.UC_X86_REG_R9) == node
                assert u.reg_read(x.UC_X86_REG_R8) == clip
                if op == "release":
                    assert self.get(clip+0x30, "Q") == (8 if retries < row["delay"] else 1,)
                    return
                retries += op == "retry"
                ok = retries >= row["delay"]
                put(clip+0x30, "Q", 1 if ok else 8)
                u.reg_write(x.UC_X86_REG_EAX, int(ok))
            elif op in ("present", "marks"):
                u.reg_write(x.UC_X86_REG_EAX, int(step["ready" if op == "marks" else "present"]))
            elif op == "setOffset":
                assert u.reg_read(x.UC_X86_REG_XMM1) & 0xffffffff == struct.unpack("<I", struct.pack("<f", step["offset"]))[0]
                counts["offsets"] += 1
            elif op == "prediction":
                u.reg_write(x.UC_X86_REG_XMM0, struct.unpack("<I", struct.pack("<f", step["offset"]*.5))[0])
            elif op == "interrupt":
                assert u.reg_read(x.UC_X86_REG_RDX) == CHARACTER

        def child(u, pc, length, unused):
            if pc == n.base+0xae7b20:
                assert self.get(clip+0x70, "h") == (0,)
                counts["activations"] += 1
            elif pc == n.base+0xae85b0:
                assert self.get(clip+0x30, "Q") == (0,)
                counts["retirements"] += 1
            elif pc == n.base+0xae8210:
                counts["advances"] += 1
            else:
                counts["generations"] += 1

        n.u.hook_add(UC_HOOK_CODE, service, begin=stub, end=stub+len(methods)-1)
        for rva in (0xae7b20, 0xae85b0, 0xae8210, 0xae87d0):
            n.u.hook_add(UC_HOOK_CODE, child, begin=n.base+rva, end=n.base+rva)
        for row in map(json.loads, rows):
            self.reset(row["names"], row["prefix"])
            t = Tracks(n, [IDENTITY])
            t.graph([clip])
            effect_registry(n)
            put(CONTEXT+8, "Q", graph)
            put(CHARACTER+128, "Q", QUEUE)
            cues = list(zip(row["times"], row["ids"], strict=True))
            graph_nodes(n, graph, [clip], [clip], [0], row["loop"], [(1,row["speed"],[])], cues, False)
            if row["motion"]:
                frame = data + 512
                put(anim + 0x20, "Q", frame)
                put(frame, "Q8x4f4ff4xQII", n.base + 0x1a0c048, 0,0,1,0, 0,1,0,0,
                    1, frame+128, len(row["samples"]), len(row["samples"]))
                for j, sample in enumerate(row["samples"]):
                    put(frame+128+16*j, "4f", *sample)
                put(clip+0x73, "B", row["mapped"])
            put(graph+0x678, "Q", self.strings)
            put(CHARACTER+0x22, "h", -1)
            put(CHARACTER+0x140, "Q", 0x138800)
            put(0x1388a8, "f", 1)
            put(CHARACTER+0x180, "I", 1)
            put(CHARACTER+0x158, "QI", data+256, 1)
            put(data+256, "h", -1)
            put(REFERENCE-48, "3i4x7i4x", *row["start"])
            put(anim+56, "QII", data, 2, 2)
            for i, key in enumerate(row["keys"]):
                put(data+48*i, "3i4x7i4x", *key)
            put(node+0x50, "Q", clip)
            put(node+0x64, "ffxBB", row["duration"], row["tolerance"], row["reorient"], row["root"])
            put(node+0x128, "h", 0)
            put(clip+0x70, "h", 3)  # restored after private slot zero activates
            put(node+0x70, "Q", scene)
            put(scene, "Q", scene+64)
            put(provider, "Q", provider+64)
            put(n.base+0x325bb90, "Q", provider)
            n.u.mem_write(stub, b"\xc3"*len(methods))
            for i in range(len(methods)):
                obj, slot = (provider, i+1) if i < 3 else (scene, i)
                put(obj+64+slot*8, "Q", stub+i)
            mapper = self.symbols(len(row["names"]), shift=0) if row["mapped"] else 0
            put(QUEUE, "QIIIIQB", QUEUE+64, 128, 0, 0, 0, mapper, 0)
            retries = 0
            calls.clear()
            n.call(0xbb0910, node, CONTEXT)
            assert calls == row["entered"], calls
            assert self.get(clip+0x70, "h") == (3,)
            for offset in (0x80, 0xb0):
                assert list(self.get(node+offset, "3i4x7i")) == row["start"]
            assert self.get(node+0xe0, "3f4x7f") == tuple(IDENTITY[:3]+IDENTITY[4:11])
            put(node+0xb0, "3i4x7i4x", *row["end"])
            for i, step in enumerate(row["frames"]):
                key = row["seed"], i
                calls.clear()
                before = step["before"]
                put(QUEUE, "QIIIIQB", QUEUE+64, 128, 0, len(before), len(before), mapper, 0)
                for j, event in enumerate(before):
                    put(QUEUE+64+24*j, "i20x", event)
                put(REFERENCE-48, "3i4x7i4x", *step["world"])
                n.call(0xbb0c80, node, CONTEXT, xmm2=step["delta"])
                assert self.get(clip+0x70, "h") == (3,)
                if step["local"] is not None:
                    assert self.get(clip+0xf0, "f") == (step["local"],), (key, self.get(clip+0xf0, "f"), step["local"])
                assert n.u.mem_read(node+0x110, 4) == struct.pack("<f", step["fraction"]), key
                assert self.get(node+0x12a, "3B") == (step["atMark"], step["allInScene"], step["allAtMarks"]), key
                head, _, length = self.get(QUEUE+12, "iii")
                actual = [self.get(QUEUE+64+24*((head+j)%128), "i")[0] for j in range(length)]
                assert actual == step["events"], (key, actual, step["events"])
                t.output(OUTPUT)
                put(OUTPUT+80, "3i4x7i4x", *row["start"])
                put(OUTPUT+128, "12f", *IDENTITY)
                put(OUTPUT+176, "48xQ", 0)
                n.offset(step["offset"])
                n.call(0xbb11f0, node, CONTEXT, 0, OUTPUT)
                assert calls == step["calls"], (key, calls, step["calls"])
                for j, field in enumerate(("output", "extracted", "bone")):
                    words = list(self.get(OUTPUT+80+48*j, "3i4x7i"))
                    assert words == step[field], (key, field, words, step[field])
                assert self.get(OUTPUT+224, "I")[0] & 3 == step["valid"] | (step["dense"] << 1), key
                counts["frames"] += 1
                counts["waits"] += step["local"] is None
                counts["atMark"] += step["atMark"]
                counts["events"] += length
                counts["root"] += row["root"] and (step["atMark"] or not step["allInScene"])
            calls.clear()
            n.call(0xbb0b90, node, CONTEXT)
            assert calls == row["exit"], (key, calls, row["exit"])
            counts["interruptions"] += "interrupt" in calls
            counts["schedules"] += 1
        assert counts["schedules"]
        return counts

    def symbols(self, count, shift=3):
        # A nonidentity permutation lets the same two maps exercise
        # both orientations of hkbEventQueue's translation byte.
        ptr = self.node+0x60000
        table, values = ptr+0x10000, ptr+0x100
        self.n.u.mem_write(table, b"\xff"*0x20000)
        self.put(ptr+16, "QIIQII", values, count, count, table, 0, 8191)
        for i in range(count):
            key = (i+shift) % count
            self.put(values+i*4, "i", key)
            self.n.call(0xaa6a60, ptr+32, 0, key+1, i)
        return ptr

    def events(self, rows):
        counts = Counter()
        files = set()
        for row in map(json.loads, rows):
            names = row["names"]
            count = len(names)
            self.reset(names, row["prefix"])
            self.n.call(0xbb15e0, self.node, self.strings, limit=50000000)
            address, = self.get(self.node+0x120, "Q")
            table, size, mask = self.get(address, "QIi")
            pairs = dict(self.get(table+i*16, "qq") for i in range(mask+1))
            pairs.pop(-1, None)
            assert len(pairs) == size
            assert [pairs.get(i, -1) for i in range(count)] == row["targets"], (row["path"], row["prefix"], pairs)
            counts["tables"] += 1
            if row["path"] is not None:
                files.add(row["path"])
                counts["stockNodes"] += row["nodes"]
                counts["stockNames"] += count
                counts["stockMappings"] += size
            symbols = self.symbols(count)
            queue, data = self.node+0x800, self.node+0xa0000
            start = count//2
            for case in row["cases"]:
                for inverse in range(2 if case["mapped"] else 1):
                    self.put(queue, "QiiiiQB", data, count, start, start, count,
                             symbols if case["mapped"] else 0, inverse)
                    for i in range(count):
                        self.put(data+24*((start+i)%count), "i4xQQ", i, 100+i, 200+i)
                    self.n.call(0xbb1750, self.node, case["previous"], queue, limit=5000000)
                    head, _, length = self.get(queue+12, "iii")
                    assert length == len(case["output"]), (row["path"], case["previous"], length)
                    for i, (target, source) in enumerate(case["output"]):
                        assert self.get(data+24*((head+i)%count), "i4xQQ") == (target, 100+source, 200+source)
                    counts["queues"] += 1
                    counts["processed"] += count-case["previous"]
                    counts["retained"] += length
        assert counts["tables"]
        counts["stockFiles"] = len(files)
        return counts


if __name__ == "__main__":
    fixture = Fixture(Path(sys.argv[1]))
    run = {"--bindings": fixture.bindings, "--events": fixture.events, "--players": fixture.players,
           "--slots": fixture.slots, "--graphs": fixture.graphs, "--wrappers": fixture.wrappers,
           "--resident": fixture.resident, "--requests": fixture.requests}
    print(json.dumps(run[sys.argv[2] if len(sys.argv) > 2 else "--events"](sys.stdin)))
