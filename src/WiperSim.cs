using System;
using UnityEngine;

namespace CanopyRain
{
    // What the wipers' water goes by. Lengths in metres, times in seconds; figures from Reference/wiper_facts.md and WIPER_LOOK.md.
    internal static class WiperNumbers
    {
        internal const float Rubber = 0.0025f;          // half as wide as the rubber lies on the glass
        internal const float Bin = 0.008f;              // the ridge ahead of it is reckoned in lengths of this
        internal const float Body = 0.286f;             // water in a metre of ridge (as radius cubed of the same water in a drop) over its half width squared
        internal const float Fullest = 0.0021f;         // half as wide as the ridge can get before it runs over
        internal const float Slides = 0.25f;            // how fast the ridge runs along the blade where that points straight down (m/s)
        internal const float Levels = 0.35f;            // and from thick to thin places (m/s)
        internal const float LetsGo = 0.12f;            // a blade that has stood so long leaves its ridge to the glass
        internal const float Keeps = 0.0004f;          // half as wide a ridge clings to the rubber where it turns, and goes back with it
        internal const float Joins = 0.0055f;         // beads standing so near ahead of a blade that turns run together with what it leaves (m)
        internal const float LineLife = 0.1f;           // the line at a turning point breaks into beads in this
        internal const float Step = 0.02f;              // the blade is followed in steps no longer than this
        internal const float Near = 0.022f;             // beyond the wiped glass the patch goes on for so far (the shader's WipeNear)
        internal const float Margin = 0.03f;            // and the simulation for so far
    }

    // A blade at a moment: its two ends on the patch, and when.
    internal struct WiperPose
    {
        internal Vector2 A, B;
        internal float At;

        // Where it was in between: a curve through the pose before, so that neither the arc it goes along nor its turning points
        // are cut short when frames are far apart.
        internal static WiperPose Between(in WiperPose before, in WiperPose from, in WiperPose to, float t)
        {
            float whole = to.At - from.At, back = from.At - before.At;
            WiperPose p;
            p.At = Mathf.Lerp(from.At, to.At, t);
            p.A = Vector2.Lerp(from.A, to.A, t);
            p.B = Vector2.Lerp(from.B, to.B, t);
            if (whole <= 0f || back <= 0f) return p;
            // The bend: how much its speed changed from one stretch to the next.
            float bend = t * (1f - t) * whole / (whole + back), over = whole / back;
            p.A -= ((to.A - from.A) - (from.A - before.A) * over) * bend;
            p.B -= ((to.B - from.B) - (from.B - before.B) * over) * bend;
            return p;
        }

        internal static int Steps(in WiperPose from, in WiperPose to)
        {
            float far = Mathf.Max((to.A - from.A).magnitude, (to.B - from.B).magnitude);
            return Mathf.Clamp(Mathf.CeilToInt(far / WiperNumbers.Step), 1, 40);
        }
    }

    // The water on the glass one wiper sweeps: the same drops as RainSim's (they land, cling, merge, run and leave tracks by the
    // same rules), but on a piece of glass that does not repeat, so that a blade can take them away where it goes.
    //  - the rubber takes up every drop it passes; the water gathers in a ridge ahead of it, which runs along it, off its ends,
    //    and over when it gets too thick;
    //  - where the blade turns, or stops, the ridge stays behind as a line, which breaks into beads and runs like any other water;
    // What the rubber lets through is thinner than a hair and beads finer than a pixel: the glass shader gives it a sheen.
    // Wipers steps it on another thread. Water is counted as the cube of a drop's radius throughout.
    internal sealed class WiperSim
    {
        internal const int Max = 26000, MaxTracks = 6000, MaxBins = 160;
        internal const int Instances = Max + MaxTracks + MaxBins;
        private const float Cell = 0.008f, MinRadius = 0.00008f, MaxRadius = 0.0023f;

        private readonly Vector2[] pos = new Vector2[Max], path = new Vector2[Max], stretch = new Vector2[Max], anchor = new Vector2[Max];
        private readonly float[] rad = new float[Max], lean = new float[Max], hold = new float[Max], shedAt = new float[Max], runOff = new float[Max], pace = new float[Max],
            speed = new float[Max], tail = new float[Max], landed = new float[Max], grows = new float[Max];
        private readonly Vector4[] shape = new Vector4[Max];
        private readonly bool[] fresh = new bool[Max];
        private int count;

        private struct Track { public Vector2 From, To; public float Width, Wet, Born, Life; }
        private readonly Track[] tracks = new Track[MaxTracks];
        private int trackCount;

        private int[] head = new int[0];
        private readonly int[] next = new int[Max];
        private int across, down;
        private float[] wetAt = new float[0], grip = new float[0];         // for each 2 mm, as RainSim's
        private const float Fine = 0.002f;
        private int fineAcross, fineDown;

        // The glass it covers, on the patch.
        private float x0, y0, x1, y1;
        internal float Area => Mathf.Max((x1 - x0) * (y1 - y0), 0f);

        // The ridge.
        private readonly float[] ridge = new float[MaxBins], flux = new float[MaxBins], kept = new float[MaxBins], lump = new float[MaxBins];
        private int bins;
        private float length, stood, overLow, overHigh;
        private int side;                               // which side of the blade it is on: 1 to the left looking from A to B, -1, or 0 before it has moved
        private WiperPose before, last, where;           // the last two it was given, and how far the simulation has followed it
        private bool placed;

