"""1.7.104 hkp3AxisSweep: single insertion/removal, batched updates and
handle queries. The caller supplies world bounds and the 32-bit grid."""
from contextlib import contextmanager
import random
import struct
from native_machine import STUB


@contextmanager
def sweep(native, bounds, grid):
    arena = 0x1e40000
    u, put = native.u, native.movement.put
    cursor = bytes(u.mem_read(STUB+32, 8))
    u.mem_map(arena, 0x10000)
    try:
        put(STUB+32, "Q", native.machine_scratch)
        p = arena+0x200
        put(p, "8f", *bounds[:3], 0, *bounds[3:], 0)
        native.call(0xc07770, arena, p, p+16, 0)
        assert struct.unpack("<i", u.mem_read(arena+0xf0, 4))[0] == 0
        for i, v in enumerate(grid):
            put(p+16*i, "4f", *v, 0)
        native.call(0xc10200, arena, p, p+16, p+32)
        yield arena
    finally:
        u.mem_write(STUB+32, cursor)
        u.mem_unmap(arena, 0x10000)


def sweeps(native):
    u, put = native.u, native.movement.put
    rng = random.Random(0xc08250)

    def read(address, fmt):
        return struct.unpack("<"+fmt, u.mem_read(address, struct.calcsize("<"+fmt)))

    for seed in range(24):
        radius = (8, 8, 8) if seed%2 else (1.75, 4.375, 12.5)
        bounds = [*(-r for r in radius), *radius]
        grid = [radius, [r+r*(seed%3)/1073676288 for r in radius],
                [1073676288/r for r in radius]]
        with sweep(native, bounds, grid) as a:
            p, handles, batch, plus, minus = (a+i for i in (0x200, 0x1000, 0x2000, 0x3000, 0x8000))
            heap = read(STUB+32, "Q")[0]
            nodes = read(a+0xb0, "Q")[0]
            axes = [read(a+0xc0+16*i, "Q")[0] for i in range(3)]
            live, ops = {}, []

            def pairs(address):
                ptr, n = read(address, "Qi")
                assert 0 <= n <= 1024
                return [[(v-handles)//16 for v in read(ptr+16*i, "QQ")] for i in range(n)]

            def box(j):
                if j%11 == 0:
                    return bounds
                if j%11 == 1:
                    return [0]*6
                mid = [rng.choice((-1, 1))*rng.uniform(1, 2) if j%11 == 2 else
                       rng.randrange(-8, 9)/32766 if j%11 == 3 else rng.uniform(-.6, .6) for _ in radius]
                size = [rng.choice((0, .00001, .1, .25, .6)) for _ in radius]
                return [r*(m+sign*s) for sign in (-1, 1) for r, m, s in zip(radius, mid, size)]

            def run(op, ids):
                put(STUB+32, "Q", heap)
                for address in (plus, minus):
                    put(address, "Qii", address+16, 0, 1024)
                volumes = []
                for i, j in enumerate(ids):
                    h = handles+16*j
                    put(batch+8*i, "Q", h)
                    if op in ("add", "move"):
                        v = box(len(ops)+i)
                        put(p+32*i, "8f", *v[:3], 0, *v[3:], 0)
                        volumes.append(read(p+32*i, "3f4x3f"))
                if op == "add":
                    native.call(0xc08250, a, h, p, plus)
                    live[j] = h
                elif op == "remove":
                    native.call(0xc09300, a, h, minus)
                    del live[j]
                elif op == "query":
                    native.call(0xc0ce00, a, h, plus)
                else:
                    put(native.stack+40, "QQ", plus, minus)
                    native.call(0xc0a2f0, a, batch, p, len(ids), limit=500000)
                order = sorted(live, key=lambda i: read(live[i], "I")[0])
                assert [read(live[i], "I")[0] for i in order] == list(range(1, len(order)+1))
                endpoints = []
                for i in ids if volumes else ():
                    slot = read(live[i], "I")[0]
                    y, z, Y, Z, x, X = read(nodes+slot*24, "6H")
                    values = []
                    for axis, pos in zip(axes*2, (x, y, z, X, Y, Z)):
                        key, owner = read(axis+4*pos, "HH")
                        assert owner == slot
                        values.append(key)
                    endpoints.append(values)
                ops.append([op, ids, volumes, endpoints, pairs(plus), pairs(minus), order])

            count = (6, 31, 32, 33, 48, 65)[seed%6]
            for i in range(count):
                run("add", [i])
            for i in range(48):
                if i%6 == 1:
                    run("remove", [rng.choice(list(live))])
                elif i%6 == 4:
                    run("add", [count+i])
                elif i%6 in (0, 3):
                    run("query", [rng.choice(list(live))])
                else:
                    run("move", rng.sample(list(live), min(len(live), (1, 3, 5)[i//3%3])))
            for i in rng.sample(list(live), len(live)):
                run("remove", [i])
            yield dict(bounds=bounds, grid=grid, ops=ops)
