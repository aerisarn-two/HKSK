"""Signed hkbClipGenerator playback, including BF629B underflow and zero speed."""
import itertools

from native_machine import graph_steps
from native_tracks import Tracks, IDENTITY, transform


def clocks(native):
    reference = [[0, 0, 0, 0], [.5, .1, 0, .4], [.25, .7, .2, 1.3]]
    for rate in (-1, -2, -3):
        yield Tracks(native, [IDENTITY]).clock(1, 0, rate, 1, [1, 1, .5, .5]*3, reference)
    for crop, rate, loop, start, flags in itertools.product(
            ((0, 0), (.125, .25), (.2, .4)), (-.6, -1, -1.73, 0, -.0001), (0, 1), (0, .125, 1), (0, 1)):
        yield Tracks(native, [IDENTITY]).clock(1, start, rate, loop,
            [.125, 1/30, .65, .25, 2.25, .05]*2, reference, 1.3, crop=crop, flags=flags)


def reentries(native):
    keys = [transform(.15*i, .53*i, i % 3, -1 if i % 2 else 1) for i in range(5)]
    for crop, loop, rate, start, modes in itertools.product(((0, 0), (.125, .25)), (0, 1),
            (-.6, -1.5), (0, .125), ([(0, .5)], [(2, .5)], [(3, .5)], [(3, .5), (3, 1), (3, .75)])):
        yield Tracks(native, [IDENTITY]).reentry(loop, start, rate, .58, modes, .06, keys, crop=crop)


def slow_fades(native):
    """Zero on entry, signed minimum after AE82BD, and a live sync effect."""
    for speed, dt, seconds, loop, marked, schedule in itertools.product(
            (0, .0001, -.0001, .001, -.001), (1/30, .0625), (.0133, .25),
            (False, True), (False, True), ((3, 15, 27), (0, 2, 15))):
        frames = [([1] if i in schedule else [], dt) for i in range(40)]
        for rates in ((speed, 1, speed, -1), (1, speed, -1, speed), (speed, speed, 1, 1)):
            shapes = [(1.375, r, [(0, .125), (1, .75)] if marked else []) for r in rates]
            yield graph_steps(native, [(0, 5), (.25, 10), (.6, 15)], frames, [0]*4,
                              loop=loop, seconds=seconds, mode=1, sync=shapes, trace_modes=True)


def slow_trees(native):
    """Signed minimum-rate controls under B0212A and a synchronized effect."""
    for speed, dt, marked, bound, reverse, schedule in itertools.product(
            (0, .0001, -.0001), (1/30, .0625), (False, True), (False, True),
            (False, True), ((0, 3, 17), (3, 15, 27))):
        for rates in ((speed, 1, -1, 1), (1, speed, 1, -1), (1, 1, speed, -1), (1, speed, speed, 1)):
            shapes = [(d, r, [(0, .125), (1, .75)] if marked else [])
                      for d, r in zip((1, 1.25, 1.375, 1.5), rates)]

            def values(i):
                position = [.375, 0, .5, 1, .625][(i//3) % 5]
                return [position] + (list(rates) if bound else [])

            frames = [([1] if i in schedule else [], dt, values(i)) for i in range(40)]
            states = [-1, 0, 3, -1] if reverse else [0, -1, 3, 0]
            yield graph_steps(native, [(0, 5), (.25, 10), (.6, 15)], frames, [0]*4,
                              seconds=.25, mode=1, sync=shapes, trace_modes=True,
                              tree=dict(groups=[[1, 2]], states=states, blendFlags=17, initial=values(0), rates=bound))
            if reverse:
                # The initialized group owns the first record; every leaf
                # goes through ACE3F0, including the direct return to 0.
                for last in (-1, 0):
                    yield graph_steps(native, [(0, 5), (.25, 10), (.6, 15)], frames, [0]*4,
                                      seconds=.25, mode=1, sync=shapes, trace_modes=True,
                                      tree=dict(groups=[[1, 2]], states=[-1, 0, 3, last], blendFlags=17,
                                                initial=values(0), rates=bound, cloneClips=True))


def graphs(native):
    # Riekling MT WalkR: two SyncRight annotations on exactly the same key.
    for rate in (-1, -.02986554615199566):
        yield graph_steps(native, [], [([], 1/30)]*180, [0]*4, loop=True, rate=rate,
                          sync=[(1, rate, [(1, .3666666746), (0, .8666666746), (0, .8666666746)])]*4)
    for dt, loop, markers, schedule in itertools.product(
            (1/30, .125), (False, True), (0, 2), ((3, 12), (2, 4), (10, 22))):
        shapes = [(d, 1, [(0, .125), (1, d*.675)][:markers]) for d in (1, 1.2, 1.375, 2)]
        def values(i):
            return [[-1, -.75, 1.4, -1.5, .45][(i//5+j)%5] for j in range(4)]
        frames = [([1]*schedule.count(i), dt, values(i)) for i in range(32)]
        for sync in range(1 + loop):
            yield graph_steps(native, [(0, 5), (.08, 12), (.37, 18)], frames, [0, .125, .2, 0],
                              loop=loop, seconds=.25, mode=1, sync=shapes, flags=[2*sync]*4,
                              direct=dict(start=False, initial=values(0)))
    for dt, loop, fraction, markers, rates in itertools.product(
            (1/30, .1), (False, True), (0, .25, 1, None), (0, 2),
            ((-1, -.75, -1.3, -1), (-1, .75, -1.3, 1))):
        if fraction is None and not loop:
            continue
        shapes = [(d, r, [(0, .08), (1, .31)][:markers]) for d, r in zip((1, 1.2, 1.375, 2), rates)]
        for tree in (False, True):
            if tree and fraction:
                continue
            frames = [([1] if i in (2, 13) else [], dt, [[0, .35, 1, .75, .5][(i//2) % 5]]) for i in range(32)]
            yield graph_steps(native, [(0, 5), (.08, 12), (.37, 18), (.7, 24)],
                              frames if tree else [f[:2] for f in frames], [0, .125, .2, 0], loop=loop,
                              seconds=.35, mode=1, sync=shapes, fraction=fraction or 0,
                              flags=[2 if fraction is None else 0]*4, trims=[(.125, .25), (0, 0), (.2, .4), (0, .2)],
                              tree=dict(groups=[[1, 2]], states=[0, -1, 3, 0], blendFlags=17 if fraction is None else 16,
                                        initial=[.25]) if tree else None)
