using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace CanopyRain
{
    // Tells the glass over a cockpit's screens from its windows, for cockpits (of mods, mostly) whose screens have covers of the same
    // glass: a window has the outside behind it, a cover something solid a finger's breadth away. Each pane is looked at once from the
    // pilot's seat to see which way it faces, then squarely through it: how far behind it the next thing is, over a small picture of it.
    // Who builds a cockpit can also say so by an object's name: NoRain (it, and all below it) or RainGlass.
    internal static class ScreenGlass
    {
        private const int Size = 96;
        private const float Behind = 0.08f;         // solid as near behind as that is a screen (m)
        private const float Share = 0.75f;          // over so much of the pane
        private const int AwayPass = 35, BehindPass = 36;

        private static readonly int EyeId = Shader.PropertyToID("_RainSeat"), WayId = Shader.PropertyToID("_RainSeatWay"), GlassId = Shader.PropertyToID("_RainPaneAway");
        private static readonly Dictionary<(Renderer, int), float> judged = new Dictionary<(Renderer, int), float>();      // how much of it has something behind it
        private static readonly List<(Renderer, int)> solid = new List<(Renderer, int)>();

        internal static void Clear() => judged.Clear();

        internal static bool Is(Renderer r, int part) => judged.TryGetValue((r, part), out float share) && share >= Share;

        internal static bool Named(Renderer r) => r.name.IndexOf("RainGlass", System.StringComparison.OrdinalIgnoreCase) >= 0;

        internal static bool Barred(Renderer r)
        {
            for (Transform t = r.transform; t != null; t = t.parent) if (t.name.IndexOf("NoRain", System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // Looks at the parts of a pane not looked at yet. all: what there is in the scene. Returns whether any of it is a window.
        internal static bool Look(Renderer r, Mesh mesh, List<int> parts, Vector3 eye, Renderer[] all, Material material)
        {
            bool window = false;
            foreach (int s in parts)
            {
                if (!judged.TryGetValue((r, s), out float share)) judged[(r, s)] = share = Named(r) ? 0f : Measure(r, mesh, s, eye, all, material);
                window |= share < Share;
            }
            return window || parts.Count == 0;
        }

        private static float Measure(Renderer r, Mesh mesh, int part, Vector3 eye, Renderer[] all, Material material)
        {
            if (material == null || material.passCount <= BehindPass) return 0f;
            Bounds b = r.bounds;
            if (r is MeshRenderer && !r.isPartOfStaticBatch)
            {
                Bounds own = mesh.GetSubMesh(part).bounds;
                Matrix4x4 m = r.transform.localToWorldMatrix;
                b = new Bounds(m.MultiplyPoint3x4(own.center), Vector3.zero);
                for (int i = 0; i < 8; i++) b.Encapsulate(m.MultiplyPoint3x4(own.center + Vector3.Scale(own.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1))));
            }
            // Glass that goes round the pilot is a canopy.
            Vector3 to = b.center - eye;
            float away = to.magnitude, wide = b.extents.magnitude;
            if (away < 0.05f || b.Contains(eye) || wide > away * 2f) return 0f;

            solid.Clear();
            Bounds near = b;
            near.Expand(2f * Behind);
            foreach (Renderer o in all)
            {
                if (o == null || !(o is MeshRenderer || o is SkinnedMeshRenderer) || !o.enabled || o.forceRenderingOff || !o.gameObject.activeInHierarchy || !o.bounds.Intersects(near) || Far(o)) continue;
                Material[] made = o.sharedMaterials;
                for (int s = 0; s < made.Length; s++) if (made[s] != null && !(o == r && s == part) && !RainController.GlassShader(made[s])) solid.Add((o, s));
            }
            if (solid.Count == 0) return 0f;

            var kind = new RenderTextureDescriptor(Size, Size, RenderTextureFormat.RFloat, 24) { sRGB = false, msaaSamples = 1 };
            RenderTexture glass = RenderTexture.GetTemporary(kind), next = RenderTexture.GetTemporary(kind), was = RenderTexture.active;
            var read = new Texture2D(Size, Size, TextureFormat.RFloat, false, true);
            var cmd = new CommandBuffer { name = "CanopyRain screens" };
            try
            {
                Vector3 up = Mathf.Abs(to.y) > away * 0.95f ? Vector3.forward : Vector3.up;
                Matrix4x4 view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * Matrix4x4.TRS(eye, Quaternion.LookRotation(to, up), Vector3.one).inverse;
                float angle = 2f * Mathf.Atan(wide / away) * Mathf.Rad2Deg;
                Matrix4x4 lens = Matrix4x4.Perspective(Mathf.Clamp(angle, 2f, 120f), 1f, 0.02f, away + wide + 1f);
                cmd.SetViewProjectionMatrices(view, lens);
                cmd.SetGlobalVector(EyeId, eye);
                cmd.SetGlobalVector(WayId, to / away);
                cmd.SetRenderTarget(glass);
                cmd.ClearRenderTarget(true, true, Color.clear);
                cmd.DrawRenderer(r, material, part, AwayPass);
                Graphics.ExecuteCommandBuffer(cmd);
                Vector3 faces = Faces(Read(glass, read), Mathf.Tan(Mathf.Clamp(angle, 2f, 120f) * 0.5f * Mathf.Deg2Rad), Quaternion.LookRotation(to, up), out bool found);
                if (!found) return 0f;

                // From a metre before it, squarely through it.
                Vector3 from = b.center - faces * (wide + 0.1f);
                up = Mathf.Abs(faces.y) > 0.95f ? Vector3.forward : Vector3.up;
                view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * Matrix4x4.TRS(from, Quaternion.LookRotation(faces, up), Vector3.one).inverse;
                cmd.Clear();
                cmd.SetViewProjectionMatrices(view, Matrix4x4.Ortho(-wide, wide, -wide, wide, 0f, 2f * wide + 1f));
                cmd.SetGlobalVector(EyeId, from);
                cmd.SetGlobalVector(WayId, faces);
                cmd.SetRenderTarget(glass);
                cmd.ClearRenderTarget(true, true, Color.clear);
                cmd.DrawRenderer(r, material, part, AwayPass);
                cmd.SetGlobalTexture(GlassId, glass);
                cmd.SetRenderTarget(next);
                cmd.ClearRenderTarget(true, true, Color.clear);
                foreach ((Renderer o, int s) in solid) cmd.DrawRenderer(o, material, s, BehindPass);
                Graphics.ExecuteCommandBuffer(cmd);

                float[] here = Read(glass, read), then = Read(next, read);
                int all_ = 0, close = 0;
                for (int i = 0; i < here.Length; i++)
                {
                    if (here[i] <= 0f) continue;
                    all_++;
                    if (then[i] > 0f && then[i] - here[i] < Behind) close++;
                }
                return all_ < 20 ? 0f : (float)close / all_;
            }
            finally
            {
                RenderTexture.active = was;
                RenderTexture.ReleaseTemporary(glass);
                RenderTexture.ReleaseTemporary(next);
                Object.DestroyImmediate(read);
                cmd.Release();
            }
        }

        // A stand-in for the aircraft from far away: painted over where its windows are, and in the scene from close by too, only not drawn.
        private static bool Far(Renderer r)
        {
            Material m = r.sharedMaterial;
            if (m != null && m.shader != null && m.shader.name.EndsWith("/LOD")) return true;
            int at = r.name.IndexOf("lod", System.StringComparison.OrdinalIgnoreCase);
            if (at >= 0 && at + 3 < r.name.Length && r.name[at + 3] >= '1' && r.name[at + 3] <= '9') return true;
            LODGroup group = r.GetComponentInParent<LODGroup>(true);
            if (group == null) return false;
            LOD[] steps = group.GetLODs();
            bool later = false;
            for (int i = 0; i < steps.Length; i++)
                if (steps[i].renderers != null && System.Array.IndexOf(steps[i].renderers, r) >= 0) { if (i == 0) return false; later = true; }
            return later;
        }

        // Which way a pane faces, away from the eye, from how far off each point of it is along the look.
        private static Vector3 Faces(float[] deep, float half, Quaternion look, out bool found)
        {
            Vector3 sum = Vector3.zero;
            Vector3 At(int x, int y)
            {
                float d = deep[y * Size + x];
                return new Vector3(((x + 0.5f) / Size * 2f - 1f) * half * d, ((y + 0.5f) / Size * 2f - 1f) * half * d, d);
            }
            const int Step = 3;
            for (int y = 0; y + Step < Size; y++)
                for (int x = 0; x + Step < Size; x++)
                {
                    if (deep[y * Size + x] <= 0f || deep[y * Size + x + Step] <= 0f || deep[(y + Step) * Size + x] <= 0f) continue;
                    Vector3 a = At(x, y), n = Vector3.Cross(At(x + Step, y) - a, At(x, y + Step) - a);      // as long as that bit of it is large
                    sum += n.z < 0f ? -n : n;
                }
            found = sum.sqrMagnitude > 1e-12f;
            return look * sum.normalized;
        }

        private static float[] Read(RenderTexture from, Texture2D into)
        {
            RenderTexture.active = from;
            into.ReadPixels(new Rect(0, 0, Size, Size), 0, 0, false);
            return into.GetRawTextureData<float>().ToArray();
        }

        // For the log: which panes were taken for screens.
        internal static string Told()
        {
            string s = "";
            foreach (KeyValuePair<(Renderer, int), float> j in judged) if (j.Value >= 0.2f && j.Key.Item1 != null) s += (s.Length > 0 ? ", " : "") + $"{j.Key.Item1.name} part {j.Key.Item2}: {j.Value * 100f:0} %{(j.Value >= Share ? " (screen, stays dry)" : "")}";
            return s;
        }
    }
}
