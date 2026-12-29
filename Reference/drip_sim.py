# Rain dripping off an aircraft, simulated and rendered: the reference for the Canopy Rain drips. Numbers: DRIP_LOOK.md.
#   PY  = <Blender>/5.3/python/bin/python.exe      BL = <Blender>/blender.exe -b --factory-startup --python
#   PY drip_sim.py pendant                  hanging drops: Young-Laplace profiles, the most a place can hold
#   PY drip_sim.py table                    ... for all edges and flows (10 minutes)
#   PY drip_sim.py drip <a mm> <ml/s> <s>   one place in slow motion: neck, let go, satellites, string
#   BL drip_sim.py -- shape wing|body|uh60  the shape as one skin of even cells (body: a round fuselage)
#   PY drip_sim.py water wing 120@25 ...    the water account over it: seconds@mm/h, one after another
#   PY drip_sim.py fall                     speed, wind, air at 5 to 60 m/s, what hits the ground
#   PY drip_sim.py library                  the eight drips the pictures are made of
#   BL drip_sim.py -- picture 1m_dark 5m_sky 20m_night 1m_dark_f1 slow_dark air_15 see_dark ...
# Everything is written to OUT (E:/VfxFix/drips_work/sim). Units inside: metres, seconds, kg; printed: mm, ml.
import math, os, sys, time
import numpy as np

OUT = os.environ.get("DRIP_OUT", "E:/VfxFix/drips_work/sim")
RHO, SIG, G, MU, AIR, NU_AIR = 1000.0, 0.0728, 9.81, 1.1e-3, 1.2, 1.5e-5
LC = math.sqrt(SIG / RHO / G)                                      # capillary length, 2.72 mm
def ball(v): return (np.asarray(v) * 0.75 / math.pi) ** (1 / 3)     # radius of that much water


# ---------------------------------------------------------------- 1. the drop that hangs still
def profile(b, ds=2e-5, top=1.2e-2):
    """Young-Laplace from the lowest point up: b the curvature there. Returns r, z, angle, volume along the arc."""
    r, z, p, v = [1e-9], [0.0], [0.0], [0.0]
    f = lambda r, z, p: (math.cos(p), math.sin(p), 2 * b - z / LC ** 2 - (math.sin(p) / r if r > 1e-7 else b))
    while len(r) < 1300 and z[-1] < top:
        R, Z, P = r[-1], z[-1], p[-1]
        k1 = f(R, Z, P); k2 = f(R + ds / 2 * k1[0], Z + ds / 2 * k1[1], P + ds / 2 * k1[2])
        a, c, q = R + ds * k2[0], Z + ds * k2[1], P + ds * k2[2]
        if a <= 0 or q < -0.2: break
        r.append(a); z.append(c); p.append(q); v.append(v[-1] + math.pi * ((R + a) / 2) ** 2 * (c - Z))
    return tuple(np.array(q) for q in (r, z, p, v))


CURVES = []
def hung(a=None, theta=None):
    """All still drops on a rim of radius a (held there), or under a skin they meet at the angle theta: (ml, curve, index).
    From the first place along each curve only: the later ones are drops with a waist, which do not stay."""
    if not CURVES: CURVES.extend(profile(b) for b in np.concatenate([np.geomspace(30, 300, 60), np.linspace(305, 1100, 700), np.geomspace(1110, 2500, 60)]))
    found = []
    for n, (r, z, p, v) in enumerate(CURVES):
        s = (r - a) if a else (p - theta)
        for i in np.flatnonzero(s[:-1] * s[1:] < 0): found.append((float(v[i]), n, int(i)))
    return found


def largest(a=None, theta=None): return max(hung(a, theta))


def pendant():
    print("held on a rim (thin edge, bolt, wire end): a mm, most ml, radius of that much water mm, length mm, widest mm")
    for a in (0.5, 0.75, 1.0, 1.5, 2.0, 2.5, 3.0, 3.5, 4.0, 4.5):
        v, n, i = largest(a * 1e-3); r, z = CURVES[n][:2]
        print("  %.2f  %.4f  %.2f  %.1f  %.1f" % (a, v * 1e6, ball(v) * 1e3, z[i] * 1e3, 2e3 * r[:i + 1].max()))
    print("free under a level skin: contact angle, most ml, radius mm, length mm, base radius mm, widest mm")
    for t in (30, 45, 60, 75, 90, 105):
        v, n, i = largest(theta=math.radians(t)); r, z = CURVES[n][:2]
        print("  %3d  %.4f  %.2f  %.1f  %.1f  %.1f" % (t, v * 1e6, ball(v) * 1e3, z[i] * 1e3, r[i] * 1e3, 2e3 * r[:i + 1].max()))


def resting(share=1.0, **place):
    """The most a place holds, and the drop that rests there at that share of it. Of several that hold as much the shortest: it stays."""
    q = hung(**place); vm = max(q)[0]; near = min(abs(x[0] - share * vm) for x in q) + 0.012 * vm * (share < 1)
    return vm, min((x for x in q if abs(x[0] - share * vm) <= near), key=lambda x: CURVES[x[1]][1][x[2]])


def outlines():
    """How a hanging drop looks as it fills: long, wide, and its radius at eight even steps from top to tip."""
    for name, k in (("bolt or wire, rim 1 mm", dict(a=1e-3)), ("thin edge, rim 2 mm", dict(a=2e-3)), ("thin edge, rim 2.5 mm", dict(a=2.5e-3)), ("under a belly, 75 deg", dict(theta=math.radians(75)))):
        vm = resting(**k)[0]; print("%s: most %.4f ml. share | long mm | base radius | widest radius, how far down | radius from top to tip" % (name, vm * 1e6))
        for s in (0.1, 0.25, 0.5, 0.75, 0.9, 1.0):
            v, n, i = resting(s, **k)[1]; r, z = CURVES[n][0][:i + 1], CURVES[n][1][:i + 1]; L = z[-1]
            print("  %.2f | %.2f | %.2f | %.2f, %.2f | %s" % (v / vm, L * 1e3, r[-1] * 1e3, r.max() * 1e3, 1 - z[r.argmax()] / L, " ".join("%.2f" % x for x in np.interp(np.linspace(1, 0, 9), z / L, r)[:-1] * 1e3)))


# ---------------------------------------------------------------- 2. the drop that lets go
CUT = 5e-5                                                         # a neck this thin lets go (m)

