"""BC0C90 named external events sent between manager steps."""
import struct
from unicorn import x86_const as x
from native_machine import QUEUE, SM
from native_pump import schedule


class Notify:
    def __init__(self, native, arena, manager, wrappers, shift, config):
        self.native, self.manager, self.shift = native, manager, shift
        self.seed, self.keys = config["seed"], {}
        self.arg = arena
        put = native.movement.put
        for i, name in enumerate(config.get("names", ("Go", "Other", "Again", "Unused", "Missing"))):
            key = arena+64*(i+1)+16
            self.keys[name] = key
            put(key-16, "I", 0x7fff)
            put(key-8, "I", len(name))
            native.u.mem_write(key, name.encode()+b"\0")
        for j, w in enumerate(wrappers):
            project = self.get(w+0x200, "Q")[0]
            table = arena+0x200+j*256
            put(project+0x160, "Q", table+192)
            put(project+0xac, "I", 1)
            put(project+0xb8, "Q", table+128)
            put(project+0xc8, "Q", table)
            layout = config["layouts"][j]
            exports = self.get(project+0xd0, "Q")[0]
            for k, (name, event) in enumerate(layout.items()):
                put(exports+8*event, "Q", self.keys[name])
                tail = table+24*(k+1) if k+1 < len(layout) else table+128
                put(table+24*k, "Qi4xQ", self.keys[name], event, tail)

    def get(self, at, fmt):
        return struct.unpack("<"+fmt, self.native.u.mem_read(at, struct.calcsize("<"+fmt)))

    def pending(self):
        result = []
        for q in (QUEUE, QUEUE+self.shift):
            array, capacity, head, _, count = self.get(q, "Q4I")
            result.append([self.get(array+24*((head+i) % capacity), "i")[0] for i in range(count)])
        return result

    def send(self, step):
        calls = []
        batch = (("Go",), (), ("Other", "Again"), ("Unused",), ("Missing",),
                 ("Go", "Go", "Go"), (), (), ("Again",), (), (), (), (), ())
        for name in batch[(step+self.seed) % len(batch)]:
            self.native.movement.put(self.arg, "Q", self.keys[name])
            self.native.call(0xbc0c90, self.manager, self.arg, limit=300000)
            accepted = self.native.u.reg_read(x.UC_X86_REG_RAX) & 0xffffffff
            states = [self.get(SM+offset+0x80, "i")[0] for offset in (0, self.shift)]
            calls.append(dict(name=name, accepted=accepted, states=states, pending=self.pending()))
        return calls


def notifications(native):
    from native_manager import references
    for k in range(14):
        first = dict(Go=1, Again=21, Unused=6)
        second = dict(Other=1, Again=21, Unused=6)
        if k % 2:
            second.update(Go=1, Other=7)
        if k % 3 == 0:
            first, second = second, first
        config = dict(payloads=None, first=k % 3, mask=k % 4, limits=[100, 100],
                      shared=False, mute=k % 4 < 2, jobs=bool(k & 2),
                      notify=dict(seed=k, layouts=[first, second]))
        if k % 2:
            config.update(references=references(k), carry=k % 4 == 1)
        yield dict(**config, rows=list(schedule(native, 900, .03125, .35, False, False, config)))


def fading_notifications(native, pairs=False, nested=False):
    """Interrupt up to three effects per wrapper before or between generations."""
    from native_manager import references
    for k in range(14):
        first = dict(Go=1, Other=2, Again=3, Unused=6)
        second = dict(Go=1, Other=3, Again=2, Unused=7)
        for flags in (0, 1, 4, 2, 3, 6):
            fade = dict(seconds=.21875, mode=1+k%3, flags=flags, bound=bool(k & 1),
                        markers=[.09375, .625] if flags & 2 else [])
            if pairs:
                fade.update(pairs=True, bound=True)
            if nested:
                fade["nested"] = True
            config = dict(payloads=None, first=k % 3, mask=k % 4, limits=[100, 100],
                          shared=False, mute=k % 4 < 2, references=references(4+k), carry=bool(k & 2),
                          fade=fade, notify=dict(seed=k, layouts=[first, second]))
            rows = list(schedule(native, 900, .03125, .35, False, False, config | dict(jobs=False)))
            jobs = list(schedule(native, 900, .03125, .35, False, False, config | dict(jobs=True)))
            assert rows == jobs
            yield dict(**config, rows=rows)
