using UnityEngine;

namespace CanopyRain
{
    // Where the canopy is wet, point by point as seen from above. The rain wets what is out from under the roof, by the very
    // map and rule that stop the falling streaks (RainShelter.Reaches, RainReaches in the shader), so that the glass is wet
    // where rain is seen to fall on it; under a roof it dries. The water dripping off the roof's edge, where that is drawn to
    // fall, leaves drops and thin streams for some seconds: the longer it falls on a spot, the more. The glass shader reads both.
    internal sealed class Downpour
    {
        internal const int Wide = 24, Long = 48;                 // over 3 m across and 6 m along
        internal const float Cell = 0.125f;
        private const float Fills = 8f, Dries = 7f;            // seconds, for the rain to cover dry glass, and for it to dry
        internal readonly float[] Map = new float[Wide * Long * 2];     // of each point: how wet the rain has it, how much came off the roof's edge
        private readonly float[] landed = new float[Wide * Long];
        internal float Hitting { get; private set; }           // how hard the roof's water drums on the canopy now, 0..1
        internal float Most { get; private set; }              // the most of it on any part
        internal float Open { get; private set; }              // 1 when any of the glass is out in the rain
        internal bool Dry { get; private set; } = true;        // no water left on it
        // Where the pilot looks from, in aircraft space. Under the edge of a roof the glass is by the eye and still covered while the
        // rain seen through it, a few metres on, is not: it looked dry with rain right behind it. So once some of the glass is
        // out, each part gets wet by the rain seen through it as well.
        internal Vector3 Seat;
        internal float Front = 1.8f, Back = -1.8f;               // where the glass ends, forward in aircraft space
        internal float Out { get; private set; }                 // how much of its length is out in the rain (m)
        internal float Shows { get; private set; }               // 0..1: that, as a share of what makes the rain blow in in full
        private const float Looks = 3f;                          // how far on (m)
        private const int Turns = 9;
        private readonly bool[] outside = new bool[Wide * Long]; // whether the rain itself gets to it
        private readonly float[] share = new float[Wide * Long];  // of each point: how much of the rain gets to it (RainShelter.Share), looked up in turns
        private float since, run;
        private int turn;
        private Vector2 lean;
        private Vector3 middle;
        private Texture2D texture;

        private static readonly int MapId = Shader.PropertyToID("_RainGlass");
        private static readonly int AtId = Shader.PropertyToID("_RainGlassAt");
        private static readonly int RunId = Shader.PropertyToID("_RainPourRun");

        // glass: the middle of it, in aircraft space, at the height of its top. strength: how much comes off the roof now (0..1).
        internal void Step(float dt, Matrix4x4 toAircraft, Vector3 glass, RainShelter shelter, float strength, float airspeed, Vector3 wind)
        {
            middle = glass;
            since += dt;
            Matrix4x4 toWorld = toAircraft.inverse;
            Vector3 at = toWorld.MultiplyPoint3x4(glass), x = toWorld.MultiplyVector(Vector3.right * Cell), z = toWorld.MultiplyVector(Vector3.forward * Cell);
            // Points lower on the glass lie further along the rain's slant.
            Vector3 slanted = toAircraft.MultiplyVector(new Vector3(shelter.Slant.x, 1f, shelter.Slant.y));
            lean = Mathf.Abs(slanted.y) > 0.2f ? new Vector2(slanted.x, slanted.z) / slanted.y : Vector2.zero;

            bool drips = shelter.Lip(at, 5f, wind, out Vector3 lip, out Vector3 outward, out float amount) && strength > 0.01f;
            strength *= Mathf.Lerp(0.8f, 1f, amount);

            float lost = Mathf.Exp(-dt * (0.5f + airspeed * 0.03f)), fill = dt / Fills * (1f + airspeed / 25f), dry = dt / Dries;
            turn = (turn + 1) % Turns;
            Vector3 seat = new Vector3(Seat.x - glass.x, 0f, Seat.z - glass.z) / Cell;
            float length = 0f;
            float most = 0f, wettest = 0f, open = 0f, hits = 0f;
            for (int j = 0; j < Long; j++)
                for (int i = 0; i < Wide; i++)
                {
                    int n = j * Wide + i;
                    float dx = i + 0.5f - Wide * 0.5f, dz = j + 0.5f - Long * 0.5f;
                    Vector3 p = at + x * dx + z * dz;
                    float wet = Map[n * 2];
                    if (since <= dt || (i + j * 4) % Turns == turn)
                    {
                        float blown = shelter.Share(p, 1f), here = blown >= 1f || blown < 0f ? blown : blown * shelter.Gusts;
                        outside[n] = here >= 1f;
                        // Only near where the rain comes down: the glass further in stays dry until that gets there.
                        float near = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.08f, 0.35f, blown)) * shelter.Gusts;
                        if (here >= 0f && here < 1f && near > 0.01f)
                        {
                            float ax = dx - seat.x, az = dz - seat.z, far = Mathf.Sqrt(ax * ax + az * az) * Cell;
                            // Overhead one looks up, not out.
                            float reach = Looks * Mathf.InverseLerp(0.1f, 0.45f, far) / Mathf.Max(far, 0.1f) * Cell;
                            for (int k = 1; k <= 3; k++)
                                here = Mathf.Max(here, shelter.Share(p + (x * ax + z * az) * (reach / Cell * k / 3f)) * (1f - 0.1f * k) * near);
                        }
                        share[n] = here;
                    }
                    float reaches = share[n];
                    if (reaches < 0 && since > 1.5f && !shelter.Any) reaches = 1f;      // no map (high up, or switched off): open sky
                    if (reaches > wet) wet = Mathf.Min(wet + fill * Mathf.Lerp(0.5f, 1f, reaches), reaches);
                    else if (reaches >= 0f) wet = Mathf.Max(wet - dry, reaches);