        private readonly System.Random random;
        private float now, spawnDebt, meltDebt, runSpeed, critical, trackLife = 2.5f;
        private Vector2 flow = new Vector2(0f, -1f);

        // The water's accounts.
        internal double Came, Left, Dried;
        internal int Count => count;
        internal int Tracks => trackCount;
        internal double OnGlass { get { double v = 0.0; for (int i = 0; i < count; i++) v += Cube(rad[i]); return v; } }
        internal double InRidge { get { double v = overLow + overHigh; for (int k = 0; k < bins; k++) v += ridge[k]; return v; } }
        internal float Now => now;
        internal Vector2 At(int i) => pos[i];
        internal float Radius(int i) => rad[i];

        internal WiperSim(int seed) => random = new System.Random(seed);

        private float Rand() => Mathf.Min((float)random.NextDouble(), 0.9999999f);
        private static float Cube(float r) => r * r * r;
        private static float Root(float v) => Mathf.Pow(Mathf.Max(v, 0f), 1f / 3f);
        private static float Contact(float r) => r * 1.35f;

        internal void Begin(in WiperPose pose)
        {
            count = trackCount = 0;
            x0 = y0 = x1 = y1 = 0f;
            across = down = fineAcross = fineDown = 0;
            now = pose.At;
            before = last = where = pose;
            placed = true;
            side = 0;
            stood = spawnDebt = meltDebt = overLow = overHigh = 0f;
            Came = Left = Dried = 0.0;
            length = Mathf.Max((pose.B - pose.A).magnitude, 0.02f);
            bins = Mathf.Clamp(Mathf.RoundToInt(length / WiperNumbers.Bin), 4, MaxBins);
            for (int k = 0; k < bins; k++) { ridge[k] = 0f; lump[k] = Mathf.Lerp(0.75f, 1.25f, Rand()); }
        }

        // Makes the glass it covers reach from (ax, ay) to (bx, by), never less than before. What is new gets the water that lies on
        // the rest of the canopy (like: RainSim's drops, position and radius, on its tile), so that nothing shows where one ends and the other begins.
        internal void Cover(float ax, float ay, float bx, float by, Vector4[] like, int many)
        {
            bool first = Area <= 0f;
            float ox0 = x0, oy0 = y0, ox1 = x1, oy1 = y1;
            if (first) { x0 = ax; y0 = ay; x1 = bx; y1 = by; }
            else { x0 = Mathf.Min(x0, ax); y0 = Mathf.Min(y0, ay); x1 = Mathf.Max(x1, bx); y1 = Mathf.Max(y1, by); }
            across = Mathf.CeilToInt((x1 - x0) / Cell);
            down = Mathf.CeilToInt((y1 - y0) / Cell);
            if (head.Length < across * down) head = new int[across * down];
            float[] had = grip;
            int hadAcross = fineAcross, hadDown = first ? 0 : fineDown, offX = Mathf.RoundToInt((ox0 - x0) / Fine), offY = Mathf.RoundToInt((oy0 - y0) / Fine);
            fineAcross = Mathf.CeilToInt((x1 - x0) / Fine);
            fineDown = Mathf.CeilToInt((y1 - y0) / Fine);
            wetAt = new float[fineAcross * fineDown];
            for (int i = 0; i < wetAt.Length; i++) wetAt[i] = -100f;
            grip = new float[fineAcross * fineDown];
            // Only what is new is worked out: it grows many times in a blade's first stroke, on the main thread.
            for (int y = 0; y < fineDown; y++)
            {
                int oy = y - offY;
                bool old = oy >= 0 && oy < hadDown;
                int from = old ? Mathf.Clamp(offX, 0, fineAcross) : fineAcross, to = old ? Mathf.Clamp(offX + hadAcross, from, fineAcross) : fineAcross;
                if (to > from) System.Array.Copy(had, oy * hadAcross + from - offX, grip, y * fineAcross + from, to - from);
                Grip(y, 0, from);
                Grip(y, to, fineAcross);
            }

            const float T = RainSim.Tile;
            for (int ty = Mathf.FloorToInt(y0 / T); ty * T < y1; ty++)
                for (int tx = Mathf.FloorToInt(x0 / T); tx * T < x1; tx++)
                    for (int i = 0; i < many && count < Max; i++)
                    {
                        Vector2 p = new Vector2(tx * T + like[i].x, ty * T + like[i].y);
                        if (!Inside(p) || !first && p.x >= ox0 && p.x < ox1 && p.y >= oy0 && p.y < oy1) continue;
                        int j = Add(p, Mathf.Clamp(like[i].z, MinRadius, MaxRadius));
                        fresh[j] = false;
                        Came += Cube(rad[j]);
                    }
        }

        // Even noise, the same at a place however large the patch gets: a row of it, coarse patches times fine ones.
        private void Grip(int y, int from, int to)
        {
            if (from >= to) return;
            for (int x = from; x < to; x++) grip[y * fineAcross + x] = 1f;
            Row(y, from, to, 22f, 3);
            Row(y, from, to, 74f, 11);
        }

