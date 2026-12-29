# Cuts the thunder out of recordings (Reference/thunder, see SOURCES.txt). Run in Blender (numpy, and aud to read mp3):
#   blender --background --factory-startup --python Reference/thunder_clips.py -- <out dir>
# Made loud by turning it up and easing the gain down round the peaks (a limiter that sees them coming), never by
# squashing the wave itself, which crackles. Writes thunder_*.pcm: stereo, 16 bit.
import os
import sys
import aud
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = sys.argv[sys.argv.index("--") + 1]
#        recording, look for its start from (s), long (s), dulled above (Hz: the air in between), up by at most (dB), rate
CLIPS = {
    "close0": (446753, 0.5, 13, 0, 9, 44100), "close1": (253953, 0.2, 12, 0, 9, 44100), "close2": (267551, 1.0, 12, 0, 9, 44100),
    "mid0": (194364, 13.2, 12, 3500, 6, 44100), "mid1": (242735, 19.5, 11, 3500, 6, 44100), "mid2": (242735, 39.0, 13, 3500, 6, 44100),
    "far0": (367702, 0.0, 17, 700, 3, 22050), "far1": (194364, 13.2, 17, 450, 3, 22050), "far2": (367702, 11.5, 17, 700, 3, 22050),
}
CRACK = {"close0": 9, "close1": 5, "close2": 6}                 # the crack over the boom, brought out by so much (dB)
HEARD = {"mid": -22.0, "far": -27.0}                            # no louder than this to the ear (dB(A), loudest 0.4 s): the rest is for the near ones


def heard(x, rate):
    f2 = np.maximum(np.fft.rfftfreq(len(x), 1 / rate), 1) ** 2
    a = 1.2589 * 12194 ** 2 * f2 ** 2 / ((f2 + 20.6 ** 2) * np.sqrt((f2 + 107.7 ** 2) * (f2 + 737.9 ** 2)) * (f2 + 12194 ** 2))
    p = np.cumsum(np.fft.irfft(np.fft.rfft(x.mean(1)) * a, len(x)) ** 2); k = int(0.4 * rate)
    return 10 * np.log10((p[k:] - p[:-k]).max() / k)


for name, (recording, start, long, dull, up, rate) in CLIPS.items():
    sound = aud.Sound.file(os.path.join(HERE, "thunder", "%d.mp3" % recording))
    r, x = int(sound.specs[0]), np.array(sound.data(), np.float64)
    x = x.reshape(len(x), -1)[int(start * r):, :2]
    if x.shape[1] == 1: x = np.repeat(x, 2, 1)
    # Its onset: the first moment within 26 dB of the loudest of the next seconds.
    env = np.sqrt(np.convolve((x[: 4 * r] ** 2).mean(1), np.ones(r // 100) / (r // 100), "same"))
    first = max(int(np.argmax(env > env.max() * 0.05)) - int(0.03 * r), 0)
    x = x[first: first + int(long * r)]
    n = int(len(x) * rate / r)
    f = np.fft.rfftfreq(len(x), 1 / r)
    keep = f ** 4 / (f ** 4 + 28.0 ** 4)                        # wind on the microphone, below what speakers play
    if dull: keep = keep / np.sqrt(1 + (f / dull) ** 4)
    if name in CRACK: keep = keep * (1 + (10 ** (CRACK[name] / 20) - 1) * f ** 2 / (f ** 2 + 500.0 ** 2)) / np.sqrt(1 + (f / 9000) ** 4)
    X = np.fft.rfft(x, axis=0) * keep[:, None]
    X = X[: n // 2 + 1] if n // 2 + 1 <= len(X) else np.pad(X, ((0, n // 2 + 1 - len(X)), (0, 0)))
    x = np.fft.irfft(X * (n / len(x)), n, axis=0)
    x /= np.abs(x).max()
    # The limiter: the gain each moment needs, held for 60 ms either way, then smoothed over the same.
    need = np.minimum(1.0, 0.93 / np.maximum(np.abs(x).max(1) * 10 ** (up / 20), 1e-9))
    w = int(0.06 * rate)
    pad = np.pad(need, w, mode="edge")
    low = pad.copy(); k = 1
    while k < 2 * w + 1:                                       # running minimum, by doubling
        s = min(k, 2 * w + 1 - k); low[: len(low) - s] = np.minimum(low[: len(low) - s], low[s:]); k += s
    low = low[: len(need)]                                     # least need within +-w
    win = np.hanning(2 * w + 1); win /= win.sum()
    m = 1 << int(np.ceil(np.log2(len(low) + 4 * w)))
    ext = np.pad(low, w, mode="edge")
    gain = np.fft.irfft(np.fft.rfft(ext, m) * np.fft.rfft(win, m), m)[2 * w: 2 * w + len(low)]
    x = x * 10 ** (up / 20) * gain[:, None]
    t = np.arange(n) / rate
    x *= (np.clip(t / (0.25 if name in ("far0", "far2") else 0.01), 0, 1) * np.clip((n / rate - t) / (long * 0.4), 0, 1) ** 1.5)[:, None]
    if name[:-1] in HEARD: x *= min(1.0, 10 ** ((HEARD[name[:-1]] - heard(x, rate)) / 20))
    peak = np.abs(x).max()
    assert peak <= 0.98, (name, peak)
    os.makedirs(OUT, exist_ok=True)
    (x * 32767).round().astype("<i2").tofile(os.path.join(OUT, "thunder_%s.pcm" % name))
    print("CLIP", name, "starts %.2f s in, peak %.2f, turned down by at most %.1f dB, for %.1f%% of it, heard at %.1f dB(A)" % (start + first / r, peak, -20 * np.log10(gain.min()), 100 * (gain < 0.9).mean(), heard(x, rate)))