class Body:
    """Water as a stack of thin round slices (after Fuchikami, Ishioka and Kiyono 1999), each keeping its volume. Forces come
    from the area of the skin, weight and stretching friction; the inertia of the sideways motion is included.
    a: it hangs from a rim of that radius (0: it is free)."""
    uin = 0.0
    def __init__(self, z, u, V, a=0.0): self.z, self.u, self.V, self.a = z, u, V, a

    def h(self): return np.sqrt(self.V / math.pi / np.diff(self.z))

    def middle(self):
        w = np.convolve(self.V, [0.5, 0.5]); s = w.sum()
        return float((self.z * w).sum() / s), float((self.u * w).sum() / s), float(s)

    def step(self, dt):
        z, u, V, a = self.z, self.u, self.V, self.a
        D = np.diff(z); h = np.sqrt(V / math.pi / D); n = len(V)
        gh = np.zeros(n); gd = np.zeros(n)
        s = h[:-1] + h[1:]; d = h[:-1] - h[1:]; w = (D[:-1] + D[1:]) / 2; L = np.sqrt(d * d + w * w)
        gh[:-1] += L + s * d / L; gh[1:] += L - s * d / L
        q = s * w / L / 2; gd[:-1] += q; gd[1:] += q
        for i, e in ((n - 1, 0.0), (0, a)):                         # the two ends: closed to a point, or on the rim
            s0, d0, w0 = h[i] + e, h[i] - e, D[i] / 2; L0 = math.sqrt(d0 * d0 + w0 * w0)
            gh[i] += L0 + s0 * d0 / L0; gd[i] += s0 * w0 / L0 / 2
        T = SIG * math.pi * (gd - gh * h / (2 * D))                  # the pull along each slice, -dE/dlength
        m = RHO * V
        F = np.zeros(n + 1); F[1:] -= T; F[:-1] += T; F[1:] += m * G / 2; F[:-1] += m * G / 2
        k = m * h * h / 8 / D ** 2; c = dt * 3 * MU * V / D ** 2     # sideways inertia; friction
        push = 1.5 * k * np.diff(u) ** 2 / D; F[1:] += push; F[:-1] -= push         # that inertia grows as a slice flattens
        A = np.zeros((n + 1, n + 1)); f = A.ravel(); N = n + 2       # f[0::N] the diagonal
        mass = np.zeros(n + 1); mass[1:] += m / 2; mass[:-1] += m / 2
        rhs = mass * u + dt * F; du = np.diff(u) * k; rhs[1:] += du; rhs[:-1] -= du
        e = k + c; dia = mass; dia[1:] += e; dia[:-1] += e
        f[0::N] = dia; f[1::N] = -e; f[n + 1::N] = -e
        if a: A[0, :] = 0; A[0, 0] = 1; rhs[0] = self.uin
        new = np.linalg.solve(A, rhs)
        if dt > 1e-8 and (dt * np.diff(new) < -0.5 * D).any(): self.step(dt / 2); self.step(dt / 2); return      # a slice would all but vanish: smaller steps
        self.u = new; self.z = z + dt * new

    def tidy(self):
        """Slices that grew long are cut in two, those squeezed thin are joined. Volume is kept, and momentum of joins."""
        z, u, V = self.z, self.u, self.V; h = self.h(); D = np.diff(z); n = len(V)
        end = np.arange(n)[::-1] if self.a else np.minimum(np.arange(n)[::-1], np.arange(n))
        goal = np.clip(0.22 * h, 2.5e-5, np.where(end < 4, 1.2e-4, 2.2e-4))
        cut = np.flatnonzero(D > 1.7 * goal)
        if len(cut):
            ext = np.concatenate([[self.a or 0.5 * h[0]], h, [0.5 * h[-1]]])
            g = np.clip((ext[cut + 2] - ext[cut]) / (4 * h[cut]), -0.25, 0.25); f = (1 - g) ** 2 / ((1 - g) ** 2 + (1 + g) ** 2)
            nu = (u[cut] + u[cut + 1]) / 2
            first = V[cut] * f; rest = V[cut] - first; V = V.copy(); V[cut] = first
            self.z = z = np.insert(z, cut + 1, (z[cut] + z[cut + 1]) / 2); self.u = u = np.insert(u, cut + 1, nu); self.V = V = np.insert(V, cut + 1, rest)
            return
        while len(self.V) > 4:
            z, u, V = self.z, self.u, self.V; D = np.diff(z); n = len(V)
            thin = D < 0.35 * np.clip(0.22 * np.sqrt(V / math.pi / D), 2.5e-5, 1.2e-4)
            if not thin.any(): return
            j = int(np.argmin(np.where(thin, D, 1.0)))
            k = j if j == n - 1 or (j > 0 and D[j - 1] < D[j + 1]) else j + 1     # node k goes: slices k-1 and k become one
            w = np.convolve(V, [0.5, 0.5]); p = w[k] * u[k]
            u = u.copy(); V = V.copy(); pl = p * V[k] / (V[k] + V[k - 1])
            if not (self.a and k == 1): u[k - 1] = (u[k - 1] * w[k - 1] + pl) / (w[k - 1] + V[k] / 2)
            u[k + 1] = (u[k + 1] * w[k + 1] + p - pl) / (w[k + 1] + V[k - 1] / 2)
            V[k - 1] += V[k]; self.V = np.delete(V, k); self.z = np.delete(z, k); self.u = np.delete(u, k)


def still(a, share):
    """The still drop at a share of the most the rim holds, as a stack."""
    vmax, (v, n, i) = resting(share, a=a)
    r, z, p, vol = CURVES[n]
    zz = np.linspace(0, z[i], 70); V = np.diff(np.interp(zz, z, vol))[::-1]
    return Body((z[i] - zz)[::-1].copy(), np.zeros(70), V, a), vmax


def drip(a, Q, seconds, frames=None, seed=1, share=0.99):
    rng = np.random.default_rng(seed)
    body, vmax = still(a, share); free = []; pearls = []; t = 0.0; got = body.V.sum(); fed = gone = 0.0
    events, breaks, shots, soon, steps, sway = [], [], [], 0.0, 0, 0.0
    while t < seconds:
        thin = min(b.h().min() for b in [body] + free)
        dt = min(2.5e-5, 0.16 * math.sqrt(RHO * max(thin, CUT) ** 3 / SIG))
        if dt < 2e-8 or dt != dt: print("FAILED at %.5f s: step %.1e, rim %.2f mm, %.2f ml/s" % (t, dt, a * 1e3, Q * 1e6), flush=True); break
        sway += -sway * dt / 0.01 + math.sqrt(2 * dt / 0.01) * rng.normal() * 0.05        # the supply wavers by 5 %
        q = Q * (1 + sway); fed += q * dt; t += dt; steps += 1; body.uin = q / math.pi / a ** 2
        if body.z[0] > 1e-4:                                       # the water comes in as even plugs as wide as the rim, at their own speed
            body.V = np.insert(body.V, 0, math.pi * a * a * body.z[0]); body.z = np.insert(body.z, 0, 0.0); body.u = np.insert(body.u, 0, body.uin)
        try:
            for b in [body] + free: b.step(dt); b.tidy()
        except np.linalg.LinAlgError: print("FAILED at", t); break
        for p in pearls: p[1] += G * dt; p[0] += p[1] * dt
        new = []
        for b in [body] + free:                                    # necks that let go
            while len(b.V) > 9:
                h = b.h(); lo = 1 if b.a else 4; k = lo + int(np.argmin(h[lo:-4]))
                if h[k] > CUT: break
                new.append(Body(b.z[k + 1:].copy(), b.u[k + 1:].copy(), b.V[k + 1:].copy()))
                if b is body: breaks.append((t, b.z[k + 1]))
                b.z, b.u, b.V = b.z[:k + 2], b.u[:k + 2], b.V[:k + 1]
        kept = []
        for b in free + new:
            c, uc, v = b.middle()
            if ball(v) < 5e-4 or len(b.V) < 9: pearls.append([c, uc, v, t])     # small ones are round at once
            else: kept.append(b)
        free = sorted(kept, key=lambda b: b.z[0]); i = 0
        while i < len(free):                                       # what meets along the way joins
            up = body if i == 0 else free[i - 1]; b = free[i]; mid = (up.z[-1] + b.z[0]) / 2
            if b.z[0] < up.z[-1] - 5e-5 and mid > up.z[-2] + 1e-5 and mid < b.z[1] - 1e-5:
                mu, mb = up.V[-1], b.V[0]; up.u[-1] = (up.u[-1] * mu + b.u[0] * mb) / (mu + mb); up.z[-1] = mid
                up.z, up.u, up.V = np.concatenate([up.z, b.z[1:]]), np.concatenate([up.u, b.u[1:]]), np.concatenate([up.V, b.V]); free.pop(i)
            else: i += 1
        left = []
        for p in pearls:
            r = float(ball(p[2])); hit = [b for b in [body] + free if t - p[3] > 2e-4 and b.z[0] - r / 2 < p[0] < b.z[-1] + r / 2]
            if not hit: left.append(p); continue
            b = hit[0]; k = int(np.clip(np.searchsorted(b.z, p[0]) - 1, 1 if b.a else 0, len(b.V) - 1)); m = b.V[k] + p[2]
            b.u[k:k + 2] += (p[1] - b.u[k:k + 2]) * p[2] / m; b.V[k] = m
        pearls = left
        if frames and t >= soon:
            soon += frames; shots.append((t, [(b.z.copy(), b.h(), b.u.copy()) for b in [body] + free], [tuple(p) for p in pearls]))
        for b in [b for b in free if b.z[0] > 0.10]:
            c, uc, v = b.middle(); events.append((t, v, uc, (b.z[-1] - b.z[0]) / (2 * b.h().max()))); gone += v; free.remove(b)
        for p in [p for p in pearls if p[0] > 0.10]: events.append((t, p[2], p[1], 1.0)); gone += p[2]; pearls.remove(p)
        if not np.isfinite(body.z).all() or (np.diff(body.z) <= 0).any(): print("FAILED at", t); break
    held = body.V.sum() + math.pi * a * a * body.z[0] + sum(b.V.sum() for b in free) + sum(p[2] for p in pearls)
    return dict(a=a, Q=Q, vmax=vmax, events=events, breaks=breaks, err=(got + fed - held - gone) / (got + fed), steps=steps, shots=shots, t=t, rest=body.V.sum() + math.pi * a * a * body.z[0])


