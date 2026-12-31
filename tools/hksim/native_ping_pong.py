"""Mode 3: direction bit, reflected time and the two synchronization periods."""
import itertools

from native_machine import graph_steps
from native_tracks import Tracks, IDENTITY, transform


def clocks(native):
    reference = [[0, 0, 0, 0], [.5, .1, 0, .4], [.25, .7, .2, 1.3]]
    for crop, rate, start, flags, enforced in itertools.product(
            ((0, 0), (.125, .25), (.2, .4)), (-1, 1, 1.73), (0, .125, 1), (0, 2), (0, .7)):
        yield Tracks(native, [IDENTITY]).clock(1, start, rate, 3,
            [.25]*10 + [.125, 1/30, .65, .25, 2.25, .05]*2, reference, 1.3,
            crop=crop, flags=flags, enforced=enforced)


def reentries(native):
    keys = [transform(.15*i, .53*i, i % 3, -1 if i % 2 else 1) for i in range(5)]
    for crop, rate, start, modes in itertools.product(((0, 0), (.125, .25)), (-1, 1.5),
            (0, .125), ([(0, .5)], [(2, .5)], [(3, .5)], [(3, .5), (3, 1), (3, .75)])):
        yield Tracks(native, [IDENTITY]).reentry(3, start, rate, .58, modes, .1, keys, crop=crop)


def graphs(native):
    for dt, flags, fraction, markers in itertools.product(
            (1/30, .125), (0, 2), (0, .25, .75, 1), (0, 2)):
        shapes = [(d, r, [(0, .08), (1, .31)][:markers]) for d, r in
                  ((1, -1), (1.2, .75), (1.375, 1.3), (2, 1))]
        for variant in (("clip",) if fraction else ("clip", "tree", "bound")):
            def speeds(k):
                return [[1.25, -1, 1, -.75][(k//6+j)%4] for j in range(4)]
            frames = []
            for i in range(64):
                frame = ([1] if i in (11, 13, 30) else [], dt)
                if variant == "tree":
                    frame += ([.25 * (1 + i%3)],)
                elif variant == "bound":
                    frame += (speeds(i),)
                frames.append(frame)
            yield graph_steps(native, [(0, 5), (.08, 12), (.37, 18), (.7, 24)], frames,
                              [0, .125, .2, 0], loop=False, seconds=.35, mode=1, sync=shapes, fraction=fraction,
                              flags=[0]*4, trims=[(.125, .25), (0, 0), (.2, .4), (0, .2)], ping_pong=flags,
                              tree=dict(groups=[[1, 2]], states=[0, -1, 3, 0], blendFlags=16,
                                        initial=[.25]) if variant == "tree" else None,
                              direct=dict(start=False, initial=speeds(0)) if variant == "bound" else None)
