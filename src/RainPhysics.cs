using UnityEngine;

namespace CanopyRain
{
    // One rain for everything: the drops in the air (the streaks) and the drops that land on the canopy. Sizes follow
    // Marshall and Palmer, N(D) = 8000 exp(-L D) per m^3 per mm with L = 4.1 R^-0.21, R the rain in mm an hour; each size
    // falls at its own speed. Reference/world_rain.py simulates it in Blender; the streaks are matched to that.
    internal static class RainPhysics
    {
        // Which way the streaks run for someone moving. In truth they lean by speed over fall, 50 degrees at walking pace for
        // a jet and all but level after that, so that the rain seems to swing about with every turn. Here it goes on
        // falling, with a hint of that lean: a tenth of the speed, up to so many degrees.
        internal static UnityEngine.Vector3 Seen(UnityEngine.Vector3 fall, UnityEngine.Vector3 moving, float most)
        {
            float limit = fall.magnitude * UnityEngine.Mathf.Sin(UnityEngine.Mathf.Clamp(most, 0f, 60f) * UnityEngine.Mathf.Deg2Rad);
            return fall - UnityEngine.Vector3.ClampMagnitude(moving * 0.1f, limit);
        }

        // The mod's rain strength (Thunderstorm 0.54) as mm an hour: 50 there, about 20 in the Overcast preset.
        internal static float Rate(float rain) => 50f * Mathf.Pow(Mathf.Max(rain, 0f) / 0.54f, 2f);

        // How quickly big drops become rare (per mm): a heavier rain has more big ones.
        internal static float Slope(float rain) => 4.1f * Mathf.Pow(Mathf.Max(Rate(rain), 0.05f), -0.21f);

        // Drops in a cubic metre of air, over a diameter (mm).
        internal static float Count(float rain, float over) => rain <= 0.001f ? 0f : 8000f / Slope(rain) * Mathf.Exp(-Slope(rain) * over);

        // The falling drops go by speed in eight classes, 3.85 to 8.75 m/s: small ones hang back, big ones overtake them.
        internal const int Speeds = 8;
        internal static float SpeedOf(int k) => 3.5f + (k + 0.5f) * 0.7f;

        // Snowflakes sink at 0.55 to 1.6 m/s, whatever their size: a big clump is as loose as it is large.
        internal static float SinkOf(int k) => 0.55f + k * 0.15f;

        // Drops over 0.3 mm landing on a square metre of canopy a second: those that fall on it, and those it flies into
        // (glass leaning back about 30 degrees on average).
        internal static float Hits(float rain, float airspeed) => Count(rain, 0.3f) * (3.6f + 0.5f * airspeed);
    }
}