def tell(d):
    ev = np.array(d["events"]).reshape(-1, 4); r = ball(ev[:, 1]) * 1e3; big = r > 1.0
    print("a %.2f mm, %.3f ml/s, %.2f s, %d steps, balance %.1e, most hung %.4f ml, now on the rim %.4f" % (d["a"] * 1e3, d["Q"] * 1e6, d["t"], d["steps"], d["err"], d["vmax"] * 1e6, d["rest"] * 1e6))
    if big.any(): print("  big %d, ml %s, radius mm p10/50/90 %s, m/s at 10 cm %.2f" % (big.sum(), np.round(ev[big, 1][:9] * 1e6, 4), np.round(np.percentile(r[big], [10, 50, 90]), 2), ev[big, 2].mean()))
    print("  small per big %.2f, radius mm %s" % ((~big).sum() / max(1, big.sum()), np.round(np.sort(r[~big])[-12:], 2)))
    L = np.array(d["breaks"]).reshape(-1, 2)
    if len(L): print("  lets go at mm below the rim p10/50/90 %s, at s %s" % (np.round(np.percentile(L[:, 1], [10, 50, 90]) * 1e3, 1), np.round(L[:12, 0], 4)))


def table_one(job):
    a, Q, secs = job; t0 = time.time(); d = drip(a, Q, secs, share=0.995); d.pop("shots"); print("  did %.2f mm %.2f ml/s, %.2f of %.2f s, %d steps in %.0f s" % (a * 1e3, Q * 1e6, d["t"], secs, d["steps"], time.time() - t0), flush=True); return d


def table():
    """Every kind of edge against every flow, four at a time; the table that DRIP_LOOK.md gives."""
    from multiprocessing import Pool
    jobs = [(a * 1e-3, q * 1e-6, min(max(1.0, 6 * 0.07 * a / 2 / q), 0.35 if q < 0.03 else 1.8 if q < 0.6 else 1.0)) for q in (0.02, 0.1, 0.25, 0.5, 0.8, 1.1, 1.5, 2.0, 2.5, 3.2) for a in (1.0, 2.0, 3.0)]
    with Pool(4) as pool: done = list(pool.imap(table_one, jobs, chunksize=1))
    rows = []
    print("a mm | ml/s | big drops a s | median ml, p10-p90 | radius mm | small per big, radius mm | breaks at mm p10/50/90 | left on the rim ml | balance")
    for d in sorted(done, key=lambda d: (d["a"], d["Q"])):
        slow = d["Q"] < 3e-8; from_ = 0 if slow or d["t"] < 0.4 else 0.15
        ev = np.array([e for e in d["events"] if e[0] > from_ + 0.1 * (from_ > 0)]).reshape(-1, 4); r = ball(ev[:, 1]) * 1e3; big = r > 0.45 * (r.max() if len(r) else 1); L = np.array([b for b in d["breaks"] if b[0] > from_]).reshape(-1, 2)
        if not len(ev) or not len(L): print("%.2f | %.2f | none" % (d["a"] * 1e3, d["Q"] * 1e6)); continue
        v = ev[big, 1] * 1e6; q = np.percentile(v, [10, 50, 90]); l = np.percentile(L[:, 1], [10, 50, 90]) * 1e3; span = d["t"] - from_ - 0.1 * (from_ > 0)
        print("%.2f | %.2f | %.1f | %.4f, %.4f-%.4f | %.2f | %.1f, %s | %.0f/%.0f/%.0f | %.4f | %.0e" % (d["a"] * 1e3, d["Q"] * 1e6, big.sum() / span, q[1], q[0], q[2], ball(q[1] * 1e-6) * 1e3, (~big).sum() / big.sum(), "%.2f" % np.median(r[~big]) if (~big).any() else "-", *l, d["rest"] * 1e6, d["err"]), flush=True)
        rows.append([d["a"], d["Q"], big.sum() / span, *q, (~big).sum() / big.sum(), *l, d["rest"]])
    np.save(OUT + "/drip_table.npy", np.array(rows))


