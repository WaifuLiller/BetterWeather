using System;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace CanopyRain
{
    // The channels grown by Reference/lightning.py, and how they are drawn (shader passes 19 and 20). Knows nothing of the
    // game, so that it can be tried outside it.
    internal sealed class Bolts : IDisposable
    {
        internal struct Shape { internal int First, Count; internal bool Crawls; internal Vector3[] Trunk; }     // x and y across, z up

        internal readonly Shape[] Shapes;
        private readonly Vector4[] points;
        private ComputeBuffer buffer;
        private readonly Vector4[] nodes = new Vector4[12];

        private static readonly int BufId = Shader.PropertyToID("_BoltBuf"), AtId = Shader.PropertyToID("_BoltAt"), TurnId = Shader.PropertyToID("_BoltTurn"),
            NowId = Shader.PropertyToID("_BoltNow"), KindId = Shader.PropertyToID("_BoltKind"), TintId = Shader.PropertyToID("_BoltTint"), AirId = Shader.PropertyToID("_BoltAir"),
            NodesId = Shader.PropertyToID("_BoltNodes"), FarId = Shader.PropertyToID("_BoltFar"), MapId = Shader.PropertyToID("_BoltMap");
        private const int BoltPass = 19, OnPass = 20;

        internal Bolts(byte[] data)
        {
            using var r = new BinaryReader(new MemoryStream(data));
            Shapes = new Shape[r.ReadInt32()];
            int all = (data.Length - 4 - 8 * Shapes.Length) / 14, at = 0;
            points = new Vector4[all * 2];
            for (int i = 0; i < Shapes.Length; i++)
            {
                Shape s = default;
                s.Crawls = r.ReadInt32() == 1;
                s.Count = r.ReadInt32();
                s.First = at;
                var trunk = new System.Collections.Generic.List<Vector3>();
                for (int k = 0; k < s.Count; k++, at++)
                {
                    float x = Half(r), y = Half(r), z = Half(r), when = Half(r), load = Half(r), depth = Half(r), start = Half(r);
                    points[at * 2] = new Vector4(x, y, z, when);
                    points[at * 2 + 1] = new Vector4(load, depth, start, 0f);
                    if (depth < 0.5f) trunk.Add(new Vector3(x, y, z));
                }
                s.Trunk = trunk.ToArray();
                Shapes[i] = s;
            }
        }

        private static float Half(BinaryReader r) => Mathf.HalfToFloat(r.ReadUInt16());

        // One flash: which channel and where, and how it runs (seconds from its start).
        internal sealed class Flash
        {
            internal Shape Shape;
            internal bool Channel;                    // false: only a glow in the cloud
            internal Vector3 Top;                     // where from; the caller's own space
            internal float Height, Turn, Mirror = 1f, Grows = 0.045f, Power = 1f;
            internal float[] Strokes, Strong;         // when each stroke comes and how strong it is
            internal float Lasting;                   // a faint current that keeps on for this long after the last
            internal float Age;

            internal float Ends => Strokes[Strokes.Length - 1] + Mathf.Max(Lasting, 0f) + 0.35f;

            // The light of the channel, averaged over the picture's own time, so that no stroke falls between two pictures.
            internal float Light(float from, float to, bool branches)
            {
                const float Fades = 0.04f;
                to = Mathf.Max(to, from + 1e-4f);
                float sum = 0f;
                for (int i = 0; i < Strokes.Length; i++)
                {
                    if (branches && i > 0) break;                // later strokes go down the trunk alone
                    float a = Mathf.Max(from - Strokes[i], 0f), b = to - Strokes[i];
                    if (b <= 0f) continue;
                    sum += Strong[i] * Fades * (Mathf.Exp(-a / Fades) - Mathf.Exp(-b / Fades)) / (to - from);
                }
                float last = Strokes[Strokes.Length - 1];
                if (!branches && Lasting > 0f && to > last) sum += 0.12f * Mathf.Clamp01(1f - (to - last) / Lasting);
                return sum * Power;
            }

            internal float Grown => Mathf.Clamp01(Age / Mathf.Max(Grows, 1e-3f));

            internal Vector3 At(Vector3 p)
            {
                p.x *= Mirror;
                float c = Mathf.Cos(Turn), s = Mathf.Sin(Turn);
                return Top + new Vector3(p.x * c - p.y * s, p.z, p.x * s + p.y * c) * Height;
            }

            // The strokes of a flash to the ground: one to five, some hundredths of a second apart, the first the strongest.
            internal static void ToGround(Flash f, System.Random r)
            {
                int n = 1 + (r.NextDouble() < 0.8 ? r.Next(1, 5) : 0);
                f.Strokes = new float[n];
                f.Strong = new float[n];
                float t = f.Grows;
                for (int i = 0; i < n; i++)
                {
                    f.Strokes[i] = t;
                    f.Strong[i] = i == 0 ? 1f : 0.3f + 0.5f * (float)r.NextDouble();
                    t += 0.045f + 0.07f * (float)r.NextDouble();
                }
                f.Lasting = r.NextDouble() < 0.4 ? 0.1f + 0.25f * (float)r.NextDouble() : 0f;
            }

            // Inside the cloud: a dozen or so weaker bursts over half a second or more.
            internal static void InCloud(Flash f, System.Random r, float over, bool crawls)
            {
                int n = 4 + r.Next(6);
                f.Strokes = new float[n];
                f.Strong = new float[n];
                for (int i = 0; i < n; i++) { f.Strokes[i] = over * (float)(i == 0 ? 0.02 : r.NextDouble()); f.Strong[i] = 0.25f + 0.75f * (float)r.NextDouble(); }
                Array.Sort(f.Strokes);
                if (crawls) { f.Strokes[n - 1] = over; f.Strong[n - 1] = 1f; }        // all of it lights up once more when it is done
                f.Lasting = 0.15f;
            }
        }

        // shift: from the flash's space to the picture's. sizes, views and the depth buffer are set by the caller.
        internal void Draw(CommandBuffer cmd, Material material, Flash f, Vector3 shift, Vector3 eye, float dt, RenderTargetIdentifier color, int w, int h, in Air air)
        {
            if (!f.Channel) return;
            if (buffer == null) { buffer = new ComputeBuffer(points.Length, 16); buffer.SetData(points); }
            float trunk = f.Light(f.Age - dt, f.Age, false), twigs = f.Shape.Crawls ? trunk : f.Light(f.Age - dt, f.Age, true), grown = f.Grown;
            float tips = grown < 1f ? 0.12f * f.Power : 0f;
            float along = 1f;
            if (f.Shape.Crawls)
            {
                // Its light runs with the front; behind it each stretch glows on a while.
                trunk = Mathf.Max(trunk, grown < 1f ? 0.45f * f.Power : 0f);
                twigs = trunk * 0.7f;
                grown = Mathf.Clamp(f.Age / f.Grows, 0f, 1.6f);
                along = grown < 1f ? 0.22f : 1.5f;
            }
            if (trunk + twigs + tips < 1e-3f) return;
            Vector3 top = f.Top + shift;
            float near = float.MaxValue;
            int step = Mathf.Max(1, f.Shape.Trunk.Length / nodes.Length);
            for (int i = 0; i < nodes.Length; i++)
            {
                int k = Mathf.Min(i * step + step / 2, f.Shape.Trunk.Length - 1);
                Vector3 p = f.At(f.Shape.Trunk[k]) + shift;
                near = Mathf.Min(near, (p - eye).magnitude);
                float share = trunk;
                if (f.Shape.Crawls) { float s = grown - (float)k / f.Shape.Trunk.Length; share = s < 0f ? 0f : trunk * Mathf.Exp(-s / along); }
                nodes[i] = new Vector4(p.x, p.y, p.z, share / nodes.Length);
            }
            cmd.SetGlobalBuffer(BufId, buffer);
            cmd.SetGlobalVector(AtId, new Vector4(top.x, top.y, top.z, f.Height));
            cmd.SetGlobalVector(TurnId, new Vector4(Mathf.Cos(f.Turn), Mathf.Sin(f.Turn), f.Mirror, f.Shape.First));
            cmd.SetGlobalVector(NowId, new Vector4(trunk * air.Bright, twigs * air.Bright * 0.35f, grown, tips * air.Bright));
            cmd.SetGlobalVector(KindId, new Vector4(f.Shape.Crawls ? 1f : 0f, along, 0f, 0f));
            cmd.SetGlobalVector(TintId, air.Tint);
            cmd.SetGlobalVector(AirId, new Vector4(air.Scatter * air.Light, air.Lost, air.CloudBase, 0f));
            cmd.SetGlobalVectorArray(NodesId, nodes);
            cmd.SetGlobalVector(FarId, new Vector4(near, air.Clouds ? 1f : 0f, air.Shows, 0f));
            cmd.GetTemporaryRT(MapId, w, h, 0, FilterMode.Bilinear, RenderTextureFormat.RHalf, RenderTextureReadWrite.Linear);
            cmd.SetRenderTarget(MapId);
            cmd.ClearRenderTarget(false, true, Color.clear);
            cmd.DrawProcedural(Matrix4x4.identity, material, BoltPass, MeshTopology.Triangles, (f.Shape.Count - 1) * 6);
            cmd.SetRenderTarget(color);
            cmd.DrawProcedural(Matrix4x4.identity, material, OnPass, MeshTopology.Triangles, 3);
            cmd.ReleaseTemporaryRT(MapId);
        }

        internal struct Air
        {
            internal float Bright, Light, Scatter, Lost, CloudBase, Shows;      // Light: as the light it throws (at 1 m)
            internal bool Clouds;
            internal Color Tint;
        }

        public void Dispose() { buffer?.Release(); buffer = null; }
    }
}
