# A wiper on wet glass: the reference for the wiped canopy in Canopy Rain. Results and formulas: WIPER_LOOK.md.
#
#   Numbers (plain numpy, one thread, no Blender, writes <out>/<name>_*.npz, .json and quick pictures):
#     python wiper_sim.py run <storm|light|flight> <out dir> [cycles a minute]
#     python wiper_sim.py film <out dir>              the thin film's beads against time
#   Pictures from the saved states (Blender, Cycles on the graphics card):
#     blender --background --factory-startup --python wiper_sim.py -- render <state.npz> <out.png> [day|dusk] [wide|close]
#
# The pane is flat, x across and y up the glass (m), leaning back 45 degrees. The blade is the UH-60's right one, from
# E:/UH60/wipers/sweep.json laid flat: 0.50 m long, held upright by a parallel arm, it travels sideways along an arc.
#  - Drops: as src/RainSim.cs (landing rate and sizes, critical radius, running, beads left behind, merging by volume).
#  - Ridge: the water ahead of the rubber, a one-dimensional stream along the blade (volume and speed in 3.5 mm bins),
#    pulled by gravity, the blade's own acceleration and the airflow, held by the glass. It runs off both ends.
#  - Turning points: the ridge stays behind as a line, beads up (Rayleigh-Plateau), and its drops run like all others.
#  - Film: what the rubber lets through, in fine lines along each point's own path; it beads and dries.
# Every step books the water: landed = on the glass + ridge + lines + film + run off + blown off + dried.
import json, math, os, sys, time
os.environ.setdefault("OPENBLAS_NUM_THREADS", "1")
import numpy as np

W, H = 0.70, 0.76
BLADE = 0.503
# The lower end of the rubber on the pane, every 1/12 of the arm's 60.3 degrees (filled from sweep.json when it is there).
LOWER = None
E = np.array([-0.039, 0.99924]); N = np.array([0.99924, 0.039])       # along the blade, and across it (outboard)
G = 9.81 * math.sin(math.radians(45))
NU, GAMMA, RHO = 1.0e-6, 0.072, 1000.0
SHARE = 4.18879                                                       # volume = SHARE * r^3


def sweep():
    a = np.linspace(0, math.radians(60.3), 121)
    # The fitted arc: an ellipse, as the arm's circle leans against the pane. Checked against the table below.
    path = "E:/UH60/wipers/sweep.json"
    if os.path.exists(path):
        t = json.load(open(path))["table"]
        ang = np.radians([q["angle"] for q in t])
        lo = np.array([[q["lower"][0], 0.711 * q["lower"][1] - 0.703 * q["lower"][2]] for q in t])
    else:
        ang = np.radians(np.linspace(0, 60.3, 5))
        lo = np.array([[0.3255, -1.4646], [0.4350, -1.3990], [0.5560, -1.3646], [0.6780, -1.3650], [0.7960, -1.3946]])
    x = np.interp(a, ang, lo[:, 0]) - 0.23
    y = np.interp(a, ang, lo[:, 1]) + 1.4646 + 0.08
    k = np.polyfit(a, np.column_stack([x, y]), 5)                      # smooth: its acceleration is needed
    return a, k


SWEEP_A, SWEEP_K = sweep()
AMAX = SWEEP_A[-1]


def lower(a):
    return np.column_stack([np.polyval(SWEEP_K[:, 0], a), np.polyval(SWEEP_K[:, 1], a)]) if np.ndim(a) else \
        np.array([np.polyval(SWEEP_K[:, 0], a), np.polyval(SWEEP_K[:, 1], a)])


# ---- The rain, as src/RainPhysics.cs and RainSim.Land ----------------------------------------------------------
def slope(mmh): return 4.1 * max(mmh, 0.05) ** -0.21
def hits(mmh, air): return 8000 / slope(mmh) * math.exp(-0.3 * slope(mmh)) * (3.6 + 0.5 * min(air, 35.0)) * 0.3
def contact(r): return r * 1.35


FIELDS = ("x", "y", "r", "v", "lean", "hold", "pace", "shed", "sx", "sy", "ph", "line", "tx", "ty", "new")


