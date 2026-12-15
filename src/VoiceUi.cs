using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace PhasmoLauncher
{
    /// <summary>The «Голос» row of the card, «Починить голос» / «Вернуть как было», the settings checkbox and the fix after a download.</summary>
    public partial class MainForm
    {
        Dictionary<string, VoiceInfo> voices = new Dictionary<string, VoiceInfo>(StringComparer.OrdinalIgnoreCase);
        string voiceBusy;            // version whose files are being changed now
        bool voiceReverting;
        int voiceDone, voiceTotal;
        string voiceAutoVersion;     // downloaded just now: fix it once the scan has looked at it

        /// <summary>«Чинить голос сразу после скачивания», on by default (owner's decision 15.12.2026).</summary>
        bool VoiceAutoWanted { get { return settings.Get("settings", "voiceFix", "1") != "0"; } }

        void ToggleVoiceAuto() { Flip("voiceFix", VoiceAutoWanted); }

        /// <summary>In the scan thread: interrupted fixes are finished (when no game runs), then each build is looked at (cached).</summary>
        Dictionary<string, VoiceInfo> VoiceAll(List<BuildInfo> list)
        {
            Dictionary<string, VoiceInfo> r = new Dictionary<string, VoiceInfo>(StringComparer.OrdinalIgnoreCase);
            if (readOnly) return r;
            bool idle = !Session.IsRunning();
            foreach (BuildInfo b in list)
            {
                try
                {
                    if (idle) VoiceFix.Recover(b.Dir);
                    r[b.Version] = VoiceFix.Detect(b.Dir);
                }
                catch (Exception ex) { Log.Write("Голос " + b.Version + ": " + ex.Message); }
            }
            return r;
        }

        /// <summary>After a scan: the version downloaded just now gets its voice fixed without a question, if the checkbox is on.</summary>
        void VoiceAfterScan()
        {
            if (voiceAutoVersion == null) return;
            VoiceInfo vi;
            GameVersion v = Catalog.Find(voiceAutoVersion);
            if (!voices.TryGetValue(voiceAutoVersion, out vi)) return;
            voiceAutoVersion = null;
            if (v != null && vi.State == VoiceState.Original && VoiceAutoWanted) StartVoice(v, false, false);
        }

        VoiceInfo VoiceOf(GameVersion v)
        {
            VoiceInfo vi;
            return v != null && voices.TryGetValue(v.Name, out vi) ? vi : null;
        }

        /// <summary>Why the files of v can't be changed now, or null.</summary>
        string VoiceBlocked(GameVersion v)
        {
            if (sessionVersion != null || Session.IsRunning()) return "Сейчас идёт игра: голос можно починить после неё.";
            if (SaveSwap.GameRunning()) return "Phasmophobia запущена: закройте её, потом чините голос.";
            if (job != null && job.Version == v.Name) return "Версия ещё качается.";
            if (deleting != null) return "Сейчас удаляется версия: подождите, пока закончится.";
            if (updating) return "Идёт обновление программы.";
            return null;
        }

        void StartVoice(GameVersion v, bool revert, bool ask)
        {
            if (readOnly || v == null || voiceBusy != null) return;
            BuildInfo b = BuildFor(v);
            VoiceInfo vi = VoiceOf(v);
            if (b == null || vi == null) return;
            string why = VoiceBlocked(v);
            if (why != null) { if (ask) Ask.Info(this, why); return; }
            if (ask)
            {
                int n = revert ? vi.Files().Count : vi.FilesToFix().Count;
                string files = n == 1 ? "1 файл" : n + (n < 5 ? " файла" : " файлов");
                string text = revert
                    ? "Вернуть файлы версии " + v.Name + " как было?\n\nГолос снова пойдёт на сервер Kinetic, а он отключён: в онлайне вернутся подвисания раз в полторы секунды."
                    : "Сервер голоса Kinetic для " + v.Name + " отключён: игра каждые полторы секунды пытается к нему подключиться и подвисает. " +
                      "Программа переключит голос на свой сервер.\n\nМеняет " + files + " этой версии, оригиналы остаются, вернуть можно кнопкой «Вернуть как было». " +
                      "Голос слышен между теми, у кого версия починена так же.";
                if (Ask.Show(this, text, revert ? "Вернуть как было" : "Починить голос", "Отмена") != 0) return;
            }
            if (doneVersion == v.Name) doneVersion = null;   // the card with the «Голос» row shows the progress instead of the after-game line
            voiceBusy = v.Name;
            voiceReverting = revert;
            voiceDone = 0;
            voiceTotal = 0;
            Invalidate();
            string dir = b.Dir, name = v.Name;
            Func<string> blocked = delegate { return Session.IsRunning() ? "Сейчас идёт игра: голос можно починить после неё." : SaveSwap.GameRunning() ? "Phasmophobia запущена." : null; };
            Action<int, int> progress = delegate (int done, int total)
            {
                try { BeginInvoke(new MethodInvoker(delegate { voiceDone = done; voiceTotal = total; Invalidate(); })); }
                catch (InvalidOperationException) { }
            };
            Thread t = new Thread(delegate ()
            {
                VoiceInfo after = null;
                string error = null;
                try { after = revert ? VoiceFix.Revert(dir, blocked, progress) : VoiceFix.Fix(dir, blocked, progress); }
                catch (InvalidOperationException ex) { error = ex.Message; }
                catch (Exception ex) { error = ex.Message; Log.Write("Голос " + name + ": " + ex); }
                if (after == null)
                {
                    try { after = VoiceFix.Detect(dir); }
                    catch (Exception) { }
                }
                try
                {
                    BeginInvoke(new MethodInvoker(delegate
                    {
                        voiceBusy = null;
                        if (after != null) voices[name] = after;
                        if (error != null) ShowNotice((revert ? "Вернуть файлы " : "Починить голос в ") + name + " не получилось: " + error, true);
                        else if (after != null && after.State == VoiceState.Fixed) ShowNotice("Голос в " + name + " идёт через сервер лаунчера. Оригиналы файлов лежат рядом, вернуть можно на карточке.", false);
                        else if (revert) ShowNotice("Файлы " + name + " снова как были.", false);
                        Invalidate();
                    }));
                }
                catch (InvalidOperationException) { }
            });
            t.IsBackground = true;
            t.Start();
        }

        /// <summary>
        /// The «Голос» row under the card facts: state, then «Починить голос» or «Вернуть как было».
        /// Returns the height used (0: no row, the version has no Photon Voice).
        /// </summary>
        float PaintVoiceRow(Canvas c, GameVersion v, float x, float y, float w)
        {
            VoiceInfo vi = VoiceOf(v);
            bool busy = voiceBusy != null && voiceBusy == v.Name;
            if (vi == null || vi.State == VoiceState.None) return 0;
            string text;
            switch (vi.State)
            {
                case VoiceState.Original: text = "сервер Kinetic отключён, из-за этого лаги"; break;
                case VoiceState.Fixed: text = "через сервер лаунчера"; break;
                default: text = "эта версия устроена иначе, не трогаю"; break;
            }
            if (busy)
                text = (voiceReverting ? "возвращаю файлы…" : "исправляю файлы…") +
                       (voiceTotal > 0 ? " " + Math.Min(voiceDone + 1, voiceTotal) + " из " + voiceTotal : "");
            Font ff = Th.F(Face.Body, 14, 400);
            Label(c, "Голос", Th.Text3, x, y + 10);
            c.Fit(text, ff, vi.State == VoiceState.Original && !busy ? Th.Warn : Th.Text, x + 96, y + 10, w - 96);
            float h = 22;
            if (busy) return h;
            GameVersion fv = v;
            bool can = sessionVersion == null && voiceBusy == null && deleting != v.Name && !cloudBusy;
            if (vi.State == VoiceState.Original)
            {
                BtnLeft(c, "voice:fix", x + 96, y + h + 4, 36, "Починить голос", can ? Kind.Ghost : Kind.Disabled, Ico.None, delegate { StartVoice(fv, false, true); });
                h += 4 + 36;
            }
            else if (vi.State == VoiceState.Fixed && can)
            {
                Link(c, "voice:revert", x + 96, y + h + 11, "Вернуть как было", delegate { StartVoice(fv, true, true); });
                h += 22;
            }
            return h;
        }

        /// <summary>After a game whose log says Kinetic's voice server is gone: «Починить голос» as a link under the line above the card.</summary>
        bool VoiceLinkAfterGame(GameVersion v)
        {
            SessionRecord r = readOnly ? previewRecord : doneRecord;
            VoiceInfo vi = VoiceOf(v);
            string voice;
            return v != null && doneVersion == v.Name && r != null && r.Version == v.Name && r.Extra.TryGetValue("voice", out voice) && voice == "archived"
                && vi != null && vi.State == VoiceState.Original && voiceBusy == null && sessionVersion == null;
        }

        /// <summary>Preview (screenshots): a made-up voice state for the version.</summary>
        void PreviewVoice(string version, VoiceState state, bool busy)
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
            if (busy) { voiceBusy = version; voiceReverting = false; voiceDone = 1; voiceTotal = 3; }
        }
    }
}
