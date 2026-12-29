using System;
using System.Collections.Generic;
using UnityEngine;

namespace CanopyRain
{
    // What keeps the rain off round the camera. A map of 128 x 128 cells (96 m across) holds how high up the rain is
    // stopped: rays are traced down along the falling rain onto roofs, bridges and ground, a few hundred a frame,
    // nearest first. Whatever is below the stopping height is dry. The map is kept in "where this rain drop crosses the
    // reference height" coordinates, so wind drives the rain in under an edge by the right amount, and it wraps round
    // as the camera moves. Where a roof ends in a sharp drop, the edge is found exactly, for the water running off it.
    internal sealed class RainShelter : IDisposable
    {
        internal const int Cells = 128;
        internal const float Cell = 0.75f, Size = Cells * Cell;
        private const float Above = 70f, Below = 80f;            // how far over and under the camera the rays run (m)
        // Known, a cell near by is looked at again twice a second and one further off every four: nothing up there moves as a rule. As soon
        // as one of them has changed, or the rain slants another way, all are gone over as fast as the rays allow.
        private const int Close = 1257;                          // so many cells lie within 15 m
        private const float CloseAgain = 0.5f, FarAgain = 4f, HotFor = 2f;
        private const int RaysPerFrame = 500, EdgesPerFrame = 8, MaxEdges = 384;
        private const float Nothing = -1e5f;

        private struct Entry { public int X, Z; public float Height, Time, Blown; public bool Known; }

        internal struct Edge
        {
            public Vector3 At;          // on the roof's edge (global)
            public Vector2 Along, Out;  // unit, along the edge, and away from the roof
            public float Drop, Amount;  // fall to what is below (m); how much water comes off here (0..1)
            public float Checked, Seen;
        }

        private readonly Entry[] map = new Entry[Cells * Cells];
        private readonly float[] heights = new float[Cells * Cells * 2];       // of each cell: that, and how much rain blows in there
        private readonly int[] order;                            // cells round the middle, nearest first
        private readonly Dictionary<long, Edge> edges = new Dictionary<long, Edge>();
        private readonly List<long> old = new List<long>();
        private readonly Vector4[] upload = new Vector4[MaxEdges * 2];
        private Texture2D texture;
        private ComputeBuffer buffer;
        private Vector2 slant;
        private float reference;
        private int scan, wasX, wasZ, all, closeAt, farAt = Close, row, blow;
        private float hotUntil, sweepUntil, lastStep, roofsUntil;
        private bool any, dirty = true;
        private static readonly Dictionary<EntityId, bool> roofs = new Dictionary<EntityId, bool>();     // whether a collider keeps rain off

        private static readonly int CoverId = Shader.PropertyToID("_RainCover");
        private static readonly int AtId = Shader.PropertyToID("_RainCoverAt");
        private static readonly int SlantId = Shader.PropertyToID("_RainCoverSlant");
        private static readonly int EyeId = Shader.PropertyToID("_RainCoverEye");

        internal ComputeBuffer Buffer => buffer;
        internal int EdgeCount { get; private set; }
        // How much of the rain that gusts carry in under a roof's edge to show, 0..1: none while the canopy is wholly under it.
        internal float Gusts = 1f;
        private const float BlowsIn = 2.2f;                      // how far in it reaches (m)
        private const int BlowCells = 10, BlowPerFrame = 60;     // looked at this many cells round the camera, so many a frame
        private static readonly Vector2Int[] around = Around();
        // Whether something with a rigidbody still counts as a roof (a ship does, an aircraft does not). Set by the game side.
        internal static Func<Collider, bool> Solid = c => c.attachedRigidbody.isKinematic;

        internal RainShelter()
        {
            order = new int[Cells * Cells];
            var far = new float[order.Length];
            for (int i = 0; i < order.Length; i++)
            {
                order[i] = i;
                float x = i % Cells - Cells / 2 + 0.5f, z = i / Cells - Cells / 2 + 0.5f;
                far[i] = x * x + z * z;
            }
            Array.Sort(far, order);
            Forget();
        }

        private void Forget()
        {
            Array.Clear(map, 0, map.Length);
            for (int i = 0; i < map.Length; i++) { heights[i * 2] = Nothing; heights[i * 2 + 1] = 0f; }
            scan = 0;
            dirty = true;
        }