class Glass:
    """One pane: the drops, the ridge, the lines at the turning points, the film."""
    NB, NF, NA = 144, 1008, 600                                        # ridge bins, film bins along the blade, film bins along the arc

    def __init__(self, mmh, air, seed=7, film=0.5e-6):
        self.rng = np.random.default_rng(seed)
        self.mmh, self.air, self.film0 = mmh, air, film
        f = min(max((air - 8) / 72, 0), 1); self.fast = f * f * (3 - 2 * f)
        self.crit = 0.00105 + (0.00025 - 0.00105) * self.fast
        self.run_speed = 0.09 + (0.7 - 0.09) * self.fast
        self.track_life = 2.6 + (0.25 - 2.6) * self.fast
        self.down = 1.0 if air > 20 else -1.0
        self.d = {k: np.zeros(0, bool if k == "new" else float) for k in FIELDS}
        self.V = np.zeros(self.NB); self.u = np.zeros(self.NB); self.ds = BLADE / self.NB
        self.ends = [0.0, 0.0]                                        # water leaving the lower and the upper end, not yet a drop
        self.pending = np.zeros((0, 6))                               # line pieces: x, y, volume, time they bead, half length, width
        self.F = np.zeros((self.NF, self.NA)); self.Ft = np.full(self.NA, -99.0)
        k = np.convolve(self.rng.gamma(0.45, 1.0, self.NF + 2), [0.15, 0.7, 0.15], "valid")
        self.nicks = k / k.mean()                                     # the rubber's own streaks: some bins let much through, most little
        self.arc = lower((np.arange(self.NA) + 0.5) / self.NA * AMAX)
        self.dl = np.hypot(*np.gradient(self.arc, axis=0).T)
        self.cell = BLADE / self.NF * np.abs(np.gradient(self.arc, axis=0) @ N)
        self.tracks = np.zeros((0, 7))                                # x0, y0, x1, y1, width, time, volume
        self.t = 0.0; self.a = 0.0; self.dir = 0
        self.book = dict(landed=0.0, runoff=0.0, blown=0.0, dried=0.0)
        self.tally = dict(spill_low=0.0, spill_high=0.0, laid=0.0, taken=0.0, gathered=0.0, lines=0.0)
        self.turns, self.ridge_log = [], []

    # -- drops
    def add(self, x, y, r, line=None):
        n = len(x)
        if n == 0: return
        g = self.rng
        a, b = g.uniform(0, 6.283, n), g.uniform(0, 0.3, n)
        new = dict(x=x, y=y, r=r, v=np.zeros(n), lean=g.normal(0, 0.15, n), hold=0.7 + 0.9 * g.random(n) ** 2,
                   pace=g.uniform(0.6, 1.4, n), shed=np.zeros(n), sx=np.cos(a) * b, sy=np.sin(a) * b, ph=g.uniform(0, 6.283, n),
                   line=np.zeros(n) if line is None else line, tx=x, ty=y, new=np.ones(n, bool))   # tx, ty: its track is drawn up to here
        for k in FIELDS: self.d[k] = np.concatenate([self.d[k], new[k]])

    def keep(self, m):
        for k in FIELDS: self.d[k] = self.d[k][m]

    def land(self, dt):
        n = self.rng.poisson(hits(self.mmh, self.air) * W * H * dt)
        if n == 0: return
        mean = 0.0005 * 1.3 / slope(self.mmh); broken = 1 - 0.4 * self.fast
        r = np.clip((0.00015 + self.rng.exponential(mean, n)) * broken, 0.00008, 0.0022)
        x, y = self.rng.uniform(0, W, n), self.rng.uniform(0, H, n)
        self.add(x, y, r); self.book["landed"] += SHARE * (r ** 3).sum()
        big = np.repeat(np.where(r > 0.0007)[0], self.rng.integers(0, 6, (r > 0.0007).sum()))
        if len(big):                                                  # a big one spatters
            a = self.rng.uniform(0, 6.283, len(big)); far = contact(r[big]) * (1.6 + 3.5 * self.rng.random(len(big)) * self.rng.random(len(big)))
            s = 0.00009 + 0.00013 * self.rng.random(len(big)) ** 2
            X, Y = x[big] + np.cos(a) * far, y[big] + np.sin(a) * far
            ok = (X > 0) & (X < W) & (Y > 0) & (Y < H)
            self.add(X[ok], Y[ok], s[ok]); self.book["landed"] += SHARE * (s[ok] ** 3).sum()

    def merge(self):
        d = self.d
        for _ in range(2):
            n = len(d["x"])
            if n < 2: return
            c = 0.008; nx = int(W / c) + 4
            cx, cy = (d["x"] / c).astype(int) + 1, (d["y"] / c).astype(int) + 1
            key = cy * nx + cx; order = np.argsort(key, kind="stable"); ks = key[order]
            who = np.where(d["new"])[0]                               # only drops that landed, moved or merged look round themselves
            if len(who) == 0: return
            first = np.searchsorted(ks, np.arange(int(H / c + 4) * nx + nx + 2))
            I, J = [], []
            for row in (-nx, 0, nx):                                  # three neighbouring cells of a row lie together
                lo, cnt = first[key[who] + row - 1], first[key[who] + row + 2] - first[key[who] + row - 1]
                i = np.repeat(who, cnt)
                I.append(i); J.append(np.arange(len(i)) - np.repeat(np.cumsum(cnt) - cnt, cnt) + np.repeat(lo, cnt))
            i, j = np.concatenate(I), order[np.concatenate(J)]
            d["new"] = np.zeros(n, bool); i, j = i[i != j], j[i != j]
            reach = (contact(d["r"][i]) + contact(d["r"][j])) * 0.85
            hit = (d["x"][i] - d["x"][j]) ** 2 + (d["y"][i] - d["y"][j]) ** 2 < reach * reach
            i, j = i[hit], j[hit]
            if len(i) == 0: return
            d["new"][i] = d["new"][j] = True
            rank = np.empty(n, int); rank[np.argsort(-d["r"], kind="stable")] = np.arange(n)      # 0 is the biggest
            to = rank.copy(); np.minimum.at(to, i, rank[j]); np.minimum.at(to, j, rank[i])
            back = np.argsort(rank); root = back[to]
            for _ in range(6): root = root[root]
            v = d["r"] ** 3; vol = np.bincount(root, v, n); alive = root == np.arange(n)
            s = np.where(vol > 0, vol, 1)
            x, y = np.bincount(root, v * d["x"], n) / s, np.bincount(root, v * d["y"], n) / s
            small = np.where(~alive)[0]; b = root[small]              # drawn out towards the drop it took in
            two = 2 * np.arctan2(d["y"][small] - d["y"][b], d["x"][small] - d["x"][b]); w = 0.95 * (v[small] / v[b]) ** 0.6
            sx, sy = d["sx"].copy(), d["sy"].copy()
            np.add.at(sx, b, np.cos(two) * w); np.add.at(sy, b, np.sin(two) * w)
            m = np.maximum(np.hypot(sx, sy) / 0.8, 1); d["sx"], d["sy"] = sx / m, sy / m
            d["v"] = np.maximum(d["v"], np.bincount(root, v * d["v"], n) / s)
            d["line"] = np.bincount(root, v * d["line"], n) / s
            d["x"], d["y"], d["r"] = np.where(alive, x, d["x"]), np.where(alive, y, d["y"]), np.where(alive, vol ** (1 / 3), 0)
            self.keep(alive)

    def run(self, dt):
        d, g = self.d, self.rng
        excess = d["r"] / (self.crit * d["hold"]) - 1
        m = np.where(np.where(d["v"] > 0, excess > -0.3, excess > 0))[0]
        still = np.ones(len(d["x"]), bool); still[m] = False; d["v"][still] = 0
        if len(m):
            want = self.run_speed * np.clip(excess[m], 0.15, 4) ** 0.8 * d["pace"][m]
            d["v"][m] = np.where(d["v"][m] <= 0, want * 0.3, d["v"][m] + (want - d["v"][m]) * (1 - math.exp(-6 * dt)))
            step = d["v"][m] * dt
            turn = g.random(len(m)) < step / 0.014
            d["lean"][m[turn]] = np.clip(g.normal(0, 0.3, turn.sum()), -0.8, 0.8)
            d["x"][m] += d["lean"][m] * (1 - 0.6 * self.fast) * step; d["y"][m] += self.down * step
            width = np.clip(contact(d["r"][m]) * 0.42, 0.00025, 0.0011)
            gone = np.hypot(d["x"][m] - d["tx"][m], d["y"][m] - d["ty"][m]); q = gone > 0.001; k, gone, width = m[q], gone[q], width[q]
            if len(k):                                                # its wet track, a piece every millimetre, and the water that takes
                lost = np.minimum(width * 1.2e-5 * np.minimum(gone, 0.02) * SHARE, SHARE * d["r"][k] ** 3 * 0.5)
                d["r"][k] = np.cbrt(d["r"][k] ** 3 - lost / SHARE)
                self.tracks = np.vstack([self.tracks, np.column_stack([d["tx"][k], d["ty"][k], d["x"][k], d["y"][k], width, np.full(len(k), self.t), lost])])
                d["tx"][k], d["ty"][k] = d["x"][k], d["y"][k]
            d["new"][m] = True
            d["shed"][m] += step
            for q in ("sx", "sy"): d[q][m] *= 1 - 6 * dt
            s = m[d["shed"][m] > np.maximum(d["r"][m] * (4 + 14 * g.random(len(m))), 0.003)]
            if len(s):
                d["shed"][s] = 0; bead = d["r"][s] * (0.14 + 0.36 * g.random(len(s)) * g.random(len(s)))
                ok = bead > 0.0001; s, bead = s[ok], bead[ok]
                d["r"][s] = np.cbrt(d["r"][s] ** 3 - bead ** 3)
                self.add(d["x"][s], d["y"][s] - self.down * (contact(d["r"][s]) * 1.6 + bead), bead)
        d = self.d
        off = (d["y"] < 0) | (d["y"] > H) | (d["x"] < 0) | (d["x"] > W)
        self.book["runoff"] += SHARE * (d["r"][off] ** 3).sum(); self.keep(~off)

    def dry(self, dt):
        d = self.d; before = (d["r"] ** 3).sum()
        d["r"] = np.maximum(d["r"] - (2e-7 + 3e-6 * self.fast + np.where(d["r"] < 0.0002, 4e-6, 0)) * dt, 0)
        d["r"][d["r"] < 0.000064] = 0
        self.book["dried"] += SHARE * (before - (d["r"] ** 3).sum())
        if self.fast > 0:                                              # the airflow tears off the fat ones and strips some small ones
            torn = (d["r"] > 0.0012) | ((d["r"] < self.crit) & (self.rng.random(len(d["r"])) < 0.6 * self.fast * dt))
            self.book["blown"] += SHARE * (d["r"][torn] ** 3).sum(); d["r"][torn] = 0
        crowd = min(max((len(d["r"]) / W / H - 36400) / 16800, 0), 1)  # no room left: the finest join the wet film (as in the game)
        if crowd > 0:
            q = (d["r"] < 0.00015 + 0.00025 * crowd) & (self.rng.random(len(d["r"])) < crowd * dt * 4)
            self.book["dried"] += SHARE * (d["r"][q] ** 3).sum(); d["r"][q] = 0
        self.keep(d["r"] > 0)
        old = self.tracks[:, 5] < self.t - 1.5 * self.track_life
        self.book["dried"] += self.tracks[old, 6].sum(); self.tracks = self.tracks[~old]
        loss = np.minimum(self.F, 0.25e-6 * (1 + 2 * self.fast) * dt * self.cell)     # sourced: 0.3 um is gone in about 1 s
        self.F -= loss; self.book["dried"] += loss.sum()

    # -- the blade
    def shape(self, V=None):
        A = (self.V if V is None else V) / self.ds
        h = np.minimum(1.15 * np.sqrt(A), 0.003)
        return A, h, np.where(A > 0, 2 * A / np.maximum(h, 1e-9), 0)  # cross-section, height, width (a wedge against the rubber)

    def blade(self, dt, new, acc):
        """Moves the blade to arm angle `new`; acc: its acceleration along its own length."""
        d = self.d; way = 1 if new > self.a else -1
        if self.dir and way != self.dir: self.turn()
        self.dir = way
        p0, p1 = lower(self.a), lower(new)
        # What it meets on the way.
        P = np.column_stack([d["x"], d["y"]])
        s = (P - p1) @ E; n0, n1 = (P - p0) @ N * way, (P - p1) @ N * way
        b = np.clip((s / self.ds).astype(int), 0, self.NB - 1)
        _, _, wide = self.shape()
        take = (s > 0) & (s < BLADE) & (n0 > -0.0005) & (n1 < contact(d["r"]) * 0.7 + wide[b] * 0.7)
        v = SHARE * d["r"][take] ** 3
        np.add.at(self.V, b[take], v); self.tally["gathered"] += v.sum(); self.keep(~take)
        if len(self.tracks):
            q = self.tracks[:, 2:4]; s = (q - p1) @ E
            hit = (s > 0) & (s < BLADE) & ((q - p0) @ N * way > 0) & ((q - p1) @ N * way < 0)
            np.add.at(self.V, (s[hit] / self.ds).astype(int), self.tracks[hit, 6]); self.tracks = self.tracks[~hit]
        # The film: the old is picked up, new is laid, as far as there is water for it.
        i0, i1 = sorted((self.a / AMAX * self.NA, new / AMAX * self.NA))
        bins = np.arange(int(math.ceil(i0 - 0.5)), int(math.ceil(i1 - 0.5))); bins = bins[(bins >= 0) & (bins < self.NA)]
        if len(bins):
            old = self.F[:, bins].sum(1); self.V += old.reshape(self.NB, -1).sum(1); self.tally["taken"] += old.sum()
            speed = abs((p1 - p0) @ N) / dt
            lay = self.film0 * math.sqrt(max(speed, 0.05)) * self.nicks[:, None] * self.cell[bins][None]
            need = lay.sum(1).reshape(self.NB, -1).sum(1); ok = np.minimum(1, 0.8 * self.V / np.maximum(need, 1e-30))
            lay = lay * np.repeat(ok, self.NF // self.NB)[:, None]
            self.F[:, bins] = lay; self.V -= lay.sum(1).reshape(self.NB, -1).sum(1); self.Ft[bins] = self.t; self.tally["laid"] += lay.sum()
        # The ridge streams along the blade.
        sub = 4; h_ = dt / sub
        for _ in range(sub):
            A, h, _w = self.shape(); hh = np.maximum(h, 5e-5)
            pull = -G - acc + (15.0 * (self.air / 60) ** 2 / (RHO * hh) if self.air > 20 else 0)
            self.u = (self.u + pull * h_) / (1 + h_ * (3 * NU / hh ** 2 + 0.01 * np.abs(self.u) / hh))
            self.u = np.clip(self.u, -4, 4) * (A > 1e-9)
            f = np.abs(self.u) * h_ / self.ds; f = np.minimum(f, 0.9); go = self.V * f; mom = go * self.u
            up = self.u > 0; V, M = self.V - go, (self.V - go) * self.u
            V[1:] += (go * up)[:-1]; M[1:] += (mom * up)[:-1]; V[:-1] += (go * ~up)[1:]; M[:-1] += (mom * ~up)[1:]
            hi, lo_ = go[-1] * up[-1], go[0] * (not up[0])
            self.ends[1] += hi; self.ends[0] += lo_; self.tally["spill_high"] += hi; self.tally["spill_low"] += lo_
            self.V = V; self.u = np.where(V > 0, M / np.maximum(V, 1e-30), 0)
        for e, at in ((0, p1), (1, p1 + E * BLADE)):
            xs = []
            while self.ends[e] > 1e-12 and len(xs) < 40:
                r = min(self.rng.uniform(0.0004, 0.0014) + 0.0008 * min(self.ends[e] / 2e-8, 1), 0.0022); v = SHARE * r ** 3
                if v > self.ends[e]: break
                self.ends[e] -= v; xs.append(r)
            if xs:
                r = np.array(xs); k = len(r); way_out = -1 if e == 0 else 1
                p = at + np.outer(way_out * (0.001 + self.rng.exponential(0.004, k)), E) + np.outer(way * self.rng.uniform(0, 0.006, k), N)
                self.add(np.clip(p[:, 0], 0, W), np.clip(p[:, 1], 0, H), r)
        self.a = new

    def turn(self):
        """The blade turns round: the ridge ahead of it stays on the glass."""
        A, h, w = self.shape(); p = lower(self.a); g = self.rng
        a_turn = 0.486 * AMAX / 2 * self.omega ** 2                   # how hard it brakes; a heavy ridge slides on a little
        held = GAMMA * 0.5 / (RHO * a_turn)
        s, out = 0.0, []
        while s < BLADE:
            j = min(int(s / self.ds), self.NB - 1); q = A[j]
            free = 2.48 * math.sqrt(max(q, 1e-10))                    # width once the rubber is gone (contact angle 50 degrees)
            l = min(max(3.0 * free * g.uniform(0.65, 1.35), 0.002), 0.02, BLADE - s + 1e-9)
            i0, i1 = s / self.ds, (s + l) / self.ds                   # the water in this stretch, exactly
            e0, e1 = np.arange(self.NB), np.arange(1, self.NB + 1)
            v = (self.V * np.clip(np.minimum(e1, i1) - np.maximum(e0, i0), 0, 1)).sum()
            if v > 0:
                off = w[j] * 0.5 + min(max(q / held - 1, 0) * 0.003, 0.012)
                c = p + E * (s + l / 2) + N * self.dir * (off + abs(g.normal(0, 0.0004)))
                out.append([c[0], c[1], v, self.t + 6 * math.sqrt(RHO * free ** 3 / GAMMA), l / 2, free])
            s += l
        self.turns.append(dict(t=self.t, side="out" if self.dir > 0 else "in", ml=self.V.sum() * 1e6, area_mm2=self.V.sum() / BLADE * 1e6,
                               width_mm=float(np.mean([o[5] for o in out]) * 1e3) if out else 0,
                               beads_after=float(np.mean([o[3] for o in out]) - self.t) if out else 0))
        self.tally["lines"] += self.V.sum()
        if out: self.pending = np.vstack([self.pending, out])
        self.V[:] = 0; self.u[:] = 0

    def bead_lines(self):
        due = self.pending[:, 3] <= self.t
        for x, y, v, _, half, _w in self.pending[due]:
            k = max(1, int(math.ceil(v / (SHARE * 0.0022 ** 3)))); r = (v / k / SHARE) ** (1 / 3)
            o = (np.arange(k) + 0.5) / k * 2 - 1
            self.add(np.clip(x + E[0] * half * o + self.rng.normal(0, 0.0003, k), 0, W), y + E[1] * half * o, np.full(k, r), np.ones(k))
        self.pending = self.pending[~due]

    def step(self, dt, new=None, acc=0.0):
        self.t += dt
        self.land(dt); self.run(dt)
        if new is not None: self.blade(dt, new, acc)
        if len(self.pending): self.bead_lines()
        self.merge(); self.dry(dt)

    def water(self):
        return dict(glass=SHARE * (self.d["r"] ** 3).sum(), ridge=self.V.sum() + sum(self.ends), lines=self.pending[:, 2].sum(),
                    film=self.F.sum(), tracks=self.tracks[:, 6].sum(), runoff=self.book["runoff"], blown=self.book["blown"], dried=self.book["dried"])

    def save(self, path, blade_on=True):
        d = self.d
        np.savez_compressed(path, **{k: d[k] for k in FIELDS}, V=self.V, pending=self.pending, tracks=self.tracks, a=self.a, dir=self.dir,
                            F=self.F / self.cell, Ft=self.t - self.Ft, t=self.t, life=self.track_life, down=self.down, blade_on=blade_on)

    def by_age(self):
        """Drops on the wiped part by the time since the blade passed: (age, n, sum r, sum r^3, sum area) with the glass's area by age."""
        d = self.d; P = np.column_stack([d["x"], d["y"]])
        i = np.clip(np.searchsorted(self.arc[:, 0], d["x"] + (d["y"] - 0.35) * 0.039) , 0, self.NA - 1)     # which place along the arc
        s = (P - self.arc[i]) @ E
        ok = (s > 0.02) & (s < BLADE - 0.02) & (i > 12) & (i < self.NA - 12)
        return self.t - self.Ft[i[ok]], d["r"][ok], (self.t - self.Ft[12:-12]), self.dl[12:-12] * 0 + (BLADE - 0.04) * np.abs(np.gradient(self.arc, axis=0) @ N)[12:-12]


# ---- One scenario ----------------------------------------------------------------------------------------------
SCENES = {"storm": (50.0, 0.0, 18.0), "light": (3.0, 0.0, 60.0), "flight": (50.0, 60.0, 2.5)}      # mm an hour, airspeed, seconds unwiped first
EDGES = np.array([0, .05, .1, .2, .3, .5, .75, 1, 1.5, 2, 3, 4, 6, 8])


def go(name, out, cpm):
    mmh, air, soak = SCENES[name]; g = Glass(mmh, air); t0 = time.time()
    f = cpm / 60; g.omega = 2 * math.pi * f; tag = f"{name}_{cpm:g}"
    fine = 1 / 240 if air < 20 else 1 / 400
    for _ in range(int(soak * 40)): g.step(1 / 40) if air < 20 else [g.step(1 / 240) for _ in range(6)]
    soaked = dict(drops=len(g.d["x"]), per_m2=len(g.d["x"]) / W / H, mean_r_mm=float(g.d["r"].mean() * 1e3), water_um=g.water()["glass"] / W / H * 1e6)
    g.save(f"{out}/{tag}_before.npz", False)
    cycles = 5 if air < 20 else 3; start = g.t; T = 1 / f; acc_n = np.zeros((len(EDGES) - 1, 5)); marks = {}
    last_mid = (cycles - 0.25) * T                                     # the last pass over the middle, inbound
    want = {"mid": (cycles - 0.75) * T, "after_0.3": last_mid + 0.3, "after_1": last_mid + 1.0}
    end = cycles * T + (6.5 if air < 20 else 2.0); steps = 100000; strokes = []; mark = dict(g.tally); stroke = 0; band = []
    for k in range(steps):
        dt = fine if g.t - start < cycles * T - 1e-9 or air > 20 else 1 / 80
        t = g.t - start + dt
        if t > end: break
        if t < cycles * T:
            c = lambda q: AMAX / 2 * (1 - math.cos(g.omega * q))
            y = [lower(c(t + o))@ E for o in (-0.004, 0, 0.004)]
            g.step(fine, c(t), (y[0] - 2 * y[1] + y[2]) / 0.004 ** 2)
            if k % 4 == 0 and g.V.sum() > 0:
                A, h, w = g.shape(); g.ridge_log.append((int(t / T * 2), t / T * 2 % 1, g.V.sum() * 1e6, float(np.median(h) * 1e3), float(np.median(w) * 1e3), float(h.max() * 1e3)))
            if int(t / T * 2) != stroke:
                stroke = int(t / T * 2); strokes.append({q: (g.tally[q] - mark[q]) * 1e6 for q in mark}); mark = dict(g.tally)
        else:
            if g.V.sum() > 0: g.turn()
            g.step(dt)
            if k % 8 == 0:                                            # the inboard line, left alone
                n = (np.column_stack([g.d["x"], g.d["y"]]) - lower(0.0)) @ N; s = (np.column_stack([g.d["x"], g.d["y"]]) - lower(0.0)) @ E
                b = (n > -0.016) & (n < 0.002) & (s > 0) & (s < BLADE)
                band.append((t - cycles * T, SHARE * (g.d["r"][b] ** 3 * g.d["line"][b]).sum() * 1e6))
        for q, at in want.items():
            if q not in marks and t >= at: marks[q] = 1; g.save(f"{out}/{tag}_{q}.npz", t < cycles * T)
        if k % 12 == 0 and t > 2 * T or t > cycles * T and k % 3 == 0:
            age, r, ga, gd = g.by_age()
            acc_n[:, 0] += np.histogram(ga, EDGES, weights=gd)[0]
            for c_, w_ in ((1, None), (2, r), (3, r ** 3), (4, math.pi * contact(r) ** 2)): acc_n[:, c_] += np.histogram(age, EDGES, weights=w_)[0]
    w = g.water(); total = sum(w.values()); landed = g.book["landed"]
    table = [dict(age=f"{a}-{b}", per_m2=q[1] / q[0], mean_r_mm=1e3 * q[2] / max(q[1], 1), water_um=1e6 * SHARE * q[3] / q[0], covered=q[4] / q[0])
             for a, b, q in zip(EDGES[:-1], EDGES[1:], acc_n) if q[0] > 0]
    res = dict(scene=name, mm_per_hour=mmh, airspeed=air, cycles_a_minute=cpm, hits_per_m2_s=hits(mmh, air), landed_um_per_s=landed / W / H / g.t * 1e6,
               before=soaked, water_ml={k: v * 1e6 for k, v in w.items()}, landed_ml=landed * 1e6, sum_ml=total * 1e6, error=(total - landed) / landed,
               strokes=strokes, turns=g.turns, by_age=table, line_left=[band[i] for i in range(0, len(band), 5)],
               ridge=[r for r in g.ridge_log if abs(r[1] - 0.5) < 0.02 or abs(r[1] - 0.9) < 0.02], seconds=time.time() - t0)
    json.dump(res, open(f"{out}/{tag}.json", "w"), indent=1)
    print(f"[{tag}] {res['seconds']:.0f} s; volume: landed {landed*1e6:.4f} ml, found {total*1e6:.4f} ml, error {res['error']:.1e}")
    print("  where (ml):", {k: round(v * 1e6, 3) for k, v in w.items()}, " landing um/s:", round(res["landed_um_per_s"], 2))
    print("  before:", soaked)
    for i, s in enumerate(strokes): print("  stroke", i, {k: round(v, 3) for k, v in s.items()})
    for q in g.turns[:4] + g.turns[-2:]: print("  turn", {k: round(v, 3) if not isinstance(v, str) else v for k, v in q.items()})
    for r in res["ridge"]: print("  ridge stroke %d at %.2f: %.3f ml, median h %.2f w %.2f, max h %.2f mm" % r)
    for q in table: print("  age", q["age"], {k: round(v, 3) for k, v in q.items() if k != "age"})
    print("  inboard line, ml left:", [(round(a, 1), round(b, 3)) for a, b in res["line_left"]])
    return res


# ---- The film's beads ------------------------------------------------------------------------------------------
def beads(thick, age, rng, x_len, spacing=0.001, dry=0.25e-6):
    """Beads of one line of film x_len long: position along it, sideways wobble, contact radius, height. thick: mean film (m)."""
    theta = np.clip(rng.lognormal(math.log(0.17), 0.35), 0.07, 0.45)  # receding contact angle, about 10 degrees, differs with the dirt
    A = thick * spacing; a = math.sqrt(1.5 * A / theta); wide = 2 * a
    broke = 60 * (0.001 / GAMMA) * wide / theta ** 3                   # lubrication: mu w / (gamma theta^3), times about 60
    lam = 4.2 * wide
    n = max(int(x_len / lam), 1); gap = rng.lognormal(0, 0.45, n); x = np.cumsum(gap) / gap.sum() * x_len
    v = A * x_len * gap / gap.sum()
    c = (4 * v / (math.pi * theta)) ** (1 / 3)
    left = np.maximum(v - dry * age * spacing * x_len * c / c.sum(), 0)        # pinned: it flattens, the footprint stays
    keep = left > 0.03 * v
    return x[keep], c[keep], 2 * left[keep] / (math.pi * c[keep] ** 2), theta, broke, lam


def film(out):
    rows = []
    for name, thick in (("good blade", 0.3e-6), ("used blade", 0.65e-6), ("used blade at 2.5 m/s", 1.0e-6)):
        for age in (0.01, 0.03, 0.05, 0.1, 0.2, 0.3, 0.5, 1, 2, 3):
            rng = np.random.default_rng(3); w = rng.gamma(0.9, 1.0, 400); w /= w.mean()
            C, HH, br, cov = [], [], 0, 0
            for q in w:
                x, c, h, th, b, lam = beads(thick * q, age, rng, 0.04)
                if q < 0.02: continue
                br += b < age; C.append(c); HH.append(h)
            c, h = np.concatenate(C), np.concatenate(HH); area = 400 * 0.001 * 0.04
            rows.append(dict(blade=name, film_um=thick * 1e6, age=age, beaded=br / 400, per_mm2=len(c) / area / 1e6, dia_mm=2e3 * c.mean() if len(c) else 0,
                             height_um=1e6 * h.mean() if len(c) else 0, covered=(math.pi * c * c).sum() / area, water_um=(math.pi / 2 * c * c * h).sum() / area * 1e6))
            print({k: round(v, 3) if not isinstance(v, str) else v for k, v in rows[-1].items()})
    json.dump(rows, open(f"{out}/film.json", "w"), indent=1)


def track_marks(z, rng, x0, x1, y0, y1):
    """The wet tracks as flat patches: x, y, contact radius, height, out of round (size and twice the angle). Fresh, they
    overlap into one low streak; it thins, breaks, and leaves few and uneven beads."""
    t = z["tracks"]; t = t[(t[:, 2] > x0 - .01) & (t[:, 2] < x1 + .01) & (t[:, 3] > y0 - .01) & (t[:, 3] < y1 + .01)]
    age = (float(z["t"]) - t[:, 5]) / float(z["life"]); wide = t[:, 4]; g = rng.random(len(t))
    # Whole stretches break at about the same time: neighbours share their luck.
    luck = 0.5 + 0.5 * np.sin(t[:, 2] * 310 + 5 * np.sin(t[:, 3] * 95)); fresh = age < 0.12 + 0.3 * luck
    bead = ~fresh & (g < 0.22 * np.exp(-age)); a = np.where(fresh, wide * 0.85 * (1 - 0.4 * age), wide * rng.lognormal(-0.75, 0.4, len(t)))
    h = np.where(fresh, a * 0.10 * (1 - age).clip(0.2), a * 0.3); an = np.arctan2(t[:, 3] - t[:, 1], t[:, 2] - t[:, 0])
    m = np.where(fresh, 1.9, 0.35 * rng.random(len(t))); keep = fresh | bead; j = np.where(fresh, 0, 0.0003) * rng.normal(0, 1, (2, len(t)))
    return np.column_stack([t[:, 2] + j[0], t[:, 3] + j[1], a, h, m * np.cos(2 * an), m * np.sin(2 * an), np.hypot(t[:, 2] - t[:, 0], t[:, 3] - t[:, 1]) / 2])[keep]


def film_beads(z, rng, x0, x1, y0, y1, spacing=0.001):
    """All the film's beads in a window, from a saved state: x, y, contact radius, height."""
    F, age = z["F"], z["Ft"]; NF, NA = F.shape; arc = lower((np.arange(NA) + 0.5) / NA * AMAX); seg = 12
    rows = F.reshape(NF // 2, 2, NA).mean(1); out = []; place = np.random.default_rng(11).uniform(-0.0006, 0.0006, NF // 2)
    for i in range(0, NA - seg + 1, seg):
        if arc[i:i + seg, 0].max() < x0 - 0.02 or arc[i:i + seg, 0].min() > x1 + 0.02: continue
        a, b = arc[i], arc[min(i + seg, NA - 1)]; L = np.hypot(*(b - a))
        for j in np.where(rows[:, i:i + seg].mean(1) > 1.5e-8)[0]:
            p = a + E * (j + 0.5) * BLADE / (NF // 2)
            if not (y0 - 0.02 < p[1] < y1 + 0.02): continue
            x, c, h, *_ = beads(rows[j, i:i + seg].mean(), 0, rng, L, spacing)
            q = x[:, None] / L * (b - a) + p + E * place[j] + np.column_stack([np.zeros(len(x)), rng.normal(0, 0.00012, len(x))])
            out.append(np.column_stack([q, c, h]))
    o = np.vstack(out) if out else np.zeros((0, 4))
    return o[(o[:, 0] > x0) & (o[:, 0] < x1) & (o[:, 1] > y0) & (o[:, 1] < y1)]


# ---- Quick pictures without Blender -----------------------------------------------------------------------------
def write_png(path, img):
    import struct, zlib
    a = (np.clip(img, 0, 1) * 255 + 0.5).astype(np.uint8); h, w, _ = a.shape
    raw = np.hstack([np.zeros((h, 1), np.uint8), a.reshape(h, -1)]).tobytes()
    ch = lambda t, d: struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d))
    open(path, "wb").write(b"\x89PNG\r\n\x1a\n" + ch(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0)) + ch(b"IDAT", zlib.compress(raw, 6)) + ch(b"IEND", b""))


