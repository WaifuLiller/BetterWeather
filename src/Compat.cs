using System;
using System.IO;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace CanopyRain
{
    // A startup report for game updates (the Unity 6 move): the engine and runtime, each Harmony patch applied one at
    // a time (a missing target fails only its own patch, and is named), every game type and member the mod uses, and
    // the rain shader from the embedded bundle. Lines start "Canopy Rain COMPAT"; anything broken says "MISSING" or
    // "FAILED", with a count at the end.
    internal static class Compat
    {
        private const string Prefix = Plugin.PluginName + " COMPAT: ";

        // Patches one class at a time, so one broken target does not stop the rest (PatchAll throws at the first).
        internal static void PatchEach(Harmony harmony)
        {
            int ok = 0, failed = 0;
            foreach (Type t in AccessTools.GetTypesFromAssembly(typeof(Plugin).Assembly))
            {
                if (t.Namespace != nameof(CanopyRain)) continue;     // the changing weather puts its own in
                if (t.GetCustomAttributes(typeof(HarmonyPatch), true).Length == 0) continue;
                try
                {
                    var made = harmony.CreateClassProcessor(t).Patch();
                    if (made == null || made.Count == 0) { failed++; Plugin.Log.LogWarning($"{Prefix}patch {t.Name} FAILED: nothing patched"); }
                    else ok++;
                }
                catch (Exception e)
                {
                    failed++;
                    Exception inner = e.InnerException ?? e;
                    Plugin.Log.LogWarning($"{Prefix}patch {t.Name} FAILED: {inner.GetType().Name}: {inner.Message}");
                }
            }
            Plugin.Log.LogInfo($"{Prefix}{ok} patches applied, {failed} failed");
        }

        // The game types the mod uses, and the fields/properties of each it reads (the publicized game assembly binds
        // them by name: a rename throws MissingFieldException when the method using it first runs).
        private static readonly (string type, string[] members)[] Fields =
        {
            ("LevelInfo", new[] { "conditions", "windVelocity", "cloudLayer", "lightingLastUpdated", "useVolumetricClouds", "volumetricCloudSettings", "cloudHeight" }),
            ("CloudLayer", new[] { "currentWeatherSet", "layerThickness" }),
            ("WeatherSet", new[] { "displayName", "coverage", "lightning" }),
            ("CameraStateManager", new[] { "mainCamera", "cockpitCamRender", "cockpitRattle" }),
            ("Cockpit", new[] { "aircraft" }),
            ("Canopy", new[] { "glassRenderers" }),
            ("Aircraft", new[] { "rb", "radarAlt", "IsCameraInCockpit", "MeanOpening" }),
            ("SceneSingleton`1", new[] { "i" }),
            ("NetworkSceneSingleton`1", new[] { "i" }),
            ("SoundManager", new[] { "i", "EffectsMixer", "HeavyEffectsMixer" }),
            ("Missile", new string[0]),
            ("Lightning", new[] { "flashLight" }),
            ("NuclearOption.Effects.VolumetricClouds.VolumetricCloudLocalLight", new[] { "cloudInfluence" }),
            ("MountedMissile", new string[0]),
        };

        // Methods called or patched (StormFog patches LevelInfo.UpdateTimeOfDayLighting).
        private static readonly (string type, string method)[] Methods =
        {
            ("LevelInfo", "UpdateTimeOfDayLighting"), ("Lightning", "Update"), ("CameraStateManager", "ShakeCamera"), ("Lightning", "GenerateStrike"), ("LevelInfo", "GetCurrentCam"), ("LevelInfo", "GetVolumetricCloudWeather"), ("GameManager", "GetLocalAircraft"),
        };

        private const string BundleResource = "CanopyRain.canopyrain.bundle";
        private const string ShaderName = "CanopyRain/Glass";

        internal static void Report()
        {
            int missing = 0;
            try
            {
                Type levelInfo = AccessTools.TypeByName("LevelInfo");
                Assembly game = levelInfo != null ? levelInfo.Assembly : null;
                bool mono = Type.GetType("Mono.Runtime") != null;
                string urp = typeof(UnityEngine.Rendering.Universal.UniversalRenderPipeline).Assembly.GetName().Version.ToString();
                Plugin.Log.LogInfo($"{Prefix}Unity {Application.unityVersion}, {(mono ? "Mono" : "NOT Mono (IL2CPP?)")}, "
                    + (game != null ? $"{game.GetName().Name} {game.ManifestModule.ModuleVersionId}" : "game assembly not found")
                    + $", game {Application.version}, URP assembly {urp}, "
                    + $"Rigidbody.linearVelocity {(typeof(Rigidbody).GetProperty("linearVelocity") != null ? "present (Unity 6 physics names)" : "absent")}");
            }
            catch (Exception e) { missing++; Plugin.Log.LogWarning(Prefix + "version line failed: " + e.Message); }

            try
            {
                foreach (var (typeName, members) in Fields)
                {
                    Type t = AccessTools.TypeByName(typeName);
                    if (t == null) { missing++; Plugin.Log.LogWarning($"{Prefix}type {typeName} MISSING"); continue; }
                    foreach (string m in members)
                        if (AccessTools.Field(t, m) == null && AccessTools.Property(t, m) == null)
                        { missing++; Plugin.Log.LogWarning($"{Prefix}field {typeName}.{m} MISSING"); }
                }
                foreach (var (typeName, method) in Methods)
                {
                    Type t = AccessTools.TypeByName(typeName);
                    if (t == null || AccessTools.Method(t, method) == null)
                    { missing++; Plugin.Log.LogWarning($"{Prefix}method {typeName}.{method} MISSING"); }
                }
            }
            catch (Exception e) { missing++; Plugin.Log.LogWarning(Prefix + "member check failed: " + e); }

            // The rain shader: the embedded bundle (built with Unity 2022.3) must load in this Unity and hold a shader
            // this graphics API supports. Loaded on its own and unloaded again, so RainAssets loads it as usual later.
            Stream stream = null;
            AssetBundle bundle = null;
            try
            {
                stream = typeof(Plugin).Assembly.GetManifestResourceStream(BundleResource);
                if (stream == null || stream.Length == 0) { missing++; Plugin.Log.LogWarning($"{Prefix}embedded resource {BundleResource} MISSING"); }
                else
                {
                    bundle = AssetBundle.LoadFromStream(stream);
                    if (bundle == null) { missing++; Plugin.Log.LogWarning($"{Prefix}asset bundle {BundleResource} FAILED to load (built for another Unity?)"); }
                    else
                    {
                        Shader found = null;
                        foreach (Shader s in bundle.LoadAllAssets<Shader>()) if (s.name == ShaderName) found = s;
                        if (found == null) { missing++; Plugin.Log.LogWarning($"{Prefix}shader {ShaderName} MISSING from the bundle"); }
                        else if (!found.isSupported) { missing++; Plugin.Log.LogWarning($"{Prefix}shader {ShaderName} FAILED: not supported here"); }
                    }
                }
            }
            catch (Exception e) { missing++; Plugin.Log.LogWarning(Prefix + "bundle check failed: " + e.Message); }
            finally
            {
                if (bundle != null) bundle.Unload(true);
                stream?.Dispose();
            }

            Plugin.Log.LogInfo(missing == 0 ? Prefix + "all game types, members and assets found"
                                            : $"{Prefix}{missing} game type(s)/member(s)/asset(s) MISSING or FAILED (see above)");
        }
    }
}