        private void Row(int y, int from, int to, float per, int seed)
        {
            float v = (y0 + y * Fine) * per;
            int iy = Mathf.FloorToInt(v), cell = int.MinValue;
            float ty = Mathf.SmoothStep(0f, 1f, v - iy), left = 0f, right = 0f;
            for (int x = from; x < to; x++)
            {
                float u = (x0 + x * Fine) * per;
                int ix = Mathf.FloorToInt(u);
                if (ix != cell)
                {
                    cell = ix;
                    left = Mathf.Lerp(Hash(ix, iy, seed), Hash(ix, iy + 1, seed), ty);
                    right = Mathf.Lerp(Hash(ix + 1, iy, seed), Hash(ix + 1, iy + 1, seed), ty);
                }
                grip[y * fineAcross + x] *= Mathf.Lerp(0.78f, 1.28f, Mathf.Lerp(left, right, Mathf.SmoothStep(0f, 1f, u - ix)));
            }
        }
        private static float Hash(int x, int y, int seed)
        {
            uint h = unchecked((uint)(x * 374761393 + y * 668265263 + seed * 974634777));
            h = unchecked((h ^ (h >> 13)) * 1274126177u);
            return ((h ^ (h >> 16)) & 0xffffff) / 16777216f;
        }

        private bool Inside(Vector2 p) => p.x >= x0 && p.x < x1 && p.y >= y0 && p.y < y1;

        // As RainSim.Step, up to a moment of the blade's clock. melts: flakes a square metre that melted; runs: the way the water runs on the patch (unit length);
        // poses: where the blade has been since the last step, the oldest first.
        internal void Step(float until, float rain, float mist, float airspeed, float clearing, float snow, float melts, Vector2 runs, WiperPose[] poses, int many)
        {
            float fast = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(8f, 80f, airspeed));
            critical = RainSim.Critical(fast);
            runSpeed = RainSim.RunSpeed(fast);
            trackLife = RainSim.TrackLife(fast);
            if (runs.sqrMagnitude > 0.25f) flow = runs;
            float dt = until - now;
            if (dt <= 0f) return;

            // Rain and blade by turns, so that glass just wiped has only what fell on it since, whatever the frame rate.
            bool moved = false;
            for (int k = 0; k < many; k++)
            {
                WiperPose to = poses[k];
                float whole = to.At - last.At;
                if (whole <= 0f) continue;
                int steps = WiperPose.Steps(last, to);
                for (int s = 1; s <= steps; s++)
                {
                    WiperPose here = s == steps ? to : WiperPose.Between(before, last, to, s / (float)steps);
                    float h = here.At - where.At;
                    now = here.At;
                    Land(h, rain, mist, airspeed, fast);
                    if (placed) moved |= Sweep(where, here);
                    where = here;
                }
                before = last;
                last = to;
            }
            // Without a blade there is only the rain.
            if (now < until) { Land(until - now, rain, mist, airspeed, fast); now = until; }
            if (!moved) { stood += dt; if (stood > WiperNumbers.LetsGo) Leave(); } else stood = 0f;
            Along(dt, fast);

            meltDebt += melts * 0.6f * Area;
            for (; meltDebt >= 1f; meltDebt--)
            {
                if (count >= Max) continue;
                int i = Add(new Vector2(Mathf.Lerp(x0, x1, Rand()), Mathf.Lerp(y0, y1, Rand())), 0.00012f);
                grows[i] = Mathf.Lerp(0.0002f, 0.0014f, Rand() * Rand());
                Came += Cube(rad[i]);
            }
            Run(dt, fast);
            Dry(dt, rain, mist, fast, clearing, snow);
        }

        // The blade is gone, or has been away: from here on it is where it turns up next.
        internal void Lift() { Leave(); for (int k = 0; k < bins; k++) { Left += ridge[k]; ridge[k] = 0f; } placed = false; side = 0; }
        internal void Put(in WiperPose pose) { before = last = where = pose; placed = true; stood = 0f; }
        internal bool Placed => placed;

        private void Land(float dt, float rain, float mist, float airspeed, float fast)
        {
            float falling = RainPhysics.Hits(rain, Mathf.Min(airspeed, 35f)) * RainSim.Stays;
            float perSquareMetre = falling + 2500f * mist;
            spawnDebt += perSquareMetre * Area * dt;
            int n = Mathf.Min((int)spawnDebt, 3000);
            spawnDebt -= (int)spawnDebt;
            float misty = perSquareMetre > 0f ? 2500f * mist / perSquareMetre : 0f;
            for (int k = 0; k < n && count < Max; k++)
            {
                float r = RainSim.Falls(Rand(), Rand() < misty, rain, fast);
                Vector2 at = new Vector2(Mathf.Lerp(x0, x1, Rand()), Mathf.Lerp(y0, y1, Rand()));
                landed[Add(at, r)] = 1f;
                Came += Cube(r);
                if (r < 0.0007f) continue;
                for (int s = (int)(Rand() * 6f); s > 0 && count < Max; s--)
                {
                    float a = Rand() * 6.283f, away = Contact(r) * (1.6f + 3.5f * Rand() * Rand());
                    Came += Cube(rad[Add(at + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * away, Mathf.Lerp(0.00009f, 0.00022f, Rand() * Rand()))]);
                }
            }
        }

