using UnityEngine;

namespace CanopyRain
{
    // The air a turning rotor drives, at any point near it: Reference/ROTOR_LOOK.md, worked out by Reference/rotor_sim.py (function formula).
    // Whoever has something in that air (rain, drips, spray) asks RotorWash.At for it. The shader has the same in RotorAir: change both.
    // RotorRain keeps the discs up to date; with none near, At costs nothing and gives nothing.
    internal static class RotorWash
    {
        internal const int Max = 4;

        internal struct Disc
        {
            internal Vector3 Hub, Up;        // the middle of the disc (local coordinates) and the way it pulls
            internal float R;                // m
            internal float Hover;            // the speed momentum gives the air at the disc in the hover, sqrt(thrust / 2 rho A) (m/s)
            internal float Down;             // the same as it flies now
            internal Vector3 Lean;           // how far the stream is carried off its middle for each metre below the disc
            internal float Ground;           // the ground's local height under it
            internal float High;             // the disc over the ground, in radii (100: no ground near)
            internal float Force;            // the outwash's most, in m/s
            internal Vector3 Moves;          // over the ground (m/s)

            // moves: the rotor's velocity through the air.
            internal void Set(Vector3 hub, Vector3 up, float r, float thrust, float density, Vector3 moves, float ground)
            {
                Hub = hub; Up = up; R = r; Ground = ground;
                Hover = Mathf.Sqrt(Mathf.Max(thrust, 0f) / (2f * Mathf.Max(density, 0.2f) * Mathf.PI * r * r));
                float climbs = Vector3.Dot(moves, up);
                Vector3 along = moves - up * climbs;
                float across2 = along.sqrMagnitude, v = Hover;
                for (int i = 0; i < 6 && Hover > 0.01f; i++)            // Glauert
                {
                    float through = Mathf.Max(climbs + v, 0.3f * v);
                    v = 0.5f * (v + Hover * Hover / Mathf.Sqrt(across2 + through * through + 1e-4f));
                }
                Down = v;
                Lean = Vector3.ClampMagnitude(-along / Mathf.Max(1.4f * v + climbs, 0.5f), 6f);
                High = Mathf.Clamp((hub.y - ground) / r, 0.05f, 100f);
                float f = Mathf.Max(High - 1.5f, 0f) / 5f, wind = across2 / Mathf.Max(1.7f * Hover * Hover, 0.01f);
                Force = 1.75f * Hover / (1f + f * f) * Smooth(0f, 0.35f, High) / (1f + wind * wind);
            }
        }

        internal static readonly Disc[] Discs = new Disc[Max];
        internal static int Count;

        // The velocity (m/s, world axes) the rotors add to the air at a point (local coordinates, as Transform.position); the wind comes on top.
        // ago: as the rotors were so many seconds before, for air and drops followed back to where they came from.
        internal static Vector3 At(Vector3 p, float ago = 0f)
        {
            Vector3 sum = Vector3.zero;
            for (int i = 0; i < Count; i++)
            {
                ref Disc q = ref Discs[i];
                float x = p.x - q.Hub.x + q.Moves.x * ago, y = p.y - q.Hub.y + q.Moves.y * ago, z = p.z - q.Hub.z + q.Moves.z * ago;
                float down = -(x * q.Up.x + y * q.Up.y + z * q.Up.z);                     // m below the disc
                if (down < -3f * q.R || p.y < q.Ground - 2f) continue;
                float lean = down > 0f ? down : 0.5f * down;
                x += q.Up.x * down - q.Lean.x * lean; y += q.Up.y * down - q.Lean.y * lean; z += q.Up.z * down - q.Lean.z * lean;
                float off = Mathf.Sqrt(x * x + y * y + z * z);
                if (off > 5.5f * q.R) continue;
                float r = off / q.R, d = down / q.R, a = Mathf.Abs(d), over = Mathf.Max(-d, 0f), deep = Mathf.Max(d, 0f), up = Mathf.Max((p.y - q.Ground) / q.R, 0f);
                float s = d / Mathf.Sqrt(1f + d * d), axial = d > 0f ? 1f + 0.75f * s : 1f + s;
                float wide = d > 0f ? (1f + 0.04f * Mathf.Max(d - 1f, 0f)) / Mathf.Sqrt(axial) : 1f + 0.8f * Mathf.Min(over, 2f);
                float u = up / (0.19f + 0.23f * Mathf.Min(q.High, 1f)), near = u * u / (u * u + 0.6f), low = 1f / (1f + 25f * up * up);
                wide *= 1f + 0.35f * low;
                float edge = Mathf.Min(0.09f + 0.05f * deep + 0.4f * Mathf.Min(over, 1.5f) + 0.25f * low, 0.7f);
                float to = r / wide, far = Mathf.Max(d - 5f, 0f) / 6f;
                float v = -axial * (0.62f + 0.62f * Mathf.Min(to, 1f)) * (1f - Smooth(1f - edge, 1f + edge, to)) * near / (1f + far * far) * q.Down;
                float n = (r - 0.95f) / 0.45f, k = 1f + 2.2f * a;
                float drawn = -0.55f * Mathf.Min(r, 1f) / ((1f + n * n) * k * k) * near * q.Down;
                float h = 0.16f + 0.10f * Mathf.Max(r - 1.3f, 0f) + 0.25f * Mathf.Max(1f - r, 0f), jy = up / h;
                float m = Mathf.Max(jy - 0.35f, 0f) / 0.65f, l = Mathf.Min(jy / 0.35f, 1f) - 1f, e = 1f + 0.414f * m * m;
                float blown = q.Force * (1f - Smooth(4f, 5.5f, r)) * (r < 1.45f ? Smooth(0f, 1.45f, r) : 1.45f / r) * (1f - 0.45f * l * l) / (e * e);
                float flat = Mathf.Sqrt(x * x + z * z);
                float i1 = off > 1e-3f ? drawn / off : 0f, i2 = flat > 1e-3f ? blown / flat : 0f;
                sum.x += q.Up.x * v + x * i1 + x * i2;
                sum.y += q.Up.y * v + y * i1;
                sum.z += q.Up.z * v + z * i1 + z * i2;
            }
            return sum;
        }

        internal static float Smooth(float a, float b, float x)
        {
            float t = (x - a) / (b - a);
            t = t < 0f ? 0f : t > 1f ? 1f : t;
            return t * t * (3f - 2f * t);
        }
    }
}