        internal void Off()
        {
            if (any) { Forget(); edges.Clear(); }
            any = false;
            EdgeCount = 0;
            Shader.SetGlobalVector(AtId, Vector4.zero);
        }

        // eye: the camera (local); fall: the rain's motion through the world (m/s); speed: the camera's own (m/s).
        internal void Step(Vector3 eye, Vector3 fall, float speed, float now, float runoff)
        {
            if (speed > 90f) { Off(); return; }                  // too fast to keep up with, and nothing to see of it
            Vector3 origin = Datum.originPosition, g = eye - origin;
            Vector2 s = Vector2.ClampMagnitude(new Vector2(fall.x, fall.z) / Mathf.Min(fall.y, -1f), 1.5f);
            float dt = Mathf.Clamp(now - lastStep, 0f, 0.1f);
            lastStep = now;
            if (now > roofsUntil || now < roofsUntil - 5f) { roofs.Clear(); roofsUntil = now + 1f; }
            if (!any || (s - slant).sqrMagnitude > 0.05f * 0.05f) { slant = s; hotUntil = now + HotFor; }       // cells follow as they are refreshed
            if (!any || Mathf.Abs(g.y - reference) > 40f)
            {
                reference = g.y;
                Forget();
            }
            any = true;

            Vector2 q = Plan(g);
            int cx = Mathf.FloorToInt(q.x / Cell), cz = Mathf.FloorToInt(q.y / Cell), budget = RaysPerFrame;
            if (cx != wasX || cz != wasZ) { scan = 0; wasX = cx; wasZ = cz; }
            for (; scan < order.Length && budget > 0; scan++)                     // cells not traced yet, nearest first
            {
                int x = cx + order[scan] % Cells - Cells / 2, z = cz + order[scan] / Cells - Cells / 2;
                ref Entry e = ref map[Index(x, z)];
                if (e.Known && e.X == x && e.Z == z) continue;
                Trace(ref e, x, z, g.y, now);
                sweepUntil = now + 1f;
                budget--;
            }
            // Then those known already: doors move, and ships.
            if (now < hotUntil) Refresh(0, order.Length, ref all, budget, cx, cz, g.y, now);
            else
            {
                Refresh(0, Close, ref closeAt, Mathf.Min(Mathf.CeilToInt(Close * dt / CloseAgain), budget), cx, cz, g.y, now);
                Refresh(Close, order.Length, ref farAt, Mathf.Min(Mathf.CeilToInt((order.Length - Close) * dt / FarAgain), budget), cx, cz, g.y, now);
            }

            for (int n = 0; n < BlowPerFrame; n++)
            {
                const int Side = BlowCells * 2 + 1;
                blow = (blow + 1) % (Side * Side);
                int x = cx + blow % Side - BlowCells, z = cz + blow / Side - BlowCells;
                ref Entry e = ref map[Index(x, z)];
                if (!e.Known || e.X != x || e.Z != z) continue;
                float blown = BlownIn(x, z, g.y);
                if (blown == e.Blown) continue;
                e.Blown = heights[Index(x, z) * 2 + 1] = blown;
                dirty = true;
            }
            if (texture == null) { dirty = true;
                texture = new Texture2D(Cells, Cells, TextureFormat.RGFloat, false, true)
                { name = "CanopyRain shelter", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave }; }
            if (dirty)
            {
                dirty = false;
                texture.SetPixelData(heights, 0);
                texture.Apply(false);
            }
            Shader.SetGlobalTexture(CoverId, texture);
            Place(eye);

            if (runoff > 0.01f) FindEdges(cx, cz, g, now, now < sweepUntil ? 12 : Mathf.Clamp(Mathf.CeilToInt((Cells - 2) * dt / 0.7f), 1, 12));
            else if (edges.Count > 0) edges.Clear();
            UploadEdges(origin, g, runoff);
        }