                    float falls = 0f;
                    if (drips)
                    {
                        float off = ((p.x - lip.x) * outward.x + (p.z - lip.z) * outward.z) / 0.22f;
                        if (off * off < 9f) falls = strength * Mathf.Exp(-off * off);
                    }
                    landed[n] = Mathf.Min(landed[n] * lost + falls * dt * 4f, 0.9f);
                    if (landed[n] < 0.004f) landed[n] = 0f;
                    float shows = Mathf.MoveTowards(Map[n * 2 + 1], landed[n], dt * (landed[n] > Map[n * 2 + 1] ? 0.7f : 2f));
                    Map[n * 2] = wet;
                    Map[n * 2 + 1] = shows;
                    float ahead = glass.z + dz * Cell;
                    if (Mathf.Abs(dx) * Cell > 0.6f || ahead > Front || ahead < Back) continue;          // beside the glass
                    if (Mathf.Abs(dx) < 2f && (outside[n] || reaches >= 1f)) length += Cell * 0.25f;
                    most = Mathf.Max(most, Mathf.Max(shows, landed[n]));
                    wettest = Mathf.Max(wettest, wet);
                    hits = Mathf.Max(hits, falls);
                    if (outside[n] || reaches >= 1f) open = 1f;
                    else if (reaches < 0 && wet > 0.01f) open = Mathf.Max(open, Open);        // too far from the camera to tell: as it was
                }
            Most = most;
            Hitting = hits;
            Open = open;
            Out = length;
            Shows = Mathf.SmoothStep(0f, 1f, length / 0.6f);
            Dry = most <= 0f && open <= 0f && wettest <= 0.005f;
            run = Mathf.Repeat(run + dt * (1.1f + airspeed * 0.05f), 512f);
        }

        // How wet the glass is some way from the seat, for the log: right and forward in metres.
        internal float At(float right, float forward)
        {
            int i = Mathf.Clamp((int)((Seat.x - middle.x + right) / Cell + Wide * 0.5f), 0, Wide - 1), j = Mathf.Clamp((int)((Seat.z - middle.z + forward) / Cell + Long * 0.5f), 0, Long - 1);
            return Map[(j * Wide + i) * 2];
        }

        internal void Clear()
        {
            System.Array.Clear(Map, 0, Map.Length);
            System.Array.Clear(landed, 0, landed.Length);
            Dry = true;
            Most = Hitting = Open = Out = Shows = since = 0f;
        }

        internal void Send()
        {
            if (texture == null)
                texture = new Texture2D(Wide, Long, TextureFormat.RGFloat, false, true)
                { name = "CanopyRain glass", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            texture.SetPixelData(Map, 0);
            texture.Apply(false);
            Shader.SetGlobalTexture(MapId, texture);
            Shader.SetGlobalVector(AtId, new Vector4(middle.x, middle.y, middle.z, 1f));
            Shader.SetGlobalVector(RunId, new Vector4(run, Most > 0f ? 1f : 0f, lean.x, lean.y));
        }

        internal void Dispose()
        {
            if (texture != null) Object.Destroy(texture);
            texture = null;
        }
    }
}
