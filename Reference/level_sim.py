# Rain on glass that lies nearly level, seen from below: the reference for roof windows and canopy crowns in Canopy Rain.
# Results and formulas: LEVEL_LOOK.md.
#   python level_sim.py run <storm|light> <tilt in degrees> <airspeed m/s> <out dir> [seconds]     numbers (numpy, one thread)
#   python level_sim.py ring <out dir>                                                             a drop landing in standing water
#   blender --background --factory-startup --python level_sim.py -- render <state.npz> <out.png>
#
# A pane 0.24 (across) x 0.20 m (up the slope), in cells of 0.25 mm. Every body of water has a footprint in those cells, which only
# grows (its edge is pinned) and never rounds itself: drops that touch join into lopsided pools. A body stays until its weight along the slope
# (and the airflow's push) beats the pinning across its width; then up to a 3 mm drop's worth of it runs, takes in what it meets, leaves a track
# and stops when it has lost enough. Water at the pane's edges leaves once it is deeper than a puddle can stand.
# Every step books the water: landed = on the glass + running + tracks + run off + blown off.
import json, math, os, sys, time
os.environ.setdefault("OPENBLAS_NUM_THREADS", "1")
import numpy as np
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from wiper_sim import SHARE, slope, hits, write_png

W, H, PX = 0.24, 0.20, 0.00025
NX, NY = int(round(W / PX)), int(round(H / PX))
G, RHO, GAMMA, KAPPA = 9.81, 1000.0, 0.072, 1 / 0.00271
PUDDLE = 0.0021                                     # how deep a wide puddle stands: 2 x 2.7 mm x sin(angle / 2), angle about 45 degrees
PIN = RHO * G * math.sin(math.radians(45)) * SHARE * 0.00105 ** 3 / (2 * math.sqrt((1.35 * 0.00105) ** 2 + SHARE * 0.00105 ** 3 / (math.pi * PUDDLE)))      # N per m of width: the game's 1.05 mm at 45 degrees


def footprint(r): return np.sqrt((1.35 * r) ** 2 + SHARE * r ** 3 / (math.pi * PUDDLE))       # contact radius: a dome when small, a puddle when big
def height(r):
    dome = 2 * SHARE * r / (math.pi * (footprint(r) / r) ** 2)
    return (dome ** -4 + PUDDLE ** -4) ** -0.25
def push(half, h, air): return 0.5 * 1.2 * air * air * h / (h + 0.0003) * 0.15 * 1.33 * half * h     # the airflow's, on a body half wide and h high


def critical(tilt, air, hold=1.0):
    """The smallest drop that runs, radius of its sphere (m)."""
    r = np.geomspace(3e-5, 0.02, 4000)
    a = footprint(r); f = np.abs(push(a, height(r), air) - RHO * G * math.sin(math.radians(tilt)) * SHARE * r ** 3)
    ok = np.where(f > 2 * a * PIN * hold)[0]
    return r[ok[0]] if len(ok) else np.inf


