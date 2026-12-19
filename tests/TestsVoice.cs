using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using PhasmoLauncher;

/// <summary>
/// «Починить голос»: the SerializedFile reader on synthetic files the test writes itself (formats 21 and 22, with and without
/// typetree), finding the places, the fix and the revert with an interruption at every point, hard links, refusals.
/// Game files never go into the repository; a real build is only read, with --voice-source.
/// </summary>
static partial class Tests
{
    static string voiceSource;   // --voice-source <build or Phasmophobia_Data folder>: read-only check of a real build

    const string KineticVoice = "ba74ed69-8973-4bc2-a3a6-f83d9d1e0f3c";
    const string RealtimeId = "11111111-2222-4333-8444-555555555555";

    static void RunVoiceTests()
    {
        Run("Голос: читатель SerializedFile, форматы 21 и 22, typetree есть и нет", TestUnityReader);
        Run("Голос: поиск мест по именам классов, кэш в build.ini, не Photon Voice", TestVoiceDetect);
        Run("Голос: «устроено иначе» ничего не меняет", TestVoiceUnknown);
        Run("Голос: правка через копию, жёсткая ссылка цела, повтор ничего не делает, откат байт в байт", TestVoiceFixRevert);
        Run("Голос: обрыв в каждой точке правки и отката", TestVoiceCrash);
        Run("Голос: нет места, идёт игра, не папка программы, починка занята", TestVoiceRefusals);
        Run("Голос: лог игры, одинаковые файлы не трогают оригиналы", TestVoiceLogAndDedup);
        Run("Вопрос «починить найденные версии»: один раз, отказ запоминается, после правки не нужен", TestFixOffer);
        Run("Вопрос «починить найденные версии» в настоящем окне: один раз, Esc запоминается, Enter чинит", TestFixOfferWindow);
        if (voiceSource != null) Run("Голос на настоящей сборке (только чтение): " + voiceSource, TestVoiceReal);
    }

    // ------------------------------------------------------------ a tiny SerializedFile writer

    sealed class SynthObj
    {
        public long PathId;
        public int Type;        // index into the types
        public byte[] Data;
        public long At;         // absolute offset, filled by the writer
    }

    /// <summary>types: {classId, scriptIndex}; scripts: {fileIndex, pathId}.</summary>
    static byte[] SerializedFile(int format, bool typeTree, int[][] types, List<SynthObj> objs, long[][] scripts, string[] externals)
    {
        int head = format >= 22 ? 48 : 20;
        MemoryStream ms = new MemoryStream();
        BinaryWriter w = new BinaryWriter(ms);
        w.Write(new byte[head]);
        w.Write(Encoding.ASCII.GetBytes("2022.3.5f1\0"));
        w.Write(19);
        w.Write((byte)(typeTree ? 1 : 0));
        w.Write(types.Length);
        foreach (int[] t in types)
        {
            w.Write(t[0]);
            w.Write((byte)0);
            w.Write((short)t[1]);
            if (t[0] == UnityFile.ClassMonoBehaviour) w.Write(new byte[16]);
            w.Write(new byte[16]);
            if (typeTree)
            {
                w.Write(2);                     // nodes
                w.Write(7);                     // string buffer
                w.Write(new byte[2 * (format >= 19 ? 32 : 24)]);
                w.Write(Encoding.ASCII.GetBytes("Base\0m_"));
                if (format >= 21) { w.Write(1); w.Write(5); }   // one type dependency
            }
        }
        w.Write(objs.Count);
        List<long> startFields = new List<long>();
        foreach (SynthObj o in objs)
        {
            while (ms.Position % 4 != 0) w.Write((byte)0);
            w.Write(o.PathId);
            startFields.Add(ms.Position);
            if (format >= 22) w.Write(0L); else w.Write(0);
            w.Write(o.Data.Length);
            w.Write(o.Type);
        }
        w.Write(scripts.Length);
        foreach (long[] s in scripts)
        {
            w.Write((int)s[0]);
            while (ms.Position % 4 != 0) w.Write((byte)0);
            w.Write(s[1]);
        }
        w.Write(externals.Length);
        foreach (string e in externals)
        {
            w.Write((byte)0);
            w.Write(new byte[16]);
            w.Write(0);
            w.Write(Encoding.UTF8.GetBytes(e + "\0"));
        }
        if (format >= 20) w.Write(0);   // ref types
        w.Write((byte)0);               // user information
        long metaEnd = ms.Position;
        while (ms.Position % 16 != 0 || ms.Position < metaEnd + 16) w.Write((byte)0);
        long dataOffset = ms.Position;
        for (int i = 0; i < objs.Count; i++)
        {
            while (ms.Position % 8 != 0) w.Write((byte)0);
            objs[i].At = ms.Position;
            long rel = ms.Position - dataOffset;
            w.Write(objs[i].Data);
            long back = ms.Position;
            ms.Position = startFields[i];
            if (format >= 22) w.Write(rel); else w.Write((uint)rel);
            ms.Position = back;
        }
        long size = ms.Length;
        ms.Position = 0;
        byte[] h = new byte[head];
        if (format >= 22)
        {
            PutBE(h, 8, format);
            PutBE(h, 20, (uint)(metaEnd - head));
            PutBE64(h, 24, size);
            PutBE64(h, 32, dataOffset);
        }
        else
        {
            PutBE(h, 0, (uint)(metaEnd - head));
            PutBE(h, 4, (uint)size);
            PutBE(h, 8, format);
            PutBE(h, 12, (uint)dataOffset);
        }
        w.Write(h);
        return ms.ToArray();
    }

