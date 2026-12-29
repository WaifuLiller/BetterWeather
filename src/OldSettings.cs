using System;
using System.Collections;
using System.IO;
using System.Reflection;
using System.Text;
using BepInEx.Configuration;
using BepInEx.Logging;

namespace CanopyRain
{
    // The first time Better Weather runs it takes over the settings of the two mods it is made of. Their own files stay as they are.
    internal static class OldSettings
    {
        // Both files one after the other: a section that comes twice is read as one, and no setting has the same section and name in both.
        internal static bool Import(ConfigFile config, string folder, ManualLogSource log)
        {
            try
            {
                if (File.Exists(config.ConfigFilePath)) return false;
                var text = new StringBuilder();
                foreach (string guid in new[] { Plugin.OldRain, Plugin.OldWeather })
                {
                    string old = Path.Combine(folder, guid + ".cfg");
                    if (!File.Exists(old)) continue;
                    text.AppendLine(File.ReadAllText(old));
                    log?.LogInfo("Settings taken over from " + Path.GetFileName(old));
                }
                if (text.Length == 0) return false;
                File.WriteAllText(config.ConfigFilePath, text.ToString());
                config.Reload();
                return true;
            }
            catch (Exception e) { log?.LogWarning("The old settings could not be taken over: " + e.Message); return false; }
        }

        // Once every setting is known: what is left over belongs to options that are gone.
        internal static void Tidy(ConfigFile config)
        {
            (typeof(ConfigFile).GetProperty("OrphanedEntries", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(config) as IDictionary)?.Clear();
            config.Save();
        }
    }
}
