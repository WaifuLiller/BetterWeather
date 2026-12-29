using System;
using System.Threading.Tasks;
using UnityEngine;

namespace CanopyRain
{
    // The water on glass that lies nearly level (roof windows, the crown of a canopy): a second tile (RainSim) for water that hardly anything
    // drives. It runs only while the aircraft has such glass, it is wet and the air is slow: from 30 m/s on the tilt no longer matters.
    // The tile is fixed to the glass, a quarter of the compass each (front, back, both sides, by the way the glass slopes), so the drops stay where
    // they are as the aircraft pitches and rolls: only the way they run turns, by what drives them on all of that glass together.
    // How level glass is goes by the gravity one feels in it, slowly followed. Reference/LEVEL_LOOK.md has the numbers.
    internal sealed class LevelGlass : IDisposable
    {
        // Sine of the tilt: up to the first the tile has the glass to itself, from the second on (35 degrees) it has none.
        internal const float Level = 0.36f, Steep = 0.58f;
        private const float Gone = 30f;                        // airspeed (m/s) from which on it does not show
        private static readonly int FeltId = Shader.PropertyToID("_RainFelt");

        internal readonly RainSim Sim = new RainSim(true);
        internal float Shown { get; private set; }             // 0..1
        internal float Area { get; private set; }              // of level glass, m2
        private Vector3 felt = Vector3.down, pull = Vector3.down;      // the way gravity is felt (aircraft space): slowly followed, and sooner
        private bool known;

        // Points of the glass that can come to lie level, each with its share of the area.
        private struct Spot { public Vector3 Out; public float Area; }
        private volatile Spot[] spots = Array.Empty<Spot>();
        private bool asked;
        private int version = -1;
        private float next;                                    // when to look at the glass again: flying it flexes a little all the time

        private void Look(GlassEdges edges)
        {
            if (asked || edges.Glass == null || !edges.Glass.IsCreated() || edges.Drawn == version || Time.unscaledTime < next) return;
            next = Time.unscaledTime + 2f;
            asked = true;
            int drawn = version = edges.Drawn;
            SnowSlide.Read(edges, g =>
            {
                asked = false;
                if (g == null) { version = -1; return; }
                Task.Run(() => { Spot[] s = Pick(g); if (version == drawn) spots = s; });
            });
        }

        private static Spot[] Pick(SnowSlide.Glass g)
        {
            SnowSlide.Prepare(g);
            int step = Mathf.Max(g.Places.Count / 1500, 1), n = 0;
            var s = new Spot[g.Places.Count / step + 1];
            for (int i = 0; i < g.Places.Count; i += step)
            {
                Vector3 up = g.Out[g.Places[i]];
                if (up.y > 0.5f) s[n++] = new Spot { Out = up, Area = Piece(g, g.Places[i]) * step };
            }
            Array.Resize(ref s, n);
            return s;
        }

        // The size of one point's piece of the glass, by how the map is laid out.
        private static float Piece(SnowSlide.Glass g, int i)
        {
            Vector3 p = g.At[i];
            float side = new Vector2(p.x, p.z - Mathf.Clamp(p.z, -g.Middle.w, g.Middle.w)).magnitude, angle = Mathf.Atan2(side, p.y), far = angle * g.Map.z;
            float about = p.z > -g.Middle.w && p.z < g.Middle.w || far < 1e-4f ? 1f : side / far;
            return new Vector2(side, p.y).magnitude / g.Map.z * about / (g.Map.x * g.Wide * g.Map.y * g.Long);
        }

        private Spot[] summed;
        private Vector3 summedAt, sumAcross, sumDown;
        private float sumArea;

        // All level spots at once, as the push of gravity and air on the water is the same for each but for its slope.
        private void Sum(Spot[] all)
        {
            summed = all;
            summedAt = felt;
            sumAcross = sumDown = Vector3.zero;
            sumArea = 0f;
            foreach (Spot s in all)
            {
                Vector3 up = s.Out;
                float tilt = (felt - up * Vector3.Dot(felt, up)).magnitude, part = s.Area * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(Level, Steep, tilt)));
                if (part <= 0f) continue;
                // Down the glass, and across it: as Region in the shader.
                bool sides = Mathf.Abs(up.x) > Mathf.Abs(up.z);
                Vector3 down = sides ? new Vector3(up.x < 0f ? -1f : 1f, 0f, 0f) : new Vector3(0f, 0f, up.z < 0f ? -1f : 1f), across = sides ? new Vector3(0f, 0f, -1f) : new Vector3(1f, 0f, 0f);
                sumAcross += (across - up * Vector3.Dot(up, across)) * part;       // what pushes along the glass is all but what pushes into it
                sumDown += (down - up * Vector3.Dot(up, down)) * part;
                sumArea += part;
            }
        }

        // Once a frame. gravity: as felt in the aircraft (its space, m/s2); air: the airflow over it (its space, m/s). The rest as RainSim.Advance.
        internal void Step(float dt, GlassEdges edges, bool wet, Vector3 gravity, Vector3 air, float melted, float rain, float mist, float airspeed, float clearing, float snow, bool begins)
        {
            Vector3 now = gravity.sqrMagnitude > 1f ? gravity.normalized : pull;
            felt = known ? Vector3.Lerp(felt, now, 1f - Mathf.Exp(-dt / 4f)).normalized : now;
            pull = known ? Vector3.Lerp(pull, now, 1f - Mathf.Exp(-dt / 0.8f)).normalized : now;
            known = true;
            if (wet) Look(edges);

            Vector2 drive = Vector2.zero;
            float area = 0f, drag = airspeed * airspeed / 625f;            // as in the shader: the air pulls as hard as gravity at 25 m/s
            Vector3 blows = airspeed > 0.1f ? air / airspeed : Vector3.zero;
            if (wet && airspeed < Gone + 15f)
            {
                // Which spots lie level enough goes by gravity as it is slowly felt: gone through again only when that has turned, or the glass is new.
                Spot[] all = spots;
                if (all != summed || (felt - summedAt).sqrMagnitude > 0.003f * 0.003f) Sum(all);
                Vector3 push = pull + blows * drag;
                drive = new Vector2(Vector3.Dot(sumAcross, push), Vector3.Dot(sumDown, push));
                area = sumArea;
            }
            Area = area;
            if (area < 0.005f)
            {
                if (Sim.Count > 0) Sim.Clear();
                Shown = 0f;
            }
            else
            {
                Sim.Drive = drive / area;
                Sim.Melting = melted;
                Sim.Advance(dt, rain, mist, airspeed, clearing, snow);
                // Where the other tile has water already this one takes over slowly, with time to get wet.
                Shown = begins ? 1f : Mathf.MoveTowards(Shown, 1f, dt / 6f);
            }
            float shows = Shown * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(14f, Gone, airspeed)));
            Shader.SetGlobalVector(FeltId, new Vector4(felt.x, felt.y, felt.z, shows));
        }

        internal void Clear()
        {
            Sim.Clear();
            spots = Array.Empty<Spot>();                       // it may be another aircraft's from here on
            version = -1;
            next = 0f;
            known = false;
            Shown = Area = 0f;
            Shader.SetGlobalVector(FeltId, new Vector4(0f, -1f, 0f, 0f));
        }

        public void Dispose()
        {
            Shader.SetGlobalVector(FeltId, new Vector4(0f, -1f, 0f, 0f));
            Sim.Dispose();
        }
    }
}
