"""AE 59334/59336/59335 on a persistent, flat hkbStateMachine."""
import itertools
import random
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_tracks import Tracks, IDENTITY, CONTEXT

SM, EVENT, STATES, TABLE = 0x138000, 0x138110, 0x138200, 0x138300
HEAP, STUB = 0x800000, 0x120300
QUEUE, NOTIFY = 0x136000, 0x137000
CLONES = [0x13d010 + i*0x110 for i in range(7)]


def allocator(native):
    """Bounded scratch for hkArray growth. Return the actual capacity in bytes."""
    u, put = native.u, native.movement.put
    u.mem_map(HEAP, 0x10000)
    put(native.base + 0x20bce08, "Q", STUB + 64)
    put(STUB + 64 + 16, "QQQQ", STUB + 8, STUB, STUB + 8, STUB + 16)
    put(0x121088, "Q", STUB + 24)
    u.mem_write(STUB, b"\xc3"*25)
    def allocate(u, address, size, data):
        if address == STUB + 24:
            assert u.reg_read(x.UC_X86_REG_EDX) == 144
            i = u.mem_read(STUB + 48, 1)[0]
            put(STUB + 48, "B", i+1)
            u.reg_write(x.UC_X86_REG_RAX, CLONES[i])
            return
        if address == STUB + 8:
            return
        resize = address == STUB + 16
        ptr = u.reg_read(x.UC_X86_REG_R9 if resize else x.UC_X86_REG_RDX)
        length, = struct.unpack("<I", u.mem_read(ptr, 4))
        cursor, = struct.unpack("<Q", u.mem_read(STUB + 32, 8))
        assert 0 < length <= 4096 and cursor + length <= HEAP + 0x10000
        if resize:
            old = u.reg_read(x.UC_X86_REG_RDX)
            count = u.reg_read(x.UC_X86_REG_R8D)
            assert count <= length
            if count:
                u.mem_write(cursor, bytes(u.mem_read(old, count)))
        put(STUB + 32, "Q", cursor + ((length + 15) & ~15))
        u.reg_write(x.UC_X86_REG_RAX, cursor)
    u.hook_add(UC_HOOK_CODE, allocate, begin=STUB, end=STUB + 24)


