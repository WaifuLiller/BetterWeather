# Rain and a turning helicopter rotor: the reference for Canopy Rain's rotor effects. Results and formulas: ROTOR_LOOK.md.
#
#   Numbers (numpy, one thread; Blender's own python has it):
#     python rotor_sim.py wake <out dir>      the air: rings of vorticity shed by the blade tips, moving one another (hover, free and over ground)
#     python rotor_sim.py fit <out dir>       the short formula the game uses, held against that and against measured values
#     python rotor_sim.py rain <out dir>      drops falling through it: bent paths, how dense, how fast, how many the blades hit
#     python rotor_sim.py fling <out dir>     water leaving the blades: break-up, how far it carries, how much of it could be seen
#     python rotor_sim.py spray <out dir>     what the outwash lifts off wet tarmac
#   Pictures (Blender, Cycles on the graphics card, 1/60 s shutter):
#     blender --background --factory-startup --python rotor_sim.py -- render <out dir> <side|near|cockpit|ground> [still]
#     still: the rotor turns but moves no air, to compare. ROTOR_BODY: a helicopter to put under it (vertices as written by the export in ROTOR_LOOK.md)
#
# Metres, seconds, kilograms. z is up; the rotor's hub is at the origin, or h above the ground.
import json, math, os, sys
os.environ.setdefault("OPENBLAS_NUM_THREADS", "1")
import numpy as np

RHO, G = 1.225, 9.81
UH60 = dict(name="UH-60L", R=8.18, blades=4, rpm=258.0, mass=9000.0, chord=0.527)
SMALL = dict(name="small (MH-6)", R=4.17, blades=6, rpm=477.0, mass=1600.0, chord=0.17)


def hover(q):
    T = q["mass"] * G; A = math.pi * q["R"] ** 2; om = q["rpm"] * math.pi / 30
    vh = math.sqrt(T / (2 * RHO * A))
    return dict(T=T, A=A, om=om, vh=vh, tip=om * q["R"], load=T / A, gamma=2 * T / (RHO * q["blades"] * om * q["R"] ** 2), every=2 * math.pi / om / q["blades"])


# ---- the air: rings
def ellip(m):
    a = np.ones_like(m); b = np.sqrt(1 - m); c = np.sqrt(m); s = 0.5 * c * c; p = 0.5
    for _ in range(7):
        a, b, c = (a + b) / 2, np.sqrt(a * b), (a - b) / 2; p *= 2; s = s + p * c * c
    K = np.pi / (2 * a); return K, K * (1 - s)


def ring(r, z, a, za, g, core):
    # What rings (radius a, height za, circulation g, down through the middle) do at (r, z): radial and upward speed.
    dz = z - za; c2 = core * core
    A2 = a * a + r * r + dz * dz - 2 * a * r + c2; B2 = a * a + r * r + dz * dz + 2 * a * r + c2; B = np.sqrt(B2)
    m = np.clip(4 * a * r / B2, 0, 1 - 1e-12); K, E = ellip(m); f = g / (2 * np.pi)
    vz = -f / B * (K + (a * a - r * r - dz * dz - c2) / A2 * E)
    vr = -f * dz / (np.maximum(r, 1e-6) * B) * (-K + (a * a + r * r + dz * dz + c2) / A2 * E)
    return np.where(r < 1e-5, 0, vr), vz


