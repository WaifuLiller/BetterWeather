using System.Reflection;
using HarmonyLib;
using NuclearOption.Effects.VolumetricClouds;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace CanopyRain
{
    // What the full-screen world passes share: where each pixel is in the world.
    internal static class WorldView
    {
        private static readonly int InvId = Shader.PropertyToID("_RainViewInv");
        private static readonly int ViewId = Shader.PropertyToID("_RainView");
        private static readonly int EyeId = Shader.PropertyToID("_RainViewEye");
        private static readonly int SizeId = Shader.PropertyToID("_RainViewSize");
        private static readonly int HomeId = Shader.PropertyToID("_RainViewHome");

        internal static void Set(CommandBuffer cmd, Camera cam)
        {
            Matrix4x4 vp = GL.GetGPUProjectionMatrix(cam.projectionMatrix, true) * cam.worldToCameraMatrix;
            Vector3 eye = cam.transform.position, home = -Datum.originPosition;
            cmd.SetGlobalMatrix(ViewId, vp);
            cmd.SetGlobalMatrix(InvId, vp.inverse);
            cmd.SetGlobalVector(EyeId, new Vector4(eye.x, eye.y, eye.z, eye.y + home.y));
            cmd.SetGlobalVector(HomeId, new Vector4(home.x, home.y, home.z, Mathf.Repeat(Time.time, 1000f)));
        }

        internal static void Size(CommandBuffer cmd, int w, int h) => cmd.SetGlobalVector(SizeId, new Vector4(w, h, 1f / w, 1f / h));

        internal static RenderTextureDescriptor Half(RenderTextureDescriptor d, bool levels)
        {
            d.width = Mathf.Max(d.width / 2, 1);
            d.height = Mathf.Max(d.height / 2, 1);
            d.depthBufferBits = 0;
            d.msaaSamples = 1;
            d.useMipMap = levels;
            d.autoGenerateMips = false;
            d.colorFormat = RenderTextureFormat.ARGBHalf;
            return d;
        }
    }

    // The sky's light near the horizon, measured from the picture: the game's fog and ambient colours are not what the
    // sky ends up as. Also the copy of the picture and of its sky
    // alone that it is measured from; the caller lets go of them with Done.
    internal static class SkyLight
    {
        internal static Color Guess;      // until the picture has shown some sky
        internal static readonly int SceneId = Shader.PropertyToID("_RainGroundScene");
        private static readonly int LightId = Shader.PropertyToID("_RainSkyLight");
        private static readonly int RateId = Shader.PropertyToID("_RainSkyRate");
        private static readonly int AloneId = Shader.PropertyToID("_RainSkyScene");
        private const int CopyPassIndex = 1, SkyPassIndex = 14, AlonePassIndex = 15;
        private static RenderTexture light;

        internal static void Measure(CommandBuffer cmd, in Frame f, Material material)
        {
            cmd.GetTemporaryRT(SceneId, WorldView.Half(f.Descriptor, true), FilterMode.Trilinear);
            cmd.Blit(f.Color, SceneId, material, CopyPassIndex);
            cmd.GenerateMips(SceneId);
            RenderTextureDescriptor quarter = WorldView.Half(WorldView.Half(f.Descriptor, true), true);
            cmd.GetTemporaryRT(AloneId, quarter, FilterMode.Trilinear);
            cmd.SetRenderTarget(AloneId);
            WorldView.Size(cmd, quarter.width, quarter.height);
            cmd.DrawProcedural(Matrix4x4.identity, material, AlonePassIndex, MeshTopology.Triangles, 3);
            cmd.GenerateMips(AloneId);
            bool fresh = light == null || !light.IsCreated();
            if (light == null) light = new RenderTexture(1, 1, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) { name = "CanopyRain sky light", hideFlags = HideFlags.HideAndDontSave };
            if (fresh) light.Create();
            cmd.SetRenderTarget(light);
            if (fresh) cmd.ClearRenderTarget(false, true, Guess);
            cmd.SetGlobalFloat(RateId, 1f - Mathf.Exp(-Time.deltaTime * 2f));
            cmd.DrawProcedural(Matrix4x4.identity, material, SkyPassIndex, MeshTopology.Triangles, 3);
            cmd.SetGlobalTexture(LightId, light);
        }

        internal static void Done(CommandBuffer cmd)
        {
            cmd.ReleaseTemporaryRT(SceneId);
            cmd.ReleaseTemporaryRT(AloneId);
        }

        internal static void Release()
        {
            if (light == null) return;
            light.Release();
            Object.Destroy(light);
            light = null;
        }
    }

    // The water on aircraft, as simulated.
    internal static class WaterTables
    {
        private static readonly int SkinId = Shader.PropertyToID("_RainSkinMap");
        private static Texture2DArray skin;

        // Reference/wet_skin.py: water on nearly flat, 35 degree and upright paint.
        internal static void SetSkin(CommandBuffer cmd)
        {
            if (skin == null)
            {
                const int Size = 512, Kinds = 3;
                byte[] all = Bytes("skin");
                skin = new Texture2DArray(Size, Size, Kinds, TextureFormat.RGBA32, true, true)
                {
                    name = "CanopyRain skin", hideFlags = HideFlags.HideAndDontSave, anisoLevel = 8, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear
                };
                for (int k = 0; k < Kinds; k++) skin.SetPixelData(all, 0, k, k * Size * Size * 4);
                skin.Apply(true, true);
            }
            cmd.SetGlobalTexture(SkinId, skin);
        }

        private static byte[] Bytes(string name)
        {
            using System.IO.Stream s = typeof(WaterTables).Assembly.GetManifestResourceStream("CanopyRain." + name + ".bin");
            using var all = new System.IO.MemoryStream();
            s.CopyTo(all);
            return all.ToArray();
        }

        internal static void Release()
        {
            if (skin != null) Object.Destroy(skin);
            skin = null;
        }
    }

    // Shafts of rain under the game's storm clouds (shader passes 12 and 13), after the sea.
    internal sealed class ShaftPass : GraphPass
    {
        internal Material Material;
        internal Vector4 Shaft, Drift;
        internal Vector4 Light;           // as a share of the sky's
        internal float Base;              // the cloud base above the sea (m)
        internal bool Any;

        private static readonly int MapId = Shader.PropertyToID("_RainShaftMap");
        private static readonly int CloudMapId = Shader.PropertyToID("_RainCloudMap");
        private static readonly int CloudAtId = Shader.PropertyToID("_RainCloudAt");
        private static readonly int ShaftId = Shader.PropertyToID("_RainShaft");
        private static readonly int DriftId = Shader.PropertyToID("_RainShaftDrift");
        private static readonly int ColorId = Shader.PropertyToID("_RainShaftColor");
        private const int ShaftPassIndex = 12, OnPassIndex = 13;

        internal ShaftPass() : base("Rain shafts", RenderPassEvent.AfterRenderingTransparents, readsDepthTexture: true) { }

        protected override void Draw(CommandBuffer cmd, in Frame f)
        {
            if (Material == null || !Any || !CloudMap.Find(out Texture map, out Vector4 at)) return;
            at.w = Base;
            RenderTextureDescriptor half = WorldView.Half(f.Descriptor, false);
            WorldView.Set(cmd, f.Camera);
            SkyLight.Measure(cmd, f, Material);       // and the picture: each shaft takes its tone from the sky above it
            cmd.SetGlobalTexture(CloudMapId, map);
            cmd.SetGlobalVector(CloudAtId, at);
            cmd.SetGlobalVector(ShaftId, Shaft);
            cmd.SetGlobalVector(DriftId, Drift);
            // It fades into the distance as fast as everything else does.
            Vector4 light = Light;
            if (RenderSettings.fog && RenderSettings.fogMode == FogMode.Exponential) light.w = Mathf.Clamp(1f / Mathf.Max(RenderSettings.fogDensity, 1e-6f), 3000f, 60000f);
            cmd.SetGlobalVector(ColorId, light);
            cmd.GetTemporaryRT(MapId, half, FilterMode.Bilinear);
            cmd.SetRenderTarget(MapId);
            WorldView.Size(cmd, half.width, half.height);
            cmd.DrawProcedural(Matrix4x4.identity, Material, ShaftPassIndex, MeshTopology.Triangles, 3);
            SkyLight.Done(cmd);
            cmd.SetRenderTarget(f.Color);
            WorldView.Size(cmd, f.Descriptor.width, f.Descriptor.height);
            cmd.DrawProcedural(Matrix4x4.identity, Material, OnPassIndex, MeshTopology.Triangles, 3);
            cmd.ReleaseTemporaryRT(MapId);
        }
    }

    // The game's own map of where cloud hangs overhead (its "haze mask": 64 x 64 over twice its render distance, made
    // afresh for each picture). CloudHaze notes the cloud pass it belongs to.
    internal static class CloudMap
    {
        internal static object Pass;

        private static readonly System.Type PassType = AccessTools.Inner(typeof(VolumetricCloudFeature), "CloudPass");
        private static readonly FieldInfo Owner = AccessTools.Field(PassType, "owner");
        private static readonly FieldInfo Middle = AccessTools.Field(PassType, "hazeMaskCenter");
        private static readonly FieldInfo Origin = AccessTools.Field(PassType, "cloudOrigin");
        private static readonly FieldInfo Handle = AccessTools.Field(typeof(VolumetricCloudFeature), "hazeMaskHandle");
        private static readonly MethodInfo Reach = AccessTools.PropertyGetter(typeof(VolumetricCloudFeature), "RenderDistance");

        // at: xy the map's middle (local), z one over its size.
        internal static bool Find(out Texture map, out Vector4 at)
        {
            map = null;
            at = default;
            if (Pass == null || Owner == null || Middle == null || Origin == null || Handle == null || Reach == null) return false;
            object feature = Owner.GetValue(Pass);
            if (feature == null || !(Handle.GetValue(feature) is RTHandle h) || h.rt == null) return false;
            Vector2 middle = (Vector2)Middle.GetValue(Pass);
            Vector3 origin = (Vector3)Origin.GetValue(Pass);
            float size = (float)Reach.Invoke(feature, null) * 2f;
            if (size <= 0f) return false;
            map = h.rt;
            at = new Vector4(origin.x + middle.x, origin.z + middle.y, 1f / size, 0f);
            return true;
        }
    }
}
