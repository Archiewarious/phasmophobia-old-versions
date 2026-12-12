using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace PhasmoLauncher
{
    /// <summary>Whether online works in a version, from one source.</summary>
    public sealed class OnlineInfo
    {
        public string State;     // works | down | unknown
        public DateTime Date;
        public string Text;      // "играли с людьми"
        public string Source;    // own | repo | builtin
    }

    /// <summary>
    /// «Онлайн» on the version card (6ж): own sessions (online.ini, from GameLog), status.json of the repository
    /// (fetched in the background with the update check, cached), and what was checked at release time. The freshest wins.
    /// </summary>
    public static class OnlineStatus
    {
        public const string OwnFile = "online.ini";
        public const string CacheFile = "status.json";
        public static string StatusUrl = "https://raw.githubusercontent.com/Archiewarious/phasmophobia-old-versions/main/status.json";
        public const int MaxNote = 120;

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>Checked by the author at release time.</summary>
        static OnlineInfo B(string date, string text)
        {
            OnlineInfo i = new OnlineInfo();
            i.State = "works";
            i.Date = DateTime.ParseExact(date, "yyyy-MM-dd", Inv);
            i.Text = text;
            i.Source = "builtin";
            return i;
        }

        public static readonly Dictionary<string, OnlineInfo> Builtin = new Dictionary<string, OnlineInfo>(StringComparer.OrdinalIgnoreCase)
        {
            { "0.6.3.1", B("2026-12-11", "играли с другом") },
            { "0.8.1.7", B("2026-12-12", "подключение и своя комната") },
            { "0.10.1.2", B("2026-12-11", "лобби создаётся") },
        };

        // ------------------------------------------------------------ own sessions

        /// <summary>people | room | connected | offline, or null when the log says nothing.</summary>
        public static string ResultOf(GameLogResult g)
        {
            if (g == null) return null;
            if (g.PlayerInfo > 0) return "people";
            if (g.Connected && g.OwnRoom) return "room";
            if (g.Connected) return "connected";
            if (g.Offline) return "offline";
            return null;
        }

        static string ResultText(string r)
        {
            switch (r)
            {
                case "people": return "играли с людьми";
                case "room": return "подключились, своя комната";
                case "connected": return "подключились к серверу";
                case "offline": return "только офлайн";
            }
            return null;
        }

        /// <summary>After a session: [version] date, result. Nothing when the log said nothing.</summary>
        public static void RecordOwn(string dataDir, string version, GameLogResult g, DateTime when)
        {
            string r = ResultOf(g);
            if (r == null || version == null) return;
            string path = Path.Combine(dataDir, OwnFile);
            Ini i = Ini.Load(path);
            i.Set(version, "date", when.ToString("yyyy-MM-dd", Inv));
            i.Set(version, "result", r);
            i.Save(path);
        }

        public static OnlineInfo Own(Ini own, string version)
        {
            string r = own.Get(version, "result");
            string text = ResultText(r);
            DateTime d;
            if (text == null || !DateTime.TryParseExact(own.Get(version, "date", ""), "yyyy-MM-dd", Inv, DateTimeStyles.None, out d)) return null;
            OnlineInfo i = new OnlineInfo();
            i.State = r == "offline" ? "unknown" : "works";
            i.Date = d;
            i.Text = text;
            i.Source = "own";
            return i;
        }

        // ------------------------------------------------------------ status.json

        /// <summary>
        /// {"versions": {"0.8.1.7": {"online": "works|down|unknown", "checked": "2026-12-12", "note": "…"}}}.
        /// Unknown fields are skipped, notes are cut; a broken file gives an empty list.
        /// </summary>
        public static Dictionary<string, OnlineInfo> Parse(string json)
        {
            Dictionary<string, OnlineInfo> r = new Dictionary<string, OnlineInfo>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(json)) return r;
            try
            {
                JavaScriptSerializer js = new JavaScriptSerializer();
                js.MaxJsonLength = 256 * 1024;
                js.RecursionLimit = 8;
                IDictionary root = js.DeserializeObject(json) as IDictionary;
                IDictionary versions = root == null ? null : root["versions"] as IDictionary;
                if (versions == null) return r;
                foreach (DictionaryEntry e in versions)
                {
                    IDictionary v = e.Value as IDictionary;
                    string name = e.Key as string;
                    if (v == null || name == null || name.Length > 20) continue;
                    string state = v["online"] as string;
                    if (state != "works" && state != "down" && state != "unknown") continue;
                    DateTime d;
                    if (!DateTime.TryParseExact(v["checked"] as string ?? "", "yyyy-MM-dd", Inv, DateTimeStyles.None, out d)) continue;
                    OnlineInfo i = new OnlineInfo();
                    i.State = state;
                    i.Date = d;
                    i.Text = Clean(v["note"] as string);
                    i.Source = "repo";
                    r[name] = i;
                }
            }
            catch (Exception ex) { Log.Write("status.json не разобран: " + ex.Message); }
            return r;
        }

        /// <summary>Plain text only: control characters out, length limited.</summary>
        static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            StringBuilder sb = new StringBuilder();
            foreach (char c in s) sb.Append(char.IsControl(c) ? ' ' : c);
            string t = sb.ToString().Trim();
            return t.Length <= MaxNote ? t : t.Substring(0, MaxNote) + "…";
        }

        /// <summary>The repository file, or null (no network etc.); written to the cache when it parses.</summary>
        public static string Fetch(string dataDir, int timeoutMs)
        {
            try
            {
                string json = Encoding.UTF8.GetString(Updater.Get(StatusUrl, timeoutMs, 256 * 1024));
                if (Parse(json).Count > 0 || json.Contains("\"versions\""))
                {
                    Directory.CreateDirectory(dataDir);
                    FileUtil.AtomicWrite(Path.Combine(dataDir, CacheFile), json);
                }
                return json;
            }
            catch (Exception ex)
            {
                Log.Write("status.json: " + ex.Message);
                return null;
            }
        }

        public static Dictionary<string, OnlineInfo> Cached(string dataDir)
        {
            string p = Path.Combine(dataDir, CacheFile);
            try { return Parse(File.Exists(p) ? File.ReadAllText(p, Encoding.UTF8) : null); }
            catch (Exception) { return Parse(null); }
        }

        // ------------------------------------------------------------ the card line

        /// <summary>The freshest of own, repository and built-in; on the same day the repository (a server shutdown) wins.</summary>
        public static OnlineInfo Best(string version, Ini own, Dictionary<string, OnlineInfo> repo)
        {
            OnlineInfo best = null;
            OnlineInfo b, rp;
            foreach (OnlineInfo i in new[] { Builtin.TryGetValue(version, out b) ? b : null, Own(own, version), repo != null && repo.TryGetValue(version, out rp) ? rp : null })
            {
                if (i == null) continue;
                if (best == null || i.Date > best.Date || (i.Date == best.Date && i.Source == "repo")) best = i;
            }
            return best;
        }

        /// <summary>"работает · играли с людьми 11.12.2026", or null.</summary>
        public static string Line(OnlineInfo i)
        {
            if (i == null) return null;
            string state = i.State == "works" ? "работает" : i.State == "down" ? "не работает" : "не проверено";
            string text = i.Text != null ? " · " + i.Text : "";
            return state + text + " " + i.Date.ToString("dd.MM.yyyy", Inv);
        }
    }
}