def wake(q, high, turns=90, keep=9.0):
    # high: the disc's height above the ground (m), None: free air. Mean speeds over the last third, on a grid, in units of vh and R.
    h = hover(q); R = q["R"]; dt = h["every"]; ground = None if high is None else -high
    a = np.zeros(0); z = np.zeros(0); age = np.zeros(0); g = h["gamma"]
    x = np.linspace(0.02, 4.0, 90); y = np.linspace(-(high / R if high else 5.0) + 0.0, 1.5, 100)
    X, Y = np.meshgrid(x * R, y * R); sr = np.zeros_like(X); sz = np.zeros_like(X); n = 0
    steps = int(turns * q["blades"]); core0 = 0.06 * R

    def speed(r, zz, a, z, age):
        core = np.sqrt(core0 ** 2 + 4 * 0.02 * R * h["vh"] * 0.05 * age)      # eddies thicken it with age
        vr = np.zeros_like(r); vz = np.zeros_like(r)
        for sgn in ((1,) if ground is None else (1, -1)):
            za = z if sgn > 0 else 2 * ground - z
            u, w = ring(r[..., None], zz[..., None], a, za, sgn * g, core); vr += u.sum(-1); vz += w.sum(-1)
        if ground is None and len(a) > 40:                  # what lies below the last ring kept: more of the same, out to far away
            deep = z.min(); aa = np.median(a[:20]); gap = 2 * h["vh"] * dt; far = deep - gap * np.array([1, 2, 4, 8, 16, 32, 64, 128]) * 3
            wide = np.diff(np.concatenate([[deep], far])) * -1; u, w = ring(r[..., None], zz[..., None], aa, far, g * wide / gap, 0.3 * R); vr += u.sum(-1); vz += w.sum(-1)
        return vr, vz

    for s in range(steps):
        a = np.append(a, R * 0.985); z = np.append(z, 0.0); age = np.append(age, 0.0)
        u, w = speed(a, z, a, z, age)
        a2, z2 = a + u * dt, z + w * dt
        if ground is not None: z2 = np.maximum(z2, ground + 0.02 * R)
        u2, w2 = speed(a2, z2, a2, z2, age)
        a = a + (u + u2) / 2 * dt; z = z + (w + w2) / 2 * dt; age += dt
        if ground is not None: z = np.maximum(z, ground + 0.02 * R)
        ok = (z > -keep * R) & (a < 5.5 * R); a, z, age = a[ok], z[ok], age[ok]
        if s > steps * 2 // 3 and s % 3 == 0:
            u, w = speed(X, Y, a, z, age); sr += u; sz += w; n += 1
    return dict(x=x, y=y, vr=sr / n / h["vh"], vz=sz / n / h["vh"], rings=np.stack([a, z]) / R)


# ---- the same, as the game has it (RotorWash.cs): all in units of R and vh. r, d: out from the shaft and down from the disc; high: disc over ground
def smooth(a, b, x):
    t = np.clip((x - a) / (b - a), 0, 1); return t * t * (3 - 2 * t)


def formula(r, d, high):
    r = np.abs(r); s = d / np.sqrt(1 + d * d); over = np.maximum(-d, 0); deep = np.maximum(d, 0)
    axial = np.where(d > 0, 1 + 0.75 * s, 1 + s)                       # speeds up below the disc (measured: not to the full 2)
    wide = np.where(d > 0, (1 + 0.04 * np.maximum(d - 1, 0)) / np.sqrt(axial), 1 + 0.8 * np.minimum(over, 2))      # so the stream narrows, then mixes
    if high is None: near, up = 1.0, 1e3
    else:
        up = np.maximum(high - d, 0); u = up / (0.19 + 0.23 * min(high, 1.0)); near = u * u / (u * u + 0.6)
        wide = wide * (1 + 0.35 / (1 + 25 * up * up))                   # and spreads over the ground
    x = r / wide; edge = 0.09 + 0.05 * deep + 0.4 * np.minimum(over, 1.5) + (0 if high is None else 0.25 / (1 + 25 * up * up))
    edge = np.minimum(edge, 0.7)
    shape = (0.62 + 0.62 * np.minimum(x, 1.0)) * (1 - smooth(1 - edge, 1 + edge, x))      # least at the hub, most at 0.8 R, as measured
    q = np.maximum(d - 5, 0) / 6
    vz = -axial * shape * near / (1 + q * q)
    n = (r - 0.95) / 0.45; k = 1 + 2.2 * np.abs(d)
    vr = -0.55 * np.minimum(r, 1) / ((1 + n * n) * k * k)               # drawn in round the edge of the disc
    if high is not None:
        f = max(high - 1.5, 0) / 5
        force = 1.75 / (1 + f * f) * smooth(0.0, 0.35, high)
        reach = np.where(r < 1.45, smooth(0.0, 1.45, r), 1.45 / np.maximum(r, 1.45))
        half = 0.16 + 0.10 * np.maximum(r - 1.3, 0) + 0.25 * np.maximum(1.0 - r, 0)
        y = up / half; k = np.maximum(y - 0.35, 0) / 0.65; l = np.minimum(y / 0.35, 1) - 1
        vr = vr * near + force * reach * (1 - 0.45 * l * l) / (1 + 0.414 * k * k) ** 2
    return vr, vz