def world(u, v, dusk):
    """The view beyond the glass by direction (tangents, v up): sky, far trees, wet ground, lamps. Linear light."""
    sky = np.clip(v * 1.4, 0, 1)[..., None]
    if dusk: top, low, land = np.array([.035, .05, .085]), np.array([.17, .14, .13]), np.array([.012, .014, .015])
    else: top, low, land = np.array([.42, .47, .53]), np.array([.62, .65, .67]), np.array([.10, .115, .095])
    edge = -0.06 + 0.02 * np.sin(u * 9) + 0.012 * np.sin(u * 23 + 1) + 0.004 * np.sin(u * 41 + 2)
    k = 1 / (1 + np.exp(np.clip(-(v - edge) * 90, -50, 50)))[..., None]
    c = (low + (top - low) * sky) * k + land * (1 + 0.6 * np.exp(np.minimum(v + 0.06, 0) * 4))[..., None] * (1 - k)
    for lu, lv, col in ((-.42, -.10, (1, .75, .4)), (-.13, -.09, (1, .85, .6)), (.11, -.11, (1, .5, .2)), (.33, -.085, (.8, .9, 1)), (.47, -.12, (1, .3, .15))):
        c = c + np.exp(-((u - lu) ** 2 + (v - lv) ** 2) / 0.00025)[..., None] * np.array(col) * (40.0 if dusk else 0.9)
    return c


