"""BGSGamebryoSequenceGenerator with an external NiControllerSequence."""
import itertools
import math
import struct
from contextlib import contextmanager
from types import SimpleNamespace

from unicorn import UC_HOOK_CODE, x86_const as x

from native_machine import IndexedPoseJob, graph_steps
from native_movement import bits
from native_tracks import REFERENCE


@contextmanager
def scene_fixture(native):
    """Supply fixed-string storage, CRT, manager RTTI and the Ni object chain."""
    from native_machine import STUB
    u, put, base = native.u, native.movement.put, native.base
    arena = 0x1850000
    cache, strings, tls = arena+0x10000, arena+0x90000, arena+0x95000
    graph, wrapper, model, manager, controller, node, events, keys, stub = (
        arena+i for i in (0, 0x1000, 0x2000, 0x2200, 0x2400, 0x2600, 0x3000, 0x4000, 0x5000))
    page = base+0x369a000
    own_page = not any(lo <= page <= hi for lo, hi, _ in u.mem_regions())
    if own_page:
        u.mem_map(page, 4096)
    sentinel = base+0x331d000
    own_sentinel = not any(lo <= sentinel <= hi for lo, hi, _ in u.mem_regions())
    if own_sentinel:
        u.mem_map(sentinel, 4096)
    assert not any(u.mem_read(sentinel+0xd68, 12))
    assert not any(u.mem_read(page+0x278, 4))
    gs = u.reg_read(x.UC_X86_REG_GS_BASE)
    u.mem_map(arena, 0xa0000)
    u.reg_write(x.UC_X86_REG_GS_BASE, tls)
    put(tls+0x58, "Q", tls+0x100)
    put(tls+0x100, "Q", tls+0x200)
    imports = (0x17c8a48, 0x17c91e0, 0x17c91e8, 0x17c8e58)
    saved = {base+i: bytes(u.mem_read(base+i, 8)) for i in (*imports, 0x325a808, 0x3266508)}
    saved[0x121090] = bytes(u.mem_read(0x121090, 8))
    put(0x121090, "Q", STUB+8)
    put(base+0x325a808, "Q", stub+512)  # single-threaded refcounts
    saved[STUB+32] = bytes(u.mem_read(STUB+32, 8))
    put(STUB+32, "Q", native.machine_scratch)
    u.mem_write(stub, b"\xc3"*64)
    for i, rva in enumerate(imports):
        put(base+rva, "Q", stub+16+i)

    def read(address, fmt="Q"):
        return struct.unpack("<"+fmt, u.mem_read(address, struct.calcsize("<"+fmt)))

    def text(ptr):
        return bytes(u.mem_read(ptr, 128)).split(b"\0")[0]

    def service(uc, address, size, data):
        nonlocal strings
        rcx, rdx, r8, r9 = (uc.reg_read(reg) for reg in
                           (x.UC_X86_REG_RCX, x.UC_X86_REG_RDX, x.UC_X86_REG_R8, x.UC_X86_REG_R9))
        value = 0
        if address == base+0xeb2af0:
            value = cache
        elif address == base+0x199fa0:
            put(rcx, "Q", 0)  # single thread, no lock
        elif address == base+0xeb27d0:
            bucket = cache+8*r8
            assert r8 < 65536 and r9 < 100 and r9 == len(text(rdx))
            put(strings, "QII", read(bucket)[0], 0x7fff, r9)
            u.mem_write(strings+24, text(rdx)+b"\0")
            put(bucket, "Q", strings)
            put(rcx, "Q", strings)
            strings += 128
            assert strings < tls
        elif address == base+0xeb1100:
            pass  # pinned entries
        elif address == stub+16:  # strchr
            pos = text(rcx).find(bytes([rdx]))
            value = rcx+pos if pos >= 0 else 0
        elif address == stub+17:  # strncpy_s
            assert rdx == r9+1 and r9 <= len(text(r8))
            u.mem_write(rcx, text(r8)[:r9]+b"\0")
        elif address == stub+18:  # _stricmp, ASCII
            value = int(text(rcx).lower() != text(rdx).lower())
        elif address == stub+19:
            a, b = (struct.unpack("<f", struct.pack("<I", uc.reg_read(reg) & 0xffffffff))[0]
                    for reg in (x.UC_X86_REG_XMM0, x.UC_X86_REG_XMM1))
            uc.reg_write(x.UC_X86_REG_XMM0, bits(math.fmod(a, b)))
        else:
            assert address == stub+1
            value = base+0x331dd58 if rcx == manager else 0
        uc.reg_write(x.UC_X86_REG_RAX, value)
        uc.reg_write(x.UC_X86_REG_RIP, stub)

    hooks = [u.hook_add(UC_HOOK_CODE, service, begin=a, end=a) for a in
             (base+0xeb2af0, base+0x199fa0, base+0xeb27d0, base+0xeb1100, stub+1, stub+16, stub+17, stub+18, stub+19)]

    def fixed(value):
        assert len(value.encode()) < 100 and "\0" not in value
        u.mem_write(stub+256, value.encode()+b"\0")
        native.call(0xeb0f90, stub+128, stub+256)
        return read(stub+128)[0]

    def table(at, first, entries):
        put(at-28, "I", 1)
        put(at-16, "Q", first+24*len(entries))
        put(at, "Q", first)
        for i, (name, value) in enumerate(entries):
            put(first+24*i, "QQQ", fixed(name), value, first+24*(i+1))

    try:
        put(wrapper+0x200, "Q", events)
        put(model+24, "Q", model+128)
        for item in (model+128, manager):
            put(item, "Q", stub+64)
        put(stub+80, "Q", stub+1)
        yield SimpleNamespace(arena=arena, graph=graph, wrapper=wrapper, model=model, manager=manager,
                              controller=controller, node=node, events=events, keys=keys, stub=stub,
                              read=read, fixed=fixed, text=text, table=table)
    finally:
        for hook in hooks:
            u.hook_del(hook)
        for addr, value in saved.items():
            u.mem_write(addr, value)
        u.reg_write(x.UC_X86_REG_GS_BASE, gs)
        u.mem_unmap(arena, 0xa0000)
        if own_page:
            u.mem_unmap(page, 4096)
        if own_sentinel:
            u.mem_unmap(sentinel, 4096)


