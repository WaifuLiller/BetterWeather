using System;
using System.IO;
using UnityEngine;

namespace CanopyRain
{
    // The rain shader, from the asset bundle embedded in this DLL.
    internal static class RainAssets
    {
        private const string Resource = "CanopyRain.canopyrain.bundle";
        private const string Marker = "_CanopyRainShader63";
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

        internal static void Release()
        {
            if (material != null) UnityEngine.Object.Destroy(material);
            if (bundle != null) bundle.Unload(true);   // the next copy cannot load the same bundle while this one holds it
            stream?.Dispose();
            material = null; bundle = null; stream = null; attempted = false;
        }
    }
}
