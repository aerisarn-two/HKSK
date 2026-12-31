"""Skyrim's tag-to-listener rewrite and per-character iState arbitration."""
import itertools
import struct
from unicorn import UC_HOOK_MEM_WRITE
from native_machine import effect_registry, STUB
from native_tracks import Tracks, IDENTITY, CONTEXT


def schedule(native, tags, order):
    t = Tracks(native, [IDENTITY])
    t.graph([])
    effect_registry(native)
    graph, manager, symbols, stack = 0x131000, 0x138000, 0x138400, 0x138600
    table, word, pool = 0x138800, 0x138900, 0x139000
    put, u = t.put, native.u
    put(STUB+32, "Q", native.machine_scratch)
    put(graph+0x30, "Q", manager)
    put(manager+0x200, "QQ", symbols, graph)
    put(manager+0x1c0, "I4xQ", 8, stack)
    put(graph+0xd8, "Q", word-32)
    put(word-16, "QII", word, 1, 1)
    put(word, "i", -7)
    # One interned key, one occupied bucket. Both paths look up the
    # same pointer, including the direct clear at BCA80F.
    key = native.base+0x1a06360
    put(native.base+0x326fb40, "Q", key)
    put(symbols+0x7c, "I", 1)
    put(symbols+0x98, "Q", table)
    put(table, "Qi4xQ", key, 0, table)
    machines = []
    for i, (value, priority) in enumerate(tags):
        sm = pool+i*0x500
        state, tag, clip = sm+0x180, sm+0x200, sm+0x280
        machines.append(sm)
        put(sm, "Q", native.base+0x19e37f0)
        put(sm+0x90, "QII", sm+0x110, 1, 1)
        put(sm+0x110, "Q", state)
        put(state+0x58, "Q", tag)
        put(tag, "Q", native.base+0x1a03b98)
        put(tag+0x50, "Qii", clip, value, priority)
        put(clip, "Q", native.base+0x19e3418)
        queue = sm+0x300
        put(queue+8, "QIII", queue+64, 4, 0, 0)
        put(native.stack+40, "Q", queue)
        native.call(0xc44d70, 0, CONTEXT, sm, sm)
        assert struct.unpack("<Q", u.mem_read(state+0x58, 8))[0] == clip
        ptr, count = struct.unpack("<QI", u.mem_read(state+0x30, 12))
        assert count == 1
        listener, = struct.unpack("<Q", u.mem_read(ptr, 8))
        assert struct.unpack("<Q8xii", u.mem_read(listener, 24)) == (native.base+0x1a12bc8, value, priority)
    writes, rows = [], []
    def observe(u, access, address, size, value, data):
        assert size == 4
        writes.append(struct.unpack("<i", struct.pack("<I", value & 0xffffffff))[0])
    hook = u.hook_add(UC_HOOK_MEM_WRITE, observe, begin=word, end=word+3)
    try:
        for index, action in enumerate(order):
            if index == 10:
                put(word, "i", -17)  # unrelated write while two tags are active
            writes.clear()
            native.call(0xaf9520 if action > 0 else 0xaf9570, machines[abs(action)-1], CONTEXT)
            count, = struct.unpack("<I", u.mem_read(manager+0x1e0, 4))
            active = []
            for j in range(count):
                priority, owner, value = struct.unpack("<i4xQi", u.mem_read(stack+24*j, 20))
                active.append([machines.index(owner), value, priority])
            rows.append([struct.unpack("<i", u.mem_read(word, 4))[0], writes.copy(), active])
    finally:
        u.hook_del(hook)
    return dict(tags=tags, order=order, rows=rows)


def vectors(native):
    for priorities, removal in itertools.product(((2, 4, 1, 3), (0, 0, 0, 0), (-1, 2, 2, -3),
                                                  (4, 4, 3, 4)), itertools.permutations(range(1, 5))):
        tags = list(zip((6, 8, 6, 0), priorities))
        yield schedule(native, tags, [1, 2, 3, 4, *(-i for i in removal), *removal, -1, -3, -4, -2])
