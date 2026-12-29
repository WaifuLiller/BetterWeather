# Lightning for Canopy Rain: grows bolts as electrical breakdown, and measures them.
#   blender --background --factory-startup --python Reference/lightning.py -- <first> <count> <out dir>      grow some
#   blender --background --factory-startup --python Reference/lightning.py -- pack <out dir>                 put them in Assets/bolts.bin
#
# The model: dielectric breakdown (Niemeyer, Pietronero and Wiesmann 1984), with the field of the charged channel worked out
# from the charges themselves instead of on a grid (Kim, Sewall, Sud and Lin 2007). At each step one place next to the
# channel breaks down, with a chance that goes as the field there to the power eta: low eta gives bushes, high eta wires.
# A tip breaks down most easily straight ahead, where the field of its own sharp end is strongest: unit charges cannot show
# that, so it is put in as a chance that grows with how little the step turns.
# A leader to the ground also feels the ground's pull; one crawling under a cloud keeps to its layer. Steps of about 1/80 of the
# height; below that each step is broken up again so that it turns as real channels do (16 degrees on average, whatever the
# length looked at: Hill 1968).
import os, sys
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
STEPS = 80                                      # cells from cloud to ground
GROUND, CRAWL = 0, 1
PULL, POWER, ONWARD, DOWN = 0.008, 3.5, 2.7, 1.8
KINDS = [(GROUND, s) for s in (3, 8, 14, 21, 33, 40, 57, 62)] + [(CRAWL, s) for s in (5, 12, 27, 31)]
NEAR = np.array([(x, y, z) for x in (-1, 0, 1) for y in (-1, 0, 1) for z in (-1, 0, 1) if (x, y, z) != (0, 0, 0)])


def grow(kind, seed):
    """Cells of the channel in the order they broke down, and the one each came from."""
    rng = np.random.default_rng(seed)
    most = 3600 if kind == GROUND else 1100
    eta = 2.6
    at = [(0, 0, 0)]
    came = [-1]
    have = {(0, 0, 0): 0}
    cand, origin, phi, on, index = np.zeros((0, 3), np.float64), np.zeros(0, int), np.zeros(0), np.zeros(0), {}
    charges = np.zeros((1, 3))
    lean = rng.normal(0, 0.22, 2)
    heading = rng.uniform(0, 2 * np.pi)
    ahead = np.array([np.cos(heading), np.sin(heading), 0.0])

    def outside(p):
        # What pulls on it besides itself: the ground below, or, under the cloud, the charge spread out ahead.
        if kind == GROUND: return PULL * (-p[:, 2]) + 0.25 * PULL * (p[:, 0] * lean[0] + p[:, 1] * lean[1])
        return 0.0005 * (p @ ahead) - 0.02 * np.abs(p[:, 2])

    def add(i):
        nonlocal cand, origin, phi, on
        back = i
        for _ in range(4): back = came[back] if came[back] >= 0 else back
        way = np.array(at[i], np.float64) - at[back] if back != i else (np.array([0.0, 0.0, -1.0]) if kind == GROUND else ahead)
        way /= max(np.linalg.norm(way), 1e-9)
        fresh = []
        for d in NEAR:
            c = (at[i][0] + d[0], at[i][1] + d[1], at[i][2] + d[2])
            if c in have or c in index: continue
            if kind == GROUND and c[2] > 1: continue
            index[c] = True
            fresh.append(c)
        if fresh:
            f = np.array(fresh, np.float64)
            q = np.array(at, np.float64)
            r = np.sqrt(((f[:, None] - q[None]) ** 2).sum(2))
            cand = np.concatenate([cand, f])
            origin = np.concatenate([origin, np.full(len(f), i)])
            step = f - np.array(at[i], np.float64)
            step /= np.linalg.norm(step, axis=1, keepdims=True)
            on = np.concatenate([on, (ONWARD if kind == GROUND else 3.4) * (step @ way) + (DOWN * -step[:, 2] if kind == GROUND else 0.6 * (step @ ahead) - 2.0 * np.abs(step[:, 2]))])
            phi = np.concatenate([phi, (1 - 0.5 / r).sum(1) / 1.0])

    add(0)
    while len(at) < most:
        n = len(at)
        p = phi / n + outside(cand)
        p = (p - p.min()) / max(p.max() - p.min(), 1e-9)
        w = p ** (eta * (1 + (POWER - 1) * min(1.0, n / 300)) if kind == GROUND else 2.2) * np.exp(on)     # the field differs little from place to place over so small a net of charges
        pick = np.searchsorted(np.cumsum(w), rng.random() * w.sum())
        pick = min(pick, len(w) - 1)
        c = tuple(int(v) for v in cand[pick])
        near = [have[(c[0] + d[0], c[1] + d[1], c[2] + d[2])] for d in NEAR if (c[0] + d[0], c[1] + d[1], c[2] + d[2]) in have]
        # From the neighbour that is its closest, the latest of them: a tip grows on.
        near.sort(key=lambda k: (sum(abs(a - b) for a, b in zip(at[k], c)), -k))
        have[c] = n
        at.append(c)
        came.append(near[0])
        keep = np.ones(len(cand), bool)
        keep[pick] = False
        r = np.sqrt(((cand - np.array(c, np.float64)) ** 2).sum(1))
        phi = phi + np.where(r > 0, 1 - 0.5 / np.maximum(r, 1e-9), 0)
        cand, origin, phi, on = cand[keep], origin[keep], phi[keep], on[keep]
        add(n)
        if kind == GROUND and c[2] <= -STEPS: break
        if kind == CRAWL and np.linalg.norm(c) > STEPS * 1.15: break
    return np.array(at, np.float64), np.array(came), rng


