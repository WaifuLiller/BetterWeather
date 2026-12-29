using UnityEngine;

namespace CanopyRain
{
    // How loud each of the rain's sounds is. Apart from the game, so that it can be tried out without it.
    internal struct RainMix
    {
        internal float Light, Heavy, Rush, Ground, Roof;      // 0..1
        internal float Cutoff;                          // of the rain outside (Hz): a roof takes the highs

        // rain: 0..1 (0.54: a downpour). open: how open to the sky the listener is. inside: 1 in a closed cockpit, 0 in an
        // open one or outside. covered: how much of the sky near is roof, roof: how high that is (m). airspeed (m/s) is the aircraft's; height (m) the listener's above the ground or sea.
        internal static RainMix At(float rain, float open, bool cockpit, float inside, float airspeed, float height, float covered = 0f, float roof = 10f)
        {
            var m = new RainMix { Cutoff = Mathf.Lerp(900f, 16000f, open * open) };
            float hard = Mathf.Clamp01(rain / 0.54f);
            if (hard <= 0.001f) return m;

            // On the canopy: single taps, which run together into a drumming as it rains harder. The faster, the more
            // drops it meets and the harder: the taps drown in a rushing.
            if (cockpit)
            {
                float on = hard * open, fast = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(12f, 100f, airspeed));
                float drum = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.1f, 1f, on));
                m.Light = Mathf.Sqrt(on) * (1f - 0.7f * drum) * (1f - fast) * inside * 0.7f;
                m.Heavy = drum * (1f - 0.6f * fast) * inside;
                m.Rush = Mathf.Pow(on, 0.6f) * fast * Mathf.Lerp(0.55f, 1f, Mathf.InverseLerp(80f, 280f, airspeed)) * inside;
            }

            // Round the listener: on the ground, as long as it is near enough to hear, and outside also on whatever flies there with you. The game itself muffles it through a
            // closed canopy, which also keeps most of it out.
            m.Ground = Mathf.Pow(hard, 0.6f) * Mathf.Lerp(0.35f, 1f, open) * Mathf.Max(1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(15f, 90f, height)), cockpit ? 0f : 0.55f) * Mathf.Lerp(1f, 0.1f, inside);

            // Drumming on the roof overhead: softer under a high one, and still plain to hear with the canopy shut.
            m.Roof = Mathf.Pow(hard, 0.6f) * Mathf.SmoothStep(0f, 1f, covered) * Mathf.Clamp(Mathf.Sqrt(8f / Mathf.Max(roof, 8f)), 0.35f, 1f) * Mathf.Lerp(1f, 0.5f, inside);
            return m;
        }
    }
}