        // Where the map lies now, in local coordinates. Called again as the camera draws, after any shift of the origin.
        internal void Place(Vector3 eye)
        {
            if (!any) return;
            Vector3 origin = Datum.originPosition;
            Vector2 q = Plan(eye - origin);
            Shader.SetGlobalVector(AtId, new Vector4(Mathf.Repeat(-origin.x, Size), Mathf.Repeat(-origin.z, Size), origin.y, Size));
            Shader.SetGlobalVector(SlantId, new Vector4(slant.x, slant.y, reference + origin.y, Gusts));
            Shader.SetGlobalVector(EyeId, new Vector4(q.x + origin.x, q.y + origin.z, Size * 0.5f - Cell, 0f));
        }

        // How open to the rain the space round a point is, 0..1.
        internal float Open(Vector3 local, float round)
        {
            if (!any) return 1f;
            Vector3 g = local - Datum.originPosition;
            int open = 0;
            for (int k = 0; k < 5; k++)
            {
                Vector3 p = g + new Vector3(k == 1 ? round : k == 2 ? -round : 0f, 0f, k == 3 ? round : k == 4 ? -round : 0f);
                Vector2 q = Plan(p);
                int x = Mathf.FloorToInt(q.x / Cell), z = Mathf.FloorToInt(q.y / Cell);
                Entry e = map[Index(x, z)];
                if (!e.Known || e.X != x || e.Z != z || p.y > e.Height - 0.25f) open++;
            }
            return open / 5f;
        }

        // The roof overhead: how much of the sky within 9 m it covers (0..1), and where its middle is from here (m).
        internal float Roof(Vector3 local, out Vector3 to)
        {
            to = Vector3.up * 10f;
            if (!any) return 0f;
            Vector3 g = local - Datum.originPosition, sum = Vector3.zero;
            float all = 0f, under = 0f;
            for (int k = 0; k < 49; k++)
            {
                float dx = (k % 7 - 3) * 3f, dz = (k / 7 - 3) * 3f, near = 1f - (dx * dx + dz * dz) / 100f;
                if (near <= 0f) continue;
                all += near;
                Vector2 q = Plan(g + new Vector3(dx, 0f, dz));
                int x = Mathf.FloorToInt(q.x / Cell), z = Mathf.FloorToInt(q.y / Cell);
                Entry e = map[Index(x, z)];
                float over = e.Height - g.y;
                if (!e.Known || e.X != x || e.Z != z || over < 0.5f || over > 60f) continue;
                under += near;
                sum += new Vector3(dx, over, dz) * near;
            }
            if (under > 0f) to = sum / under;
            return under / all;
        }

        internal bool Any => any;
        internal Vector2 Slant => slant;

        // Whether rain reaches a point: 1 it does, 0 it does not, -1 not looked at yet. As RainReaches in the shader does it: by
        // the four cells round it, so that a roof's edge is a smooth line and not steps.
        internal int Reaches(Vector3 local)
        {
            if (!any) return -1;
            Vector3 g = local - Datum.originPosition;
            Vector2 q = Plan(g) / Cell - new Vector2(0.5f, 0.5f);
            int x = Mathf.FloorToInt(q.x), z = Mathf.FloorToInt(q.y);
            float fx = q.x - x, fz = q.y - z, open = 0f;
            for (int k = 0; k < 4; k++)
            {
                int cx = x + (k & 1), cz = z + (k >> 1);
                Entry e = map[Index(cx, cz)];
                if (!e.Known || e.X != cx || e.Z != cz) return -1;
                if (g.y > e.Height - 0.25f) open += ((k & 1) == 1 ? fx : 1f - fx) * ((k >> 1) == 1 ? fz : 1f - fz);
            }
            return open > 0.5f ? 1 : 0;
        }

        // The share of the rain that gets to a point: all of it in the open, and under a roof what gusts blow in past the edge,
        // thinning out over a couple of metres. -1 not looked at yet. RainBlown in the shader does the same.
        internal float Share(Vector3 local) => Share(local, Gusts);
        internal float Share(Vector3 local, float gusts)
        {
            int reaches = Reaches(local);
            if (reaches != 0) return reaches;
            Vector3 g = local - Datum.originPosition;
            Vector2 q = Plan(g) / Cell - new Vector2(0.5f, 0.5f);
            int x = Mathf.FloorToInt(q.x), z = Mathf.FloorToInt(q.y);
            float fx = q.x - x, fz = q.y - z;
            return Mathf.Lerp(Mathf.Lerp(map[Index(x, z)].Blown, map[Index(x + 1, z)].Blown, fx), Mathf.Lerp(map[Index(x, z + 1)].Blown, map[Index(x + 1, z + 1)].Blown, fx), fz) * gusts;
        }

