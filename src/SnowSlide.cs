using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace CanopyRain
{
    // The snow on the canopy, simulated on the glass as it really is: every flake is a body of its own that lies somewhere
    // on the canopy's surface (read back from the map GlassEdges draws of it) and moves over it.
    //  - it is held by the glass (wet snow clings, the more so the smaller it is, and the glass grips unevenly), and pulled by
    //    its weight, the aircraft's own acceleration and the air, whose drag grows with the square of the speed and comes in gusts;
    //  - once that beats the grip it breaks loose and slides on a film of its own meltwater, which slows it the more the faster
    //    it goes; where the pull slackens or the glass grips it catches again: it creeps, sticks and jerks on;
    //  - it runs into others, shoves them loose and clumps with them; big clumps crumble as the wind tears at them;
    //  - it turns as it slides, leaves a wet trail that others slide along more easily, and gathers against the frame;
    //  - it melts, sooner when rubbed over the glass, into a bead of water that clings and runs by the same rules;
    //  - at speed the wind gets under it, lifts it and carries it off.
    // RainSim steps it on its own thread. All in aircraft space, metres and seconds.
    internal sealed class SnowSlide : IDisposable
    {
        private struct Flake
        {
            public Vector3 At, Way, Facing, Up;     // where, how fast, its own x axis along the glass, straight out of the glass
            public float Radius, Melted, Pace, Age, Kind, Own, Water, Grip, Spin, Off, Bead, Tail;
            public int Crystals, Cell;               // the cell it is in + 1, 0 when it has moved
            public bool Slides;
        }

        internal const int Max = 5000;
        private const int Floats = 5;
        private const int MaxTrails = 3000;
        private const int IdWide = 1024, IdLong = 1536, TrailWide = 1536, TrailLong = 2304;
        private readonly Flake[] flakes = new Flake[Max];
        private int count;
        private float debt;
        private int turn;
        internal float FlakeScale = 3f, MeltTime = 6f, Bright = 0.55f;
        internal float Melts;                       // flakes a square metre that melted away in this step
        internal int Count => shown;
        internal int Sliding { get; private set; }  // for the log
        internal bool Ready => glass != null;

        // The glass: where each point of the map lies, and which way is out.
        internal sealed class Glass
        {
            public Vector4 Middle, Map;
            public int Wide, Long;
            public Vector4[] At;                    // from the middle; w: 1 where there is glass
            public Vector3[] Out;
            public readonly List<int> Places = new List<int>();
            public float Area;
        }
        private Glass glass;
        private volatile Glass next;
        private bool asked;
        private int version = -1;

        // Which flakes are near: cells of the map, a good flake's width across.
        private const int CellsWide = 72, CellsLong = 108;
        private readonly int[] head = new int[CellsWide * CellsLong];
        private readonly int[] after = new int[Max];
        private readonly float[] wetAt = new float[256 * 384];
        private float now = 100f;
        private readonly System.Random random = new System.Random(11);

        private readonly Vector4[] upload = new Vector4[Max * Floats];
        private readonly Vector4[] trails = new Vector4[MaxTrails * 2];
        private int trailCount, trailsShown, shown;
        private float trailFade = 1f, trailLife = 3f;
        private bool trailBlank = true, trailNew;
        private float trailLeft;                    // how much of the trails can still be seen
        private ComputeBuffer buffer, trailBuffer;
        private RenderTexture ids, trailMap;

        private float Rand() => Mathf.Min((float)random.NextDouble(), 0.9999999f);
        private float Rand(float a, float b) => a + (b - a) * Rand();

        private float lookAgain;

        // Main thread, before a step starts: fetches the glass when it has been drawn anew.
        internal void Look(GlassEdges edges, bool wanted)
        {
            if (!wanted || asked || edges.Glass == null || !edges.Glass.IsCreated() || edges.Drawn == version || Time.unscaledTime < lookAgain && version >= 0) return;
            lookAgain = Time.unscaledTime + 0.5f;       // a canopy on the move is drawn anew on every frame
            asked = true;
            version = edges.Drawn;
            Read(edges, g => { asked = false; if (g == null) version = -1; else next = g; });
        }

        // The map as it is now, a few frames later; null when that fails.
        internal static void Read(GlassEdges edges, Action<Glass> done)
        {
            Vector4 middle = edges.Middle, map = edges.Map;
            int wide = edges.Glass.width, length = edges.Glass.height;
            AsyncGPUReadback.Request(edges.Glass, 0, TextureFormat.RGBAFloat, r =>
            {
                if (r.hasError) { done(null); return; }
                var g = new Glass { Middle = middle, Map = map, Wide = wide, Long = length, At = new Vector4[wide * length] };
                NativeArray<Vector4> data = r.GetData<Vector4>();
                data.CopyTo(g.At);
                done(g);
            });
        }

        // Normals and area of a new map (the sim's thread).
        internal static void Prepare(Glass g)
        {
            int w = g.Wide, h = g.Long;
            g.Out = new Vector3[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    if (g.At[i].w < 0.5f) continue;
                    Vector3 p = g.At[i];
                    Vector3 a = Along(g, x, y, 1, 0), b = Along(g, x, y, 0, 1);
                    Vector3 n = Vector3.Cross(a, b);
                    float area = n.magnitude;
                    Vector3 from = new Vector3(p.x, p.y, p.z - Mathf.Clamp(p.z, -g.Middle.w, g.Middle.w));
                    if (area < 1e-9f) { g.Out[i] = from.normalized; continue; }
                    n /= area;
                    g.Out[i] = Vector3.Dot(n, from) < 0f ? -n : n;
                    g.Places.Add(i);
                    g.Area += Mathf.Min(area, 0.002f);
                }
        }

        // The step from one point of the map to the next, over the glass on both sides where it goes on.
        private static Vector3 Along(Glass g, int x, int y, int dx, int dy)
        {
            Vector3 sum = Vector3.zero, here = g.At[y * g.Wide + x];
            float n = 0f;
            for (int k = -3; k <= 3; k += 6)
            {
                int ax = x + dx * k, ay = y + dy * k;
                if (ax < 0 || ay < 0 || ax >= g.Wide || ay >= g.Long) continue;
                Vector4 a = g.At[ay * g.Wide + ax];
                if (a.w < 0.5f || ((Vector3)a - here).sqrMagnitude > 0.0225f) continue;
                sum += ((Vector3)a - here) / k;
                n += 1f;
            }
            return n > 0f ? sum / n : Vector3.zero;
        }

        // As FrostPlace in the shader; p from the middle.
        private static Vector2 Place(Glass g, Vector3 p)
        {
            float run = Mathf.Clamp(p.z, -g.Middle.w, g.Middle.w), qz = p.z - run;
            float side = Mathf.Sqrt(p.x * p.x + qz * qz), far = side > 1e-5f ? Mathf.Atan2(side, p.y) * g.Map.z / side : 0f;
            return new Vector2(p.x * far * g.Map.x + 0.5f, (qz * far + run) * g.Map.y + 0.5f);
        }

        // The point of the map at p, or -1 off the glass (its edge, or glass that lies elsewhere).
        private static int On(Glass g, Vector3 p)
        {
            Vector2 at = Place(g, p);
            int x = (int)(at.x * g.Wide), y = (int)(at.y * g.Long);
            if (!(at.x >= 0f && at.y >= 0f) || x >= g.Wide || y >= g.Long) return -1;
            int i = y * g.Wide + x;
            if (g.At[i].w > 0.5f && ((Vector3)g.At[i] - p).sqrMagnitude < 0.0036f) return i;
            // A slit between two panes that meet is no edge.
            for (int k = 0; k < 4; k++)
            {
                int ax = x + (k == 0 ? 1 : k == 1 ? -1 : 0), ay = y + (k == 2 ? 1 : k == 3 ? -1 : 0), bx = 2 * x - ax, by = 2 * y - ay;
                if (ax < 0 || ay < 0 || ax >= g.Wide || ay >= g.Long || bx < 0 || by < 0 || bx >= g.Wide || by >= g.Long) continue;
                int a = ay * g.Wide + ax, b = by * g.Wide + bx;
                if (g.At[a].w > 0.5f && g.At[b].w > 0.5f && ((Vector3)g.At[a] - p).sqrMagnitude < 0.0036f) return a;
            }
            return -1;
        }

        // How fast a flake lies still again, and what the air does to it, from its size: a patch of wet snow some two fifths as
        // thick as it is wide, at 200 kg/m3, in the slow air close to the glass. A bead of water is five times as dense.
        private const float SnowDrag = 6.9e-4f, BeadDrag = 1.6e-4f;       // m/s2 for each (m/s)2, times 1 / radius
        private const float SnowGrip = 0.06f, BeadGrip = 1.5e-5f;        // m/s2, times 1 / radius; a bead's times 1 / radius squared
        private const float Film = 90f, Rub = 2.2f;                       // the film's drag (1/s), and how it grows with speed (s/m)

        // air: the airflow over the aircraft (aircraft space, m/s); pull: gravity less the aircraft's own acceleration (m/s2);
        // clearing: 0..1 how hard the airflow strips the glass; snow: how thickly it snows, 1 as in a thunderstorm.
        internal void Step(float dt, float snow, Vector3 air, Vector3 pull, float clearing)
        {
            trailCount = 0;
            Melts = 0f;
            Glass fresh = next;
            if (fresh != null)
            {
                next = null;
                Prepare(fresh);
                Vector3 moved = glass != null ? (Vector3)glass.Middle - (Vector3)fresh.Middle : Vector3.zero;
                bool other = glass == null || glass.Wide != fresh.Wide;
                if (other) count = 0; else for (int i = 0; i < count; i++) { flakes[i].At += moved; flakes[i].Cell = 0; }
                glass = fresh;
                trailBlank |= other || moved.sqrMagnitude > 1e-6f;
                Array.Clear(wetAt, 0, wetAt.Length);
            }
            if (glass == null || glass.Places.Count == 0) { count = 0; return; }
            now += dt;
            float speed = air.magnitude, fast = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(8f, 80f, speed));
            trailLife = Mathf.Lerp(1.8f, 0.2f, fast);
            Fall(dt, snow, air, speed, fast, clearing);
            if (strokeCount > 0) Wipe(dt);
            Sort();
            Push(dt, air, speed, pull);
            Meet(dt);
            Move(dt, speed, fast, clearing);
        }

        // Some 60 flakes a second settle on each square metre of still glass in thick snow, most where it faces the falling snow.
        // Flying meets more, smaller ones as they break, and they skid back as they hit.
        private void Fall(float dt, float snow, Vector3 air, float speed, float fast, float clearing)
        {
            debt += 60f * snow * (1f + Mathf.Min(speed, 40f) / 10f) * (1f - 0.9f * clearing) * glass.Area * dt;
            int n = Mathf.Min((int)debt, 400);
            debt -= (int)debt;
            Vector3 coming = (air + Vector3.down * 1.2f).normalized;
            for (int k = 0; k < n && count < Max; k++)
            {
                int i = glass.Places[(int)(Rand() * glass.Places.Count)];
                Vector3 up = glass.Out[i];
                if (Rand() > 0.3f + 0.7f * Mathf.Clamp01(-Vector3.Dot(coming, up) * 1.6f)) continue;
                float mm = Mathf.Min(1.6f - Mathf.Log(1f - Rand() * 0.999f) * 1.9f, 12f);
                float r = Mathf.Min(mm * 0.0005f * FlakeScale * Mathf.Lerp(1f, 0.6f, fast), 0.014f);
                // Anywhere in that point's piece of the glass.
                Vector3 any = new Vector3(Rand() - 0.5f, Rand() - 0.5f, Rand() - 0.5f) * 0.03f;
                any -= up * Vector3.Dot(any, up);
                Vector3 face = Vector3.Cross(up, new Vector3(Rand() - 0.5f, Rand() - 0.5f, Rand() - 0.5f));
                if (face.sqrMagnitude < 1e-6f) continue;
                Vector3 skid = air - up * Vector3.Dot(air, up);
                flakes[count++] = new Flake
                {
                    At = (Vector3)glass.At[i] + any, Up = up, Facing = face.normalized, Radius = r,
                    Way = skid * (0.05f * fast * Rand(0.4f, 1f)), Slides = fast > 0.05f,
                    Pace = Rand(0.7f, 1.4f) / Mathf.Lerp(0.6f, 2f, mm / 12f), Kind = Rand(), Own = Rand(), Grip = 0.5f + 2.4f * Mathf.Pow(Rand(), 1.8f), Spin = Rand(-1f, 1f),
                    Crystals = mm > 2.4f + 1.8f * Rand() ? 2 + (int)(3.99f * Mathf.Clamp01((mm - 2.5f) / 6f)) : 1,
                    Water = Mathf.Clamp(r * Rand(0.11f, 0.15f), 0.00015f, 0.0018f),
                };
            }
        }

        private int CellOf(Vector3 p)
        {
            Vector2 at = Place(glass, p);
            return Mathf.Clamp((int)(at.y * CellsLong), 0, CellsLong - 1) * CellsWide + Mathf.Clamp((int)(at.x * CellsWide), 0, CellsWide - 1);
        }

        private void Sort()
        {
            for (int c = 0; c < head.Length; c++) head[c] = -1;
            for (int i = 0; i < count; i++)
            {
                if (flakes[i].Off > 0f) continue;
                if (flakes[i].Cell == 0) flakes[i].Cell = CellOf(flakes[i].At) + 1;
                int c = flakes[i].Cell - 1;
                after[i] = head[c];
                head[c] = i;
            }
        }

        private static float Bead(in Flake f) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.8f, 1f, f.Melted));
        private static float Contact(float r) => r * 1.35f;     // as RainSim's
        // The water it has given so far.
        private static float Given(in Flake f) => f.Water * Mathf.Pow(Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.12f, 1f, f.Melted)), 1f / 3f);

        // The glass's uneven grip: patches a few centimetres across, and finer ones.
        private static float Patch(Vector3 p) =>
            1f + 0.28f * Mathf.Sin(p.x * 71f + 2.1f * Mathf.Sin(p.z * 43f)) * Mathf.Sin(p.z * 58f + 1.7f * Mathf.Sin(p.y * 67f + p.x * 31f))
               + 0.16f * Mathf.Sin(p.x * 211f + p.y * 97f) * Mathf.Sin(p.z * 187f - p.y * 143f);

        // What pulls at each and what holds it.
        private void Push(float dt, Vector3 air, float speed, Vector3 pull)
        {
            Vector3 along = speed > 0.01f ? air / speed : Vector3.zero;
            Sliding = 0;
            turn++;
            for (int i = 0; i < count; i++)
            {
                ref Flake f = ref flakes[i];
                f.Age += dt;
                if (f.Off > 0f) continue;
                if (!f.Slides && ((i + turn) & 3) != 0) continue;       // those that lie still are looked at in turns
                Vector3 up = f.Up;
                float bead = Bead(f), r = Mathf.Max(f.Radius, 0.0015f), water = Mathf.Max(f.Water, 0.0002f);
                Vector3 flow = along - up * Vector3.Dot(along, up);
                float open = flow.magnitude;                                    // slow where the air comes straight at the glass
                Vector3 to = open > 1e-3f ? flow / open : Vector3.zero;
                // Gusts run back over the canopy with the air and let go whole patches of it at a time.
                float along_ = Vector3.Dot(f.At, along), wave = now * Mathf.Min(speed, 90f) * 0.12f;
                Vector3 side = Vector3.Cross(up, to);
                float gust = 0.6f * Mathf.Sin(along_ * 9f - wave * 9f + 2f * Mathf.Sin(f.At.x * 7f + now * 1.3f)) + 0.4f * Mathf.Sin(along_ * 23f - wave * 23f + f.At.x * 17f);
                float veer = Mathf.Sin(along_ * 14f - wave * 14f + f.At.x * 11f + f.Own * 2f) * 0.13f;
                float u = speed * (0.35f + 0.65f * open) * (1f + 0.22f * gust);
                float drag = Mathf.Lerp(SnowDrag / r, BeadDrag / water, bead) * u * u;
                Vector3 force = (to + side * veer) * drag + (pull - up * Vector3.Dot(pull, up));

                int here = On(glass, f.At);
                float wet = here >= 0 && now - wetAt[here] < trailLife ? 0.65f : 1f;
                float hold = Mathf.Lerp(SnowGrip / r * Mathf.Lerp(0.6f, 1.5f, Mathf.Clamp01(f.Age * 0.6f)) * Mathf.Lerp(1f, 0.45f, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.25f, 0.75f, f.Melted))),
                    BeadGrip / (water * water), bead) * f.Grip * Patch(f.At) * wet;
                if (f.Slides) hold *= 0.6f;
                float strong = force.magnitude;
                if (!f.Slides)
                {
                    if (strong <= hold) continue;
                    f.Slides = true;
                }
                Sliding++;
                // Against the way it goes: friction, and the film.
                float v = f.Way.magnitude;
                Vector3 back = v > 1e-4f ? f.Way / v : force / Mathf.Max(strong, 1e-4f);
                float film = Mathf.Lerp(Film, 60f, bead) * Mathf.Lerp(0.55f, 2f, f.Own * f.Own) * (1f + Mathf.Lerp(Rub, 14f, bead) * v);
                Vector3 way = (f.Way + force * dt) / (1f + film * dt);
                float stop = hold * dt / (1f + film * dt), left = Vector3.Dot(way, back);
                way -= back * Mathf.Min(Mathf.Max(left, 0f), stop);
                // It takes a moment to gather way: the film has to spread under it.
                f.Way = Vector3.Lerp(f.Way, way, 1f - Mathf.Exp(-dt * 14f));
                if (f.Way.sqrMagnitude < 9e-6f && strong < hold * 1.5f) { f.Way = Vector3.zero; f.Slides = false; }
            }
        }

        // A wiper's way over the glass since the last step (aircraft space).
        internal struct Stroke { public Vector3 A0, B0, A1, B1; }
        private readonly Stroke[] strokes = new Stroke[64];
        private int strokeCount;

        // Main thread, between steps.
        internal void Swept(Stroke[] from, int many)
        {
            if (many == 0 && strokeCount == 0) return;
            strokeCount = Mathf.Min(many, strokes.Length);
            Array.Copy(from, strokes, strokeCount);
        }

        // A wiper shoves the snow it meets ahead of it, and leaves it where it turns; much of it goes over the side on the way. Beads it
        // takes up. Ice stays: rubber does nothing to it.
        private void Wipe(float dt)
        {
            for (int k = 0; k < strokeCount; k++)
            {
                Stroke w = strokes[k];
                Vector3 middle = glass.Middle, u = w.B1 - w.A1, gone = (w.A1 + w.B1 - w.A0 - w.B0) * 0.5f;
                float length = u.magnitude;
                if (length < 1e-3f) continue;
                u /= length;
                gone -= u * Vector3.Dot(gone, u);
                float far = gone.magnitude;
                if (far < 1e-6f) continue;
                Vector3 m = gone / far, n = Vector3.Cross(u, m);
                for (int i = 0; i < count; i++)
                {
                    ref Flake f = ref flakes[i];
                    if (f.Off > 0f || f.Water <= 0f) continue;
                    Vector3 p = f.At + middle, q = p - w.A1;
                    float s = Vector3.Dot(q, u), wide = f.Melted >= 1f ? 0f : f.Radius * 0.5f, ahead = Vector3.Dot(q, m);
                    if (s < -wide || s > length + wide || ahead > wide || Vector3.Dot(p - w.A0, m) < -0.003f || Mathf.Abs(Vector3.Dot(q, n)) > 0.05f) continue;
                    if (f.Melted >= 1f || Rand() < (wide - ahead) * 2.5f) { f.Water = 0f; continue; }
                    f.At += m * (wide - ahead);
                    f.Way = m * Mathf.Min(far / Mathf.Max(dt, 1e-3f) * 0.3f, 0.4f);
                    f.Slides = true;
                    f.Cell = 0;
                }
            }
            strokeCount = 0;
        }

        // Those that touch: snow shoves snow, and they go on together; beads run into one.
        private void Meet(float dt)
        {
            float share = 1f - Mathf.Exp(-dt * 25f);
            for (int i = 0; i < count; i++)
            {
                if (!flakes[i].Slides || flakes[i].Off > 0f) continue;
                Vector2 at = Place(glass, flakes[i].At);
                int cx = (int)(at.x * CellsWide), cy = (int)(at.y * CellsLong);
                for (int y = Mathf.Max(cy - 1, 0); y <= Mathf.Min(cy + 1, CellsLong - 1); y++)
                    for (int x = Mathf.Max(cx - 1, 0); x <= Mathf.Min(cx + 1, CellsWide - 1); x++)
                        for (int j = head[y * CellsWide + x]; j >= 0; j = after[j])
                        {
                            if (j == i) continue;
                            ref Flake a = ref flakes[i];
                            ref Flake b = ref flakes[j];
                            if (b.Off > 0f || a.Off > 0f || a.Water <= 0f || b.Water <= 0f) continue;
                            Vector3 d = b.At - a.At;
                            bool wetA = a.Melted >= 1f, wetB = b.Melted >= 1f;
                            float ra = wetA ? Contact(a.Water) : a.Radius * (1f - 0.5f * a.Melted), rb = wetB ? Contact(b.Water) : b.Radius * (1f - 0.5f * b.Melted);
                            float reach = (ra + rb) * 0.8f, far2 = d.sqrMagnitude;
                            if (far2 >= reach * reach) continue;
                            float ma = a.Water * a.Water * a.Water, mb = b.Water * b.Water * b.Water, part = mb / (ma + mb);
                            Vector3 both = a.Way * (1f - part) + b.Way * part;
                            if (wetA || wetB)
                            {
                                // Water is taken up: by the snow, or by the bigger bead.
                                bool into = wetA && (!wetB || mb > ma);         // a goes into b
                                ref Flake keep = ref (into ? ref b : ref a);
                                ref Flake gone = ref (into ? ref a : ref b);
                                keep.Water = Mathf.Min(Mathf.Pow(ma + mb, 1f / 3f), 0.0022f);
                                if (keep.Melted < 1f) keep.Melted = Mathf.Min(keep.Melted + 0.1f, 0.99f);
                                else { keep.At += (gone.At - keep.At) * (into ? 1f - part : part); keep.Cell = 0; }
                                keep.Way = both;
                                keep.Slides = true;
                                gone.Water = 0f;
                                if (into) break;
                                continue;
                            }
                            float far = Mathf.Sqrt(far2);
                            Vector3 n = far > 1e-5f ? d / far : a.Facing;
                            float closing = Vector3.Dot(a.Way - b.Way, n);
                            if (closing > 0.004f || b.Slides)
                            {
                                // Wet snow does not bounce: what it runs into comes along, a loose one sooner than one that lies fast.
                                float yields = b.Slides ? 1f : Mathf.Clamp01(closing * 12f / Mathf.Max(b.Grip, 0.3f));
                                a.Way = Vector3.Lerp(a.Way, both, share);
                                if (yields > 0.3f) { b.Way = Vector3.Lerp(b.Way, both, share * yields); b.Slides = true; }
                            }
                            // They pack together, but not into one another.
                            float deep = Mathf.Max(reach * 0.75f - far, 0f) * Mathf.Min(dt * 12f, 0.5f);
                            a.At -= n * (deep * (b.Slides ? part : 1f));
                            a.Cell = 0;
                            if (b.Slides) b.Cell = 0;
                            if (b.Slides) b.At += n * (deep * (1f - part));
                            float spun = Vector3.Dot(Vector3.Cross(n, a.Way - b.Way), a.Up) * 4f;
                            a.Spin = Mathf.Clamp(a.Spin + spun * dt * 20f, -3f, 3f);
                        }
            }
        }

        private void Move(float dt, float speed, float fast, float clearing)
        {
            int w = 0, had = count;
            int melted = 0;
            for (int k = 0; k < had; k++)
            {
                Flake f = flakes[k];
                if (f.Water <= 0f) continue;                    // taken up by another
                if (f.Off > 0f)
                {
                    // In the air: it is gone in a blink.
                    f.Off += dt;
                    if (f.Off > 0.22f) continue;
                    f.At += f.Way * dt;
                    f.Radius *= Mathf.Exp(-dt * 2f);
                    flakes[w++] = f;
                    continue;
                }
                float v = f.Slides ? f.Way.magnitude : 0f;
                float rate = f.Pace * (1f + fast + 2f * Mathf.Min(v, 1f)) / Mathf.Max(MeltTime, 0.2f);
                if (f.Melted < 1f)
                {
                    if (f.Age > 0.25f) f.Melted += rate * dt;
                    if (f.Melted >= 1f) { f.Melted = 1f; melted++; }
                }
                else
                {
                    // The bead dries, or soaks into the film.
                    f.Water -= (0.00006f + 0.0003f * fast) * dt;
                    if (f.Water < 0.00016f || (clearing > 0f && Rand() < clearing * dt * 1.5f)) continue;
                }

                if (f.Slides && v > 1e-5f)
                {
                    Vector3 from = f.At, to = f.At + f.Way * dt;
                    int on = On(glass, to);
                    if (on < 0)
                    {
                        // The frame. In a wind it goes over it and away; else it gathers there, or slides on along it.
                        if (speed > 14f && Rand() < dt * speed) { Lift(ref f, speed); flakes[w++] = f; continue; }
                        Vector3 aside = Vector3.Cross(f.Up, f.Way) * (f.Own < 0.5f ? 0.5f : -0.5f);
                        on = On(glass, from + aside * dt);
                        if (on >= 0) { to = from + aside * dt; f.Way = Vector3.Lerp(f.Way, aside, 0.3f); }
                        else { to = from; on = On(glass, from); f.Way *= 0.5f; }
                        if (on < 0) continue;                   // the glass has moved away from under it
                    }
                    // Down onto the glass, and everything it has turned with it. The map is only as fine as its points: along the
                    // glass it goes by its own reckoning.
                    Vector3 up = Vector3.Lerp(f.Up, glass.Out[on], 1f - Mathf.Exp(-(to - from).magnitude * 60f)).normalized;
                    to += glass.Out[on] * Vector3.Dot((Vector3)glass.At[on] - to, glass.Out[on]);
                    f.At = to;
                    f.Cell = 0;
                    f.Up = up;
                    f.Way -= up * Vector3.Dot(f.Way, up);
                    float turn = f.Spin * Mathf.Min(v / Mathf.Max(f.Radius, 0.002f), 25f) * 0.35f * dt;
                    f.Facing += Vector3.Cross(up, f.Facing) * turn;
                    f.Facing = (f.Facing - up * Vector3.Dot(f.Facing, up)).normalized;
                    f.Spin *= Mathf.Exp(-dt * 0.5f);
                    if (Rand() < v * dt / 0.03f) f.Spin = Mathf.Clamp(f.Spin + Rand(-0.6f, 0.6f), -2f, 2f);

                    // Where it has been the glass is wet: snow leaves a smear as wide as its middle, a bead a thread.
                    float wide = f.Melted >= 1f ? Mathf.Clamp(Contact(f.Water) * 0.5f, 0.0008f, 0.0016f) : Mathf.Lerp(0.12f, 0.3f, Mathf.Clamp01(f.Melted * 2f)) * f.Radius;
                    float much = f.Melted >= 1f ? 0.85f : Mathf.Lerp(0f, 0.8f, Mathf.InverseLerp(0.1f, 0.6f, f.Melted) * Mathf.Lerp(0.6f, 1f, f.Own));
                    if (trailCount < MaxTrails && v > 0.004f && much > 0.1f)
                    {
                        trails[trailCount * 2] = new Vector4(from.x, from.y, from.z, Mathf.Max(wide, 0.0011f));
                        trails[trailCount++ * 2 + 1] = new Vector4(to.x, to.y, to.z, much);
                    }
                    wetAt[on] = now;

                    // The wind gets under it, a dry and big one first; clumps lose crystals before that.
                    float tear = Mathf.InverseLerp(18f, 90f, speed);
                    if (tear > 0f && f.Melted < 1f)
                    {
                        if (f.Crystals > 2 && count < Max && had + 8 < Max && Rand() < tear * 6f * dt)
                        {
                            Flake crumb = f;
                            f.Crystals = f.Crystals - 1;
                            float keep = 0.86f;
                            crumb.Radius = f.Radius * 0.5f;
                            crumb.Water *= 0.6f;
                            f.Water *= 0.92f;
                            f.Radius *= keep;
                            crumb.Cell = 0;
                            crumb.Crystals = 1;
                            crumb.Kind = Rand();
                            crumb.Own = Rand();
                            crumb.Grip = Rand(0.8f, 1.7f);
                            crumb.Way = f.Way * 0.5f;
                            crumb.At -= f.Way.normalized * f.Radius * 0.9f;
                            if (On(glass, crumb.At) >= 0) spare.Add(crumb);
                        }
                        if (Rand() < tear * tear * 9f * (1f - 0.6f * f.Melted) * Mathf.Clamp(f.Radius / 0.005f, 0.5f, 2f) * dt) Lift(ref f, speed);
                    }
                }
                flakes[w++] = f;
            }
            foreach (Flake c in spare) if (w < Max) flakes[w++] = c;
            spare.Clear();
            count = w;
            Melts = melted / Mathf.Max(glass.Area, 0.1f);

            float ease = 1f - Mathf.Exp(-dt * 10f);
            for (int i = 0; i < count; i++)
            {
                ref Flake f = ref flakes[i];
                f.Bead = f.Melted < 1f ? Given(f) : f.Water;
                float v = f.Way.magnitude;
                // Drawn out by its own way: slush smears, a bead grows a tail, and past a metre a second it is a blur.
                float want = f.Melted >= 1f ? Mathf.Min(v * 5f, 2.2f) : Mathf.Min(v * Mathf.Lerp(0.25f, 1.1f, f.Melted) + v * 0.012f / Mathf.Max(f.Radius, 0.002f), 5f);
                f.Tail = f.Off > 0f ? Mathf.Max(f.Tail, want) : Mathf.Lerp(f.Tail, want, ease);
            }
        }
        private readonly List<Flake> spare = new List<Flake>(64);

        private void Lift(ref Flake f, float speed)
        {
            f.Off = 1e-4f;
            Vector3 way = f.Way.sqrMagnitude > 1e-8f ? f.Way.normalized : f.Facing;
            f.Way = way * Mathf.Max(f.Way.magnitude, speed * 0.05f);
        }

        internal void Fade(float dt) => trailFade *= Mathf.Exp(-dt / trailLife);

        // Main thread, between steps.
        internal void Upload()
        {
            if (buffer == null) buffer = new ComputeBuffer(Max * Floats, 16);
            shown = 0;
            trailsShown = trailCount;
            trailNew = true;
            if (glass == null) return;
            for (int i = 0; i < count; i++)
            {
                ref Flake f = ref flakes[i];
                Vector3 at = f.At + (Vector3)glass.Middle, side = Vector3.Cross(f.Up, f.Facing);
                float lands = Mathf.Clamp01(f.Age / 0.1f), shows = lands * Mathf.Clamp01(1f - f.Off / 0.22f);
                float bead = f.Off > 0f ? 0f : f.Bead < 0.00012f ? 0f : Contact(f.Bead);
                if (f.Off > 0f && f.Melted >= 1f) continue;
                float v = f.Way.magnitude;
                Vector2 way = v > 1e-5f ? new Vector2(Vector3.Dot(f.Way, f.Facing), Vector3.Dot(f.Way, side)) / v * f.Tail : new Vector2(f.Tail, 0f);
                int n = shown++ * Floats;
                upload[n] = new Vector4(at.x, at.y, at.z, f.Radius * Mathf.Lerp(1.2f, 1f, lands));
                upload[n + 1] = new Vector4(f.Facing.x, f.Facing.y, f.Facing.z, Mathf.Clamp01(f.Melted));
                upload[n + 2] = new Vector4(side.x, side.y, side.z, bead);
                upload[n + 3] = new Vector4(way.x, way.y, f.Kind, f.Own);
                upload[n + 4] = new Vector4(f.Crystals, shows, 0f, 0f);
            }
            for (int i = 0; i < trailCount; i++)
            {
                Vector4 m = glass.Middle;
                m.w = 0f;
                trails[i * 2] += m;
                trails[i * 2 + 1] += m;
            }
            if (trailBuffer == null) trailBuffer = new ComputeBuffer(MaxTrails * 2, 16);
            if (shown > 0) buffer.SetData(upload, 0, 0, shown * Floats);
            if (trailCount > 0) trailBuffer.SetData(trails, 0, 0, trailCount * 2);
            trailCount = 0;
            if (shown == 0 && trailsShown == 0) return;
            if (ids == null) ids = Texture("CanopyRain snow", IdWide, IdLong, RenderTextureFormat.RGFloat, FilterMode.Point);
            if (trailMap == null) { trailMap = Texture("CanopyRain snow trails", TrailWide, TrailLong, RenderTextureFormat.RHalf, FilterMode.Bilinear); trailBlank = true; }
        }

        private static RenderTexture Texture(string name, int wide, int length, RenderTextureFormat format, FilterMode filter)
        {
            var t = new RenderTexture(wide, length, 0, format, RenderTextureReadWrite.Linear) { name = name, wrapMode = TextureWrapMode.Clamp, filterMode = filter, useMipMap = false, hideFlags = HideFlags.HideAndDontSave };
            t.Create();
            return t;
        }

        private static readonly int BufId = Shader.PropertyToID("_RainSnowBuf"), MapId = Shader.PropertyToID("_RainSnowMap"), OnId = Shader.PropertyToID("_RainIceOn"),
            SizeId = Shader.PropertyToID("_RainSnowSize"), TrailId = Shader.PropertyToID("_RainSnowTrail"), TrailBufId = Shader.PropertyToID("_RainSnowTrailBuf"),
            FadeId = Shader.PropertyToID("_RainTrackFade");
        private const int FadePass = 9, IdPass = 23, TrailPass = 28;

        internal void Draw(CommandBuffer cmd, Material material)
        {
            if (buffer != null) cmd.SetGlobalBuffer(BufId, buffer);      // the glass has it in its shader, snow or none
            if (trailMap != null && (trailNew || trailBlank))
            {
                trailLeft = trailsShown > 0 ? 1f : trailLeft * trailFade;
                bool blank = trailBlank || (trailLeft < 0.02f && trailLeft > 0f);
                if (blank || trailLeft > 0f)
                {
                    cmd.SetRenderTarget(trailMap);
                    if (blank) cmd.ClearRenderTarget(false, true, Color.clear);
                    else
                    {
                        cmd.SetGlobalFloat(FadeId, trailFade);
                        cmd.DrawProcedural(Matrix4x4.identity, material, FadePass, MeshTopology.Triangles, 3);
                    }
                }
                if (trailLeft < 0.02f) trailLeft = 0f;
                if (trailsShown > 0)
                {
                    cmd.SetGlobalBuffer(TrailBufId, trailBuffer);
                    cmd.SetGlobalVector(SizeId, new Vector4(TrailWide, TrailLong, 0f, 0f));
                    cmd.DrawProcedural(Matrix4x4.identity, material, TrailPass, MeshTopology.Triangles, trailsShown * 6);
                }
                trailsShown = 0;
                trailFade = 1f;
                trailNew = trailBlank = false;
                cmd.SetGlobalTexture(TrailId, trailMap);
            }
            bool any = shown > 0 && ids != null;
            cmd.SetGlobalFloat(OnId, any || trailLeft > 0f ? Mathf.Max(Bright, 0.01f) : 0f);
            if (ids == null || !(any || trailLeft > 0f)) return;
            cmd.SetRenderTarget(ids);
            cmd.ClearRenderTarget(false, true, Color.clear);
            cmd.SetGlobalVector(SizeId, new Vector4(IdWide, IdLong, 0f, 0f));
            if (any) cmd.DrawProcedural(Matrix4x4.identity, material, IdPass, MeshTopology.Triangles, shown * 6);
            cmd.SetGlobalTexture(MapId, ids);
        }

        internal void Clear()
        {
            count = shown = trailCount = trailsShown = 0;
            debt = trailLeft = 0f;
            glass = next = null;                    // it may be another aircraft's from here on
            version = -1;
            trailBlank = true;
        }

        public void Dispose()
        {
            Shader.SetGlobalFloat(OnId, 0f);
            buffer?.Release();
            trailBuffer?.Release();
            buffer = trailBuffer = null;
            if (ids != null) { ids.Release(); UnityEngine.Object.DestroyImmediate(ids); ids = null; }
            if (trailMap != null) { trailMap.Release(); UnityEngine.Object.DestroyImmediate(trailMap); trailMap = null; }
        }
    }
}
