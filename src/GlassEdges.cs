using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace CanopyRain
{
    // How far each part of the canopy's glass is from its edge, for the frost that grows in from the frame (FrostReach in the
    // shader). The glass is drawn into a map laid out round the canopy, its edges are found there, and the nearest one is
    // handed on from pixel to pixel. Drawn again only when the glass is another, or has moved on the aircraft (canopies open).
    internal sealed class GlassEdges
    {
        private const int Wide = 256, Long = 384;
        private const float Most = 2.2f;                        // how far round from straight up the map goes (radians)
        private const float Moved = 0.01f;                      // glass that moved less stays as it was drawn (m)
        private const float Sill = 0.4f;                        // the built-in canopy ends this far below its middle (m)
        private const int GlassPass = 24, EdgesPass = 25, FloodPass = 26, AwayPass = 27;
        private const int FirstStep = 64;

        private static readonly int EdgeId = Shader.PropertyToID("_FrostEdge");
        private static readonly int AtId = Shader.PropertyToID("_FrostAt");
        private static readonly int MapId = Shader.PropertyToID("_FrostMap");
        private static readonly int IntoId = Shader.PropertyToID("_FrostInto");
        private static readonly int CutId = Shader.PropertyToID("_FrostCut");
        private static readonly int SizeId = Shader.PropertyToID("_FrostSize");
        private static readonly int GlassId = Shader.PropertyToID("_FrostGlass");
        private static readonly int OutsideId = Shader.PropertyToID("_RainOutside");      // the same, for the glass itself
        private static readonly int FromId = Shader.PropertyToID("_FrostFrom");
        private static readonly int OneId = Shader.PropertyToID("_FrostOne");
        private static readonly int OtherId = Shader.PropertyToID("_FrostOther");

        private RenderTexture map;
        // Where each point of the glass lies (from Middle, aircraft space), for the snow that slides over it (SnowSlide).
        internal RenderTexture Glass { get; private set; }
        internal Vector4 Middle { get; private set; }          // as _FrostAt
        internal Vector4 Map { get; private set; }             // as _FrostMap
        private Transform drawnOn;
        private Mesh drawnDome;
        private readonly List<Renderer> drawn = new List<Renderer>(8);
        private readonly List<int[]> parts = new List<int[]>(8);
        private readonly List<Transform> movers = new List<Transform>(16);      // what the glass hangs on: its own place, and bones
        private readonly List<Matrix4x4> places = new List<Matrix4x4>(16);      // where those were on the aircraft
        internal int Drawn { get; private set; }                // how often it has been drawn, for the log

        // Records the drawing into cmd when it is needed. Leaves the render target changed. dome is in aircraft space.
        internal void Draw(CommandBuffer cmd, Material material, List<RainPass.Glass> panes, Mesh dome, Transform aircraft)
        {
            if (material == null || aircraft == null || material.passCount <= AwayPass) return;
            Matrix4x4 into = aircraft.worldToLocalMatrix;
            if (map != null && map.IsCreated() && Same(panes, dome, aircraft) && Still(into)) { Send(cmd); return; }
            Keep(panes, dome, aircraft, into);
            if (!Measure(panes, dome, into, out Bounds b)) { cmd.SetGlobalVector(MapId, Vector4.zero); return; }

            if (map == null)
                map = new RenderTexture(Wide, Long, 0, RenderTextureFormat.RHalf, RenderTextureReadWrite.Linear)
                { name = "CanopyRain glass edges", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, useMipMap = false, hideFlags = HideFlags.HideAndDontSave };
            if (!map.IsCreated()) map.Create();
            // In full floats: the snow needs the glass's slopes, and halves come in steps of a millimetre or two out there.
            if (Glass == null)
                Glass = new RenderTexture(Wide, Long, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear)
                { name = "CanopyRain glass", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, useMipMap = false, hideFlags = HideFlags.HideAndDontSave };
            if (!Glass.IsCreated()) Glass.Create();

            // The line the glass is unrolled from: along its middle, low down in it, as far from the ends as from the sides.
            float round = Mathf.Clamp((b.extents.x + b.size.y) * 0.5f, 0.3f, 2f), half = Mathf.Max(b.extents.z - round, 0f);
            Vector3 middle = new Vector3(b.center.x, b.min.y + b.size.y * 0.25f, b.center.z);
            Middle = new Vector4(middle.x, middle.y, middle.z, half);
            Map = new Vector4(0.5f / (Most * round), 0.5f / (Most * round + half), round, 1f);
            cmd.SetGlobalVector(AtId, Middle);
            cmd.SetGlobalVector(MapId, Map);
            cmd.SetGlobalMatrix(IntoId, into);
            cmd.SetGlobalVector(CutId, new Vector4(-1e6f, Wide, Long, 0f));

            var full = new RenderTextureDescriptor(Wide, Long, RenderTextureFormat.ARGBHalf, 0) { sRGB = false, msaaSamples = 1 };
            cmd.GetTemporaryRT(OneId, full, FilterMode.Point);
            cmd.GetTemporaryRT(OtherId, full, FilterMode.Point);

            cmd.SetRenderTarget(Glass);
            cmd.ClearRenderTarget(true, true, Color.clear);
            foreach (RainPass.Glass g in panes)
            {
                if (g.Renderer == null) continue;
                foreach (int s in g.Submeshes) cmd.DrawRenderer(g.Renderer, material, s, GlassPass);
            }
            if (dome != null)
            {
                // Closed all round, so it has no edge of its own: it gets one where a canopy's sill would be.
                cmd.SetGlobalVector(CutId, new Vector4(dome.bounds.center.y - Sill, Wide, Long, 0f));
                cmd.DrawMesh(dome, aircraft.localToWorldMatrix, material, 0, GlassPass);
            }

            cmd.SetGlobalTexture(GlassId, Glass);
            cmd.SetGlobalVector(SizeId, new Vector4(Wide, Long, 0f, Mathf.Max(0.06f, 8f * Most * round / Wide)));      // four pixels: more on a wide cockpit
            Whole(cmd, material, OneId, EdgesPass);
            int from = OneId, to = OtherId;
            for (int step = FirstStep; step >= 1; step /= 2)
            {
                cmd.SetGlobalVector(SizeId, new Vector4(Wide, Long, step, 0f));
                cmd.SetGlobalTexture(FromId, from);
                Whole(cmd, material, to, FloodPass);
                int t = from; from = to; to = t;
            }
            cmd.SetGlobalTexture(FromId, from);
            Whole(cmd, material, map, AwayPass);

            cmd.ReleaseTemporaryRT(OneId);
            cmd.ReleaseTemporaryRT(OtherId);
            cmd.SetGlobalTexture(EdgeId, map);
            cmd.SetGlobalTexture(OutsideId, Glass);
            Drawn++;
        }

        // There can be two of these, for the glass seen from inside and from outside: each sends its own before its glass is drawn.
        private void Send(CommandBuffer cmd)
        {
            cmd.SetGlobalVector(AtId, Middle);
            cmd.SetGlobalVector(MapId, Map);
            cmd.SetGlobalTexture(EdgeId, map);
            cmd.SetGlobalTexture(OutsideId, Glass);
        }

        private static void Whole(CommandBuffer cmd, Material material, RenderTargetIdentifier to, int pass)
        {
            cmd.SetRenderTarget(to);
            cmd.DrawProcedural(Matrix4x4.identity, material, pass, MeshTopology.Triangles, 3);
        }

        private bool Same(List<RainPass.Glass> panes, Mesh dome, Transform aircraft)
        {
            if (aircraft != drawnOn || dome != drawnDome || panes.Count != drawn.Count) return false;
            for (int i = 0; i < drawn.Count; i++) if (panes[i].Renderer != drawn[i] || panes[i].Submeshes != parts[i]) return false;
            return true;
        }

        private bool Still(Matrix4x4 into)
        {
            for (int i = 0; i < movers.Count; i++)
            {
                if (movers[i] == null) continue;
                Matrix4x4 now = into * movers[i].localToWorldMatrix, was = places[i];
                for (int c = 0; c < 4; c++)
                    if (((Vector3)(now.GetColumn(c) - was.GetColumn(c))).sqrMagnitude > Moved * Moved) return false;
            }
            return true;
        }

        private void Keep(List<RainPass.Glass> panes, Mesh dome, Transform aircraft, Matrix4x4 into)
        {
            if (!Same(panes, dome, aircraft))
            {
                drawnOn = aircraft;
                drawnDome = dome;
                drawn.Clear();
                parts.Clear();
                movers.Clear();
                foreach (RainPass.Glass g in panes)
                {
                    drawn.Add(g.Renderer);
                    parts.Add(g.Submeshes);
                    if (g.Renderer == null) continue;
                    movers.Add(g.Renderer.transform);
                    if (g.Renderer is SkinnedMeshRenderer skinned) foreach (Transform bone in skinned.bones) if (bone != null && movers.Count < 64) movers.Add(bone);
                }
            }
            places.Clear();
            foreach (Transform t in movers) places.Add(t != null ? into * t.localToWorldMatrix : Matrix4x4.identity);
        }

        // The box round the glass, in aircraft space: its own parts only, as a mesh can hold a whole cockpit besides.
        private static bool Measure(List<RainPass.Glass> panes, Mesh dome, Matrix4x4 into, out Bounds all)
        {
            all = default;
            bool any = false;
            foreach (RainPass.Glass g in panes)
            {
                if (g.Renderer == null) continue;
                Mesh mesh = null;
                if (g.Renderer is MeshRenderer && g.Renderer.TryGetComponent(out MeshFilter filter)) mesh = filter.sharedMesh;
                Matrix4x4 to = into * g.Renderer.localToWorldMatrix;
                if (mesh == null) { Around(g.Renderer.localBounds, to, ref all, ref any); continue; }
                foreach (int s in g.Submeshes) if (s < mesh.subMeshCount) Around(mesh.GetSubMesh(s).bounds, to, ref all, ref any);
            }
            if (dome != null) Around(dome.bounds, Matrix4x4.identity, ref all, ref any);
            return any;
        }

        private static void Around(Bounds b, Matrix4x4 to, ref Bounds all, ref bool any)
        {
            for (int i = 0; i < 8; i++)
            {
                Vector3 p = to.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
                if (!any) { all = new Bounds(p, Vector3.zero); any = true; }
                else all.Encapsulate(p);
            }
        }

        internal void Dispose()
        {
            Shader.SetGlobalVector(MapId, Vector4.zero);
            if (map != null) { map.Release(); Object.DestroyImmediate(map); }
            map = null;
            if (Glass != null) { Glass.Release(); Object.DestroyImmediate(Glass); }
            Glass = null;
            drawnOn = null;
            drawnDome = null;
            drawn.Clear(); parts.Clear(); movers.Clear(); places.Clear();
        }
    }
}