        private int Add(Vector2 p, float r)
        {
            int i = count++;
            pos[i] = anchor[i] = p;
            rad[i] = r;
            lean[i] = Gauss() * 0.15f;
            float u = Rand();
            hold[i] = 0.7f + 0.9f * u * u;
            float askew = Rand() * 6.283f, by = Rand() * 0.3f;
            stretch[i] = new Vector2(Mathf.Cos(askew), Mathf.Sin(askew)) * by;
            shedAt[i] = 0f;
            runOff[i] = Mathf.Lerp(0.3f, 1.4f, Rand());
            pace[i] = Mathf.Lerp(0.6f, 1.4f, Rand());
            shape[i] = new Vector4(Rand() * 6.283f, Rand() * 6.283f, Rand() * 6.283f, Mathf.Lerp(0.3f, 1f, Rand()));
            speed[i] = 0f;
            tail[i] = 1f;
            fresh[i] = true;
            landed[i] = grows[i] = 0f;
            path[i] = Vector2.zero;
            return i;
        }

        private static Vector2 Left90(Vector2 v) => new Vector2(-v.y, v.x);
        private float Half(int k) => Mathf.Sqrt(ridge[k] / (WiperNumbers.Body * length / bins));       // the ridge's half width there

        // The blade goes from one place to the next: everything between goes into its ridge. Whether it moved at all.
        private bool Sweep(in WiperPose from, in WiperPose to)
        {
            Vector2 a0 = from.A, b0 = from.B, a1 = to.A, b1 = to.B, u0 = b0 - a0, u1 = b1 - a1;
            float l0 = u0.magnitude, l1 = u1.magnitude;
            if (l0 < 1e-4f || l1 < 1e-4f) return false;
            u0 /= l0;
            u1 /= l1;
            Vector2 step = (a1 + b1 - a0 - b0) * 0.5f;
            float over = Vector2.Dot(step, Left90(u0));
            if (Mathf.Abs(over) < 1e-6f) return false;
            int way = over > 0f ? 1 : -1;
            if (side != 0 && way != side) Leave();
            side = way;
            Vector2 m0 = Left90(u0) * way, m1 = Left90(u1) * way;
            float per = bins / length;

            // The box round what it can touch, to leave the rest alone.
            float near = WiperNumbers.Rubber + WiperNumbers.Fullest * 2f + Contact(MaxRadius);
            float bx0 = Mathf.Min(Mathf.Min(a0.x, b0.x), Mathf.Min(a1.x, b1.x)) - near, bx1 = Mathf.Max(Mathf.Max(a0.x, b0.x), Mathf.Max(a1.x, b1.x)) + near;
            float by0 = Mathf.Min(Mathf.Min(a0.y, b0.y), Mathf.Min(a1.y, b1.y)) - near, by1 = Mathf.Max(Mathf.Max(a0.y, b0.y), Mathf.Max(a1.y, b1.y)) + near;
            for (int i = 0; i < count; i++)
            {
                Vector2 p = pos[i];
                if (p.x < bx0 || p.x > bx1 || p.y < by0 || p.y > by1 || rad[i] <= 0f) continue;
                Vector2 q = p - a1;
                float s = Vector2.Dot(q, u1), wide = Contact(rad[i]);
                if (s < -wide * 0.3f || s > l1 + wide * 0.3f) continue;
                int k = Mathf.Clamp((int)(s * per), 0, bins - 1);
                if (Vector2.Dot(q, m1) > WiperNumbers.Rubber + Half(k) * 1.6f + wide * 0.6f || Vector2.Dot(p - a0, m0) < -WiperNumbers.Rubber) continue;
                ridge[k] += Cube(rad[i]);
                rad[i] = 0f;
            }
            int w = 0;
            for (int i = 0; i < trackCount; i++)
            {
                Vector2 p = (tracks[i].From + tracks[i].To) * 0.5f, q = p - a1;
                float s = Vector2.Dot(q, u1);
                if (s > 0f && s < l1 && Vector2.Dot(q, m1) < WiperNumbers.Rubber && Vector2.Dot(p - a0, m0) > -WiperNumbers.Rubber) continue;
                tracks[w++] = tracks[i];
            }
            trackCount = w;
            Compact();
            return true;
        }