def do_wake(out):
    keep = {}
    for name, h in (("free", None), ("2.0", 2.0), ("1.0", 1.0), ("0.5", 0.5)):
        q = UH60; w = wake(q, None if h is None else h * q["R"]); np.savez_compressed(f"{out}/wake_{name}.npz", **w)
        i = np.argmin(abs(w["y"])); inside = w["x"] < 0.98; x = w["x"]
        mean = -(w["vz"][i][inside] * x[inside]).sum() / x[inside].sum()
        k = np.unravel_index(np.argmax(w["vr"]), w["vr"].shape)
        keep[name] = dict(mean_at_disc=round(float(mean), 3), most_down=round(float(-w["vz"].min()), 2), most_out=round(float(w["vr"].max()), 2), out_at_r=round(float(x[k[1]]), 2), out_over_ground=round(float(w["y"][k[0]] - w["y"][0]), 3))
        print(name, keep[name])
    for q in (UH60, SMALL):
        h = hover(q); print(q["name"], {k: round(v, 2) for k, v in h.items()}); keep[q["name"]] = h
    json.dump(keep, open(f"{out}/wake.json", "w"), indent=1)


def do_fit(out):
    for name, h in (("free", None), ("2.0", 2.0), ("1.0", 1.0), ("0.5", 0.5)):
        w = np.load(f"{out}/wake_{name}.npz"); X, Y = np.meshgrid(w["x"], w["y"]); vr, vz = formula(X, -Y, h)
        near = X < 2.6
        e = np.hypot(vr - w["vr"], vz - w["vz"])[near]
        print(name, "rms", round(float(np.sqrt((e ** 2).mean())), 2), "of", round(float(np.sqrt((np.hypot(w["vr"], w["vz"])[near] ** 2).mean())), 2))
        for y0 in ([1.0, 0.5, 0.0, -0.5, -1, -2, -4] if h is None else [0.5, 0, -h * 0.5, -h + 0.25, -h + 0.08]):
            i = np.argmin(abs(w["y"] - y0)); c = [np.argmin(abs(w["x"] - x)) for x in (0.1, 0.5, 0.8, 1.0, 1.3, 1.8, 2.5)]
            print(f"  y {y0:5.2f}  down ring", *(f"{-w['vz'][i, j]:5.2f}" for j in c), " form", *(f"{-vz[i, j]:5.2f}" for j in c))
            print(f"           out  ring", *(f"{w['vr'][i, j]:5.2f}" for j in c), " form", *(f"{vr[i, j]:5.2f}" for j in c))


# ---- drops
def terminal(mm):                                                        # Atlas and others, as the mod has it (over 0.3 mm)
    return np.maximum(9.65 - 10.3 * np.exp(-0.6 * mm), 3.8 * mm)


def drag(v, vt):                                                         # acceleration by the air: v is the drop's speed through it
    k = np.sqrt((v ** 2).sum(-1, keepdims=True)); return -G * k * v / vt[:, None] ** 2


def sizes(n, mmh, least, rng):                                           # Marshall and Palmer, by how many land: number x speed
    L = 4.1 * mmh ** -0.21; d = least + rng.exponential(1 / L, 4 * n); d = d[d < 6]; v = terminal(d); keep = rng.random(len(d)) < v / 9.7
    return d[keep][:n]


