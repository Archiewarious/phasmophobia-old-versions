using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace PhasmoLauncher
{
    /// <summary>
    /// Fixes of a build's files on the card: «Голос» (Photon Voice) and «Профиль» (Kinetic's cloud profile), their buttons,
    /// «Вернуть как было», the settings checkbox and the fixes right after a download.
    /// </summary>
    public partial class MainForm
    {
        enum FixOp { Voice, VoiceRevert, Profile, ProfileRevert, Auto }

        Dictionary<string, VoiceInfo> voices = new Dictionary<string, VoiceInfo>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, ProfileInfo> profiles = new Dictionary<string, ProfileInfo>(StringComparer.OrdinalIgnoreCase);
        string voiceBusy;            // version whose files are being changed now (voice, profile or both)
        FixOp busyOp;
        int voiceDone, voiceTotal;
        string voiceAutoVersion;     // downloaded just now: fix it once the scan has looked at it

        /// <summary>«Чинить старые версии сразу после скачивания», on by default (owner's decision 15.12.2026).</summary>
        bool VoiceAutoWanted { get { return settings.Get("settings", "voiceFix", "1") != "0"; } }

        void ToggleVoiceAuto() { Flip("voiceFix", VoiceAutoWanted); }

        /// <summary>In the scan thread: interrupted changes are finished (when no game runs), then each build is looked at.</summary>
        Dictionary<string, VoiceInfo> FixesAll(List<BuildInfo> list, out Dictionary<string, ProfileInfo> prof)
        {
            Dictionary<string, VoiceInfo> r = new Dictionary<string, VoiceInfo>(StringComparer.OrdinalIgnoreCase);
            prof = new Dictionary<string, ProfileInfo>(StringComparer.OrdinalIgnoreCase);
            if (readOnly) return r;
            bool idle = !Session.IsRunning();
            foreach (BuildInfo b in list)
            {
                try
                {
                    if (idle) BuildPatch.Recover(b.Dir);
                    r[b.Version] = VoiceFix.Detect(b.Dir);
                    prof[b.Version] = ProfileFix.Detect(b.Dir);
                }
                catch (Exception ex) { Log.Write("Файлы версии " + b.Version + ": " + ex.Message); }
            }
            return r;
        }

        /// <summary>After a scan: the version downloaded just now gets its fixes without a question, if the checkbox is on.</summary>
        void VoiceAfterScan()
        {
            if (voiceAutoVersion == null) return;
            GameVersion v = Catalog.Find(voiceAutoVersion);
            if (!voices.ContainsKey(voiceAutoVersion) && !profiles.ContainsKey(voiceAutoVersion)) return;
            voiceAutoVersion = null;
            if (v != null && VoiceAutoWanted && VoiceNeeded(v)) StartFix(v, FixOp.Auto, false);   // the cloud profile (phasmo-offline) is never switched on by itself
        }

        bool fixOfferDone;                                        // the question was settled in this run of the window
        List<string> fixQueue = new List<string>();               // versions still to be fixed one after another (the start-up fix)

        /// <summary>
        /// After a scan, once per run: downloaded versions (in the builds folder, not the Steam game) whose voice can be fixed are fixed without a
        /// question, one after another. «Вернуть как было» on the card is remembered per version (settings.ini [fixAsked]), so a reverted version
        /// isn't fixed again by itself. The originals stay, and the notice after the fix says what changed.
        /// </summary>
        void OfferFixes()
        {
            if (fixOfferDone || readOnly || !VoiceAutoWanted) return;
            if (wizard || modal != Over.None || voiceBusy != null || voiceAutoVersion != null) return;
            if (sessionVersion != null || job != null || deleting != null || updating || Session.IsRunning() || SaveSwap.GameRunning()) return;
            List<KeyValuePair<string, bool>> need = new List<KeyValuePair<string, bool>>();
            foreach (BuildInfo b in builds)
            {
                GameVersion v = Catalog.Find(b.Version);
                if (v == null || IsInstalled(v) || !Builds.InBuildsFolder(b.Dir)) continue;
                need.Add(new KeyValuePair<string, bool>(v.Name, VoiceNeeded(v)));
            }
            fixOfferDone = true;
            List<string> offer = FixOffer.Pick(need, settings);
            if (offer.Count == 0) return;
            fixQueue = offer;
            FixQueueNext();
        }

        void FixQueueNext()
        {
            while (fixQueue.Count > 0)
            {
                string name = fixQueue[0];
                fixQueue.RemoveAt(0);
                GameVersion v = Catalog.Find(name);
                if (v == null || !VoiceNeeded(v)) continue;
                StartFix(v, FixOp.Voice, false);
                if (voiceBusy == null) fixQueue.Clear();   // refused (a game started meanwhile): the rest waits for the next run
                return;
            }
        }

        VoiceInfo VoiceOf(GameVersion v)
        {
            VoiceInfo vi;
            return v != null && voices.TryGetValue(v.Name, out vi) ? vi : null;
        }

        ProfileInfo ProfileOf(GameVersion v)
        {
            ProfileInfo p;
            return v != null && profiles.TryGetValue(v.Name, out p) ? p : null;
        }

        bool VoiceNeeded(GameVersion v) { VoiceInfo vi = VoiceOf(v); return vi != null && vi.State == VoiceState.Original; }
        bool ProfileNeeded(GameVersion v) { ProfileInfo p = ProfileOf(v); return p != null && p.State == ProfileState.Original; }

        /// <summary>Why the files of v can't be changed now, or null.</summary>
        string VoiceBlocked(GameVersion v)
        {
            if (sessionVersion != null || Session.IsRunning()) return "Сейчас идёт игра: файлы версии можно менять после неё.";
            if (SaveSwap.GameRunning()) return "Phasmophobia запущена: закройте её, потом меняйте файлы версии.";
            if (job != null && job.Version == v.Name) return "Версия ещё качается.";
            if (deleting != null) return "Сейчас удаляется версия: подождите, пока закончится.";
            if (updating) return "Идёт обновление программы.";
            return null;
        }

        const string UnityWindowNote = "При каждом запуске игра покажет окно «Failed to connect to Unity Gaming Services… invalid environment name». " +
                                       "Нажмите «Принять» — дальше всё работает.";

        string FixQuestion(GameVersion v, FixOp op)
        {
            switch (op)
            {
                case FixOp.Voice:
                    int n = VoiceOf(v).FilesToFix().Count;
                    string files = n == 1 ? "1 файл" : n + (n < 5 ? " файла" : " файлов");
                    return "Сервер голоса Kinetic для " + v.Name + " отключён: игра каждые полторы секунды пытается к нему подключиться и подвисает. " +
                           "Программа переключит голос на свой сервер.\n\nМеняет " + files + " этой версии, оригиналы остаются, вернуть можно кнопкой «Вернуть как было». " +
                           "Голос слышен между теми, у кого версия починена так же.";
                case FixOp.VoiceRevert:
                    return "Вернуть файлы голоса версии " + v.Name + " как было?\n\nГолос снова пойдёт на сервер Kinetic, а он отключён: в онлайне вернутся подвисания раз в полторы секунды.";
                case FixOp.Profile:
                    return "В " + v.Name + " игра берёт уровень и престиж из облака Kinetic поверх сейва программы. Престиж выше 20 эта версия не знает: " +
                           "у игроков в комнате не грузятся тип призрака и экран итогов. Программа отключит облако Kinetic в этой версии, профиль будет из сейва.\n\n" +
                           "Меняет 1 файл этой версии, оригинал остаётся, вернуть можно кнопкой «Вернуть как было».\n\n" + UnityWindowNote;
                default:
                    return "Вернуть облако Kinetic в " + v.Name + "?\n\nИгра снова возьмёт уровень и престиж из облака поверх сейва, и с престижем выше 20 онлайн опять сломается.";
            }
        }

        void StartFix(GameVersion v, FixOp op, bool ask)
        {
            if (readOnly || v == null || voiceBusy != null) return;
            BuildInfo b = BuildFor(v);
            if (b == null) return;
            string why = VoiceBlocked(v);
            if (why != null) { if (ask) Ask.Info(this, why); return; }
            if (ask)
            {
                string button = op == FixOp.Voice ? "Починить голос" : op == FixOp.Profile ? "Отключить облако Kinetic" : "Вернуть как было";
                if (Ask.Show(this, FixQuestion(v, op), button, "Отмена") != 0) return;
            }
            if (doneVersion == v.Name) doneVersion = null;   // the card with the rows shows the progress instead of the after-game line
            voiceBusy = v.Name;
            busyOp = op;
            voiceDone = 0;
            voiceTotal = 0;
            Invalidate();
            string dir = b.Dir, name = v.Name;
            bool doVoice = op == FixOp.Voice || op == FixOp.Auto && VoiceNeeded(v), doProfile = op == FixOp.Profile;
            Func<string> blocked = delegate { return Session.IsRunning() ? "Сейчас идёт игра: файлы версии можно менять после неё." : SaveSwap.GameRunning() ? "Phasmophobia запущена." : null; };
            Action<int, int> progress = delegate (int done, int total)
            {
                try { BeginInvoke(new MethodInvoker(delegate { voiceDone = done; voiceTotal = total; Invalidate(); })); }
                catch (InvalidOperationException) { }
            };
            Thread t = new Thread(delegate ()
            {
                List<string> errors = new List<string>(), done = new List<string>();
                Action<string, Action> step = delegate (string what, Action a)
                {
                    try { a(); done.Add(what); }
                    catch (InvalidOperationException ex) { errors.Add(what + ": " + ex.Message); }
                    catch (Exception ex) { errors.Add(what + ": " + ex.Message); Log.Write(what + " " + name + ": " + ex); }
                };
                if (op == FixOp.VoiceRevert) step("голос", delegate { VoiceFix.Revert(dir, blocked, progress); });
                if (op == FixOp.ProfileRevert) step("профиль", delegate { ProfileFix.Revert(dir, blocked, progress); });
                if (doVoice) step("голос", delegate { VoiceFix.Fix(dir, blocked, progress); });
                if (doProfile) step("профиль", delegate { ProfileFix.Fix(dir, blocked, progress); });
                VoiceInfo vAfter = null;
                ProfileInfo pAfter = null;
                try { vAfter = VoiceFix.Detect(dir); pAfter = ProfileFix.Detect(dir); }
                catch (Exception ex) { Log.Write("Файлы версии " + name + ": " + ex.Message); }
                try
                {
                    BeginInvoke(new MethodInvoker(delegate
                    {
                        voiceBusy = null;
                        if (vAfter != null) voices[name] = vAfter;
                        if (pAfter != null) profiles[name] = pAfter;
                        bool revert = op == FixOp.VoiceRevert || op == FixOp.ProfileRevert;
                        if (op == FixOp.VoiceRevert && errors.Count == 0) { FixOffer.Decline(settings, new List<string> { name }); SaveSettings(); }   // reverted by hand: don't fix it again by itself
                        if (errors.Count > 0) ShowNotice("Не получилось (" + name + "): " + string.Join("; ", errors.ToArray()), true);
                        else if (revert) ShowNotice("Файлы " + name + " снова как были.", false);
                        else if (done.Count > 0)
                        {
                            List<string> s = new List<string>();
                            if (done.Contains("голос")) s.Add("голос идёт через сервер лаунчера");
                            if (done.Contains("профиль")) s.Add("профиль берётся из сейва программы (при запуске нажмите «Принять» в окне об ошибке Unity)");
                            ShowNotice(name + ": " + string.Join(", ", s.ToArray()) + ". Оригиналы файлов лежат рядом, вернуть можно на карточке.", false);
                        }
                        Invalidate();
                        if (errors.Count > 0) fixQueue.Clear();
                        else FixQueueNext();
                    }));
                }
                catch (InvalidOperationException) { }
            });
            t.IsBackground = true;
            t.Start();
        }

        /// <summary>A row of the card about a fix: name, state, and a button (or a link) right after the text.</summary>
        sealed class FixRow
        {
            public string Name, Text, Id, Action;
            public bool Warn, AsLink;
            public System.Action Click;
            public float H { get { return Action != null && !AsLink ? 30 : 22; } }
        }

        /// <summary>«Голос» and «Профиль» rows of a downloaded version (none for what it doesn't have).</summary>
        List<FixRow> FixRows(GameVersion v)
        {
            List<FixRow> rows = new List<FixRow>();
            bool can = sessionVersion == null && voiceBusy == null && deleting != v.Name && !cloudBusy;
            bool busy = voiceBusy != null && voiceBusy == v.Name;
            string count = voiceTotal > 1 ? " " + Math.Min(voiceDone + 1, voiceTotal) + " из " + voiceTotal : "";
            GameVersion fv = v;

            VoiceInfo vi = VoiceOf(v);
            if (vi != null && vi.State != VoiceState.None)
            {
                FixRow r = new FixRow { Name = "Голос", Id = "voice" };
                bool mine = busy && (busyOp == FixOp.Voice || busyOp == FixOp.VoiceRevert || busyOp == FixOp.Auto && vi.State == VoiceState.Original);
                if (mine) r.Text = (busyOp == FixOp.VoiceRevert ? "возвращаю файлы…" : "исправляю файлы…") + count;
                else if (vi.State == VoiceState.Original)
                {
                    r.Text = "сервер Kinetic отключён, из-за этого лаги";
                    r.Warn = true;
                    r.Action = "Починить голос";
                    r.Click = delegate { StartFix(fv, FixOp.Voice, true); };
                }
                else if (vi.State == VoiceState.Fixed)
                {
                    r.Text = "через сервер лаунчера";
                    if (can) { r.Action = "Вернуть как было"; r.AsLink = true; r.Click = delegate { StartFix(fv, FixOp.VoiceRevert, true); }; }
                }
                else r.Text = "эта версия устроена иначе, не трогаю";
                rows.Add(r);
            }

            ProfileInfo pi = ProfileOf(v);
            if (pi != null && pi.State != ProfileState.None)
            {
                FixRow r = new FixRow { Name = "Профиль", Id = "profile" };
                bool mine = busy && (busyOp == FixOp.Profile || busyOp == FixOp.ProfileRevert);
                if (mine) r.Text = busyOp == FixOp.ProfileRevert ? "возвращаю файл…" : "меняю файл…";
                else if (pi.State == ProfileState.Original)
                {
                    r.Text = "из облака Kinetic поверх сейва";
                    r.Warn = true;
                    r.Action = "Отключить облако Kinetic";
                    r.Click = delegate { StartFix(fv, FixOp.Profile, true); };
                }
                else if (pi.State == ProfileState.Fixed)
                {
                    r.Text = "из сейва программы · окно Unity при запуске: «Принять»";
                    if (can) { r.Action = "Вернуть как было"; r.AsLink = true; r.Click = delegate { StartFix(fv, FixOp.ProfileRevert, true); }; }
                }
                else r.Text = "эта версия устроена иначе, не трогаю";
                rows.Add(r);
            }
            foreach (FixRow r in rows)
                if (r.Action != null && !r.AsLink && !can) r.Click = null;   // shown, disabled
            return rows;
        }

        float PaintFixRow(Canvas c, FixRow r, float x, float y, float w)
        {
            Font ff = Th.F(Face.Body, 14, 400);
            float cy = y + r.H / 2 - 1;
            Label(c, r.Name, Th.Text3, x, cy);
            float aw = r.Action == null ? 0 : (r.AsLink ? LinkW(c, r.Action) : BtnW(c, r.Action, 28, Ico.None)) + 14;
            float tw = Math.Min(c.W(r.Text, ff), w - 96 - aw);
            c.Fit(r.Text, ff, r.Warn ? Th.Warn : Th.Text, x + 96, cy, tw);
            float ax = x + 96 + tw + 14;
            if (r.Action == null) return r.H;
            if (r.AsLink) Link(c, r.Id + ":revert", ax, cy, r.Action, r.Click);
            else BtnLeft(c, r.Id + ":fix", ax, y + 1, 28, r.Action, r.Click != null ? Kind.Ghost : Kind.Disabled, Ico.None, r.Click);
            return r.H;
        }

        /// <summary>After a game whose log says Kinetic's voice server is gone: «Починить голос» as a link under the line above the card.</summary>
        bool VoiceLinkAfterGame(GameVersion v)
        {
            SessionRecord r = readOnly ? previewRecord : doneRecord;
            string voice;
            return v != null && doneVersion == v.Name && r != null && r.Version == v.Name && r.Extra.TryGetValue("voice", out voice) && voice == "archived"
                && VoiceNeeded(v) && voiceBusy == null && sessionVersion == null;
        }

        void StartVoice(GameVersion v, bool revert, bool ask) { StartFix(v, revert ? FixOp.VoiceRevert : FixOp.Voice, ask); }

        /// <summary>Preview (screenshots): made-up voice and profile states for the version.</summary>
        void PreviewVoice(string version, VoiceState state, bool busy, ProfileState profile = ProfileState.None)
        {
            VoiceInfo vi = new VoiceInfo();
            vi.State = state;
            vi.Why = "объектов ServerSettings: 2";
            foreach (string f in new[] { "resources.assets", "level1", "level13" })
            {
                VoicePlace p = new VoicePlace();
                p.File = f;
                p.AppId = f == "resources.assets";
                p.Fixed = state == VoiceState.Fixed;
                vi.Places.Add(p);
            }
            voices[version] = vi;
            ProfileInfo pi = new ProfileInfo();
            pi.State = profile;
            profiles[version] = pi;
            if (busy) { voiceBusy = version; busyOp = FixOp.Voice; voiceDone = 1; voiceTotal = 3; }
        }
    }
}
