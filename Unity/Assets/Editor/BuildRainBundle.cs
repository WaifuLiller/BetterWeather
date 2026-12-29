using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

// Builds the Canopy Rain shader bundle for 64-bit Windows. Run from the command line (see build-bundle.ps1):
//   Unity.exe -batchmode -nographics -quit -projectPath <this folder> -executeMethod BuildRainBundle.Build
// Output: Build/canopyrain.bundle, which the CanopyRain project embeds.
public static class BuildRainBundle
{
    public static void Build()
    {
        const string outDir = "Build";
        Directory.CreateDirectory(outDir);

        // Compile for every graphics API the game might run on.
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64,
            new[] { GraphicsDeviceType.Direct3D11, GraphicsDeviceType.Direct3D12, GraphicsDeviceType.Vulkan });

        var bundle = new AssetBundleBuild
        {
            assetBundleName = "canopyrain.bundle",
            assetNames = new[] { "Assets/Shaders/CanopyRain.shader" }
        };
        AssetBundleManifest manifest = BuildPipeline.BuildAssetBundles(outDir, new[] { bundle },
            BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode, BuildTarget.StandaloneWindows64);
        if (manifest == null)
        {
            Debug.LogError("CanopyRain: bundle build failed");
            EditorApplication.Exit(1);
            return;
        }
        Debug.Log("CanopyRain: bundle built at " + Path.GetFullPath(Path.Combine(outDir, "canopyrain.bundle")));
    }
}