        // The ridge runs along the blade: down it, or with the air, and from where it is thick to where it is thin. Off the ends it goes as drops.
        private void Along(float dt, float fast)
        {
            if (side == 0) return;
            Vector2 u = (last.B - last.A).normalized, m = Left90(u) * side;
            float cell = length / bins, run = Vector2.Dot(flow, u) * WiperNumbers.Slides * (1f + 2f * fast);
            int steps = Mathf.Clamp(Mathf.CeilToInt((Mathf.Abs(run) + WiperNumbers.Levels) * dt / (cell * 0.4f)), 1, 24);
            float h = dt / steps / cell;
            for (int s = 0; s < steps; s++)
            {
                for (int k = 0; k <= bins; k++)
                {
                    float low = k > 0 ? ridge[k - 1] : 0f, high = k < bins ? ridge[k] : 0f;
                    float wl = k > 0 ? Half(k - 1) / WiperNumbers.Fullest : 0f, wh = k < bins ? Half(k) / WiperNumbers.Fullest : 0f;
                    // The thicker it is the more easily it runs; at the ends it holds until it is well filled.
                    bool end = k == 0 || k == bins;
                    float v = run * Mathf.Min(run > 0f ? wl : wh, 1.5f) + (end ? Mathf.Max(wl, wh) > 0.5f ? (wl - wh) * WiperNumbers.Levels : 0f : (wl - wh) * WiperNumbers.Levels);
                    // From the bin below k to the one above it.
                    float f = v > 0f ? Mathf.Min(low * v * h, low * 0.45f) : -Mathf.Min(high * -v * h, high * 0.45f);
                    if (k == 0) overLow -= Mathf.Min(f, 0f); else flux[k - 1] -= f;
                    if (k == bins) overHigh += Mathf.Max(f, 0f); else flux[k] += f;
                }
                for (int k = 0; k < bins; k++) { ridge[k] = Mathf.Max(ridge[k] + flux[k], 0f); flux[k] = 0f; }
            }
            // Over the rubber's front when it is too thick: a drop is left ahead, to be taken up again or to run off.
            float most = WiperNumbers.Body * cell * WiperNumbers.Fullest * WiperNumbers.Fullest * 1.6f;
            for (int k = 0; k < bins; k++)
            {
                if (ridge[k] <= most) continue;
                float r = Mathf.Min(Root(ridge[k] - most * 0.8f), 0.0018f);
                if (!Drop(last.A + u * ((k + Rand()) * cell) + m * (WiperNumbers.Rubber + Half(k) * 2f + Contact(r) + 0.004f * Rand()), r, m)) continue;
                ridge[k] -= Cube(r);
            }
            Spill(ref overLow, last.A, -u, m);
            Spill(ref overHigh, last.B, u, m);
        }

        // Off an end: a short fan of drops.
        private void Spill(ref float much, Vector2 end, Vector2 outward, Vector2 ahead)
        {
            for (int k = 0; k < 12; k++)
            {
                float r = Mathf.Lerp(0.0004f, 0.0013f, Rand());
                if (much < Cube(r)) return;
                float out_ = Rand();
                if (!Drop(end + outward * (Contact(r) + 0.001f + 0.013f * out_ * out_) + ahead * (Gauss() * 0.004f), r, outward)) return;
                much -= Cube(r);
            }
        }

        private bool Drop(Vector2 p, float r, Vector2 thrown)
        {
            if (count >= Max) return false;
            int i = Add(p, r);
            float two = 2f * Mathf.Atan2(thrown.y, thrown.x);
            stretch[i] = new Vector2(Mathf.Cos(two), Mathf.Sin(two)) * Mathf.Lerp(0.1f, 0.5f, Rand());
            return true;
        }

        // The blade turns or stops: the ridge stays behind. It does not lie there as a line for long: it draws together in lumps, long and
        // short, each most of it one drop, with bare glass between; where there was much water it slides on ahead before it holds, and the
        // fat ones are past what the glass can hold and run. So it is never the same twice. What little fits in the corner between rubber
        // and glass clings there and goes back with the blade: left behind, it stood as a dotted line along the whole of it.
        private void Leave()
        {
            if (side == 0) return;
            Vector2 u = (where.B - where.A).normalized, m = Left90(u) * side;
            // What stands there from the turn before is touched by the new water and draws together with it: else every turn adds a row
            // of beads too small to run, just out of the blade's reach, until they are a line.
            for (int i = 0; i < count; i++)
            {
                if (speed[i] > 0f || rad[i] <= 0f) continue;
                Vector2 q = pos[i] - where.A;
                float s = Vector2.Dot(q, u), off = Vector2.Dot(q, m);
                if (s < 0f || s >= length || off < -WiperNumbers.Rubber || off > WiperNumbers.Rubber + WiperNumbers.Joins) continue;
                ridge[Mathf.Clamp((int)(s / length * bins), 0, bins - 1)] += Cube(rad[i]);
                rad[i] = 0f;
            }
            Compact();
            float clings = WiperNumbers.Body * (length / bins) * WiperNumbers.Keeps * WiperNumbers.Keeps;
            for (int k = 0; k < bins; k++) { kept[k] = Mathf.Min(ridge[k], clings); ridge[k] -= kept[k]; }
            float cell = length / bins, at = 0f, sway = 0f;
            for (int turns = 0; at < length - 1e-5f && turns < 400; turns++)
            {
                float wide = Half(Mathf.Min((int)(at / cell), bins - 1));
                float reach = Mathf.Clamp(Mathf.Max(wide, 0.0003f) * 12f * Mathf.Exp(0.9f * Gauss()), 0.008f, 0.08f), to = Mathf.Min(at + reach, length);
                if (length - to < 0.003f) to = length;
                float much = 0f;
                for (int k = (int)(at / cell); k < bins && k * cell < to; k++) much += ridge[k] * Mathf.Max(Mathf.Min((k + 1) * cell, to) - Mathf.Max(k * cell, at), 0f) / cell;
                float long_ = to - at, mean = Mathf.Sqrt(much / (WiperNumbers.Body * long_));
                sway = Mathf.Clamp(sway * 0.7f + Gauss() * 0.0008f, -0.002f, 0.002f);
                float ahead = WiperNumbers.Rubber + mean + Mathf.Abs(sway) + 0.008f * Rand() * Mathf.Clamp01(mean / 0.0011f - 0.3f);
                Vector2 middle = where.A + u * (at + long_ * (0.25f + 0.5f * Rand())) + m * ahead;
                if (mean > 0.0004f && Rand() < 0.6f)
                    Trail(where.A + u * (at + long_ * 0.3f * Rand()) + m * (WiperNumbers.Rubber + mean), middle, Mathf.Min(mean, 0.0011f), 0.9f, WiperNumbers.LineLife);
                float left = much;
                for (int j = Rand() < 0.35f ? 0 : 1; j < 2; j++)
                {
                    // The drop, a second where one cannot hold it all, and what tore off on the way.
                    bool main = left == much;
                    float r = Mathf.Min(Root(left * (main ? Mathf.Lerp(0.75f, 1f, Rand()) : Mathf.Lerp(0.3f, 0.8f, Rand()))), MaxRadius * 0.95f);
                    if (r < MinRadius || count >= Max) break;
                    left -= Cube(r);
                    int i = Add(main ? middle : where.A + u * (at + long_ * Rand()) + m * (WiperNumbers.Rubber + mean + 0.003f * Rand() * Rand()), r);
                    float two = 2f * Mathf.Atan2(u.y, u.x);
                    stretch[i] = new Vector2(Mathf.Cos(two), Mathf.Sin(two)) * Mathf.Lerp(0.1f, 0.7f, Rand());
                }
                kept[Mathf.Min((int)((at + to) * 0.5f / cell), bins - 1)] += left;       // too little to make a drop
                at = to;
            }
            for (int k = 0; k < bins; k++) ridge[k] = kept[k];
            side = 0;
        }

