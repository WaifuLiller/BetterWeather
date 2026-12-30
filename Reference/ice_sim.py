# How ice builds up on a pane in flight, as a tile that repeats: python ice_sim.py <out dir>
# The air comes from +y (row 0 = the lowest y). Kept for each point: when it is first iced over (0..1) and how thick it ends up,
# for white rime (cloud droplets, freezing where they strike, the high grains sheltering what is behind them)
# and for clear ice (raindrops, spreading and running back a little before they freeze).
import sys, gzip, time, numpy as np
N, SIZE = 1024, 0.4                                   # points a side, metres a side
rng = np.random.default_rng(7); out = sys.argv[1]; t0 = time.time()
def blur(a, k):                                       # a round blur, k points wide, over the tile's edges
    f = np.fft.rfftfreq(N)[None, :]**2 + np.fft.fftfreq(N)[:, None]**2
    return np.fft.irfft2(np.fft.rfft2(a) * np.exp(-2 * np.pi**2 * k * k * f), s=(N, N)).astype('f4')
def noise(k):
    a = blur(rng.standard_normal((N, N)), k); return a / a.std()

# Rime. Heights in points. The droplets come in low over the glass: 1 up for every 2.2 along.
h = np.zeros((N, N), 'f4'); first = np.full((N, N), 2.0, 'f4'); S = 260; low = 1 / 2.2
seeds = noise(1.1) * 0.6 + noise(4.0) * 0.8 + noise(18.0) * 0.5   # where the first grains hold
for n in range(S):
    t = (n + 1) / S
    top = h.copy(); m = np.full(N, -1e9, 'f4'); shade = np.empty_like(h)
    for turn in range(2):                             # twice round, so that the tile shades itself
        for y in range(N - 1, -1, -1):
            shade[y] = m; m = np.maximum(m - low, h[y])
    lit = np.clip((h - shade) * 0.9 + 0.55, 0.0, 1.0)
    # what faces the air gets the most
    g = np.roll(h, 1, 0) - h                          # falls off against the wind
    face = np.clip(0.35 - 0.55 * (np.roll(h, -1, 0) - h), 0.05, 1.6)
    lands = rng.random((N, N), 'f4') < 0.5
    held = (seeds > 2.0 - 3.6 * t) | (h > 0.02) | ((np.roll(h, 1, 1) + np.roll(h, -1, 1) + np.roll(h, 1, 0) + np.roll(h, -1, 0)) > 1.6)
    h += 0.115 * lit * face * lands * held * (1 + 0.25 * noise(1.0)).clip(0.2, 2)
    if n % 4 == 0: h = 0.93 * h + 0.07 * blur(h, 0.9)
    first = np.where((first > 1.5) & (h > 0.12), t, first)
rh, rt = h, np.minimum(first, 1.0); print('rime', time.time() - t0, 's, deep', np.percentile(rh, [5, 50, 95, 99.9]), 'iced by half time', (rt < .5).mean())

# Clear ice. Millimetres; one point is 0.39 mm.
px = SIZE / N * 1000; h = np.zeros((N, N), 'f4'); first = np.full((N, N), 2.0, 'f4'); D = 15000
def put(x, y, r, high, t):
    k = int(r / px) + 2; ys = (np.arange(-k, k + 1) + int(y)); xs = (np.arange(-k, k + 1) + int(x))
    dy = (ys - y)[:, None] * px; dx = (xs - x)[None, :] * px
    a = np.arctan2(dy, dx); w = 1 + 0.10 * np.sin(2 * a + x) + 0.07 * np.sin(3 * a + y) + 0.05 * np.sin(5 * a + x + y)
    d = (dx * dx + dy * dy) / (r * w)**2; cap = np.sqrt(np.clip(1 - d, 0, 1)) * high
    ix = np.ix_(ys % N, xs % N); was = h[ix]; base = was[k, k]
    # It lies on what is there and fills the hollows: level on top, no higher over a bump.
    now = np.maximum(was, np.where(cap > 0, 0.72 * was + 0.28 * base + cap * (0.55 + 0.45 * np.exp(-was * 1.5)), 0)); h[ix] = now
    f = first[ix]; first[ix] = np.where((cap > 0.02) & (f > 1.5), t, f)
for n in range(D):
    t = (n + 1) / D; x, y = rng.random(2) * N; dia = np.clip(0.55 + rng.exponential(0.62), 0.55, 4.5); r = dia * rng.uniform(1.0, 1.5)
    put(x, y, r, dia * 0.26, t)
    if dia > 1.7 and rng.random() < 0.55:             # the big ones run back before they are frozen through
        left = rng.uniform(4, 26) * dia / 2; vx = 0.0; rr = r * 0.62
        while left > 0 and rr > 0.5:
            step = rr * 0.55; vx = 0.85 * vx + rng.normal(0, 0.16); x += vx * step / px; y -= step / px; left -= step; rr *= 0.985
            put(x % N, y % N, rr, dia * 0.15, min(t + 0.01, 1))
    if n % 300 == 299: h = 0.80 * h + 0.20 * blur(h, 1.6)        # the water film between them evens it out
h = blur(h, 0.8); gh, gt = h, np.minimum(first, 1.0); print('clear', time.time() - t0, 's, deep (mm)', np.percentile(gh, [5, 50, 95, 99.9]), 'iced by half time', (gt < .5).mean())

def to8(a, top): return (np.clip(a / top, 0, 1) * 255 + rng.random((N, N)) * 0.0 + 0.5).astype('u1')
rtop, gtop = np.percentile(rh, 99.8), np.percentile(gh, 99.8)
tile = np.stack([to8(rt, 1), to8(rh, rtop), to8(blur(gt, 0.7), 1), to8(gh, gtop)], -1)
open(out + '/ice.bin', 'wb').write(gzip.compress(tile.tobytes(), 9)); open(out + '/ice.raw', 'wb').write(tile.tobytes())
print('tops', rtop, gtop)
