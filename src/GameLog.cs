using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace PhasmoLauncher
{
    /// <summary>What a game's Player.log says. Signs are looked for in message text: newer builds obfuscate method names.</summary>
    public sealed class GameLogResult
    {
        public bool Connected;          // OnConnectedToMaster / Found best region
        public string Region;           // "eu" from Found best region: 'eu' ping:
        public bool OwnRoom;            // Room Created / OnCreatedRoom / OnJoinedRoom
        public int PlayerInfo;          // ServerManager:SetPlayerInformation lines (other players in the room)
        public bool Offline;            // EnterOfflineRoom
        public string Rejected;         // HACKER DETECTED / Hacked Level: the line
        public bool FromCloud;          // RevertToCloudBackup / Successfully reverted to backup
        public string Gpu;              // Renderer: ... of Direct3D
        public bool VoiceArchived;      // ApplicationArchived / Operation 230: Kinetic's voice server is gone («Починить голос»)
        public bool VoiceFull;          // MaxCcuReached: the launcher's voice server is full
        public readonly List<string> Errors = new List<string>();   // "XException: text | stack 1 | stack 2 (×N)"
        public int ErrorCount;

        /// <summary>"подключился к серверу (eu), своя комната" or "", for the card and the report.</summary>
        public string OnlineText()
        {
            List<string> p = new List<string>();
            if (Connected) p.Add("подключился к серверу" + (Region != null ? " (" + Region + ")" : ""));
            if (OwnRoom) p.Add("своя комната");
            if (PlayerInfo > 0) p.Add("игроки в комнате: " + PlayerInfo + " раз");
            if (Offline) p.Add("одиночная офлайн-игра");
            return string.Join(", ", p.ToArray());
        }
    }

    public static class GameLog
    {
        static readonly Regex Region = new Regex("Found best region: '(?<r>[^']*)'");
        static readonly Regex ExceptionLine = new Regex("^(?:[A-Za-z_][A-Za-z0-9_]*\\.)*[A-Za-z_][A-Za-z0-9_]*Exception(?::|$)");
        public const int MaxErrors = 10;

        public static GameLogResult Analyze(string text)
        {
            GameLogResult r = new GameLogResult();
            if (string.IsNullOrEmpty(text)) return r;
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            Dictionary<string, int> errors = new Dictionary<string, int>(StringComparer.Ordinal);
            List<string> order = new List<string>();
            for (int i = 0; i < lines.Length; i++)
            {
                string l = lines[i];
                if (l.IndexOf("OnConnectedToMaster", StringComparison.Ordinal) >= 0) r.Connected = true;
                Match m = Region.Match(l);
                if (m.Success) { r.Connected = true; r.Region = m.Groups["r"].Value; }
                if (l.IndexOf("Room Created", StringComparison.Ordinal) >= 0 || l.IndexOf("OnCreatedRoom", StringComparison.Ordinal) >= 0
                    || l.IndexOf("OnJoinedRoom", StringComparison.Ordinal) >= 0) r.OwnRoom = true;
                if (l.IndexOf("ServerManager:SetPlayerInformation", StringComparison.Ordinal) >= 0) r.PlayerInfo++;
                if (l.IndexOf("EnterOfflineRoom", StringComparison.Ordinal) >= 0) r.Offline = true;
                if (r.Rejected == null && (l.IndexOf("HACKER DETECTED", StringComparison.Ordinal) >= 0 || l.IndexOf("Hacked Level", StringComparison.Ordinal) >= 0))
                    r.Rejected = Clip(l.Trim(), 160);
                if (l.IndexOf("RevertToCloudBackup", StringComparison.Ordinal) >= 0 || l.IndexOf("Successfully reverted to backup", StringComparison.Ordinal) >= 0)
                    r.FromCloud = true;
                if (l.IndexOf("ApplicationArchived", StringComparison.Ordinal) >= 0 || l.IndexOf("Operation 230", StringComparison.Ordinal) >= 0)
                    r.VoiceArchived = true;
                if (l.IndexOf("MaxCcuReached", StringComparison.Ordinal) >= 0) r.VoiceFull = true;
                if (r.Gpu == null && l.TrimStart().StartsWith("Renderer:", StringComparison.Ordinal))
                    r.Gpu = Clip(l.Trim().Substring("Renderer:".Length).Trim(), 80);
                if (ExceptionLine.IsMatch(l.Trim()))
                {
                    r.ErrorCount++;
                    // the message and the first two stack lines; repeats are glued
                    StringBuilder key = new StringBuilder(Clip(l.Trim(), 200));
                    int taken = 0;
                    for (int j = i + 1; j < lines.Length && taken < 2; j++)
                    {
                        string s = lines[j].Trim();
                        if (s.Length == 0) break;
                        key.Append(" | ").Append(Clip(s, 120));
                        taken++;
                    }
                    string k = key.ToString();
                    int n;
                    if (errors.TryGetValue(k, out n)) errors[k] = n + 1;
                    else { errors[k] = 1; order.Add(k); }
                }
            }
            for (int i = 0; i < order.Count && i < MaxErrors; i++)
                r.Errors.Add(order[i] + (errors[order[i]] > 1 ? " (×" + errors[order[i]] + ")" : ""));
            return r;
        }

        static string Clip(string s, int n) { return s.Length <= n ? s : s.Substring(0, n) + "…"; }

        /// <summary>Unity's crash folders of the game: %TEMP%\Kinetic Games\Phasmophobia\Crashes.</summary>
        public static string CrashesDir
        {
            get { return Path.Combine(Path.GetTempPath(), "Kinetic Games\\Phasmophobia\\Crashes"); }
        }

        /// <summary>A Crash_* folder created during the session, or null.</summary>
        public static string FindCrash(string crashesDir, DateTime fromUtc, DateTime toUtc)
        {
            try
            {
                if (!Directory.Exists(crashesDir)) return null;
                string best = null;
                DateTime bestT = DateTime.MinValue;
                foreach (string d in Directory.GetDirectories(crashesDir, "Crash_*"))
                {
                    DateTime t = Directory.GetCreationTimeUtc(d);
                    if (t < fromUtc.AddSeconds(-5) || t > toUtc.AddMinutes(1)) continue;
                    if (t > bestT) { best = d; bestT = t; }
                }
                return best;
            }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// One line about a problem for the line above the card, or null if all looks fine.
        /// A log without a sign means "unknown", not "broken".
        /// </summary>
        public static string Problem(GameLogResult r, bool crashed, int exitCode)
        {
            if (crashed) return "Игра вылетела";
            if (r != null && r.Rejected != null) return "Игра не приняла сейв (" + r.Rejected + ")";
            if (r != null && r.FromCloud) return "Игра взяла сейв из облака";
            if (exitCode != 0 && exitCode != int.MinValue) return "Игра закрылась с ошибкой (код " + exitCode.ToString(CultureInfo.InvariantCulture) + ")";
            return null;
        }
    }
}