        // How much blows into a cell at the camera's height: by how near the open is, unless a wall stands between.
        private float BlownIn(int x, int z, float y)
        {
            if (map[Index(x, z)].Height - 0.25f < y) return 1f;
            Vector2 shift = slant * (y - reference);
            Vector3 from = new Vector3((x + 0.5f) * Cell + shift.x, y, (z + 0.5f) * Cell + shift.y);
            int tries = 0;
            foreach (Vector2Int o in around)
            {
                Entry e = map[Index(x + o.x, z + o.y)];
                if (!e.Known || e.X != x + o.x || e.Z != z + o.y || e.Height - 0.25f >= y) continue;
                Vector3 to = new Vector3(o.x, 0f, o.y) * Cell;
                float away = to.magnitude;
                if (!Hit(from, to / away, away, out _)) return Mathf.Pow(Mathf.Clamp01(1f - (away - Cell * 0.5f) / BlowsIn), 1.5f);
                if (++tries == 3) break;
            }
            return 0f;
        }

        private static Vector2Int[] Around()
        {
            var list = new List<Vector2Int>();
            for (int z = -3; z <= 3; z++) for (int x = -3; x <= 3; x++) if ((x != 0 || z != 0) && x * x + z * z <= 11) list.Add(new Vector2Int(x, z));
            list.Sort((a, b) => a.sqrMagnitude.CompareTo(b.sqrMagnitude));
            return list.ToArray();
        }

        // The nearest stretch of a roof's edge that water falls from past this point: where that water is at this height, as it
        // is drawn to fall (pass Runoff), the way out from under the roof, and how much comes off there (0..1).
        internal bool Lip(Vector3 local, float reach, Vector3 wind, out Vector3 at, out Vector3 outward, out float amount)
        {
            at = outward = Vector3.zero;
            amount = 0f;
            if (!any) return false;
            Vector3 g = local - Datum.originPosition;
            float best = reach * reach;
            foreach (Edge e in edges.Values)
            {
                float up = e.At.y - g.y;
                if (e.Amount <= 0.01f || up < 0.3f || up > 40f || Mathf.Abs(e.At.x - g.x) > 25f || Mathf.Abs(e.At.z - g.z) > 25f) continue;
                const float VT = 8f, G = 9.81f;
                float grown = Mathf.Exp(up * G / (VT * VT)), s = VT / G * Mathf.Log(grown + Mathf.Sqrt(Mathf.Max(grown * grown - 1f, 0f)));
                float pull = s - VT / G * (1f - Mathf.Exp(-s * G / VT));
                Vector2 here = new Vector2(e.At.x + wind.x * pull, e.At.z + wind.z * pull), to = here - new Vector2(g.x, g.z);
                if (to.sqrMagnitude >= best) continue;
                best = to.sqrMagnitude;
                at = new Vector3(here.x, g.y, here.y) + Datum.originPosition;
                outward = new Vector3(e.Out.x, 0f, e.Out.y);
                amount = e.Amount;
            }
            return amount > 0f;
        }

        private Vector2 Plan(Vector3 g) => new Vector2(g.x, g.z) - slant * (g.y - reference);
        private static int Wrap(int v) => ((v % Cells) + Cells) % Cells;
        private static int Index(int x, int z) => Wrap(z) * Cells + Wrap(x);

        // Some of the known cells again, going round from one place in the order to another.
        private void Refresh(int from, int to, ref int at, int many, int cx, int cz, float eyeY, float now)
        {
            for (int n = 0; n < many; n++)
            {
                if (++at >= to || at < from) at = from;
                int x = cx + order[at] % Cells - Cells / 2, z = cz + order[at] / Cells - Cells / 2;
                ref Entry e = ref map[Index(x, z)];
                if (now - e.Time < 0.4f) continue;
                Trace(ref e, x, z, eyeY, now);
            }
        }

