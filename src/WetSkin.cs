using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace CanopyRain
{
    // One aircraft's wet skin: the parts that get wet (paint, not glass), how wet they are, and the aircraft seen from
    // above (glass included), by which the shader leaves dry what is under a wing or the canopy.
    internal sealed class WetSkin
    {
        internal struct Part { public Renderer Renderer; public int Layer; public int[] Submeshes; }

        internal readonly Transform Body;
        internal float Wet;
        internal readonly List<Part> Parts = new List<Part>();
        internal RenderTexture Top;
        internal Vector4 Lens;                // the picture's middle (body x, z), one over its width, 1 once it is there
        private const int Pixels = 512;
        private const float Every = 8f;       // gear and flaps move, parts are shot off
        private float looked = -100f;

        internal WetSkin(Transform body, float wet) { Body = body; Wet = wet; }

        internal bool Due(float now) => now - looked > Every;

        // seen: all of the aircraft that shows, which is what gives cover. indoors: the parts the game shows only from the
        // pilot's seat (the cockpit's furniture and linings). No rain gets at those, however close under the roof they are.
        internal void Look(List<Renderer> seen, HashSet<Renderer> indoors, Material material, float now)
        {
            looked = now;
            Parts.Clear();
            foreach (Renderer r in seen)
            {
                if (indoors.Contains(r)) continue;
                Material[] all = r.sharedMaterials;
                var paint = new List<int>();
                for (int s = 0; s < all.Length; s++) if (all[s] != null && all[s].renderQueue < 2900 && !IsGlass(all[s])) paint.Add(s);
                if (paint.Count > 0) Parts.Add(new Part { Renderer = r, Layer = r.gameObject.layer, Submeshes = paint.ToArray() });
            }
            if (!BodyRunoff.Views(Body, seen, out Matrix4x4 down, out _, out Matrix4x4 lens, out Vector2 middle, out float half)) { Lens = Vector4.zero; return; }
            if (Top == null) Top = new RenderTexture(Pixels, Pixels, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { name = "CanopyRain aircraft from above", hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            BodyRunoff.Paint(Top, Body, seen, material, down, lens);
            Lens = new Vector4(middle.x, middle.y, 0.5f / half, 1f);
        }

        private static bool IsGlass(Material m)
        {
            string shader = m.shader.name.ToLowerInvariant();
            return shader.Contains("glass") || shader.Contains("canopy");
        }

        internal void Release()
        {
            if (Top == null) return;
            Top.Release();
            Object.Destroy(Top);
            Top = null;
        }
    }

    // Draws the water on aircraft (shader pass 18) over their lit skin, before transparent effects. One for the world
    // camera and one for the cockpit's, which draws the pilot's own aircraft: each draws the parts its camera shows.
    internal sealed class WetSkinPass : GraphPass
    {
        internal Material Material;
        internal readonly List<WetSkin> Skins = new List<WetSkin>();
        internal float Strength, Rain;
        internal bool Any;
        private readonly bool cockpit;

        private static readonly int BodyId = Shader.PropertyToID("_RainBody");
        private static readonly int TopId = Shader.PropertyToID("_RainSkinTop");
        private static readonly int LensId = Shader.PropertyToID("_RainSkinLens");
        private static readonly int SkinId = Shader.PropertyToID("_RainSkin");
        private const int SkinPassIndex = 18;

        internal WetSkinPass(bool cockpit) : base(cockpit ? "Wet aircraft, cockpit" : "Wet aircraft", RenderPassEvent.BeforeRenderingTransparents + 2, readsDepthTexture: !cockpit) => this.cockpit = cockpit;

        protected override void Draw(CommandBuffer cmd, in Frame f)
        {
            if (Material == null || !Any) return;
            Camera cam = f.Camera;
            WorldView.Set(cmd, cam);
            if (!cockpit) { SkyLight.Measure(cmd, f, Material); SkyLight.Done(cmd); }
            WorldView.Size(cmd, f.Descriptor.width, f.Descriptor.height);
            WaterTables.SetSkin(cmd);
            cmd.SetRenderTarget(f.Color, f.Depth);
            cmd.SetViewProjectionMatrices(cam.worldToCameraMatrix, cam.projectionMatrix);
            int shows = cam.cullingMask;
            foreach (WetSkin skin in Skins)
            {
                if (skin.Body == null || skin.Top == null || skin.Wet <= 0.005f) continue;
                cmd.SetGlobalMatrix(BodyId, skin.Body.worldToLocalMatrix);
                cmd.SetGlobalTexture(TopId, skin.Top);
                cmd.SetGlobalVector(LensId, skin.Lens);
                cmd.SetGlobalVector(SkinId, new Vector4(skin.Wet, Strength, Rain, cockpit ? 0f : 1f));
                foreach (WetSkin.Part p in skin.Parts)
                {
                    Renderer r = p.Renderer;
                    if (r == null || !r.enabled || r.forceRenderingOff || !r.isVisible || (shows & (1 << p.Layer)) == 0) continue;
                    foreach (int s in p.Submeshes) cmd.DrawRenderer(r, Material, s, SkinPassIndex);
                }
            }
        }
    }
}