def fly(q, high, n=16000, mmh=50, seed=1):
    # Rain over a rotor in the hover: a round world 4 R wide, drops landing evenly on its top, 1.8 R over the disc. What it is like in the steady state.
    h = hover(q); R = q["R"]; rng = np.random.default_rng(seed); top = 1.8 * R; ground = -high * R
    d = sizes(n, mmh, 0.5, rng); n = len(d); vt = terminal(d); r = 4 * R * np.sqrt(rng.random(n)); z = np.full(n, top); v = np.stack([np.zeros(n), -vt], 1)
    dt = 0.01; nr, nz = 32, 40; count = np.zeros((nz, nr)); vz = np.zeros((nz, nr)); vr = np.zeros((nz, nr)); hit = np.zeros(n, bool); passed = np.zeros(n, bool)
    live = np.ones(n, bool); at = np.zeros(n)
    for _ in range(int(15 / dt)):
        i = np.flatnonzero(live)
        if len(i) == 0: break
        a, w = formula(r[i] / R, -z[i] / R, high); air = np.stack([a, w], 1) * h["vh"]
        rel = v[i] - air; k = np.sqrt((rel ** 2).sum(1)); f = G * k / vt[i] ** 2
        v[i] = (v[i] + dt * (np.array([0, -G]) + f[:, None] * air)) / (1 + dt * f)[:, None]
        before = z[i].copy(); r[i] = np.abs(r[i] + v[i, 0] * dt); z[i] += v[i, 1] * dt
        gone = (before > 0) & (z[i] <= 0) & (r[i] < R)
        j = i[gone]; passed[j] = True                                     # a blade comes by every h.every: it sweeps up what is in its height
        tall = 0.095 * q["chord"] * 1.6                                   # section 9.5 % thick, set a few degrees up
        hit[j] = rng.random(len(j)) < tall / (np.abs(v[j, 1]) * h["every"])
        b = np.clip(((z[i] - ground) / (top - ground) * nz).astype(int), 0, nz - 1); c = np.clip((r[i] / (4 * R) * nr).astype(int), 0, nr - 1)
        np.add.at(count, (b, c), 1); np.add.at(vz, (b, c), v[i, 1]); np.add.at(vr, (b, c), v[i, 0])
        live[i] = (z[i] > ground) & (r[i] < 4 * R)
    ring = np.pi * ((np.arange(1, nr + 1)) ** 2 - np.arange(nr) ** 2)
    even = n / (4 * R) ** 2 / np.pi * (4 * R / nr) ** 2 * ring / vt.mean() * ((top - ground) / nz) / dt * 1.0
    even = even * (vt.mean() * (1 / vt).mean())                           # drops there in still air
    return dict(dense=count / even, vz=vz / np.maximum(count, 1), vr=vr / np.maximum(count, 1), hit=float(hit[passed].mean()), into=float(passed.sum() / n * 16), top=top, ground=ground, R=R)


def do_rain(out):
    res = {}
    for q in (UH60, SMALL):
        for high in (3.0, 1.0, 0.6):
            f = fly(q, high); nz, nr = f["dense"].shape; row = lambda z: int(np.clip((z - f["ground"]) / (f["top"] - f["ground"]) * nz, 0, nz - 1)); col = lambda r: int(min(r * nr / 4, nr - 1))
            e = dict(blades_hit=round(f["hit"], 3), rain_through_disc=round(f["into"], 2))
            for what, z, r in (("under the hub", -0.3 * q["R"], 0.35), ("under the tips", -0.3 * q["R"], 0.75), ("eye level, 1.5 m, at 0.5 R", f["ground"] + 1.5, 0.5), ("1.5 m up at 1.2 R", f["ground"] + 1.5, 1.2), ("1.5 m up at 2 R", f["ground"] + 1.5, 2.0), ("at 3 R", f["ground"] + 1.5, 3.0)):
                a, b = row(z), col(r); e[what] = dict(dense=round(float(f["dense"][a, b]), 2), down=round(float(-f["vz"][a, b]), 1), out=round(float(f["vr"][a, b]), 1), lean=round(math.degrees(math.atan2(f["vr"][a, b], -f["vz"][a, b])), 0))
            res[f"{q['name']} {high}R"] = e; print(q["name"], high, "R:", json.dumps(e))
    json.dump(res, open(f"{out}/rain.json", "w"), indent=1)


def stable(v):  return 12 * 0.0728 / (RHO * v * v) * 1000                # mm: the largest that holds together at v (We 12)


