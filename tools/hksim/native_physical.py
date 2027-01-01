"""Ordinary movement and animation workers sharing a live quadruped proxy."""
from contextlib import closing, ExitStack
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_proxy import proxy_scene, with_materials
from native_stride import run
from native_transform import synced


def physical(native, exterior=False, feet=False, boxes=False, solid=False, ledge=False):
    solid |= ledge
    with proxy_scene(native, True) as scene, ExitStack() as stack:
        dispatch = None
        if solid:
            from native_linear import dispatcher
            from native_collector import history_heap
            dispatch = dispatcher(native, stack)
            stack.enter_context(history_heap(native, scene))
            stack.callback(native.call, 0x10dd460, scene.controller+0x350)
        worker = PhysicalWorker(native, scene, exterior, feet or boxes or solid, boxes or solid, solid)
        try:
            with closing(with_materials(native, run(native, scene, True, None, False, worker,
                                                   attached=solid, dispatch=dispatch, penetrating=ledge))) as frames:
                worker.frames = frames
                yield from synced(native, managed=True, embedded=True, feedback=True, actions=True,
                                  prepared=True, scheduled=True, ordinary=True, physical=worker)
        finally:
            worker.close()


class PhysicalWorker:
    def __init__(self, native, scene, exterior, feet, boxes=False, solid=False):
        self.native, self.scene = native, scene
        self.feet, self.animating = feet, False
        self.boxes, self.solid = boxes, solid
        self.controller = scene.controller
        self.actor = 0x1840000
        base, u, put = native.base, native.u, native.movement.put
        self.saved = [(base+r, bytes(u.mem_read(base+r, 8))) for r in (0x32303b8, 0x32432d4, 0x32432dc)]
        put(base+0x32303b8, "Q", scene.arena+0x5800)
        self.exterior = exterior
        put(scene.arena+0x58c0, "Q", int(not exterior))
        if exterior:
            # Four flat LAND cells around the origin. The native grid
            # performs lookup and interpolation after the move-finish sink.
            grid = scene.arena+0x5a00
            put(scene.arena+0x5878, "Q", grid)
            put(grid+0x10, "I4xQ", 5, grid+0x40)
            u.mem_map(0x1c00000, 0x18000)
            for j in range(4):
                cx, cy = j % 2 - 1, j // 2 - 1
                cell = 0x1c00000 + j*0x6000
                put(grid+0x40+8*((cx+2)*5+cy+2), "Q", cell)
                put(cell+0x44, "B", 7)
                put(cell+0x128, "Q", cell+0x200)
                put(cell+0x70, "Q", cell+0x500)
                put(cell+0x540, "Q", cell+0x1000)
                put(cell+0x59b8, "ii", cx, cy)
        put(base+0x32432d4, "fIfI", 4096**2, 0, 2048**2, 0)
        u.mem_write(scene.stub+208, bytes.fromhex("4889c8 c3"))
        # 1096BD0: one already sorted candidate with identity world basis.
        candidate = scene.arena+0x5d00
        put(scene.phantom+0x1a0, "QI", candidate, 1)
        put(candidate+8, "Q", candidate+16)
        put(candidate+16, "Q8xQ", candidate+80, candidate+96)
        put(candidate+80, "Q", scene.table)
        put(candidate+96, "16f", 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0)
        put(scene.table+0x58, "Q", scene.stub+17)
        self.hooks = [u.hook_add(UC_HOOK_CODE, self.observe, begin=base+r, end=base+r) for r in
                      (0x14e68f0, 0x689c78, 0x689c7d, 0x67d148, 0x17eed0, 0x1096cf8, 0x1096df3,
                       0x68a05f, 0x68a091)]
        if feet:
            for r in (0x7dd899, 0x68a011, 0x7839c0):
                self.hooks.append(u.hook_add(UC_HOOK_CODE, self.foot_service, begin=base+r, end=base+r))
        u.ctl_remove_cache(base+0x689370, base+0x68a445)

    def foot_service(self, u, at, size, _):
        r = at-self.native.base
        if r == 0x7839c0:  # unrelated tail of 6E5280
            u.reg_write(x.UC_X86_REG_RIP, self.scene.stub+17)
            return
        frame, offset = (x.UC_X86_REG_RSP, 0x48) if r == 0x7dd899 else (x.UC_X86_REG_RBP, 0xa0)
        self.row["preserve"].append(self.scene.read(u.reg_read(frame)+offset, "B")[0])

    def before_animation(self):
        # 20B4D90: movement wait → 6E5280 → second wait → animation.
        if self.solid:
            self.save_cache()
            # Supplied scene synchronization: use the post-move actor
            # translation on both characters, preserving their own bases.
            get = self.scene.read
            for i, w in enumerate(self.wrappers):
                self.native.movement.put(w+0x900, "3f", *get(self.actor+0x54, "3f"))
                self.inputs[i] = get(w+0x900, "12f")
        if self.boxes:
            self.row["afterFilter"] = self.scene.read(self.scene.phantom+0x4c, "I")[0]
            calls = self.row["tiltCalls"] = self.trace.copy()
            self.trace.clear()
            for target, ray in calls:
                if target == -2:
                    self.row["phantomRays"] += 1
                    self.row["rays"].append(ray[:6])
            if self.solid:
                self.row["boxCalls"] = [index for index, _ in calls if index >= 0]
        self.native.call(0x6e5280)
        self.animating = True

    def observe(self, u, at, size, _):
        r = at-self.native.base
        get = self.scene.read
        if (self.animating or self.boxes) and r in (0x1096cf8, 0x1096df3):
            return  # real layer test and shape slot
        if r == 0x1096cf8:
            u.reg_write(x.UC_X86_REG_RAX, 1)
            u.reg_write(x.UC_X86_REG_RIP, at+size)
        elif r == 0x1096df3:
            ray = u.reg_read(x.UC_X86_REG_R8)
            hit = u.reg_read(x.UC_X86_REG_R9)
            fraction = self.row["fractions"][len(self.row["rays"])]
            self.row["rays"].append(get(ray, "3f4x3f"))
            self.row["phantomRays"] += 1
            self.native.movement.put(u.reg_read(x.UC_X86_REG_RDX), "B", fraction is not None)
            if fraction is not None:
                self.native.movement.put(hit, "5f", 0, 0, 1, 0, fraction)
            u.reg_write(x.UC_X86_REG_RIP, at+size)
        elif r == 0x14e68f0:
            u.reg_write(x.UC_X86_REG_RAX, self.row["force"])
            u.reg_write(x.UC_X86_REG_RIP, self.scene.stub+17)
        elif r == 0x17eed0:
            u.reg_write(x.UC_X86_REG_RAX, self.scene.arena+0x5c00)
            u.reg_write(x.UC_X86_REG_RIP, self.scene.stub+17)
        elif r == 0x689c78:
            assert u.reg_read(x.UC_X86_REG_RCX) == self.controller
            self.row["inputs"] = get(u.reg_read(x.UC_X86_REG_RDX), "8fB")
        elif r == 0x689c7d:
            self.row["status"] = u.reg_read(x.UC_X86_REG_RAX) & 0xffffffff
        elif r == 0x68a05f:
            assert self.exterior and u.reg_read(x.UC_X86_REG_AL)
            self.row["height"] = get(u.reg_read(x.UC_X86_REG_RBP)+0xb8, "f")[0]
        elif r == 0x68a091:
            self.row["target"] = get(u.reg_read(x.UC_X86_REG_RDX), "3f")
        else:
            self.row["integrated"] = get(self.controller+0x218, "I")[0]

    def prepare(self, step):
        self.animating = False
        self.row = next(self.frames)
        if self.feet:
            self.row["preserve"] = []
        self.row["phantomRays"] = 0
        assert self.row["frame"] == step
        if not step:
            self.native.movement.put(self.actor+0x54, "3f", 0, 0, 0)
        if self.exterior:
            self.row["land"] = (110, 75, 0, -45)[self.row["scene"] % 4]
            if not step:
                for j in range(4):
                    self.native.movement.put(0x1c059c0+j*0x6000, "f", self.row["land"])
        self.row["force"] = (step+self.row["scene"]) % 3 == 0

    def attach(self, feedback, actions):
        put = self.native.movement.put
        assert feedback.actor == self.actor
        put(feedback.root, "Q", feedback.root+16)
        put(feedback.root+16+0x28, "Q", self.scene.stub+208)
        put(actions.defaults+0xbf9, "BB", 1, 1)
        put(actions.defaults+0x1e8, "QQ", actions.forms, actions.forms+64)

    def snapshot(self):
        c, get = self.controller, self.scene.read
        if self.solid:
            self.row["publishedCache"] = self.cache()
        assert bool(self.row["events"]) == ("inputs" in self.row)
        if self.feet:
            assert len(self.row["preserve"]) == 2*len(self.row["events"])
        self.row.update(actor=get(self.actor+0x54, "3f"), output=get(c+0x90, "3f"),
                        timers=get(c+0x224, "3f"), mode=get(c+0x200, "i")[0],
                        pending=get(c+0x21c, "i")[0], tilt=get(c+0x24c, "3f"),
                        phantom=get(self.scene.phantom+0xf0, "3f4x3f4x3f4x3f"))
        if self.exterior:
            self.row.update(fall=get(c+0x240, "ff"), measured=get(self.scene.proxy+0x60, "3f"),
                            old=get(self.scene.proxy+0x70, "3f"), contacts=get(self.scene.proxy+0x28, "I")[0])
        return self.row

    def close(self):
        if self.exterior:
            self.native.u.mem_unmap(0x1c00000, 0x18000)
        for hook in self.hooks:
            self.native.u.hook_del(hook)
        for at, value in self.saved:
            self.native.u.mem_write(at, value)
