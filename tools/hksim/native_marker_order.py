"""60045/60046: shared marker multiplicity, traversal order and donor changes."""
import itertools
from native_blender import blend_steps
from native_machine import graph_steps


def layouts():
    a = [(0, .25), (1, .75)]
    for b in ([a[0], *a], [*a, a[1]], [(0, .125), *a], [*a, (0, .875)],
              [(0, .25), (0, .25)], [(0, .125), (0, .375), (0, .75)]):
        yield b, a
        yield a, b
    yield [*a, a[1]], [a[0], *a]
    yield [a[0], (2, .5), a[1]], [a[0], a[1], (2, .875)]


def blenders(native):
    for (a, b), loop, dt, master in itertools.product(layouts(), (False, True), (.125, 1/30), (-1, 1)):
        specs = [(1, 1, a), (1.25, 1, b)]
        weights = [(0, w) for w in ([.5, .5], [0, 1], [.25, .75], [1, 0], [.75, .25])]
        frames = [(weights[i//8], dt) for i in range(40)]
        yield blend_steps(native, specs, [0, .125], 1, master, weights[0], frames, loop=[loop]*2)


def graphs(native):
    for (a, b), loop, dt in itertools.product(layouts(), (False, True), (.125, 1/30)):
        specs = [(1, 1, a), (1.25, 1, b), (1.5, .75, a), (1, 1, b)]
        frames = [([1] if i in (3, 5, 23) else [], dt) for i in range(40)]
        yield graph_steps(native, [(0, 5), (.25, 12), (.625, 18)], frames, [0, .125, 0, 0],
                          loop=loop, seconds=.5, mode=1, sync=specs)