def machine(native, edges, frames, disabled=-1, seconds=0, capacity=3, start=0, change=99, sync_start=None):
    t = Tracks(native, [IDENTITY])
    put, u = t.put, native.u
    t.graph([SM, *CLONES])
    put(STUB + 48, "B", 0)
    put(STUB + 32, "Q", HEAP)
    put(CONTEXT + 8, "Q", 0x131000)
    put(SM, "Q", native.base + 0x19e37f0)
    put(CONTEXT + 0x18, "Q", QUEUE)
    put(QUEUE, "QI", QUEUE + 64, 128)
    put(SM + 0x48, "i", change)
    put(SM + 0x68, "7i", start, 11, -1, -1, -1, 0, -1)
    put(0x1310d8, "Q", 0x131400)
    put(0x131410, "Q", 0x131500)
    put(0x131500, "i", -1 if sync_start is None else sync_start)
    put(SM + 0x85, "BB", capacity, sync_start is not None)
    template = 0x13bd00
    put(template, "Q", native.base + 0x19e2d88)
    put(template + 0x50, "f", seconds)
    put(SM + 0x90, "QII", STATES, 4, 4)
    put(SM + 0xa8, "Q", TABLE)
    put(TABLE, "QII", TABLE + 32, 4, 7)
    u.mem_write(TABLE + 32, b"\xff"*128)
    for i in range(4):
        state = 0x138500 + 128*i
        put(STATES + i*8, "Q", state)
        put(TABLE + 32 + 16*i, "QQ", i, i)
        put(state + 0x58, "Q", 0x13c000 + 0x210*i)
        put(state + 0x68, "ifB", i, 1, i != disabled)
        for side in range(2):
            events = NOTIFY + 128*i + 64*side
            put(state + 0x40 + 8*side, "Q", events)
            put(events + 16, "QII", events + 32, 2, 2)
            put(events + 32, "i12xi", 20 + i + 10*side, 40 + i + 10*side)
    put(SM + 0xfc, "i", -1)
    for i in range(4):
        put(SM + 0xb0 + i*16, "QII", 0x13b000 + i*512, 0, 12)
    for i in range(-1, 4):
        group = [e for e in edges if e[0] == i]
        if not group:
            continue
        assert len(group) <= 12
        array = 0x139000 + (i+1)*0x500
        put(SM + 0xa0 if i < 0 else 0x138550 + 128*i, "Q", array)
        put(array + 16, "QII", array + 32, len(group), len(group))
        for j, (_, target, event, priority, flags, enter, leave, begin, end, condition) in enumerate(group):
            addr = array + 32 + 72*j
            put(addr, "ii8xii", enter, leave, begin, end)
            if seconds:
                put(addr + 32, "Q", template)
            if condition >= 0:
                # Only the virtual condition result is supplied, not the expression VM.
                obj = STUB + 128 + condition*64
                put(addr + 40, "Q", obj)
                put(obj, "Q", obj)
                put(obj + 24, "Q", obj + 32)
                u.mem_write(obj + 32, bytes((0xb0, condition, 0xc3)))
            put(addr + 48, "iiiihh", event, target, -1, -1, priority, flags)
    def snapshot():
        state, = struct.unpack("<i", u.mem_read(SM + 0x80, 4))
        time, _, previous = struct.unpack("<ffi", u.mem_read(SM + 0xf0, 12))
        pending, = struct.unpack("<i", u.mem_read(SM + 0xe8, 4))
        active, = struct.unpack("<i", u.mem_read(SM + 0xb8, 4))
        count, = struct.unpack("<i", u.mem_read(QUEUE + 0x14, 4))
        assert 0 <= count < 128
        emitted = [struct.unpack("<i", u.mem_read(QUEUE + 64 + i*24, 4))[0] for i in range(count)]
        targets = [struct.unpack("<i", u.mem_read(0x13b020 + i*40, 4))[0] for i in range(active)]
        sync, = struct.unpack("<i", u.mem_read(0x131500, 4))
        waiting = [struct.unpack("<i", u.mem_read(0x13b60c + i*24, 4))[0] for i in range(pending)]
        return [state, previous, time, waiting, targets, emitted, sync]
    native.call(0xaf2340, SM, CONTEXT)
    rows = [snapshot()]
    def effects():
        count, = struct.unpack("<i", u.mem_read(SM + 0xb8, 4))
        return [struct.unpack("<Q", u.mem_read(0x13b000 + i*40, 8))[0] for i in range(count)]
    def retain():
        # The fixture owns all clones. Disable destructor calls into the engine heap.
        for effect in effects():
            assert effect in CLONES
            put(effect + 8, "H", 0)
    for events, dt in frames:
        for event in events:
            put(EVENT, "i", event)
            native.call(0xaf2940, SM, CONTEXT, EVENT)
            retain()
            rows.append(snapshot())
        # Explicit child-first test schedule, END_MODE_NONE. Supply the
        # activation timer and refresh remaining as in 59962.
        for effect in effects():
            duration, = struct.unpack("<f", u.mem_read(effect + 0x50, 4))
            age, = struct.unpack("<f", u.mem_read(effect + 0x84, 4))
            put(effect + 0x80, "f", duration - age)
            native.call(0xb1b7c0, effect, CONTEXT, xmm2=dt)
        native.call(0xaf2690, SM, CONTEXT, xmm2=dt)
        retain()
        rows.append(snapshot())
    return dict(edges=edges, disabled=disabled, frames=frames, rows=rows, seconds=seconds,
                capacity=capacity, start=start, change=change, syncStart=sync_start)