# ---------------------------------------------------------------- 3. the water account over a shape
def shape(kind):
    """Blender only: builds the shape, turns it into one closed skin of even cells, and saves what the account needs."""
    import bpy
    from mathutils import Vector
    from mathutils.bvhtree import BVHTree
    new = lambda n, v, f: (lambda m: (m.from_pydata(v, [], f), m)[1])(bpy.data.meshes.new(n))
    parts = []
    def add(me, solid=0.0):
        o = bpy.data.objects.new(me.name, me); bpy.context.scene.collection.objects.link(o)
        if solid: s = o.modifiers.new("s", "SOLIDIFY"); s.thickness = solid; s.offset = -1
        parts.append(o); return o
    def rod(p, q, r, n=48, caps=1.0):                                # a round body between two points, its ends rounded off
        p, q = Vector(p), Vector(q); d = (q - p).normalized(); u = d.orthogonal().normalized(); w = d.cross(u); v, f = [], []
        rings = [(-caps * r * math.cos(t), r * math.sin(t)) for t in np.linspace(0.05, math.pi / 2, 7)]; l = (q - p).length
        rings = rings + [(l - x, y) for x, y in rings[::-1]]
        for x, y in rings: v += [tuple(p + d * x + (u * math.cos(t) + w * math.sin(t)) * y) for t in np.linspace(0, 2 * math.pi, n, False)]
        for i in range(len(rings) - 1): f += [(i * n + j, i * n + (j + 1) % n, (i + 1) * n + (j + 1) % n, (i + 1) * n + j) for j in range(n)]
        f += [tuple(range(n))[::-1], tuple(range((len(rings) - 1) * n, len(rings) * n))]
        return add(new("rod", v, f))
    def block(lo, hi): return add(new("block", [(x, y, z) for x in (lo[0], hi[0]) for y in (lo[1], hi[1]) for z in (lo[2], hi[2])], [(0, 1, 3, 2), (4, 6, 7, 5), (0, 4, 5, 1), (2, 3, 7, 6), (0, 2, 6, 4), (1, 5, 7, 3)]))
    if kind == "wing":                                               # 2.4 m of a swept wing: 40 deg, 1.5 to 1.1 m deep, tip 3 deg low, nose 2 deg up; flap gap, pylon, store
        cell = 0.010; xs = np.linspace(0, 2.4, 41); cs = 0.5 - 0.5 * np.cos(np.linspace(0, math.pi, 60)); v = []; n = len(cs)
        for x in xs:
            chord = 1.5 - 0.4 * x / 2.4
            for side in (1, -1):
                for c in (cs if side == 1 else cs[::-1]):
                    t = 5 * 0.055 * (0.2969 * math.sqrt(c) - 0.126 * c - 0.3516 * c * c + 0.2843 * c ** 3 - 0.1015 * c ** 4); t = max(t * chord, 0.006 if c > 0.5 else 0); camber = 0.015 * chord * 4 * c * (1 - c)
                    if side == 1 and 0.74 < c < 0.765: t -= 0.012    # the gap ahead of the flap
                    y = -(c * chord) - x * math.tan(math.radians(40)); v.append((x, y, 1.6 + camber + side * t + math.tan(math.radians(2)) * (y + 1) - x * math.tan(math.radians(3))))
        m = 2 * n; f = [(i * m + j, i * m + (j + 1) % m, (i + 1) * m + (j + 1) % m, (i + 1) * m + j) for i in range(len(xs) - 1) for j in range(m)] + [tuple(range(m))[::-1], tuple(range((len(xs) - 1) * m, len(xs) * m))]
        add(new("wing", v, f)); block((1.17, -2.25, 1.28), (1.23, -1.45, 1.55)); rod((1.2, -2.7, 1.15), (1.2, -0.7, 1.22), 0.14)
    elif kind == "body":                                             # 3 m of a round fuselage, 2.2 m across; a door set back 3 cm with a sill that stands out; strut and wheel
        cell = 0.018; rod((0, 0, 2.0), (0, 3.0, 1.96), 1.1, 160, 0.15); block((0.8, 0.9, 1.42), (1.10, 2.1, 1.46)); block((0.75, 0.9, 2.55), (1.02, 2.1, 2.58)); rod((0.75, 0.45, 0.5), (0.75, 0.45, 1.2), 0.05); rod((0.62, 0.45, 0.33), (0.88, 0.45, 0.33), 0.33, 64, 0.1)
    else:                                                            # the UH-60 as it is modelled, read only; its cabin shut
        cell = 0.035
        with bpy.data.libraries.load("E:/UH60/blend/uh60.blend") as (a, b): b.objects = list(a.objects)
        for o in b.objects:
            if o is None or o.type != "MESH" or o.get("kit_lod") or o.get("kit_kind") not in ("body", "glass") or o.get("kit_part") == "rotorhub" or o.name.startswith(("cabin", "esss")): continue
            bpy.context.scene.collection.objects.link(o); s = o.modifiers.new("s", "SOLIDIFY"); s.thickness = 0.05; s.offset = -1; parts.append(o)
        rod((0, -9.0, 0.32), (0, -9.02, 0.32), 0.01)
    dg = bpy.context.evaluated_depsgraph_get(); V, F, k = [], [], 0
    for o in parts:
        e = o.evaluated_get(dg).to_mesh(); V += [tuple(o.matrix_world @ v.co) for v in e.vertices]; F += [tuple(i + k for i in p.vertices) for p in e.polygons]; k = len(V)
    one = bpy.data.objects.new("one", new("one", V, F)); bpy.context.scene.collection.objects.link(one)
    r = one.modifiers.new("r", "REMESH"); r.mode = "VOXEL"; r.voxel_size = cell; r.adaptivity = 0; dg = bpy.context.evaluated_depsgraph_get(); e = one.evaluated_get(dg).to_mesh(); e.calc_loop_triangles()
    v = np.array([x.co[:] for x in e.vertices]); n = np.array([x.normal[:] for x in e.vertices]); tri = np.array([t.vertices[:] for t in e.loop_triangles]); quads = [p.vertices[:] for p in e.polygons]
    tree = BVHTree.FromPolygons([tuple(x) for x in v], [tuple(int(i) for i in t) for t in tri]); up, down = Vector((0, 0, 1)), Vector((0, 0, -1)); lift = 1.5 * cell
    open_ = np.array([tree.ray_cast(Vector(p) + Vector(m) * lift * 0.5 + up * 0.002, up)[0] is None for p, m in zip(v, n)])
    below = np.full(len(v), -1)
    for i in np.flatnonzero(n[:, 2] < -0.1):
        hit = tree.ray_cast(Vector(v[i]) + down * lift, down)
        if hit[2] is not None: t = tri[hit[2]]; below[i] = t[np.argmin(((v[t] - np.array(hit[0])) ** 2).sum(1))]
    np.savez_compressed("%s/shape_%s.npz" % (OUT, kind), v=v.astype("f4"), n=n.astype("f4"), tri=tri.astype("i4"), quads=np.array([q for q in quads if len(q) == 4], "i4"), open=open_, below=below, cell=cell)
    print("SHAPE", kind, len(v), "cells of", cell, "m; box", v.min(0).round(2), v.max(0).round(2))


