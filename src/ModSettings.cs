using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using BepInEx;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    // Internal implementation values. These are not configurable BepInEx settings.
    // Keep existing calibrated defaults; change them in source only when implementing a fix.
    internal static class ModSettings
    {
        internal static float MistlandsWallTilt => -80f;
        internal static float AutomaticSnapEdgeDistance => 0.35f;
        internal static float AutomaticSnapPointDistance => 0.25f;
        internal static bool BiomeBlend => TerrainPiece.BiomeBlendingAvailable;
        internal static bool BiomeBlendDifficultMaterials => true;
        internal static float BiomeBlendWidth => 0.70f; // Per receiver side, measured inward from shared edge.
        internal static bool SmoothConnectedSurfaceNormals => true;
        internal static bool WaterShoreFade => true;
        internal static float WaterShoreFadeMultiplier => 1.75f;
        internal static bool BiomeBlendDiagnostics => false;
    }

    // Persist only in-game UI state. Do not register user-facing BepInEx config entries.
    // Read historical CFG values once so the existing Hammer choice and brush settings
    // survive this migration; never write to or delete the old CFG file.
    internal static class LocalPreferences
    {
        private const string Prefix = "ValeriusCustomPrefabs.UI.";
        private static readonly Dictionary<string, string> legacy =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private static bool legacyLoaded;

        private static string StateKey(string section, string key) => Prefix + section + "." + key;
        private static string LegacyKey(string section, string key) => section + "\n" + key;

        private static bool TryLegacy(string section, string key, out string value)
        {
            if (!legacyLoaded)
            {
                legacyLoaded = true;
                try
                {
                    string path = Path.Combine(Paths.ConfigPath, ValeriusCustomPrefabs.PluginGUID + ".cfg");
                    if (File.Exists(path))
                    {
                        string currentSection = null;
                        foreach (string line in File.ReadLines(path))
                        {
                            string text = line.Trim();
                            if (text.Length == 0 || text.StartsWith("#") || text.StartsWith(";")) continue;
                            if (text.StartsWith("[") && text.EndsWith("]"))
                            {
                                currentSection = text.Substring(1, text.Length - 2);
                                continue;
                            }
                            int equals = text.IndexOf('=');
                            if (equals < 0 || currentSection == null) continue;
                            legacy[LegacyKey(currentSection, text.Substring(0, equals).Trim())] =
                                text.Substring(equals + 1).Trim();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Jotunn.Logger.LogWarning("[Valerius/Hammer] Could not import previous UI choices: " + ex.Message);
                }
            }
            return legacy.TryGetValue(LegacyKey(section, key), out value);
        }

        internal static string GetString(string section, string key, string fallback)
        {
            string stateKey = StateKey(section, key);
            if (!PlayerPrefs.HasKey(stateKey) && TryLegacy(section, key, out string oldValue))
            {
                PlayerPrefs.SetString(stateKey, oldValue);
                PlayerPrefs.Save();
            }
            return PlayerPrefs.GetString(stateKey, fallback);
        }

        internal static int GetInt(string section, string key, int fallback)
        {
            string stateKey = StateKey(section, key);
            if (!PlayerPrefs.HasKey(stateKey) && TryLegacy(section, key, out string oldValue) &&
                int.TryParse(oldValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            {
                PlayerPrefs.SetInt(stateKey, parsed);
                PlayerPrefs.Save();
            }
            return PlayerPrefs.GetInt(stateKey, fallback);
        }

        internal static float GetFloat(string section, string key, float fallback)
        {
            string stateKey = StateKey(section, key);
            if (!PlayerPrefs.HasKey(stateKey) && TryLegacy(section, key, out string oldValue) &&
                float.TryParse(oldValue, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
            {
                PlayerPrefs.SetFloat(stateKey, parsed);
                PlayerPrefs.Save();
            }
            return PlayerPrefs.GetFloat(stateKey, fallback);
        }

        internal static void SetString(string section, string key, string value) =>
            PlayerPrefs.SetString(StateKey(section, key), value);

        internal static void SetInt(string section, string key, int value) =>
            PlayerPrefs.SetInt(StateKey(section, key), value);

        internal static void SetFloat(string section, string key, float value) =>
            PlayerPrefs.SetFloat(StateKey(section, key), value);

        internal static void Save() => PlayerPrefs.Save();
    }
}
