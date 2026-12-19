using System;
using System.Collections.Generic;

namespace PhasmoLauncher
{
    /// <summary>
    /// Which downloaded versions get the voice fix at start, without a question: those that still need it and weren't opted out
    /// (settings.ini [fixAsked], version=voice: «Вернуть как было» on the card writes it, so a reverted version isn't fixed again).
    /// Only the voice: the cloud profile (phasmo-offline) is never switched on by itself.
    /// </summary>
    public static class FixOffer
    {
        public const string Section = "fixAsked";
        public const string VoiceKind = "voice";

        /// <summary>Versions from the list that still need the voice fix and weren't opted out. Order of the list.</summary>
        public static List<string> Pick(IEnumerable<KeyValuePair<string, bool>> needsVoice, Ini settings)
        {
            List<string> r = new List<string>();
            foreach (KeyValuePair<string, bool> v in needsVoice)
                if (v.Value && !Declined(settings, v.Key, VoiceKind) && !r.Contains(v.Key)) r.Add(v.Key);
            return r;
        }

        public static bool Declined(Ini settings, string version, string kind)
        {
            foreach (string k in settings.Get(Section, version, "").Split(','))
                if (k.Trim() == kind) return true;
            return false;
        }

        /// <summary>Opt out: the voice fix of these versions isn't done by itself again (the button on the card still works).</summary>
        public static void Decline(Ini settings, IEnumerable<string> versions)
        {
            foreach (string v in versions)
            {
                if (Declined(settings, v, VoiceKind)) continue;
                string was = settings.Get(Section, v, "").Trim();
                settings.Set(Section, v, was.Length == 0 ? VoiceKind : was + "," + VoiceKind);
            }
        }
    }
}
