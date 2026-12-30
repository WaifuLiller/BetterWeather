using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;

namespace CanopyRain
{
    internal enum RainMode { Weather, Always, Off }

    // Better Weather: what used to be two mods. Canopy Rain (this folder) is the rain, snow, ice, lightning and wet world; Local Weather
    // (src/LocalWeather) lays out the clouds, so that the weather differs from place to place, and tells the rain where it falls.
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInIncompatibility(OldRain)]
    [BepInIncompatibility(OldWeather)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "local.betterweather";
        public const string PluginName = "Better Weather";
        public const string PluginVersion = "1.0.1";
        internal const string OldRain = "local.canopyrain", OldWeather = "local.localweather";

        internal static ManualLogSource Log;
        internal static ConfigEntry<RainMode> Mode;
        internal static ConfigEntry<bool> Drops3D, Storms, Snow, DebugLog;
        internal static ConfigEntry<float> Intensity, Mist, RainVolume, FlashBrightness, ThunderVolume;

        private GameObject host;
        private LocalWeather.Plugin sky;
        private HarmonyLib.Harmony harmony;

        private void Awake()
        {
            Log = Logger;
            OldSettings.Import(Config, Paths.ConfigPath, Log);
            Mode = Config.Option("Rain", "Mode", RainMode.Weather,
                "Weather (default): it rains on the canopy in the Overcast and Thunderstorm weather presets, below the cloud tops. Always: it always rains (for testing or taste). Off.");
            Intensity = Config.Option("Rain", "Intensity", 1f,
                new ConfigDescription("How hard it rains, as a multiple of what the weather gives. 1 (default).", new AcceptableValueRange<float>(0f, 2f)));
            Drops3D = Config.Option("Falling rain", "Drops3D", true,
                "On (default): every falling drop is a round body of water that bends the view behind it. Off: simple flat streaks, which run faster on slower computers.");
            Mist = Config.Option("Rain", "Mist", 0.75f,
                new ConfigDescription("How much the wet glass mists over between the drops: it blurs and hazes the view and makes lights bloom, " +
                    "while the drops and rivulets cut clear through it. 0.75 (default); 1 heavily fogged; 0 clear glass.",
                    new AcceptableValueRange<float>(0f, 1f)));
            Snow = Config.Option("Snow", "Snow", false,
                "Off (default). On: it snows wherever it would rain: real 3D crystals and clumps of them, each its own shape, that sway and tumble. There is no lightning then.");
            RainVolume = Config.Option("Rain", "RainVolume", 1f,
                new ConfigDescription("How loud the rain is: drumming on the canopy, rushing over it at speed, and falling on the ground round you. 1 (default); 0 silent.", new AcceptableValueRange<float>(0f, 2f)));
            Storms = Config.Option("Lightning", "Lightning", true,
                "On (default): branching bolts, flashes inside the clouds and thunder that takes its time to reach you, in weather that has lightning. For looks and sound only: it hits nothing. Off: the game's own lightning.");
            FlashBrightness = Config.Option("Lightning", "FlashBrightness", 1f,
                new ConfigDescription("How bright the bolts and their light are. 1 (default). Turn it down if flickering light troubles you.", new AcceptableValueRange<float>(0f, 3f)));
            ThunderVolume = Config.Option("Lightning", "ThunderVolume", 1f,
                new ConfigDescription("How loud the thunder is. 1 (default): as loud as the game plays anything when it strikes close by, a rumble when far off; 0 silent. Never goes above full volume.", new AcceptableValueRange<float>(0f, 2f)));
            DebugLog = Config.Option("Rain", "DebugLog", false,
                "Log the weather, the rain and the canopy glass found, every few seconds.");

            harmony = new HarmonyLib.Harmony(PluginGuid);
            Compat.PatchEach(harmony);
            SettingsWindow.Mend(harmony);
            Compat.Report();
            host = new GameObject("CanopyRain.Host") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(host);
            host.AddComponent<RainController>();
            try { sky = LocalWeather.Plugin.Begin(host, Config, Log); }
            catch (System.Exception e) { Log.LogError("The changing weather did not start; the rain goes on without it: " + e); }
            OldSettings.Tidy(Config);
            Log.LogInfo(PluginName + " " + PluginVersion + " loaded.");
        }

        // Unloaded for a hot reload (ScriptEngine, BepInEx\scripts): leave nothing of this copy running.
        private void OnDestroy()
        {
            if (sky != null) DestroyImmediate(sky);      // first: it puts the clouds back and lets go of the rain
            harmony?.UnpatchSelf();
            if (host != null) DestroyImmediate(host);      // now: a frame more and it would fetch the shader again
            RainAssets.Release();
        }
    }
}
