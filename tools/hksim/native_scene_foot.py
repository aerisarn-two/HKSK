"""Skyrim's wrapper-level foot driver scheduling and track 11 solves."""
from contextlib import contextmanager, ExitStack
import itertools
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x


def live_config(k, quadruped=False):
    from native_tracks import IDENTITY
    rig = [IDENTITY] + [[*p, *IDENTITY[3:]] for p in ((0, 0, 22), (0, 4, -9), (0, -4, -7))]
    writers = [[.4+.12*i, .25, .6, .9, .8, .35, .45, .65, 0, .35, 30, .62]
               if i != 3 or k & 4 else None for i in range(4)]
    if not quadruped:
        return dict(rig=rig, writers=writers)
    rig = [IDENTITY] + [[*p, *IDENTITY[3:]] for x in (-5, 5) for y in (-7, 7)
                        for p in ((x, y, 22), (0, 4, -9), (0, -4, -7))]
    for gains in writers:
        if gains:
            gains[8] = .4
    return dict(rig=rig, writers=writers, quadruped=True, bones=len(rig), narrow=bool(k & 1))


def wrap_feet(native, clips, writers, count):
    put = native.movement.put
    states = clips.copy()
    for i, gains in enumerate(writers):
        if gains is None:
            continue
        node = 0x134010+0x300*i
        control, leg = node+0x100, node+0x200
        # Clear prior writer state, including powered palette pointers.
        native.u.mem_write(node, bytes(0x300))
        put(node, "Q", native.base+0x19de798)
        put(node+0x28, "B", 1)
        put(node+0x48, "QQ", control, clips[i])
        put(control, "Q", native.base+0x19e03e8)
        put(control+0x28, "B", 1)
        put(control+0x42, "B5xB", 2, 1)
        put(control+0x50, "12fQii", *gains, leg, count, count)
        for j in range(count):
            put(leg+48*j+16, "i", 77+j)
        states[i] = node
    return states


def extend_output(native, address, bones):
    """Reserve headers 3..11 and a twelve-REAL control track after the validity words."""
    p = address+16
    u, put = native.u, native.movement.put
    size = 96+48*bones+16
    u.mem_write(p+208, bytes(u.mem_read(p+64, size)))
    u.mem_write(p+64, bytes(144))
    put(p, "II", 208+size+48, 12)
    for j in range(3):
        put(p+20+j*16, "h", 208+j*48)
    put(p+192, "4hf", 12, 12, 208+size, 4, 0)


