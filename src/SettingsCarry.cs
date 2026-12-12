using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace PhasmoLauncher
{
    /// <summary>
    /// Sound, mouse, microphone and screen settings from the current version (the main key, by then in [parked])
    /// over the save's own settings, before every launch. Unity names a setting "&lt;name&gt;_h&lt;hash of the name&gt;",
    /// so one setting has one name in every version. Only a white list: things that mean the same everywhere.
    /// </summary>
    public static class SettingsCarry
    {
        static readonly HashSet<string> Names = new HashSet<string>(StringComparer.Ordinal)
        {
            // sound and voice
            "MasterVolume", "microphoneDevice", "outputDevice", "VoiceInputMode", "noiseSuppressionValue",
            "voiceDetectorSensitivityValue", "voiceRecognitionValue", "speakerModeValue",
            // mouse and controls
            "sensitivityValue", "fovValue", "invertedXLookValue", "invertedYLookValue", "headBob", "sprintMode",
            "SmoothCamValue", "grabTypeValue", "doorGrabTypeValue", "toolPlacementValue",
            // screen (Unity's own)
            "Screenmanager Resolution Width", "Screenmanager Resolution Height", "Screenmanager Fullscreen mode", "UnitySelectMonitor",
        };
        const string RefreshPrefix = "Screenmanager Native RefreshRate";

        static readonly HashSet<string> LanguageNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "languageValue", "voiceLanguageValue", "languageSelected",
        };

        /// <summary>languageValue = 9 is Russian in 0.8.1.7 and 0.21 (проверено 12.12.2026). 2020-09 and 0.6.3.1 — не проверено, язык им не переносится.</summary>
        public const string LanguageSince = "0.8.0.0";

        static readonly Regex Hashed = new Regex("^(?<name>.*)_h[0-9]+$");

        /// <summary>The «Брать звук, мышь, микрофон и экран из актуальной версии» checkbox, on by default.</summary>
        public static bool Enabled(SaveLayout L)
        {
            return Ini.Load(Path.Combine(L.DataDir, "settings.ini")).Get("settings", "settingsFromMain", "1") != "0";
        }

        /// <summary>Whether the language list of this version is known to match the current one.</summary>
        public static bool LanguageFor(string version)
        {
            GameVersion v = Catalog.Find(version), since = Catalog.Find(LanguageSince);
            return v != null && since != null && v.SortDate >= since.SortDate;
        }

        /// <summary>Whether a value of the game key is carried over (by its name without the _h hash).</summary>
        public static bool Carries(string valueName, bool language)
        {
            Match m = Hashed.Match(valueName ?? "");
            string name = m.Success ? m.Groups["name"].Value : valueName;
            if (Names.Contains(name)) return true;
            if (name.StartsWith(RefreshPrefix, StringComparison.Ordinal)) return true;
            return language && LanguageNames.Contains(name);
        }

        /// <summary>
        /// The save's settings with the carried values of the main key on top (as is: type and bytes).
        /// slot may be null (a save without settings). count: how many values came from the main key.
        /// </summary>
        public static RegData Merge(RegData slot, RegData main, bool language, out int count)
        {
            RegData r = new RegData();
            if (slot != null)
            {
                r.Keys.AddRange(slot.Keys);
                r.Values.AddRange(slot.Values);
            }
            if (!r.Keys.Contains("")) r.Keys.Insert(0, "");
            count = 0;
            if (main == null) return r;
            foreach (RegValueRaw v in main.Values)
            {
                if (v.Key.Length != 0 || !Carries(v.Name, language)) continue;
                int i = r.Values.FindIndex(delegate (RegValueRaw x) { return x.Key.Length == 0 && string.Equals(x.Name, v.Name, StringComparison.OrdinalIgnoreCase); });
                RegValueRaw copy = new RegValueRaw();
                copy.Key = "";
                copy.Name = v.Name;
                copy.Type = v.Type;
                copy.Data = v.Data == null ? null : (byte[])v.Data.Clone();
                if (i >= 0) r.Values[i] = copy;
                else r.Values.Add(copy);
                count++;
            }
            return r;
        }
    }
}