def water(kind, plan, seed=1, dt=0.02):
    """plan: (seconds, mm/h) one after another. Each cell of the skin holds water; what is too much runs to a lower neighbour."""
    import heapq
    d = np.load("%s/shape_%s.npz" % (OUT, kind)); v, nrm, tri, below, cell = d["v"].astype(float), d["n"], d["tri"], d["below"], float(d["cell"]); N = len(v); rng = np.random.default_rng(seed)
    e = np.cross(v[tri[:, 1]] - v[tri[:, 0]], v[tri[:, 2]] - v[tri[:, 0]]) / 2; flat = np.zeros(N); area = np.zeros(N)
    for c in range(3): np.add.at(flat, tri[:, c], e[:, 2] / 3); np.add.at(area, tri[:, c], np.linalg.norm(e, axis=1) / 3)
    catch = np.maximum(flat, 0) * d["open"]
    q = d["quads"]; ij = np.concatenate([tri[:, [0, 1]], tri[:, [1, 2]], tri[:, [2, 0]], q[:, [0, 2]], q[:, [1, 3]]]); ij = np.unique(np.sort(ij, 1), axis=0); ij = np.concatenate([ij, ij[:, ::-1]]); ij = ij[np.argsort(ij[:, 0], kind="stable")]
    deg = np.bincount(ij[:, 0], minlength=N); K = deg.max(); at = np.arange(len(ij)) - np.repeat(np.cumsum(deg) - deg, deg); nb = np.full((N, K), -1); nb[ij[:, 0], at] = ij[:, 1]
    # paint is not even: bumps with slopes of about a degree, from sums of waves 4 to 30 cm long (guess)
    z = v[:, 2].copy()
    for _ in range(24):
        l = np.exp(rng.uniform(np.log(max(0.04, 3 * cell)), np.log(0.3))); k = rng.normal(size=3); k *= 2 * math.pi / l / np.linalg.norm(k); z += 0.0012 * l * np.sin(v @ k + rng.uniform(0, 6.28))
    hang = nrm[:, 2] < -0.25
    dist = np.where(nb >= 0, np.maximum(np.linalg.norm(v[nb] - v[:, None], axis=2), 0.2 * cell), 1.0)
    # hollows on the upper skin fill and run over: the way out found by flooding from everywhere that water can hang and from below
    fill = np.full(N, np.inf); heap = [(z[i], i) for i in np.flatnonzero(hang)]; fill[hang] = z[hang]; parent = np.arange(N); heapq.heapify(heap); nbl = [r[r >= 0].tolist() for r in nb]
    zl = z.tolist(); fl = fill.tolist(); pl = parent.tolist()
    while heap:
        h, i = heapq.heappop(heap)
        if h > fl[i]: continue
        for j in nbl[i]:
            t = max(zl[j], h + 1e-7)
            if t < fl[j] and not hang[j]: fl[j] = t; pl[j] = i; heapq.heappush(heap, (t, j))
    fill = np.array(fl); parent = np.array(pl); fill = np.where(np.isfinite(fill), fill, z)
    slope = np.where(nb >= 0, (fill[:, None] - fill[nb]) / dist, -1.0)
    steep = np.maximum(slope.max(1), 0.003)
    base = np.clip(0.4 * SIG * 0.0065 / (RHO * G * np.maximum(steep, 0.02)), 0, 1e-6)       # Furmidge: what a bead of 6.5 mm keeps
    keep = np.minimum(base, 2e-4 * area) * rng.uniform(0.6, 1.4, N)                         # dry skin holds up to 0.2 mm
    rest = np.minimum(keep, 6e-5 * area)                                                     # and keeps 0.06 mm once it has run
    most = np.where(steep > 0.35, 0.073e-6, 0.105e-6) * rng.uniform(0.75, 1.25, N)           # what hangs at most: at an edge, under a belly (part 1)
    tear = 2 * SIG * 0.94 / (RHO * G * np.maximum(-nrm[:, 2], 0.05)) * cell                 # a rivulet running on underneath holds on until its weight beats both its edges
    slips = hang & (steep > 0.4 * SIG * 0.0065 / (RHO * G * 0.7 * most)); keep[slips] = np.minimum(keep, 0.7 * most)[slips]; rest = np.minimum(rest, keep)      # steep enough underneath: it slips on before it falls
    S = np.zeros(N); wet = np.zeros(N, bool); to = np.full(N, -1); T = 0.0; fell = 0.0; landed = 0.0; onto = 0.0; bins = []; each = 5.0; got = np.zeros(N); rows = []; since = 0.0; Lr = cell; W = 0.005; nu = MU / RHO
    def choose(i):
        s = slope[i] * rng.uniform(0.75, 1.25, (len(i), K)) + np.where(nb[i] >= 0, 0.35 * np.clip(slope[i], 0, 0.6) * wet[nb[i]], 0); s = np.where(slope[i] > 0, s, -1); b = s.argmax(1); j = nb[i, b]
        return np.where(s[np.arange(len(i)), b] > 0, j, np.where(hang[i], -1, parent[i]))
    marks = []; mean_drop = 4e-9
    for secs, mm in plan:
        for _ in range(int(round(secs / dt))):
            if mm > 0: r = rng.poisson(catch * (mm / 3.6e6 * dt / mean_drop)) * mean_drop; S += r; landed += r.sum()
            start = ~wet & (S > keep); i = np.flatnonzero(start)
            if len(i): wet[i] = True; to[i] = choose(i)
            wander = np.flatnonzero(wet & (rng.random(N) < 0.004 * dt))
            if len(wander): to[wander] = choose(wander)
            m = np.where(wet, np.maximum(S - rest, 0), 0); s = np.where(to >= 0, np.maximum((fill - fill[to]) / cell, 0.004), 0)
            grip = 0.4 * SIG * 0.0065 * np.where(wet[to], 0.45, 1.0) / (RHO * G * np.maximum(S, 1e-10))   # under the skin a drop slides only down slopes steeper than this
            stuck = hang & ((s < grip) | (to < 0))
            h = m / (W * Lr); out = np.where(stuck, 0, np.minimum(W * G * s * h ** 3 / (3 * nu) * dt, 0.9 * m)); out[to < 0] = 0
            if cell < 0.014:                                       # hanging drops that touch: the smaller goes into the larger
                k = np.flatnonzero(stuck & (S > 5e-9)); n_ = np.where(nb[k] >= 0, S[nb[k]] * stuck[nb[k]], 0); b = n_.argmax(1); more = n_[np.arange(len(k)), b] > S[k]; k, j = k[more], nb[k, b][more]; g = S[k] * min(1, dt / 0.05); np.subtract.at(S, k, g); np.add.at(S, j, g); out[k] = 0
            mv = out > 0; S -= out; S += np.bincount(to[mv], out[mv], N)
            now = hang & ((s < 0.4 * SIG * 0.0065 * np.where(wet[to], 0.45, 1.0) / (RHO * G * np.maximum(S, 1e-10))) | (to < 0)) & ~(slips & ~wet)      # with what has just come
            f = np.flatnonzero(hang & (S > np.where(now, most, tear)))
            if len(f):
                g = S[f] - 0.2 * most[f]; S[f] -= g; b = below[f]; onto += g[b >= 0].sum(); np.add.at(S, b[b >= 0], g[b >= 0]); got[f[b < 0]] += g[b < 0]; fell += g[b < 0].sum()
            dry = wet & (S < rest * 1.02) & (rng.random(N) < dt / 60); wet[dry] = False
            T += dt; since += dt
            if since >= each - 1e-6 and (len(rows) % 12 == 0): print("  at %.0f s" % T, flush=True)
            if since >= each - 1e-6: rows.append((T, mm, got.sum() / since * 1e6, S.sum() * 1e6, (got > 0).sum(), wet.mean())); bins.append(got.astype("f4")); got = np.zeros(N); since = 0
        marks.append(T)
    err = (landed - fell - S.sum()) / landed
    print("WATER %s: catches %.3f m2, landed %.1f ml, fell %.1f, still on it %.1f (%.3f mm), error %.1e; %.0f%% of the drips strike a part below first" % (kind, catch.sum(), landed * 1e6, fell * 1e6, S.sum() * 1e6, S.sum() / area.sum() * 1e3, err, 100 * onto / (fell + onto)))
    np.savez_compressed("%s/water_%s.npz" % (OUT, kind), v=v.astype("f4"), n=nrm, rows=np.array(rows), bins=np.array(bins), marks=marks, wet=wet, S=S, to=to, area=area, catch=catch, err=err)


def places(kind):
    """What the account shows: places, their shares and spacing, and the answer to the rain."""
    d = np.load("%s/water_%s.npz" % (OUT, kind)); v, rows, bins, marks = d["v"], d["rows"], d["bins"], d["marks"]; t = rows[:, 0]
    print("== %s" % kind)
    print("  time s, rain mm/h, falls ml/s, held ml, cells that dripped in 5 s, share of skin running")
    pick = sorted(set([1, 3, 5, 8, 11, 17, 23] + [int(np.searchsorted(t, m + x)) for m in marks[:-1] for x in (-5, 5, 10, 20, 30, 60, 90, 120, 180, 300, 600)] + [len(t) - 1]))
    for i in pick:
        if i < len(t): print("  %4.0f %3.0f %8.2f %8.0f %5d  %.3f" % tuple(rows[i]))
    for m0, m1 in zip([0] + list(marks[:-1]), marks):
        w = (t > max(m0, m1 - 60)) & (t <= m1 + 1e-6); f = bins[w].sum(0) / (w.sum() * 5) * 1e6; i = np.flatnonzero(f > 0)
        if len(i) < 5: continue
        o = i[np.argsort(-f[i])]; got = []; own = {}                  # cells within 2.5 cm of a stronger one are one place
        P = v[o]; free = np.ones(len(o), bool); q = []
        for a in range(len(o)):
            if not free[a]: continue
            near = free & (((P - P[a]) ** 2).sum(1) < 0.025 ** 2); q.append((f[o[near]].sum(), a)); free &= ~near
        q.sort(reverse=True); fl = np.array([x[0] for x in q]); c = P[[x[1] for x in q]]; cum = np.cumsum(fl) / fl.sum(); D = np.sqrt(((c[:, None] - c[None]) ** 2).sum(2)) + 9 * np.eye(len(c)); busy = fl > 0.01
        print("  last minute before %.0f s at %.0f mm/h: %.1f ml/s from %d places; the strongest 10%% give %.0f%%, 25%% %.0f%%, half %.0f%%; ml/s p10/25/50/75/90/max %s; neighbour of places over 0.01 ml/s p10/50/90 %s cm" % (m1, rows[np.flatnonzero(w)[-1], 1], fl.sum(), len(fl), *[100 * cum[max(0, int(len(fl) * s) - 1)] for s in (0.1, 0.25, 0.5)], np.round([*np.percentile(fl, [10, 25, 50, 75, 90]), fl.max()], 3), np.round(100 * np.percentile(D[busy][:, busy].min(1), [10, 50, 90]), 1) if busy.sum() > 3 else ""))
        for x, p in list(zip(fl, c))[:8]: print("      %.2f ml/s at %s" % (x, p.round(2)))


# ---------------------------------------------------------------- 4. the drops on their way down, and the air
def drag(R, speed):
    """Drag number of a falling water drop: a sphere's, raised as large ones flatten (fits the usual measured final speeds within 5 %)."""
    Re = np.maximum(2 * R * speed / NU_AIR, 1e-3); cd = 24 / Re * (1 + 0.15 * Re ** 0.687) + 0.42 / (1 + 42500 * Re ** -1.16)
    We = AIR * speed ** 2 * 2 * R / SIG; return cd * (1 + 0.09 * We)


