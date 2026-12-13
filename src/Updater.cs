using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PhasmoLauncher
{
    /// <summary>
    /// Launcher updates (6б): the latest release tag from the Location of releases/latest (redirects followed by hand, the API as a fallback, 16.8),
    /// the update only by the button: download to .new, check against PhasmoLauncher.exe.sha256 of the release,
    /// running exe → .old, .new → exe, start it. .old is removed at the next start, or put back if the new one is missing.
    /// </summary>
    public static class Updater
    {
        public const string Repo = "https://github.com/Archiewarious/phasmophobia-old-versions";
        public static string LatestUrl = Repo + "/releases/latest";
        public static string ExeUrl = Repo + "/releases/latest/download/PhasmoLauncher.exe";
        public static string ShaUrl = Repo + "/releases/latest/download/PhasmoLauncher.exe.sha256";
        /// <summary>Fallback when releases/latest gives no tag in Location (GitHub changed it): the API's tag_name.</summary>
        public static string ApiUrl = "https://api.github.com/repos/Archiewarious/phasmophobia-old-versions/releases/latest";
        /// <summary>Argument of the exe started after an update: it waits for the previous window to close instead of giving up.</summary>
        public const string UpdatedArg = "--updated";
        public const int TimeoutMs = 3000;
        const string Agent = "PhasmoLauncher";

        static Updater()
        {
            // csc builds without a target framework attribute, so .NET may default to old protocols
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch (Exception) { }
        }

        /// <summary>"v0.2.1" / "0.2.1" → 0.2.1; null if not a version.</summary>
        public static Version Parse(string s)
        {
            if (s == null) return null;
            Match m = Regex.Match(s.Trim(), "^v?(?<v>[0-9]+(\\.[0-9]+){1,3})$");
            Version v;
            return m.Success && Version.TryParse(m.Groups["v"].Value, out v) ? v : null;
        }

        public static bool Newer(string remote, string local)
        {
            Version r = Parse(remote), l = Parse(local);
            return r != null && l != null && Norm(r) > Norm(l);
        }

        static Version Norm(Version v) { return new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision)); }

        /// <summary>".../releases/tag/v0.2.1" → "0.2.1"; null otherwise.</summary>
        public static string TagFromLocation(string location)
        {
            if (string.IsNullOrEmpty(location)) return null;
            Match m = Regex.Match(location, "/tag/(?<t>[^/?#]+)");
            if (!m.Success) return null;
            Version v = Parse(Uri.UnescapeDataString(m.Groups["t"].Value));
            return v == null ? null : v.ToString();
        }

        /// <summary>
        /// The latest release version, or null (no network, error, timeout): one line in the log, nothing shown.
        /// Redirects without a tag (a renamed repository) are followed by hand, up to 4; then the API is asked.
        /// </summary>
        public static string LatestVersion(string url, int timeoutMs) { return LatestVersion(url, ApiUrl, timeoutMs); }

        public static string LatestVersion(string url, string apiUrl, int timeoutMs)
        {
            string why = null;
            try
            {
                for (int hop = 0; hop < 4 && url != null; hop++)
                {
                    HttpWebRequest q = (HttpWebRequest)WebRequest.Create(url);
                    q.Method = "HEAD";
                    q.AllowAutoRedirect = false;
                    q.Timeout = q.ReadWriteTimeout = timeoutMs;
                    q.UserAgent = Agent;
                    using (HttpWebResponse r = (HttpWebResponse)q.GetResponse())
                    {
                        string loc = r.Headers["Location"];
                        string tag = TagFromLocation(loc);
                        if (tag != null) return tag;
                        int code = (int)r.StatusCode;
                        why = "нет версии в ответе (" + code + ")";
                        url = code >= 300 && code < 400 && !string.IsNullOrEmpty(loc) ? new Uri(new Uri(url), loc).AbsoluteUri : null;
                    }
                }
            }
            catch (Exception ex) { why = ex.Message; }
            Log.Write("Проверка обновлений: " + why + "; спрашиваю API");
            try
            {
                byte[] b = Get(apiUrl, timeoutMs, 1L << 20);
                Match m = Regex.Match(System.Text.Encoding.UTF8.GetString(b), "\"tag_name\"\\s*:\\s*\"(?<t>[^\"]+)\"");
                Version v = m.Success ? Parse(m.Groups["t"].Value) : null;
                if (v == null) Log.Write("Проверка обновлений: в ответе API нет версии");
                return v == null ? null : v.ToString();
            }
            catch (Exception ex)
            {
                Log.Write("Проверка обновлений (API): " + ex.Message);
                return null;
            }
        }

        /// <summary>GET with redirects (release files live on another host), at most max bytes.</summary>
        public static byte[] Get(string url, int timeoutMs, long max)
        {
            HttpWebRequest q = (HttpWebRequest)WebRequest.Create(url);
            q.Timeout = q.ReadWriteTimeout = timeoutMs;
            q.UserAgent = Agent;
            using (HttpWebResponse r = (HttpWebResponse)q.GetResponse())
            using (Stream s = r.GetResponseStream())
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buf = new byte[65536];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, n);
                    if (ms.Length > max) throw new IOException("файл больше " + max + " байт");
                }
                return ms.ToArray();
            }
        }

        public static string Sha256(byte[] data)
        {
            using (SHA256 sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>The .sha256 file is "&lt;64 hex&gt;" or "&lt;64 hex&gt;  PhasmoLauncher.exe".</summary>
        public static bool ShaMatches(byte[] data, string shaFile)
        {
            if (data == null || shaFile == null) return false;
            Match m = Regex.Match(shaFile, "[0-9a-fA-F]{64}");
            return m.Success && string.Equals(m.Value, Sha256(data), StringComparison.OrdinalIgnoreCase);
        }

        public static string OldPath(string exe) { return exe + ".old"; }
        public static string NewPath(string exe) { return exe + ".new"; }

        /// <summary>Whether the exe's folder can be written (otherwise the update offers the release page).</summary>
        public static bool CanWrite(string exe)
        {
            string probe = exe + ".probe";
            try
            {
                File.WriteAllBytes(probe, new byte[0]);
                File.Delete(probe);
                return true;
            }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// Downloads the latest exe and its .sha256, checks, and puts it in place of exe (the running one becomes .old).
        /// Throws on any problem; then nothing is replaced.
        /// </summary>
        public static void Download(string exe, string exeUrl, string shaUrl, int timeoutMs)
        {
            byte[] sha = Get(shaUrl, timeoutMs, 4096);
            byte[] data = Get(exeUrl, Math.Max(timeoutMs, 60000), 64L * 1024 * 1024);
            Install(exe, data, System.Text.Encoding.ASCII.GetString(sha));
        }

        public static void Install(string exe, byte[] data, string shaFile)
        {
            if (!ShaMatches(data, shaFile)) throw new IOException("Скачанный файл не совпал с контрольной суммой релиза. Ничего не заменено.");
            string neu = NewPath(exe), old = OldPath(exe);
            FileUtil.WriteDurable(neu, data);
            if (!ShaMatches(File.ReadAllBytes(neu), shaFile))
            {
                File.Delete(neu);
                throw new IOException("Файл на диске не совпал со скачанным. Ничего не заменено.");
            }
            if (File.Exists(old)) File.Delete(old);
            File.Move(exe, old);            // Windows lets a running exe be renamed
            try { File.Move(neu, exe); }
            catch (Exception)
            {
                File.Move(old, exe);
                throw;
            }
            Log.Write("Обновление: новый exe на месте, прежний — " + Path.GetFileName(old));
        }

        /// <summary>The new exe didn't start: the previous one goes back.</summary>
        public static void Rollback(string exe)
        {
            string old = OldPath(exe);
            if (!File.Exists(old)) return;
            if (File.Exists(exe)) File.Delete(exe);
            File.Move(old, exe);
            Log.Write("Обновление отменено: прежний exe возвращён");
        }

        /// <summary>At start: .old is removed; if the exe itself is missing, .old goes back. Leftover .new is removed.</summary>
        public static void CleanupOld(string exe)
        {
            try
            {
                string old = OldPath(exe), neu = NewPath(exe);
                if (!File.Exists(exe) && File.Exists(old)) Rollback(exe);
                else if (File.Exists(old)) File.Delete(old);
                if (File.Exists(neu)) File.Delete(neu);
            }
            catch (Exception ex) { Log.Write("Остатки обновления: " + ex.Message); }
        }


    }
}
