using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace CanopyRain
{
    // The lights that matter most round the camera, for the rain they shine on and the glow they make in the
    // wet air (shader pass 17): the game's own (landing lights, buildings, flares, explosions, lightning).
    internal sealed class RainLamps
    {
        internal const int Max = 8;
        private const float Again = 0.5f;

        // An aircraft mod's lamp that draws its beam in the air by itself, known by its light's name: it lights the drops, but gets no
        // glow of ours on top. The mod reads how hazy the rain is from _RainLampHaze.
        private const string DrawsItsOwn = "light, own haze";
        private const float HotSpot = 6f;           // half of a landing light's bright middle (degrees), where the light carries a picture of its beam

        private struct Lamp { public Vector3 At, To; public Color Is; public float Range, Outer, Inner, Score; public bool Own; }

        private static readonly int AtId = Shader.PropertyToID("_RainLampAt");
        private static readonly int IsId = Shader.PropertyToID("_RainLampIs");
        private static readonly int ToId = Shader.PropertyToID("_RainLampTo");
        private static readonly int CountId = Shader.PropertyToID("_RainLamps");
        private static readonly int OwnId = Shader.PropertyToID("_RainLampOwn");
        private static readonly int HazeId = Shader.PropertyToID("_RainLampHaze");
        private readonly float[] own = new float[Max];
        private bool[] draws = new bool[0];         // which of those found draw their own (a name costs garbage: read when they are found)
        private readonly Vector4[] at = new Vector4[Max], shine = new Vector4[Max], to = new Vector4[Max];
        private readonly List<Lamp> lamps = new List<Lamp>(64);
        private Light[] found = new Light[0];
        private LandingGear[] legs = new LandingGear[0];      // the leg each of them sits on
        private float next;

        internal int Count { get; private set; }
        internal int Found => found.Length;

        internal void Begin(Vector3 eye, float now, int notOnly)
        {
            lamps.Clear();
            if (now >= next || now < next - 10f)
            {
                next = now + Again;
                found = Object.FindObjectsByType<Light>(FindObjectsSortMode.None);
                // A scene holds a hundred and more; the sun and the like never count.
                found = System.Array.FindAll(found, l => l.type == LightType.Point || l.type == LightType.Spot);
                if (draws.Length < found.Length) draws = new bool[found.Length + 32];
                if (legs.Length < found.Length) legs = new LandingGear[found.Length + 32];
                for (int i = 0; i < found.Length; i++) { draws[i] = found[i].name == DrawsItsOwn; legs[i] = null; }
                Legs();
            }
            for (int i = 0; i < found.Length; i++)
            {
                Light l = found[i];
                if (l == null || !l.isActiveAndEnabled || l.intensity <= 0f || (l.type != LightType.Point && l.type != LightType.Spot)) continue;
                if ((l.cullingMask & ~notOnly) == 0 || l.range < 3f) continue;               // the cockpit's own
                if (LightningStorm.Now != null && LightningStorm.Now.IsOurs(l)) continue;      // lights the rain by itself, all of it at once
                // The landing light burns from the moment the gear begins to move, and with the nav lights on even folded away: then it points up inside the aircraft.
                float down = Down(legs[i]);
                if (down <= 0f) continue;
                Transform t = l.transform;
                Vector3 p = t.position;
                if (l.range < 12f && (p - eye).sqrMagnitude < 9f) continue;
                Color c = l.color.linear;
                if (l.useColorTemperature) c *= Mathf.CorrelatedColorTemperatureToRGB(l.colorTemperature);
                bool spot = l.type == LightType.Spot;
                Add(eye, p, t.forward, c * (l.intensity * down), l.range, spot ? Mathf.Cos(l.spotAngle * 0.5f * Mathf.Deg2Rad) : -2f, spot ? Mathf.Cos((draws[i] && l.cookie != null ? HotSpot : l.innerSpotAngle * 0.5f) * Mathf.Deg2Rad) : -1f, draws[i]);
            }
        }

        private readonly Dictionary<Transform, LandingGear> hinges = new Dictionary<Transform, LandingGear>();

        // Finds the leg each light sits on: by the hinge that folds it, as the gear itself can be kept elsewhere on the aircraft.
        private void Legs()
        {
            hinges.Clear();
            foreach (LandingGear g in Object.FindObjectsByType<LandingGear>(FindObjectsSortMode.None)) if (g.gearHinge != null && g.foldDegrees != 0f) hinges[g.gearHinge] = g;
            if (hinges.Count == 0) return;
            for (int i = 0; i < found.Length; i++)
                for (Transform t = found[i].transform; t != null; t = t.parent) if (hinges.TryGetValue(t, out legs[i])) break;
        }

        // How far down a leg is, for the light on it: 1 when it is out, 0 from 25 degrees off that.
        private static float Down(LandingGear leg) => leg == null ? 1f : Mathf.InverseLerp(25f, 5f, leg.foldAmount * Mathf.Abs(leg.foldDegrees));

        internal void Add(Vector3 eye, Vector3 p, Vector3 forward, Color shines, float range, float outer = -2f, float inner = -1f, bool draws = false)
        {
            // Worth: its light at the camera, or, with the camera out of its reach, how big its glow is from there.
            float d = Mathf.Max((p - eye).magnitude, 2f), bright = Mathf.Max(shines.r, Mathf.Max(shines.g, shines.b));
            if (d > range + 1500f) return;
            lamps.Add(new Lamp { At = p, To = forward, Is = shines, Range = range, Outer = outer, Inner = Mathf.Max(inner, outer + 0.01f), Score = bright / d, Own = draws });
        }

        internal void Send(float strength)
        {
            lamps.Sort((a, b) => b.Score.CompareTo(a.Score));
            Count = strength > 0f ? Mathf.Min(lamps.Count, Max) : 0;
            // Fade by how far each is above the first one left out, so none pops in or out.
            float least = lamps.Count > Max ? lamps[Max].Score : 0f;
            for (int i = 0; i < Count; i++)
            {
                Lamp l = lamps[i];
                float k = strength * (1f - least / Mathf.Max(l.Score, 1e-6f));
                at[i] = new Vector4(l.At.x, l.At.y, l.At.z, l.Range);
                shine[i] = new Vector4(l.Is.r * k, l.Is.g * k, l.Is.b * k, l.Outer);
                own[i] = l.Own ? 1f : 0f;
                to[i] = new Vector4(l.To.x, l.To.y, l.To.z, 1f / (l.Inner - l.Outer));
            }
            Shader.SetGlobalVectorArray(AtId, at);
            Shader.SetGlobalVectorArray(IsId, shine);
            Shader.SetGlobalVectorArray(ToId, to);
            Shader.SetGlobalFloatArray(OwnId, own);
            Shader.SetGlobalFloat(CountId, Count);
        }

        internal void Off()
        {
            Count = 0;
            Shader.SetGlobalFloat(CountId, 0f);
            Haze(0f);
        }

        // How much of a lamp's light a metre of the wet air scatters, for the lamps that draw their own beam.
        internal void Haze(float of) => Shader.SetGlobalFloat(HazeId, of);
    }

    // The glow of lamps in wet air (shader passes 17 and 13), on the world camera before the falling rain.
    internal sealed class GlowPass : GraphPass
    {
        internal Material Material;
        internal float Haze;                      // how much light a metre of air scatters
        internal bool Any;

        private static readonly int HazeId = Shader.PropertyToID("_RainHaze");
        private static readonly int MapId = Shader.PropertyToID("_RainShaftMap");
        private const int GlowPassIndex = 17, OnPassIndex = 13;

        internal GlowPass() : base("Lights in the rain", RenderPassEvent.AfterRenderingTransparents, readsDepthTexture: true) { }

        protected override void Draw(CommandBuffer cmd, in Frame f)
        {
            if (Material == null || !Any) return;
            WorldView.Set(cmd, f.Camera);
            RenderTextureDescriptor half = WorldView.Half(f.Descriptor, false);
            cmd.SetGlobalFloat(HazeId, Haze);
            cmd.GetTemporaryRT(MapId, half, FilterMode.Bilinear);
            cmd.SetRenderTarget(MapId);
            WorldView.Size(cmd, half.width, half.height);
            cmd.DrawProcedural(Matrix4x4.identity, Material, GlowPassIndex, MeshTopology.Triangles, 3);
            cmd.SetRenderTarget(f.Color);
            WorldView.Size(cmd, f.Descriptor.width, f.Descriptor.height);
            cmd.DrawProcedural(Matrix4x4.identity, Material, OnPassIndex, MeshTopology.Triangles, 3);
            cmd.ReleaseTemporaryRT(MapId);
        }
    }
}