def preview(state, path, dusk=False, close=False):
    z = np.load(state); rng = np.random.default_rng(5)
    x0, x1, y0, y1, px = (0.0, W, 0.0, H, 0.0004) if not close else (0.27, 0.43, 0.32, 0.44, 0.0001)
    nx, ny = int(round((x1 - x0) / px)), int(round((y1 - y0) / px)); hm = np.zeros((ny, nx), np.float32)

    def cap(x, y, a, h, sx=0., sy=0., ph=0., tail=1., flat=False):
        R = a * max(tail, 1) * 1.5 + px; i0, i1 = int((x - R - x0) / px), int((x + R - x0) / px) + 2; j0, j1 = int((y - R - y0) / px), int((y + R - y0) / px) + 2
        i0, j0, i1, j1 = max(i0, 0), max(j0, 0), min(i1, nx), min(j1, ny)
        if i0 >= i1 or j0 >= j1: return
        X, Y = np.meshgrid((np.arange(i0, i1) + .5) * px + x0 - x, (np.arange(j0, j1) + .5) * px + y0 - y)
        if tail > 1: Y = np.where(Y * z["down"] < 0, Y / tail, Y)
        m = math.hypot(sx, sy); an = math.atan2(sy, sx) / 2; ca, sa = math.cos(an), math.sin(an); k = 1 + 0.45 * m
        U, Q = (X * ca + Y * sa) / k, (Y * ca - X * sa) * k
        if a > 4 * px: t = np.arctan2(Q, U); a = a * (1 + 0.05 * np.sin(2 * t + ph) + 0.04 * np.sin(3 * t + 2.3 * ph) + 0.02 * np.sin(5 * t + 4.1 * ph))
        q = 1 - (U * U + Q * Q) / (a * a); v = h * np.maximum(q, 0) ** (1.0 if flat else 0.75)
        np.maximum(hm[j0:j1, i0:i1], v, out=hm[j0:j1, i0:i1])

    for x, y, a, h, sx, sy, _ in track_marks(z, rng, x0, x1, y0, y1): cap(x, y, a, h, sx, sy, flat=True)
    for x, y, c, h in film_beads(z, rng, x0, x1, y0, y1): cap(x, y, c, h, flat=True) if c > px * 0.6 else None
    for i in range(len(z["x"])):
        r = z["r"][i]; run = z["v"][i] > 0
        cap(z["x"][i], z["y"][i], contact(r), r * (0.6 if run else 0.72), z["sx"][i], z["sy"][i], z["ph"][i], 1.8 if run else 1)
    for x, y, v, _, half, w in z["pending"]:
        for o in np.linspace(-half, half, max(int(half * 2 / (w * 0.15)), 2)): cap(x + E[0] * o, y + E[1] * o, w / 2 * (1 + 0.1 * math.sin(o * 900)), w * 0.22, flat=True)
    if z["blade_on"]:
        p = lower(float(z["a"])); A = z["V"] / (BLADE / len(z["V"])); way = int(z["dir"])
        hh = np.minimum(1.15 * np.sqrt(np.convolve(np.pad(A, 2, "edge"), np.ones(5) / 5, "valid")), .003); ww = 2 * A / np.maximum(hh, 1e-9)
        X, Y = np.meshgrid((np.arange(nx) + .5) * px + x0 - p[0], (np.arange(ny) + .5) * px + y0 - p[1])
        s = X * E[0] + Y * E[1]; n = (X * N[0] + Y * N[1]) * way; j = np.clip(s / BLADE * len(A), 0, len(A) - 1)
        on = (s > 0) & (s < BLADE); wob = 1 + 0.12 * np.sin(s * 700) + 0.1 * np.sin(s * 1730)
        w_ = np.interp(j, np.arange(len(A)), ww) * wob; h_ = np.interp(j, np.arange(len(A)), hh)
        hm = np.maximum(hm, np.where(on & (n > 0) & (n < w_), h_ * (1 - np.clip(n / np.maximum(w_, 1e-9), 0, 1)) ** 0.7, 0)).astype(np.float32)
    gy, gx = np.gradient(hm, px); wet = hm > 1e-7
    X, Y = np.meshgrid((np.arange(nx) + .5) * px + x0, (np.arange(ny) + .5) * px + y0)
    u, v = (X - 0.33) / 0.75, (Y - 0.36) / 0.75
    sl = np.sqrt(gx * gx + gy * gy); k = np.minimum(1, 2.2 / np.maximum(sl, 1e-6)); bend = 0.33
    c = world(u + gx * k * bend, v + gy * k * bend, dusk)              # a bulge of water bends the light towards its thick side
    c *= np.where(wet, np.clip(1.05 - 0.28 * np.maximum(sl * k - 0.7, 0) ** 1.5, 0.15, 1), 1)[..., None]
    lit = np.maximum(-(gx * 0.35 - gy * 0.8) - 1.05, 0)
    c += (np.where(wet, np.exp(-((gx + 0.45) ** 2 + (gy - 0.75) ** 2) / 0.012), 0) * (0.05 if dusk else 0.22))[..., None]
    if z["blade_on"]:
        body = on & (n < 0) & (n > -0.009); c = np.where(body[..., None], np.array([.012, .012, .013]) * (0.6 if dusk else 1.6) * (1 + 1.4 * (n < -0.006))[..., None], c)
    if not close: c = (c[::2, ::2] + c[1::2, ::2] + c[::2, 1::2] + c[1::2, 1::2]) / 4
    c = np.clip(c * (2.6 if dusk else 1.15), 0, None); c = c / (1 + 0.25 * c)
    write_png(path, np.clip(c, 0, 1)[::-1] ** (1 / 2.2))
    print("wrote", path)