def do_fling(out):
    # A drop let go by the tip, level, at the tip's speed; the air stands still but for the rotor's own.
    res = {}
    for q in (UH60, SMALL):
        h = hover(q)
        for part in (0.05, 0.1, 0.15, 0.25, 0.4, 0.7, 1.0):
            tip = part * h["tip"]; mm = float(np.clip(stable(tip), 0.05, 3.0)); x = np.array([0.0, 0.0]); v = np.array([tip, 0.0]); t = 0
            path = []
            while x[1] > -5 and t < 4:
                air = np.array([0.0, 0.0]); k = max(float(np.hypot(*(v - air))), 0.05); re = max(k * mm / 1000 / 1.5e-5, 0.1); cd = 24 / re * (1 + 0.15 * re ** 0.687) + 0.42 / (1 + 42500 * re ** -1.16)
                f = 0.75 * RHO / 998 * cd * k / (mm / 1000); v = (v + 0.002 * (np.array([0, -G]) + f * air)) / (1 + 0.002 * f); x = x + v * 0.002; t += 0.002; path.append(x.copy())
            path = np.array(path); far = path[-1, 0]; half = path[np.argmin(abs(path[:, 0] - far / 2))]
            e = dict(tip=round(tip, 0), mm=round(mm, 2), carries=round(float(far), 1), half_way_down=round(float(-half[1]), 2)); res[f"{q['name']} {part}"] = e; print(q["name"], f"{part:4.2f} of full speed", e)
        # How much of it could be seen in full flight: the water the blades catch, as fine drops on the rim of the stream.
        litres = 50 / 3600 * h["A"] * 1.3 * 0.06; mm = 0.12; area = litres / 1000 * 1.5 * 2 / (mm / 1000)      # shadow, both ways light is lost
        sheet = 2 * math.pi * q["R"] * 0.9 * h["vh"] * 1.3
        print(q["name"], f"blades catch {litres:.2f} l/s at 50 mm/h; as {mm} mm drops they dim {area:.2f} m2/s over {sheet:.0f} m2/s of rim: {area / sheet * 100:.2f} % through, about {area / sheet * 6 * 100:.1f} % along the edge")
        # Tip vortex: the cold in its middle.
        for V in (0.22, 0.3, 0.44):
            v = V * h["tip"]; dp = 0.87 * RHO * v * v; print(f"   core turning at {V:.2f} of the tip's speed ({v:.0f} m/s): {dp / 1000:.1f} kPa less, {288 * 0.286 * dp / 101325:.1f} K colder")


def do_spray(out):
    # Drops torn off a water film by the outwash and what becomes of them.
    rng = np.random.default_rng(3); res = {}
    for q in (UH60, SMALL):
        h = hover(q); R = q["R"]
        for high in (0.4, 0.7, 1.0, 1.5, 2.5):
            rr = np.linspace(0.05, 4, 80); a, _ = formula(rr, np.full(80, high - 0.03), high); u = a * h["vh"]; tears = rr[u > 13]
            if len(tears) == 0: print(q["name"], high, "most", round(float(u.max()), 1), "m/s: nothing torn off"); continue
            n = 4000; w = np.interp(rng.random(n), np.cumsum((np.maximum(u - 13, 0) ** 1.5) * rr) / ((np.maximum(u - 13, 0) ** 1.5) * rr).sum(), rr) * R
            mm = rng.uniform(0.15, 1.0, n); vt = terminal(mm); r = w.copy(); z = np.full(n, 0.03); v = np.stack([np.interp(r / R, rr, u) * 0.2, rng.exponential(1.6, n) + 0.4], 1); live = np.ones(n, bool); most = np.zeros(n); t = 0; hist = np.zeros((30, 40))
            stir = rng.standard_normal((n, 2))
            while live.any() and t < 3:
                a, b = formula(r / R, high - z / R, high); stir += -stir * 0.01 / 0.12 + rng.standard_normal((n, 2)) * math.sqrt(2 * 0.01 / 0.12)
                air = np.stack([a, b], 1) * h["vh"]; air = air + stir * (0.16 * np.abs(air[:, :1])) * np.array([1, 0.6])        # the eddies in it
                rel = v - air; k = np.sqrt((rel ** 2).sum(1)); f = G * k / vt ** 2; v = (v + 0.01 * (np.array([0, -G]) + f[:, None] * air)) / (1 + 0.01 * f)[:, None]
                r = np.where(live, r + v[:, 0] * 0.01, r); z = np.where(live, z + v[:, 1] * 0.01, z); most = np.maximum(most, z); live &= z > 0; t += 0.01
                np.add.at(hist, (np.clip((z[live] / 0.25).astype(int), 0, 29), np.clip((r[live] / R * 8).astype(int), 0, 39)), 1)
            e = dict(torn_from=round(float(tears[0]), 2), to=round(float(tears[-1]), 2), wind=round(float(u.max()), 1), carried=round(float(np.median(r - w)), 1), high_half=round(float(np.median(most)), 2), high_tenth=round(float(np.quantile(most, 0.9)), 2))
            col = hist.sum(0); zz = (np.arange(30) + 0.5) * 0.25; e["mean_height_by_r"] = {round((k + 0.5) / 8, 2): round(float((hist[:, k] * zz).sum() / col[k]), 2) for k in range(6, 32, 4) if col[k] > 50}
            res[f"{q['name']} {high}R"] = e; print(q["name"], high, "R", e)
    json.dump(res, open(f"{out}/spray.json", "w"), indent=1)


