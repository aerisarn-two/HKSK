"""MovementControllerNPC with a live animation-driven tweener, 1.7.104."""
import math
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_movement import bits, tweeners, unary_float


def routes(native, inputs):
    """67C65E..689C78. Supply a handler command, actor query services and
    an inert observer. Run the actual registry, arbiter, tweener and actor."""
    u, base, put = native.u, native.base, native.movement.put
    arena = 0x1830000
    u.mem_map(arena, 0x4000)
    mover, slots, handler, arbiter, record, services, cell, stubs, player = (
        arena+i for i in (0, 0x200, 0x300, 0x400, 0x600, 0x700, 0x900, 0x1000, 0x2000))
    put(mover, "Q", base+0x192f0e8)
    put(mover+0x18, "Q8xI", slots, 2)
    put(slots, "QQ", handler+1, arbiter+1)
    put(handler, "Q", handler+8)
    put(handler+8+0x40, "Q", stubs)
    put(arbiter, "Q8xQ", base+0x1ac97f0, services)
    put(arbiter+0x160, "Q", record)
    # Additional supplied agents share the real yaw-only initialiser.
    table = arena+0xb00
    put(table+0x10, "QQ", base+0x7aadc0, stubs+9)
    put(arbiter+0x180, "Q", services)
    put(services, "Q", services+8)
    put(services+8+8, "Q8xQQ", stubs+1, stubs+2, stubs+3)
    put(services+8+0x70, "QQQ", stubs+16, stubs+16, stubs+16)
    put(cell+0x44, "B", 7)
    put(cell+0x68, "Q", 0)
    put(cell+0x28, "B", 16)
    u.mem_write(stubs, b"\xc3"*16 + b"\x31\xc0\xc3")
    saved = [(base+at, bytes(u.mem_read(base+at, 8))) for at in
             (0x3230778, 0x3275608, 0x17c8de8, 0x17c8e50, 0x17c8e58, 0x17c8e70, 0x17c8e68)]
    put(base+0x3230778, "Q", player)
    for i, at in enumerate((0x17c8de8, 0x17c8e50, 0x17c8e58, 0x17c8e70, 0x17c8e68)):
        put(base+at, "Q", stubs+4+i)

    def floats(at, count):
        return struct.unpack(f"<{count}f", u.mem_read(at, count*4))

    def service(u, at, size, _):
        rcx, rdx = u.reg_read(x.UC_X86_REG_RCX), u.reg_read(x.UC_X86_REG_RDX)
        if at == stubs:
            assert rcx == handler and floats(rdx+0xb4, 1) == floats(rdx, 1)
            put(rdx+0x98, "7f", *command)
        elif at == stubs+1:
            assert rcx == services and rdx == registry[len(visits)]
            src = u.reg_read(x.UC_X86_REG_R8)
            samples.append(floats(src, 12))
            if rdx == record_agent:
                u.mem_write(destination, bytes(u.mem_read(src, 48)))
            visits.append(rdx)
        elif at == stubs+2:
            put(rdx, "3f", 10, -20, 2)
        elif at == stubs+3:
            put(rdx, "3f", *angles)
        elif at in (stubs+4, stubs+5):
            unary_float(u, at, size, (math.acos, math.atan)[at-stubs-4])
        elif at == stubs+6:
            a, b = [struct.unpack("<f", struct.pack("<I", u.reg_read(reg) & 0xffffffff))[0]
                    for reg in (x.UC_X86_REG_XMM0, x.UC_X86_REG_XMM1)]
            u.reg_write(x.UC_X86_REG_XMM0, bits(math.fmod(a, b)))
        elif at in (stubs+7, stubs+8):
            v, = struct.unpack("<d", struct.pack("<Q", u.reg_read(x.UC_X86_REG_XMM0) & (2**64-1)))
            u.reg_write(x.UC_X86_REG_RAX, int(math.isnan(v) if at == stubs+7 else math.isfinite(v)))
        elif at == stubs+9:
            assert rcx == registry[len(visits)]
            u.mem_write(u.reg_read(x.UC_X86_REG_R8), bytes(u.mem_read(rcx+8, 48)))
        else:
            assert at-base in (0x6abb10, 0x687c20, 0x2ebce0)
            u.reg_write(x.UC_X86_REG_RIP, stubs+16)

    sp = native.stack-0x238
    visits, samples, registry = [], [], []
    command = angles = record_agent = destination = None

    def route(i, row, agent, actor, middle, controller, output):
        nonlocal command, angles, record_agent, destination
        record_agent, destination = agent+0x18, output
        put(record_agent, "Q", base+0x1932118)
        registry.clear()
        for j, supplied in enumerate(row.get("agents", [None])):
            ptr = record_agent
            if supplied is not None:
                ptr = table+0x40*(j+1)
                translation, (rx, ry, rz) = supplied
                put(ptr, "Q3f", table, *translation)
                native.call(0xedf900, ptr+20, xmm1=rz, xmm2=rx, xmm3=ry)
            put(record+0x40*j+0x38, "Q", ptr)
            registry.append(ptr)
        assert len(registry) <= 4
        put(arbiter+0x170, "I", len(registry))
        put(actor, "Q", base+0x191b548)
        put(actor+0x38, "Q", services+8)
        put(actor+0x60, "QQ", cell, cell)
        put(actor+0x150, "Q", mover)
        put(controller, "Q", services+8)
        put(base+0x3275608, "f", 1/60)
        start, dt = row["start"], row["dt"]
        veto, count = row.get("veto", i % 7 < 2), i % 5
        put(controller+0x31d, "B", veto)
        put(controller+0x314, "I", count)
        if start:
            initial = ((0, .35, -.6, 1.5)[i//6 % 4], (0, .21, 0)[i//24 % 3], (0, .8, 5.94, 3.14, 1.4)[i//6 % 5])
            put(actor+0x48, "3f", *row.get("initial", initial))
        angles = floats(actor+0x48, 3)
        if start:
            native.call(0x1230dd0, arbiter)
        command = row.get("command", ((0, 0, 0, 0, 0, 0, 0), (0, 0, -.62, 18, 0, 0, .37),
                   (.15, 0, 2.8, 60, -.33, 0, .1), (-.22, .1, 0, 0, .3, -.25, -.55),
                   (0, 0, 0, .01, 0, 0, 0), (0, 0, 0, .0101, 0, 0, 0),
                   (0, 0, 0, 0, 0, 0, .00001), (.7, .35, -1.7, 37, -.5, .15, 2.3))[i//6 % 8])
        visits.clear()
        samples.clear()
        put(sp+0xb8, "Q", 0)
        for reg, value in ((x.UC_X86_REG_RSP, sp), (x.UC_X86_REG_RBP, sp+0x100),
                           (x.UC_X86_REG_RDI, actor), (x.UC_X86_REG_XMM10, bits(dt)),
                           (x.UC_X86_REG_RBX, 0), (x.UC_X86_REG_R12, 0), (x.UC_X86_REG_R13, 0),
                           (x.UC_X86_REG_R14, cell+0x80), (x.UC_X86_REG_R15, 0xffffffff)):
            u.reg_write(reg, value)
        u.emu_start(base+0x67c65e, base+0x689c78, count=100000)
        assert u.reg_read(x.UC_X86_REG_RIP) == base+0x689c78 and visits == registry
        assert u.reg_read(x.UC_X86_REG_RCX) == controller
        frame = u.reg_read(x.UC_X86_REG_RDX)
        assert bits(floats(frame, 1)[0]) == bits(dt) and floats(frame+4, 3) == floats(actor+0x48, 3)
        assert u.mem_read(frame+32, 1)[0] == 1
        records = [floats(record+0x40*j, 12) for j in range(len(registry))]
        fields = dict(agents=records, samples=samples.copy()) if "agents" in row else dict(agent=records[0])
        return dict(fields, start=start, dt=dt, command=command, angles=angles, veto=veto, count=count, selected=floats(sp+0x50, 7),
                    handler=floats(arbiter+0x5c, 12), combined=floats(arbiter+0x28, 12),
                    rates=floats(arbiter+0xc4, 4), speed=floats(middle+0x2a8, 1)[0],
                    displacement=floats(frame+16, 3), controllerSpeed=floats(frame+28, 1)[0], final=floats(frame+4, 3))

    hooks = [u.hook_add(UC_HOOK_CODE, service, begin=at, end=at)
             for at in [*(stubs+i for i in range(10)), base+0x6abb10, base+0x687c20, base+0x2ebce0]]
    try:
        u.ctl_remove_cache(base+0x689900, base+0x689d00)
        yield from tweeners(native, inputs, route)
    finally:
        u.ctl_remove_cache(base+0x689900, base+0x689d00)
        for hook in hooks:
            u.hook_del(hook)
        for at, value in saved:
            u.mem_write(at, value)
        u.mem_unmap(arena, 0x4000)


def registry_cases(native, movement):
    """Zero, two and three registered agents. Inject deltas at the secondary
    slot +18 of peers; observe every visit and independent persistent frame."""
    from native_movement import tweener_inputs
    def inputs():
        for i, row in enumerate(tweener_inputs(native, movement)):
            run, step = divmod(i, 6)
            agents = []
            if run < 32:
                row["enabled"] = False
            else:
                tiny = (.00009999, .0001, .00010001)[run % 3]
                zero = (0, 0, 0)
                agents.append((((tiny, 0, 0), zero), ((0, 0, 1), (0, 0, tiny)),
                               (zero, (.000061, 0, 0)), ((.7, -.1, -1), (.37, -.2, .5)),
                               ((0, -.2, 0), (0, 0, -.8)), (zero, zero))[step])
                if run >= 64:
                    agents.append(((0, 0, 0), (.00006, 0, 0)) if step == 2 else
                                  ((-.25, .6, .3), (-.25, .5, .15)))
                agents.insert(run % (len(agents)+1), None)
            yield dict(row, agents=agents)
    for row in routes(native, inputs()):
        for field in ("output", "state", "retained", "raw"):
            del row[field]
        yield row


def verify_trace(native, trace, cache):
    """Replay the supplied visitor entries against independently read movement blocks."""
    from native_stock import cache_blocks
    from native_movement import f32
    from pathlib import Path
    plan = trace["plan"]
    agent = plan["agent"]
    tween = agent["tweener"]
    arbiter = tween["arbiter"]
    scale = round(agent["scale"]*100)
    if not 0 < scale <= 65535 or f32(scale*f32(.01)) != f32(agent["scale"]):
        raise ValueError("Expected an exact reference scale in hundredths")
    project = Path(trace["source"].replace("\\", "/")).stem.casefold()+".txt"
    _, _, slots, movements = next(b for b in cache_blocks(cache) if b[0].casefold() == project)
    keys = {}
    for name, slot in slots:
        if keys.setdefault(name, slot) != slot:
            raise ValueError(f"Ambiguous clip: {name}")
    labels = {c["name"]: c["cacheName"] for c in trace["clips"]}
    requests = [r["request"] for r in trace["trace"][1:]]
    if not requests or len(requests) != plan["frames"]:
        raise ValueError("Expected a single, complete actor trace")

    def inputs():
        command = (0,)*7
        for i, request in enumerate(requests):
            change = arbiter["commands"].get(str(i))
            if change is not None:
                command = (*(change["direction"] or [0]*3), change["speed"], *(change["angularRate"] or [0]*3))
            curves, entries = [], []
            for e in request["entries"]:
                curve = movements.get(keys.get(labels[e["clip"]]))
                assert e["resolved"] == (curve is not None)
                index = len(curves) if curve else 8
                if curve:
                    curves.append(curve)
                entries.append((index, e["localTime"], e["rate"], e["poseWeight"], e["weight"], e["mirrored"]))
            native.movement.load(curves or [dict(times=[], xyz=[], wxyz=[], origin=True)])
            yield dict(start=i == 0, end=i+1 == len(requests), dt=1/plan["hz"], scale=scale,
                       pitch=tween["pitch"], enabled=tween["animationDriven"], apply=tween["applyPitch"],
                       entries=entries, initial=arbiter["initialAngles"] or [0]*3, command=command, veto=False)

    for i, (row, r) in enumerate(zip(routes(native, inputs()), requests, strict=True), 1):
        t, a = r["tweener"], r["actor"]
        assert t["retainMotion"] == row["retained"] and t["animationDrivenMotion"] == (row["state"] == 1)
        m = t["transform"]
        expected = dict(raw=[*r["xyz"], *r["angles"]], output=[m[k] for k in (9, 10, 11, 0, 3, 6, 1, 4, 7, 2, 5, 8)],
                        rates=[*a["animationVelocity"], a["animationYawRate"]], final=a["angles"],
                        selected=[*a["direction"], a["speed"], *a["angularRate"]], displacement=a["displacement"])
        for key, values in expected.items():
            if tuple(map(f32, values)) != row[key]:
                raise ValueError(f"Row {i}, {key}: {values} vs {row[key]}")
    print(f"{project}: {len(requests)} actor frames, {sum(len(r['entries']) for r in requests)} entries exact")


if __name__ == "__main__":
    import argparse
    import json
    from pathlib import Path
    from native_check import Native
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    parser.add_argument("trace", type=Path)
    parser.add_argument("cache", type=Path)
    args = parser.parse_args()
    if not __debug__:
        parser.error("Run without -O: fixture invariants must be checked")
    verify_trace(Native(args.exe), json.loads(args.trace.read_bytes()), args.cache.read_text(encoding="ascii").splitlines())