def vectors(native):
    allocator(native)

    def edge(target, source=0, event=1, priority=0, flags=0, trigger=(5, 6), initiate=(7, 8), condition=-1):
        return (source, target, event, priority, flags, *trigger, *initiate, condition)

    for source, a, b, priority, opened in itertools.product((0, -1), (0, 2), (0, 2), (-1, 0, 1), ([], [7], [9])):
        # Within one list vs across lists; equal priority, one or both gates open.
        yield machine(native, [edge(1, flags=a), edge(2, source, priority=priority,
                      flags=b | (2048 if source < 0 else 0), initiate=(9, 10))],
                      [(opened + [1], .1), ([9], .2), ([7], .3)])
    for f, priority, g in itertools.product((2, 10), (-1, 0, 1), (0, 2)):
        yield machine(native, [edge(1, flags=f), edge(2, event=2, priority=priority,
                      flags=g, initiate=(9, 10))], [([1, 1, 2], .125), ([7], .25), ([9], .125)])
    for source, flags in ((0, 0), (-1, 0), (-1, 2048), (-1, 2560)):
        for target in (0, 1):
            yield machine(native, [edge(target, source, flags=flags)], [([], .1), ([1, 1], .2)])
    for flags, condition, disabled in itertools.product((0, 32, 256), (-1, 0, 1), (-1, 1)):
        yield machine(native, [edge(1, priority=32767, flags=flags, condition=condition),
                      edge(2, priority=-32768)], [([1], .125)], disabled=disabled)
    for gate, source, interval in itertools.product((1, 2, 3), (0, -1), ((5, 6), (-1, 6), (1, -1), (1, 1))):
        yield machine(native, [edge(1, source, flags=gate | (2048 if source < 0 else 0),
                      trigger=interval, initiate=interval)],
                      [([1, 6], .1), ([5, 6, 1], .2), ([5, 1], .3)])
    for f, p, capacity, g in itertools.product((0, 4, 16, 20), (-1, 0, 1), (1, 3), (0, 16)):
        yield machine(native, [edge(1, flags=f), edge(2, 0 if f & 16 else 1, 2, p, g)],
                      [([1], .125), ([2], .125), ([], .25), ([], .125)], seconds=.5, capacity=capacity)
    for capacity, target in itertools.product((1, 2, 3), (0, 1, 2, 3)):
        yield machine(native, [edge(1), edge(2, 1), edge(target, 2)],
                      [([1], .125), ([1, 1], .25), ([], .125), ([], .125)], seconds=.5, capacity=capacity)
    for duration, flags in itertools.product((0, .25), (0, 2, 16, 64)):
        yield machine(native, [edge(1, 2), edge(2, 1, 2, flags=flags)],
                      [([1], .25), ([11], .125), ([7], .125), ([], .25)], seconds=duration, start=2)
    for initial in (1, 3, 99):
        yield machine(native, [edge(1, 1), edge(2, 3)], [([1], .1), ([], .3)],
                      seconds=.25, sync_start=initial, start=3, change=-1)
    rng = random.Random(59380)
    for i in range(256):
        edges = [edge(rng.randrange(4), source, rng.choice((1, 1, 2)), rng.randint(-1, 1),
                      rng.choice((0, 0, 1, 2, 3, 4, 10, 16, 32, 256)) | (2048 if source < 0 else 0),
                      initiate=rng.choice(((7, 8), (9, 10))), condition=rng.choice((-1, 0, 1)))
                 for source in range(-1, 4) for _ in range(5)]
        frames = [([rng.choice((5, 6, 7, 8, 9, 10)), rng.choice((1, 1, 2, 11))],
                   rng.choice((.1, .125, 1/30))) for _ in range(6)]
        yield machine(native, edges, frames, seconds=rng.choice((0, .125, .27, .5)),
                      capacity=rng.randint(1, 3), start=rng.randrange(4))
