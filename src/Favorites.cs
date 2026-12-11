using System.Collections.Generic;

namespace PhasmoLauncher
{
    /// <summary>
    /// Starred versions: settings.ini, [favorites] versions=0.8.1.7,0.10.1.2 (in the order they were starred).
    /// No key means first run: the list comes from Catalog.DefaultStars and is saved at once. An empty value means
    /// all stars were removed; it stays empty and is not refilled.
    /// </summary>
    public static class Favorites
    {
        public const string Section = "favorites", Key = "versions";

        /// <summary>List from settings. created: the key was missing and got the default stars (settings must be saved).</summary>
        public static List<string> Load(Ini settings, out bool created)
        {
            string raw = settings.Get(Section, Key);
            created = raw == null;
            if (!created) return Parse(raw);
            List<string> list = new List<string>(Catalog.DefaultStars);
            Save(settings, list);
            return list;
        }

        /// <summary>"0.8.1.7, 0.11.x" to a list; spaces, empty items and duplicates are dropped.</summary>
        public static List<string> Parse(string raw)
        {
            List<string> list = new List<string>();
            foreach (string part in (raw ?? "").Split(','))
            {
                string s = part.Trim();
                if (s.Length > 0 && !list.Contains(s)) list.Add(s);
            }
            return list;
        }

        public static void Save(Ini settings, List<string> list)
        {
            settings.Set(Section, Key, string.Join(",", list.ToArray()));
        }

        /// <summary>Stars or unstars a version (list and in-memory settings). Returns whether it is starred now.</summary>
        public static bool Toggle(Ini settings, List<string> list, string version)
        {
            bool on = !list.Remove(version);
            if (on) list.Add(version);
            Save(settings, list);
            return on;
        }
    }
}