# ---- Blender ----------------------------------------------------------------------------------------------------
def upright(path):
    import bpy
    im = bpy.data.images.load(os.path.abspath(path)); w, h = im.size; a = np.empty(w * h * 4, np.float32); im.pixels.foreach_get(a)
    im.pixels.foreach_set(a.reshape(h, w, 4)[:, ::-1].ravel()); im.filepath_raw = os.path.abspath(path); im.file_format = "PNG"; im.save()


def render(state, path, light="day", view="wide"):
    import bpy
    z = np.load(state); rng = np.random.default_rng(5); dusk = light == "dusk"; close = view == "close"
    bpy.ops.wm.read_factory_settings(use_empty=True)
    sc = bpy.context.scene
    x0, x1, y0, y1 = (0, W, 0, H) if not close else (0.27, 0.43, 0.32, 0.41)

    def mesh(name, verts, faces4, faces3, mat):
        me = bpy.data.meshes.new(name); me.vertices.add(len(verts)); me.vertices.foreach_set("co", np.asarray(verts, np.float32).ravel())
        loops = np.concatenate([np.asarray(faces4, np.int32).ravel(), np.asarray(faces3, np.int32).ravel()])
        size = np.concatenate([np.full(len(faces4), 4, np.int32), np.full(len(faces3), 3, np.int32)])
        me.loops.add(len(loops)); me.loops.foreach_set("vertex_index", loops); me.polygons.add(len(size))
        me.polygons.foreach_set("loop_start", np.concatenate([[0], np.cumsum(size)[:-1]]).astype(np.int32))
        me.polygons.foreach_set("use_smooth", np.ones(len(size), bool)); me.update(calc_edges=True)
        ob = bpy.data.objects.new(name, me); me.materials.append(mat); sc.collection.objects.link(ob); return ob

    def material(name, build):
        m = bpy.data.materials.new(name); m.use_nodes = True; nt = m.node_tree; nt.nodes.clear()
        o = nt.nodes.new("ShaderNodeOutputMaterial"); nt.links.new(build(nt), o.inputs[0]); return m

    def glass(nt):
        g = nt.nodes.new("ShaderNodeBsdfGlass"); g.inputs["IOR"].default_value = 1.333; g.inputs["Roughness"].default_value = 0; return g.outputs[0]

    water = material("water", glass)

    # Caps of water: open towards the glass, as the pane itself is not modelled; closed with a flat base so that the light leaves again.
    def caps(name, P, a, h, sx, sy, ph, tail, rings, segs):
        n = len(P)
        if n == 0: return
        th = np.arange(segs) / segs * 2 * math.pi; vs = [np.column_stack([P, h])[:, None, :]]
        m, an = np.hypot(sx, sy), np.arctan2(sy, sx) / 2
        for k in range(1, rings + 1):
            q = k / rings; R = a[:, None] * q * (1 + q * (0.05 * np.sin(2 * th + ph[:, None]) + 0.04 * np.sin(3 * th + 2.3 * ph[:, None])))
            U, Q = R * np.cos(th) * (1 + 0.45 * m[:, None]), R * np.sin(th) / (1 + 0.45 * m[:, None])
            X, Y = U * np.cos(an)[:, None] - Q * np.sin(an)[:, None], U * np.sin(an)[:, None] + Q * np.cos(an)[:, None]
            Y = np.where(Y * float(z["down"]) < 0, Y * tail[:, None], Y)
            Z = h[:, None] * (1 - q * q) ** 0.75 * np.ones(segs)
            vs.append(np.stack([P[:, :1] + X, P[:, 1:2] + Y, Z], -1))
        base = np.column_stack([P, np.zeros(n)])[:, None, :]; V = np.concatenate(vs + [base], 1); per = V.shape[1]
        j = np.arange(segs); jj = (j + 1) % segs; o = np.arange(n)[:, None, None] * per
        t = np.concatenate([np.stack([np.zeros(segs, int), 1 + j, 1 + jj], -1), np.stack([np.full(segs, per - 1), 1 + (rings - 1) * segs + jj, 1 + (rings - 1) * segs + j], -1)])
        f = [np.stack([1 + k * segs + j, 1 + (k + 1) * segs + j, 1 + (k + 1) * segs + jj, 1 + k * segs + jj], -1) for k in range(rings - 1)]
        F4 = (np.concatenate(f)[None] + o).reshape(-1, 4) if f else np.zeros((0, 4), int)
        mesh(name, V.reshape(-1, 3), F4, (t[None] + o).reshape(-1, 3), water)

    m = 0.01; ok = (z["x"] > x0 - m) & (z["x"] < x1 + m) & (z["y"] > y0 - m) & (z["y"] < y1 + m); r = z["r"][ok]; run = z["v"][ok] > 0
    caps("drops", np.column_stack([z["x"][ok], z["y"][ok]]), contact(r), r * np.where(run, .6, .72), z["sx"][ok], z["sy"][ok], z["ph"][ok], np.where(run, 1.8, 1.), 8 if close else 5, 24 if close else 14)
    b = film_beads(z, rng, x0, x1, y0, y1); b = b[b[:, 2] > (0 if close else 7e-5)]; zero = np.zeros(len(b))
    caps("film", b[:, :2], b[:, 2], b[:, 3], zero, zero, rng.uniform(0, 6.28, len(b)), zero + 1, 3 if close else 1, 10 if close else 6)
    def ribbons(T):                                                    # fresh tracks: pieces of one low streak, open where they meet
        if len(T) == 0: return
        k = 7; q = np.linspace(-1, 1, k); an = np.arctan2(T[:, 5], T[:, 4]) / 2; d = np.column_stack([np.cos(an), np.sin(an)]); c = np.column_stack([-d[:, 1], d[:, 0]])
        wob = 1 + 0.12 * np.sin(T[:, 1] * 900) + 0.1 * np.sin(T[:, 1] * 370); half = T[:, 6:7] + 0.00005
        ring = [np.stack([T[:, :1] + d[:, :1] * (e - 1) * half + c[:, :1] * q * (T[:, 2] * wob * .8)[:, None], T[:, 1:2] + d[:, 1:] * (e - 1) * half + c[:, 1:] * q * (T[:, 2] * wob * .8)[:, None],
                          (T[:, 3])[:, None] * (1 - q * q) * lift - 1e-7 * (1 - lift)], -1) for lift in (1, 0) for e in (-1, 1)]
        V = np.concatenate(ring, 1); j = np.arange(k - 1); o = np.arange(len(T))[:, None, None] * 4 * k
        top = np.stack([j, k + j, k + j + 1, j + 1], -1); low = top[:, ::-1] + 2 * k
        # c is d turned left and z points out: this order has the top facing out.
        mesh("streaks", V.reshape(-1, 3), (np.concatenate([top, low])[None] + o).reshape(-1, 4), np.zeros((0, 3), int), water)

    T = track_marks(z, rng, x0, x1, y0, y1); streak = np.hypot(T[:, 4], T[:, 5]) > 1; ribbons(T[streak]); T = T[~streak]; o = np.zeros(len(T))
    caps("tracks", T[:, :2], T[:, 2], T[:, 3], T[:, 4], T[:, 5], rng.uniform(0, 6.28, len(T)), o + 1, 4, 12)

    def tube(name, C, wide, high, side):                               # a ridge: along the points C, its section a wedge (side) or a cap
        k = 9; q = np.linspace(0, 1, k); prof = (1 - q) ** 0.7 if side else (1 - (2 * q - 1) ** 2); across = q if side else q - 0.5
        way = int(z["dir"]) if side else 1
        V = np.stack([C[:, None, 0] + N[0] * way * across * wide[:, None], C[:, None, 1] + N[1] * way * across * wide[:, None], high[:, None] * prof], -1)
        B = V.copy(); B[..., 2] = -1e-6; n = len(C); V = np.concatenate([V.reshape(-1, 3), B.reshape(-1, 3)]); i, j = np.meshgrid(np.arange(n - 1), np.arange(k - 1), indexing="ij"); i, j = i.ravel(), j.ravel()
        q4 = np.stack([i * k + j, (i + 1) * k + j, (i + 1) * k + j + 1, i * k + j + 1], -1); low = q4[:, ::-1] + n * k; f = [q4, low]
        for e in (0, k - 1): a = np.arange(n - 1); s = np.stack([a * k + e, a * k + e + n * k, (a + 1) * k + e + n * k, (a + 1) * k + e], -1); f.append(s if e == 0 else s[:, ::-1])
        for e in (0, n - 1): a = np.arange(k - 1); s = np.stack([e * k + a, e * k + a + 1, e * k + a + 1 + n * k, e * k + a + n * k], -1); f.append(s if e == 0 else s[:, ::-1])
        ob = mesh(name, V, np.concatenate(f), np.zeros((0, 3), int), water)
        import bmesh; bm = bmesh.new(); bm.from_mesh(ob.data); bmesh.ops.recalc_face_normals(bm, faces=bm.faces); bm.to_mesh(ob.data); bm.free()

    if len(z["pending"]):
        pe = z["pending"]; s = np.linspace(-1, 1, 12)
        for i, (x, y, v, _, half, w) in enumerate(pe): tube(f"line{i}", np.array([x, y]) + np.outer(s * half, E), w * (1 + 0.1 * np.sin(s * half * 900)), np.full(12, w * .22), False)
    if z["blade_on"]:
        p = lower(float(z["a"])); A = np.convolve(np.pad(z["V"] / (BLADE / len(z["V"])), 2, "edge"), np.ones(5) / 5, "valid"); s = (np.arange(len(A)) + .5) / len(A) * BLADE
        hh = np.clip(1.15 * np.sqrt(A), 2e-5, .003); ww = np.maximum(2 * A / hh, 4e-5) * (1 + 0.12 * np.sin(s * 700) + 0.1 * np.sin(s * 1730))
        tube("ridge", p + s[:, None] * E, ww, hh, True)

        def rubber(nt): d = nt.nodes.new("ShaderNodeBsdfPrincipled"); d.inputs["Base Color"].default_value = (.012, .012, .013, 1); d.inputs["Roughness"].default_value = .55; return d.outputs[0]
        for (wd, hi, up) in ((.0012, .006, .003), (.008, .006, .009)):
            bpy.ops.mesh.primitive_cube_add(size=1); q = bpy.context.object; c = p + E * BLADE / 2 - N * int(z["dir"]) * wd / 2
            q.scale = (wd, BLADE, hi); q.location = (c[0], c[1], up); q.rotation_euler = (0, 0, math.atan2(-E[0], E[1])); q.data.materials.append(material("rubber", rubber))

    # The world by direction: the same view as the quick pictures, as an image on the background.
    aa = (np.arange(1024) + .5) / 1024 * 2 * math.pi - math.pi; bb = (np.arange(512) + .5) / 512 * math.pi - math.pi / 2; U, Vv = np.meshgrid(aa, bb)
    U = (U + math.pi) % math.pi - math.pi / 2                          # the view looks at a quarter of the image, not its middle
    c = world(np.tan(U / 2) * 2, np.tan(np.clip(Vv, -1.5, 1.5)), dusk); im = bpy.data.images.new("world", 1024, 512, float_buffer=True)
    im.pixels.foreach_set(np.dstack([c, np.ones((512, 1024))]).astype(np.float32).ravel()); w = bpy.data.worlds.new("w"); w.use_nodes = True; sc.world = w; nt = w.node_tree
    env = nt.nodes.new("ShaderNodeTexEnvironment"); env.image = im; mp = nt.nodes.new("ShaderNodeMapping"); tc = nt.nodes.new("ShaderNodeTexCoord")
    mp.vector_type = "TEXTURE"; mp.inputs["Rotation"].default_value = (math.radians(-90), 0, 0)       # the pane lies in x-y, the view looks along +z
    nt.links.new(tc.outputs["Generated"], mp.inputs[0]); nt.links.new(mp.outputs[0], env.inputs[0]); nt.links.new(env.outputs[0], nt.nodes["Background"].inputs[0])

    # From inside, looking out (+z) with y up: x then runs to the left, so the finished picture is mirrored (upright()).
    cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam")); sc.collection.objects.link(cam); sc.camera = cam
    far = 0.75 if not close else 0.30; cx, cy = (x0 + x1) / 2, (y0 + y1) / 2
    cam.location = (cx, cy, -far); cam.rotation_euler = (0, math.pi, 0)
    sc.render.resolution_x, sc.render.resolution_y = (1180, 1280) if not close else (1280, 720)
    span = max(x1 - x0, y1 - y0) if not close else (x1 - x0); cam.data.sensor_width = 36; cam.data.sensor_fit = "AUTO"; cam.data.lens = 36 * far / span
    cam.data.clip_start = 0.01; cam.data.dof.use_dof = True; cam.data.dof.focus_distance = far; cam.data.dof.aperture_fstop = 5.6
    sc.render.engine = "CYCLES"; cy_ = sc.cycles; cy_.samples = int(os.environ.get("WIPER_SAMPLES", 128)); cy_.use_denoising = True; cy_.max_bounces = cy_.transmission_bounces = 10
    pr = bpy.context.preferences.addons["cycles"].preferences
    for kind in ("OPTIX", "CUDA"):
        try: pr.compute_device_type = kind
        except TypeError: continue
        pr.get_devices()
        if any(d.type == kind for d in pr.devices):
            for d in pr.devices: d.use = d.type == kind
            cy_.device = "GPU"; print("rendering on", kind); break
    if cy_.device != "GPU": raise SystemExit("no graphics card found; not rendering on the processor")
    sc.view_settings.view_transform = "AgX"; sc.view_settings.exposure = 1.6 if dusk else 0.6
    sc.render.filepath = os.path.abspath(path); bpy.ops.render.render(write_still=True)
    upright(path); print("wrote", path)


if __name__ == "__main__":
    a = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    if a[0] == "run": go(a[1], a[2], float(a[3]) if len(a) > 3 else 60.0)
    elif a[0] == "film": film(a[1])
    elif a[0] == "preview": preview(a[1], a[2], "dusk" in a[3:], "close" in a[3:])
    elif a[0] == "render": render(*a[1:])
