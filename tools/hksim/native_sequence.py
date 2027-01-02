"""BGSGamebryoSequenceGenerator with an external NiControllerSequence."""
import itertools
import math
import struct

from unicorn import UC_HOOK_CODE, x86_const as x

from native_machine import IndexedPoseJob, graph_steps
from native_movement import bits
from native_tracks import REFERENCE


class SequenceJob(IndexedPoseJob):
    clockless = True

    def __init__(self, native, graph, tracks, node, spec):
        super().__init__(native, graph, tracks)
        u, put, base = native.u, tracks.put, native.base
        self.node, self.calls = node, []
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
            if address == mod:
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

    def begin(self, *inputs):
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
