using System;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace LocalWeather
{
    // Tells the rain (src, once a mod of its own) where it falls: it asks how hard it rains at a place, how much sun gets through there
    // and where storm cloud hangs, and here those are answered from the storm map. Its rain, drops, wet aircraft, fog,
    // sound, shafts and lightning all follow. Only once the first storms are laid out: until then it goes by the mission's weather.
    internal static class RainLink
    {
        internal static ManualLogSource Log;
        internal static Texture2D Mask;           // the rain on the ground, laid out as the cloud map is
        internal static bool Thunder;             // a storm big enough for lightning is out

        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private static Harmony harmony;
        private static FieldInfo shafts, seen;
        private static bool reported;

        internal static bool On => harmony != null;

        internal static void Connect()
        {
            if (harmony != null) return;
            Type rain = typeof(CanopyRain.RainController);
            Assembly mod = rain.Assembly;
            shafts = rain.GetField("shafts", Any);
            seen = mod.GetType("CanopyRain.GameLightning")?.GetField("Seen", Any);
            harmony = new Harmony("local.betterweather.link");
            Hook(rain, "Weather", null, nameof(Weather));
            Hook(rain, "Sunlight", null, nameof(Sunlight));
            Hook(rain, "UpdateWetWorld", null, nameof(AfterWet));
            foreach (string near in new[] { "SetRainColor", "UpdateWetWorld" }) Hook(rain, near, nameof(NearFog), nameof(FarFog));
            Hook(mod.GetType("CanopyRain.CloudMap"), "Find", null, nameof(Map));
            Hook(mod.GetType("CanopyRain.LightningStorm"), "CloudOver", null, nameof(CloudOver));
            if (shafts == null || seen == null)
                Log.LogWarning($"The rain has changed: shafts {shafts != null}, lightning {seen != null}");
            Log.LogInfo("The rain follows the storms");
        }

        internal static void Disconnect()
        {
            harmony?.UnpatchSelf();
            harmony = null;
            Thunder = false;
            if (Mask != null) UnityEngine.Object.Destroy(Mask);
            Mask = null;
        }

        internal static void Step()
        {
            if (harmony != null && Thunder && Plugin.Laid && seen != null) seen.SetValue(null, Time.frameCount);     // lightning goes by the game's own being about
        }

        private static void Hook(Type type, string name, string before, string after)
        {
            try
            {
                MethodInfo m = type?.GetMethod(name, Any);
                if (m == null) { Log.LogWarning($"The rain has no {name} any more"); return; }
                harmony.Patch(m, before != null ? new HarmonyMethod(typeof(RainLink).GetMethod(before, Any)) : null, after != null ? new HarmonyMethod(typeof(RainLink).GetMethod(after, Any)) : null);
            }
            catch (Exception e) { Log.LogWarning($"{name}: {e.Message}"); }
        }

        private static void Guard(Action a) { try { a(); } catch (Exception e) { if (!reported) { reported = true; Log.LogError(e); } } }

        // How far up the cloud a place is: 0 its base, 1 the top of the tallest.
        private static float Up(Vector3 at) => (at.y - Datum.originPosition.y - Plugin.Base) / Plugin.Thickness;

        private static void Weather(Vector3 at, ref float rain, ref float mist)
        {
            if (!Plugin.Laid) return;
            float r = 0f, m = 0f;
            Guard(() =>
            {
                float rise = Plugin.RiseAt(at), up = Up(at);
                r = CanopyRain.Tuned.ThunderstormRain * (float)StormMap.Rain(rise) * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.3f, 1f, up)));
                m = up >= 0f && up <= 0.3f + 0.7f * rise ? (float)StormMap.Smooth(0.4, 0.7, rise) : 0f;
            });
            rain = r; mist = m;
        }

        private static void Sunlight(Vector3 at, ref float __result)
        {
            if (!Plugin.Laid) return;
            float s = 1f;
            Guard(() => s = 1f - (1f - Mathf.SmoothStep(0f, 1f, Up(at))) * (float)StormMap.Murk(Plugin.RiseAt(at)));
            __result = s;
        }

        // The game's map marks every cloud; the shafts belong under the storms alone.
        private static void Map(ref Texture map, ref Vector4 at, ref bool __result)
        {
            if (!Plugin.Laid || Mask == null) return;
            Vector3 o = Datum.originPosition;
            Vector2 drift = Plugin.Drift;
            float size = Plugin.Period;
            map = Mask;
            at = new Vector4(o.x + drift.x + size * 0.5f, o.z + drift.y + size * 0.5f, 1f / size, at.w);
            __result = true;
        }

        private static void CloudOver(Vector2 p, ref float __result)
        {
            if (!Plugin.Laid) return;
            float s = 0f;
            Guard(() => s = (float)StormMap.Smooth(0.45, 0.9, StormMap.Rain(Plugin.RiseAt(new Vector3(p.x, 0f, p.y) + Datum.originPosition))));
            __result = s;
        }

        // Rain and its fog are lit as it is here, not as the far fog is: see Plugin.Distance.
        private static void NearFog(out Color? __state)
        {
            __state = null;
            if (!Plugin.Laid || !Plugin.Split || RenderSettings.fogColor != Plugin.FarColor) return;     // under water the game has a colour of its own
            __state = RenderSettings.fogColor;
            RenderSettings.fogColor = Plugin.NearColor;
        }

        private static void FarFog(Color? __state) { if (__state.HasValue) RenderSettings.fogColor = __state.Value; }

        // Shafts are to be seen from the dry, too: there the rain has them off.
        private static void AfterWet(object __instance)
        {
            if (!Plugin.Laid || shafts == null || Mask == null) return;
            Guard(() =>
            {
                Material material = Plugin.RainMaterial(__instance.GetType().Assembly);
                object s = shafts.GetValue(__instance);
                Type t = s.GetType();
                if (material == null || CanopyRain.Plugin.Mode.Value == CanopyRain.RainMode.Off || CanopyRain.Plugin.Intensity.Value <= 0f) return;
                // A storm outruns the air near the ground: its rain trails behind it, more the faster it goes.
                Vector2 lean = Vector2.ClampMagnitude(-Plugin.Way / 30f * 0.35f, 0.5f);
                t.GetField("Material", Any).SetValue(s, material);
                t.GetField("Base", Any).SetValue(s, Plugin.Seen);
                t.GetField("Shaft", Any).SetValue(s, new Vector4(1f, lean.x, lean.y, 1000f));
                t.GetField("Drift", Any).SetValue(s, new Vector4(Plugin.Drift.x, Plugin.Drift.y, 1f, 0f));     // 1: the map is of the rain itself
                t.GetField("Light", Any).SetValue(s, new Vector4(0.97f, 0.975f, 0.98f, 18000f));
                t.GetField("Any", Any).SetValue(s, true);
            });
        }
    }
}