def fly(R, U, height=8.0, dt=1 / 960, v0=0.0):
    """Drops let go into air moving sideways at U; those the air tears apart become smaller. Returns z, x, vz, vx at each step."""
    R = np.array(R, float); n = len(R); x = np.zeros((n, 2)); u = np.zeros((n, 2)); u[:, 1] = v0; age = np.zeros(n); out = []; r = R.copy()
    while len(out) < 6000 and (x[:, 1] < height).any():
        w = np.array([U, 0.0]) - u; s = np.linalg.norm(w, axis=1); We = AIR * s * s * 2 * r / SIG
        age += dt * (We > 12); life = 3.0 * 2 * r / np.maximum(s, 0.1) * math.sqrt(RHO / AIR)       # torn within about three of its own times
        torn = age > life; r = np.where(torn, np.minimum(r, 0.6 * 12 * SIG / (2 * AIR * np.maximum(s, 0.1) ** 2)), r); age[torn] = 0
        u += dt * (0.375 * AIR / RHO * (drag(r, s) * s / r)[:, None] * w + [0, G]); x += dt * u; out.append(np.column_stack([x, u, r]))
    return np.array(out)                                             # step, drop, (x, down, ux, udown, radius)


def fall():
    dt = 1 / 960
    print("still air: radius mm | final m/s | speed m/s and seconds after 0.3, 1, 2, 3, 5 m")
    for R in (0.3, 0.5, 1.0, 1.7, 2.0, 2.3, 2.6, 2.9):
        o = fly([R * 1e-3], 0.0, 60.0)[:, 0]; row = [np.searchsorted(o[:, 1], h) for h in (0.3, 1, 2, 3, 5)]
        print("  %.1f | %.1f | %s" % (R, o[-1, 3], "  ".join("%.1f %.2f" % (o[i, 3], i * dt) for i in row)))
    print("wind 2 m/s: carried sideways after 1, 2, 3 m of fall, m (R 0.3, 1.0, 2.6 mm)")
    for R in (0.3, 1.0, 2.6): o = fly([R * 1e-3], 2.0, 3.2)[:, 0]; print("  %.1f | %s" % (R, "  ".join("%.2f" % o[np.searchsorted(o[:, 1], h), 0] for h in (1, 2, 3))))
    print("air at the edge m/s | ml and radius mm that let go (thin edge) | radius mm once torn, 0.1 s | carried back and fallen after 0.05, 0.1, 0.3 s, m | lean")
    for U in (0, 2, 5, 8, 10, 12, 15, 20, 30, 45, 60):
        W = 0.6 * U; V = np.geomspace(1e-13, 0.073e-6, 4000); Rv = ball(V)                    # 0.6: the slower air behind the edge (guess)
        pull = np.hypot(RHO * G * V, 0.5 * AIR * W * W * 0.9 * math.pi * Rv ** 2); hold = RHO * G * 0.073e-6 * np.minimum(1, 2.2 * Rv / ball(0.073e-6))   # small drops sit on a shorter rim
        k = int(np.argmax(pull > hold)) if (pull > hold).any() else len(V) - 1; R = float(ball(0.85 * V[k])); o = fly([R], U, 60.0)[:, 0]; at = [int(s / dt) for s in (0.05, 0.1, 0.3)]
        print("  %2d | %.4f %.2f | %.2f | %s | %.0f deg" % (U, V[k] * 1e6, R * 1e3, o[at[1], 4] * 1e3, "  ".join("%.2f %.2f" % (o[i, 0], o[i, 1]) for i in at), math.degrees(math.atan2(o[at[1], 0], o[at[1], 1]))))
    print("hits the ground: fall m | speed | We | Re | splash number We^.5 Re^.25 | film 0.5 mm: K / limit | crown radius mm at 5, 10, 20 ms | widest spot on dry ground mm | on dry concrete")
    for h in (0.5, 1, 2, 3, 5):
        R = 2.6e-3; o = fly([R], 0, h + 0.1)[:, 0]; s = o[np.searchsorted(o[:, 1], h), 3]; We = RHO * s * s * 2 * R / SIG; Re = RHO * s * 2 * R / MU; Oh = We ** 0.5 / Re; H = 0.5 / 5.2
        crown = [1.3 * 2 * R * 1e3 * ((ms * 1e-3) * s / (2 * R)) ** 0.5 * (2 / 3 / H) ** 0.25 * 0.5 ** 0.5 for ms in (5, 10, 20)]
        print("  %.1f | %.1f | %.0f | %.0f | %.0f | %.0f / %.0f | %s | %.0f" % (h, s, We, Re, We ** 0.5 * Re ** 0.25, We * Oh ** -0.4, 2100 + 5880 * H ** 1.44, " ".join("%.0f" % c for c in crown), 2 * R * 1e3 * We ** 0.25))


def splash(seed=3):
    """What one drip throws up. How many, how large and how fast is a guess (A: 5-20 drops of R 0.1-0.5 mm); how far they get is worked out."""
    rng = np.random.default_rng(seed); dt = 1 / 960
    print("fall m, ground | thrown up: highest cm p50/90 | how far cm p50/90 | in the air s p50/90 | share of the drip's water")
    for h, s in ((1.0, 4.2), (2.0, 5.8), (3.0, 6.8)):
        for ground, up in (("wet", (50, 75)), ("dry, rough", (10, 40))):
            n = 4000; R = np.clip(rng.lognormal(math.log(0.22e-3), 0.45, n), 0.1e-3, 0.6e-3); v = s * rng.uniform(0.2, 0.5, n) * (0.25e-3 / R) ** 0.25; a = np.radians(rng.uniform(*up, n))
            x = np.zeros((n, 2)); u = np.stack([v * np.cos(a), v * np.sin(a)], 1); top = np.zeros(n); land = np.zeros(n); far = np.zeros(n); air = np.ones(n, bool); t = 0
            while air.any() and t < 2:
                w = np.linalg.norm(u, axis=1); u += dt * (-(0.375 * AIR / RHO * drag(R, w) * w / R)[:, None] * u + [0, -G]); x += dt * u; t += dt; top = np.where(air, np.maximum(top, x[:, 1]), top)
                down = air & (x[:, 1] < 0); land[down] = t; far[down] = x[down, 0]; air &= ~down
            print("  %.0f, %s | %.0f / %.0f | %.0f / %.0f | %.2f / %.2f | %.1f %%" % (h, ground, *np.percentile(top, [50, 90]) * 100, *np.percentile(far, [50, 90]) * 100, *np.percentile(land, [50, 90]), 100 * 12 * (R ** 3).mean() / 2.6e-3 ** 3))


# ---------------------------------------------------------------- 5. pictures
LIB = [(1.5, 0.06), (2.5, 0.10), (2.0, 0.18), (1.5, 0.30), (2.5, 0.45), (2.0, 0.70), (2.0, 1.10), (2.5, 2.6)]     # rim mm, ml/s


def library_one(job):
    a, q = job; d = drip(a * 1e-3, q * 1e-6, 1.1, frames=1 / 480, seed=int(a * 10 + q * 100), share=0.97); tell(d)
    return dict(a=a, q=q, t=np.array([s[0] for s in d["shots"]]), shots=[([tuple(x.astype("f4") for x in b) for b in s[1]], s[2]) for s in d["shots"]], events=d["events"])


def library():
    """The drips the pictures show: a second of eight places, as they came out of part 2."""
    import pickle
    from multiprocessing import Pool
    with Pool(4) as pool: pickle.dump(pool.map(library_one, LIB, chunksize=1), open(OUT + "/library.pkl", "wb"))


def falling(events, t, away=0.10, air=0.0):
    """Where the drops that left the close-up part of the run are now: down, sideways, speeds, radius, how stretched (they tremble, slowly calming)."""
    out = []
    for te, v, s, asp in events:
        age = t - te
        if age < 0 or age > 1.4: continue
        R = float(ball(v)); key = (round(R * 1e4), round(s * 5), air)
        if key not in FLOWN: FLOWN[key] = fly([key[0] * 1e-4], air, 60.0, v0=key[1] / 5)[:1400, 0]
        o = FLOWN[key]; i = min(int(age * 960), len(o) - 1); f = math.sqrt(8 * SIG / RHO / R ** 3) / 2 / math.pi
        out.append((away + o[i, 1], o[i, 0], o[i, 3], o[i, 2], float(o[i, 4]), 1 + 0.25 * math.exp(-age * 5 * MU / RHO / R ** 2) * math.sin(6.283 * f * age + te * 977)))
    return out
