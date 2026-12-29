using System.Collections.Generic;
using UnityEngine;

namespace CanopyRain
{
    // Helicopter and tiltrotor blades turning in the rain (Reference/ROTOR_LOOK.md): keeps RotorWash, the air they drive, up to date for
    // the nearest ones, and hands it to the shader, which bends the falling rain by it (RotorRain.cginc). Goes by what the game knows of each rotor: its place,
    // speed and pull; never by an aircraft's name.
    internal sealed class RotorRain
    {
        private const float Reach = 200f;

        internal sealed class Rotor
        {
            internal Aircraft Craft;
            internal RotorShaft Shaft;              // one of these two
            internal ConstantSpeedProp Prop;
            internal Transform At;
            internal float R, Share, Mass;          // m; its share of the aircraft's weight; kg
            internal float Away;                    // m from the camera
            internal bool Known;                    // the smoothed values below have been set
            internal float Pull, Rides, Ground;
            internal Vector3 Moves;
            internal int Look;
        }

        private readonly List<Rotor> all = new List<Rotor>();
        private readonly Dictionary<Component, Rotor> known = new Dictionary<Component, Rotor>();
        private readonly List<Component> gone = new List<Component>();
        private readonly System.Comparison<Rotor> nearest = (a, b) => a.Away.CompareTo(b.Away);
        private readonly Vector4[] hub = new Vector4[RotorWash.Max], up = new Vector4[RotorWash.Max], lean = new Vector4[RotorWash.Max], move = new Vector4[RotorWash.Max];
        private readonly Vector4[] eyes = new Vector4[RainPhysics.Speeds];
        private Vector3 origin;
        private float next;
        private int kind;
        private bool sent;

        internal int Found => all.Count;
        // How far above the camera (and to which side) the rain comes from that passes it, for each speed of drop.
        internal static readonly Vector3[] EyeShift = new Vector3[RainPhysics.Speeds];

        private static readonly int CountId = Shader.PropertyToID("_RainRotors");
        private static readonly int HubId = Shader.PropertyToID("_RainRotorHub");
        private static readonly int UpId = Shader.PropertyToID("_RainRotorUp");
        private static readonly int LeanId = Shader.PropertyToID("_RainRotorLean");
        private static readonly int MoveId = Shader.PropertyToID("_RainRotorMove");
        private static readonly int EyeId = Shader.PropertyToID("_RainRotorEye");
        private static readonly int WindsId = Shader.PropertyToID("_RainRotorWinds");

        // Paused: the air hangs there, and only goes along when the world's origin moves with the free camera.
        internal void Still(Vector3 wind)
        {
            Vector3 moved = Datum.originPosition - origin;
            if (moved == Vector3.zero || !sent) return;
            origin += moved;
            foreach (Rotor r in all) r.Ground += moved.y;
            for (int i = 0; i < RotorWash.Count; i++) { RotorWash.Discs[i].Hub += moved; RotorWash.Discs[i].Ground += moved.y; }
            Send(wind);
        }

        // rain: 0..1, none when it snows.
        internal void Step(float dt, Vector3 eye, Vector3 wind, float rain)
        {
            if (rain <= 0.001f) { Off(); return; }
            if (dt <= 0f) return;
            RotorWash.Count = 0;
            Vector3 home = Datum.originPosition, moved = home - origin;
            origin = home;
            if (moved != Vector3.zero) foreach (Rotor r in all) r.Ground += moved.y;
            float now = Time.unscaledTime;
            if (now >= next || next > now + 5f) { next = now + 1f; Find(eye); }

            foreach (Rotor r in all) r.Away = r.At != null ? (r.At.position - eye).magnitude : 1e6f;
            all.Sort(nearest);
            // Fade by how much nearer each is than the first one left out, so none pops in or out.
            float last = all.Count > RotorWash.Max ? all[RotorWash.Max].Away : 1e6f;
            foreach (Rotor r in all)
            {
                if (RotorWash.Count >= RotorWash.Max) break;
                if (r.At == null || r.Craft == null || r.Away > Reach) continue;
                float turns = r.Shaft != null ? (r.Shaft.detached ? 0f : r.Shaft.angularSpeed * r.Shaft.directionMult) : -r.Prop.angularVelocity * (int)r.Prop.turnDirection;
                float speed = Mathf.Abs(turns);
                Vector3 axis = r.Shaft != null ? r.At.up : r.At.forward;
                // A propeller, and a tiltrotor flying like a plane, blow along, not down.
                float seen = Mathf.Clamp01((last - r.Away) / (0.1f * last)) * Mathf.Clamp01((Reach - r.Away) / 40f) * RotorWash.Smooth(0.35f, 0.6f, axis.y);
                if (seen <= 0f) { r.Known = false; continue; }

                if (speed < 0.2f) { r.Known = true; r.Pull = 0f; continue; }

                Aim(r, dt, axis);
                ref RotorWash.Disc d = ref RotorWash.Discs[RotorWash.Count];
                Vector3 middle = r.At.position + axis * r.Rides * 0.6f;
                Land(r, middle);
                r.Known = true;
                d.Set(middle, axis, r.R, r.Pull, LevelInfo.GetAirDensity(middle.GlobalY()), r.Moves - wind, r.Ground);
                d.Moves = r.Moves;
                d.Down *= seen;
                d.Force *= seen;

                RotorWash.Count++;
            }
            Eyes(eye, wind);
            Send(wind);
        }

