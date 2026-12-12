using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace PhasmoLauncher
{
    /// <summary>
    /// What happened in the last session of an old version: last-session.ini in the data folder.
    /// The session writes it, the window reads it after the session lock is released (the line above the card, the error report).
    /// </summary>
    public sealed class SessionRecord
    {
        public const string FileName = "last-session.ini";

        public string Path;
        public string Version, Slot, SlotName;
        public DateTime Started, Ended;
        public string Result = "running";   // running | ok | prepare-failed | game-failed | restore-failed
        public string Error;
        public List<string> Fit = new List<string>();
        public int ExitCode = int.MinValue; // the game's exit code; MinValue: unknown
        public Dictionary<string, string> Extra = new Dictionary<string, string>();

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static SessionRecord Begin(SaveLayout L, string version, string slot)
        {
            SessionRecord r = new SessionRecord();
            r.Path = System.IO.Path.Combine(L.DataDir, FileName);
            r.Version = version;
            r.Slot = slot;
            r.Started = DateTime.Now;
            r.Save();
            return r;
        }

        public void End(string result, string error)
        {
            Result = result;
            Error = error;
            Ended = DateTime.Now;
            Save();
        }

        public void Save()
        {
            try
            {
                Ini i = new Ini();
                i.Set("session", "version", Version ?? "");
                i.Set("session", "slot", Slot ?? "");
                i.Set("session", "slotName", SlotName ?? "");
                i.Set("session", "started", Started.ToString("yyyy-MM-dd HH:mm:ss", Inv));
                i.Set("session", "ended", Ended == DateTime.MinValue ? "" : Ended.ToString("yyyy-MM-dd HH:mm:ss", Inv));
                i.Set("session", "result", Result);
                i.Set("session", "error", Error ?? "");
                i.Set("session", "exitCode", ExitCode == int.MinValue ? "" : ExitCode.ToString(Inv));
                for (int n = 0; n < Fit.Count; n++) i.Set("fit", "line" + (n + 1).ToString(Inv), Fit[n]);
                foreach (KeyValuePair<string, string> kv in Extra) i.Set("extra", kv.Key, kv.Value);
                i.Save(Path);
            }
            catch (IOException ex) { Log.Write("last-session.ini не записан: " + ex.Message); }
            catch (UnauthorizedAccessException ex) { Log.Write("last-session.ini не записан: " + ex.Message); }
        }

        public static SessionRecord Load(SaveLayout L)
        {
            string p = System.IO.Path.Combine(L.DataDir, FileName);
            if (!File.Exists(p)) return null;
            Ini i = Ini.Load(p);
            SessionRecord r = new SessionRecord();
            r.Path = p;
            r.Version = i.Get("session", "version", "");
            r.Slot = i.Get("session", "slot", "");
            r.SlotName = i.Get("session", "slotName", "");
            DateTime.TryParseExact(i.Get("session", "started", ""), "yyyy-MM-dd HH:mm:ss", Inv, DateTimeStyles.None, out r.Started);
            DateTime.TryParseExact(i.Get("session", "ended", ""), "yyyy-MM-dd HH:mm:ss", Inv, DateTimeStyles.None, out r.Ended);
            r.Result = i.Get("session", "result", "running");
            r.Error = i.Get("session", "error", "");
            if (r.Error.Length == 0) r.Error = null;
            int ec;
            if (int.TryParse(i.Get("session", "exitCode", ""), NumberStyles.Integer, Inv, out ec)) r.ExitCode = ec;
            for (int n = 1; ; n++)
            {
                string line = i.Get("fit", "line" + n.ToString(Inv));
                if (line == null) break;
                r.Fit.Add(line);
            }
            foreach (string k in i.Keys("extra")) r.Extra[k] = i.Get("extra", k);
            return r;
        }
    }
}