        private void Trail(Vector2 from, Vector2 to, float width, float wet, float life)
        {
            if (trackCount >= MaxTracks) return;
            tracks[trackCount++] = new Track { From = from, To = to, Width = width, Wet = wet, Born = now, Life = life };
        }

        // As RainSim.Run, but the water runs along flow, and leaves the glass at the patch's edge.
        private void Run(float dt, float fast)
        {
            Vector2 aside = new Vector2(flow.y, -flow.x);
            float veer = 1f - 0.6f * fast;
            int steps = Mathf.Clamp(Mathf.CeilToInt(runSpeed * 4.2f * dt / 0.02f), 1, 10);
            float h = dt / steps;
            for (int s = 0; s < steps; s++)
            {
                int moving = 0;
                for (int i = 0; i < count; i++)
                {
                    float excess = rad[i] / Holds(i) - 1f;
                    bool runs = speed[i] > 0f ? excess > -0.3f : excess > 0f;
                    if (!runs)
                    {
                        if (speed[i] > 0f) Settle(i);
                        speed[i] = 0f;
                        path[i] = Vector2.zero;
                        continue;
                    }
                    moving++;
                    if (speed[i] <= 0f) anchor[i] = pos[i];
                    float target = runSpeed * Mathf.Pow(Mathf.Clamp(excess, 0.15f, 4f), 0.8f) * pace[i];
                    speed[i] = speed[i] <= 0f ? target * 0.3f : Mathf.Lerp(speed[i], target, 1f - Mathf.Exp(-h * 6f));
                    float step = speed[i] * h, was = lean[i];
                    if (Rand() < step / 0.014f) lean[i] = Mathf.Clamp(Gauss() * 0.3f, -0.8f, 0.8f);
                    float toTrack = OnTrack(pos[i], aside);
                    if (toTrack < 9f) lean[i] = Mathf.Lerp(lean[i], toTrack, 1f - Mathf.Exp(-step / 0.003f));
                    if (Mathf.Abs(lean[i] - was) > 0.1f || (pos[i] - anchor[i]).sqrMagnitude > 0.007f * 0.007f) Settle(i);
                    Vector2 move = (aside * (lean[i] * veer) + flow) * step;
                    pos[i] += move;
                    path[i] = move;
                    fresh[i] = true;
                    if (!Inside(pos[i])) { Left += Cube(rad[i]); rad[i] = speed[i] = 0f; path[i] = Vector2.zero; continue; }
                    float width = TrackWidth(i), had = Cube(rad[i]);
                    wetAt[FineOf(pos[i])] = now;
                    rad[i] = Root(Mathf.Max(had - width * 1.2e-5f * step, 1e-15f));
                    Dried += had - Cube(rad[i]);
                    runOff[i] -= step;
                    shedAt[i] += step;
                    if (shedAt[i] > Mathf.Max(rad[i] * (4f + 14f * Rand()), 0.003f) && count < Max)
                    {
                        shedAt[i] = 0f;
                        float bead = rad[i] * Mathf.Lerp(0.14f, 0.5f, Rand() * Rand());
                        if (bead < 0.0001f) continue;
                        rad[i] = Root(Mathf.Max(Cube(rad[i]) - Cube(bead), 1e-15f));
                        int j = Add(pos[i] - flow * (Contact(rad[i]) * 1.6f), bead);
                        fresh[j] = false;
                    }
                }
                if (moving == 0 && s > 0) break;
                Merge();
            }
            float ease = 1f - Mathf.Exp(-dt * 6f);
            for (int i = 0; i < count; i++)
            {
                if (runOff[i] <= 0f && rad[i] > 0f) { Left += Cube(rad[i]); rad[i] = 0f; }
                float want = speed[i] > 0f ? 1f + Mathf.Clamp(speed[i] / Mathf.Max(runSpeed, 1e-3f), 0f, 3f) * 0.6f + runSpeed : 1f;
                tail[i] = Mathf.Lerp(tail[i], want, ease);
                if (speed[i] > 0f) stretch[i] *= 1f - ease;
            }
            int w = 0;
            for (int i = 0; i < trackCount; i++) if (now - tracks[i].Born < tracks[i].Life * 1.9f) tracks[w++] = tracks[i];
            trackCount = w;
            Compact();
        }