    static void PutBE(byte[] b, int p, long v) { b[p] = (byte)(v >> 24); b[p + 1] = (byte)(v >> 16); b[p + 2] = (byte)(v >> 8); b[p + 3] = (byte)v; }
    static void PutBE64(byte[] b, int p, long v) { PutBE(b, p, v >> 32); PutBE(b, p + 4, v & 0xffffffffL); }

    /// <summary>Object fields in Unity's layout: strings are int32 length + bytes, aligned to 4.</summary>
    sealed class Fields
    {
        readonly MemoryStream ms = new MemoryStream();
        public int Pos { get { return (int)ms.Length; } }
        public Fields I(int v) { ms.Write(BitConverter.GetBytes(v), 0, 4); return this; }
        public Fields L(long v) { ms.Write(BitConverter.GetBytes(v), 0, 8); return this; }
        public Fields Raw(byte[] b) { ms.Write(b, 0, b.Length); return this; }
        public Fields S(string s)
        {
            byte[] b = Encoding.UTF8.GetBytes(s);
            I(b.Length);
            Raw(b);
            while (ms.Length % 4 != 0) ms.WriteByte(0);
            return this;
        }
        /// <summary>MonoBehaviour header: m_GameObject, m_Enabled, m_Script, m_Name.</summary>
        public Fields Behaviour(int scriptFile, long scriptId, string name)
        {
            return I(0).L(7).I(1).I(scriptFile).L(scriptId).S(name);
        }
        public byte[] Bytes { get { return ms.ToArray(); } }
    }

    static byte[] MonoScript(string ns, string cls)
    {
        return new Fields().S(cls).I(0).Raw(new byte[16]).S(cls).S(ns).S("Assembly-CSharp.dll").Bytes;
    }

    sealed class VoiceBuild
    {
        public string Dir, Data;
        public long AppIdAt;                              // where the voice AppId bytes are in resources.assets
        public List<KeyValuePair<string, long>> Auth = new List<KeyValuePair<string, long>>();   // file, offset of usePunAuthValues
        public Dictionary<string, byte[]> Original = new Dictionary<string, byte[]>();
        public Dictionary<string, byte[]> Fixed = new Dictionary<string, byte[]>();
    }

    /// <summary>
    /// A build shaped like 0.9.3.1: MonoScripts in globalgamemanagers.assets, ServerSettings in resources.assets,
    /// PunVoiceClient in level1 and level13, other objects around them. Expected fixed bytes are made here, independently of VoiceFix.
    /// </summary>
    static VoiceBuild MakeVoiceBuild(string name, int format, bool typeTree, string voiceAppId = KineticVoice, bool twoSettings = false,
                                     bool authInCode = true, bool voiceInCode = true)
    {
        VoiceBuild vb = new VoiceBuild();
        vb.Dir = Path.Combine(work, "voice\\" + name + "\\PhasmoLauncher\\builds\\0.9.3.1");
        if (Directory.Exists(Path.Combine(work, "voice\\" + name))) Directory.Delete(Path.Combine(work, "voice\\" + name), true);
        vb.Data = Path.Combine(vb.Dir, "Phasmophobia_Data");
        Directory.CreateDirectory(Path.Combine(vb.Data, "il2cpp_data\\Metadata"));
        File.WriteAllText(Path.Combine(vb.Dir, "Phasmophobia.exe"), "stub");
        File.WriteAllText(Path.Combine(vb.Data, "il2cpp_data\\Metadata\\global-metadata.dat"),
            "junk\0" + (voiceInCode ? "PunVoiceClient\0" : "") + (authInCode ? "usePunAuthValues\0" : "") + "AutoConnectAndJoin\0");
        int[][] scriptType = { new[] { UnityFile.ClassMonoScript, -1 } };

        // globalgamemanagers.assets: three MonoScripts
        List<SynthObj> g = new List<SynthObj>
        {
            new SynthObj { PathId = 9, Type = 0, Data = MonoScript("Photon.Realtime", "LoadBalancingClient") },
            new SynthObj { PathId = 10, Type = 0, Data = MonoScript("Photon.Voice.PUN", "PunVoiceClient") },
            new SynthObj { PathId = 11, Type = 0, Data = MonoScript("Photon.Pun", "ServerSettings") },
        };
        Put(vb, "globalgamemanagers.assets", SerializedFile(format, typeTree, scriptType, g, new long[0][], new string[0]));

        // resources.assets: PhotonServerSettings and a texture
        Fields s = new Fields().Behaviour(2, 11, "PhotonServerSettings").S(RealtimeId).S("").S("");
        int voiceRel = s.Pos + 4;
        s.S(voiceAppId).S("0.9.2.0 - Main").I(1).S("").S("").I(5058).S("").I(0).I(1).I(0).I(0).I(1).S("eu").I(0).I(0).I(1).I(0).I(0);
        List<SynthObj> r = new List<SynthObj>
        {
            new SynthObj { PathId = 3, Type = 1, Data = new byte[300] },
            new SynthObj { PathId = 5, Type = 0, Data = s.Bytes },
        };
        if (twoSettings) r.Add(new SynthObj { PathId = 6, Type = 0, Data = s.Bytes });
        Put(vb, "resources.assets", SerializedFile(format, typeTree, new[] { new[] { 114, 0 }, new[] { 28, -1 } }, r,
            new[] { new long[] { 2, 11 } }, new[] { "library/unity default resources", "globalgamemanagers.assets" }));
        vb.AppIdAt = r[1].At + voiceRel;

        // level1 and level13: PunVoiceClient among other behaviours (an unrelated one also ends with 1,1,1,1)
        foreach (string level in new[] { "level1", "level13" })
        {
            byte[] voice = new Fields().Behaviour(1, 10, "").I(0).L(42).I(1).I(1).I(1).I(1).Bytes;
            byte[] other = new Fields().Behaviour(1, 9, "").I(1).I(1).I(1).I(1).Bytes;
            List<SynthObj> l = new List<SynthObj>
            {
                new SynthObj { PathId = 1, Type = 2, Data = new byte[64] },
                new SynthObj { PathId = 100, Type = 1, Data = other },
                new SynthObj { PathId = 101, Type = 0, Data = voice },
            };
            Put(vb, level, SerializedFile(format, typeTree, new[] { new[] { 114, 0 }, new[] { 114, 1 }, new[] { 1, -1 } }, l,
                new[] { new long[] { 1, 10 }, new long[] { 1, 9 } }, new[] { "globalgamemanagers.assets" }));
            vb.Auth.Add(new KeyValuePair<string, long>(level, l[2].At + voice.Length - 4));
        }
        // a level and shared assets without voice
        Put(vb, "level2", SerializedFile(format, typeTree, new[] { new[] { 114, 0 } },
            new List<SynthObj> { new SynthObj { PathId = 1, Type = 0, Data = new Fields().Behaviour(1, 9, "x").I(1).Bytes } },
            new[] { new long[] { 1, 9 } }, new[] { "globalgamemanagers.assets" }));
        Put(vb, "sharedassets0.assets", SerializedFile(format, typeTree, new[] { new[] { 28, -1 } },
            new List<SynthObj> { new SynthObj { PathId = 1, Type = 0, Data = new byte[100] } }, new long[0][], new string[0]));

        foreach (KeyValuePair<string, byte[]> f in vb.Original) vb.Fixed[f.Key] = (byte[])f.Value.Clone();
        Encoding.ASCII.GetBytes(VoiceFix.OurAppId).CopyTo(vb.Fixed["resources.assets"], vb.AppIdAt);
        foreach (KeyValuePair<string, long> a in vb.Auth) new byte[4].CopyTo(vb.Fixed[a.Key], a.Value);
        return vb;
    }

