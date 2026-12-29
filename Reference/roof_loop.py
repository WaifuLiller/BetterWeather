# Cuts the loop of rain drumming on a hangar's roof. Run in Blender (numpy, and aud to read mp3):
#   blender --background --factory-startup --python Reference/roof_loop.py [-- <out dir>]
# The rain is a steady stretch of 673485 (a metal roof heard from inside a hut), its tone brought to that of 509113 (a
# corrugated roof in an echoing room, too short and mono to loop), with a big hall's echo. As loud as the loops of
# rain_loops.py. Writes Assets/rain_roof.pcm: 32 kHz, stereo, 16 bit.
import os
import sys
import aud
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = sys.argv[sys.argv.index("--") + 1] if "--" in sys.argv else os.path.join(os.path.dirname(HERE), "Assets")
RATE, START, LONG, FADE = 32000, 51.0, 21.0, 2.5


def read(name):
    s = aud.Sound(os.path.join(HERE, "rain", name + ".mp3"))
    x, rate = np.array(s.data(), np.float64), int(s.specs[0])
    n = int(len(x) * RATE / rate)
    return np.fft.irfft(np.fft.rfft(x, axis=0)[: n // 2 + 1] * n / len(x), n, axis=0)


def tone(x):                                            # power by third octaves
    p, f = (np.abs(np.fft.rfft(x, axis=0)) ** 2).mean(1), np.fft.rfftfreq(len(x), 1 / RATE)
    t = np.array([p[(f >= c * 2 ** (-1 / 6)) & (f < c * 2 ** (1 / 6))].sum() for c in CENTRES])
    return 10 * np.log10(t / t.sum() + 1e-12)


CENTRES = 50 * 2 ** (np.arange(25) / 3)
x = read("673485")[int((START - FADE) * RATE): int((START + LONG) * RATE)]
summed = np.cumsum(np.pad((x ** 2).mean(1), (RATE // 2 + 1, RATE // 2), mode="reflect"))
power = (summed[RATE:] - summed[:-RATE])[: len(x)] / RATE
x /= (power / power.mean())[:, None] ** 0.25
k = int(FADE * RATE)
t = np.linspace(0, np.pi / 2, k)[:, None]
body = x[k:].copy()
body[-k:] = body[-k:] * np.cos(t) + x[:k] * np.sin(t)    # its end runs into what came before its start
n = len(body)
f = np.fft.rfftfreq(n, 1 / RATE)

# A hall of 40 x 50 x 12 m: some first echoes off floor and walls, then a tail, the highs dying first. Round and round the
# loop, so that the echo of its end sounds over its start.
rng = np.random.default_rng(5)
m = 3 * RATE
at = np.arange(m) / RATE
echo = np.zeros((m, 2))
for lo, hi, lasts in ((60, 300, 2.4), (300, 1200, 2.0), (1200, 4000, 1.3), (4000, 14000, 0.6)):
    noise = np.fft.rfft(rng.standard_normal((m, 2)), axis=0)
    g = np.fft.rfftfreq(m, 1 / RATE)
    band = np.fft.irfft(noise * ((g >= lo) & (g < hi))[:, None], m, axis=0)
    echo += band * (10 ** (-3 * at / lasts) * np.clip((at - 0.02) / 0.05, 0, 1))[:, None]
for _ in range(14):
    echo[int(rng.uniform(0.02, 0.16) * RATE), rng.integers(2)] += rng.choice((-1, 1)) * np.abs(echo).max() * 2
wet = np.fft.irfft(np.fft.rfft(body, axis=0) * np.fft.rfft(echo, n, axis=0), n, axis=0)
body = body + wet * np.sqrt(0.7 * (body ** 2).mean() / (wet ** 2).mean())

shift = np.clip(tone(read("509113")) - tone(body), -12, 9)          # towards the corrugated roof's tone, without its hum
shift = np.convolve(np.pad(shift, 1, mode="edge"), (0.25, 0.5, 0.25), "valid") * 0.75
low = (f / 90) ** 4 / np.sqrt(1 + (f / 90) ** 8)
body = np.fft.irfft(np.fft.rfft(body, axis=0) * (low * 10 ** (np.interp(np.log(np.maximum(f, 1)), np.log(CENTRES), shift) / 20))[:, None], n, axis=0)
body *= 0.1 / np.sqrt((body ** 2).mean(0))                         # both ears alike
np.round(np.clip(body, -0.98, 0.98) * 32767).astype("<i2").tofile(os.path.join(OUT, "rain_roof.pcm"))

p = np.abs(np.fft.rfft(body.mean(1))) ** 2
half = np.sqrt((body[: n // 16000 * 16000] ** 2).reshape(-1, 32000).mean(1)) / 0.1
print("ROOF %.1f s, peak %.2f, clipped %d, loudness %.2f-%.2f, seam %.2f of the largest step, L/R %.2f, balance %.2f, bands %s %%, loudest pitch %.1fx its neighbours" % (
    n / RATE, np.abs(body).max(), (np.abs(body) > 0.98).sum(), half.min(), half.max(), np.abs(body[0] - body[-1]).max() / np.abs(np.diff(body, axis=0)).max(), np.corrcoef(body.T)[0, 1], body[:, 0].std() / body[:, 1].std(),
    " ".join("%.0f" % (p[(f >= a) & (f < b)].sum() / p.sum() * 100) for a, b in ((0, 120), (120, 500), (500, 2000), (2000, 6000), (6000, 16000))),
    max((lambda q: (q / np.convolve(q, np.ones(41) / 41, "same"))[20:-20].max())(np.add.reduceat(p, np.arange(int(120 * n / RATE), int(8000 * n / RATE), int(10 * n / RATE)))) for _ in (0,))))