def lookups(native):
    """Run 54C830 through the Ni controller chain, activation and 54CAD0."""
    u, put, base = native.u, native.movement.put, native.base
    with scene_fixture(native) as s:
        graph, wrapper, model, manager = s.graph, s.wrapper, s.model, s.manager
        controller, node, events, keys, stub = s.controller, s.node, s.events, s.keys, s.stub
        read, fixed, text, table = s.read, s.fixed, s.text, s.table
        names = ["Open", "SoundPlay", "SoundPlay.Full", "Done"]
        rows = [(.5, "SoundPlay.Full"), (0, "Unknown"), (.25, "dOnE"), (.125, "SoundPlay.FX.2"),
                (.75, "open."), (.125, "SoundPlay.FX.2"), (.625, "unknown.ignored"),
                (.3, "soundplay.full"), (.2, "SOUNDPLAY.Other"), (.1, "Open..tail")]
        # F4F46B links in storage order. Already owned pointers are rejected;
        # a distinct sequence with the same fixed name replaces the map value.
        put(manager+0x50, "Q4H", manager+320, 4, 0, 0, 1)
        put(manager+0x7c, "IIIQ8xQ", 2, 2, 2, events+560, events+512)
        for item, name in ((controller+256, "mbegin"), (controller+1536, "other"),
                           (controller, "mBegin")):
            put(item+16, "Q", fixed(name))
            put(item+0x88, "Q", fixed("root"))
            native.call(0xf501f0, manager, item, stub+768)
            assert u.reg_read(x.UC_X86_REG_AL)
        native.call(0xf501f0, manager, controller+256, stub+768)
        assert not u.reg_read(x.UC_X86_REG_AL) and read(manager+0x5a, "H")[0] == 3
        assert read(manager+320, "3Q") == (controller+256, controller+1536, controller)
        table(events+0xc8, events+1024, [(name, i) for i, name in enumerate(names)])
        put(keys+24, "I4xQ", len(rows), keys+128)
        for i, (time, value) in enumerate(rows):
            put(keys+128+16*i, "f4xQ", time, fixed(value))
        for stage, loop, delta, frequency in itertools.product(
                ("noWrapper", "noModel", "noManager", "missing", "noKeys", "ready", "busy"),
                (False, True), (0, 1/30, .125), (1, 1.7)):
            u.mem_write(node, bytes(256))
            u.mem_write(controller+24, bytes(232))
            name = "absent" if stage == "missing" else "MBEGIN"
            u.mem_write(stub+384, name.encode()+b"\0")
            put(graph+48, "Q", 0 if stage == "noWrapper" else wrapper)
            put(wrapper+0x218, "Q", 0 if stage == "noModel" else model)
            put(wrapper+0x248, "B", 0)
            put(model+128+64, "Q", 0 if stage == "noManager" else manager)
            put(manager+0x60, "QII", manager+256, 4, 0)
            put(manager+256, "Q", 0)
            put(controller, "Q", base+0x1a525c8)
            put(controller+0x38, "QIfff", 0 if stage == "noKeys" else keys, int(not loop), frequency, .125, .875)
            put(controller+0x78, "I", 0xff7fffff)
            put(controller+0x60, "Q", manager)
            if stage == "busy":
                # Another generator has already activated and sampled this
                # same controller. F57D50 refuses a second activation.
                prior = node+256
                u.mem_write(prior, bytes(256))
                put(prior+72, "Q", stub+384)
                put(prior+88, "QII", keys+2048, 0, 32)
                put(native.stack+40, "Q", prior+88)
                native.call(0x54c830, stub, graph, prior)
                native.call(0xbafba0, prior, xmm1=.25)
                native.call(0x54ca40, stub, prior, stub+1024)
                assert read(controller+80, "f")[0] == .25
                put(wrapper+0x248, "B", 0)
            put(node+72, "QB", stub+384, 1)
            put(node+88, "QII", keys+1024, 0, 32)
            put(native.stack+40, "Q", node+88)
            native.call(0x54c830, stub, graph, node, xmm3=delta)
            found = bool(u.reg_read(x.UC_X86_REG_AL))
            assert bool(read(wrapper+0x248, "?")[0]) == found
            assert read(node+48)[0] == (controller if found else 0)
            assert read(manager+0x6c, "I")[0] == int(found)
            if found:
                assert read(manager+256)[0] == controller
            resolved, payloads = [], set()
            for i in range(read(node+96, "I")[0]):
                time, event, payload = read(keys+1024+24*i, "f4xi4xQ")
                if payload:
                    assert payload not in payloads and read(payload)[0] == base+0x19dd3d8
                    payloads.add(payload)
                resolved.append([time, event, text(read(payload+16)[0] & ~1).decode() if payload else None])
            result = dict(stage=stage, name=name, loop=loop, delta=delta, frequency=frequency, names=names, keys=rows,
                          found=found, looping=read(node+109, "?")[0], offset=read(controller+108, "f")[0],
                          resolved=resolved, samples=[])
            if found:
                for i, t in enumerate((delta, delta+.125, delta+.875, delta+1.625, .054, .5, 2.015, 2.015, .001)):
                    put(node+84, "f", (-.5, .25, 1.5)[i % 3])
                    native.call(0xbafba0, node, xmm1=t)
                    native.call(0x54ca40, stub, node, stub+1024)
                    assert u.reg_read(x.UC_X86_REG_AL)
                    result["samples"].append([read(node+104, "f")[0], read(controller+48, "f")[0],
                                              *read(controller+80, "fff"), read(stub+1024, "f")[0]])
            native.call(0x54ca10, stub, node)
            assert bool(u.reg_read(x.UC_X86_REG_AL)) == found and not read(controller+104, "I")[0]
            result["stopOffset"] = read(controller+108, "f")[0]
            if stage == "busy":
                native.call(0xbafba0, prior, xmm1=.75)
                native.call(0x54ca40, stub, prior, stub+1024)
                assert u.reg_read(x.UC_X86_REG_AL)
                result["stopped"] = read(controller+80, "fff")
            yield result