def shape(kind, at, came, rng):
    """Strands: from a fork (or the start) to a tip, longest first, each a line of points finely broken up."""
    n = len(at)
    kids = [[] for _ in range(n)]
    for i in range(1, n): kids[came[i]].append(i)
    reach = np.zeros(n)                         # the longest way on from each
    carries = np.ones(n)                        # and how much hangs on it
    for i in range(n - 1, 0, -1):
        reach[came[i]] = max(reach[came[i]], reach[i] + np.linalg.norm(at[i] - at[came[i]]))
        carries[came[i]] += carries[i]
    main = set()
    end = n - 1                                 # what touched the ground (or got furthest) last
    k = end
    while k >= 0:
        main.add(k)
        k = came[k]
    strands, todo = [], [(0, -1, 0)]
    while todo:
        i, parent, depth = todo.pop(0)
        line = [i] if parent < 0 else [came[i], i]
        while kids[i]:
            on = [k for k in kids[i] if k in main] or sorted(kids[i], key=lambda k: -reach[k])[:1]
            for k in kids[i]:
                if k != on[0] and reach[k] >= 3.0: todo.append((k, len(strands), depth + 1))
            i = on[0]
            line.append(i)
        strands.append((np.array(line), parent, depth))
    out = []
    total = float(n)
    for line, parent, depth in strands:
        p = at[line].copy()
        # The grid's own corners rounded off, then broken up finer and finer.
        p[1:-1] += rng.normal(0, 0.2, p[1:-1].shape)
        for _ in range(2): p[1:-1] = 0.25 * p[:-2] + 0.5 * p[1:-1] + 0.25 * p[2:]
        when = line / total
        load = np.sqrt(carries[line] / total)
        rounds = 3 if depth <= 1 else 2
        for _ in range(rounds):
            a, b = p[:-1], p[1:]
            d = b - a
            long = np.linalg.norm(d, axis=1, keepdims=True)
            off = rng.normal(size=d.shape)
            off -= d * (off * d).sum(1, keepdims=True) / np.maximum(long ** 2, 1e-9)
            mid = (a + b) / 2 + off * long * 0.062
            q = np.empty((2 * len(p) - 1, 3)); q[0::2], q[1::2] = p, mid
            w = np.empty(2 * len(p) - 1); w[0::2], w[1::2] = when, (when[:-1] + when[1:]) / 2
            l = np.empty(2 * len(p) - 1); l[0::2], l[1::2] = load, (load[:-1] + load[1:]) / 2
            p, when, load = q, w, l
        out.append((p / STEPS, when, load, depth))
    return out


def turns(p):
    d = np.diff(p, axis=0)
    d /= np.linalg.norm(d, axis=1, keepdims=True)
    return np.degrees(np.arccos(np.clip((d[1:] * d[:-1]).sum(1), -1, 1)))


if __name__ == "__main__":
    args = sys.argv[sys.argv.index("--") + 1:]
    if args[0] == "pack":
        # Per bolt: kind, points; then the points: xyz (1 = the height), when it grew (0..1), how much hangs on it (0..1), depth
        # of branching, and 1 where a strand starts. Little-endian: int32 count; per bolt int32 kind, int32 n, n x 7 half floats.
        import struct
        blob = struct.pack("<i", len(KINDS))
        for i, (kind, _) in enumerate(KINDS):
            z = np.load(os.path.join(args[1], "bolt%02d.npy" % i))
            blob += struct.pack("<ii", kind, len(z)) + z.astype("<f2").tobytes()
        open(os.path.join(os.path.dirname(HERE), "Assets", "bolts.bin"), "wb").write(blob)
        print("LIGHTNING packed", len(blob))
    else:
        first, count, out = int(args[0]), int(args[1]), args[2]
        os.makedirs(out, exist_ok=True)
        for i in range(first, min(first + count, len(KINDS))):
            kind, seed = KINDS[i]
            at, came, rng = grow(kind, seed)
            strands = shape(kind, at, came, rng)
            rows = [np.column_stack([p, when, load, np.full(len(p), d), np.arange(len(p)) == 0]) for p, when, load, d in strands]
            np.save(os.path.join(out, "bolt%02d.npy" % i), np.concatenate(rows))
            print("LIGHTNING", i, "ground" if kind == GROUND else "crawl", "cells", len(at), "reached %.2f" % (np.abs(at).max() / STEPS), "strands", len(strands), "points", sum(map(len, rows)),
                  "main turns %.1f deg" % turns(strands[0][0]).mean())