FLOWN = {}


def picture(names):
    """Blender only. Eight-sided truth: every place hangs its own run of the library on the edge, at its own moment."""
    import bpy, pickle
    from mathutils import Vector
    lib = pickle.load(open(OUT + "/library.pkl", "rb")); rng = np.random.default_rng(11)
    for o in list(bpy.data.objects): bpy.data.objects.remove(o, do_unlink=True)
    sc = bpy.context.scene; sc.render.fps = 60; EDGE = 1.55
    def mat(name, color, rough, metal=0.0, bump=0.0):
        m = bpy.data.materials.new(name); m.use_nodes = True; b = m.node_tree.nodes["Principled BSDF"]; b.inputs["Base Color"].default_value = (*color, 1); b.inputs["Roughness"].default_value = rough; b.inputs["Metallic"].default_value = metal
        if bump:
            n = m.node_tree.nodes.new("ShaderNodeTexNoise"); n.inputs["Scale"].default_value = 9; r = m.node_tree.nodes.new("ShaderNodeMapRange"); r.inputs[3].default_value = rough * 0.4; r.inputs[4].default_value = min(1, rough * 1.6); m.node_tree.links.new(n.outputs[0], r.inputs[0]); m.node_tree.links.new(r.outputs[0], b.inputs["Roughness"])
        return m
    water_ = bpy.data.materials.new("water"); water_.use_nodes = True; nt = water_.node_tree; nt.nodes.clear(); g = nt.nodes.new("ShaderNodeBsdfGlass"); g.inputs["IOR"].default_value = 1.333; g.inputs["Roughness"].default_value = 0; o_ = nt.nodes.new("ShaderNodeOutputMaterial"); nt.links.new(g.outputs[0], o_.inputs[0])
    def box(lo, hi, m, bevel=0.0):
        me = bpy.data.meshes.new("b"); me.from_pydata([(x, y, z) for x in (lo[0], hi[0]) for y in (lo[1], hi[1]) for z in (lo[2], hi[2])], [], [(0, 1, 3, 2), (4, 6, 7, 5), (0, 4, 5, 1), (2, 3, 7, 6), (0, 2, 6, 4), (1, 5, 7, 3)]); ob = bpy.data.objects.new("b", me); sc.collection.objects.link(ob); me.materials.append(m)
        if bevel: e = ob.modifiers.new("e", "BEVEL"); e.width = bevel; e.segments = 3
        return ob
    paint = mat("paint", (0.10, 0.11, 0.115), 0.28, 0, 1); dark = mat("dark", (0.025, 0.028, 0.03), 0.35, 0, 1); ground = mat("ground", (0.09, 0.09, 0.088), 0.22, 0, 1)
    box((-60, -60, -0.2), (60, 60, 0), ground)
    # a wing's rear edge along x, 4 mm thick there, 3 deg up forwards (y > 0), a flap gap, a store below
    def slab(x0, x1):
        me = bpy.data.meshes.new("w"); y = [0, 0.35, 1.2, 1.6]; up = [0.004, 0.035, 0.085, 0.03]; lo = [0, 0.002, 0.0, 0.03]; v = [(x, a, EDGE + (b if s else c)) for x in (x0, x1) for a, b, c in zip(y, up, lo) for s in (0, 1)]
        f = [(2 * i + 1, 2 * i + 3, 2 * i + 11, 2 * i + 9) for i in range(3)] + [(2 * i, 2 * i + 8, 2 * i + 10, 2 * i + 2) for i in range(3)] + [(0, 1, 9, 8), (0, 2, 4, 6, 7, 5, 3, 1), (8, 9, 11, 13, 15, 14, 12, 10)]
        me.from_pydata(v, [], f); me.materials.append(paint); ob = bpy.data.objects.new("w", me); sc.collection.objects.link(ob); e = ob.modifiers.new("e", "BEVEL"); e.width = 0.0015; e.segments = 2
    slab(-3.2, 0.62); slab(0.632, 3.2)
    hull = box((-6, 1.9, 0.5), (6, 4.2, 3.0), dark, 0.5)
    w = bpy.data.worlds.new("w"); sc.world = w; w.use_nodes = True; nt = w.node_tree; bg = nt.nodes["Background"]; tc = nt.nodes.new("ShaderNodeTexCoord"); sp = nt.nodes.new("ShaderNodeSeparateXYZ"); r = nt.nodes.new("ShaderNodeValToRGB"); nt.links.new(tc.outputs["Generated"], sp.inputs[0]); nt.links.new(sp.outputs[2], r.inputs[0]); nt.links.new(r.outputs[0], bg.inputs[0])
    r.color_ramp.elements[0].color = (0.36, 0.39, 0.42, 1); r.color_ramp.elements[1].color = (0.72, 0.76, 0.80, 1); r.color_ramp.elements[1].position = 0.7
    lamp = bpy.data.objects.new("lamp", bpy.data.lights.new("lamp", "SPOT")); sc.collection.objects.link(lamp); lamp.data.energy = 250; lamp.data.spot_size = 1.3; lamp.data.shadow_soft_size = 0.08; lamp.data.color = (1, 0.86, 0.68); lamp.location = (1.3, 1.6, 0.7); lamp.rotation_euler = (Vector((0.2, -0.6, 1.2)) - lamp.location).to_track_quat("-Z", "Y").to_euler()
    # where: uneven places, a few strong ones (shares as the account gives them)
    places_ = []; x = -3.1; order = [0, 2, 1, 0, 3, 1, 0, 4, 2, 0, 1, 5, 0, 3, 1, 2, 6, 0, 1, 0, 2]; k = 0
    while x < 3.1:
        places_.append((x, order[k % len(order)], rng.uniform(0, 0.55), rng.uniform(-0.0006, 0.0006))); k += 1; x += float(np.clip(rng.lognormal(math.log(0.075), 0.7), 0.024, 0.4))
    places_.append((0.626, 7, 0.1, 0.0))
    live = []
    def build(t, blur=True, only=None, air=0.0, n=28):
        for o in live: bpy.data.meshes.remove(o.data)
        live.clear(); V, F, U = [], [], []; count = 0
        c, s = np.cos(np.linspace(0, 2 * math.pi, n, False)), np.sin(np.linspace(0, 2 * math.pi, n, False))
        def turn(x, y, z, rad, uz, ux=0.0):                          # a round body from its outline (top to bottom)
            nonlocal count
            m = len(z); V.append(np.stack([x + rad[:, None] * c, np.broadcast_to(y, (m, 1)) + rad[:, None] * s, np.repeat(z[:, None], n, 1)], 2).reshape(-1, 3)); U.append(np.repeat(np.stack([np.full(m, 0.0), np.full(m, -ux), -uz], 1), n, 0))
            i = np.arange(m - 1)[:, None] * n + np.arange(n); j = np.arange(m - 1)[:, None] * n + (np.arange(n) + 1) % n; F.append(np.stack([i, i + n, j + n, j], 2).reshape(-1, 4) + count); count += m * n
        for px, which, when, py in places_ if only is None else only:
            L = lib[which]; now = when + t; i = int(np.clip(np.searchsorted(L["t"], now), 0, len(L["t"]) - 1)); bodies, pearls = L["shots"][i]; top = EDGE - 0.0005
            for z, h, u in bodies:
                mid = (z[:-1] + z[1:]) / 2; hang = h is bodies[0][1]
                if air > 12: continue                                # nothing hangs there
                zz = np.concatenate([[z[0] - (0.001 if hang else 0)], mid, [z[-1]]]); hh = np.concatenate([[L["a"] * 1e-3 if hang else 1e-6], h, [1e-6]]); uu = np.concatenate([[u[0]], (u[:-1] + u[1:]) / 2, [u[-1]]]); order_ = np.argsort(zz, kind="stable"); turn(px, py, top - zz[order_], hh[order_], uu[order_])
            for z, u, v, _ in pearls: a = np.linspace(0, math.pi, 9); R = float(ball(v)); turn(px, py, top - z + R * np.cos(a), R * np.sin(a) + 1e-7, np.full(9, u))
            for z, back, uz, ux, R, asp in falling(L["events"], now, air=air):
                if z > EDGE: continue
                a = np.linspace(0, math.pi, 13); side = 0.004 * math.sin(px * 991 + uz) * z; turn(px + side, py - back, top - z + R * asp * np.cos(a), R / math.sqrt(asp) * np.sin(a) + 1e-7, np.full(13, uz), ux)
        V_, F_, U_ = np.concatenate(V), np.concatenate(F), np.concatenate(U); me = bpy.data.meshes.new("drops"); me.vertices.add(len(V_)); me.vertices.foreach_set("co", V_.astype("f4").ravel()); me.loops.add(len(F_) * 4); me.loops.foreach_set("vertex_index", F_.ravel().astype("i4")); me.polygons.add(len(F_)); me.polygons.foreach_set("loop_start", np.arange(len(F_), dtype="i4") * 4); me.polygons.foreach_set("use_smooth", np.ones(len(F_), bool)); me.update(calc_edges=True)
        if blur: me.attributes.new("velocity", "FLOAT_VECTOR", "POINT").data.foreach_set("vector", U_.astype("f4").ravel())
        me.materials.append(water_); ob = bpy.data.objects.new("drops", me); sc.collection.objects.link(ob); live.append(ob)
    sc.render.engine = "CYCLES"; sc.cycles.use_denoising = False; sc.cycles.max_bounces = 10; sc.cycles.transmission_bounces = 8; sc.cycles.caustics_refractive = sc.cycles.caustics_reflective = False
    pr = bpy.context.preferences.addons["cycles"].preferences; pr.compute_device_type = "OPTIX"; pr.get_devices()
    for dv in pr.devices: dv.use = dv.type != "CPU"
    sc.cycles.device = "GPU"; sc.render.use_motion_blur = True; sc.render.motion_blur_shutter = 1.0; sc.view_settings.view_transform = "Standard"
    def cam(loc, look, half, size=(960, 540)):                       # half: the angle from the middle to the top; 1080 lines at 60 deg are 0.0612 deg a line
        c = bpy.data.objects.new("c", bpy.data.cameras.new("c")); sc.collection.objects.link(c); c.location = loc; c.rotation_euler = (Vector(look) - Vector(loc)).to_track_quat("-Z", "Y").to_euler(); c.data.sensor_fit = "VERTICAL"; c.data.angle = 2 * math.radians(half); c.data.clip_start = 0.005; sc.camera = c; sc.render.resolution_x, sc.render.resolution_y = size
    def light(kind):
        bg.inputs[1].default_value = 0.004 if kind == "night" else 1.0; sc.view_settings.exposure = 1.2 if kind == "dark" else 0.0; lamp.hide_render = kind != "night"; hull.hide_render = kind == "sky"
    def shoot(name, samples=256):
        sc.cycles.samples = samples; sc.render.image_settings.file_format = "PNG"; sc.render.filepath = "%s/%s.png" % (OUT, name); bpy.ops.render.render(write_still=True); print("SHOT", name, flush=True)
    half = math.degrees(math.atan(0.5 * math.tan(math.radians(30))))
    VIEWS = {"1m": ((0.25, -1.0, 1.42), (0.35, 0, 1.40)), "5m": ((0.4, -5.0, 1.65), (0.4, 0, 0.95)), "10m": ((0.4, -10.0, 1.7), (0.4, 0, 1.0)), "20m": ((0.4, -20.0, 1.8), (0.4, 0, 1.2))}
    for name in names:
        a, b = name.split("_", 1)
        if a in VIEWS:                                               # 1m_sky, 5m_dark, 20m_night, 1m_dark_f0..f5
            kind = b.split("_")[0]; light(kind); f = int(b.split("_f")[1]) if "_f" in b else 0; loc, look = VIEWS[a]
            if kind == "sky": loc = (loc[0], loc[1], 1.0 if a == "1m" else loc[2] - 0.6); look = (look[0], 0, look[2] + (0.12 if a == "1m" else 0.0))
            build(0.2 + f / 60); cam(loc, look, half); shoot(name, 1024 if a == "1m" else 2048)
        elif a == "slow":                                            # slow_dark: one drop letting go, no blur, 14 cm from the eye
            light(b); L = lib[1]; cut = next(i for i, s in enumerate(L["shots"]) if len(s[0]) > 1 or s[1]); files = []
            for j, d_ in enumerate((-60, -24, -10, -4, 0, 2, 4, 8, 14, 22)):
                build(L["t"][max(0, cut + int(d_ * 0.48))], False, [(0.0, 1, 0.0, 0.0)], n=64); cam((0.0, -0.14, EDGE - 0.011), (0, 0, EDGE - 0.011), 5.6, (240, 540)); shoot("slow_%d" % j, 256); files.append("%s/slow_%d.png" % (OUT, j))
            strip = np.concatenate([np.array(bpy.data.images.load(q).pixels[:], "f4").reshape(540, 240, 4) for q in files], 1); im = bpy.data.images.new("strip", strip.shape[1], 540); im.pixels.foreach_set(strip.ravel()); im.filepath_raw = "%s/slow_%s.png" % (OUT, b); im.file_format = "PNG"; im.save(); [os.remove(q) for q in files]
        elif a == "air":                                             # air_5: the same edge in moving air, from the side
            light("dark"); hull.hide_render = False; build(0.2, True, air=float(b)); cam((-3.9, -1.6, 1.45), (0.4, -0.45, 1.25), half); shoot(name, 1024)
        elif a == "see":                                             # see_dark: how much of the picture behind the drops changes, by distance
            light(b)
            for dist in (1, 2, 5, 10, 20):
                cam((0.4, -dist, 1.2), (0.4, 0, 1.0), math.degrees(math.atan(120 / 540 * math.tan(math.radians(30)))), (480, 240)); px = []
                for full in (True, False):
                    build(0.2) if full else [setattr(o, "hide_render", True) for o in live]; sc.cycles.samples = 4096; sc.render.image_settings.file_format = "OPEN_EXR"; sc.render.filepath = OUT + "/see.exr"; bpy.ops.render.render(write_still=True); im = bpy.data.images.load(OUT + "/see.exr", check_existing=False); px.append(np.array(im.pixels[:]).reshape(240, 480, 4)[:, :, :3].mean(2)); bpy.data.images.remove(im)
                rows_ = np.arange(240); zz = 1.2 + ((rows_ + 0.5) / 120 - 1) * 120 / 540 * math.tan(math.radians(30)) * dist - 0.2 * 0; keep = (zz < EDGE - 0.12) & (zz > 0.25); df = (px[0] - px[1])[keep]; base_ = px[1][keep]; rel = df / base_; hit = np.abs(rel) > 0.05
                print("SEE %s %d m: changed over 5%%: %.2f%% of the picture, change there p50 %+.3f, p5 %+.3f, p95 %+.3f, p99.5 of all %+.3f; mean over all %+.4f; behind %.3f" % (b, dist, 100 * hit.mean(), *(np.percentile(rel[hit], [50, 5, 95]) if hit.any() else (0, 0, 0)), np.percentile(np.abs(rel), 99.5), rel.mean(), base_.mean()), flush=True)
            os.remove(OUT + "/see.exr")


if __name__ == "__main__":
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    if args[0] == "pendant": pendant(); outlines()
    if args[0] == "table": table()
    if args[0] == "shape": shape(args[1])
    if args[0] == "water": water(args[1], [tuple(float(x) for x in a.split("@")) for a in args[2:]], dt=0.04 if args[1] == "uh60" else 0.02); places(args[1])
    if args[0] == "fall": fall(); splash()
    if args[0] == "library": library()
    if args[0] == "picture": picture(args[1:])
    if args[0] == "drip":
        t0 = time.time(); tell(drip(float(args[1]) * 1e-3, float(args[2]) * 1e-6, float(args[3]))); print("  %.0f s to work out" % (time.time() - t0))
