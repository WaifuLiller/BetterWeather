using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace CanopyRain
{
    // The windscreen wipers an aircraft mod has put on the player's aircraft (WIPERS.md), and the glass they sweep. A repeating
    // tile of water cannot be wiped at one place, so each blade gets a patch of glass of its own once it moves over wet glass: a
    // plane laid through its sweep, with its own drops (WiperSim), drawn into two maps the glass shader reads: the water, and
    // where the blade has been and when. Round it the canopy keeps the tile. When the blade has stood so long that the patch
    // looks like the rest again it hands back to the tile and is gone; without wipers there is nothing here but a look at a count.
    // The blade is known by its two ends alone: it may swing round a pivot or be carried along by a parallel arm.
    internal sealed class Wipers : IDisposable
    {
        internal const int Most = 4;                            // blades (the shader's WIPERS)
        private const float Named = 1f;                         // seconds between looks for new blades, when the aircraft has changed
        private const float Starts = 0.003f;                    // a blade that has gone so far is wiping (m)
        private const float MapTexel = 0.0015f;                 // the map of where it has been (m)
        private const int Finer = 5;                            // the water's map is so much finer: 0.3 mm, about RainSim's
        private const int Largest = 4096;
        private const float Ahead = 0.2f;                       // the patch grows by so much at a time while the sweep is not known yet (m)
        private const float Fills = 25f, Longest = 90f;         // after so long without a stroke the glass can be as before; and must be (s)
        private const float HandsBack = 6f;                     // the tile takes over in so long (s)
        private const int MaxQuads = 512, MaxPoses = 64;

        private sealed class Blade
        {
            internal Transform Root, Inner, Outer;
            internal bool Known;                                // it was there in the last frame
            internal Vector3 RestA, RestB;                      // where it was last, or stands (aircraft space)
            internal readonly List<Vector3> Seen = new List<Vector3>(128);     // its ends along the sweep, for the patch's plane and size next time

            internal bool On;
            // The game flies the player's aircraft as separate bodies, one a part, that hang together by springs. The blade is
            // measured on the body that carries it, so that their give is not taken for wiping: its space is laid over the
            // aircraft's as it was when the blade was first seen (Fix), and Send says where it is now.
            internal Transform Top;
            internal Quaternion FixTurn; internal Vector3 FixAt;
            internal Vector3 O, X, Y, N;                        // the patch in aircraft space: a point on it, its axes, out of the glass
            internal float Scale;                               // the drops' size: the patch is reckoned in metres over this
            internal Vector2 Flow;
            internal float Clock, MovedAt, Hand;
            internal WiperPose Before, Last;
            internal float HighA, HighB;                        // how far out of the plane its ends are (m)
            internal int X0, Y0, X1, Y1;                        // the glass it covers, in texels of the map
            internal WiperSim Sim;
            internal bool Lifted, Set;                          // the simulation is still to be told that it went, or came back
            internal readonly WiperPose[] Poses = new WiperPose[MaxPoses], Told = new WiperPose[MaxPoses];
            internal int PoseCount, ToldCount;
            internal float ToldTime;
            internal Vector2 ToldFlow;
            internal readonly Vector4[] Quads = new Vector4[MaxQuads * 4];
            internal int QuadCount;
            internal Vector4[] Upload;
            internal int Filled, Shown;
            internal float FilledAt, ShownAt;
            internal double Water;                              // on a square metre of the patch, as RainSim.Water
            internal ComputeBuffer Buffer, QuadBuffer;
            internal RenderTexture Drops, Map;
        }

        private readonly List<Blade> blades = new List<Blade>(Most);
        private readonly List<Transform> all = new List<Transform>(2048);
        private Transform aircraft;
        private int hierarchy = -1;
        private readonly List<Transform> tops = new List<Transform>(64), under = new List<Transform>(1024);
        internal Action<List<Transform>> Parts;                 // adds the aircraft's parts, wherever they hang now
        private float nextLook;
        private readonly CommandBuffer own = new CommandBuffer { name = "CanopyRain wipers" };
        private Vector4[] like;
        private readonly Vector4[] xs = new Vector4[Most], ys = new Vector4[Most], ns = new Vector4[Most], sizes = new Vector4[Most], texels = new Vector4[Most];
        private int slots;

        // One step of all of them at a time, on another thread. What it goes by:
        private Task job;
        private readonly Action work;
        private float jobRain, jobMist, jobAir, jobClearing, jobSnow, jobMelts;

        private static readonly int CountId = Shader.PropertyToID("_RainWipers"), XId = Shader.PropertyToID("_RainWipeX"), YId = Shader.PropertyToID("_RainWipeY"),
            NId = Shader.PropertyToID("_RainWipeN"), SizeId = Shader.PropertyToID("_RainWipeSize"), TexelId = Shader.PropertyToID("_RainWipeTexel"), BackId = Shader.PropertyToID("_RainWipeBack"),
            BufId = Shader.PropertyToID("_RainWipeBuf"), QuadsId = Shader.PropertyToID("_RainWipeQuads"), AreaId = Shader.PropertyToID("_RainWipeArea"), NowId = Shader.PropertyToID("_RainWipeNow"),
            FlowId = Shader.PropertyToID("_RainWipeFlow"), WipedId = Shader.PropertyToID("_RainWiped");
        private static readonly int[] DropsId = Numbered("_RainWipeDrops"), MapId = Numbered("_RainWipeMap");
        private static int[] Numbered(string name) { var ids = new int[Most]; for (int k = 0; k < Most; k++) ids[k] = Shader.PropertyToID(name + k); return ids; }
        private const int MapPass = 29, WaterPass = 30;

        internal Wipers() { work = Work; }

        internal bool On { get; private set; }                  // any glass being wiped, or filling up again
        internal int Count => blades.Count;
        internal string State()
        {
            if (blades.Count == 0) return "none";
            string s = blades.Count.ToString();
            foreach (Blade b in blades) s += b.On ? $", {b.Shown} pieces of water on {(b.X1 - b.X0) * MapTexel:0.00} x {(b.Y1 - b.Y0) * MapTexel:0.00} m (still for {b.Clock - b.MovedAt:0} s, hand {b.Hand:0.0})" : ", still";
            return s;
        }

        // Once a frame, on the main thread, after the tile's step. air: the airflow over the aircraft, down: which way that is, seat: the
        // pilot's eye (all aircraft space); wet: whether there is anything on the glass to wipe; creep: how fast it mists over again
        // (1/s), misted: how far it has. The rest as RainSim.Advance.
        internal void Step(float dt, Transform on, Vector3 seat, RainSim tile, bool wet, float rain, float mist, float airspeed, float clearing, float snow, Vector3 air, Vector3 down, float scale, float creep, float misted)
        {
            Look(on);
            if (blades.Count == 0) { if (On) { On = false; Send(creep); } return; }      // the last one went with its glass
            if (job != null && job.IsCompleted) Collect();
            bool any = false;
            foreach (Blade b in blades)
            {
                Follow(b, dt, seat, tile, wet, scale);
                if (!b.On) continue;
                // Which way the water runs on it, as the glass shader has it.
                Vector3 along = air - b.N * Vector3.Dot(air, b.N);
                Vector3 drive = along.normalized * (air.sqrMagnitude / 625f) + down - b.N * Vector3.Dot(down, b.N);
                Vector2 runs = new Vector2(Vector3.Dot(drive, b.X), Vector3.Dot(drive, b.Y));
                if (runs.sqrMagnitude > 1e-6f) b.Flow = runs.normalized;
                HandBack(b, dt, tile, wet, creep, misted);
                any |= b.On;
            }
            On = any;
            if (any && job == null)
            {
                foreach (Blade b in blades)
                {
                    if (!b.On) continue;
                    Array.Copy(b.Poses, b.Told, b.PoseCount);
                    b.ToldCount = b.PoseCount;
                    b.PoseCount = 0;
                    b.ToldTime = b.Clock;
                    b.ToldFlow = b.Flow;
                    if (b.Lifted) { b.Sim.Lift(); b.Lifted = false; }
                    if (b.Set) { b.Sim.Put(b.Told[0]); b.Set = false; }
                }
                jobRain = rain; jobMist = mist; jobAir = airspeed; jobClearing = clearing; jobSnow = snow; jobMelts = tile.Melted;
                job = Task.Run(work);
            }
            Send(creep);
        }

        private void Work()
        {
            foreach (Blade b in blades)
            {
                if (!b.On) continue;
                b.Sim.Step(b.ToldTime, jobRain, jobMist, jobAir, jobClearing, jobSnow, jobMelts * b.Scale * b.Scale, b.ToldFlow, b.Told, b.ToldCount);
                b.Filled = b.Sim.Fill(b.Upload);
                b.FilledAt = b.Sim.Now;
                b.Water = b.Sim.OnGlass / Mathf.Max(b.Sim.Area, 1e-4f);
            }
        }

        // The finished step is what shows from now on. Throws what it threw.
        private void Collect()
        {
            Task done = job;
            job = null;
            if (done.IsFaulted) throw done.Exception.GetBaseException();
            foreach (Blade b in blades)
            {
                if (!b.On) continue;
                if (b.Filled > 0) b.Buffer.SetData(b.Upload, 0, 0, b.Filled * 3);
                b.Shown = b.Filled;
                b.ShownAt = b.FilledAt;
            }
        }

        private void Finish()
        {
            if (job == null) return;
            try { job.Wait(); } catch (AggregateException) { }
            Collect();
        }

        // Looks for blades when something was added to the aircraft or taken off it: once a second at most. Its parts are bodies of
        // their own while the player flies it, at the top of the scene and not under the aircraft.
        private void Look(Transform on)
        {
            if (on != aircraft) { Clear(); aircraft = on; }
            if (Time.unscaledTime < nextLook) return;
            nextLook = Time.unscaledTime + Named;
            tops.Clear();
            tops.Add(on);
            Parts?.Invoke(tops);
            int now = 0, kept = 0;
            for (int i = 0; i < tops.Count; i++)
            {
                if (tops[i] == null) continue;
                Transform top = i == 0 ? on : tops[i].root;
                bool had = false;
                for (int k = 0; k < kept; k++) had |= tops[k] == top;
                if (had) continue;
                tops[kept++] = top;
                now += top.hierarchyCount + 7919;                // split and joined it counts differently
            }
            if (now == hierarchy) return;
            hierarchy = now;
            all.Clear();
            for (int k = 0; k < kept; k++) { tops[k].GetComponentsInChildren(true, under); all.AddRange(under); }
            under.Clear();
            for (int i = blades.Count - 1; i >= 0; i--)
                if (blades[i].Root == null || blades[i].Inner == null || blades[i].Outer == null || !all.Contains(blades[i].Root)) { Finish(); End(blades[i]); blades.RemoveAt(i); }
            foreach (Transform t in all)
            {
                if (blades.Count >= Most || !t.name.StartsWith("CanopyRain wiper", StringComparison.Ordinal)) continue;
                bool had = false;
                foreach (Blade b in blades) had |= b.Root == t;
                if (had) continue;
                Transform inner = t.Find("inner"), outer = t.Find("outer");
                if (inner == null || outer == null) { Plugin.Log?.LogWarning($"{t.name} has no \"inner\" and \"outer\", so the rain does not know where its rubber is."); continue; }
                Finish();                                       // the list is not touched while a step goes through it
                blades.Add(new Blade { Root = t, Inner = inner, Outer = outer });
                Plugin.Log?.LogInfo($"Wiper on {on.name}: {t.name}.");
            }
            all.Clear();
        }

        // Where a part is on the body that carries it, by the places in between: far from the world's origin world places come in
        // steps of a millimetre. top: that body, or the aircraft while it is one with it.
        private static Vector3 Place(Transform t, Transform root, out Transform top)
        {
            Vector3 p = t.localPosition;
            top = t;
            for (Transform up = t.parent; up != null; up = up.parent)
            {
                top = up;
                if (up == root) break;
                if (up.parent == null) break;
                p = up.localPosition + up.localRotation * Vector3.Scale(up.localScale, p);
            }
            return Vector3.Scale(top.localScale, p);
        }

        // Where a body is on the aircraft now.
        private void Stands(Transform top, out Quaternion turn, out Vector3 at)
        {
            if (top == aircraft || top == null) { turn = Quaternion.identity; at = Vector3.zero; return; }
            Quaternion back = Quaternion.Inverse(aircraft.rotation);
            turn = back * top.rotation;
            at = back * (top.position - aircraft.position);
        }

        private void Follow(Blade b, float dt, Vector3 seat, RainSim tile, bool wet, float scale)
        {
            bool there = b.Root != null && b.Inner != null && b.Outer != null && b.Root.gameObject.activeInHierarchy;
            if (b.On) b.Clock += dt;
            if (!there)
            {
                if (b.Known && b.On) { b.Lifted = true; b.Set = false; b.PoseCount = 0; }
                b.Known = false;
                return;
            }
            Vector3 a3 = Place(b.Inner, aircraft, out Transform top), b3 = Place(b.Outer, aircraft, out _);
            if (top != b.Top || !b.Known)
            {
                // Joined to the aircraft, or let go of it: as if put down again where it stands.
                if (b.Known && b.On) { b.Lifted = true; b.Set = false; b.PoseCount = 0; }
                b.Known = false;
                b.Top = top;
                Stands(top, out b.FixTurn, out b.FixAt);
            }
            a3 = b.FixTurn * a3 + b.FixAt;
            b3 = b.FixTurn * b3 + b.FixAt;
            if (!b.Known)
            {
                b.Known = true;
                b.RestA = a3;
                b.RestB = b3;
                if (!b.On) return;
                b.Last = b.Before = Lay(b, a3, b3, out b.HighA, out b.HighB);
                b.Set = true;
                b.PoseCount = 0;
                Tell(b, b.Last);
                return;
            }
            if (b.On && scale != b.Scale) { Finish(); End(b); }       // drops of another size: begun again
            if (!b.On)
            {
                Vector3 u = (b3 - a3).normalized, gone = (a3 + b3 - b.RestA - b.RestB) * 0.5f;
                gone -= u * Vector3.Dot(gone, u);
                if (gone.sqrMagnitude < Starts * Starts) return;
                if (wet && (b3 - a3).sqrMagnitude > 0.0025f) Begin(b, a3, b3, gone, dt, seat, tile, scale);
                else { b.RestA = a3; b.RestB = b3; return; }
            }

            WiperPose now = Lay(b, a3, b3, out float highA, out float highB);
            bool moved = (a3 - b.RestA).sqrMagnitude + (b3 - b.RestB).sqrMagnitude > 1e-10f;
            if (moved)
            {
                b.MovedAt = b.Clock;
                if (b.Seen.Count < 120 && (b.Seen.Count == 0 || (b.Seen[b.Seen.Count - 2] - a3).sqrMagnitude > 0.02f * 0.02f)) { b.Seen.Add(a3); b.Seen.Add(b3); }
                Wipe(b, now, highA, highB, tile);
                tile.Wipe(b.RestA, b.RestB, a3, b3);
            }
            Tell(b, now);
            b.Before = b.Last;
            b.Last = now;
            b.HighA = highA;
            b.HighB = highB;
            b.RestA = a3;
            b.RestB = b3;
        }

        // For the simulation's next step.
        private void Tell(Blade b, in WiperPose pose)
        {
            if (b.PoseCount == MaxPoses)
            {
                // The step has not kept up: what is in between goes, the blade's way stays whole.
                for (int i = 0; i < MaxPoses / 2; i++) b.Poses[i] = b.Poses[i * 2 + 1];
                b.PoseCount = MaxPoses / 2;
            }
            b.Poses[b.PoseCount++] = pose;
        }

        private static WiperPose Lay(Blade b, Vector3 a3, Vector3 b3, out float highA, out float highB)
        {
            Vector3 a = a3 - b.O, c = b3 - b.O;
            highA = Vector3.Dot(a, b.N);
            highB = Vector3.Dot(c, b.N);
            return new WiperPose { A = new Vector2(Vector3.Dot(a, b.X), Vector3.Dot(a, b.Y)) / b.Scale, B = new Vector2(Vector3.Dot(c, b.X), Vector3.Dot(c, b.Y)) / b.Scale, At = b.Clock };
        }

        // A patch for a blade that has started to move: the plane its rubber moves in, as well as it is known.
        private void Begin(Blade b, Vector3 a3, Vector3 b3, Vector3 gone, float dt, Vector3 seat, RainSim tile, float scale)
        {
            Finish();
            Vector3 n = Vector3.zero, along = b3 - a3;
            Vector3 first = Vector3.Cross(along, gone);
            for (int i = 2; i + 1 < b.Seen.Count; i += 2)
            {
                Vector3 c = Vector3.Cross(b.Seen[i + 1] - b.Seen[i], b.Seen[i] - b.Seen[i - 2]);
                n += Vector3.Dot(c, first) < 0f ? -c : c;
            }
            if (b.Seen.Count < 16) n = first;
            n.Normalize();
            Vector3 middle = (a3 + b3) * 0.5f;
            if (Vector3.Dot(n, middle - seat) < 0f) n = -n;
            b.N = n;
            b.O = middle;
            b.Y = (along - n * Vector3.Dot(along, n)).normalized;
            b.X = Vector3.Cross(b.Y, n);
            b.Scale = scale;
            b.Clock = 1f;
            b.MovedAt = 1f;
            b.Hand = 1f;
            b.PoseCount = b.QuadCount = b.Shown = b.Filled = 0;
            b.ShownAt = 0f;
            b.Lifted = b.Set = false;
            b.Before = b.Last = Lay(b, b.RestA, b.RestB, out b.HighA, out b.HighB);
            b.Clock += dt;
            b.Sim ??= new WiperSim(blades.IndexOf(b) + 23);
            b.Sim.Begin(b.Last);
            b.Upload ??= new Vector4[WiperSim.Instances * 3];
            b.Buffer ??= new ComputeBuffer(WiperSim.Instances * 3, 16);
            b.QuadBuffer ??= new ComputeBuffer(MaxQuads * 4, 16);
            b.X0 = b.Y0 = b.X1 = b.Y1 = 0;
            b.On = true;

            Vector2 lo = Vector2.Min(b.Last.A, b.Last.B), hi = Vector2.Max(b.Last.A, b.Last.B);
            for (int i = 0; i + 1 < b.Seen.Count; i += 2)
            {
                WiperPose p = Lay(b, b.Seen[i], b.Seen[i + 1], out _, out _);
                lo = Vector2.Min(lo, Vector2.Min(p.A, p.B));
                hi = Vector2.Max(hi, Vector2.Max(p.A, p.B));
            }
            Reach(b, lo, hi, tile);
        }

        // Makes the patch large enough for the blade between these corners.
        private void Reach(Blade b, Vector2 lo, Vector2 hi, RainSim tile)
        {
            float texel = MapTexel / b.Scale, edge = WiperNumbers.Margin / b.Scale;
            int x0 = Mathf.FloorToInt((lo.x - edge) / texel), y0 = Mathf.FloorToInt((lo.y - edge) / texel), x1 = Mathf.CeilToInt((hi.x + edge) / texel), y1 = Mathf.CeilToInt((hi.y + edge) / texel);
            bool first = b.X1 == b.X0;
            if (!first)
            {
                if (x0 >= b.X0 && y0 >= b.Y0 && x1 <= b.X1 && y1 <= b.Y1) return;
                // It is still finding out how far the blade goes: some more, that way.
                int more = Mathf.CeilToInt(Ahead / MapTexel);
                x0 = x0 < b.X0 ? Mathf.Min(x0, b.X0 - more) : b.X0;
                y0 = y0 < b.Y0 ? Mathf.Min(y0, b.Y0 - more / 4) : b.Y0;
                x1 = x1 > b.X1 ? Mathf.Max(x1, b.X1 + more) : b.X1;
                y1 = y1 > b.Y1 ? Mathf.Max(y1, b.Y1 + more / 4) : b.Y1;
            }
            if (x1 - x0 > Largest || y1 - y0 > Largest) return;
            Finish();
            like ??= new Vector4[RainSim.Most];
            int many = tile.Copy(like);
            b.Sim.Cover(x0 * texel, y0 * texel, x1 * texel, y1 * texel, like, many);
            int wide = x1 - x0, high = y1 - y0, finer = Mathf.Clamp(Largest / Mathf.Max(wide, high), 1, Finer);
            RenderTexture map = Texture("CanopyRain wiped", wide, high, RenderTextureFormat.ARGBFloat);
            own.Clear();
            own.SetRenderTarget(map);
            own.ClearRenderTarget(false, true, Color.clear);
            if (b.Map != null && b.Map.IsCreated()) own.CopyTexture(b.Map, 0, 0, 0, 0, b.Map.width, b.Map.height, map, 0, 0, b.X0 - x0, b.Y0 - y0);
            Graphics.ExecuteCommandBuffer(own);
            Release(ref b.Map);
            Release(ref b.Drops);
            b.Map = map;
            b.Drops = Texture("CanopyRain wiped water", wide * finer, high * finer, RenderTextureFormat.RGHalf);
            b.X0 = x0; b.Y0 = y0; b.X1 = x1; b.Y1 = y1;
        }

        private static RenderTexture Texture(string name, int wide, int high, RenderTextureFormat format)
        {
            var t = new RenderTexture(wide, high, 0, format, RenderTextureReadWrite.Linear) { name = name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, useMipMap = false, hideFlags = HideFlags.HideAndDontSave };
            t.Create();
            return t;
        }

        private static void Release(ref RenderTexture t)
        {
            if (t == null) return;
            t.Release();
            UnityEngine.Object.Destroy(t);
            t = null;
        }

        // What the blade has just gone over, for the map. The picture has it at once: the simulation comes a step later.
        private void Wipe(Blade b, in WiperPose now, float highA, float highB, RainSim tile)
        {
            int steps = WiperPose.Steps(b.Last, now);
            WiperPose from = b.Last;
            Vector2 lo = Vector2.Min(from.A, from.B), hi = Vector2.Max(from.A, from.B);
            for (int s = 1; s <= steps; s++)
            {
                WiperPose p = s == steps ? now : WiperPose.Between(b.Before, b.Last, now, s / (float)steps);
                lo = Vector2.Min(lo, Vector2.Min(p.A, p.B));
                hi = Vector2.Max(hi, Vector2.Max(p.A, p.B));
            }
            Reach(b, lo, hi, tile);
            if (b.QuadCount + steps > MaxQuads) Paint(b);       // nobody has looked at the glass for a while
            for (int s = 1; s <= steps; s++)
            {
                float f = (s - 1f) / steps, t = s / (float)steps;
                WiperPose p = s == steps ? now : WiperPose.Between(b.Before, b.Last, now, t);
                int q = b.QuadCount++ * 4;
                b.Quads[q] = new Vector4(from.A.x, from.A.y, from.B.x, from.B.y);
                b.Quads[q + 1] = new Vector4(p.A.x, p.A.y, p.B.x, p.B.y);
                b.Quads[q + 2] = new Vector4(Mathf.Lerp(b.HighA, highA, f), Mathf.Lerp(b.HighB, highB, f), Mathf.Lerp(b.HighA, highA, t), Mathf.Lerp(b.HighB, highB, t));
                b.Quads[q + 3] = new Vector4(from.At, p.At, WiperNumbers.Rubber, 0f);
                from = p;
            }
        }

        private void Paint(Blade b)
        {
            Material material = RainAssets.Material();
            if (material != null)
            {
                own.Clear();
                DrawMap(own, material, b);
                Graphics.ExecuteCommandBuffer(own);
            }
            b.QuadCount = 0;
        }

        // Once the blade has stood long enough: when the glass it swept looks like the rest again, the tile takes over.
        private void HandBack(Blade b, float dt, RainSim tile, bool wet, float creep, float misted)
        {
            float still = b.Clock - b.MovedAt;
            bool again = still > Fills && misted * Mathf.Exp(-creep * still) < 0.03f && (b.Water >= tile.Water * 0.8f || still > Longest);
            if (!wet || again) b.Hand -= dt / HandsBack;
            else if (still < 1f) b.Hand = Mathf.MoveTowards(b.Hand, 1f, dt / 0.3f);
            if (b.Hand > 0f) return;
            Finish();
            End(b);
        }

        // Only with no step running.
        private void End(Blade b)
        {
            b.On = false;
            b.Shown = b.Filled = b.PoseCount = b.QuadCount = 0;
            Release(ref b.Map);
            Release(ref b.Drops);
            b.Buffer?.Release();
            b.QuadBuffer?.Release();
            b.Buffer = b.QuadBuffer = null;
        }

        // Where the patches lie, for the glass.
        private void Send(float creep)
        {
            int n = 0;
            foreach (Blade b in blades)
            {
                if (!b.On) continue;
                float texel = MapTexel / b.Scale, wide = (b.X1 - b.X0) * MapTexel, high = (b.Y1 - b.Y0) * MapTexel;
                Vector3 o = b.O, x = b.X, y = b.Y, out_ = b.N;
                if (b.Known && b.Top != aircraft)
                {
                    Stands(b.Top, out Quaternion turn, out Vector3 at);
                    turn = turn * Quaternion.Inverse(b.FixTurn);
                    o = turn * (o - b.FixAt) + at;
                    x = turn * x;
                    y = turn * y;
                    out_ = turn * out_;
                }
                x = x / wide;
                y = y / high;
                xs[n] = new Vector4(x.x, x.y, x.z, -Vector3.Dot(o, x) - b.X0 / (float)(b.X1 - b.X0));
                ys[n] = new Vector4(y.x, y.y, y.z, -Vector3.Dot(o, y) - b.Y0 / (float)(b.Y1 - b.Y0));
                ns[n] = new Vector4(out_.x, out_.y, out_.z, -Vector3.Dot(o, out_));
                sizes[n] = new Vector4(wide, high, b.Clock, Mathf.Clamp01(b.Hand));
                texels[n] = new Vector4(1f / b.Drops.width, 1f / b.Drops.height, b.Scale, 0f);
                Shader.SetGlobalTexture(DropsId[n], b.Drops);
                Shader.SetGlobalTexture(MapId[n], b.Map);
                n++;
            }
            if (n == 0 && slots == 0) return;
            Shader.SetGlobalFloat(CountId, n);
            if (n > 0)
            {
                Shader.SetGlobalVectorArray(XId, xs);
                Shader.SetGlobalVectorArray(YId, ys);
                Shader.SetGlobalVectorArray(NId, ns);
                Shader.SetGlobalVectorArray(SizeId, sizes);
                Shader.SetGlobalVectorArray(TexelId, texels);
                // How fast the mist comes back, and the cloud's; the finest drops; the sheen a stroke leaves.
                Shader.SetGlobalVector(BackId, new Vector4(creep, 0.5f, 0.12f, 0.5f));
            }
            for (int k = n; k < slots; k++) { Shader.SetGlobalTexture(DropsId[k], Texture2D.blackTexture); Shader.SetGlobalTexture(MapId[k], Texture2D.blackTexture); }
            slots = n;
        }

        // Before the glass is drawn: the maps it reads.
        internal void Draw(CommandBuffer cmd, Material material)
        {
            if (!On) return;
            foreach (Blade b in blades)
            {
                if (!b.On || b.Map == null || b.Drops == null) continue;
                DrawMap(cmd, material, b);
                cmd.SetRenderTarget(b.Drops);
                cmd.ClearRenderTarget(false, true, Color.clear);
                if (b.Shown == 0) continue;
                Area(cmd, b);
                cmd.SetGlobalTexture(WipedId, b.Map);
                cmd.SetGlobalVector(NowId, new Vector4(b.Last.A.x, b.Last.A.y, b.Last.B.x, b.Last.B.y));
                cmd.SetGlobalVector(FlowId, new Vector4(b.Flow.x, b.Flow.y, b.ShownAt, WiperNumbers.Rubber));
                cmd.SetGlobalBuffer(BufId, b.Buffer);
                cmd.DrawProcedural(Matrix4x4.identity, material, WaterPass, MeshTopology.Triangles, b.Shown * 6);
            }
        }

        private static void Area(CommandBuffer cmd, Blade b)
        {
            float texel = MapTexel / b.Scale;
            cmd.SetGlobalVector(AreaId, new Vector4(b.X0 * texel, b.Y0 * texel, 1f / ((b.X1 - b.X0) * texel), 1f / ((b.Y1 - b.Y0) * texel)));
        }

        private static void DrawMap(CommandBuffer cmd, Material material, Blade b)
        {
            if (b.QuadCount == 0 || b.Map == null) return;
            b.QuadBuffer.SetData(b.Quads, 0, 0, b.QuadCount * 4);
            Area(cmd, b);
            cmd.SetRenderTarget(b.Map);
            cmd.SetGlobalBuffer(QuadsId, b.QuadBuffer);
            cmd.DrawProcedural(Matrix4x4.identity, material, MapPass, MeshTopology.Triangles, b.QuadCount * 6);
            b.QuadCount = 0;
        }

        // The glass is dry, or another aircraft's: the patches go, and the blades are looked for again.
        internal void Clear()
        {
            try { job?.Wait(); } catch (AggregateException) { }
            job = null;
            foreach (Blade b in blades) End(b);
            blades.Clear();
            aircraft = null;
            hierarchy = -1;
            nextLook = 0f;
            On = false;
            Send(0f);
        }

        public void Dispose()
        {
            Clear();
            own.Release();
        }
    }
}
