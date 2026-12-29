using System.Collections.Generic;
using System.Threading.Tasks;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace CanopyRain
{
    // Water running off one aircraft. Its visible model is drawn twice into small pictures, straight down from above and
    // straight up from below (shader pass 8, which writes where on the body each pixel is and what it belongs to), and read
    // back a few frames later. DripAccount follows the rain over them to the places it leaves from. Each place then keeps
    // its own account: a film on its catchment, fed by the rain and draining ever slower, and the drop that hangs there until
    // it is too heavy. The falling and hanging water goes to Drips. A place is held by the part it was found on, so it goes
    // with flaps, doors and wheels; the aircraft is looked at again when any of them has moved, and places still there stay.
    internal sealed class BodyRunoff
    {
        private const float Every = 8f;

        // Water on skin, Reference/drip_facts.md: a film drains by the cube of its thickness. 2.5 m of skin sloping 5 degrees gives
        // 1420 t^-1.5 ml/s per metre of edge after rain, which is this much per mm squared and second.
        private const float Drains = 0.48f, Falls = 2.25f;            // Drains x water ^ Falls runs off (mm a second): after the rain about the simulation's 1 / (1 + (t / T) ^ 1.8)
        private const float Evaporates = 3e-5f;                  // mm a second (a guess: 0.1 mm an hour, in damp air)
        private const float KeepsLeast = 0.12f, KeepsMost = 0.24f;   // water the skin holds on to as beads (mm; a guess)
        private const float RunsAt = 1.3f, DripsAt = 1.0f;       // ml/s: above the first a place runs as a string, below the second it drips again
        private const float StopsLeast = 0.001f, StopsMost = 0.06f;   // ml/s: below this a place stops, each at its own: the weak ones first (a guess)
        private const float CalmTo = 8f, TornFrom = 15f;         // m/s of air: the drops fade out between the two
        // Reference/DRIP_LOOK.md: the most that hangs from an edge and under a belly (ml), and the share that stays when a drop goes.
        // From an edge or a belly fall so many ml, and more with the root of the flow; each place has its own rim.
        private const float Edge = 0.063f, EdgeMore = 0.027f, Round = 0.088f, RoundMore = 0.022f, RimLeast = 0.82f, RimMost = 1.15f, StaysLeast = 0.13f, StaysMost = 0.22f;
        private const float Necks = 0.06f;                       // seconds a drop stretches before it goes
        internal const float NoneFrom = 20f, NoneAt = 40f;       // metres: drips fade out between these; photographs show none from 15 to 60 m

        internal struct Spot
        {
            public Vector3 At;                                    // on its carrier
            public int On;                                        // its number among the holders
            public float Area, Aim;                               // catchment now, and where that is heading (m2)
            public float Film, Holds;                             // water on it, and how much of that never runs off (mm)
            public float Hangs, Goes, Size;                       // the drop: ml now, ml at which it lets go, and about what it is here
            public float Since;                                   // seconds since its account was made up
            public float Stops, Flow, Pulse, Left;                       // ml/s; its ups and downs; seconds since a drop left
            public float Fall;                                    // to what is below (m), under 0 not known yet
            public float Beat;                                    // its own pace, 0..1
            public bool Runs, Blade, Belly;
        }

        // A part that carries places, and where it is this frame.
        internal struct Holder { public Transform Is; public Matrix4x4 To; public int Seen; public bool Gone; }

        internal readonly Transform Body;
        internal Holder[] Holders = new Holder[32];
        private int holders;
        internal float Film;                                      // mean water on the skin (mm)
        internal Spot[] Spots = new Spot[64];
        internal int Count { get; private set; }
        internal double Struck, Shed, Dried;                      // litres, for the tests: rain on it, water off it, and into the air
        internal float Given;                                     // ml/s now
        private float traced = -100f, still;
        private int turn, began, cast;
        private bool started;
        private readonly List<Matrix4x4> stood = new List<Matrix4x4>();
        private Vector3 stoodUp;
        private Transform blade;
        private Quaternion bladeWas;
        private bool standing;                                    // its rotor or propeller

        internal BodyRunoff(Transform body, float film) { Body = body; Film = film; }

        // ---- Finding the places ----

        // What a trace needs, kept from one to the next: one aircraft at a time.
        private static BodyRunoff tracing;
        private static NativeArray<Vector4> above, below;
        private static readonly DripAccount account = new DripAccount();
        private static readonly DripAccount.Place[] old = new DripAccount.Place[DripAccount.Room];
        private static readonly List<Transform> carriers = new List<Transform>();       // what carries places: the parts, or the bones of one that bends
        private static readonly List<Matrix4x4> held = new List<Matrix4x4>();           // body -> carrier, as the pictures were taken
        private static readonly List<Vector2Int> range = new List<Vector2Int>();        // of each part: its carriers
        private static readonly int[] carrier = new int[DripAccount.MaxPlaces];
        private static readonly List<Material> materials = new List<Material>();
        private static int waiting, blades;
        private static bool failed;
        private static readonly List<Renderer> seen = new List<Renderer>();
        private static System.Action second;
        private static Task job;

        private static readonly int BodyId = Shader.PropertyToID("_RainBody"), PartId = Shader.PropertyToID("_RainPart");
        private const int OutlinePass = 8;

        internal static bool Busy => tracing != null;
        internal bool Due(float now) => tracing == null && now - traced > Every;

        // turning: the blades of its rotors and propellers. They count while they stand still.
        internal void Begin(List<Renderer> parts, List<Renderer> turning, Material material, Vector3 pull, float now)
        {
            traced = now;
            Transform first = null;                               // the biggest: there may be wiper blades among them
            float most = 0f;
            foreach (Renderer r in turning) { float size = r.bounds.size.sqrMagnitude; if (size > most) { most = size; first = r.transform; } }
            if (first != blade)
            {
                blade = first; still = 0f; standing = false;
                if (blade != null) bladeWas = Quaternion.Inverse(Body.rotation) * blade.rotation;
            }
            int bladesFrom = parts.Count;
            if (standing) parts.AddRange(turning);
            if (!Moved(parts, pull) || !Views(Body, parts, out Matrix4x4 down, out Matrix4x4 up, out Matrix4x4 lens, out _, out _)) return;

            tracing = this;
            began = ++turn;
            carriers.Clear(); held.Clear(); range.Clear();
            Matrix4x4 body = Body.localToWorldMatrix;
            blades = int.MaxValue;
            for (int i = 0; i < parts.Count; i++)
            {
                if (i == bladesFrom) blades = carriers.Count;
                int from = carriers.Count;
                Transform[] bones = parts[i] is SkinnedMeshRenderer s ? s.bones : null;
                if (bones != null) foreach (Transform b in bones) if (b != null) carriers.Add(b);
                if (carriers.Count == from) carriers.Add(parts[i].transform);
                range.Add(new Vector2Int(from, carriers.Count));
            }
            foreach (Transform t in carriers) held.Add(t.worldToLocalMatrix * body);
            int olds = Mathf.Min(Count, old.Length);
            for (int k = 0; k < olds; k++)
                old[k] = new DripAccount.Place { At = At(Spots[k].On) ? Body.InverseTransformPoint(Holders[Spots[k].On].To.MultiplyPoint3x4(Spots[k].At)) : new Vector3(0f, 1e4f, 0f) };

            if (!above.IsCreated)
            {
                above = new NativeArray<Vector4>(DripAccount.N * DripAccount.N, Allocator.Persistent);
                below = new NativeArray<Vector4>(DripAccount.N * DripAccount.N, Allocator.Persistent);
            }
            failed = false;
            waiting = 2;
            Vector3 lift = -Body.InverseTransformDirection(pull).normalized;
            Draw(parts, material, down, lens, above, lift, olds);
            // From below in the next frame, so that it is not all in one.
            seen.Clear(); seen.AddRange(parts);
            second = () => Draw(seen, material, up, lens, below, lift, olds);
        }

        // Whether any part has moved against the body, or the pull on the water has turned, since the last time.
        private bool Moved(List<Renderer> parts, Vector3 pull)
        {
            Vector3 up = Body.InverseTransformDirection(pull).normalized;
            bool same = parts.Count == stood.Count && Vector3.Dot(up, stoodUp) > 0.9995f;
            Matrix4x4 body = Body.worldToLocalMatrix;
            for (int i = 0; i < parts.Count; i++)
            {
                Transform[] bones = parts[i] is SkinnedMeshRenderer s ? s.bones : null;
                Matrix4x4 m = body * (bones != null && bones.Length > 0 ? Sum(bones) : parts[i].transform.localToWorldMatrix);
                if (i >= stood.Count) stood.Add(m);
                else
                {
                    if (same) for (int k = 0; k < 16; k++) if (Mathf.Abs(stood[i][k] - m[k]) > (k < 12 ? 0.02f : 0.03f)) { same = false; break; }
                    stood[i] = m;
                }
            }
            if (stood.Count > parts.Count) stood.RemoveRange(parts.Count, stood.Count - parts.Count);
            stoodUp = up;
            return !same;
        }

        // Changes when any of the bones does.
        private static Matrix4x4 Sum(Transform[] bones)
        {
            Matrix4x4 all = Matrix4x4.zero;
            int n = 0;
            foreach (Transform b in bones)
            {
                if (b == null) continue;
                Matrix4x4 m = b.localToWorldMatrix;
                n++;
                for (int k = 0; k < 16; k++) all[k] += m[k] * (k < 12 ? 0.3f + n * 0.37f % 1f : 1f);
            }
            for (int k = 12; k < 16 && n > 0; k++) all[k] /= n;      // the mean place, so that the body's own place falls out
            return all;
        }

        // The views of an aircraft straight down from above and up from below, and the lens that takes in all of it.
        internal static bool Views(Transform body, List<Renderer> parts, out Matrix4x4 down, out Matrix4x4 up, out Matrix4x4 lens, out Vector2 middle, out float half)
        {
            down = up = Matrix4x4.zero; lens = Matrix4x4.identity; middle = Vector2.zero; half = 1f;
            bool any = false;
            Bounds box = default;
            foreach (Renderer r in parts)
            {
                Bounds b = r.localBounds;
                Matrix4x4 to = body.worldToLocalMatrix * r.transform.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 p = to.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
                    if (!any) { box = new Bounds(p, Vector3.zero); any = true; }
                    else box.Encapsulate(p);
                }
            }
            if (!any) return false;
            half = Mathf.Max(box.extents.x, box.extents.z) + 0.3f;
            float tall = box.size.y + 2f;
            middle = new Vector2(box.center.x, box.center.z);
            lens = Matrix4x4.Ortho(-half, half, -half, half, 0.1f, tall);
            // Body space to the two views: x across, z up the picture, looking down (or up) the body's own vertical.
            down.m00 = up.m00 = 1f; down.m12 = up.m12 = 1f; down.m33 = up.m33 = 1f;
            down.m03 = up.m03 = -box.center.x; down.m13 = up.m13 = -box.center.z;
            down.m21 = 1f; down.m23 = -(box.max.y + 1f);
            up.m21 = -1f; up.m23 = box.min.y - 1f;
            return true;
        }

        private void Draw(List<Renderer> parts, Material material, Matrix4x4 view, Matrix4x4 lens, NativeArray<Vector4> into, Vector3 lift, int olds)
        {
            RenderTexture picture = RenderTexture.GetTemporary(DripAccount.N, DripAccount.N, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            Paint(picture, Body, parts, material, view, lens, true);
            AsyncGPUReadback.RequestIntoNativeArray(ref into, picture, 0, TextureFormat.RGBAFloat, request =>
            {
                RenderTexture.ReleaseTemporary(picture);
                failed |= request.hasError;
                if (--waiting > 0) return;
                if (failed || tracing == null) { tracing = null; return; }
                job = Task.Run(() => Follow(lift, olds));
            });
        }

        // Where on the body each pixel of the picture is (w: 1 where there is any, or one more than the number of the part).
        internal static void Paint(RenderTexture picture, Transform body, List<Renderer> parts, Material material, Matrix4x4 view, Matrix4x4 lens, bool number = false)
        {
            var cmd = new CommandBuffer { name = "Aircraft outline" };
            cmd.SetRenderTarget(picture);
            cmd.ClearRenderTarget(true, true, Color.clear);
            cmd.SetViewProjectionMatrices(view * body.worldToLocalMatrix, lens);
            cmd.SetGlobalMatrix(BodyId, body.worldToLocalMatrix);
            cmd.SetGlobalFloat(PartId, 1f);
            for (int i = 0; i < parts.Count; i++)
            {
                if (parts[i] == null) continue;
                if (number) cmd.SetGlobalFloat(PartId, i + 1f);
                parts[i].GetSharedMaterials(materials);
                for (int s = 0, n = materials.Count; s < n; s++) cmd.DrawRenderer(parts[i], material, s, OutlinePass);
            }
            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();
        }

        // On a worker thread.
        private static void Follow(Vector3 lift, int olds)
        {
            above.CopyTo(account.Top);
            below.CopyTo(account.Under);
            account.Run(lift, old, olds);
            // Which of a bending part's bones carries a place: the one that turns nearest to it.
            for (int k = 0; k < account.Count; k++)
            {
                DripAccount.Place p = account.Places[k];
                carrier[k] = -1;
                if (p.Was >= 0 || p.Part < 0 || p.Part >= range.Count) continue;
                float least = float.MaxValue;
                for (int c = range[p.Part].x; c < range[p.Part].y; c++)
                {
                    float d = held[c].MultiplyPoint3x4(p.At).sqrMagnitude;
                    if (d < least) { least = d; carrier[k] = c; }
                }
            }
        }

        // Back on the main thread: the places found, and those that go on.
        internal void Take()
        {
            if (tracing == this && second != null && turn != began) { System.Action draw = second; second = null; draw(); return; }
            if (tracing != this || job == null || !job.IsCompleted) return;
            bool good = !job.IsFaulted;
            if (!good) Plugin.Log?.LogWarning("Drips: " + job.Exception.InnerException);
            job = null;
            tracing = null;
            if (!good) return;
            int had = Count;
            for (int k = 0; k < had; k++) Spots[k].Aim = 0f;
            for (int k = 0; k < account.Count; k++)
            {
                DripAccount.Place p = account.Places[k];
                if (p.Was >= 0) { if (p.Was < had) Spots[p.Was].Aim = p.Area; continue; }
                if (carrier[k] < 0 || carriers[carrier[k]] == null) continue;
                if (Count == Spots.Length) System.Array.Resize(ref Spots, Spots.Length * 2);
                float b = Drips.Any();
                var s = new Spot
                {
                    On = HolderOf(carriers[carrier[k]]), At = held[carrier[k]].MultiplyPoint3x4(p.At), Area = started ? 0f : p.Area, Aim = p.Area, Blade = carrier[k] >= blades,
                    Film = Film, Holds = Mathf.Lerp(KeepsLeast, KeepsMost, Drips.Any()), Pulse = 1f, Fall = -1f, Beat = b, Left = 9f,
                    Belly = p.Thick >= 0.03f, Size = Mathf.Lerp(RimLeast, RimMost, b), Stops = StopsLeast * Mathf.Pow(StopsMost / StopsLeast, Drips.Any()),
                };
                s.Goes = Next(s, 0.1f);
                s.Hangs = s.Goes * Drips.Any();
                Spots[Count++] = s;
            }
            started = true;
        }

        private int HolderOf(Transform t)
        {
            for (int i = 0; i < holders; i++) if (ReferenceEquals(Holders[i].Is, t)) return i;
            if (holders == Holders.Length) System.Array.Resize(ref Holders, holders * 2);
            Holders[holders] = new Holder { Is = t, Seen = -1 };
            return holders++;
        }

        // Where a holder is this frame, asked of the game once; false when it is there no more.
        private bool At(int k)
        {
            ref Holder h = ref Holders[k];
            if (h.Seen == turn) return !h.Gone;
            h.Seen = turn;
            h.Gone = h.Is == null;
            if (!h.Gone) h.To = h.Is.localToWorldMatrix;
            return !h.Gone;
        }

        // Let go of the one that is being looked at, as it is no longer followed.
        internal void Drop()
        {
            if (tracing != this) return;
            if (second != null) { second = null; waiting--; }
            if (waiting > 0) { failed = true; return; }       // its picture is still on the way: whoever brings it finds nobody waiting and clears up
            Wait();
            tracing = null;
        }

        private static void Wait()
        {
            if (second != null) { second = null; waiting--; }
            if (waiting > 0) AsyncGPUReadback.WaitAllRequests();
            try { job?.Wait(); } catch (System.AggregateException) { }
            job = null;
        }

        internal static void Finish()
        {
            Wait();
            tracing = null;
            if (above.IsCreated) { above.Dispose(); below.Dispose(); }
        }

        // ---- The water ----

        // Water on skin that has long stood in this rain (mm). rate: mm a second.
        internal static float Steady(float rate) => rate <= 0f ? 0f : (KeepsLeast + KeepsMost) * 0.5f + Mathf.Pow(rate / Drains, 1f / Falls);

        // rate: the rain on it now (mm a second); wind: the air's motion; eye: the camera; strength: the setting.
        internal void Step(Drips drips, float dt, float rate, Vector3 velocity, Vector3 spin, Vector3 wind, Vector3 eye, float strength, bool frozen)
        {
            Take();
            if (dt <= 0f) return;
            Standing(dt);
            Vector3 centre = Body.position;
            float speed = (velocity - wind).magnitude, away = Vector3.Distance(eye, centre) - 6f;      // to the near side of it
            float drive = 0.01f * speed * speed;                 // the air's pull on a drop against its weight
            float shows = strength <= 0f || frozen ? 0f : (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(CalmTo, TornFrom, speed))) * (1f - Mathf.InverseLerp(NoneFrom, NoneAt, away));
            // Further off fewer drops stand for more, each decided as it leaves.
            float keep = Mathf.Clamp(12f / Mathf.Max(away, 1f), 0.3f, 1f), weight = Mathf.Min(1f, strength) * shows * Mathf.Sqrt(1f / keep);
            float grow = Mathf.Max(strength, 1f), all = 0f, films = 0f;
            turn++;
            Vector3 lean = (Vector3.down - (velocity - wind) * (0.01f * speed)).normalized;      // how the air leans over what hangs
            if (shows > 0f) Cast(2);
            for (int k = 0; k < Count; k++)
            {
                ref Spot s = ref Spots[k];
                if (!At(s.On) || s.Aim <= 0f && s.Area < 0.0005f)
                {
                    if (tracing != this) Spots[k--] = Spots[--Count];      // the trace knows them by their number
                    continue;
                }
                if (s.Blade && !standing) { s.Area = s.Aim = 0f; continue; }
                s.Since += dt;
                if (((turn + k) & 7) == 0)                       // its account, every eighth frame: that changes slowly
                {
                    float gone = s.Since;
                    s.Since = 0f;
                    if (s.Area != s.Aim) s.Area = Mathf.MoveTowards(s.Area, s.Aim, gone * 0.4f * Mathf.Max(s.Aim, s.Area));
                    // The water comes in waves: rivulets join, stop and start.
                    float t = drips.Clock * (0.35f + s.Beat) + s.Beat * 500f;
                    s.Pulse = 1f + 0.3f * Mathf.Sin(t) * Mathf.Sin(t * 1.73f) + 0.12f * Mathf.Sin(t * 4.1f);
                    float runs = Mathf.Max(s.Film - s.Holds, 0f), gives = frozen ? 0f : Drains * Mathf.Pow(runs, Falls) * s.Pulse;
                    if (gives * s.Area * 1000f < s.Stops) gives = 0f;
                    gives = Mathf.Min(gives, runs / gone * 0.5f);
                    float dries = rate > 0f || frozen ? 0f : Mathf.Min(Evaporates, s.Film / gone);
                    s.Film = Mathf.Max(s.Film + (rate - gives - dries) * gone, 0f);
                    s.Flow = gives * s.Area * 1000f * grow;
                    Struck += rate * s.Area * gone; Shed += gives * s.Area * gone; Dried += dries * s.Area * gone;
                }
                films += s.Film;
                float flow = s.Flow;
                all += flow;
                s.Left += dt;
                s.Hangs += flow * dt;
                if (frozen) continue;
                if (flow <= 0f) { s.Hangs = Mathf.Max(s.Hangs - dt * 0.0002f, 0f); s.Runs = false; }

                if (s.Runs ? flow < DripsAt : flow > RunsAt) { s.Runs = !s.Runs; s.Goes = Next(s, flow); }
                float goes = s.Goes / (1f + drive);              // sooner in moving air
                if (s.Fall >= 0f && s.Fall < 0.06f) { s.Hangs = 0f; continue; }      // it stands on the ground: the water just runs down
                bool leaves = s.Hangs >= goes, seen = shows > 0f && away < Drips.HangsTo;
                if (!leaves && !seen) continue;
                if (shows <= 0f) { s.Hangs = Mathf.Min(s.Hangs, goes); continue; }
                ref Matrix4x4 to = ref Holders[s.On].To;         // written out: this runs for every place, every frame
                float ax = s.At.x, ay = s.At.y, az = s.At.z;
                Vector3 p;
                p.x = to.m00 * ax + to.m01 * ay + to.m02 * az + to.m03;
                p.y = to.m10 * ax + to.m11 * ay + to.m12 * az + to.m13;
                p.z = to.m20 * ax + to.m21 * ay + to.m22 * az + to.m23;
                if (!leaves && (s.Fall < 0f || !drips.Sees(p))) continue;
                Vector3 moves = default;
                if (leaves) moves = velocity + Vector3.Cross(spin, p - centre);
                for (int many = 0; leaves && many < 4; many++)
                {
                    // It has been gone for as long as the water after it took to come.
                    float past = Mathf.Min((s.Hangs - goes) / Mathf.Max(flow, 1e-4f), dt);
                    float falls = goes * (s.Runs ? 1f : 1f - Mathf.Lerp(StaysLeast, StaysMost, Drips.Any()));
                    if (s.Fall >= 0f && (keep >= 1f || Drips.Any() < keep))
                        drips.Let(p - moves * past, moves, Drips.Air(p, wind), past, falls, s.Runs, flow, s.Fall, weight, speed);
                    s.Hangs -= falls;
                    s.Left = past;
                    s.Goes = Next(s, flow);
                    goes = s.Goes / (1f + drive);
                    leaves = s.Hangs >= goes;
                }
                if (leaves) s.Hangs = goes;                       // more than can be shown
                if (seen && s.Fall >= 0f && drips.Sees(p)) drips.Hang(p, lean, s.Runs ? 0.04f : s.Hangs, s.Runs ? 0.08f : goes, s.Runs ? flow : 0f, s.Left, s.Beat, weight, s.Belly, s.Runs || flow <= 0f ? 0f : 1f - (goes - s.Hangs) / (flow * Necks));
            }
            Given = all;
            Film = Count > 0 ? films / Count : Mathf.Max(Film + (rate - (frozen ? 0f : Drains * Mathf.Pow(Mathf.Max(Film - KeepsLeast, 0f), Falls))) * dt, 0f);
        }

        // How much gathers here before it goes: a drop of about this place's size, or a stretch of string.
        private static float Next(in Spot s, float flow) => s.Runs ? Mathf.Max(0.6f, flow / 6f) * Mathf.Lerp(0.8f, 1.2f, Drips.Any()) : (s.Belly ? Round + RoundMore * Mathf.Sqrt(flow) : Edge + EdgeMore * Mathf.Sqrt(flow)) * s.Size / (1f - (StaysLeast + StaysMost) * 0.5f)
            * (1f + (flow > 0.8f ? 0.2f : 0.03f) * (Drips.Any() * 2f - 1f));        // one place's drops are nearly alike until it is close to running

        // How far the drops fall from a few of the places, in turn; new ones first.
        private void Cast(int many)
        {
            for (int k = 0, n = 0; k < Count && n < 12; k++) if (Spots[k].Fall < 0f) { Below(k); n++; }
            for (int n = 0; n < many && Count > 0; n++) Below(cast = (cast + 1) % Count);
        }

        private void Below(int k)
        {
            ref Spot s = ref Spots[k];
            if (!At(s.On)) return;
            Vector3 p = Holders[s.On].To.MultiplyPoint3x4(s.At);
            float floor = Datum.LocalSeaY;
            // A tyre stands a little in the ground: then nothing is met going down from its lowest point, and the ground is just above it.
            if (Physics.Raycast(p, Vector3.down, out RaycastHit hit, 60f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
                || Physics.Raycast(p + Vector3.up * 0.4f, Vector3.down, out hit, 0.4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) floor = Mathf.Max(floor, hit.point.y);
            s.Fall = Mathf.Clamp(p.y - floor, 0.02f, 60f);
        }

        // Whether its blades stand still: they have for three seconds.
        private void Standing(float dt)
        {
            if (blade == null) { standing = false; return; }
            Quaternion now = Quaternion.Inverse(Body.rotation) * blade.rotation;
            bool turns = Quaternion.Angle(now, bladeWas) > 6f * dt + 0.05f;
            bladeWas = now;
            still = turns ? 0f : still + dt;
            if (!standing && still > 3f) { standing = true; traced = -100f; stood.Clear(); }
            else if (turns) standing = false;
        }
    }
}
