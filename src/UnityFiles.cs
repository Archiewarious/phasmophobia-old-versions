using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PhasmoLauncher
{
    /// <summary>One object of a Unity SerializedFile: where its bytes are and what it is.</summary>
    public sealed class UnityObject
    {
        public long PathId;
        public long Offset;            // absolute, in the file
        public int Size;
        public int ClassId;
        public int ScriptIndex = -1;   // index into UnityFile.Scripts (MonoBehaviour), -1: none
    }

    /// <summary>A MonoScript a MonoBehaviour type points to: file (0 = this one, N = Externals[N-1]) and object.</summary>
    public sealed class UnityScriptRef
    {
        public int FileIndex;
        public long PathId;
    }

    /// <summary>
    /// Reads the metadata of a Unity SerializedFile (formats 17–22, little-endian): header, type table (typetree skipped
    /// if present), object table, script references and external files. Object bytes are read on request. Never writes.
    /// Anything unexpected is a FormatException.
    /// </summary>
    public sealed class UnityFile
    {
        public const int MinFormat = 17, MaxFormat = 22;
        public const int ClassMonoBehaviour = 114, ClassMonoScript = 115;

        public string FilePath;
        public int Format;
        public long DataOffset;
        public string UnityVersion;
        public bool TypeTree;
        public readonly List<UnityObject> Objects = new List<UnityObject>();
        public readonly List<UnityScriptRef> Scripts = new List<UnityScriptRef>();
        public readonly List<string> Externals = new List<string>();

        public static UnityFile Open(string path)
        {
            UnityFile u = new UnityFile();
            u.FilePath = path;
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                long len = fs.Length;
                byte[] head = ReadAt(fs, 0, (int)Math.Min(len, 48));
                if (head.Length < 20) throw Bad(path, "файл слишком короткий");
                long metaSize = BE32(head, 0), fileSize = BE32(head, 4), dataOffset = BE32(head, 12);
                u.Format = (int)BE32(head, 8);
                if (u.Format < MinFormat || u.Format > MaxFormat) throw Bad(path, "формат " + u.Format);
                if (head[16] != 0) throw Bad(path, "big-endian");
                int pos = 20;
                if (u.Format >= 22)
                {
                    if (head.Length < 48) throw Bad(path, "файл слишком короткий");
                    metaSize = BE32(head, 20);
                    fileSize = BE64(head, 24);
                    dataOffset = BE64(head, 32);
                    pos = 48;
                }
                if (fileSize != len || dataOffset > len || pos + metaSize > dataOffset) throw Bad(path, "заголовок не сходится с размером");
                u.DataOffset = dataOffset;
                // read from offset 0: alignment inside the metadata is counted from the start of the file
                Reader r = new Reader(ReadAt(fs, 0, (int)(pos + metaSize)), pos, path);
                u.Parse(r, len);
            }
            return u;
        }

        void Parse(Reader r, long len)
        {
            UnityVersion = r.CStr();
            r.I32();                      // target platform
            TypeTree = r.U8() != 0;
            int typeCount = r.Count(1);
            int[] typeClass = new int[typeCount];
            int[] typeScript = new int[typeCount];
            for (int i = 0; i < typeCount; i++)
            {
                typeClass[i] = r.I32();
                r.U8();                   // stripped
                typeScript[i] = r.I16();
                if (typeClass[i] == ClassMonoBehaviour) r.Skip(16);   // script id
                r.Skip(16);               // type hash
                if (TypeTree)
                {
                    int nodes = r.Count(1), strings = r.Count(1);
                    r.Skip((long)nodes * (Format >= 19 ? 32 : 24) + strings);
                    if (Format >= 21) r.Skip(4L * r.Count(4));         // type dependencies
                }
            }

            int objectCount = r.Count(20);
            for (int i = 0; i < objectCount; i++)
            {
                r.Align4();
                UnityObject o = new UnityObject();
                o.PathId = r.I64();
                long start = Format >= 22 ? r.I64() : r.U32();
                long size = r.U32();
                int type = r.I32();
                if (type < 0 || type >= typeCount) throw r.Bad("тип объекта " + type);
                o.Offset = DataOffset + start;
                if (start < 0 || o.Offset + size > len || size > int.MaxValue) throw r.Bad("объект за концом файла");
                o.Size = (int)size;
                o.ClassId = typeClass[type];
                if (o.ClassId == ClassMonoBehaviour) o.ScriptIndex = typeScript[type];
                Objects.Add(o);
            }

            int scriptCount = r.Count(12);
            for (int i = 0; i < scriptCount; i++)
            {
                UnityScriptRef s = new UnityScriptRef();
                s.FileIndex = r.I32();
                r.Align4();
                s.PathId = r.I64();
                Scripts.Add(s);
            }

            int externalCount = r.Count(22);
            for (int i = 0; i < externalCount; i++)
            {
                r.CStr();                 // empty
                r.Skip(16 + 4);           // guid, type
                Externals.Add(r.CStr());
            }
        }

        /// <summary>The bytes of an object.</summary>
        public byte[] Read(UnityObject o)
        {
            using (FileStream fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                byte[] b = ReadAt(fs, o.Offset, o.Size);
                if (b.Length != o.Size) throw Bad(FilePath, "объект обрезан");
                return b;
            }
        }

        /// <summary>The file name (no folder) a script reference points to; this file's own name for index 0.</summary>
        public string ScriptFile(UnityScriptRef s)
        {
            if (s.FileIndex == 0) return Path.GetFileName(FilePath);
            if (s.FileIndex < 0 || s.FileIndex > Externals.Count) return null;
            string e = Externals[s.FileIndex - 1].Replace('/', '\\');
            return Path.GetFileName(e);
        }

        static byte[] ReadAt(FileStream fs, long offset, int count)
        {
            byte[] b = new byte[count];
            fs.Position = offset;
            int got = 0, n;
            while (got < count && (n = fs.Read(b, got, count - got)) > 0) got += n;
            if (got < count) Array.Resize(ref b, got);
            return b;
        }

        static long BE32(byte[] b, int p) { return ((long)b[p] << 24) | ((long)b[p + 1] << 16) | ((long)b[p + 2] << 8) | b[p + 3]; }
        static long BE64(byte[] b, int p) { return (BE32(b, p) << 32) | BE32(b, p + 4); }

        static FormatException Bad(string path, string what) { return new FormatException(Path.GetFileName(path) + ": " + what); }

        /// <summary>Little-endian reader over a byte array with bounds checks.</summary>
        sealed class Reader
        {
            readonly byte[] b;
            readonly string path;
            int p;

            public Reader(byte[] bytes, int pos, string path) { b = bytes; p = pos; this.path = path; }

            public FormatException Bad(string what) { return UnityFile.Bad(path, what + " (смещение " + p + ")"); }

            void Need(long n) { if (n < 0 || p + n > b.Length) throw Bad("метаданные кончились"); }

            public byte U8() { Need(1); return b[p++]; }
            public int I16() { Need(2); int v = (short)(b[p] | (b[p + 1] << 8)); p += 2; return v; }
            public int I32() { Need(4); int v = BitConverter.ToInt32(b, p); p += 4; return v; }
            public long U32() { Need(4); long v = BitConverter.ToUInt32(b, p); p += 4; return v; }
            public long I64() { Need(8); long v = BitConverter.ToInt64(b, p); p += 8; return v; }
            public void Skip(long n) { Need(n); p += (int)n; }
            public void Align4() { p = (p + 3) & ~3; }

            /// <summary>A count whose items take at least minBytes each: a damaged count can't make us allocate gigabytes.</summary>
            public int Count(int minBytes)
            {
                int n = I32();
                if (n < 0 || (long)n * minBytes > b.Length - p) throw Bad("неверное число записей " + n);
                return n;
            }

            public string CStr()
            {
                int end = Array.IndexOf(b, (byte)0, p);
                if (end < 0) throw Bad("строка без конца");
                string s = Encoding.UTF8.GetString(b, p, end - p);
                p = end + 1;
                return s;
            }
        }
    }

    /// <summary>Reads the fields of an object in Unity's binary layout (no typetree): little-endian, strings aligned to 4.</summary>
    public sealed class UnityFields
    {
        readonly byte[] b;
        public int Pos;

        public UnityFields(byte[] bytes) { b = bytes; }

        public int Left { get { return b.Length - Pos; } }

        public int I32()
        {
            if (Left < 4) throw new FormatException("поле за концом объекта");
            int v = BitConverter.ToInt32(b, Pos);
            Pos += 4;
            return v;
        }

        public void Skip(int n)
        {
            if (n < 0 || Left < n) throw new FormatException("поле за концом объекта");
            Pos += n;
        }

        /// <summary>A PPtr: file index (int32) and path id (int64).</summary>
        public void SkipPPtr() { Skip(12); }

        /// <summary>A string: int32 length, UTF-8 bytes, aligned to 4. Its bytes start at StringStart.</summary>
        public string Str(int maxLen)
        {
            int n = I32();
            if (n < 0 || n > maxLen || n > Left) throw new FormatException("неверная длина строки " + n);
            StringStart = Pos;
            string s = Encoding.UTF8.GetString(b, Pos, n);
            Pos = (Pos + n + 3) & ~3;
            if (Pos > b.Length) Pos = b.Length;
            return s;
        }

        public int StringStart;
    }
}
