using System.Collections.Generic;
using BepInEx.Configuration;

namespace CanopyRain
{
    // How the options look in the settings window (F1): a few, in groups, under plain names. Sections and names in the file stay what they always were, so nobody's settings get lost.
    internal static class Options
    {
        private const string Weather = "1. Weather", Rain = "2. Rain", Lightning = "3. Lightning", Snow = "4. Snow";

        // In the order they are shown.
        private static readonly (string group, string option, string name)[] shown =
        {
            (Weather, "Weather/Automatic", "Changing weather"),
            (Weather, "Weather/Change speed", "How fast it changes"),
            (Rain, "Rain/Mode", "When it rains"),
            (Rain, "Rain/Intensity", "How hard it rains"),
            (Rain, "Falling rain/Drops3D", "3D raindrops (off: faster)"),
            (Rain, "Rain/Mist", "Misting of the glass"),
            (Rain, "Rain/RainVolume", "Rain volume"),
            (Lightning, "Lightning/Lightning", "Lightning"),
            (Lightning, "Lightning/FlashBrightness", "Brightness"),
            (Lightning, "Lightning/ThunderVolume", "Thunder volume"),
            (Snow, "Snow/Snow", "Snow instead of rain"),
        };

        private static readonly Dictionary<string, ConfigurationManagerAttributes> looks = Looks();

        private static Dictionary<string, ConfigurationManagerAttributes> Looks()
        {
            var all = new Dictionary<string, ConfigurationManagerAttributes>();
            for (int i = 0; i < shown.Length; i++)
                all.Add(shown[i].option, new ConfigurationManagerAttributes { Category = shown[i].group, DispName = shown[i].name, Order = shown.Length - i });
            return all;
        }

        internal static ConfigEntry<T> Option<T>(this ConfigFile file, string section, string key, T preset, ConfigDescription about)
        {
            if (!looks.TryGetValue(section + "/" + key, out ConfigurationManagerAttributes look))
                look = new ConfigurationManagerAttributes { Category = "5. For finding faults", DispName = "Write details to the log", IsAdvanced = true };
            return file.Bind(section, key, preset, new ConfigDescription(about.Description, about.AcceptableValues, look));
        }

        internal static ConfigEntry<T> Option<T>(this ConfigFile file, string section, string key, T preset, string about) => file.Option(section, key, preset, new ConfigDescription(about));
    }

    // The settings window finds this by its name and reads these fields.
    internal sealed class ConfigurationManagerAttributes
    {
        public string Category, DispName;
        public int? Order;
        public bool? IsAdvanced;
    }
}
