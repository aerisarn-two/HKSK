"""Verify the BE1770 graph resource extension selection after path normalization."""
import argparse
from itertools import product
from pathlib import Path

from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x

from native_check import Native, PE, STACK


def verify(exe):
    pe, native = PE(exe), Native(exe)
    u, base, put = native.u, native.base, native.movement.put
    assert pe.qword(base+0x1a08e28+24) == base+0xbe1770
    for rva, name in ((0x19e23a0, "hkbProjectData"), (0x19dda98, "hkbCharacterData"),
                      (0x19e62a8, "hkRootLevelContainer"), (0x19dd770, "hkbBehaviorGraph")):
        start = pe.va2off(base+rva)
        assert pe.d[start:start+len(name)+1] == name.encode()+b"\0"
    for call in (0xbe18dd, 0xbe1970):
        instruction = bytes(u.mem_read(base+call, 5))
        assert instruction[0] == 0xe8 and call+5+int.from_bytes(instruction[1:], "little", signed=True) == 0xbc52e0
    loader, text, slot, data, root = (0x130000+256*i for i in range(5))
    put(slot+0x28, "Q", data)
    put(data+0x20, "Q", root)

    def request(u, address, size, unused):
        ptr = u.reg_read(x.UC_X86_REG_RCX)
        path = bytes(u.mem_read(ptr, 128)).split(b"\0", 1)[0].decode()
        calls.append(path)
        assert path[:-1] == name[:-1]
        assert u.mem_read(u.reg_read(x.UC_X86_REG_R9)+8, 1)[0] == project
        admitted = tag if path.endswith("t") else pack
        if admitted:
            put(u.reg_read(x.UC_X86_REG_RDX), "Q", slot)
            # A resource handle may be admitted without a decoded payload.
            put(slot+0x28, "Q", data if decoded else 0)
        u.reg_write(x.UC_X86_REG_EAX, 0 if admitted else refusal)
        u.reg_write(x.UC_X86_REG_RIP, address+size)

    for call in (0xbe18dd, 0xbe1970):
        u.hook_add(UC_HOOK_CODE, request, begin=base+call, end=base+call)
    count = requests = 0
    for suffix, project, tag, pack, decoded, terminated, refusal in product(
            ("hkx", "HKT", "HKX", "hkt"), (0, 1), (False, True), (False, True),
            (False, True), (False, True), (1, 0x80000000)):
        name = "Graphs\\MixedCase."+suffix
        calls = []
        u.mem_write(text, name.encode()+b"\0")
        put(STACK+0x68, "QH", text, 0xffff if terminated else len(name))
        for reg, value in ((x.UC_X86_REG_RSP, STACK-0x100), (x.UC_X86_REG_RBP, STACK),
                           (x.UC_X86_REG_R13, loader), (x.UC_X86_REG_R14, 0), (x.UC_X86_REG_R15, project),
                           (x.UC_X86_REG_RSI, base+0x1b58020)):
            u.reg_write(reg, value)
        u.emu_start(base+0xbe183c, base+0xbe19a0, count=5000)
        assert u.reg_read(x.UC_X86_REG_RIP) == base+0xbe19a0
        assert calls == [name[:-1]+c for c in ("t" if tag else "tx")]
        success = (tag or pack) and decoded
        assert u.reg_read(x.UC_X86_REG_R15) == (root if success else 0)
        assert u.mem_read(loader+0x81, 1)[0] == success
        requests += len(calls)
        count += 1
    print(f"{count} schedules, {requests} BC52E0 requests")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    verify(parser.parse_args().exe)
