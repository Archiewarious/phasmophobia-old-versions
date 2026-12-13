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

        /// <summary>
        /// Answers to the game's first-run questions: terms (EULA), first session, photosensitivity warning, audio set up.
        /// A save without them asks again (13.12.2026: «0 (бомж)» asked terms and language on its first launch).
        /// </summary>
        static readonly HashSet<string> FirstRunNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "EULA", "FirstSession", "PhotoSensitivityWarning", "AudioHasBeenSet",
        };

        static string BaseName(string valueName)
        {
            Match m = Hashed.Match(valueName ?? "");
            return m.Success ? m.Groups["name"].Value : valueName;
        }

        /// <summary>
        /// Settings for a new save of a template: only the first-run answers and the language, so the game doesn't ask again.
        /// Taken from the last played save of the same version that has them, else from the main key. The language
        /// only where LanguageFor says the list matches, or from a template save of this version (the game asked there). null: nothing.
        /// </summary>
        public static RegData FirstRun(SaveLayout L, string version)
        {
            RegData from = null;
            bool language = true;
            // the last played save of this version that answered the terms
            List<SaveSlot> slots = Slots.List(L, version);
            slots.Sort(delegate (SaveSlot a, SaveSlot b) { return string.CompareOrdinal(b.Played ?? "", a.Played ?? ""); });
            foreach (SaveSlot s in slots)
            {
                if (!s.HasSettings) continue;
                RegData d;
                try { d = RegFile.Load(s.RegPath); } catch (IOException) { continue; }
                if (!d.Values.Exists(delegate (RegValueRaw v) { return v.Key.Length == 0 && BaseName(v.Name) == "EULA"; })) continue;
                from = d;
                // the language is the version's own only in a template save (it got it the same way) or after the game asked;
                // saves made from the main key hold the current version's language index
                language = LanguageFor(version) || Array.IndexOf(SaveKinds.Templates, s.From) >= 0;
                break;
            }
            if (from == null)
            {
                language = LanguageFor(version);
                using (Microsoft.Win32.RegistryKey k = L.RegHive.OpenSubKey(L.RegParent + "\\" + L.RegName))
                    if (k != null) from = RegFile.Read(k);
            }
            if (from == null) return null;
            RegData r = new RegData();
            r.Keys.Add("");
            foreach (RegValueRaw v in from.Values)
            {
                if (v.Key.Length != 0) continue;
                string n = BaseName(v.Name);
                if (!FirstRunNames.Contains(n) && !(language && LanguageNames.Contains(n))) continue;
                RegValueRaw c = new RegValueRaw();
                c.Key = "";
                c.Name = v.Name;
                c.Type = v.Type;
                c.Data = v.Data == null ? null : (byte[])v.Data.Clone();
                r.Values.Add(c);
            }
            return r.Values.Count == 0 ? null : r;
        }

        /// <summary>Whether a value of the game key is carried over (by its name without the _h hash).</summary>
        public static bool Carries(string valueName, bool language)
        {
            string name = BaseName(valueName);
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