def blends(native):
    """F57D50, F573E0, F57ED0 and independent F68A10/F72C00 target visits."""
    u, put, base = native.u, native.movement.put, native.base
    with scene_fixture(native) as s:
        blend, slots, output, store = (s.arena+i for i in (0x6000, 0x6100, 0x6200, 0x6400))
        flags = blend+128
        for priority, weights, missing, order in itertools.product(
                ((0, 0, 0, 0), (1, 0, 2, 1), (255, 3, 3, 2), (254, 0, 0, 1)),
                ((1, 1, 1, 1), (.17, .27, .33, .71), (0, 1, 0, 1), (0, 0, 0, 0)),
                (None, 0, 2), ((0, 1, 2, 3), (3, 1, 2, 0))):
            u.mem_write(blend, bytes(4096))
            put(s.manager+0x60, "QII", s.manager+256, 4, 0)
            for target, table, items in ((blend, 0x1a54e08, slots), (flags, 0x1a563d0, slots+128)):
                put(target, "Q", base+table)
                put(target+24, "6B2xQ", 1, 4, 0, 255, 128, 128, items)
                put(target+52, "4I", *([0xff7fffff]*4))
            poses = [None if i == missing else v for i, v in enumerate((.17, -1.3, .7, 45.3))]
            states = [None if i == missing else v for i, v in enumerate((False, True, True, False))]
            for i, pose in enumerate(poses):
                c = store+i*512
                put(c, "Q", base+0x1a525c8)
                put(c+24, "I4xQ", 2, c+256)
                put(c+64, "Ifff", 2, 1, 0, 2)
                put(c+96, "Q", s.manager)
                put(c+120, "I", 0xff7fffff)
                put(c+256, "Q8xQBB", c+320, blend, 255, priority[i])
                put(c+288, "Q8xQBB", c+384, flags, 255, priority[i])
                put(c+320, "QIII4xI", base+0x1a53598, 1, 0, 0xff7fffff,
                    0xff7fffff if pose is None else bits(pose))
                put(c+384, "QIII4xB", base+0x1a56fe0, 1, 0, 0xff7fffff, 2 if states[i] is None else states[i])
            rows = []

            def visit(op, i):
                c = store+i*512
                time = len(rows)*.03125
                if op == "open":
                    put(native.stack+40, "f4xQB", 0, 0, 0)
                    native.call(0xf57d50, c, 0, 1, xmm3=1)
                    put(c+108, "f", -.03125)
                elif op == "sample":
                    put(c+48, "f", weights[i])
                    native.call(0xf573e0, c, r8=1, xmm1=time)
                else:
                    native.call(0xf57ed0, c)
                native.call(0xf68a10, blend, r9=output, xmm1=time+10)
                value = s.read(output, "i")[0] if u.reg_read(x.UC_X86_REG_AL) else None
                native.call(0xf72c00, flags, r9=output, xmm1=time+10)
                state = bool(s.read(output, "B")[0]) if u.reg_read(x.UC_X86_REG_AL) else None
                assert s.read(blend+26, "B") == s.read(flags+26, "B")
                rows.append([op, i, time, s.read(blend+26, "B")[0], value,
                             [s.read(store+j*512+336, "i")[0] for j in range(4)], state,
                             [s.read(store+j*512+400, "i")[0] for j in range(4)]])

            a, b, c, d = order
            for op, i in (("open", a), ("sample", a), ("open", b), ("sample", b), ("sample", a),
                          ("open", b), ("sample", b), ("open", c), ("sample", c), ("open", d),
                          ("sample", d), ("stop", b), ("stop", c), ("sample", d), ("open", c),
                          ("sample", c), ("stop", d), ("stop", a), ("sample", c), ("stop", c),
                          ("open", b), ("sample", b), ("open", a), ("stop", a), ("sample", b), ("stop", b)):
                visit(op, i)
            yield dict(priority=priority, weights=weights, poses=poses, states=states, rows=rows)