        private float TrackWidth(int i) => Mathf.Clamp(Contact(rad[i]) * 0.42f, 0.00025f, 0.0011f);
        // The stretch it has run since the last kink becomes a track.
        private void Settle(int i)
        {
            if ((pos[i] - anchor[i]).sqrMagnitude > 1e-9f) Trail(anchor[i], pos[i], TrackWidth(i), Mathf.Lerp(0.7f, 1f, shape[i].w), trackLife);
            anchor[i] = pos[i];
        }

        private void Merge()
        {
            int cells = across * down;
            for (int c = 0; c < cells; c++) head[c] = -1;
            for (int i = 0; i < count; i++)
            {
                if (rad[i] <= 0f) continue;
                int c = CellOf(pos[i]);
                next[i] = head[c];
                head[c] = i;
            }
            for (int i = 0; i < count; i++)
            {
                if (!fresh[i] || rad[i] <= 0f) continue;
                fresh[i] = false;
                Vector2 seg = path[i], start = pos[i] - seg, mid = pos[i] - seg * 0.5f;
                float ex = Mathf.Abs(seg.x) * 0.5f + Cell, ey = Mathf.Abs(seg.y) * 0.5f + Cell;
                int cx0 = Mathf.Max((int)((mid.x - ex - x0) / Cell), 0), cx1 = Mathf.Min((int)((mid.x + ex - x0) / Cell), across - 1);
                int cy0 = Mathf.Max((int)((mid.y - ey - y0) / Cell), 0), cy1 = Mathf.Min((int)((mid.y + ey - y0) / Cell), down - 1);
                float segLen2 = seg.sqrMagnitude;
                for (int gy = cy0; gy <= cy1 && rad[i] > 0f; gy++)
                    for (int gx = cx0; gx <= cx1 && rad[i] > 0f; gx++)
                        for (int j = head[gy * across + gx]; j >= 0; j = next[j])
                        {
                            if (j == i || rad[j] <= 0f) continue;
                            Vector2 fromStart = pos[j] - start;
                            float t = segLen2 > 1e-12f ? Mathf.Clamp01(Vector2.Dot(fromStart, seg) / segLen2) : 1f;
                            Vector2 d = fromStart - seg * t;
                            float reach = (Contact(rad[i]) + Contact(rad[j])) * 0.85f;
                            if (d.sqrMagnitude >= reach * reach) continue;
                            int big = rad[i] >= rad[j] ? i : j, small = big == i ? j : i;
                            float vb = Cube(rad[big]), vs = Cube(rad[small]);
                            Vector2 aside = new Vector2(flow.y, -flow.x), toSmall = pos[small] - pos[big], shift = toSmall * (vs / (vb + vs));
                            if (speed[big] > 0f) shift -= aside * (Vector2.Dot(shift, aside) * 0.3f);
                            float two = 2f * Mathf.Atan2(toSmall.y, toSmall.x);
                            stretch[big] = Vector2.ClampMagnitude(stretch[big] * (vb / (vb + vs)) + new Vector2(Mathf.Cos(two), Mathf.Sin(two)) * (0.95f * Mathf.Pow(vs / vb, 0.6f)), 0.95f);
                            speed[big] = Mathf.Max(speed[big], speed[small] * vs / (vb + vs));
                            tail[big] = Mathf.Max(tail[big], 1f);
                            pos[big] += shift;
                            rad[big] = Mathf.Min(Root(vb + vs), MaxRadius);
                            Left += Mathf.Max(vb + vs - Cube(rad[big]), 0f);          // more than a drop can hold runs off
                            grows[big] = Mathf.Max(grows[big], grows[small]);
                            runOff[big] = Mathf.Max(runOff[big], runOff[small]);
                            rad[small] = 0f;
                            if (big != i) break;
                        }
            }
        }

        private void Dry(float dt, float rain, float mist, float fast, float clearing, float snow)
        {
            float shrink = (rain + mist > 0.01f ? 2e-7f : snow > 0f ? 3e-6f : 6e-7f) + 3e-6f * fast;
            float strip = clearing * 0.6f * dt;
            float settle = Mathf.Exp(-dt * 25f);
            // The same crowd on each square metre as RainSim lets on its tile.
            float crowd = Mathf.InverseLerp(0.65f, 0.95f, count / Mathf.Min(RainSim.Crowd * Area, Max)), film = Mathf.Lerp(0.00015f, 0.0004f, crowd);
            float torn = Mathf.Lerp(MaxRadius, 0.0012f, fast);
            for (int i = 0; i < count; i++)
            {
                float had = Cube(rad[i]);
                rad[i] = Mathf.Max(rad[i] - (rad[i] < 0.0002f ? shrink + 4e-6f : shrink) * dt, 0f);
                landed[i] *= settle;
                if (grows[i] > 0f) { float more = Mathf.Min(grows[i], 0.0003f * dt), r = rad[i]; grows[i] -= more; rad[i] += more; fresh[i] = true; Came += Cube(rad[i]) - Cube(r); had += Cube(rad[i]) - Cube(r); }
                if (crowd > 0f && rad[i] < film && Rand() < crowd * dt * 4f) rad[i] = 0f;
                if (rad[i] < MinRadius * 0.8f || rad[i] > torn || (strip > 0f && rad[i] < critical && Rand() < strip)) rad[i] = 0f;
                Dried += had - Cube(rad[i]);
            }
            Compact();
        }