class LiveFeet:
    """State-local writers and one persistent driver per wrapper."""
    def __init__(self, native, wrappers, frame, get, shift, config):
        from native_foot import scene
        self.native, self.frame, self.get = native, frame, get
        self.wrappers, self.shift = wrappers, shift
        self.stack = ExitStack()
        bones = config["bones"]
        self.count = (bones-1)//3
        self.physical = config.get("physical")
        self.boxes = config.get("boxes", False)
        self.order = [0, 1] if not self.physical or not config["seed"] % 2 else [1, 0]
        if self.count == 4:
            from native_foot_cast import provider
            self.configure, self.calls, self.cached, _ = self.stack.enter_context(
                provider(native, [wrappers[i]+0xc0 for i in self.order], self.physical))
            self.stack.enter_context(lateral_slots(native))
            caster = 0
        else:
            _, _, caster, _, self.calls, self.hits = self.stack.enter_context(scene(native))
        self.stack.enter_context(solver_storage(native, get))
        put = native.movement.put
        self.setting = native.base+0x20c5b00
        self.stack.callback(put, self.setting, "B", get(self.setting, "B")[0])
        for w in wrappers:
            driver, info, leg = w+0x4a00, w+0x4c00, w+0x4d00
            data = get(w+0x340)[0]
            put(w+0x418, "Qii", w+0x4ec0, bones, bones)
            put(w+0x4ec0, f"{bones}h", -1, *(p for j in range(self.count) for p in (0, 3*j+1, 3*j+2)))
            put(w+0x100, "Q", driver)
            put(w+0x120, "Q", w+0x4f00)
            put(w+0x4f10, "4f", 0, 0, 1, 0)
            put(w+0x130, "Q", caster)
            put(data+0x30, "12f", 0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 0)
            put(data+0x88, "Q", info)
            put(driver+0x10, "Qii", driver+0x80, 0, self.count)
            put(info+0x10, "Qii4fI", leg, self.count, self.count, 16, 12, 0, 1.125, 34)
            if self.count == 4:
                put(info+0x34, "3f2xB", .35, .7, 4, config["narrow"])
            for j in range(self.count):
                put(leg+96*j+16, "8f7f3h", 1, 0, 0, 0, 0, 1, -4, 0, 10, 16, 60, -10, 179, 0, 65,
                    1+3*j, 2+3*j, 3+3*j)
        branches = (0xbcc98d, 0xbccb46, 0xbccd00, 0xbccac4, 0xbccc9a, 0xbccd0c) if config.get("gates") else ()
        for r in (0xad2300, 0xbccabb, 0xbccc24, 0xb0a8d0, *branches):
            at = native.base+r
            hook = native.u.hook_add(UC_HOOK_CODE, self.observe, begin=at, end=at)
            self.stack.callback(native.u.hook_del, hook)

    def track(self, output):
        p = self.get(output)[0]
        assert self.get(p+4, "I")[0] == 12
        f = self.get(p+200, "f")[0]
        return [f, self.get(p+self.get(p+196, "h")[0], "12f") if f else None]

    def observe(self, u, at, size, _):
        node = u.reg_read(x.UC_X86_REG_RCX)
        r = at-self.native.base
        if r in (0xbcc98d, 0xbccb46, 0xbccd00, 0xbccac4, 0xbccc9a, 0xbccd0c):
            i = self.wrappers.index(u.reg_read(x.UC_X86_REG_RSI))
            if r in (0xbccac4, 0xbccc9a, 0xbccd0c):
                self.rows[i]["reset"] = True
            else:
                self.rows[i]["path"] = {0xbcc98d: "blend", 0xbccb46: "direct", 0xbccd00: "zero"}[r]
        elif r in (0xbccabb, 0xbccc24):
            i = self.wrappers.index(u.reg_read(x.UC_X86_REG_RSI))
            p = self.get(u.reg_read(x.UC_X86_REG_RSP)+0x30)[0]
            self.rows[i]["world"] = self.get(p+self.get(p+20, "h")[0], "12f")
            self.rows[i]["interpolated"] = at == self.native.base+0xbccabb
        elif at == self.native.base+0xad2300:
            i = self.wrappers.index(node-0x4a00)
            self.rows[i]["input"] = self.track(u.reg_read(x.UC_X86_REG_R8))
            self.rows[i]["first"] = len(self.calls)
        else:
            i = self.wrappers.index(self.get(u.reg_read(x.UC_X86_REG_RDX))[0]-0xc0)
            self.rows[i]["writer"] = (node-0x134110-i*self.shift)//0x300
            self.rows[i]["leg"] = self.get(node+0x80)[0]

    def prepare(self, step, seed):
        put = self.native.movement.put
        self.rows = [{}, {}]
        self.calls.clear()
        if self.count == 4:
            from native_foot_cast import scene, box_scene, tilt_scene
            k = step+40*seed
            self.spec = box_scene(k, seed%2 == 1) if self.boxes else scene(k)
            if self.physical and self.physical.solid:
                self.spec = self.physical.spec
            elif self.physical and self.physical.boxes:
                self.spec = tilt_scene(k, False)
            elif self.physical:
                # The worker's sorted list contains one shape at identity.
                mask, _, hit = self.spec["shapes"][(step+seed) % 5]
                self.spec.update(world=True, proxy=True, race=(self.spec["race"] or 0) & 0x20000,
                                 shapes=[(mask, (1,0,0, 0,1,0, 0,0,1, 0,0,0), hit)])
            self.configure(self.spec)
        else:
            self.hits[:] = [None if (step+j+seed)%5 in (1, 2) else (.3+j*.08, (0, .6, .8)) for j in range(4)]
        for i, row in enumerate(self.rows):
            row["gain"] = .15+.1*((step+seed+i) % 8)
            for state in range(4):
                put(0x134160+state*0x300+i*self.shift, "f", row["gain"])
        self.enabled = (step+seed) % 13 != 2
        self.allowed = (step+seed//2) % 9 != 0
        put(self.setting, "B", self.enabled)
        put(self.frame+0x2e, "B", self.allowed)

    def snapshot(self):
        end = len(self.calls)
        for w, row in reversed(list(zip(self.wrappers, self.rows))):
            row["buffer"] = self.track(self.get(w+0x220)[0])
            def feedback(at):
                if self.count == 1:
                    return self.get(at, "fBB")
                return [self.get(at+48*j, "fBB") for j in range(self.count)]
            row["feedback"] = feedback(w+0x4aa8)
            row["error"] = self.get(w+0x4a40, "f")[0]
            if "leg" in row:
                leg = row.pop("leg")
                row["copied"] = feedback(leg+32)
                if self.count == 4:
                    row["writerPoints"] = [self.get(leg+48*j, "3f") for j in range(self.count)]
            start = row.pop("first", end)
            row["calls"] = self.calls[start:end]
            if self.count == 4:
                if not self.physical or not self.physical.solid:
                    row["scene"] = self.spec
                slot = self.order.index(self.wrappers.index(w))
                row["latched"] = self.get(self.cached+56*slot+0x30, "B")[0]
                row["points"] = [self.get(w+0x4a80+48*j, "3f") for j in range(self.count)]
                row["normals"] = [self.get(w+0x4a90+48*j, "3f") for j in range(self.count)]
                row["translation"] = self.get(w+0x4a20, "3f")
            else:
                row["hits"] = self.hits[start:end]
            end = start
        assert end == 0
        return dict(enabled=self.enabled, allowed=self.allowed, drivers=self.rows)

    def close(self):
        self.stack.close()


class SceneFeet:
    def __init__(self, native, wrappers, frame, get):
        self.native, self.frame, self.get = native, frame, get
        self.wrappers = wrappers
        self.drivers = [w+0x4a00 for w in wrappers]
        u, put, base = native.u, native.movement.put, native.base
        self.setting = base+0x20c5b00
        self.saved = bytes(u.mem_read(self.setting, 1))
        for w, driver in zip(wrappers, self.drivers):
            put(w+0xb88, "Q", w+0x4c00)  # character data +88: foot IK info
            put(w+0x100, "Q", driver)
            put(driver+0x10, "QII", driver+0x80, 2, 2)
            # Only the first feedback entry owns a solver. Its virtual
            # destructor is external; AD41C0 performs the actual cleanup.
            put(driver+0x100, "QQ", driver+0x108, driver+0x110)
            u.mem_write(driver+0x110, b"\xc3")
        self.hooks = [u.hook_add(UC_HOOK_CODE, self.observe, begin=a, end=a) for a in
                      [base+0xad4280, base+0xad2300, base+0xad41c0, *(d+0x110 for d in self.drivers)]]

    def observe(self, u, at, size, _):
        r = at-self.native.base
        rcx = u.reg_read(x.UC_X86_REG_RCX)
        if r == 0xad4280:
            self.rows[self.drivers.index(rcx)]["timed"] = True
        elif r in (0xad2300, 0xad41c0):
            row = self.rows[self.drivers.index(rcx)]
            assert "pass" not in row
            row["pass"] = "reset" if r == 0xad41c0 else "process"
            if r == 0xad2300:
                data = self.get(u.reg_read(x.UC_X86_REG_R8))[0]
                assert self.get(data+4, "I")[0] == 3
                row["world"] = self.get(data+self.get(data+0x14, "h")[0], "12f")
                row["bones"] = self.get(data+0x32, "h")[0]
        else:
            assert rcx == at-16 and u.reg_read(x.UC_X86_REG_EDX) == 1
            self.rows[self.drivers.index(rcx-0x100)]["released"] = True

    def prepare(self, step, seed):
        put = self.native.movement.put
        self.rows = [{}, {}]
        self.enabled = (step+seed) % 7 != 2
        self.allowed = (step+seed//2) % 4 != 0
        put(self.setting, "B", self.enabled)
        put(self.frame+0x2e, "B", self.allowed)
        for i, d in enumerate(self.drivers):
            if not step or (step+i) % 5 == 0:
                self.rows[i]["seed"] = True
                for j in range(2):
                    leg = d+0x80+48*j
                    put(leg, "4f", 1, 2, 3, 4)
                    put(leg+0x20, "QfBB", 0 if j else d+0x100, 5, 1, 1)

    def snapshot(self):
        get = self.get
        for w, d, row in zip(self.wrappers, self.drivers, self.rows):
            row["flag"] = bool(get(w+0x249, "B")[0])
            row["delta"] = get(d+0x4c, "f")[0]
            row["active"] = bool(get(d+0xa0)[0])
            for j in range(2):
                leg = d+0x80+48*j
                live = j or row["active"]
                assert get(leg, "4f") == ((1, 2, 3, 4) if live else (0,)*4)
                assert get(leg+0x28, "fBB") == ((5, 1, 1) if live else (0,)*3)
        return dict(enabled=self.enabled, allowed=self.allowed, drivers=self.rows)

    def close(self):
        for hook in self.hooks:
            self.native.u.hook_del(hook)
        self.native.u.mem_write(self.setting, self.saved)


@contextmanager
def solver_storage(native, read):
    from native_machine import STUB, HEAP
    put = native.movement.put
    cursor = read(STUB+32, "Q")[0]
    free = read(native.tls+0x90, "Q")[0]
    # A9EF70 destroys the solver and returns its storage to the TLS
    # allocator. Verify each release and reclaim the arena per schedule.
    address = STUB+8

    def release(u, at, size, _):
        if read(u.reg_read(x.UC_X86_REG_RSP), "Q")[0] == native.base+0xa9efc6:
            assert HEAP <= u.reg_read(x.UC_X86_REG_RDX) < read(STUB+32, "Q")[0]
            assert u.reg_read(x.UC_X86_REG_R8D) == 240

    hook = native.u.hook_add(UC_HOOK_CODE, release, begin=address, end=address)
    try:
        put(native.tls+0x90, "Q", STUB+8)
        yield
    finally:
        native.u.hook_del(hook)
        put(STUB+32, "Q", cursor)
        put(native.tls+0x90, "Q", free)


@contextmanager
def lateral_slots(native):
    """AD56F9 leaves both the point and its valid byte alone on a miss."""
    slots = [None, None]

    def seed(u, at, size, _):
        if u.reg_read(x.UC_X86_REG_RDI) != 0:
            return
        valid = u.reg_read(x.UC_X86_REG_R14)
        points = u.reg_read(x.UC_X86_REG_RSI)
        for i, point in enumerate(slots):
            native.movement.put(valid+i, "B", point is not None)
            if point:
                native.movement.put(points+16*i, "4f", *point, 0)

    address = native.base+0xad5673
    hook = native.u.hook_add(UC_HOOK_CODE, seed, begin=address, end=address)
    try:
        yield slots
    finally:
        native.u.hook_del(hook)


def solves(native, batch=False, alignment=False, scaled=False, routes=False):
    """AD2300 on private poses with an explicit track 11 and an external ray caster."""
    from native_tracks import Tracks, IDENTITY, CHARACTER, CONTEXT, OUTPUT
    from native_machine import STUB, HEAP
    from native_foot import scene
    u, put = native.u, native.movement.put
    with (ExitStack() as stack, scene(native) as (_, _, caster, read, calls, hits), solver_storage(native, read),
          lateral_slots(native) as slots):
        driver, info, legs, data, parents = (0x13b000+i for i in (0, 512, 768, 1536, 2048))
        rig = CHARACTER+0x140
        table = driver+0x900
        modes = [(count, None, 1, 1) for count in (1, 2, 4)]
        if routes:
            from native_foot_cast import provider, scene as ray_scene
            prepare, trace, cached, _ = stack.enter_context(provider(native))
            db = read(native.base+0x325bb88, "Q")[0]
            alignment = True
            modes = [(count, width, .35, .7) for count, width in ((1, None), (2, None), (4, 4))]
        elif scaled:
            alignment = True
            modes = [(count, width, .35, .7) for count, width in ((1, None), (2, None),
                     (4, None), (4, 0), (4, 4))]
        elif alignment:
            modes = [(count, width, forward, sideways) for count in (2, 3, 4)
                     for width in ((None,) if count == 2 else (None, 4, 0))
                     for forward, sideways in ((1, 1), (.35, .7), (0, 1), (1, 0))]
        for variant, (count, width, forward, sideways), lock, rotated, feedback, limit in itertools.product(
                (0, 1), modes, (False, True), (False, True), (0, .45), (65,) if alignment else (65, 180)):
            reference = [IDENTITY] + [[*p, *IDENTITY[3:]] for j in range(count) for p in
                                     ((j*5, 0, 22), (0, 4, -9), (0, -4, -7))]
            size = len(reference)
            if alignment:
                for j in range(count):
                    reference[1+3*j][1] = -4 if j < 2 else 4
            if variant:
                for j in range(count):
                    reference[3+j*3][4:8] = (0, 0, .6, .8)
            t = Tracks(native, reference)
            put(table, "Qii", table+16, 1, 2)
            put(table+16, "q8xQQq", -1, CHARACTER, table+80, -1)
            put(table+80, "QQ", OUTPUT, CONTEXT)
            put(STUB+32, "Q", HEAP+0x8000)
            put(rig+24, "Qii", parents, size, size)
            put(rig+48, "i", size)
            put(parents, f"{size}h", -1, *(p for j in range(count) for p in (0, 3*j+1, 3*j+2)))
            put(CHARACTER+0x40, "Q", driver)
            put(CHARACTER+0x60, "Q", data+256)
            put(data+272, "4f", 0, 0, 1, 0)
            put(CHARACTER+0x70, "Q", caster)
            put(CHARACTER+0x140, "Q", data)
            put(data+48, "4f", 0, 0, 1, 0)
            put(data+64, "8f", 0, 1, 0, 0, 1, 0, 0, 0)
            put(data+0x88, "Q", info)
            put(driver+0x10, "Qii", driver+0x80, 0, count)
            offset = 1.125 if variant else 0
            ground = .875 if scaled else 0
            put(info+0x10, "Qii4fI", legs, count, count, 16, 12, ground, offset, 34)
            put(info+0x40, "BB", lock, not lock)
            if alignment:
                put(info+0x34, "3f", forward, sideways, width or 0)
                put(info+0x42, "B", width is not None)
            for j in range(count):
                put(legs+96*j+16, "8f7f3h", 1, 0, 0, 0, 0, 1, -4, 0, 10, 16, 60, -10,
                    179, 0, limit, 1+j*3, 2+j*3, 3+j*3)
            rows = []
            gains = [.4, .25, .6, .9, .8, .35, feedback, .65, 0, 0, 30, .62]
            fractions = (1, 1, .2, .2, .8, 1, 1, 1, 1, .5, .2, .25, 1, 1, 1, 1)
            if variant:
                gains = [1, .6, .2, 1, .4, .45, feedback, .25, 0, .55, 0, .25]
                fractions = (1, 1, None, 1, 0, 1, 1.2, 1.2, .6, .6, 1, 0, .2, .2, .6, 1)
            if alignment:
                gains[8] = .4
            for i, fraction in enumerate(fractions):
                world = [i*.5, -1, .25, *IDENTITY[3:]]
                local = [b.copy() for b in reference]
                if scaled:
                    # AD42B0 reads character world only when constructing a solver.
                    # AD25D2 instead reads track 0 every time.
                    character_scale = (.75, 1.375, .65, 1.8)[i//4]
                    put(read(CHARACTER+0x88, "Q")[0]+32, "4f", *([character_scale]*4))
                    world[8:11] = [(.625, 1.25, 1, 1.15)[i%4]]*3
                    local[0][0:3] = [.5, -1.5, 2.25]
                if rotated:
                    world[4:8] = (.2, .4, .4, .8) if i >= 8 else (0, 0, .6, .8)
                    local[0][4:8] = (0, 0, .6, .8)
                for j in range(count):
                    if i in (5, 6, 10):
                        local[3+j*3][2] = 0
                    if rotated:
                        local[1+j*3][4:8] = (.2, .4, .4, .8)
                        local[2+j*3][4:8] = (0, -.6, 0, .8)
                        local[3+j*3][4:8] = (-.6, 0, 0, .8) if i % 2 else (0, .6, 0, .8)
                t.output(OUTPUT, [world, IDENTITY, *local])
                p = OUTPUT+16
                if scaled:
                    prefix = (size, 1, size-1, 2, 1, size//2, 3, size)[i%8]
                    local = local[:prefix]
                    valid = [bool((i+j+int(rotated))%3) for j in range(prefix)] if i%3 else None
                    mask = (1 << (prefix+1))-1 if valid is None else sum(1 << j for j, v in enumerate(valid) if v)
                    put(p+48, "hh", prefix, prefix)
                    put(p+160+prefix*48, "I", mask)
                length = 96+len(local)*48+16
                start = 224 if routes else 208
                u.mem_write(p+start, bytes(u.mem_read(p+64, length)))
                u.mem_write(p+64, bytes(start-64))
                put(p, "II", start+length+48, 3 if fraction is None else 12)
                for j in range(3):
                    put(p+20+j*16, "h", start+j*48)
                put(p+192, "hhhhfBB", 1, 1, start+length, 48, fraction or 0, 0, 0)
                put(p+start+length, "12f", *gains)
                if routes:
                    k = i+16*(variant+2*rotated+4*lock+8*count)
                    spec = ray_scene(k)
                    prepare(spec)
                    native.call(0x54b530, cached)
                    # A map miss permits character +70, then world +148.
                    registered = i not in (2, 4, 6, 8, 9, 12, 14)
                    character = i in (0, 2, 4, 7, 11)
                    fallback = i not in (2, 6, 8, 11)
                    put(db+0x100, "Q", CHARACTER if registered else CHARACTER+16)
                    put(CHARACTER+0x70, "QQ", caster if character else 0, driver+0x1000 if fallback else 0)
                    put(driver+0x1120, "4f", 0, 0, 1, 0)
                    # A second valid-looking slot must never be dereferenced
                    # while the character supplies its own caster.
                    put(driver+0x1148, "Q", (driver+0x1200 if character else caster) if fallback else 0)
                    attached = (i+lock) % 4 != 2
                    track12 = (None, .5, 1, 0, -.5)[(i+rotated) % 5]
                    put(CHARACTER+0x38, "Q", data+768 if attached else 0)
                    if track12 is not None and fraction is not None:
                        put(p+4, "I", 13)
                        put(p+216, "f", track12)
                    disabled = i in (10, 11) and lock
                    native.call(0xad4260, driver, int(disabled))
                hits[:] = [None if (i+j) % 4 == 2 else (.25+(j%2)*.4, (0, .6, .8)) for j in range(count)]
                hits[:] = [h for hit in hits for h in (hit, None)]
                probes = width and fraction and read(driver+0x49, "B")[0]
                if probes:
                    slots[:] = [(4, -2, 3) if i & 4 else None, (-1, 1, .5) if i & 8 else None]
                    hits[:0] = [None if i & 1 else (.24, (0, 0, 1)), None if i & 2 else (.68, (0, 0, 1))]
                calls.clear()
                dt = (1/60, 1/30, .04, .0167)[i//4]
                native.call(0xad4280, driver, xmm1=dt)
                if batch:
                    native.call(0xafee20, 0, table, limit=200000)
                else:
                    native.call(0xad2300, driver, CONTEXT, OUTPUT, limit=200000)
                assert read(driver+0x18, "I")[0] == count
                rows.append(dict(world=world, local=local, dt=dt, fraction=fraction, hits=hits.copy(),
                                 calls=calls.copy(), error=read(driver+0x40, "f")[0],
                                 legs=[read(driver+0x80+48*j+40, "fBB") for j in range(count)],
                                 pose=[read(p+start+48*j, "12f") for j in range(len(local)+2)]))
                if routes:
                    rows[-1].update(registered=registered, character=character, fallback=fallback, disabled=disabled,
                                    attached=attached, track12=track12, scene=spec, trace=trace.copy(),
                                    latched=read(cached+0x30, "B")[0], translation=read(driver+0x20, "3f"))
                if scaled:
                    rows[-1].update(characterScale=character_scale, valid=valid, mask=read(p+208+length-16, "I")[0])
                if alignment:
                    if probes:
                        rows[-1]["scratch"] = slots.copy()
                    rows[-1]["points"] = [read(driver+0x80+48*j, "4f") for j in range(count)]
                    rows[-1]["normals"] = [read(driver+0x90+48*j, "3f") for j in range(count)]
            extra = dict(width=width, forward=forward, sideways=sideways) if alignment else {}
            if scaled:
                extra["ground"] = ground
            yield dict(count=count, lock=lock, limit=limit, offset=offset, reference=reference, gains=gains, rows=rows, **extra)