class SequenceJob(IndexedPoseJob):
    clockless = True

    def __init__(self, native, graph, tracks, node, spec):
        super().__init__(native, graph, tracks)
        u, put, base = native.u, tracks.put, native.base
        self.node, self.calls = node, []
        self.frame = -1
        controller, handler, stop, mod = self.job+1024, self.job+1600, self.job+1664, self.job+1680
        put(REFERENCE, "f", 7)
        put(node, "Q", base+0x19fb808)
        put(node+40, "B", 1)
        put(node+72, "Qb3xf", self.job+1920, spec["mode"], 1)
        u.mem_write(self.job+1920, b"open\0")
        put(handler, "Q", base+0x18e9e18)
        put(controller, "Q", controller+256)
        put(controller+256+0x128, "Q", stop)
        put(controller+0x40, "Ifff", int(not spec["loop"]), spec["rate"], .125, .875)
        self.saved = {base+i: bytes(u.mem_read(base+i, 8)) for i in (0x3266508, 0x17c8e58)}
        put(base+0x3266508, "Q", handler if spec["service"] else 0)
        put(base+0x17c8e58, "Q", mod)
        for stub in (stop, mod):
            put(stub, "B", 0xc3)

        def xmm(reg):
            return struct.unpack("<f", struct.pack("<I", u.reg_read(reg) & 0xffffffff))[0]

        def callback(uc, address, size, data):
            if address == base+0xbaf6bd:
                # Supply the character's graph pointer only at the lookup
                # boundary, so the surrounding scheduler can still execute.
                assert uc.reg_read(x.UC_X86_REG_RDX) == graph
                if self.frame < spec["ready"]:
                    uc.reg_write(x.UC_X86_REG_RDX, 0)
            elif address == mod:
                value = math.fmod(xmm(x.UC_X86_REG_XMM0), xmm(x.UC_X86_REG_XMM1))
                uc.reg_write(x.UC_X86_REG_XMM0, bits(value))
            elif address == base+0x54c830:
                # Supply the controller lookup and its already resolved text keys.
                assert uc.reg_read(x.UC_X86_REG_RDX) == graph and uc.reg_read(x.UC_X86_REG_R8) == node
                self.calls.append(["open", xmm(x.UC_X86_REG_XMM3)])
                if spec["found"]:
                    put(node+48, "Q", controller)
                    put(node+109, "B", spec["loop"])
                    put(node+88, "QII", self.job+2048, len(spec["keys"]), 32)
                    for j, (time, event) in enumerate(spec["keys"]):
                        put(self.job+2048+24*j, "f4xi4xQ", time, event, 0)
                uc.reg_write(x.UC_X86_REG_RAX, int(spec["found"]))
                uc.reg_write(x.UC_X86_REG_RIP, base+0x54ca01)
            elif address == base+0x54ca85:
                assert uc.reg_read(x.UC_X86_REG_RCX) == controller and uc.reg_read(x.UC_X86_REG_R8B) == 1
                weight, = struct.unpack("<f", u.mem_read(controller+48, 4))
                self.calls.append(["sample", xmm(x.UC_X86_REG_XMM1), weight])
                uc.reg_write(x.UC_X86_REG_RIP, base+0x54ca8a)
            elif address == stop:
                assert uc.reg_read(x.UC_X86_REG_RCX) == controller
                self.calls.append(["stop"])
            elif address == base+0xbaf5b4:
                assert not any(u.mem_read(uc.reg_read(x.UC_X86_REG_RSI), 4))
                self.calls.append(["generate"])

        self.hooks = [u.hook_add(UC_HOOK_CODE, callback, begin=a, end=a)
                      for a in (base+0x54c830, base+0x54ca85, base+0xbaf5b4, mod, stop)]
        if "ready" in spec:
            self.hooks.append(u.hook_add(UC_HOOK_CODE, callback, begin=base+0xbaf6bd, end=base+0xbaf6bd))

    def begin(self, *inputs):
        self.frame += 1
        self.calls.clear()

    def snapshot(self):
        self.generate()
        u = self.native.u
        time, delayed = struct.unpack("<f?", u.mem_read(self.node+104, 5))
        value, = struct.unpack("<f", u.mem_read(self.output+176, 4))
        return [time, delayed, value, self.calls.copy()]

    def close(self):
        for hook in self.hooks:
            self.native.u.hook_del(hook)
        for address, old in self.saved.items():
            self.native.u.mem_write(address, old)
        super().close()