        private void Trace(ref Entry e, int x, int z, float eyeY, float now)
        {
            float top = eyeY + Above;
            Vector2 at = new Vector2((x + 0.5f) * Cell, (z + 0.5f) * Cell) + slant * (top - reference);
            Vector3 down = new Vector3(-slant.x, -1f, -slant.y);
            float stretch = down.magnitude;
            bool again = e.Known && e.X == x && e.Z == z;
            int i = Index(x, z) * 2;
            if (!again && e.Blown != 0f) { e.Blown = heights[i + 1] = 0f; dirty = true; }
            e.X = x; e.Z = z; e.Time = now; e.Known = true;
            float height = Hit(new Vector3(at.x, top, at.y), down / stretch, (Above + Below) * stretch, out RaycastHit hit) ? hit.point.y - Datum.originPosition.y : Nothing;
            float changed = again ? Mathf.Abs(height - e.Height) : 1e9f;
            if (changed < 0.01f) return;                         // the rays start at the camera's height: that much is noise
            e.Height = heights[i] = height;
            dirty = true;
            // A cell that comes or goes altogether is mostly a vehicle under the ray; a roof that moves changes its height.
            if (again && changed > 0.05f && changed < 200f) { hotUntil = now + HotFor; sweepUntil = now + 1f; }
        }