        // Its pull and motion, evened out: the rain already falling through its air must not jump with every pull of the lever.
        private static void Aim(Rotor r, float dt, Vector3 axis)
        {
            Aircraft a = r.Craft;
            float pull = r.Shaft != null ? r.Shaft.GetThrust() : r.Prop.GetThrust(), weight = r.Mass * 9.81f * r.Share;
            // One flown on somebody else's computer may not know its pull: then it carries its share of the weight.
            if (a.radarAlt > 3f && pull < 0.2f * weight) pull = weight;
            pull = Mathf.Clamp(pull, 0f, 3f * weight);
            float full = r.Shaft != null ? r.Shaft.GetRPMRatio() : r.Prop.GetRPMRatio();
            if (full < 0.3f) pull *= full / 0.3f;
            Vector3 moves = a.rb != null ? a.rb.linearVelocity : Vector3.zero;
            float rides = 0f;
            if (r.Shaft != null && r.Shaft.rotors.Length > 0 && r.Shaft.rotors[0] != null && r.Shaft.rotors[0].tip != null)
                rides = Mathf.Clamp(Vector3.Dot(r.Shaft.rotors[0].tip.position - r.At.position, axis), -0.2f * r.R, 0.3f * r.R);
            float k = r.Known ? 1f - Mathf.Exp(-dt * 1.2f) : 1f, q = r.Known ? 1f - Mathf.Exp(-dt * 4f) : 1f;
            r.Pull += (pull - r.Pull) * k;
            r.Moves += (moves - r.Moves) * q;
            r.Rides += (rides - r.Rides) * q;
        }

        // The ground under it, looked for now and then. The sea has the game's own spray.
        private static void Land(Rotor r, Vector3 middle)
        {
            if (r.Known && r.Look++ % 8 != 0) return;
            float under = Ray(middle);
            r.Ground = !r.Known || Mathf.Abs(under - r.Ground) > 6f ? under : Mathf.Lerp(r.Ground, under, 0.5f);
        }

        private static float Ray(Vector3 from)
        {
            float sea = Datum.LocalSeaY;
            if (!Physics.Raycast(from, Vector3.down, out RaycastHit hit, 90f, (int)PhysicsLayers.StaticsMask | (int)PhysicsLayers.ShipsMask, QueryTriggerInteraction.Ignore)) return Mathf.Max(sea, from.y - 1000f);
            return Mathf.Max(hit.point.y, sea);
        }

        // The rain that passes the camera came from elsewhere: the boxes of rain round the camera are laid round that place. One speed of drop
        // a frame, a step nearer each time; being a little behind only moves where the box ends, never a drop.
        private void Eyes(Vector3 eye, Vector3 wind)
        {
            for (int n = 0; n < (sent ? 1 : RainPhysics.Speeds * 6); n++)
            {
                kind = (kind + 1) % RainPhysics.Speeds;
                Vector3 from = eye + EyeShift[kind], miss = eye - Bend(from, new Vector3(wind.x, -RainPhysics.SpeedOf(kind), wind.z));
                Vector3 shift = EyeShift[kind] + new Vector3(miss.x * 0.7f, miss.y * 0.35f, miss.z * 0.7f);
                EyeShift[kind] = Vector3.ClampMagnitude(shift, 60f);
            }
        }

        private const int Steps = 12;               // of the way through the rotors' air, as in RotorRain.cginc