def delayed(native):
    """Wait for a character graph, or lose the state before one arrives."""
    for ready, leave, dt, mode, found in itertools.product(
            (1, 4, 9, 40), (3, 12), (1/30, .125), (1, 2, 3), (False, True)):
        spec = dict(keys=[(.125, 62), (0, 60), (.5, 65)], mode=1, loop=True,
                    rate=1, found=found, service=True, ready=ready)
        frames = [([1] if i in (1, leave, 23) else [], dt, [[.3, .7][i % 2]]) for i in range(34)]
        yield graph_steps(native, [], frames, [0, .1, .2, .3], seconds=.25, mode=mode,
                          cycle=3, sequence=spec, trace_modes=True)


def vectors(native):
    keys = [(.375, 66), (.125, 62), (0, 60), (.125, 63), (.75, 67), (.375, 68), (.01, 69)]
    for mode, loop, rate, dt, (seconds, mask) in itertools.product(
            (0, 1, 2), (False, True), (1, 2), (.125, 1/30),
            ((0, 1), (.25, 1), (.25, 2), (.25, 3))):
        frames = [([1] if i in (1, 16, 26) else [], dt, [[-.5, .25, 1.5, .8][i % 4]]) for i in range(36)]
        for service, found in [(True, True)] + ([(True, False), (False, False)] if not mode and not loop and rate == 1 else []):
            spec = dict(keys=keys, mode=mode, loop=loop, rate=rate, found=found, service=service)
            yield graph_steps(native, [], frames, [0, .1, .2, .3], seconds=seconds, mode=mask, cycle=3,
                              sequence=spec, trace_modes=True)
