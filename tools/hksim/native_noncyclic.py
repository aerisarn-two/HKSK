"""AE 60046: single-play, mixed cyclicity and change of phase donor."""
import itertools
from native_blender import blend_steps
from native_machine import graph_steps


def specs(markers):
    shapes = [(1, 1, [.25, .75]), (1.5, 1.2, [.2, 1.1]), (1.125, .75, [.4, .9]), (2, 1, [.5, 1.25])]
    for i, (duration, rate, times) in enumerate(shapes):
        if markers == "zero":
            times[0] = 0
        elif markers == "end":
            times[1] = duration
        elif markers == "subset" and i == 1:
            times = times[1:]
        elif isinstance(markers, int):
            times = times[:markers]
        yield duration, rate, list(enumerate(times))


def blenders(native):
    for loops, markers, (flags, master), dt in itertools.product(
            ([False]*3, [False, True, True], [True, False, False]), (0, 1, 2, "zero", "end", "subset"),
            ((1, -1), (9, -1), (1, 1), (1, 0)), (.125, .1)):
        controls = [(0, w) for w in ([.4, .6, 0], [.2, .4, .7], [0, .8, .2], [0, 0, 1], [.8, 0, .7])]
        frames = [(controls[(i//6) % len(controls)], dt) for i in range(34)]
        yield blend_steps(native, list(specs(markers))[:3], [0, .125, 0], flags, master,
                          controls[0], frames, loop=loops)


def graphs(native):
    for loops, markers, schedule, dt in itertools.product(
            ([False]*4, [False, True]*2, [True, False]*2), (0, 1, 2, "zero", "end", "subset"),
            ((0, 2, 4), (5, 8, 8), (11, 18, 24)), (.125, .1)):
        frames = [([1]*schedule.count(i), dt) for i in range(34)]
        yield graph_steps(native, [(0, 5), (.25, 10), (.6, 15)], frames, [0, .125, 0, 0],
                          loop=loops, seconds=.75, mode=1, sync=list(specs(markers)))


def trees(native):
    for loops, markers, dt in itertools.product(
            ([False]*4, [False, True]*2, [True, False]*2), (0, 1, 2, "subset"), (.125, .1)):
        tree = dict(groups=[[0, 1], [2, 3]], states=[-1, -2, -1, -2], blendFlags=17, initial=[.5]*2)
        frames = [([1] if i in (4, 17) else [], dt, [[.3, .5, 1, 0, .8][(i//3+j) % 5] for j in range(2)])
                  for i in range(30)]
        yield graph_steps(native, [(0, 5), (.25, 10), (.6, 15)], frames, [0, .125, 0, 0],
                          loop=loops, seconds=.5, mode=1, sync=list(specs(markers)), tree=tree)


def special_modes(native):
    """AE90A0 seeks followed by mode 2 external samples or mode 3 reversals."""
    for mode, group, dt, markers, schedule, trim in itertools.product(
            (None, 0, 2), (False, True), (1/30, .125), (0, 1, 2), ((2, 4), (13, 26)), (False, True)):
        shapes = [(d, r, [(0, .08), (1, .31)][:markers]) for d, r in
                  ((1, 1), (1.2, .75), (1.375, 1.3), (2, 1))]
        control = [0, .75, 1, .5, .25, .25, 0, .6, .875, 1, .125]
        tree = direct = None
        if group:
            tree = dict(groups=[[1, 2]], states=[0, -1, 3, 0], blendFlags=17, initial=[.25])
            if mode is None:
                tree.update(controlled=True, initial=[.25, .6])
        elif mode is None:
            direct = dict(start=False, initial=[.6]*4, controlled=True)
        frames = []
        for i in range(40):
            frame = ([1] if i in schedule else [], dt)
            if tree or direct:
                frame += ([control[(i+j*3) % len(control)] for j in range(len((tree or direct)["initial"]))],)
            frames.append(frame)
        yield graph_steps(native, [(0, 5), (.08, 12), (.37, 18), (.7, 24)], frames,
                          [0, .125, .2, 0], loop=False, seconds=.5, mode=1, sync=shapes, tree=tree,
                          direct=direct, ping_pong=mode, trace_modes=True,
                          trims=[(.125, .25), (0, 0), (.2, .4), (0, .2)] if trim else None)