        private void Compact()
        {
            int w = 0;
            for (int i = 0; i < count; i++)
            {
                if (rad[i] <= 0f) continue;
                if (w != i)
                {
                    pos[w] = pos[i]; path[w] = path[i]; anchor[w] = anchor[i]; rad[w] = rad[i]; lean[w] = lean[i]; hold[w] = hold[i]; stretch[w] = stretch[i]; shedAt[w] = shedAt[i];
                    runOff[w] = runOff[i]; pace[w] = pace[i]; shape[w] = shape[i]; speed[w] = speed[i]; tail[w] = tail[i]; fresh[w] = fresh[i]; landed[w] = landed[i]; grows[w] = grows[i];
                }
                w++;
            }
            count = w;
        }

        private int CellOf(Vector2 p) => Mathf.Clamp((int)((p.y - y0) / Cell), 0, down - 1) * across + Mathf.Clamp((int)((p.x - x0) / Cell), 0, across - 1);
        private int FineOf(Vector2 p) => Mathf.Clamp((int)((p.y - y0) / Fine), 0, fineDown - 1) * fineAcross + Mathf.Clamp((int)((p.x - x0) / Fine), 0, fineAcross - 1);

        private float Holds(int i)
        {
            int c = FineOf(pos[i]);
            return critical * hold[i] * grip[c] * (now - wetAt[c] < trackLife ? 0.8f : 1f);
        }

        private float OnTrack(Vector2 p, Vector2 aside)
        {
            p += flow * (Fine * 3f);
            for (int k = 0; k < 5; k++)
            {
                int off = k == 0 ? 0 : k == 1 ? 1 : k == 2 ? -1 : k == 3 ? 2 : -2;
                if (now - wetAt[FineOf(p + aside * (off * Fine))] < trackLife) return off / 3f;
            }
            return 10f;
        }

        // What there is to draw, for the shader's pass 30, three to each: drops as RainSim's; stretches of track (their last is -1);
        // the ridge, along the blade as it is when drawn (its last is -2).
        internal int Fill(Vector4[] to)
        {
            int n = 0;
            float c = flow.x * flow.x - flow.y * flow.y, s = 2f * flow.x * flow.y;       // twice the angle the water runs at
            for (int i = 0; i < count && n / 3 < Instances - MaxBins - 1; i++)
            {
                float big = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.00025f, 0.0014f, rad[i])), still = speed[i] > 0f ? 0.4f : 1f;
                Vector4 own = shape[i];
                own.w *= Mathf.Lerp(0.4f, 1.5f, big) * still;
                Vector2 e = stretch[i];
                to[n++] = new Vector4(pos[i].x, pos[i].y, Contact(rad[i]) * (1f + 0.7f * landed[i]), tail[i]);
                to[n++] = own;
                to[n++] = new Vector4(-(e.x * c + e.y * s), -(e.y * c - e.x * s), big * still, 1f + 0.9f * big);
                if (speed[i] <= 0f || (pos[i] - anchor[i]).sqrMagnitude < 1e-9f) continue;
                Vector2 end = pos[i] - flow * (Contact(rad[i]) * 0.6f);
                to[n++] = new Vector4(anchor[i].x, anchor[i].y, end.x, end.y);
                to[n++] = new Vector4(TrackWidth(i), Mathf.Lerp(0.7f, 1f, shape[i].w), 0f, 0f);
                to[n++] = new Vector4(0f, 0f, 0f, -1f);
            }
            for (int i = 0; i < trackCount && n / 3 < Instances - MaxBins; i++)
            {
                ref Track t = ref tracks[i];
                to[n++] = new Vector4(t.From.x, t.From.y, t.To.x, t.To.y);
                to[n++] = new Vector4(t.Width, t.Wet * Mathf.Exp(-(now - t.Born) / t.Life), 0f, 0f);
                to[n++] = new Vector4(0f, 0f, 0f, -1f);
            }
            if (side != 0 && placed)
                for (int k = 0; k + 1 < bins; k++)
                {
                    float a = Half(k) * lump[k], b = Half(k + 1) * lump[k + 1];
                    if (a + b < 0.0002f) continue;
                    to[n++] = new Vector4((k + 0.5f) / bins, (k + 1.5f) / bins, a, b);
                    to[n++] = new Vector4(side, k, 0f, 0f);
                    to[n++] = new Vector4(0f, 0f, 0f, -2f);
                }
            return n / 3;
        }

        private float Gauss()
        {
            float u = 1f - Rand(), v = Rand();
            return Mathf.Sqrt(-2f * Mathf.Log(u)) * Mathf.Cos(6.283f * v);
        }
    }
}