def bend(p, vt, q, high, steps=16):
    # The game's way (RotorBend): each drop's place in still air, followed from above the disc through the rotor's air. p: z up, 0 the ground.
    R = q["R"]; vh = hover(q)["vh"]; H = high * R; since = np.clip((H + 1.3 * R - p[:, 2]) / vt, 0, 12); dt = since / steps
    p = p.copy(); p[:, 2] += vt * since; w = np.zeros_like(p); w[:, 2] = -vt
    for _ in range(steps):
        r = np.hypot(p[:, 0], p[:, 1]); a, b = formula(r / R, (H - p[:, 2]) / R, high); cut = (1 - smooth(4, 5.5, r / R)) * vh
        air = np.stack([p[:, 0] / np.maximum(r, 1e-3) * a * cut, p[:, 1] / np.maximum(r, 1e-3) * a * cut, b * cut], 1)
        f = G * np.sqrt(((w - air) ** 2).sum(1)) / vt ** 2 * dt
        w = (w + np.stack([0 * f, 0 * f, -G * dt], 1) + f[:, None] * air) / (1 + f)[:, None]; p += w * dt[:, None]
    return p, w


def do_render(out, view, still=False):
    import bpy, struct
    from mathutils import Vector
    rng = np.random.default_rng(4); q = UH60; lift = dict(side=3.0, near=3.0, cockpit=5.0, ground=0.0)[view]; high = (lift + 3.3) / q["R"]
    eye, to, fov = dict(side=((20, 28, 2.0), (0, 0, 3.6), 78), near=((10, 13, 1.7), (0, 0, 4.0), 90), cockpit=((0.52, 2.62, 1.72 + lift), (0.52, 12.62, 0.52 + lift), 100), ground=((26, 34, 2.2), (0, 0, 2.5), 70))[view]
    eye, to = np.array(eye, float), np.array(to, float); look = (to - eye) / np.linalg.norm(to - eye); right = np.cross(look, [0, 0, 1]); right /= np.linalg.norm(right); up = np.cross(right, look); half = math.tan(math.radians(fov / 2))
    bpy.ops.wm.read_factory_settings(use_empty=True); sc = bpy.context.scene

    def paint(name, colour, rough, refract=False):
        m = bpy.data.materials.new(name); m.use_nodes = True; n = m.node_tree.nodes; b = n["Principled BSDF"]; b.inputs["Base Color"].default_value = (*colour, 1); b.inputs["Roughness"].default_value = rough; b.inputs["IOR"].default_value = 1.333
        if refract: b.inputs["Transmission Weight"].default_value = 1
        return m

    def mesh(name, v, f, mat):
        me = bpy.data.meshes.new(name); me.from_pydata(v, [], f); me.materials.append(mat); o = bpy.data.objects.new(name, me); sc.collection.objects.link(o); return o

    def points(name, p, v, rad, mat):
        pc = bpy.data.pointclouds.new(name); pc.resize(len(p)); at = pc.attributes
        (at.get("position") or at.new("position", "FLOAT_VECTOR", "POINT")).data.foreach_set("vector", p.astype("f4").ravel())
        (at.get("radius") or at.new("radius", "FLOAT", "POINT")).data.foreach_set("value", rad.astype("f4"))
        at.new("velocity", "FLOAT_VECTOR", "POINT").data.foreach_set("vector", v.astype("f4").ravel())
        pc.materials.append(mat); sc.collection.objects.link(bpy.data.objects.new(name, pc))

    water = paint("water", (1, 1, 1), 0.0, True)
    # Rain of 50 mm/h at its real sizes and numbers (Marshall and Palmer), those of 1.5 mm and up; beyond 18 m 2.2 mm and up.
    lam, n0 = 4.1 * 50 ** -0.21, 8000.0; P, W, D = [], [], []
    for near, far, least in ((0.6, 18.0, 1.5), (18.0, 46.0, 2.2)):
        reach = np.array([far + 9.0, far + 9.0, 0]); low, top = -7.0, min(far, 22.0) + eye[2] + 14.0
        many = int(n0 / lam * math.exp(-lam * least) * 4 * reach[0] * reach[1] * (top - low)); made = 0
        while made < many:
            n = min(1500000, many - made); made += n
            p = np.stack([eye[0] + rng.uniform(-1, 1, n) * reach[0], eye[1] + rng.uniform(-1, 1, n) * reach[1], rng.uniform(low, top, n)], 1)
            c = p - eye; ahead = c @ look; keep = (ahead > near - 9) & (abs(c @ right) < half * np.maximum(ahead, 0) + 10) & (abs(c @ up) < half * 0.5625 * np.maximum(ahead, 0) + 12); p = p[keep]
            mm = np.minimum(least + rng.exponential(1 / lam, len(p)), 6.0); vt = terminal(mm)
            v = np.stack([0 * vt, 0 * vt, -vt], 1)
            if not still: p, v = bend(p, vt, q, high)
            c = p - eye; ahead = c @ look; keep = (p[:, 2] > 0) & (ahead > near) & (ahead < far) & (abs(c @ right) < half * ahead * 1.05 + 0.3) & (abs(c @ up) < half * 0.5625 * ahead * 1.05 + 0.4)
            if view == "cockpit": keep &= ~((abs(p[:, 0]) < 1.3) & (p[:, 1] < 5.1) & (p[:, 2] < lift + 2.7))
            P.append(p[keep]); W.append(v[keep]); D.append(mm[keep])
    P, W, D = np.concatenate(P), np.concatenate(W), np.concatenate(D); points("rain", P, W, D * 0.0005, water); print("drops", len(P))
    if not still:
        # Spray: half of what rains on the ring the outwash scours, in the air for a third of a second (a guess); drops drawn 4 times their size, a sixteenth of the number.
        h = hover(q); R = q["R"]; ring_ = math.pi * (4.2 - 0.8) * R * R; n = min(int(ring_ * 50 / 3600 * 0.5 * 0.33 * 1e6 / (math.pi / 6 * 0.5 ** 3) / 16), 2500000)
        gust = rng.random((24, 2)) * [2 * math.pi, 1]; k = rng.integers(0, 24, n); turn = gust[k, 0] + rng.normal(0, 0.16, n); r = R * np.clip(1.0 + 1.6 * (gust[k, 1] * 0.6 + rng.random(n) * 0.4) + rng.normal(0, 0.1, n), 0.9, 3.4)
        z = rng.exponential(0.12 + 0.12 * np.maximum(r / R - 1, 0)) + 0.01; a, _ = formula(r / R, high - z / R, high); u = a * h["vh"] * 0.8; mm = rng.uniform(0.25, 0.8, n)
        points("spray", np.stack([np.cos(turn) * r, np.sin(turn) * r, z], 1), np.stack([np.cos(turn) * u, np.sin(turn) * u, rng.normal(0, 1.2, n)], 1), mm * 0.002, water); print("spray", n)

    G2 = 1500.0; tar = paint("tarmac", (0.045, 0.045, 0.045), 0.25); nt = tar.node_tree; tex = nt.nodes.new("ShaderNodeTexNoise"); tex.inputs["Scale"].default_value = 900.0; ramp = nt.nodes.new("ShaderNodeMapRange"); ramp.inputs["To Min"].default_value = 0.12; ramp.inputs["To Max"].default_value = 0.5
    nt.links.new(tex.outputs["Fac"], ramp.inputs["Value"]); nt.links.new(ramp.outputs["Result"], nt.nodes["Principled BSDF"].inputs["Roughness"]); co = nt.nodes.new("ShaderNodeTexCoord"); nt.links.new(co.outputs["Generated"], tex.inputs["Vector"])
    mesh("ground", [(-G2, -G2, 0), (G2, -G2, 0), (G2, G2, 0), (-G2, G2, 0)], [(0, 1, 2, 3)], tar)
    dark = paint("dark", (0.05, 0.055, 0.05), 0.55); body = os.environ.get("ROTOR_BODY")
    if body:
        raw = open(body, "rb").read(); n = struct.unpack("<i", raw[:4])[0]; v = np.frombuffer(raw, "<f4", offset=4).reshape(n, 7)[:, [0, 2, 1]]
        me = bpy.data.meshes.new("body"); me.vertices.add(n); me.vertices.foreach_set("co", v.ravel()); me.loops.add(n); me.loops.foreach_set("vertex_index", np.arange(n)); me.polygons.add(n // 3); me.polygons.foreach_set("loop_start", np.arange(0, n, 3)); me.update(); me.materials.append(dark)
        o = bpy.data.objects.new("body", me); o.location.z = lift; sc.collection.objects.link(o)
    c, V, F = q["chord"] / 2, [], []
    for b in range(q["blades"]):
        a = 2 * math.pi * b / q["blades"] + 0.5; e, s = np.array([math.cos(a), math.sin(a), 0.05]), np.array([-math.sin(a), math.cos(a), 0]); i = len(V)
        V += [tuple(e * r + s * w + np.array([0, 0, t])) for r in (0.6, q["R"]) for w, t in ((-c, 0), (0, 0.03), (c, 0), (0, -0.03))]; F += [(i, i + 1, i + 5, i + 4), (i + 1, i + 2, i + 6, i + 5), (i + 2, i + 3, i + 7, i + 6), (i + 3, i, i + 4, i + 7), (i + 4, i + 5, i + 6, i + 7)]
    o = mesh("blades", V, F, dark); o.location.z = lift + 3.3; sc.render.fps = 60; turn = hover(q)["om"] / 60
    bpy.context.preferences.edit.keyframe_new_interpolation_type = "LINEAR"
    for f in (0, 1, 2): o.rotation_euler.z = turn * f; o.keyframe_insert("rotation_euler", frame=f)
    sc.frame_set(1)

    w = bpy.data.worlds.new("sky"); sc.world = w; w.use_nodes = True; n = w.node_tree.nodes; co = n.new("ShaderNodeTexCoord"); sep = n.new("ShaderNodeSeparateXYZ"); ramp = n.new("ShaderNodeValToRGB"); ramp.color_ramp.elements[0].color = (0.46, 0.49, 0.52, 1); ramp.color_ramp.elements[1].color = (0.30, 0.33, 0.36, 1)
    w.node_tree.links.new(co.outputs["Generated"], sep.inputs[0]); w.node_tree.links.new(sep.outputs["Z"], ramp.inputs[0]); w.node_tree.links.new(ramp.outputs[0], n["Background"].inputs[0])
    cam = bpy.data.cameras.new("cam"); cam.sensor_width = 36; cam.lens = 18 / half; cam.clip_start = 0.05; cam.clip_end = 4000; o = bpy.data.objects.new("cam", cam); o.location = eye; o.rotation_euler = Vector(look).to_track_quat("-Z", "Y").to_euler(); sc.collection.objects.link(o); sc.camera = o
    pref = bpy.context.preferences.addons["cycles"].preferences; pref.compute_device_type = "OPTIX"; pref.get_devices(); on = [d.name for d in pref.devices if d.type == "OPTIX"]
    for d in pref.devices: d.use = d.type == "OPTIX"
    assert on, "no graphics card to render on"
    sc.render.engine = "CYCLES"; cy = sc.cycles; cy.device = "GPU"; cy.samples = 160; cy.use_adaptive_sampling = False; cy.use_denoising = False; cy.max_bounces = 5; cy.transmission_bounces = 4; cy.caustics_reflective = cy.caustics_refractive = False
    sc.render.use_motion_blur = True; sc.render.motion_blur_shutter = 1.0; sc.render.resolution_x, sc.render.resolution_y = 1600, 900; sc.view_settings.view_transform = "AgX"; sc.view_settings.exposure = 0.4
    sc.render.filepath = f"{out}/ref_{view}{'_still' if still else ''}.png"; bpy.ops.render.render(write_still=True); print("rendered on", on)


if __name__ == "__main__":
    import sys as _s
    if "--" in _s.argv: a = _s.argv[_s.argv.index("--") + 1:]; os.makedirs(a[1], exist_ok=True); do_render(a[1], a[2], "still" in a[3:])
    else: what, out = _s.argv[1], _s.argv[2]; os.makedirs(out, exist_ok=True); globals()["do_" + what](out)
