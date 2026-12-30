using System;
using System.IO;
using System.IO.Compression;
using UnityEngine;

namespace CanopyRain
{
    // The rain shader, from the asset bundle embedded in this DLL.
    internal static class RainAssets
    {
        private const string Resource = "CanopyRain.canopyrain.bundle";
        private const string Marker = "_CanopyRainShader65";
        private static AssetBundle bundle;
        private static Stream stream;    // must outlive the bundle: LoadFromStream reads lazily
        private static Material material;
        private static bool attempted;

        internal static Material Material()
        {
            if (material != null || attempted) return material;
            attempted = true;
            try
            {
                stream = typeof(RainAssets).Assembly.GetManifestResourceStream(Resource);
                if (stream != null && stream.Length > 0) bundle = AssetBundle.LoadFromStream(stream);
                if (bundle == null) { Plugin.Log?.LogError("Rain shader bundle could not be loaded."); return null; }
                foreach (Shader shader in bundle.LoadAllAssets<Shader>())
                {
                    if (shader.name != "CanopyRain/Glass") continue;
                    if (!shader.isSupported) { Plugin.Log?.LogError("The rain shader is not supported on this graphics API."); return null; }
                    material = new Material(shader) { name = "CanopyRain", hideFlags = HideFlags.HideAndDontSave };
                    if (!material.HasProperty(Marker)) Plugin.Log?.LogWarning("The rain shader is from another version of this mod.");
                }
                if (material == null) Plugin.Log?.LogError("Rain shader missing from its bundle.");
            }
            catch (Exception e) { Plugin.Log?.LogError("Rain shader failed to load: " + e.Message); }
            return material;
        }

        private static Texture2D ice;
        private static readonly int IceId = Shader.PropertyToID("_RainIceTile");

        // The simulated ice (Reference/ice_sim.py), read in when the glass first ices up.
        internal static void Ice()
        {
            if (ice != null) return;
            ice = new Texture2D(1024, 1024, TextureFormat.RGBA32, true, true) { name = "CanopyRain ice", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, hideFlags = HideFlags.HideAndDontSave };
            try
            {
                using Stream s = typeof(RainAssets).Assembly.GetManifestResourceStream("CanopyRain.ice.bin");
                using GZipStream z = new GZipStream(s, CompressionMode.Decompress);
                using MemoryStream m = new MemoryStream(1024 * 1024 * 4);
                z.CopyTo(m);
                ice.SetPixelData(m.GetBuffer(), 0);
                ice.Apply(true, true);
            }
            catch (Exception e) { Plugin.Log?.LogError("The ice could not be read: " + e.Message); }
            Shader.SetGlobalTexture(IceId, ice);
        }

        internal static void Release()
        {
            if (ice != null) UnityEngine.Object.Destroy(ice);
            ice = null;
            if (material != null) UnityEngine.Object.Destroy(material);
            if (bundle != null) bundle.Unload(true);   // the next copy cannot load the same bundle while this one holds it
            stream?.Dispose();
            material = null; bundle = null; stream = null; attempted = false;
        }
    }
}