        // As RotorBend in RotorRain.cginc.
        internal static Vector3 Bend(Vector3 p, Vector3 fall)
        {
            float vt = Mathf.Max(-fall.y, 0.5f), since = 0f;
            for (int i = 0; i < RotorWash.Count; i++)
            {
                ref RotorWash.Disc d = ref RotorWash.Discs[i];
                float t = (d.Hub.y + 1.3f * d.R - p.y) / vt;
                if (t <= 0f) continue;
                Vector2 a = new Vector2(p.x - d.Hub.x, p.z - d.Hub.z), b = new Vector2(d.Moves.x - fall.x, d.Moves.z - fall.z) * t;
                Vector2 c = a + b * Mathf.Clamp01(-Vector2.Dot(a, b) / Mathf.Max(b.sqrMagnitude, 1e-4f));
                if (c.sqrMagnitude <= 30f * d.R * d.R) since = Mathf.Max(since, t);
            }
            if (since <= 0f) return p;
            since = Mathf.Min(since, 12f);
            float dt = since / Steps, ago = since;
            Vector3 w = new Vector3(0f, -vt, 0f), wind = new Vector3(fall.x, 0f, fall.z);
            p -= fall * since;
            for (int s = 0; s < Steps; s++)
            {
                ago -= dt;
                Vector3 air = RotorWash.At(p, ago);
                float f = 9.81f * (w - air).magnitude / (vt * vt) * dt, k = 1f / (1f + f);
                w = new Vector3((w.x + f * air.x) * k, (w.y - 9.81f * dt + f * air.y) * k, (w.z + f * air.z) * k);
                p += (w + wind) * dt;
            }
            return p;
        }

        private void Send(Vector3 wind)
        {
            if (RotorWash.Count == 0) { Off(); return; }
            float most = 0f;
            for (int i = 0; i < RotorWash.Count; i++)
            {
                ref RotorWash.Disc d = ref RotorWash.Discs[i];
                most += d.R;
                hub[i] = new Vector4(d.Hub.x, d.Hub.y, d.Hub.z, d.R);
                up[i] = new Vector4(d.Up.x, d.Up.y, d.Up.z, d.Down);
                lean[i] = new Vector4(d.Lean.x, d.Lean.y, d.Lean.z, d.Force);
                move[i] = new Vector4(d.Moves.x, d.Moves.y, d.Moves.z, d.Ground);
            }
            for (int k = 0; k < eyes.Length; k++) eyes[k] = EyeShift[k];
            Shader.SetGlobalVectorArray(HubId, hub);
            Shader.SetGlobalVectorArray(UpId, up);
            Shader.SetGlobalVectorArray(LeanId, lean);
            Shader.SetGlobalVectorArray(MoveId, move);
            Shader.SetGlobalVectorArray(EyeId, eyes);
            Shader.SetGlobalVector(WindsId, new Vector4(wind.x, wind.y, wind.z, 1.05f * most));
            Shader.SetGlobalFloat(CountId, RotorWash.Count);
            sent = true;
        }

        internal void Off()
        {
            RotorWash.Count = 0;
            if (!sent) return;
            sent = false;
            for (int k = 0; k < eyes.Length; k++) { EyeShift[k] = Vector3.zero; eyes[k] = Vector4.zero; }
            Shader.SetGlobalVectorArray(EyeId, eyes);
            Shader.SetGlobalFloat(CountId, 0f);
        }

        // Every rotor of the aircraft near by but the small ones at their tails.
        private void Find(Vector3 eye)
        {
            all.Clear();
            foreach (Aircraft a in UnitRegistry.allAircraft)
            {
                if (a == null || (a.transform.position - eye).sqrMagnitude > (Reach + 60f) * (Reach + 60f)) continue;
                float most = 0f, area = 0f, mass = 0f;
                foreach (IEngine e in a.engines) most = Mathf.Max(most, Radius(e));
                if (most < 1f) continue;
                foreach (IEngine e in a.engines) { float r = Radius(e); if (r > 0.4f * most) area += r * r; }
                mass = Mathf.Max(a.GetMass(), 300f);
                foreach (IEngine e in a.engines)
                {
                    float R = Radius(e);
                    if (R <= 0.4f * most) continue;
                    var c = (Component)e;
                    if (!known.TryGetValue(c, out Rotor r)) known[c] = r = new Rotor { Craft = a, Shaft = e as RotorShaft, Prop = e as ConstantSpeedProp, At = c.transform };
                    r.R = R;
                    r.Mass = mass;
                    r.Share = R * R / area;
                    all.Add(r);
                }
            }
            gone.Clear();
            foreach (KeyValuePair<Component, Rotor> p in known) if (p.Key == null || !all.Contains(p.Value)) gone.Add(p.Key);
            foreach (Component c in gone) known.Remove(c);
        }

        private static float Radius(IEngine e)
        {
            if (e is RotorShaft s && s != null) return s.rotors != null && s.rotors.Length > 0 && s.rotors[0] != null && s.rotors[0].hinge != null ? s.bladeLength + s.rotors[0].GetDistanceFromAxis() : 0f;
            // The game counts airscrews of planes among these too: they are left out by which way they blow.
            if (e is ConstantSpeedProp p && p != null) return p.blades != null && p.blades.Count > 0 ? p.bladeLength : 0f;
            return 0f;
        }
    }
}