class Pane:
    def __init__(self, mmh, tilt, air, seed=3):
        self.rng = np.random.default_rng(seed); self.mmh, self.air = mmh, air; self.sin = math.sin(math.radians(tilt))
        f = min(max((air - 8) / 72, 0), 1); self.fast = f * f * (3 - 2 * f)
        self.L = np.zeros((NY, NX), np.int32); self.B = {}; self.n = 1                # footprint cells by body; body: [volume, x0, x1, y0, y1, area, hold, x, y, r, single, phase]
        self.R = []                                                                  # runners: [x, y, volume, speed, lean, hold, shed, distance]
        self.tr = []                                                                 # tracks: x0, y0, x1, y1, width, time, volume
        self.t = 0.0; self.book = dict(landed=0.0, runoff=0.0, blown=0.0); self.trackv = 0.0
        self.stats = dict(runs=0, stops=0, dist=[], left=[], speed=[], start=[], hits=0, wet_hits=0)
        self.life = 2.6 * min(math.sqrt(math.sin(math.radians(45)) / max(self.sin, 0.05)), 3) * (1 - self.fast) + 0.25 * self.fast
        self.vmax = SHARE * (0.0012 * 80 / air) ** 3 if air > 20 else 1e9

    def disc(self, x, y, a):
        i0, i1 = max(int((x - a) / PX), 0), min(int((x + a) / PX) + 1, NX); j0, j1 = max(int((y - a) / PX), 0), min(int((y + a) / PX) + 1, NY)
        if i0 >= i1 or j0 >= j1: return None
        X = (np.arange(i0, i1) + .5) * PX - x; Y = (np.arange(j0, j1) + .5) * PX - y
        m = X[None] ** 2 + Y[:, None] ** 2 < max(a, PX * 0.75) ** 2
        return i0, i1, j0, j1, m

    def put(self, x, y, v):
        """Water arrives and stays: it joins whatever it touches."""
        r = (v / SHARE) ** (1 / 3); q = self.disc(x, y, footprint(r))
        if q is None: self.book["runoff"] += v; return
        i0, i1, j0, j1, m = q
        if not m.any(): self.book["runoff"] += v; return
        win = self.L[j0:j1, i0:i1]; near = np.unique(win[m]); near = near[near > 0]
        if len(near) == 0:
            k = self.n; self.n += 1; win[m] = k
            self.B[k] = [v, i0, i1, j0, j1, int(m.sum()), 0.7 + 0.9 * self.rng.random() ** 2, x, y, r, True, self.rng.random() * 6.28]
        else:
            k = int(max(near, key=lambda q: self.B[int(q)][5])); b = self.B[k]
            add = m & (win == 0); win[add] = k; b[5] += int(add.sum()); b[0] += v
            b[1], b[2], b[3], b[4] = min(b[1], i0), max(b[2], i1), min(b[3], j0), max(b[4], j1)
            if r > 0.08 * b[9] or not b[10]: b[10] = b[10] and r < 0.25 * b[9]        # a speck does not change a drop's outline
            for o in near:
                o = int(o)
                if o == k: continue
                c = self.B.pop(o); w = self.L[c[3]:c[4], c[1]:c[2]]; w[w == o] = k
                b[0] += c[0]; b[5] += c[5]; b[10] = False; b[6] = (b[6] + c[6]) / 2
                b[1], b[2], b[3], b[4] = min(b[1], c[1]), max(b[2], c[2]), min(b[3], c[3]), max(b[4], c[4])
            if b[10]: b[9] = (b[0] / SHARE) ** (1 / 3)
        self.settle(k)

    def settle(self, k):
        """Too full for its footprint: the edge moves out, unevenly. Too heavy: it runs."""
        b = self.B[k]
        for _ in range(12):
            need = math.pi * footprint((b[0] / SHARE) ** (1 / 3)) ** 2 / PX ** 2
            if b[5] >= need * 0.93: break
            i0, i1, j0, j1 = max(b[1] - 1, 0), min(b[2] + 1, NX), max(b[3] - 1, 0), min(b[4] + 1, NY)
            w = self.L[j0:j1, i0:i1]; m = w == k; e = np.zeros_like(m)
            e[1:] |= m[:-1]; e[:-1] |= m[1:]; e[:, 1:] |= m[:, :-1]; e[:, :-1] |= m[:, 1:]; e &= ~m
            e &= self.rng.random(e.shape) < min(1.0, 1.3 * (need - b[5]) / max(e.sum(), 1))
            hit = np.unique(w[e]); w[e & (w == 0)] = k
            for o in hit:                                                            # it grows into a neighbour
                o = int(o)
                if o in (0, k) or o not in self.B: continue
                c = self.B.pop(o); q = self.L[c[3]:c[4], c[1]:c[2]]; q[q == o] = k; b[0] += c[0]; b[10] = False
                i0, i1, j0, j1 = min(i0, c[1]), max(i1, c[2]), min(j0, c[3]), max(j1, c[4])
            b[1], b[2], b[3], b[4] = i0, i1, j0, j1; w = self.L[j0:j1, i0:i1]; m = w == k; b[5] = int(m.sum())
            ys, xs = np.where(m.any(1))[0], np.where(m.any(0))[0]; b[1], b[2], b[3], b[4] = i0 + xs[0], i0 + xs[-1] + 1, j0 + ys[0], j0 + ys[-1] + 1
        area = b[5] * PX ** 2
        if b[1] == 0 or b[2] == NX or b[3] == 0 or b[4] == NY:                        # over the frame
            top = area * PUDDLE
            if b[0] > top: self.book["runoff"] += b[0] - top; b[0] = top
        wide = (b[2] - b[1]) * PX; r = (b[0] / SHARE) ** (1 / 3); h = min(1.6 * b[0] / area, PUDDLE)
        f = push(wide / 2, h, self.air) - RHO * G * self.sin * b[0]
        if abs(f) > wide * PIN * b[6] and b[0] > 0:
            go = min(b[0], SHARE * 0.003 ** 3); y = b[4] if f > 0 else b[3]             # the bulge goes from its leading edge
            row = np.where(self.L[(y - 1) if f > 0 else y, b[1]:b[2]] == k)[0]; x = (b[1] + (row[len(row) // 2] if len(row) else 0) + .5) * PX
            if go > 0.6 * b[0]:
                go = b[0]; w = self.L[b[3]:b[4], b[1]:b[2]]; m = w == k; js, is_ = np.where(m); x = (b[1] + is_.mean() + .5) * PX; yy = (b[3] + js.mean() + .5) * PX
                w[m] = 0; del self.B[k]
            else: b[0] -= go; yy = y * PX + (1 if f > 0 else -1) * (footprint((go / SHARE) ** (1 / 3)) + PX)      # clear of what stays behind
            if go > self.vmax: self.book["blown"] += go; return
            self.R.append([x, yy, go, 0.0, self.rng.normal(0, .15), b[6], 0.0, 0.0]); self.stats["runs"] += 1; self.stats["start"].append((go / SHARE) ** (1 / 3))

    def step(self, dt):
        self.t += dt; g = self.rng
        n = g.poisson(hits(self.mmh, self.air) * W * H * dt); mean = 0.0005 * 1.3 / slope(self.mmh)
        r = np.clip((0.00015 + g.exponential(mean, n)) * (1 - .4 * self.fast), 0.00008, 0.0022); X, Y = g.uniform(0, W, n), g.uniform(0, H, n)
        for x, y, q in zip(X, Y, r):
            v = SHARE * q ** 3; self.book["landed"] += v; k = self.L[min(int(y / PX), NY - 1), min(int(x / PX), NX - 1)]
            if q > 0.0005:
                self.stats["hits"] += 1
                if k and self.B[int(k)][0] / (self.B[int(k)][5] * PX ** 2) > 0.0008: self.stats["wet_hits"] += 1
            self.put(x, y, v)
        live = []; run, self.R = self.R, []
        for q in run:
            x, y, v, sp, lean, hold, shed, dist = q; gone = False
            r = (v / SHARE) ** (1 / 3); a, h = footprint(r), height(r); up = push(a, h, self.air); down = RHO * G * self.sin * v; f = up - down
            ex = math.sqrt(abs(f) / (2 * a * PIN * hold)) - 1                            # as the game's r / critical - 1
            if ex < -0.3 or (sp > 0 and sp < 0.0015 and ex < 0):
                self.stats["stops"] += 1; self.stats["dist"].append(dist); self.put(x, y, v); continue
            pull = self.sin * h * h / (math.sin(math.radians(45)) * 0.00112 ** 2); want = 0.09 * min(pull, 2.5) if down > up else 0.7 * self.air / 80
            want *= min(max(ex, 0.15), 4) ** 0.8; sp += (want - sp) * (1 - math.exp(-6 * dt)); step = sp * dt; way = 1 if f > 0 else -1
            for _ in range(max(1, int(step / (2 * PX)))):
                s = step / max(1, int(step / (2 * PX))); x0, y0 = x, y
                if g.random() < s / 0.014: lean = min(max(g.normal(0, .3), -.8), .8)
                x += lean * s * (1 - .6 * self.fast); y += way * s; dist += s; shed += s
                c = self.disc(x, y, a)
                if c is None or not (0 < x < W and 0 < y < H): self.book["runoff"] += v; gone = True; self.stats["left"].append(dist); break
                i0, i1, j0, j1, m = c
                for o in np.unique(self.L[j0:j1, i0:i1][m]):                          # takes in what it meets
                    o = int(o)
                    if o == 0 or o not in self.B: continue
                    b = self.B[o]
                    if b[0] > 6 * v: b[0] += v; gone = True; self.settle(o); break      # it ran into a pool
                    v += b[0]; w = self.L[b[3]:b[4], b[1]:b[2]]; w[w == o] = 0; del self.B[o]
                if gone: self.stats["dist"].append(dist); break
                wide = min(max(a * .42, .00025), .0014); lost = min(wide * 5e-5 * min((max(sp, 1e-3) / .09) ** .667, 2) * s, v * .3)
                v -= lost; self.trackv += lost; self.tr.append((x0, y0, x, y, wide, self.t, lost))
                r = (v / SHARE) ** (1 / 3); a = footprint(r)
                if shed > max(r * (4 + 14 * g.random()), .003):
                    shed = 0; bead = r * (.14 + .36 * g.random() * g.random())
                    if bead > .0001: v -= SHARE * bead ** 3; self.put(x + g.normal(0, .0003), min(max(y - way * (a * 1.2 + 2 * bead + .0004), 0), H - 1e-6), SHARE * bead ** 3)
            if not gone:
                if v > self.vmax: self.book["blown"] += v; continue
                self.stats["speed"].append(sp); live.append([x, y, v, sp, lean, hold, shed, dist])
        self.R += live
        if len(self.tr) and self.tr[0][5] < self.t - 2 * self.life:
            k = next((i for i, q in enumerate(self.tr) if q[5] >= self.t - 2 * self.life), len(self.tr)); self.tr = self.tr[k:]

    def look(self):
        v = np.array([b[0] for b in self.B.values()]) if self.B else np.zeros(1); ar = np.array([b[5] for b in self.B.values()]) * PX ** 2 if self.B else np.zeros(1); r = np.cbrt(v / SHARE)
        fill = [b[5] / max((b[2] - b[1]) * (b[4] - b[3]), 1) / .785 for b in self.B.values() if b[5] > 200]
        order = np.sort(ar)[::-1]; half = order[np.searchsorted(np.cumsum(order), order.sum() / 2)]
        return dict(t=round(self.t, 1), covered=float((self.L > 0).mean()), water_um=float(v.sum() / W / H * 1e6), bodies_m2=len(self.B) / W / H, r_mean_mm=float(r.mean() * 1e3), r_max_mm=float(r.max() * 1e3),
                    half_width_mm=float(2e3 * math.sqrt(half / math.pi)), pool_share=float(ar[ar > math.pi * .003 ** 2].sum() / max(ar.sum(), 1e-12)), out_of_round=float(np.mean(fill)) if fill else 0, runners=len(self.R))

    def save(self, path):
        ids = {k: i + 1 for i, k in enumerate(self.B)}; m = np.zeros(self.n + 1, np.int32); m[list(ids)] = list(ids.values())
        np.savez_compressed(path, L=m[self.L], B=np.array([[float(q) for q in b] for b in self.B.values()]), R=np.array(self.R).reshape(-1, 8), tr=np.array(self.tr[-60000:]).reshape(-1, 7), t=self.t, life=self.life, way=1 if self.air > 20 else -1)


def go(scene, tilt, air, out, secs=120.0):
    mmh = {"storm": 50.0, "light": 3.0}[scene]; p = Pane(mmh, tilt, air); t0 = time.time(); tag = f"level_{scene}_{tilt:g}deg_{air:g}ms"; looks = []; dt = .02 if air < 20 else .01; marks = [10, 30, 60, 120]
    while p.t < secs - 1e-6:
        p.step(dt)
        if marks and p.t >= marks[0] - 1e-6:
            looks.append(p.look()); marks.pop(0)
            if abs(p.t - 60) < .1: p.save(f"{out}/{tag}_60s.npz")
        if time.time() - t0 > 75: print("  stopped by the clock at", round(p.t, 1), "s"); looks.append(p.look()); break
    where = dict(glass=sum(b[0] for b in p.B.values()), running=sum(q[2] for q in p.R), tracks=p.trackv, runoff=p.book["runoff"], blown=p.book["blown"]); tot = sum(where.values()); s = p.stats
    med = lambda q: float(np.median(q)) if len(q) else 0.0
    res = dict(scene=scene, tilt=tilt, air=air, critical_mm=critical(tilt, air) * 1e3, landed_ml=p.book["landed"] * 1e6, found_ml=tot * 1e6, error=(tot - p.book["landed"]) / p.book["landed"], where_ml={k: v * 1e6 for k, v in where.items()}, looks=looks,
               runs=s["runs"], stops=s["stops"], start_mm=med(s["start"]) * 1e3, speed_mm_s=med(s["speed"]) * 1e3, speed_p90=float(np.percentile(s["speed"], 90) * 1e3) if s["speed"] else 0, run_mm=med(s["dist"]) * 1e3, left=len(s["left"]), left_mm=med(s["left"]) * 1e3, wet_hits=s["wet_hits"] / max(s["hits"], 1), track_life=p.life, seconds=time.time() - t0)
    json.dump(res, open(f"{out}/{tag}.json", "w"), indent=1)
    print(f"[{tag}] {res['seconds']:.0f}s crit {res['critical_mm']:.2f} mm; landed {res['landed_ml']:.3f} found {res['found_ml']:.3f} ml err {res['error']:.0e}", {k: round(v, 2) for k, v in res["where_ml"].items()})
    print(f"   runs {s['runs']} stopped {s['stops']} start r {res['start_mm']:.2f} speed {res['speed_mm_s']:.1f} (p90 {res['speed_p90']:.0f}) mm/s, ended in a pool {len(s['dist'])} after {res['run_mm']:.0f} mm, left the pane {len(s['left'])} after {res['left_mm']:.0f} mm; big drops landing in standing water {res['wet_hits']:.3f}")
    for q in looks: print("  ", {k: round(float(v), 3) for k, v in q.items()}, flush=True)


def ring(out):
    """A drop landing in standing water: small waves with the true speed for the depth, slowed by the glass below."""
    n, size = 640, 0.24; k1 = 2 * math.pi * np.fft.fftfreq(n, size / n); K = np.hypot(k1[:, None], k1[None]); K[0, 0] = 1e-9; x = (np.arange(n) - n / 2) * size / n; D = np.hypot(x[:, None], x[None]); rows = []
    for depth in (0.001, 0.002, 0.003):
        w = np.sqrt((G * K + GAMMA / RHO * K ** 3) * np.tanh(K * depth)); damp = 2e-6 * K ** 2 + K * np.sqrt(1e-6 * w / 2) / np.sinh(np.minimum(2 * K * depth, 50))
        for r in (0.0005, 0.001, 0.0018):
            a = 2.2 * r; h0 = -min(0.8 * depth, 1.2 * r) * (1 - (D / a) ** 2) * np.exp(-(D / a) ** 2); F = np.fft.fft2(h0); line = []
            for t in (.02, .04, .06, .1, .15, .2, .3, .4, .6):
                h = np.fft.ifft2(F * np.cos(w * t) * np.exp(-damp * t)).real; gy, gx = np.gradient(h, size / n); s = np.hypot(gx, gy); e = h ** 2 * D; m = D < 0.1
                line.append((t, float(np.abs(h).max() * 1e6), float(math.degrees(s.max())), float(1e3 * (e[m] * D[m]).sum() / e[m].sum())))
            gone = next((q[0] for q in line if q[2] < 1), 1.0); rows.append(dict(depth_mm=depth * 1e3, r_mm=r * 1e3, below_1_degree_after=gone, line=line))
            print(f"depth {depth*1e3:.0f} mm, drop r {r*1e3:.1f} mm, slope under 1 degree by {gone} s (1: later):", " ".join(f"{t:g}s {h:.0f}um {s:.1f}deg R{q:.0f}mm;" for t, h, s, q in line))
    json.dump(rows, open(f"{out}/level_ring.json", "w"), indent=1)


def surface(z, fine=2):
    """The pools' shape: surface tension against gravity over each footprint, scaled to each body's water. Returns heights on cells of PX / fine."""
    L = np.kron(z["L"], np.ones((fine, fine), np.int32)); B = z["B"]; pool = np.zeros(len(B) + 1, bool); pool[1:] = B[:, 10] < .5; on = pool[L]
    s = on.astype(np.float32); ker = np.exp(-.5 * (np.arange(-5, 6) / (1.1 * fine)) ** 2); ker = (ker / ker.sum()).astype(np.float32)
    s = np.apply_along_axis(np.convolve, 0, np.apply_along_axis(np.convolve, 1, s, ker, "same"), ker, "same"); m = s > .5                       # rounds off the cells' steps
    lab = np.where(m, L * on, 0)
    for _ in range(3 * fine):                                                         # cells won by the smoothing get their neighbour's number
        e = m & (lab == 0)
        if not e.any(): break
        for ax, d in ((0, 1), (0, -1), (1, 1), (1, -1)): lab = np.where(e & (lab == 0), np.roll(lab, d, ax), lab)
    d = PX / fine; u = np.zeros(m.shape, np.float32); c = np.float32(1 / (4 + (KAPPA * d) ** 2)); f = np.float32(d * d); M = m.astype(np.float32); om = 1.9; J, I = np.indices(m.shape); red = ((J + I) % 2 == 0)
    for _ in range(260):
        for q in (red, ~red):
            p = np.pad(u, 1); new = (p[:-2, 1:-1] + p[2:, 1:-1] + p[1:-1, :-2] + p[1:-1, 2:] + f) * c; u = np.where(q, (u + om * (new - u)) * M, u)
    vol = np.bincount(lab.ravel(), u.ravel(), len(B) + 1) * d * d; k = np.zeros(len(B) + 1); k[1:] = np.where(vol[1:] > 0, B[:, 0] / np.maximum(vol[1:], 1e-30), 0)
    return np.minimum(u * k[lab], .004), m & (lab > 0), d


def render(state, path):
    import bpy
    z = np.load(state); rng = np.random.default_rng(4); tilt = float(os.path.basename(state).split("deg")[0].split("_")[-1]); B = z["B"]
    bpy.ops.wm.read_factory_settings(use_empty=True); sc = bpy.context.scene
    mat = bpy.data.materials.new("water"); mat.use_nodes = True; nt = mat.node_tree; nt.nodes.clear(); o = nt.nodes.new("ShaderNodeOutputMaterial"); g = nt.nodes.new("ShaderNodeBsdfGlass"); g.inputs["IOR"].default_value = 1.333; g.inputs["Roughness"].default_value = 0; nt.links.new(g.outputs[0], o.inputs[0])

    def mesh(name, V, F):
        me = bpy.data.meshes.new(name); me.vertices.add(len(V)); me.vertices.foreach_set("co", np.asarray(V, np.float32).ravel()); F = np.asarray(F, np.int32); me.loops.add(F.size); me.loops.foreach_set("vertex_index", F.ravel()); me.polygons.add(len(F))
        me.polygons.foreach_set("loop_start", (np.arange(len(F)) * F.shape[1]).astype(np.int32)); me.polygons.foreach_set("use_smooth", np.ones(len(F), bool)); me.update(calc_edges=True); ob = bpy.data.objects.new(name, me); me.materials.append(mat); sc.collection.objects.link(ob)

    # Pools: the surface over their footprints, and the same cells flat below.
    h, m, d = surface(z); ny, nx = m.shape; hv = np.zeros((ny + 1, nx + 1)); cnt = np.zeros((ny + 1, nx + 1))
    for a in (0, 1):
        for b in (0, 1): hv[a:ny + a, b:nx + b] += h * m; cnt[a:ny + a, b:nx + b] += m
    hv = np.where(cnt == 4, hv / 4, 0); used = np.where((cnt > 0).ravel())[0]; ids = np.full(hv.size, -1); ids[used] = np.arange(len(used)); J, I = np.where(m); q = J * (nx + 1) + I
    quad = ids[np.stack([q, q + 1, q + nx + 2, q + nx + 1], -1)]; X, Y = (used % (nx + 1)) * d, (used // (nx + 1)) * d; hh = hv.ravel()[used]
    # The edge of the footprint is the same point above and below; everywhere else the base is a hair under the glass.
    mesh("pools", np.concatenate([np.column_stack([X, Y, hh]), np.column_stack([X, Y, np.where(hh > 0, -1e-6, 0)])]), np.concatenate([quad, quad[:, ::-1] + len(used)]))

    def caps(name, x, y, a, hi, sx, sy, ph, tail, rings=8, segs=24):
        n = len(x)
        if n == 0: return
        th = np.arange(segs) / segs * 2 * math.pi; v = [np.column_stack([x, y, hi])[:, None]]; mm, an = np.hypot(sx, sy), np.arctan2(sy, sx) / 2; flat = np.clip((a / .0012)[:, None] - .8, 0, 2)       # wide ones have a flat top
        for k in range(1, rings + 1):
            f = k / rings; R = a[:, None] * f * (1 + f * (.06 * np.sin(2 * th + ph[:, None]) + .05 * np.sin(3 * th + 2.3 * ph[:, None]) + .025 * np.sin(5 * th + 4.1 * ph[:, None]))); U, Q = R * np.cos(th) * (1 + .4 * mm[:, None]), R * np.sin(th) / (1 + .4 * mm[:, None])
            A, C = U * np.cos(an)[:, None] - Q * np.sin(an)[:, None], U * np.sin(an)[:, None] + Q * np.cos(an)[:, None]; C = np.where(C * float(z["way"]) < 0, C * tail[:, None], C)
            v.append(np.stack([x[:, None] + A, y[:, None] + C, hi[:, None] * (1 - f ** (2 + flat)) ** .8 * np.ones(segs)], -1))
        V = np.concatenate(v, 1); per = V.shape[1]; B_ = V.copy(); B_[..., 2] = np.where(np.arange(per) > (rings - 1) * segs, 0, -1e-6); j = np.arange(segs); jj = (j + 1) % segs; F = [np.stack([1 + k * segs + j, 1 + (k + 1) * segs + j, 1 + (k + 1) * segs + jj, 1 + k * segs + jj], -1) for k in range(rings - 1)]
        F.append(np.stack([0 * j, 1 + j, 1 + j, 1 + jj], -1)); F = np.concatenate(F[:-1]); T = np.stack([0 * j, 1 + j, 1 + jj], -1); o = np.arange(n)[:, None, None] * per; N = n * per
        mesh(name, np.concatenate([V.reshape(-1, 3), B_.reshape(-1, 3)]), np.concatenate([(F[None] + o).reshape(-1, 4), (F[None, :, ::-1] + o).reshape(-1, 4) + N])); mesh(name + "_top", np.concatenate([V.reshape(-1, 3), B_.reshape(-1, 3)]), np.concatenate([(T[None] + o).reshape(-1, 3), (T[None, :, ::-1] + o).reshape(-1, 3) + N]))

    s = B[B[:, 10] > .5]; r = s[:, 9]; e = rng.random(len(s)) * .5; t2 = rng.random(len(s)) * 6.28; caps("drops", s[:, 7], s[:, 8], footprint(r), height(r), e * np.cos(t2), e * np.sin(t2), s[:, 11], np.ones(len(s)))
    R = z["R"]
    if len(R): r = np.cbrt(R[:, 2] / SHARE); o = np.zeros(len(R)); caps("runners", R[:, 0], R[:, 1], footprint(r), height(r) * .85, o, o, o + 1, 1 + np.clip(R[:, 3] / .06, .1, .9))
    t = z["tr"]
    if len(t):
        age = (float(z["t"]) - t[:, 5]) / float(z["life"]); luck = .5 + .5 * np.sin(t[:, 0] * 310 + 5 * np.sin(t[:, 1] * 95)); t, age = t[age < .12 + .3 * luck], age[age < .12 + .3 * luck]
        if len(t):
            k = 7; q = np.linspace(-1, 1, k); D = t[:, 2:4] - t[:, :2]; D = D / np.maximum(np.hypot(D[:, 0], D[:, 1]), 1e-9)[:, None]; C = np.column_stack([-D[:, 1], D[:, 0]]); hw = t[:, 4] * .7 * (1 - .4 * age); V = []
            for lift in (1, 0):
                for p, s_ in ((t[:, :2], -1), (t[:, 2:4], 1)): p = p + D * s_ * .00004; V.append(np.stack([p[:, :1] + C[:, :1] * q * hw[:, None], p[:, 1:] + C[:, 1:] * q * hw[:, None], (hw * .1 * (1 - age))[:, None] * (1 - q * q) * lift - 1e-7 * (1 - lift)], -1))
            V = np.concatenate(V, 1); j = np.arange(k - 1); top = np.stack([j, k + j, k + j + 1, j + 1], -1); o = np.arange(len(t))[:, None, None] * 4 * k; mesh("tracks", V.reshape(-1, 3), (np.concatenate([top, top[:, ::-1] + 2 * k])[None] + o).reshape(-1, 4))

    # A bright grey sky, brightest overhead, faint cloud; dark ground. By direction, in the pane's own space.
    n = 1024; az, el = np.meshgrid((np.arange(n) + .5) / n * 2 * math.pi - math.pi, (np.arange(n // 2) + .5) / (n // 2) * math.pi - math.pi / 2); X, Yy, Z = np.sin(az) * np.cos(el), np.cos(az) * np.cos(el), np.sin(el)       # up is +z here
    cl, q = np.zeros(X.shape), np.random.default_rng(8)                                # soft cloud: smooth waves of falling size in all directions
    for o in range(40): f = 1.6 * 1.09 ** o; v = q.normal(0, 1, 3); v /= np.linalg.norm(v); cl += np.sin(f * (v[0] * X + v[1] * Yy + v[2] * Z) * 2 + q.uniform(0, 6.28)) / f ** .8
    cl = .5 + cl / cl.std() * .22
    k = 1 / (1 + np.exp(np.clip(-(Z - .03 - .02 * np.sin(az * 9)) * 60, -50, 50)))
    c = ((.34 + .30 * Z.clip(0) + .42 * cl)[..., None] * np.array([.93, .97, 1.0])) * k[..., None] + np.array([.07, .08, .065]) * (1 - k)[..., None]
    im = bpy.data.images.new("sky", n, n // 2, float_buffer=True); im.pixels.foreach_set(np.dstack([c, np.ones(k.shape)]).astype(np.float32).ravel()); w = bpy.data.worlds.new("w"); w.use_nodes = True; sc.world = w; nt = w.node_tree
    env = nt.nodes.new("ShaderNodeTexEnvironment"); env.image = im; mp = nt.nodes.new("ShaderNodeMapping"); tc = nt.nodes.new("ShaderNodeTexCoord"); mp.inputs["Rotation"].default_value = (math.radians(tilt), 0, 0)      # the pane's normal leans back by the tilt
    nt.links.new(tc.outputs["Generated"], mp.inputs[0]); nt.links.new(mp.outputs[0], env.inputs[0]); nt.links.new(env.outputs[0], nt.nodes["Background"].inputs[0])
    from wiper_sim import upright
    cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam")); sc.collection.objects.link(cam); sc.camera = cam; far = .45; view = W * .94
    cam.location = (W / 2, H / 2, -far); cam.rotation_euler = (0, math.pi, 0); cam.data.sensor_width = 36; cam.data.lens = 36 * far / view; cam.data.clip_start = .01; cam.data.dof.use_dof = True; cam.data.dof.focus_distance = far; cam.data.dof.aperture_fstop = 5.6
    sc.render.resolution_x, sc.render.resolution_y = 1280, 1000; sc.render.engine = "CYCLES"; cy = sc.cycles; cy.samples = int(os.environ.get("WIPER_SAMPLES", 128)); cy.use_denoising = True; cy.max_bounces = cy.transmission_bounces = 10
    pr = bpy.context.preferences.addons["cycles"].preferences
    for kind in ("OPTIX", "CUDA"):
        try: pr.compute_device_type = kind
        except TypeError: continue
        pr.get_devices()
        if any(q.type == kind for q in pr.devices):
            for q in pr.devices: q.use = q.type == kind
            cy.device = "GPU"; print("rendering on", kind); break
    if cy.device != "GPU": raise SystemExit("no graphics card found; not rendering on the processor")
    sc.view_settings.view_transform = "AgX"; sc.view_settings.exposure = .5; sc.render.filepath = os.path.abspath(path); bpy.ops.render.render(write_still=True); upright(path); print("wrote", path)


if __name__ == "__main__":
    a = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    if a[0] == "run": go(a[1], float(a[2]), float(a[3]), a[4], float(a[5]) if len(a) > 5 else 120.0)
    elif a[0] == "ring": ring(a[1])
    elif a[0] == "render": render(*a[1:])
