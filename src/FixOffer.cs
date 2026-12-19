using System;
using System.Collections.Generic;
using System.Text;

namespace PhasmoLauncher
{
    /// <summary>
    /// The question «Нашлись версии, которые стоит починить»: which downloaded versions to offer the voice fix for, what was declined
    /// (settings.ini [fixAsked], version=voice) and the text. Only the voice: the cloud profile (phasmo-offline) is never offered by itself.
    /// </summary>
    public static class FixOffer
    {
        public const string Section = "fixAsked";
        public const string VoiceKind = "voice";

        /// <summary>Versions from the list that still need the voice fix and weren't declined before. Order of the list.</summary>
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

        /// <summary>«Не сейчас»: the voice fix of these versions isn't asked about again.</summary>
        public static void Decline(Ini settings, IEnumerable<string> versions)
        {
            foreach (string v in versions)
            {
                if (Declined(settings, v, VoiceKind)) continue;
                string was = settings.Get(Section, v, "").Trim();
                settings.Set(Section, v, was.Length == 0 ? VoiceKind : was + "," + VoiceKind);
            }
        }

        public static string Text(List<string> versions)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(versions.Count == 1 ? "Нашлась версия, в которой не работает голос:\n\n" : "Нашлись версии, в которых не работает голос:\n\n");
            foreach (string v in versions) sb.Append("•  ").Append(v).Append('\n');
            sb.Append("\nСервер голоса Kinetic отключён: игра каждые полторы секунды пытается к нему подключиться, и в онлайне всё подвисает. ");
            sb.Append("Программа переключит голос на свой сервер. Он слышен между теми, у кого версия починена так же.\n\n");
            sb.Append("Меняются файлы версии, оригиналы остаются, вернуть можно кнопкой «Вернуть как было» на карточке. Починить сейчас?");
            return sb.ToString();
        }
    }
}
