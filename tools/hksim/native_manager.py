"""BC0680 on two independent live graphs; observe TES animation sink calls."""
import struct
from contextlib import ExitStack
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_machine import QUEUE, SM, STUB
from native_pump import child_state, pair_parameters, schedule
from native_tracks import transform


def attach_references(native, wrapper, shift, clips):
    put = native.movement.put
    for j, samples in enumerate(clips):
        ref = wrapper+0x4400+256*j
        put(0x13e520+128*j+shift, "Q", ref)
        put(ref, "Q8x4f4ff4xQII", native.base+0x1a0c048, 0, 0, 1, 0, 0, 1, 0, 0,
            1, ref+128, len(samples), len(samples))
        for k, sample in enumerate(samples):
            put(ref+128+16*k, "4f", *sample)


def run(native, arena, frame, dt, config, passes, steps, events, updates, child_events):
    u, base, put = native.u, native.base, native.movement.put
    scratch = arena+0x10000
    scratch_size = 0x48000 if "feedback" in config and "actions" in config else 0x40000
    if config.get("prepared"):
        scratch_size += 0x8000
    u.mem_map(scratch, scratch_size)
    manager, array, storage, stub = (scratch+i for i in (0x30000, 0x30100, 0x30200, 0x30600))
    wrappers = (arena, scratch)
    shift = scratch+0x10000-0x131000
    fade = config.get("fade")
    clips = {0x13c010+i*shift+0x210*j: (i, j) for i in range(2) for j in range(4)}
    saved = [(base+r, bytes(u.mem_read(base+r, 8))) for r in (0x17c8440, 0x326fb78)]

    def get(at, fmt="Q"):
        return struct.unpack("<"+fmt, u.mem_read(at, struct.calcsize("<"+fmt)))

    if "nullData" in config:
        # A real payload object, but no hkStringPtr fixup (LightTrap,
        # PlantTrap). The initial FIFO already references these objects.
        for i in config["nullData"]:
            payload, = get(0x137020+64*(i//2)+16*(i%2)+8)
            assert payload and get(payload)[0] == base+0x19dd3d8
            put(payload+16, "Q", 0)
        # 17EED0 returns the initialized shared empty BSFixedString.
        saved.append((base+0x219e540, bytes(u.mem_read(base+0x219e540, 12))))
        put(base+0x219e540, "QI", stub+0x810, 0)
        put(stub+0x800, "I12xB", 0x7fff, 0)
    if config["shared"]:
        # Two slots refer to the same payload object. State 0 already
        # appended its entry notifications during machine construction.
        for at in [0x137020+64*j for j in range(8)] + [QUEUE+64]:
            put(at+(32 if at == QUEUE+64 else 24), "Q", get(at+8)[0])
    # Relocate the aligned pointers of this synthetic machine and its
    # freshly allocated control. The address hash uses the low seven bits.
    heap = native.machine_scratch
    blocks = ((arena, 0x9000, scratch), (0x131000, 0xf000, scratch+0x10000),
              (heap, get(STUB+32)[0]-heap, scratch+0x20000))
    for start, length, target in blocks:
        block = u.mem_read(start, length)
        for offset in range(0, length, 8):
            value, = struct.unpack_from("<Q", block, offset)
            for old, size, new in blocks:
                if old <= value < old+size:
                    struct.pack_into("<Q", block, offset, new+value-old)
                    break
        u.mem_write(target, bytes(block))

    def string(at):
        return bytes(u.mem_read(at, 32)).split(b"\0", 1)[0].decode("ascii")

    def fixed(at, text):
        put(at-16, "I", 0x7fff)
        u.mem_write(at, text.encode("ascii")+b"\0")
        return at

    put(manager+0x40, "I4xQI", 2, array, 2)
    put(array, "QQ", *wrappers)
    u.mem_write(stub, b"\xc3")
    u.mem_write(stub+16, b"\xb8\x01\x00\x00\x00\xc3")
    u.mem_write(stub+32, b"\x31\xc0\xc3")
    put(base+0x17c8440, "Q", stub+16)
    if config["jobs"]:
        jobs = scratch+0x37000
        put(base+0x326fb78, "Q", jobs)
        put(jobs+0x28, "QQ", jobs+128, jobs+256)
        put(jobs+256, "Q", jobs+320)
        put(jobs+320+24, "QQ", stub, stub)
    put(frame+0x2d, "B", config["jobs"])
    for i, w in enumerate(wrappers):
        if "bones" in config:
            put(w+0x190, "Q8xI", w+0x4900, 2)
            put(w+0x4900, "fHBxfHBx", 300**2, 3, 1, 675**2, 2, 0)
        if "references" in config:
            attach_references(native, w, i*shift, config["references"][i])
        project, names, sink = w+0x5000, w+0x5400, w+0x5900
        put(w+0x200, "Q", project)
        put(w+0x210, "Q", config.get("actor", w+0x5a00))
        put(project+0xd0, "Q8xI", names, config["limits"][i])
        for j in range(100):
            put(names+8*j, "Q", fixed(scratch+0x32018+0x2000*i+64*j, f"G{i}_{j}"))
        put(sink, "QQQ", sink+8, 0, stub+32)
        put(sink+24, "Q", sink)
        put(w+0x68, "Q8xI", sink+24, 1)
    put(scratch+0x6a0, "f", 0)
    # Activation has already sorted both arms of an initial blender.
    # Retarget the transition cue, not the first array slot or a sync point.
    for j in range(1, 4):
        array = 0x13e800+256*j+shift
        data, count = get(array+16, "QI")
        transition = 1+j if fade else 1
        slot, = [data+32*k for k in range(count) if get(data+32*k+8, "i")[0] == transition]
        put(slot, "f", .125)
    trace, sent, jobs_seen, requested = [], [], [], []
    registration, writes = [], []
    physics = None
    stack = ExitStack()

    def observe(u, at, size, _):
        r = at-base
        rcx = u.reg_read(x.UC_X86_REG_RCX)
        rdx = u.reg_read(x.UC_X86_REG_RDX)
        if r == 0xbd9ad0:
            assert rcx == base+0x20c5b40
            registration.append(wrappers.index(rdx))
            if physics:
                return
        elif r == 0x104fa60:
            if physics:
                assert rdx == base+0x20c5b40 and rcx == physics.world
                return
            assert rdx == base+0x20c5b40 and rcx == wrappers[registration[-1]]+0x8200
        elif r == 0xbdfa20:
            writes.append([wrappers.index(rdx-0x160), u.reg_read(x.UC_X86_REG_R8)])
            return
        elif r == 0xce09f0:
            assert u.reg_read(x.UC_X86_REG_R8) == 32
            put(get(rdx+8)[0]+8, "QI", storage, 32)
            u.reg_write(x.UC_X86_REG_RAX, 1)
        elif r in (0xeb1100, 0xce11f0, 0xbf9330):
            pass  # borrowed fixed strings and manager storage
        elif r in (0xc41730, 0xacd1d0):
            jobs_seen.append(r)
            return
        elif r == 0xeb0f90:
            if rdx:
                put(rcx, "Q", fixed(stub+128+64*len(strings), string(rdx)))
                strings.append(string(rdx))
            else:
                assert "nullData" in config
                put(rcx, "Q", 0)
            u.reg_write(x.UC_X86_REG_RAX, rcx)
        elif at == stub+32:
            i = wrappers.index(rcx-0x5900)
            name, actor, payload = get(rdx, "QQQ")
            assert actor == config.get("actor", wrappers[i]+0x5a00)
            sent.append([i, string(name), string(payload)])
            return
        else:
            i = wrappers.index(rcx)
            trace.append([r, i])
            if r == 0xbcedb0:
                assert bool(u.reg_read(x.UC_X86_REG_R8)) == (i == selected)
            elif r == 0xbcf480:
                requested.append(get(rcx+0x240, "H")[0])
            return
        u.reg_write(x.UC_X86_REG_RIP, stub)

    ragdoll_hooks = (0xbd9ad0, 0x104fa60, 0xbdfa20) if config.get("gates") else ()
    hooks = [u.hook_add(UC_HOOK_CODE, observe, begin=a, end=a) for a in
             [stub+32, *(base+r for r in (0xce09f0, 0xce11f0, 0xeb1100, 0xeb0f90,
                                          0xbf9330, 0xc41730, 0xacd1d0,
                                          0xbcf570, 0xbcedb0, 0xbcf360, 0xbcf480, *ragdoll_hooks))]]
    probe = feedback = notify = actions = movt = feet = None
    try:
        if "registration" in config:
            from native_registration import LiveRegistration, PassiveRegistration
            cls = PassiveRegistration if config.get("powered") else LiveRegistration
            if "forces" in config:
                from native_registration import MotorRegistration
                cls = MotorRegistration
            if "rigid" in config:
                from native_registration import RigidRegistration
                cls = RigidRegistration
            if "release" in config:
                from native_registration import ReleaseRegistration
                cls = ReleaseRegistration
            if config.get("timed"):
                from native_registration import TimedRegistration, FreeRegistration
                cls = FreeRegistration if config.get("integrate") else TimedRegistration
                if config.get("joint"):
                    from native_registration import JointRegistration, ReportRegistration
                    cls = ReportRegistration if config.get("reports") else JointRegistration
                    if config.get("sleeping"):
                        from native_registration import SleepingRegistration, SleepingSupportRegistration, SleepingInternalRegistration
                        cls = SleepingRegistration
                        if config.get("sharedMoves"):
                            from native_registration import SharedMovedRegistration
                            cls = SharedMovedRegistration
                        elif config.get("moved"):
                            from native_registration import SleepingMovedRegistration, QueuedMovedRegistration, FailedMovedRegistration
                            cls = (FailedMovedRegistration if config.get("failedMoves") else
                                   QueuedMovedRegistration if config.get("queuedMoves") else SleepingMovedRegistration)
                        elif config.get("retry"):
                            from native_registration import RecoveryRegistration, FilterRecoveryRegistration
                            cls = FilterRecoveryRegistration if config.get("filtering") else RecoveryRegistration
                        elif config.get("pressure"):
                            from native_registration import PressureRegistration
                            cls = PressureRegistration
                        elif config.get("guarded"):
                            from native_registration import GuardedRegistration, ContinuousGuardedRegistration
                            cls = ContinuousGuardedRegistration if config.get("continuousSweep") else GuardedRegistration
                        elif config.get("rebased"):
                            from native_registration import RebasedRegistration
                            cls = RebasedRegistration
                        elif config.get("separate"):
                            from native_registration import SleepingSeparateRegistration, GroupedRegistration
                            cls = GroupedRegistration if config.get("grouped") else SleepingSeparateRegistration
                        elif config.get("joined"):
                            from native_registration import SleepingBridgeRegistration, SleepingPairRegistration
                            cls = SleepingPairRegistration if config.get("sleepingPair") else SleepingBridgeRegistration
                        elif config.get("internal"):
                            cls = SleepingInternalRegistration
                        elif config.get("capsules"):
                            cls = SleepingSupportRegistration
                    elif config.get("patches"):
                        from native_registration import ContactRegistration, CallbackRegistration
                        cls = CallbackRegistration if config.get("callbacks") else ContactRegistration
                        if config.get("limited"):
                            from native_registration import LimitedRegistration, MovingRegistration
                            cls = MovingRegistration if config.get("moving") else LimitedRegistration
                        if config.get("changing"):
                            from native_registration import ChangingRegistration, RefitRegistration
                            cls = RefitRegistration if config.get("refit") else ChangingRegistration
                            if config.get("growing"):
                                from native_registration import GrowingRegistration
                                cls = GrowingRegistration
                            if config.get("sweep"):
                                from native_registration import SweepRegistration, LinkedRegistration
                                cls = LinkedRegistration if config.get("bodyLinks") else SweepRegistration
                                if config.get("continuousSweep"):
                                    from native_registration import ContinuousLinksRegistration, ContinuousSupportRegistration
                                    cls = ContinuousSupportRegistration if config.get("discovery") else ContinuousLinksRegistration
                                    if config.get("gsk"):
                                        from native_registration import GskSupportRegistration
                                        cls = GskSupportRegistration
                                    if config.get("moved"):
                                        from native_registration import MovedRegistration
                                        cls = MovedRegistration
                                elif config.get("discovery"):
                                    from native_registration import SphereRegistration, ClusterRegistration
                                    cls = ClusterRegistration if config.get("cluster") else SphereRegistration
                                    if config.get("articulated"):
                                        from native_registration import ArticulatedRegistration, CapsuleRegistration
                                        cls = CapsuleRegistration if config.get("capsules") else ArticulatedRegistration
                                        if config.get("impacts"):
                                            from native_registration import ImpactRegistration, InternalRegistration
                                            cls = InternalRegistration if config.get("internal") else ImpactRegistration
                                            if config.get("joined"):
                                                from native_registration import JoinedRegistration, JoinedMixedRegistration
                                                cls = JoinedMixedRegistration if config.get("mixedContacts") else JoinedRegistration
                                                if config.get("warm"):
                                                    from native_registration import WarmRegistration, SeparateRegistration
                                                    cls = SeparateRegistration if config.get("separate") else WarmRegistration
                                            elif config.get("mixedContacts"):
                                                from native_registration import MixedRegistration, StorageRegistration
                                                cls = StorageRegistration if config.get("constraintStorage") else MixedRegistration
                                        if config.get("edits"):
                                            from native_registration import ListenerRegistration, ResponseRegistration
                                            cls = ResponseRegistration if config.get("responses") else ListenerRegistration
            physics = cls(native, wrappers, get, stack, config["registration"],
                          **({"hinges": True} if config.get("hinges") else {}))
            stack.callback(physics.close)
        if "writers" in config:
            from native_scene_foot import LiveFeet
            feet = LiveFeet(native, wrappers, frame, get, shift, config)
        elif "feet" in config:
            from native_scene_foot import SceneFeet
            feet = SceneFeet(native, wrappers, frame, get)
        if "feedback" in config:
            from native_feedback import Feedback
            feedback = Feedback(native, scratch+0x38000, manager, wrappers, frame, config)
        if "actions" in config:
            from native_actions import Actions
            actions = notify = Actions(native, scratch+scratch_size-0x8000, manager, wrappers, shift, config, feedback)
        elif "notify" in config:
            from native_notify import Notify
            notify = Notify(native, scratch+0x38000, manager, wrappers, shift, config["notify"])
        if "movt" in config:
            from native_movt import MovementTypes
            movt = MovementTypes(native, scratch+(0x40000 if feedback else 0x38000), manager, wrappers,
                                 frame, config, feedback, actions)
        if "channels" in config:
            from native_channels import ChannelProbe
            probe = ChannelProbe(native, scratch+0x38000, manager, wrappers, frame, config["channels"])
        for step in range(40):
            strings = []
            for seq in (passes, steps, events, updates, trace, sent, jobs_seen, requested, registration, writes):
                seq.clear()
            selected = (config["first"]+step//7) % (2 if "ragdolls" in config else 3)
            mask = (step//4+config["mask"]) % 4
            muted = (step//5)%4 if config["mute"] else 0
            if config.get("loop"):
                muted = 3
            inputs = []
            if "ragdolls" in config:
                put(manager+8, "I", 17)
                put(config["middle"]+0x1a8, "Q", manager)
            for i, w in enumerate(wrappers):
                if "ragdolls" in config:
                    # Supplied ragdoll driver and instance, independent of
                    # the live machine at +208.
                    put(w, "Q", base+0x1a07d78)
                    # The 13-bone sample banks end at +7F00; slots start at +8000.
                    put(w+0xf0, "Q", w+0x8600)
                    put(w+0x8688, "Q", w+0x8700 if config["ragdolls"] & (1 << i) else 0)
                    if config.get("gates"):
                        world, driver, instance, body, attached = config["gates"][i]
                        put(w+0x238, "Q", w+0x8200 if world else 0)
                        put(w+0x8200, "Q", w+0x8300)
                        put(w+0x8440, "Q", stub+48)
                        u.mem_write(stub+48, b"\x31\xc0\xc3")
                        put(w+0xf0, "Q", w+0x8600 if driver else 0)
                        put(w+0x8688, "Q", w+0x8700 if instance else 0)
                        put(w+0x8710, "QI", w+0x8800, 1)
                        put(w+0x8800, "Q", w+0x8900 if body else 0)
                        put(w+0x8910, "Q", w+0x8a00 if attached else 0)
                        if not physics:
                            put(w+0x86c7, "5B", 1, 1, 9, 1, 1)
                if "actor" in config:
                    put(w+0x10, "Q8xI", w+0x5b00, (config["sources"] >> i) & 1)
                    put(w+0x5b00, "Q", config["actor"]+0xd0)
                put(w+0x78, "I", (mask >> i) & 1)
                put(w+0x243, "B", (muted >> i) & 1)
                if step % 3 != 1 and not config.get("carry"):
                    track = transform(.75*step+i, .11*step+.25*i, (step//4+i)%3)
                    scaled = physics or config.get("quadruped") or fade and fade.get("pairs")
                    scale = (.5, .875, 1.25, 2)[(step+i) % 4] if scaled else 1
                    track[8:11] = [scale]*3
                    put(w+0x900, "12f", *track)
                    inputs.append(get(w+0x900, "12f"))
                else:
                    inputs.append(None)
            put(manager+0xb0, "I", selected)
            put(frame, "f", dt)
            if probe:
                probe.prepare(step)
            extra = {}
            if physics:
                extra["bodies"] = physics.prepare(step, config["gates"])
            if fade and fade["bound"]:
                extra["rates"] = [[(.625, 1, 1.375, .875)[(step//3+i+j)%4] for j in range(4)] for i in range(2)]
                for i, rates in enumerate(extra["rates"]):
                    if fade.get("pairs"):
                        rates[:0] = pair_parameters(step+i)
                    put(0x13f400+i*shift, f"{len(rates)}f", *rates)
            if feet:
                feet.prepare(step, config["feet"])
                if config.get("physical") and config["physical"].solid:
                    config["physical"].wrappers, config["physical"].inputs = wrappers, inputs
            if movt:
                extra["movt"] = movt.prepare(step)
            if config.get("zero"):
                extra["distance"] = (step+config["mask"]) % 7 in (3, 4, 5)
                put(frame+40, "H", 0)
                put(frame+44, "B", extra["distance"])
            if "bones" in config:
                extra["limit"] = (step+config["mask"]) % (config["bones"]+1)
                extra["distance"] = step % 9 in (3, 4, 5)
                extra["force"] = step in (11, 23, 36) and config["carry"]
                extra["eye"] = (900, 675, 300, 450, 675.125)[step//3 % 5]
                if "release" in config:
                    extra.update(limit=config["bones"], distance=False)
                if "writers" in config and config["feet"] >= 8:
                    extra["distance"] = True
                    extra["eye"] = 670
                put(wrappers[0]+0x6a0, "f", extra["eye"])
                put(frame+40, "H", extra["limit"])
                put(frame+42, "B", extra["force"])
                put(frame+44, "B", extra["distance"])
            if notify:
                # Direct ACC300 dispatch also intersects the AF2940 hook.
                passes.append([])
                if feedback:
                    extra["action"] = actions.prepare(step, integrated=True)
                else:
                    extra["action" if actions else "calls"] = notify.send(step)
                    passes.clear()
            child_events.clear()
            if feedback:
                extra["feedback"] = feedback.run(step, actions)
                if movt:
                    extra["movt"].update(movt.snapshot())
                    extra["requested"] = requested.copy()
                if actions:
                    passes.pop(0)
                    assert (actions.queued is not None) == extra["feedback"]["ran"]
                    extra["action"]["queued"] = actions.queued or ()
                if not extra["feedback"]["ran"]:
                    assert not (trace or events or updates or jobs_seen or sent)
                    yield dict(**extra, selected=selected, mask=mask, muted=muted, inputs=inputs,
                               events=[], updates=[])
                    continue
            else:
                native.call(0xbc0680, manager, frame, limit=600000)
            if "ragdolls" in config:
                assert get(manager+8, "I") == (17,)
            assert trace == [[r, i] for r in (0xbcf570, 0xbcedb0, 0xbcf360, 0xbcf480)
                             for i in range(2) if r != 0xbcf360 or mask & (1 << i)]
            if config.get("gates"):
                extra.update(registration=registration.copy(), writes=writes.copy(),
                             weights=[get(w+0x230, "ff") for w in wrappers],
                             resets=[get(w+0x86c7, "5B") for w in wrappers])
                assert len(events) == 2-sum(map(all, config["gates"]))
            else:
                assert len(events) == 2
            if fade:
                if fade.get("nested"):
                    extra["children"] = [child_state(get, d) for d in (0, shift)]
                    extra["childEvents"] = child_events.copy()
                extra["steps"] = [[*clips[clip], delta] for clip, delta in steps]
                extra["ages"] = [[get(get(0x13b000+d+40*i)[0]+0x84, "f")[0]
                                  for i in range(get(SM+d+0xb8, "I")[0])] for d in (0, shift)]
            else:
                assert len(steps) == len(updates)
            jobs = extra["feedback"]["update"]["result"][4] if config.get("prepared") else config["jobs"]
            assert jobs_seen == ([0xc41730, 0xacd1d0] if jobs else [0xacd1d0])*len(updates)
            if movt and not feedback:
                extra["movt"].update(movt.snapshot())
            if notify:
                extra["pending"] = notify.pending()
            else:
                assert all(get(QUEUE+d+20, "I")[0] == 0 for d in (0, shift))
            if probe:
                yield probe.snapshot(updates)
                continue
            if "references" in config or "bones" in config:
                roots = [get(get(w+0x220)[0])[0] for w in wrappers]
            if "references" in config:
                extra["roots"] = [[get(p+get(p+20+j*16, "h")[0], "12f") for j in range(2)] for p in roots]
            if feet:
                extra["feet"] = feet.snapshot()
            if "bones" in config:
                extra["requested"] = requested.copy()
                extra["locals"] = [[get(w+0xa00+48*j, "12f") for j in range(config["bones"])] for w in wrappers]
                extra["bufferCounts"] = [get(p+0x32, "H")[0] for p in roots]
                extra["bufferLocals"] = [[get(p+get(p+52, "h")[0]+48*j, "12f") for j in range(count)]
                                         for p, count in zip(roots, extra["bufferCounts"])]
            if config.get("zero") or config.get("prepared") or "bones" in config:
                extra["counts"] = [get(w+0x240, "H")[0] for w in wrappers]
            row = dict(**extra, selected=selected, mask=mask, muted=muted, sent=sent.copy(), passes=passes.copy(),
                       states=[get(SM+d+0x80, "i")[0] for d in (0, shift)],
                       inputs=inputs, worlds=[get(w+0x900, "12f") for w in wrappers], events=events.copy(),
                       updates=updates.copy(), poses=[get(w+0xa00, "12f") for w in wrappers])
            if physics:
                row["post"] = physics.finish(config["bones"], events, writes)
            yield row
    finally:
        stack.close()
        if feet:
            feet.close()
        if movt:
            movt.close()
        if actions:
            actions.close()
        if feedback:
            feedback.close()
        if probe:
            probe.close()
        for hook in hooks:
            u.hook_del(hook)
        for at, data in saved:
            u.mem_write(at, data)
        u.mem_unmap(scratch, scratch_size)


def managers(native):
    for k in range(15):
        values = ((None, None), ("", None), ("Left", "Left"), ("Left", "Right"), ("Left", "Left"))[k % 5]
        payloads = [(20+i//4+10*((i//2)%2), values[i%2]) for i in range(16)] + [(99, "Changed")]
        for mute in (False, True):
            config = dict(payloads=payloads, first=k//5, mask=(k+3)%4, limits=[100, 30],
                          shared=k%5 == 4, mute=mute, jobs=False)
            rows = list(schedule(native, 900, .03125, .35, False, False, config))
            queued = list(schedule(native, 900, .03125, .35, False, False, config | dict(jobs=True)))
            assert rows == queued
            yield dict(**config, rows=rows)


def object_managers(native):
    """Compare absent, empty and null-text payloads in both wrapper FIFOs."""
    for shared in (False, True):
        for other in (None, "", "second"):
            for first in (0, 1, 2):
                payloads = [(20+i//4+10*((i//2)%2), other if i%2 else "") for i in range(16)] + [(99, None)]
                # Both transitions (1 -> 21 -> 3) enqueue an unadorned 30
                # in separate passes. Only the aggregate export deduplicates it.
                payloads[2:4] = payloads[6:8] = [(30, None), (30, None)]
                config = dict(payloads=payloads, first=first, mask=3, limits=[100, 100],
                              shared=shared, mute=False, jobs=False,
                              nullData=[i for i in range(16) if i not in (2, 3, 6, 7) and (not i%2 or other == "")])
                rows = list(schedule(native, 900, .03125, .35, False, False, config))
                yield dict(**config, rows=rows)


def references(k):
    def samples(i, j):
        sign = 1 if i == 0 else -1
        return [[t*(1+j), (1-t)*sign*3, t*.375, (t-.125)*sign*(k//4)*.45]
                for t in (0, .35, 1)]
    return [[samples(i, j) for j in range(4)] for i in range(2)]


def embedded(native, zero=False, partial=False, feet=False, solve=False, quadruped=False, boxes=False):
    quadruped |= boxes
    solve |= quadruped
    for k in range(24 if solve else 16):
        config = dict(payloads=None, first=k % 3, mask=k % 4, limits=[100, 100],
                      shared=False, mute=False, loop=bool(k & 1), carry=bool(k & 2),
                      references=references(k))
        if zero:
            config["zero"] = True
        if partial or feet or solve:
            config["bones"] = 4
        if feet or solve:
            config["feet"] = k
        if solve:
            from native_scene_foot import live_config
            config.update(live_config(k, quadruped))
            if boxes:
                config.update(boxes=True, narrow=bool(k & 2))
            if k >= 16:
                # Cut while a predicted pose is buffered. Cross between
                # active and empty track 11 without waiting for clip cues.
                config["notify"] = dict(seed=k, layouts=[dict(Go=1, Again=21), dict(Other=1, Again=21)])
        rows = list(schedule(native, 900, .03125, .35, False, False, config | dict(jobs=False)))
        assert rows == list(schedule(native, 900, .03125, .35, False, False, config | dict(jobs=True)))
        yield dict(**config, rows=rows)
