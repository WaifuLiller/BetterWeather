using HarmonyLib;
using UnityEngine;

namespace CanopyRain
{
    // The game's storm fog. Each lighting update LevelInfo sets Unity's fog density to the normal haze plus, in heavy
    // weather (conditions 0.8 to 1) below the clouds, a fixed storm term of up to 0.001: the thick grey wall. Right
    // after it does, this takes back all but StormFog of that storm term (the same formula, so the haze, the sky and
    // everything else stay as the game has them). Visibility in heavy rain then comes to a few kilometres. Only with the
    // game's volumetric clouds off: with them on (0.35) the game adds no storm term, see CloudHaze.
    [HarmonyPatch(typeof(LevelInfo), nameof(LevelInfo.UpdateTimeOfDayLighting))]
    internal static class StormFog
    {
        internal static float Removed;     // the fog density taken back at the last update, for the log

        private static void Prefix(LevelInfo __instance, out float __state) => __state = __instance.lightingLastUpdated;

        private static void Postfix(LevelInfo __instance, float __state)
        {
            try
            {
                if (__instance.lightingLastUpdated == __state) return;   // it returned early: the fog was not set
                Removed = 0f;
                if (__instance.useVolumetricClouds) return;              // no storm term with the volumetric clouds
                if (Plugin.Mode.Value == RainMode.Off) return;
                float keep = Tuned.StormFog;
                if (keep >= 1f || __instance.conditions <= 0.6f || __instance.cloudLayer == null) return;
                Camera cam = __instance.GetCurrentCam();
                if (cam == null) return;
                float below = Mathf.Clamp((__instance.cloudLayer.transform.position.y + 200f - cam.transform.position.y) * 0.005f, 0f, 1f);
                float storm = below * Mathf.InverseLerp(0.8f, 1f, __instance.conditions) * 0.001f;
                Removed = storm * (1f - keep);
                RenderSettings.fogDensity = Mathf.Max(RenderSettings.fogDensity - Removed, 3e-5f);
            }
            catch (System.Exception e)
            {
                Plugin.Log?.LogWarning("Storm fog adjustment failed: " + e.Message);
            }
        }
    }

    // The same for the game's volumetric clouds (0.35 on): under storm cloud they add a weather haze of their own, up to
    // 0.0005 /m, some two and a half times the rain fog. Where it rains, the rain fog replaces it, as it does the old storm fog.
    [HarmonyPatch]
    internal static class CloudHaze
    {
        internal static float Keep = 1f;    // the share of the game's haze left in, set each frame by RainController

        private static System.Reflection.MethodBase TargetMethod() => AccessTools.PropertyGetter(
            AccessTools.Inner(typeof(NuclearOption.Effects.VolumetricClouds.VolumetricCloudFeature), "CloudPass"), "WeatherHazeDensity");

        private static void Postfix(object __instance, ref float __result)
        {
            CloudMap.Pass = __instance;
            __result *= Mathf.Max(Keep, 0.001f);      // not quite none: with no haze at all the game would not make the map the rain shafts use
        }
    }
}
