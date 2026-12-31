"""Observe Skyrim's wrapper-level foot driver on real three-track outputs."""
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x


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
