# Cuts the rain's loops out of recordings (Reference/rain, see SOURCES.txt). Run in Blender (numpy, and aud to read mp3):
#   blender --background --factory-startup --python Reference/rain_loops.py
# Of each: a steady stretch, without the wind and engine rumble below the rain, slow swells evened out by half (the mod
# has its own gusts), its end faded into what came before its start, so there is no seam. All equally loud.
# Writes Assets/rain_*.pcm: 32 kHz, stereo, 16 bit.
import os
import sys
import aud
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
RATE, FADE = 32000, 2.5
OUT = sys.argv[sys.argv.index("--") + 1] if "--" in sys.argv else os.path.join(os.path.dirname(HERE), "Assets")
DEEPER = sys.argv[sys.argv.index("--") + 2] if "--" in sys.argv else "some"
# Softened: a gentle fall (6 dB an octave) from this pitch (Hz) up, as through a canopy and a helmet; and how much slower
# it is played, which makes the drops larger. By loop: light, heavy, rush, ground.
SOFT = {"none": ((1e9, 1.0),) * 4, "some": ((1100, 1.0), (1300, 1.0), (1800, 1.0), (3500, 1.0)), "more": ((500, 1.12), (550, 1.1), (1000, 1.1), (1800, 1.05))}[DEEPER]
#        recording, from (s), long (s), rumble below (Hz), dulled above (Hz: heard through the canopy)
LOOPS = {
    "light": (713965, 54.5, 19, 220, 6500),
    "heavy": (872569, 94.5, 21, 200, 9000),
    "rush": (590085, 30.5, 11, 380, 9000),
    "ground": (454143, 5.5, 23, 160, 15000),
}
for (name, (recording, start, long, low, high)), (soft, slower) in zip(LOOPS.items(), SOFT):
    if DEEPER != "none" and name != "rush": low *= 0.7                  # the car itself is under that one
    sound = aud.Sound(os.path.join(HERE, "rain", "%d.mp3" % recording))
    rate, x = int(sound.specs[0]), np.array(sound.data(), np.float64)
    x = x[int((start - FADE) * rate): int((start + long) * rate)]
    rate = rate / slower
    n = int(len(x) * RATE / rate)
    f = np.fft.rfftfreq(len(x), 1 / rate)
    spectrum = np.fft.rfft(x, axis=0) * ((f / low) ** 4 / np.sqrt(1 + (f / low) ** 8) / np.sqrt(1 + (f / high) ** 4) / np.sqrt(1 + (f / soft) ** 2))[:, None]
    x = np.fft.irfft(spectrum[: n // 2 + 1] * n / len(x), n, axis=0)
    # Its loudness over about a second, evened out by half.
    summed = np.cumsum(np.pad((x ** 2).mean(1), (RATE // 2 + 1, RATE // 2), mode="reflect"))
    power = (summed[RATE:] - summed[:-RATE])[: len(x)] / RATE
    x /= (power / power.mean())[:, None] ** 0.25
    k = int(FADE * RATE)
    t = np.linspace(0, np.pi / 2, k)[:, None]
    body = x[k:].copy()
    body[-k:] = body[-k:] * np.cos(t) + x[:k] * np.sin(t)
    body *= 0.1 / np.sqrt((body ** 2).mean())
    squashed = (np.abs(body) > 0.7).mean() * 100
    body = np.where(np.abs(body) > 0.7, np.sign(body) * (0.7 + 0.28 * np.tanh((np.abs(body) - 0.7) / 0.28)), body)
    np.round(body * 32767).astype("<i2").tofile(os.path.join(OUT, "rain_%s.pcm" % name))
    p, g = np.abs(np.fft.rfft(body.mean(1))) ** 2, np.fft.rfftfreq(len(body), 1 / RATE)
    half = np.sqrt((body[: len(body) // 16000 * 16000] ** 2).reshape(-1, 32000).mean(1)) / 0.1
    print("LOOP %-6s %4.1f s, peak %.2f (%.3f%% squashed), loudness %.2f-%.2f, seam step %.3f of the largest, bands %s %%, middle %.0f Hz, left/right %.2f" % (
        name, len(body) / RATE, np.abs(body).max(), squashed, half.min(), half.max(), np.abs(body[0] - body[-1]).max() / np.abs(np.diff(body, axis=0)).max(),
        " ".join("%.0f" % (p[(g >= a) & (g < b)].sum() / p.sum() * 100) for a, b in ((0, 250), (250, 1000), (1000, 4000), (4000, 16000))),
        g[np.searchsorted(np.cumsum(p), p.sum() / 2)], body[:, 0].std() / body[:, 1].std()))
