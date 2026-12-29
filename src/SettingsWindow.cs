using System;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;

namespace CanopyRain
{
    // Unity 6 no longer forgets a tooltip once the mouse has left it, so the settings window (F1) went on showing the last one over
    // everything else (BepInEx.ConfigurationManager, issue 113). Forgotten here before each drawing; what is under the mouse sets its own.
    internal static class SettingsWindow
    {
        internal static void Mend(Harmony harmony)
        {
            try
            {
                if (!Chainloader.PluginInfos.TryGetValue("com.bepis.bepinex.configurationmanager", out BepInEx.PluginInfo found) || found.Instance == null) return;
                MethodInfo draw = Find(found.Instance.GetType());
                if (draw == null) { Plugin.Log.LogWarning("The settings window has changed; its tooltips may linger"); return; }
                harmony.Patch(draw, prefix: new HarmonyMethod(typeof(SettingsWindow), nameof(Forget)));
                Plugin.Log.LogInfo("Settings window: tooltips go when the mouse does");
            }
            catch (Exception e) { Plugin.Log.LogWarning("Settings window left as it is: " + e.Message); }
        }

        internal static MethodInfo Find(Type window) => window.GetMethod("SettingsWindow", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, new[] { typeof(int) }, null);

        private static void Forget()
        {
            if (Event.current.type == EventType.Repaint) GUI.tooltip = string.Empty;
        }
    }
}
