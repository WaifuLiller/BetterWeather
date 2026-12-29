using System;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace CanopyRain
{
    // The water on the glass, simulated: the same model as Reference/rain_sim.py (the Blender reference).
    // A repeating 0.5 m tile of glass in flow space: the water is driven towards +y (down the glass by gravity when slow,
    // back with the airflow at speed); the glass shader turns the tile to each part of the canopy's own flow direction.
    //  - raindrops land at random, mostly small, the odd big one; more and smaller at speed;
    //  - a drop clings (surface tension pins it) until the push on it beats the pinning: gravity grows with its volume,
    //    drag with its area, pinning only with its width, so big drops go first, and at speed nearly all of them;
    //  - running drops wander a little sideways, leave small beads behind, sweep up what they touch and run off the glass;
    //  - drops that touch merge, and stay lopsided where the glass holds them; drops dry slowly, faster at speed;
    //  - no two drops hold alike, and the glass has patches that grip and patches that do not, so some drops grow fat
    //    before they go while others leave early, and runners slow, stop and set off again;
    //  - a runner leaves a wet track, kinked where it veered; later runners follow it; it thins and breaks into beads.
    // Matched to photographs of rain on windscreens (parked).
    // Drawn each frame into a height map (RainPass, shader pass 2) that the glass shader reads.
    // Glass that lies nearly level (LevelGlass) has a tile of its own, by Reference/LEVEL_LOOK.md: little drives the water there, so drops grow
    // bigger and flatter before they run, those that touch stay as they lie and make a lopsided pool, and few run, slowly, whichever way Drive goes.
    internal sealed class RainSim : IDisposable
    {
        internal const float Tile = 0.5f;
        internal const int Resolution = 2048;
        private const int Max = 14000;
        private const float Cell = 0.008f;                     // merge grid: two touching drops are never two cells apart
        private const int Cells = (int)(Tile / Cell);          // 62
        private const float MinRadius = 0.00008f, MaxRadius = 0.0023f, MaxLevel = 0.0027f;   // the biggest about 6 mm across; lying flat, 10 mm

        private readonly Vector2[] pos = new Vector2[Max];
        private readonly Vector2[] path = new Vector2[Max];     // how far it moved this sub-step: it sweeps up all along it
        private readonly float[] rad = new float[Max];         // radius of the sphere of the same volume (m)
        private readonly float[] lean = new float[Max];        // how far it veers sideways as it runs (slope)
        private readonly float[] hold = new float[Max];        // how well it clings, as drops on real glass differ
        private readonly Vector2[] stretch = new Vector2[Max]; // out of round: size, and twice the angle of its long axis
        private readonly float[] shedAt = new float[Max];      // distance run since the last bead left behind (m)
        private readonly float[] runOff = new float[Max];      // distance left before it runs off the glass (m)
        private readonly float[] pace = new float[Max];        // its own pace, as drops on real glass differ
        private readonly Vector4[] shape = new Vector4[Max];   // its own ragged outline (three phases, raggedness)
        private readonly float[] speed = new float[Max];       // how fast it is running now (m/s): it speeds up and slows down smoothly
        private readonly float[] tail = new float[Max];        // its teardrop's length (radii), eased
        private readonly float[] landed = new float[Max];      // 1 as it hits, gone in a tenth of a second: it lands spread flat
        private readonly float[] grows = new float[Max];       // how much its radius has still to grow (m)
        private readonly bool[] fresh = new bool[Max];         // landed or moved this step: check it for merging
        private int count;

        // What drives the water, in the tile: gravity along the glass (sine of its tilt) and the air's drag. The tile was made for 45 degrees.
        internal const float Usual = 0.7071f;
        internal Vector2 Drive = new Vector2(0f, Usual);
        private Vector2 way = new Vector2(0f, 1f), side = new Vector2(1f, 0f);
        private float driven = 1f;                             // how strongly, 1 as at 45 degrees
        private readonly bool level;
        private readonly float most;                           // the biggest radius
        // Level glass only: the pool a drop is part of, by its biggest drop; that pool's size (radius of one drop as big); how it still shivers.
        private readonly int[] pool, moved;
        private readonly float[] bulk, shiver;

        private readonly int[] head = new int[Cells * Cells];
        private readonly int[] next = new int[Max];
        // What the picture shows, and what the running step fills for the next: they change places on the main thread.
        private Vector4[] upload = new Vector4[Max * 3], filling = new Vector4[Max * 3];
        private int filled;
        private float waterFilled;
        private ComputeBuffer buffer;
        private RenderTexture map;

        // The wet tracks: the stretches run since the last picture, drawn into a map of their own that fades.
        private const int MaxTracks = 6000;
        private readonly Vector4[] tracks = new Vector4[MaxTracks * 2];
        private ComputeBuffer trackBuffer;
        private RenderTexture trackMap;
        private int trackCount, tracksShown;
        private float trackLife = 2.5f, trackFade = 1f;
        private bool tracksNew, tracksBlank = true;
        private Vector2 wayShown = new Vector2(0f, 1f);

        // The same tracks coarsely, for the runners: when each 2 mm of glass was last run over. And the glass's grip.
        private const int Coarse = 250;
        private readonly float[] wetAt = new float[Coarse * Coarse];
        private readonly float[] grip = new float[Coarse * Coarse];
        private float now = 100f;
        private readonly System.Random random = new System.Random(7);
        private float spawnDebt;
        private float runSpeed, critical;

        // It runs on another thread, a step behind the picture: each frame shows the finished step and starts the next.
        private Task job;
        private float owed;
        private int shown;

        // Snow on the canopy: simulated on the glass itself, and drawn from there. As it melts away, drops grow here.
        internal readonly SnowSlide Snow;                       // none on the level tile, which is told what melted
        internal float Melting;
        internal Vector3 SnowAir, SnowPull = Vector3.down * 9.81f;       // the airflow, and gravity less the aircraft's own acceleration (aircraft space)
        private float meltDebt;
        internal int Flakes => Snow?.Count ?? 0;
        internal float Melted { get; private set; }     // flakes a square metre that melted since the last frame

        // A wiper went over the canopy, from one place to another (aircraft space): the snow it met goes with it.
        internal void Wipe(Vector3 a0, Vector3 b0, Vector3 a1, Vector3 b1)
        {
            if (Snow.Count > 0 && strokeCount < strokes.Length) strokes[strokeCount++] = new SnowSlide.Stroke { A0 = a0, B0 = b0, A1 = a1, B1 = b1 };
        }
        private readonly SnowSlide.Stroke[] strokes = new SnowSlide.Stroke[64];
        private int strokeCount;

        internal int Count => shown;             // in the buffer, to draw
        internal float Water { get; private set; }      // on a square metre of it (radius cubed)

        // The drops it shows now: where on the tile, and how big. How many.
        internal int Copy(Vector4[] to)
        {
            for (int i = 0; i < shown; i++) { Vector4 d = upload[i * 3]; to[i] = new Vector4(d.x, d.y, d.z / 1.35f, 0f); }
            return shown;
        }
        internal const int Most = Max;
        internal ComputeBuffer Buffer => buffer;
        internal RenderTexture Map => map;

        // Never exactly 1: rounding to a float gives 1 about once in 30 million, and Gauss would then be infinite.
        private float Rand() => Mathf.Min((float)random.NextDouble(), 0.9999999f);
        // A drop sitting on glass spreads wider than its sphere; on level glass a big one lies as flat as a puddle, 2.1 mm high.
        private float Contact(float r) => level ? Mathf.Sqrt(1.8225f * r * r + 635f * r * r * r) : r * 1.35f;

        internal RainSim(bool level = false)
        {
            this.level = level;
            most = level ? MaxLevel : MaxRadius;
            if (level) { pool = new int[Max]; moved = new int[Max]; bulk = new float[Max]; shiver = new float[Max]; }
            else Snow = new SnowSlide();
            MakeGrip();
        }

        // Once a frame, from the main thread. Throws what a step threw.
        internal void Advance(float dt, float rain, float mist, float airspeed, float clearing, float snow = 0f)
        {
            owed = Mathf.Min(owed + dt, 0.05f);
            Melted = 0f;
            if (job != null && !job.IsCompleted) return;
            Task done = job;
            job = null;
            if (done != null && done.IsFaulted) throw done.Exception.GetBaseException();
            Upload();
            if (Snow != null)
            {
                Melted = Snow.Melts;
                Snow.Swept(strokes, strokeCount);
            }
            strokeCount = 0;
            float step = owed;
            owed = 0f;
            trackFade *= Mathf.Exp(-step / trackLife);
            Snow?.Fade(step);
            float driving = Mathf.Clamp(Drive.magnitude, 0f, Usual);
            if (driving > 0.01f) { way = Drive.normalized; side = new Vector2(way.y, -way.x); }
            driven = Mathf.Max(driving, 0.05f) / Usual;
            float melting = Snow == null ? Melting : 0f;
            Vector3 air = SnowAir, pull = SnowPull;
            job = Task.Run(() => { Step(step, rain, mist, airspeed, clearing, snow, air, pull, melting); Fill(); });
        }

        private void Finish()
        {
            try { job?.Wait(); } catch (AggregateException) { }
            job = null;
        }

        // rain: 0..1 here and now; mist: cloud mist 0..1 (fine droplets); airspeed: m/s through the air;
        // clearing: 0..1, how hard the airflow is stripping the glass; snow: how thickly it snows (1: as a thunderstorm would rain).
        internal void Step(float dt, float rain, float mist, float airspeed, float clearing, float snow = 0f, Vector3 air = default, Vector3 pull = default, float melting = 0f)
        {
            dt = Mathf.Min(dt, 0.05f);
            float fast = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(8f, 80f, airspeed));
            critical = Critical(fast);
            runSpeed = RunSpeed(fast);
            trackLife = TrackLife(fast);
            if (level)
            {
                critical *= Mathf.Pow(driven, -0.55f);
                runSpeed *= Mathf.Pow(driven, 0.33f);
                trackLife *= Mathf.Min(1f / Mathf.Sqrt(driven), 3f);
            }
            trackCount = 0;
            now += dt;

            Land(dt, rain, mist, airspeed, fast);
            Snow?.Step(dt, snow, air, pull, clearing);
            if (Snow != null) melting = Snow.Melts;
            if (melting > 0f || meltDebt > 0f) Melt(dt, melting);
            Run(dt, fast);
            Dry(dt, rain, mist, fast, clearing, snow);
        }

        // What the glass a wiper sweeps (WiperSim) shares. fast: 0 slow .. 1 at speed.
        internal static float Critical(float fast) => Mathf.Lerp(0.00105f, 0.00025f, fast);       // drops bigger than this run (about 3 mm across parked), more or less
        internal static float RunSpeed(float fast) => Mathf.Lerp(0.09f, 0.7f, fast);
        internal static float TrackLife(float fast) => Mathf.Lerp(2.6f, 0.25f, fast);
        internal const float Crowd = Max / (Tile * Tile);      // the most drops on a square metre

        // The size of a drop that lands: luck 0..1; misty: a droplet of cloud.
        internal static float Falls(float luck, bool misty, float rain, float fast)
        {
            float mean = 0.0005f * 1.3f / RainPhysics.Slope(rain), broken = Mathf.Lerp(1f, 0.6f, fast);      // radius over 0.15 mm
            float e = -Mathf.Log(1f - luck * 0.999f);
            return Mathf.Clamp(misty ? e * 0.00012f : (0.00015f + e * mean) * broken, MinRadius, 0.0022f);
        }

        // Where the snow melts the glass gets wet: some of its water ends up in drops, which grow slowly out of the film.
        private void Melt(float dt, float melting)
        {
            meltDebt += melting * 0.6f * Tile * Tile;
            for (; meltDebt >= 1f; meltDebt--)
            {
                if (count >= Max) continue;
                int i = Add(new Vector2(Rand() * Tile, Rand() * Tile), 0.00012f);
                grows[i] = Mathf.Lerp(0.0002f, 0.0014f, Rand() * Rand());
            }
        }

        // Impacts, from the same rain as the streaks outside (RainPhysics): a storm lands some 5000 drops a second on each
        // square metre of still glass, over a millimetre across on average; flying into it sweeps up far more, broken smaller.
        private void Land(float dt, float rain, float mist, float airspeed, float fast)
        {
            float falling = RainPhysics.Hits(rain, Mathf.Min(airspeed, 35f)) * Stays;
            float perSquareMetre = falling + 2500f * mist;
            spawnDebt += perSquareMetre * Tile * Tile * dt;
            int n = Mathf.Min((int)spawnDebt, 700);
            spawnDebt -= (int)spawnDebt;
            float misty = perSquareMetre > 0f ? 2500f * mist / perSquareMetre : 0f;
            for (int k = 0; k < n && count < Max; k++)
            {
                float r = Falls(Rand(), Rand() < misty, rain, fast);
                Vector2 at = new Vector2(Rand() * Tile, Rand() * Tile);
                landed[Add(at, r)] = 1f;
                // A big one spatters: fine specks scattered round it.
                if (r < 0.0007f) continue;
                for (int s = (int)(Rand() * 6f); s > 0 && count < Max; s--)
                {
                    float a = Rand() * 6.283f, away = Contact(r) * (1.6f + 3.5f * Rand() * Rand());
                    Add(new Vector2(Wrap(at.x + Mathf.Cos(a) * away), Wrap(at.y + Mathf.Sin(a) * away)), Mathf.Lerp(0.00009f, 0.00022f, Rand() * Rand()));
                }
            }
        }

        // The share of the rain that stays where it lands; the rest bounces off as spray.
        internal const float Stays = 0.3f;

        private int Add(Vector2 p, float r)
        {
            int i = count++;
            pos[i] = p;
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
            if (level) { pool[i] = i; bulk[i] = r; shiver[i] = 0f; }
            return i;
        }

        // Running drops, in a few sub-steps; each sweeps up everything along the path it moved.
        private void Run(float dt, float fast)
        {
            float fastest = runSpeed * 3f * 1.4f;
            float veer = 1f - 0.6f * fast;
            int steps = Mathf.Clamp(Mathf.CeilToInt(fastest * dt / 0.02f), 1, 2);
            float h = dt / steps, film = level ? 6e-5f : 1.2e-5f;            // how thick a track: slow and wide it leaves more behind, and soon stops
            if (level) Pools(dt);
            for (int s = 0; s < steps; s++)
            {
                int moving = 0;
                for (int i = 0; i < count; i++)
                {
                    // A drop starts running once it outgrows the pinning, and keeps going until it has lost a good part
                    // of its water (a running drop's wet track holds it less than dry glass): no stop-start stutter.
                    float excess = (level ? bulk[i] : rad[i]) / Holds(i) - 1f;
                    bool runs = speed[i] > 0f ? excess > -0.3f : excess > 0f;
                    if (!runs) { speed[i] = 0f; path[i] = Vector2.zero; continue; }
                    moving++;
                    float target = runSpeed * Mathf.Pow(Mathf.Clamp(excess, 0.15f, 4f), 0.8f) * pace[i];
                    speed[i] = speed[i] <= 0f ? target * 0.3f : Mathf.Lerp(speed[i], target, 1f - Mathf.Exp(-h * 6f));
                    float step = speed[i] * h;
                    // It runs nearly straight, then veers where the glass catches it: kinks, not waves. It turns into a
                    // wet track close by, which carries it more easily than dry glass.
                    if (Rand() < step / 0.014f) lean[i] = Mathf.Clamp(Gauss() * 0.3f, -0.8f, 0.8f);
                    float toTrack = Track(pos[i]);
                    if (toTrack < 9f) lean[i] = Mathf.Lerp(lean[i], toTrack, 1f - Mathf.Exp(-step / 0.003f));
                    Vector2 move = (side * (lean[i] * veer) + way) * step;
                    pos[i] += move;
                    path[i] = move;
                    pos[i].x = Wrap(pos[i].x);
                    pos[i].y = Wrap(pos[i].y);
                    if (!(pos[i].x >= 0f && pos[i].y >= 0f)) { pos[i] = path[i] = Vector2.zero; lean[i] = speed[i] = rad[i] = 0f; continue; }   // not a number: drop it
                    fresh[i] = true;
                    // The wet track behind it, and the water that takes: a runner that meets no more drops runs out.
                    float width = Mathf.Clamp(Contact(rad[i]) * 0.42f, 0.00025f, 0.0011f);
                    if (trackCount < MaxTracks)
                    {
                        Vector2 from = pos[i] - move;
                        float back1 = Contact(rad[i]) * 0.6f;       // it starts under the drop, so the two join
                        tracks[trackCount * 2] = new Vector4(from.x - way.x * back1, from.y - way.y * back1, pos[i].x - way.x * back1, pos[i].y - way.y * back1);
                        // On level glass it hardly stands out: a film that soon draws up.
                        tracks[trackCount++ * 2 + 1] = new Vector4(width, Mathf.Lerp(0.7f, 1f, shape[i].w) * Mathf.Lerp(0.4f, 1f, driven), 0f, 0f);
                    }
                    wetAt[CoarseOf(pos[i])] = now;
                    rad[i] = Mathf.Pow(Mathf.Max(rad[i] * rad[i] * rad[i] - width * film * step, 1e-15f), 1f / 3f);
                    runOff[i] -= step;
                    shedAt[i] += step;
                    // A bead left behind every few of its own widths.
                    if (shedAt[i] > Mathf.Max(rad[i] * (4f + 14f * Rand()), 0.003f) && count < Max)
                    {
                        shedAt[i] = 0f;
                        float bead = rad[i] * Mathf.Lerp(0.14f, 0.5f, Rand() * Rand());
                        if (bead < 0.0001f) continue;          // too small to see: it stays with the drop
                        rad[i] = Mathf.Pow(Mathf.Max(rad[i] * rad[i] * rad[i] - bead * bead * bead, 1e-15f), 1f / 3f);
                        Vector2 back = pos[i] - way * (Contact(rad[i]) * 1.6f);
                        int j = Add(new Vector2(Wrap(back.x), Wrap(back.y)), Mathf.Max(bead, MinRadius));
                        fresh[j] = false;                      // it would only merge straight back
                    }
                }
                if (moving == 0 && s > 0) break;
                Merge();
            }
            // Off the glass: running drops that have run their course leave the tile. Teardrops ease longer and shorter.
            float ease = 1f - Mathf.Exp(-dt * 6f);
            for (int i = 0; i < count; i++)
            {
                if (runOff[i] <= 0f) rad[i] = 0f;
                float want = speed[i] > 0f ? 1f + Mathf.Clamp(speed[i] / Mathf.Max(runSpeed, 1e-3f), 0f, 3f) * 0.6f + runSpeed : 1f;
                tail[i] = Mathf.Lerp(tail[i], want, ease);
                if (speed[i] > 0f) stretch[i] *= 1f - ease;        // running draws it into a teardrop; clinging, it stays as it is
            }
            Compact();
        }

        // Level glass: what lies in each pool, and how a pool runs dry as its biggest drop runs off: the others feed that through the film until it is clear of them.
        private void Pools(float dt)
        {
            float feed = 1f - Mathf.Exp(-dt * 7f);
            for (int i = 0; i < count; i++) bulk[i] = 0f;
            for (int i = 0; i < count; i++)
            {
                int k = pool[i] = PoolOf(i);
                float v = rad[i] * rad[i] * rad[i];
                if (k != i && speed[k] > 0f)
                {
                    Vector2 d = pos[i] - pos[k];
                    d.x -= Tile * Mathf.Round(d.x / Tile);
                    d.y -= Tile * Mathf.Round(d.y / Tile);
                    if (d.magnitude > Contact(rad[i]) + Contact(rad[k]) + 0.002f) pool[i] = k = i;
                    else
                    {
                        float to = rad[k] * rad[k] * rad[k], fed = Mathf.Min(v * feed, Mathf.Max(most * most * most - to, 0f));
                        rad[k] = Mathf.Pow(to + fed, 1f / 3f);
                        rad[i] = Mathf.Pow(v - fed, 1f / 3f);
                        v -= fed;
                        bulk[k] += fed;
                    }
                }
                bulk[k] += v;
            }
            for (int i = 0; i < count; i++) bulk[i] = Mathf.Pow(bulk[i], 1f / 3f);
        }

        private int PoolOf(int i) { while (pool[i] != i) i = pool[i]; return i; }

        // Two drops of like size that touch on level glass lie side by side as one pool. False when they become one drop after all.
        private bool Join(int big, int small, float apart)
        {
            if (speed[big] > 0f || speed[small] > 0f || rad[small] < 0.0005f || rad[small] < 0.35f * rad[big] || apart < Mathf.Max(Contact(rad[big]) * 0.75f, Contact(rad[small]))) return false;
            int a = PoolOf(big), b = PoolOf(small);
            if (rad[a] < rad[b]) pool[a] = b; else pool[b] = a;
            return true;
        }

        // Touching drops merge into one: volumes add, position by volume. A drop that moved checks everything along the
        // path it moved (the nearest point of that path), so a fast runner sweeps a clean track instead of jumping.
        private void Merge()
        {
            float near = level ? 0.011f : Cell;
            for (int c = 0; c < head.Length; c++) head[c] = -1;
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
                Vector2 seg = path[i];
                Vector2 start = pos[i] - seg;
                Vector2 mid = pos[i] - seg * 0.5f;
                float ex = Mathf.Abs(seg.x) * 0.5f + near, ey = Mathf.Abs(seg.y) * 0.5f + near;
                int x0 = Mathf.FloorToInt((mid.x - ex) / Cell), x1 = Mathf.FloorToInt((mid.x + ex) / Cell);
                int y0 = Mathf.FloorToInt((mid.y - ey) / Cell), y1 = Mathf.FloorToInt((mid.y + ey) / Cell);
                if (x1 - x0 >= Cells) x1 = x0 + Cells - 1;
                if (y1 - y0 >= Cells) y1 = y0 + Cells - 1;
                float segLen2 = seg.sqrMagnitude;
                for (int gy = y0; gy <= y1 && rad[i] > 0f; gy++)
                    for (int gx = x0; gx <= x1 && rad[i] > 0f; gx++)
                    {
                        int c = (((gy % Cells) + Cells) % Cells) * Cells + ((gx % Cells) + Cells) % Cells;
                        for (int j = head[c]; j >= 0; j = next[j])
                        {
                            if (j == i || rad[j] <= 0f) continue;
                            // The point of i's path nearest to j, in the repeating tile.
                            Vector2 fromStart = pos[j] - start;
                            fromStart.x -= Tile * Mathf.Round(fromStart.x / Tile);
                            fromStart.y -= Tile * Mathf.Round(fromStart.y / Tile);
                            float t = segLen2 > 1e-12f ? Mathf.Clamp01(Vector2.Dot(fromStart, seg) / segLen2) : 1f;
                            Vector2 d = fromStart - seg * t;
                            float reach = (Contact(rad[i]) + Contact(rad[j])) * 0.85f;
                            if (d.sqrMagnitude >= reach * reach) continue;
                            Vector2 toJ = pos[j] - pos[i];
                            toJ.x -= Tile * Mathf.Round(toJ.x / Tile);
                            toJ.y -= Tile * Mathf.Round(toJ.y / Tile);
                            int big = rad[i] >= rad[j] ? i : j, small = big == i ? j : i;
                            if (level)
                            {
                                if (Join(big, small, toJ.magnitude)) continue;
                                // A drop falling into standing water sets it shivering for a moment.
                                if (landed[small] > 0.5f && rad[small] > 0.0006f && rad[big] > 0.0013f) shiver[big] = Mathf.Min(shiver[big] + rad[small] / 0.0014f, 1f);
                                int left = PoolOf(small), kept = PoolOf(big);
                                if (left != kept) pool[left] = kept;
                                if (pool[small] == small) { pool[big] = big; pool[small] = big; }
                            }
                            float vb = rad[big] * rad[big] * rad[big], vs = rad[small] * rad[small] * rad[small];
                            Vector2 toSmall = big == i ? toJ : -toJ;
                            Vector2 shift = toSmall * (vs / (vb + vs));
                            if (speed[big] > 0f) shift = way * Vector2.Dot(shift, way) + side * (Vector2.Dot(shift, side) * 0.7f);
                            // The two do not pull back into a neat round: the drop stays drawn out towards the one it took in.
                            float two = 2f * Mathf.Atan2(toSmall.y, toSmall.x);
                            Vector2 drawn = stretch[big] * (vb / (vb + vs)) + new Vector2(Mathf.Cos(two), Mathf.Sin(two)) * (0.95f * Mathf.Pow(vs / vb, 0.6f));
                            stretch[big] = Vector2.ClampMagnitude(drawn, 0.95f);
                            Vector2 p = pos[big] + shift;
                            speed[big] = Mathf.Max(speed[big], speed[small] * vs / (vb + vs));
                            tail[big] = Mathf.Max(tail[big], 1f);
                            pos[big] = new Vector2(Wrap(p.x), Wrap(p.y));
                            rad[big] = Mathf.Min(Mathf.Pow(vb + vs, 1f / 3f), most);
                            runOff[big] = Mathf.Max(runOff[big], runOff[small]);
                            rad[small] = 0f;
                            if (big != i) break;
                        }
                    }
            }
        }

        // Drying: slow when parked, faster at speed; with no rain the glass slowly clears. The airflow also strips the
        // smallest clinging drops off at speed.
        private void Dry(float dt, float rain, float mist, float fast, float clearing, float snow)
        {
            float shrink = (rain + mist > 0.01f ? 2e-7f : snow > 0f ? 3e-6f : 6e-7f) + 3e-6f * fast;        // in the cold air snow brings, meltwater dries off
            float strip = clearing * 0.6f * dt;
            float settle = Mathf.Exp(-dt * 25f), calm = Mathf.Exp(-dt * 12f), crowd = Mathf.InverseLerp(0.65f, 0.95f, count / (float)Max), film = Mathf.Lerp(0.00015f, 0.0004f, crowd);
            float torn = Mathf.Lerp(most, 0.0012f, fast);   // the airflow tears big drops off the glass at speed
            for (int i = 0; i < count; i++)
            {
                rad[i] -= (rad[i] < 0.0002f ? shrink + 4e-6f : shrink) * dt;       // the finest specks soon dry or soak away
                landed[i] *= settle;
                if (level) shiver[i] *= calm;
                if (grows[i] > 0f) { float more = Mathf.Min(grows[i], 0.0003f * dt); grows[i] -= more; rad[i] += more; fresh[i] = true; }
                if (crowd > 0f && rad[i] < film && Rand() < crowd * dt * 4f) rad[i] = 0f;      // no room left: the finest join the wet film
                if (rad[i] < MinRadius * 0.8f || rad[i] > torn || (strip > 0f && rad[i] < critical && Rand() < strip)) rad[i] = 0f;
            }
            Compact();
        }

        private void Compact()
        {
            int w = 0;
            if (level)
            {
                // A pool whose biggest drop is gone falls apart, until its drops touch again.
                for (int i = 0; i < count; i++) pool[i] = PoolOf(i);
                for (int i = 0; i < count; i++) { if (rad[pool[i]] <= 0f) { pool[i] = i; fresh[i] = true; } moved[i] = rad[i] > 0f ? w++ : -1; }
                w = 0;
            }
            for (int i = 0; i < count; i++)
            {
                if (rad[i] <= 0f) continue;
                if (level) { pool[w] = moved[pool[i]]; shiver[w] = shiver[i]; }
                if (w != i)
                {
                    pos[w] = pos[i]; path[w] = path[i]; rad[w] = rad[i]; lean[w] = lean[i]; hold[w] = hold[i]; stretch[w] = stretch[i]; shedAt[w] = shedAt[i];
                    runOff[w] = runOff[i]; pace[w] = pace[i]; shape[w] = shape[i]; speed[w] = speed[i]; tail[w] = tail[i]; fresh[w] = fresh[i]; landed[w] = landed[i]; grows[w] = grows[i];
                }
                w++;
            }
            count = w;
        }

        internal void Clear() { Finish(); Water = Melted = waterFilled = 0f; strokeCount = filled = 0; count = shown = trackCount = tracksShown = 0; meltDebt = 0f; tracksBlank = true; Snow?.Clear(); }

        private static int CoarseOf(Vector2 p) => Mathf.Min((int)(p.y * (Coarse / Tile)), Coarse - 1) * Coarse + Mathf.Min((int)(p.x * (Coarse / Tile)), Coarse - 1);

        // The size this drop has to outgrow to run, where it sits: less on a track that is still wet.
        private float Holds(int i)
        {
            int c = CoarseOf(pos[i]);
            return critical * hold[i] * grip[c] * (now - wetAt[c] < trackLife ? 0.8f : 1f);
        }

        // The way (slope) to the nearest wet track just ahead, or 10 if there is none.
        private float Track(Vector2 p)
        {
            int x = (int)(p.x * (Coarse / Tile)), y = (int)(p.y * (Coarse / Tile));
            for (int k = 0; k < 5; k++)
            {
                int off = k == 0 ? 0 : k == 1 ? 1 : k == 2 ? -1 : k == 3 ? 2 : -2;
                int ax = (x + Mathf.RoundToInt(way.x * 3f + side.x * off) + Coarse) % Coarse, ay = (y + Mathf.RoundToInt(way.y * 3f + side.y * off) + Coarse) % Coarse;
                if (now - wetAt[ay * Coarse + ax] < trackLife) return off / 3f;
            }
            return 10f;
        }

        // The glass's grip, 0.7 to 1.5: smooth patches a few cm across with finer ones in them, repeating with the tile.
        private void MakeGrip()
        {
            for (int c = 0; c < grip.Length; c++) grip[c] = 1f;
            for (int octave = 0; octave < 2; octave++)
            {
                int n = octave == 0 ? 11 : 37;
                var v = new float[n * n];
                for (int k = 0; k < v.Length; k++) v[k] = Rand();
                for (int y = 0; y < Coarse; y++)
                    for (int x = 0; x < Coarse; x++)
                    {
                        float fx = (float)x / Coarse * n, fy = (float)y / Coarse * n;
                        int x0 = (int)fx, y0 = (int)fy, x1 = (x0 + 1) % n, y1 = (y0 + 1) % n;
                        float tx = Mathf.SmoothStep(0f, 1f, fx - x0), ty = Mathf.SmoothStep(0f, 1f, fy - y0);
                        float m = Mathf.Lerp(Mathf.Lerp(v[y0 * n + x0], v[y0 * n + x1], tx), Mathf.Lerp(v[y1 * n + x0], v[y1 * n + x1], tx), ty);
                        grip[y * Coarse + x] *= Mathf.Lerp(0.78f, 1.28f, m);
                    }
            }
        }

        private static class Ids
        {
            internal static readonly int DropBufId = Shader.PropertyToID("_RainDropBuf");
            internal static readonly int DropsId = Shader.PropertyToID("_RainDrops");
            internal static readonly int TrackBufId = Shader.PropertyToID("_RainTrackBuf");
            internal static readonly int TracksId = Shader.PropertyToID("_RainTracks");
            internal static readonly int LevelDropsId = Shader.PropertyToID("_RainLevelDrops");
            internal static readonly int LevelTracksId = Shader.PropertyToID("_RainLevelTracks");
            internal static readonly int WayId = Shader.PropertyToID("_RainWay");
            internal static readonly int TrackFadeId = Shader.PropertyToID("_RainTrackFade");
        }

        private const int SplatPassIndex = 2, FadePassIndex = 9, TrackPassIndex = 10;

        // Draws the water maps the glass reads: the drops afresh, the tracks on top of what is left of the old ones.
        internal void Draw(CommandBuffer cmd, Material material)
        {
            Snow?.Draw(cmd, material);
            if (map == null || buffer == null) return;
            cmd.SetRenderTarget(map);
            cmd.ClearRenderTarget(false, true, Color.clear);
            if (shown > 0)
            {
                cmd.SetGlobalBuffer(Ids.DropBufId, buffer);        // through cmd: there are two tiles, and the material holds one buffer
                cmd.SetGlobalVector(Ids.WayId, new Vector4(wayShown.x, wayShown.y, level ? 1f : 0f, 0f));
                cmd.DrawProcedural(Matrix4x4.identity, material, SplatPassIndex, MeshTopology.Triangles, shown * 54);
            }
            cmd.SetGlobalTexture(level ? Ids.LevelDropsId : Ids.DropsId, map);
            if (tracksBlank || tracksNew)
            {
                cmd.SetRenderTarget(trackMap);
                if (tracksBlank) cmd.ClearRenderTarget(false, true, Color.clear);
                else
                {
                    cmd.SetGlobalFloat(Ids.TrackFadeId, trackFade);
                    cmd.DrawProcedural(Matrix4x4.identity, material, FadePassIndex, MeshTopology.Triangles, 3);
                }
                if (tracksShown > 0)
                {
                    cmd.SetGlobalBuffer(Ids.TrackBufId, trackBuffer);
                    cmd.DrawProcedural(Matrix4x4.identity, material, TrackPassIndex, MeshTopology.Triangles, tracksShown * 54);
                }
                tracksBlank = tracksNew = false;
                trackFade = 1f;
            }
            cmd.SetGlobalTexture(level ? Ids.LevelTracksId : Ids.TracksId, trackMap);
        }

        // The finished step to the graphics card.
        internal void Upload()
        {
            if (buffer == null) buffer = new ComputeBuffer(Max * 3, 16);
            if (map == null)
            {
                map = new RenderTexture(Resolution, Resolution, 0, RenderTextureFormat.RGHalf, RenderTextureReadWrite.Linear)
                {
                    name = "CanopyRain drops", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear,
                    useMipMap = false, hideFlags = HideFlags.HideAndDontSave
                };
                map.Create();
                trackMap = new RenderTexture(Resolution, Resolution, 0, RenderTextureFormat.RHalf, RenderTextureReadWrite.Linear)
                {
                    name = "CanopyRain tracks", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear,
                    useMipMap = false, hideFlags = HideFlags.HideAndDontSave
                };
                trackMap.Create();
                trackBuffer = new ComputeBuffer(MaxTracks * 2, 16);
                tracksBlank = true;
            }
            (upload, filling) = (filling, upload);
            wayShown = way;                         // as it was when that step began
            Water = waterFilled;
            shown = filled;
            Snow?.Upload();
            if (shown > 0) buffer.SetData(upload, 0, 0, shown * 3);
            if (trackCount > 0) trackBuffer.SetData(tracks, 0, 0, trackCount * 2);
            tracksShown = trackCount;
            tracksNew = true;
        }

        // The drops for the splat pass: position, contact radius and tail (running drops stretch into teardrops). On the step's thread, after it.
        private void Fill()
        {
            Vector4[] upload = filling;
            float water = 0f;
            // The drops are drawn turned the way they run; their own outlines stay as they lie on the glass.
            float turned = level ? Mathf.Atan2(side.y, side.x) : 0f, c2 = side.x * side.x - side.y * side.y, s2 = 2f * side.x * side.y;
            for (int i = 0; i < count; i++)
            {
                water += rad[i] * rad[i] * rad[i];
                // Small drops are drawn round by their own skin; big ones sprawl, sag towards the run and lie flatter.
                float big = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.00025f, 0.0014f, rad[i])), still = speed[i] > 0f ? 0.4f : 1f;
                Vector4 own = shape[i];
                own.w *= Mathf.Lerp(0.4f, 1.5f, big) * still;
                upload[i * 3] = new Vector4(pos[i].x, pos[i].y, Contact(rad[i]) * (1f + 0.7f * landed[i]), tail[i]);
                upload[i * 3 + 1] = own;
                upload[i * 3 + 2] = new Vector4(stretch[i].x, stretch[i].y, big * still, 1f + 0.9f * big);
                if (!level) continue;
                upload[i * 3 + 1] = new Vector4(own.x + 2f * turned, own.y + 3f * turned, own.z + 5f * turned, own.w * (1f + 0.5f * big));
                upload[i * 3 + 2] = new Vector4(stretch[i].x * c2 + stretch[i].y * s2, stretch[i].y * c2 - stretch[i].x * s2, big * still * driven, 1f + 0.9f * big + 2.5f * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.001f, 0.0024f, rad[i])));
                if (speed[i] <= 0f && shiver[i] > 0.03f) upload[i * 3].w = 1f - shiver[i];        // under 1: how it shivers, not a tail
            }
            waterFilled = water / (Tile * Tile);
            filled = count;
        }

        private static float Wrap(float v) => v - Tile * Mathf.Floor(v / Tile);
        private static int CellOf(Vector2 p) => Mathf.Min((int)(p.y / Cell), Cells - 1) * Cells + Mathf.Min((int)(p.x / Cell), Cells - 1);

        private float Gauss()
        {
            float u = 1f - Rand(), v = Rand();
            return Mathf.Sqrt(-2f * Mathf.Log(u)) * Mathf.Cos(6.283f * v);
        }

        public void Dispose()
        {
            Finish();
            buffer?.Release();
            buffer = null;
            trackBuffer?.Release();
            trackBuffer = null;
            Snow?.Dispose();
            if (map != null) { map.Release(); UnityEngine.Object.Destroy(map); map = null; }
            if (trackMap != null) { trackMap.Release(); UnityEngine.Object.Destroy(trackMap); trackMap = null; }
        }
    }
}