        // Rays take global positions. Things that move about (aircraft, vehicles) are no shelter: the map would lag behind them.
        private static bool Hit(Vector3 global, Vector3 direction, float length, out RaycastHit hit)
        {
            if (!Physics.Raycast(global + Datum.originPosition, direction, out hit, length, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) return false;
            EntityId id = hit.colliderEntityId;
            if (roofs.TryGetValue(id, out bool roof)) return roof;
            Collider c = hit.collider;
            return roofs[id] = c.attachedRigidbody == null || Solid(c);
        }

        // ---- Roof edges ----
        private void FindEdges(int cx, int cz, Vector3 g, float now, int rows)
        {
            int budget = EdgesPerFrame;
            for (int n = 0; n < rows; n++)
            {
                row = (row + 1) % (Cells - 2);
                int z = cz + row + 1 - Cells / 2;
                for (int c = 1; c < Cells - 1; c++)
                {
                    int x = cx + c - Cells / 2;
                    Entry a = map[Index(x, z)];
                    if (!a.Known || a.Height <= Nothing) continue;
                    for (int d = 0; d < 4; d++)
                    {
                        int dx = d == 0 ? 1 : d == 1 ? -1 : 0, dz = d == 2 ? 1 : d == 3 ? -1 : 0;
                        Entry b = map[Index(x + dx, z + dz)];
                        if (!b.Known || a.Height - b.Height < 2.5f) continue;
                        long id = ((long)(x & 0xFFFFFF) << 28) | ((long)(z & 0xFFFFFF) << 4) | (long)d;
                        if (edges.TryGetValue(id, out Edge e) && now - e.Checked < 4f) { e.Seen = now; edges[id] = e; continue; }
                        if (budget-- <= 0) { row--; Prune(g, now, false); return; }
                        Vector2 plan = new Vector2((x + 0.5f) * Cell, (z + 0.5f) * Cell) + slant * (a.Height - reference);
                        e = Measure(new Vector3(plan.x, a.Height, plan.y), new Vector2(dx, dz));
                        e.Checked = e.Seen = now;
                        edges[id] = e;
                    }
                }
            }
            Prune(g, now, true);
        }

        // Lets go of those left behind and, unless the search has more than it can do, of those not found again.
        private void Prune(Vector3 g, float now, bool unseen)
        {
            old.Clear();
            foreach (KeyValuePair<long, Edge> p in edges)
                if (unseen && now - p.Value.Seen > 3f || Mathf.Abs(p.Value.At.x - g.x) > Size || Mathf.Abs(p.Value.At.z - g.z) > Size) old.Add(p.Key);
            foreach (long id in old) edges.Remove(id);
        }

        // From a point on a roof, outwards: the exact edge, which way it runs, how far the water falls, and how much.
        private Edge Measure(Vector3 roof, Vector2 outward)
        {
            var e = new Edge();
            Vector2 side = new Vector2(-outward.y, outward.x);
            if (!EdgeFrom(roof, outward, 0f, side, out Vector3 at, out Vector3 normal)) return e;
            bool right = EdgeFrom(roof, outward, 0.25f, side, out Vector3 r, out _), left = EdgeFrom(roof, outward, -0.25f, side, out Vector3 l, out _);
            Vector3 run = right && left ? r - l : right ? r - at : left ? at - l : new Vector3(side.x, 0f, side.y);
            Vector2 along = new Vector2(run.x, run.z).normalized;
            // Outward proper: square to the edge, on the side we came from the other way.
            Vector2 off = new Vector2(along.y, -along.x);
            if (Vector2.Dot(off, outward) < 0f) off = -off;
            if (Vector2.Dot(off, outward) < 0.6f) return e;      // the neighbour across the corner draws this stretch
            Vector3 lip = at + new Vector3(off.x, 0f, off.y) * 0.1f;
            float fall = Hit(lip + Vector3.up * 0.3f, Vector3.down, 60f, out RaycastHit below) ? at.y - (below.point.y - Datum.originPosition.y) : 60f;
            if (fall < 2f) return e;                             // a slope or a step, not a roof's edge
            // Water goes down the roof: all to the low side of a pitched one, a share to every side of a flat one.
            Vector2 slope = new Vector2(normal.x, normal.z);
            float pitch = slope.magnitude;
            e.Amount = pitch < 0.04f ? 0.55f : Mathf.Max(Mathf.Clamp01(Vector2.Dot(slope / pitch, off) * 1.5f - 0.3f), 0.35f);   // some comes over a gable too, as over a hangar's door
            e.At = lip;
            e.Along = along;
            e.Out = off;
            e.Drop = fall;
            return e;
        }

        private static bool EdgeFrom(Vector3 roof, Vector2 outward, float aside, Vector2 side, out Vector3 at, out Vector3 normal)
        {
            at = normal = Vector3.zero;
            Vector3 start = roof + new Vector3(side.x, 0f, side.y) * aside, o = new Vector3(outward.x, 0f, outward.y);
            if (!On(start, out RaycastHit hit) || hit.normal.y < 0.5f) return false;
            float inside = 0f, outside = Cell * 1.6f;
            if (On(start + o * outside, out _)) return false;
            float y = hit.point.y;
            for (int i = 0; i < 6; i++)
            {
                float mid = (inside + outside) * 0.5f;
                if (On(start + o * mid, out RaycastHit h)) { inside = mid; y = h.point.y; normal = h.normal; }
                else outside = mid;
            }
            if (normal == Vector3.zero) normal = hit.normal;
            at = start + o * inside;
            at.y = y - Datum.originPosition.y;
            return true;
        }

        private static bool On(Vector3 global, out RaycastHit hit) => Hit(global + Vector3.up * 1.2f, Vector3.down, 2.4f, out hit);

        // The near ones first, as there can be more than there is room for.
        private void UploadEdges(Vector3 origin, Vector3 g, float runoff)
        {
            int n = 0;
            const float Close = 18f;
            for (int far = 0; far < 2; far++)
            foreach (Edge e in edges.Values)
            {
                if (e.Amount <= 0.01f || n >= MaxEdges) continue;
                if ((Mathf.Abs(e.At.x - g.x) < Close && Mathf.Abs(e.At.z - g.z) < Close) != (far == 0)) continue;
                upload[n * 2] = new Vector4(e.At.x + origin.x, e.At.y + origin.y, e.At.z + origin.z, e.Amount * runoff);
                upload[n * 2 + 1] = new Vector4(e.Along.x * 0.42f, e.Along.y * 0.42f, e.Drop, Mathf.Repeat(e.At.x * 3.7f + e.At.z * 11.3f, 97f));   // its own seed, steady
                n++;
            }
            EdgeCount = n;
        }

        // After Step: the list to the graphics card.
        internal void Send()
        {
            if (EdgeCount == 0) return;
            if (buffer == null) buffer = new ComputeBuffer(MaxEdges * 2, 16);
            buffer.SetData(upload, 0, 0, EdgeCount * 2);
        }

        public void Dispose()
        {
            Shader.SetGlobalVector(AtId, Vector4.zero);
            buffer?.Release();
            buffer = null;
            if (texture != null) UnityEngine.Object.Destroy(texture);
            texture = null;
        }
    }
}