    static void Put(VoiceBuild vb, string name, byte[] bytes)
    {
        File.WriteAllBytes(Path.Combine(vb.Data, name), bytes);
        vb.Original[name] = bytes;
    }

    static bool SameBytes(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    static readonly string[] VoiceFiles = { "resources.assets", "level1", "level13" };

    /// <summary>Every file is wholly original or wholly fixed; no copies, leftovers or journal.</summary>
    static void CheckWhole(VoiceBuild vb, string what)
    {
        foreach (string f in VoiceFiles)
        {
            byte[] now = File.ReadAllBytes(Path.Combine(vb.Data, f));
            Check(SameBytes(now, vb.Original[f]) || SameBytes(now, vb.Fixed[f]), what + ": " + f + " целиком исходный или целиком исправленный");
            Check(!File.Exists(Path.Combine(vb.Data, f + VoiceFix.TmpSuffix)) && !File.Exists(Path.Combine(vb.Data, f + VoiceFix.DelSuffix)), what + ": нет " + f + ".voice-tmp/.voice-del");
            if (SameBytes(now, vb.Fixed[f]))
                Check(SameBytes(File.ReadAllBytes(Path.Combine(vb.Data, f + VoiceFix.OrigSuffix)), vb.Original[f]), what + ": у исправленного " + f + " оригинал рядом");
        }
        Check(!File.Exists(Path.Combine(vb.Dir, VoiceFix.JournalName)), what + ": журнал убран");
    }

    static void CheckAll(VoiceBuild vb, bool fixedState, string what)
    {
        foreach (string f in VoiceFiles)
        {
            Check(SameBytes(File.ReadAllBytes(Path.Combine(vb.Data, f)), fixedState ? vb.Fixed[f] : vb.Original[f]), what + ": " + f + (fixedState ? " исправлен" : " исходный"));
            Check(File.Exists(Path.Combine(vb.Data, f + VoiceFix.OrigSuffix)) == fixedState, what + ": " + f + VoiceFix.OrigSuffix + (fixedState ? " есть" : " нет"));
        }
        foreach (string f in new[] { "globalgamemanagers.assets", "level2", "sharedassets0.assets" })
            Check(SameBytes(File.ReadAllBytes(Path.Combine(vb.Data, f)), vb.Original[f]), what + ": " + f + " не тронут");
    }

    // ------------------------------------------------------------ tests

    static void TestUnityReader()
    {
        foreach (int format in new[] { 21, 22 })
            foreach (bool tt in new[] { false, true })
            {
                VoiceBuild vb = MakeVoiceBuild("reader-" + format + (tt ? "-tt" : ""), format, tt);
                UnityFile u = UnityFile.Open(Path.Combine(vb.Data, "level1"));
                string w = "формат " + format + (tt ? " с typetree" : "");
                Check(u.Format == format && u.TypeTree == tt && u.UnityVersion == "2022.3.5f1", w + ": заголовок");
                Check(u.Objects.Count == 3 && u.Objects[2].PathId == 101 && u.Objects[2].ClassId == 114 && u.Objects[2].ScriptIndex == 0
                      && u.Objects[0].ClassId == 1 && u.Objects[0].ScriptIndex == -1, w + ": таблица объектов");
                Check(u.Scripts.Count == 2 && u.Scripts[0].FileIndex == 1 && u.Scripts[0].PathId == 10 && u.ScriptFile(u.Scripts[0]) == "globalgamemanagers.assets", w + ": скрипты и внешние файлы");
                Check(u.Objects[2].Offset == vb.Auth[0].Value - (u.Objects[2].Size - 4), w + ": смещение объекта");
                byte[] data = u.Read(u.Objects[2]);
                Check(BitConverter.ToInt32(data, data.Length - 4) == 1, w + ": объект читается");
            }
        // damaged files are a FormatException, not a crash
        string bad = Path.Combine(work, "voice\\bad.assets");
        File.WriteAllBytes(bad, new byte[10]);
        bool threw = false;
        try { UnityFile.Open(bad); } catch (FormatException) { threw = true; }
        Check(threw, "короткий файл: FormatException");
        byte[] cut = File.ReadAllBytes(Path.Combine(work, "voice\\reader-22\\PhasmoLauncher\\builds\\0.9.3.1\\Phasmophobia_Data\\level1"));
        Array.Resize(ref cut, cut.Length - 8);
        File.WriteAllBytes(bad, cut);
        threw = false;
        try { UnityFile.Open(bad); } catch (FormatException) { threw = true; }
        Check(threw, "обрезанный файл: FormatException");
    }

    static void TestVoiceDetect()
    {
        foreach (int format in new[] { 21, 22 })
        {
            VoiceBuild vb = MakeVoiceBuild("detect-" + format, format, format == 21);
            VoiceInfo v = VoiceFix.Detect(vb.Dir);
            Check(v.State == VoiceState.Original, format + ": сервер Kinetic: " + VoiceFix.Describe(v));
            Check(v.Places.Count == 3 && v.FilesToFix().Count == 3, format + ": три места в трёх файлах");
            VoicePlace app = v.Places.Find(delegate (VoicePlace p) { return p.AppId; });
            Check(app.File == "resources.assets" && app.Offset == vb.AppIdAt, format + ": AppId найден там, где он лежит");
            foreach (KeyValuePair<string, long> a in vb.Auth)
                Check(v.Places.Exists(delegate (VoicePlace p) { return !p.AppId && p.File == a.Key && p.Offset == a.Value; }), format + ": usePunAuthValues в " + a.Key);
            Check(Ini.Load(Path.Combine(vb.Dir, "build.ini")).Get("voice", "state") == "Original", format + ": кэш в build.ini");
        }

        // the cache answers while the files keep size and time: without the code file it still knows
        VoiceBuild c = MakeVoiceBuild("detect-cache", 22, false);
        VoiceFix.Detect(c.Dir);
        string meta = Path.Combine(c.Data, "il2cpp_data\\Metadata\\global-metadata.dat");
        File.Move(meta, meta + ".away");
        Check(VoiceFix.Detect(c.Dir).State == VoiceState.Original, "второй раз ответ из build.ini");
        File.Move(meta + ".away", meta);
        File.SetLastWriteTimeUtc(Path.Combine(c.Data, "level13"), DateTime.UtcNow.AddMinutes(-5));
        File.WriteAllText(meta, "nothing here");
        Check(VoiceFix.Detect(c.Dir).State == VoiceState.None, "файл поменялся: смотрит заново");

        // no PunVoiceClient in the code: another voice (Vivox, Dissonance) — no row
        VoiceBuild n = MakeVoiceBuild("detect-none", 22, false, voiceInCode: false);
        Check(VoiceFix.Detect(n.Dir).State == VoiceState.None, "не Photon Voice: строки нет");
        Check(Ini.Load(Path.Combine(n.Dir, "build.ini")).Get("voice", "tech") == "other", "tech=other");

        // Steam's own install is never looked at
        string steamLike = Path.Combine(work, "voice\\steamapps\\common\\Phasmophobia");
        Directory.CreateDirectory(Path.Combine(steamLike, "Phasmophobia_Data"));
        File.Copy(Path.Combine(n.Data, "globalgamemanagers.assets"), Path.Combine(steamLike, "Phasmophobia_Data\\globalgamemanagers.assets"), true);
        Check(VoiceFix.Detect(steamLike).State == VoiceState.None && !File.Exists(Path.Combine(steamLike, "build.ini")), "установка Steam: ничего не смотрит и не пишет");
    }

    static void TestVoiceUnknown()
    {
        VoiceBuild[] odd =
        {
            MakeVoiceBuild("odd-appid", 22, false, voiceAppId: "aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee"),
            MakeVoiceBuild("odd-two", 22, false, twoSettings: true),
            MakeVoiceBuild("odd-noauth", 22, false, authInCode: false),
        };
        foreach (VoiceBuild vb in odd)
        {
            VoiceInfo v = VoiceFix.Detect(vb.Dir);
            Check(v.State == VoiceState.Unknown && !string.IsNullOrEmpty(v.Why), Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(vb.Dir)))) + ": устроено иначе: " + v.Why);
            bool refused = false;
            try { VoiceFix.Fix(vb.Dir, null, null); }
            catch (InvalidOperationException) { refused = true; }
            Check(refused, "Fix отказывает");
            foreach (string f in vb.Original.Keys)
                Check(SameBytes(File.ReadAllBytes(Path.Combine(vb.Data, f)), vb.Original[f]) && !File.Exists(Path.Combine(vb.Data, f + VoiceFix.OrigSuffix)), "ничего не изменено: " + f);
        }
        // a PunVoiceClient whose last fields are not 0/1
        VoiceBuild w = MakeVoiceBuild("odd-fields", 22, false);
        byte[] l1 = File.ReadAllBytes(Path.Combine(w.Data, "level1"));
        BitConverter.GetBytes(7).CopyTo(l1, w.Auth[0].Value - 4);
        File.WriteAllBytes(Path.Combine(w.Data, "level1"), l1);
        Check(VoiceFix.Scan(w.Data).State == VoiceState.Unknown, "поле не 0/1: устроено иначе");
    }

    static void TestVoiceFixRevert()
    {
        BuildPatch.MutexName = "PhasmoLauncherTest.Voice";
        VoiceBuild vb = MakeVoiceBuild("fix", 22, false);
        // another version on the same drive shares level1 through a hard link (identical files once)
        string twin = Path.Combine(work, "voice\\fix\\PhasmoLauncher\\builds\\0.9.3.0\\Phasmophobia_Data");
        Directory.CreateDirectory(twin);
        Native.HardLink(Path.Combine(twin, "level1"), Path.Combine(vb.Data, "level1"));

        List<string> steps = new List<string>();
        VoiceInfo after = VoiceFix.Fix(vb.Dir, null, delegate (int d, int t) { steps.Add(d + "/" + t); });
        Check(after.State == VoiceState.Fixed, "после правки: сервер лаунчера");
        Check(string.Join(",", steps.ToArray()) == "0/3,1/3,2/3,3/3", "прогресс по файлам: " + string.Join(",", steps.ToArray()));
        CheckAll(vb, true, "правка");
        Check(SameBytes(File.ReadAllBytes(Path.Combine(twin, "level1")), vb.Original["level1"]), "жёсткая ссылка другой версии осталась оригиналом");
        Check(SameFile(Path.Combine(twin, "level1"), Path.Combine(vb.Data, "level1" + VoiceFix.OrigSuffix)), "оригинал — тот же файл на диске (rename, не копия)");
        Check(VoiceFix.Detect(vb.Dir).State == VoiceState.Fixed, "build.ini: исправлено");

        DateTime t1 = File.GetLastWriteTimeUtc(Path.Combine(vb.Data, "level1"));
        Check(VoiceFix.Fix(vb.Dir, null, null).State == VoiceState.Fixed && File.GetLastWriteTimeUtc(Path.Combine(vb.Data, "level1")) == t1, "повторная правка ничего не делает");

        after = VoiceFix.Revert(vb.Dir, null, null);
        Check(after.State == VoiceState.Original, "после отката: сервер Kinetic");
        CheckAll(vb, false, "откат");
        Check(SameFile(Path.Combine(twin, "level1"), Path.Combine(vb.Data, "level1")), "после отката level1 снова тот же файл, что у другой версии");
        bool refused = false;
        try { VoiceFix.Revert(vb.Dir, null, null); }
        catch (InvalidOperationException) { refused = true; }
        Check(refused, "второй откат: нечего возвращать");

        // only part of the places needs a change: the auth fields were already 0 in this version
        VoiceBuild part = MakeVoiceBuild("fix-part", 21, true);
        foreach (KeyValuePair<string, long> a in part.Auth)
        {
            byte[] b = File.ReadAllBytes(Path.Combine(part.Data, a.Key));
            new byte[4].CopyTo(b, a.Value);
            File.WriteAllBytes(Path.Combine(part.Data, a.Key), b);
            part.Original[a.Key] = b;
        }
        Check(VoiceFix.Fix(part.Dir, null, null).State == VoiceState.Fixed, "часть мест уже как надо: правится только AppId");
        Check(File.Exists(Path.Combine(part.Data, "resources.assets" + VoiceFix.OrigSuffix)) && !File.Exists(Path.Combine(part.Data, "level1" + VoiceFix.OrigSuffix)), "тронут только resources.assets");

        // a leftover .orig-voice next to a file to fix: which one is the original is unclear, nothing is done
        VoiceBuild left = MakeVoiceBuild("fix-left", 22, false);
        File.WriteAllText(Path.Combine(left.Data, "level13" + VoiceFix.OrigSuffix), "старое");
        refused = false;
        try { VoiceFix.Fix(left.Dir, null, null); }
        catch (InvalidOperationException) { refused = true; }
        Check(refused && SameBytes(File.ReadAllBytes(Path.Combine(left.Data, "level1")), left.Original["level1"]), "лишний .orig-voice: отказ, ничего не изменено");

        // an .orig-voice that is not the original is not put back
        VoiceBuild fake = MakeVoiceBuild("fix-fake", 22, false);
        VoiceFix.Fix(fake.Dir, null, null);
        File.Copy(Path.Combine(fake.Data, "level1"), Path.Combine(fake.Data, "level1" + VoiceFix.OrigSuffix), true);
        refused = false;
        try { VoiceFix.Revert(fake.Dir, null, null); }
        catch (InvalidOperationException) { refused = true; }
        Check(refused && SameBytes(File.ReadAllBytes(Path.Combine(fake.Data, "level1")), fake.Fixed["level1"]), "подменённый оригинал: откат отказывает");
    }

    static void TestVoiceCrash()
    {
        BuildPatch.MutexName = "PhasmoLauncherTest.Voice";
        List<string> fixPoints = new List<string> { "fix-journal" };
        foreach (string f in new[] { "level1", "level13", "resources.assets" })
            foreach (string s in new[] { "fix-copy:", "fix-verified:", "fix-orig:", "fix-done:" }) fixPoints.Add(s + f);
        int n = 0;
        foreach (string point in fixPoints)
        {
            VoiceBuild vb = MakeVoiceBuild("crash-fix-" + (n++), 22, false);
            string p = point;
            BuildPatch.CrashAt = delegate (string at) { if (at == p) throw new Crash(at); };
            bool crashed = false;
            try { VoiceFix.Fix(vb.Dir, null, null); }
            catch (Crash) { crashed = true; }
            finally { BuildPatch.CrashAt = null; }
            Check(crashed && File.Exists(Path.Combine(vb.Dir, VoiceFix.JournalName)), p + ": обрыв, журнал есть");
            Check(BuildPatch.BeforeLaunch(vb.Dir) == null, p + ": перед запуском доделано");
            CheckWhole(vb, p);
            BuildPatch.Recover(vb.Dir);   // twice: nothing changes
            CheckWhole(vb, p + " (второй раз)");
            Check(VoiceFix.Fix(vb.Dir, null, null).State == VoiceState.Fixed, p + ": правка дальше доходит до конца");
            CheckAll(vb, true, p);
        }
        List<string> revertPoints = new List<string> { "revert-journal" };
        foreach (string f in new[] { "level1", "level13", "resources.assets" })
            foreach (string s in new[] { "revert-del:", "revert-orig:" }) revertPoints.Add(s + f);
        foreach (string point in revertPoints)
        {
            VoiceBuild vb = MakeVoiceBuild("crash-rev-" + (n++), 21, false);
            VoiceFix.Fix(vb.Dir, null, null);
            string p = point;
            BuildPatch.CrashAt = delegate (string at) { if (at == p) throw new Crash(at); };
            bool crashed = false;
            try { VoiceFix.Revert(vb.Dir, null, null); }
            catch (Crash) { crashed = true; }
            finally { BuildPatch.CrashAt = null; }
            Check(crashed, p + ": обрыв");
            BuildPatch.Recover(vb.Dir);
            CheckWhole(vb, p);
            bool left = false;
            foreach (string f in VoiceFiles) if (File.Exists(Path.Combine(vb.Data, f + VoiceFix.OrigSuffix))) left = true;
            if (left) Check(VoiceFix.Revert(vb.Dir, null, null).State == VoiceState.Original, p + ": откат доходит до конца");
            else Check(VoiceFix.Detect(vb.Dir).State == VoiceState.Original, p + ": после обрыва на последнем шаге всё уже как было");
            CheckAll(vb, false, p);
        }
    }

    static void TestVoiceRefusals()
    {
        BuildPatch.MutexName = "PhasmoLauncherTest.Voice";
        VoiceBuild vb = MakeVoiceBuild("refuse", 22, false);
        Func<string, long> free = BuildPatch.FreeSpace;
        BuildPatch.FreeSpace = delegate { return 1000; };
        bool refused = false;
        try { VoiceFix.Fix(vb.Dir, null, null); }
        catch (InvalidOperationException ex) { refused = ex.Message.Contains("места"); }
        finally { BuildPatch.FreeSpace = free; }
        Check(refused, "нет места: отказ");
        CheckAll(vb, false, "нет места");
        Check(!File.Exists(Path.Combine(vb.Dir, VoiceFix.JournalName)), "нет места: журнала нет");

        refused = false;
        try { VoiceFix.Fix(vb.Dir, delegate { return "Сейчас идёт игра."; }, null); }
        catch (InvalidOperationException ex) { refused = ex.Message == "Сейчас идёт игра."; }
        Check(refused, "идёт игра: отказ с причиной");
        CheckAll(vb, false, "идёт игра");

        string outside = Path.Combine(work, "voice\\outside\\0.9.3.1");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "Phasmophobia.exe"), "stub");
        refused = false;
        try { VoiceFix.Fix(outside, null, null); }
        catch (InvalidOperationException) { refused = true; }
        Check(refused, "не папка builds программы: отказ");

        // another fix holds the lock: a launch waits for nothing and says why; Fix refuses
        using (ManualResetEvent taken = new ManualResetEvent(false), release = new ManualResetEvent(false))
        {
            Thread t = new Thread(delegate ()
            {
                using (Mutex m = new Mutex(false, BuildPatch.MutexName))
                {
                    m.WaitOne();
                    taken.Set();
                    release.WaitOne();
                    m.ReleaseMutex();
                }
            });
            t.Start();
            taken.WaitOne();
            try
            {
                Check(BuildPatch.IsRunning(), "замок занят");
                Check(BuildPatch.BeforeLaunch(vb.Dir) != null, "запуск во время починки: отказ с причиной");
                refused = false;
                try { VoiceFix.Fix(vb.Dir, null, null); }
                catch (InvalidOperationException) { refused = true; }
                Check(refused, "вторая починка одновременно: отказ");
            }
            finally { release.Set(); t.Join(); }
        }
        Check(!BuildPatch.IsRunning() && BuildPatch.BeforeLaunch(vb.Dir) == null, "замок свободен: запуск можно");
        CheckAll(vb, false, "отказы");
    }

    static void TestVoiceLogAndDedup()
    {
        GameLogResult a = GameLog.Analyze("Photon: OnStatusChanged\nOperation 230 (OpAuthenticate) failed. ErrorCode: 32766 ApplicationArchived\n");
        Check(a.VoiceArchived && !a.VoiceFull, "ApplicationArchived: голосовой сервер Kinetic");
        GameLogResult b = GameLog.Analyze("DisconnectCause: MaxCcuReached\n");
        Check(b.VoiceFull && !b.VoiceArchived, "MaxCcuReached: сервер лаунчера переполнен");
        Check(!GameLog.Analyze("OnConnectedToMaster\n").VoiceArchived, "без признаков: ничего");

        string big = new string('г', 200000);
        Dictionary<string, string> files = new Dictionary<string, string>();
        files["Phasmophobia_Data\\level1" + VoiceFix.OrigSuffix] = big;
        files["Phasmophobia_Data\\level1"] = big;
        string x = DedupBuild("voice-dd-a", files), y = DedupBuild("voice-dd-b", files);
        Dedup.Result r = Dedup.Run(y, new[] { x }, null);
        Check(r.Linked == 1 && !SameFile(Path.Combine(x, "Phasmophobia_Data\\level1" + VoiceFix.OrigSuffix), Path.Combine(y, "Phasmophobia_Data\\level1" + VoiceFix.OrigSuffix)),
              "одинаковые файлы: правленый связан, .orig-voice не трогается");
    }

    /// <summary>--voice-source: a real build is only read; the places must be the ones of the architecture's table.</summary>
    static void TestVoiceReal()
    {
        string data = Directory.Exists(Path.Combine(voiceSource, "Phasmophobia_Data")) ? Path.Combine(voiceSource, "Phasmophobia_Data") : voiceSource;
        DateTime start = DateTime.UtcNow;
        VoiceInfo v = VoiceFix.Scan(data);
        Info(VoiceFix.Describe(v) + " за " + (int)(DateTime.UtcNow - start).TotalMilliseconds + " мс");
        foreach (VoicePlace p in v.Places) Info(p.File + " @0x" + p.Offset.ToString("x") + (p.AppId ? " AppId" : " usePunAuthValues") + (p.Fixed ? " (исправлено)" : ""));
        Check(v.State == VoiceState.Original || v.State == VoiceState.Fixed, "Photon Voice найден");
        List<string> fl = v.Files();
        fl.Sort(StringComparer.Ordinal);
        Check(string.Join(",", fl.ToArray()) == "level1,level13,resources.assets" && v.Places.Count == 3, "места: resources.assets, level1, level13");
    }

    // ------------------------------------------------------------------ the question «Починить найденные версии»

    delegate bool EnumWindowsProc(IntPtr h, IntPtr lParam);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc f, IntPtr lParam);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);

    /// <summary>The enabled visible window of the process when a second one is up (the question: the main window is disabled behind it), else IntPtr.Zero.</summary>
    static IntPtr FindQuestion(int pid)
    {
        List<IntPtr> found = new List<IntPtr>();
        EnumWindows(delegate (IntPtr h, IntPtr l)
        {
            uint p;
            GetWindowThreadProcessId(h, out p);
            if (p == (uint)pid && IsWindowVisible(h)) found.Add(h);
            return true;
        }, IntPtr.Zero);
        if (found.Count < 2) return IntPtr.Zero;
        foreach (IntPtr h in found) if (IsWindowEnabled(h)) return h;
        return IntPtr.Zero;
    }

    static IntPtr WaitQuestion(System.Diagnostics.Process p, int seconds)
    {
        for (int i = 0; i < seconds * 10; i++)
        {
            if (p.HasExited) break;
            IntPtr q = FindQuestion(p.Id);
            if (q != IntPtr.Zero) return q;
            Thread.Sleep(100);
        }
        return IntPtr.Zero;
    }

    static System.Diagnostics.Process StartWindow(string root)
    {
        System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PhasmoLauncher.exe"));
        psi.UseShellExecute = false;
        psi.EnvironmentVariables[SaveLayout.TestRootVariable] = root;
        psi.EnvironmentVariables[SteamEnv.TestSteamVariable] = "unknown";
        return System.Diagnostics.Process.Start(psi);
    }

    static void StopWindow(System.Diagnostics.Process p)
    {
        if (p.HasExited) return;
        p.CloseMainWindow();
        if (!p.WaitForExit(3000)) p.Kill();
    }

    /// <summary>
    /// The real window on a throwaway profile with a downloaded version whose voice is not fixed: the question appears once and changes nothing
    /// until it is answered; Esc («Не сейчас») is remembered in settings.ini and the next start is quiet; Enter («Починить») fixes the version.
    /// </summary>
    static void TestFixOfferWindow()
    {
        VoiceBuild vb = MakeVoiceBuild("offer-win", 22, false);
        string pl = Path.GetFullPath(Path.Combine(vb.Dir, "..\\.."));   // ...\PhasmoLauncher
        string top = Path.Combine(work, "offer-profile");
        if (Directory.Exists(top)) Directory.Delete(top, true);
        string root = Path.Combine(top, "p1");
        Directory.CreateDirectory(Path.Combine(root, "D"));
        Directory.CreateDirectory(Path.Combine(root, "L"));
        string ini = Path.Combine(root, "D", "settings.ini");
        File.WriteAllText(ini, "[ui]\r\nwizardDone=1\r\n[settings]\r\ncustomRoots=" + pl + "\r\n");

        // 1. the question is up, nothing is changed; Esc = «Не сейчас»
        using (System.Diagnostics.Process p = StartWindow(root))
        {
            try
            {
                IntPtr q = WaitQuestion(p, 20);
                Check(q != IntPtr.Zero, "вопрос появился");
                foreach (string f in VoiceFiles) Check(SameBytes(File.ReadAllBytes(Path.Combine(vb.Data, f)), vb.Original[f]), "пока вопрос без ответа, файл " + f + " не тронут");
                PostMessage(q, 0x0100 /* WM_KEYDOWN */, (IntPtr)0x1B /* VK_ESCAPE */, IntPtr.Zero);
                bool saved = false;
                for (int i = 0; i < 50 && !saved; i++) { Thread.Sleep(100); saved = Ini.Load(ini).Get(FixOffer.Section, "0.9.3.1", "") == "voice"; }
                Check(saved, "«Не сейчас» записано в settings.ini [fixAsked]");
                Thread.Sleep(1500);
                Check(FindQuestion(p.Id) == IntPtr.Zero, "после ответа вопрос закрылся и не вернулся");
                foreach (string f in VoiceFiles) Check(SameBytes(File.ReadAllBytes(Path.Combine(vb.Data, f)), vb.Original[f]), "после отказа файл " + f + " не тронут");
            }
            finally { StopWindow(p); }
        }

        // 2. the next start: declined, no question
        using (System.Diagnostics.Process p = StartWindow(root))
        {
            try
            {
                Check(WaitQuestion(p, 8) == IntPtr.Zero && !p.HasExited, "после отказа при следующем запуске вопроса нет");
                foreach (string f in VoiceFiles) Check(SameBytes(File.ReadAllBytes(Path.Combine(vb.Data, f)), vb.Original[f]), "и файл " + f + " не тронут");
            }
            finally { StopWindow(p); }
        }

        // 3. a profile that never answered: Enter = «Починить», the version ends up fixed (through the same copy and verify)
        string root2 = Path.Combine(top, "p2");
        Directory.CreateDirectory(Path.Combine(root2, "D"));
        Directory.CreateDirectory(Path.Combine(root2, "L"));
        File.WriteAllText(Path.Combine(root2, "D", "settings.ini"), "[ui]\r\nwizardDone=1\r\n[settings]\r\ncustomRoots=" + pl + "\r\n");
        using (System.Diagnostics.Process p = StartWindow(root2))
        {
            try
            {
                IntPtr q = WaitQuestion(p, 20);
                Check(q != IntPtr.Zero, "новый профиль: вопрос появился");
                PostMessage(q, 0x0100, (IntPtr)0x0D /* VK_RETURN */, IntPtr.Zero);
                bool fixedNow = false;
                for (int i = 0; i < 150 && !fixedNow; i++)
                {
                    Thread.Sleep(100);
                    fixedNow = true;
                    try { foreach (string f in VoiceFiles) if (!SameBytes(File.ReadAllBytes(Path.Combine(vb.Data, f)), vb.Fixed[f])) fixedNow = false; }
                    catch (IOException) { fixedNow = false; }
                }
                Check(fixedNow, "«Починить»: resources.assets, level1 и level13 стали как после правки");
                Thread.Sleep(1500);
                Check(!p.HasExited && FindQuestion(p.Id) == IntPtr.Zero, "окно живо, второго вопроса нет");
                Check(Ini.Load(Path.Combine(root2, "D", "settings.ini")).Get(FixOffer.Section, "0.9.3.1", "") == "", "после «Починить» отказ не записывался");
            }
            finally { StopWindow(p); }
        }
    }

    static List<KeyValuePair<string, bool>> Needs(params object[] pairs)
    {
        List<KeyValuePair<string, bool>> r = new List<KeyValuePair<string, bool>>();
        for (int i = 0; i < pairs.Length; i += 2) r.Add(new KeyValuePair<string, bool>((string)pairs[i], (bool)pairs[i + 1]));
        return r;
    }

    /// <summary>
    /// What the window asks about after a scan (MainForm.OfferFixes): downloaded versions whose voice needs the fix and weren't declined.
    /// «Не сейчас» goes to settings.ini [fixAsked] and survives a restart; «Починить» (state Fixed) removes the need.
    /// </summary>
    static void TestFixOffer()
    {
        string file = Path.Combine(work, "fixoffer.ini");
        if (File.Exists(file)) File.Delete(file);
        Ini s = new Ini();

        // first run: both versions that need it, in list order; one that doesn't (fixed, built differently, no Photon Voice) is not offered
        List<string> offer = FixOffer.Pick(Needs("0.9.0.0", true, "0.8.1.7", false, "0.9.3.1", true, "0.10.1.2", false), s);
        Check(string.Join(",", offer.ToArray()) == "0.9.0.0,0.9.3.1", "предлагаются только версии, где голос нужно чинить (" + string.Join(",", offer.ToArray()) + ")");
        Check(FixOffer.Pick(Needs("0.9.0.0", true, "0.9.0.0", true), s).Count == 1, "одна версия дважды — один раз в списке");
        Check(FixOffer.Pick(Needs(), s).Count == 0 && FixOffer.Pick(Needs("0.8.1.7", false), s).Count == 0, "нечего чинить — вопроса нет");

        // «Не сейчас»: remembered, saved to the file, and a new run of the window reads it back
        FixOffer.Decline(s, offer);
        s.Save(file);
        Ini again = Ini.Load(file);
        Check(FixOffer.Pick(Needs("0.9.0.0", true, "0.9.3.1", true), again).Count == 0, "после «Не сейчас» (и перезапуска) те же версии не предлагаются");
        Check(again.Get(FixOffer.Section, "0.9.3.1", "") == "voice", "в settings.ini [fixAsked] 0.9.3.1=voice");
        FixOffer.Decline(again, offer);
        Check(again.Get(FixOffer.Section, "0.9.0.0", "") == "voice", "повторный отказ запись не дублирует");

        // a version downloaded later is a new question; the declined ones stay quiet
        offer = FixOffer.Pick(Needs("0.9.0.0", true, "0.9.6.1", true), again);
        Check(string.Join(",", offer.ToArray()) == "0.9.6.1", "новая версия спрашивается, отклонённые нет");

        // after the fix the version needs nothing, and reverting it (Original again) doesn't bring the question back for a declined one
        Check(FixOffer.Pick(Needs("0.9.6.1", false), again).Count == 0, "после правки вопрос не нужен");
        Check(FixOffer.Pick(Needs("0.9.0.0", true), again).Count == 0, "откат правки у версии с отказом: вопрос не возвращается, кнопка на карточке есть");

        // the cloud profile is never part of the question
        string text = FixOffer.Text(new List<string> { "0.9.0.0", "0.9.3.1" });
        Check(text.Contains("0.9.0.0") && text.Contains("0.9.3.1") && text.Contains("оригиналы остаются") && text.Contains("Починить сейчас?"), "текст: список версий, оригиналы, вопрос");
        Check(text.IndexOf("облак", StringComparison.OrdinalIgnoreCase) < 0 && text.IndexOf("Unity", StringComparison.OrdinalIgnoreCase) < 0, "про облако Kinetic и окно Unity в вопросе нет: его правка не предлагается");
        Check(FixOffer.Text(new List<string> { "0.9.3.1" }).StartsWith("Нашлась версия"), "одна версия — единственное число");
    }
}
