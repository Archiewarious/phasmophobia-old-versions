using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PhasmoLauncher
{
    /// <summary>Windows API calls. No child processes or console windows.</summary>
    public static class Native
    {
        // ---------- registry ----------
        // RegRenameKey is deliberately not used: renaming an existing key has crashed Windows
        // (BSOD 0x3B in nt!CmRenameKey). Keys are moved by copying, see SaveSwap.TransferKey.

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern int RegQueryValueExW(SafeRegistryHandle hKey, string lpValueName, IntPtr lpReserved,
            out int lpType, byte[] lpData, ref int lpcbData);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern int RegSetValueExW(SafeRegistryHandle hKey, string lpValueName, int reserved,
            int dwType, byte[] lpData, int cbData);

        /// <summary>
        /// Raw value: type and bytes. .NET won't do here: Unity writes float settings
        /// as 8-byte REG_DWORD, which .NET reads as Int64 and can't write back.
        /// </summary>
        public static byte[] RegGetRaw(Microsoft.Win32.RegistryKey key, string name, out int type)
        {
            int size = 0;
            int rc = RegQueryValueExW(key.Handle, name, IntPtr.Zero, out type, null, ref size);
            while (rc == 0 || rc == 234 /* ERROR_MORE_DATA */)
            {
                byte[] data = new byte[size];
                int got = size;
                rc = RegQueryValueExW(key.Handle, name, IntPtr.Zero, out type, data, ref got);
                if (rc == 0)
                {
                    if (got != data.Length) Array.Resize(ref data, got);
                    return data;
                }
                size = got;
            }
            throw new IOException("Не удалось прочитать значение реестра «" + name + "»: код " + rc);
        }

        public static void RegSetRaw(Microsoft.Win32.RegistryKey key, string name, int type, byte[] data)
        {
            int rc = RegSetValueExW(key.Handle, name, 0, type, data, data.Length);
            if (rc != 0) throw new IOException("Не удалось записать значение реестра «" + name + "»: код " + rc);
        }

        // ---------- files ----------

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileExW(string from, string to, int flags);

        /// <summary>Replaces a file with one rename (MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH).</summary>
        public static void ReplaceFile(string tmp, string path)
        {
            if (!MoveFileExW(tmp, path, 0x1 | 0x8))
                throw new IOException("Не удалось заменить " + path + ": ошибка " + Marshal.GetLastWin32Error());
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateHardLinkW(string newName, string existing, IntPtr security);

        /// <summary>A second name for an existing file (same volume).</summary>
        public static void HardLink(string newName, string existing)
        {
            if (!CreateHardLinkW(newName, existing, IntPtr.Zero))
                throw new IOException("Не удалось связать " + newName + " с " + existing + ": ошибка " + Marshal.GetLastWin32Error());
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ByHandleFileInfo
        {
            public uint Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
            public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, out ByHandleFileInfo info);

        /// <summary>Volume, file index (the same file under two names has the same pair) and the number of names. false: can't be read.</summary>
        public static bool FileId(string path, out uint volume, out ulong index, out uint links)
        {
            volume = 0; index = 0; links = 0;
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1))
                {
                    ByHandleFileInfo i;
                    if (!GetFileInformationByHandle(fs.SafeFileHandle, out i)) return false;
                    volume = i.VolumeSerial;
                    index = ((ulong)i.IndexHigh << 32) | i.IndexLow;
                    links = i.Links;
                    return true;
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll")]
        static extern bool SetThreadPriority(IntPtr thread, int priority);

        /// <summary>THREAD_MODE_BACKGROUND_BEGIN / END: low disk and CPU priority for the current thread.</summary>
        public static void BackgroundMode(bool on)
        {
            SetThreadPriority(GetCurrentThread(), on ? 0x00010000 : 0x00020000);
        }

        // SHFILEOPSTRUCT is packed to 1 byte in a 32-bit process and naturally aligned in a 64-bit one
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FileOp64
        {
            public IntPtr hwnd; public uint wFunc; public string pFrom; public string pTo; public ushort fFlags;
            public int fAnyOperationsAborted; public IntPtr hNameMappings; public string lpszProgressTitle;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
        struct FileOp32
        {
            public IntPtr hwnd; public uint wFunc; public string pFrom; public string pTo; public ushort fFlags;
            public int fAnyOperationsAborted; public IntPtr hNameMappings; public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
        static extern int SHFileOperation64(ref FileOp64 op);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
        static extern int SHFileOperation32(ref FileOp32 op);

        /// <summary>
        /// Moves a folder to the Recycle Bin with no UI. Without a Recycle Bin (turned off, or none on the drive) Windows deletes permanently.
        /// true: the folder is gone.
        /// </summary>
        public static bool RecycleDir(string path)
        {
            const uint FO_DELETE = 3;
            const ushort flags = 0x0004 | 0x0010 | 0x0040 | 0x0200 | 0x0400;   // SILENT | NOCONFIRMATION | ALLOWUNDO | NOCONFIRMMKDIR | NOERRORUI
            string from = Path.GetFullPath(path).TrimEnd('\\') + "\0";            // the path list ends with two NULs
            int rc, aborted;
            if (IntPtr.Size == 8)
            {
                FileOp64 op = new FileOp64();
                op.wFunc = FO_DELETE; op.pFrom = from; op.fFlags = flags;
                rc = SHFileOperation64(ref op);
                aborted = op.fAnyOperationsAborted;
            }
            else
            {
                FileOp32 op = new FileOp32();
                op.wFunc = FO_DELETE; op.pFrom = from; op.fFlags = flags;
                rc = SHFileOperation32(ref op);
                aborted = op.fAnyOperationsAborted;
            }
            return rc == 0 && aborted == 0 && !Directory.Exists(path);
        }

        // ---------- known folders ----------

        [DllImport("shell32.dll")]
        static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

        static readonly Guid FOLDERID_LocalAppDataLow = new Guid("A520A1A4-1780-4FF6-BD18-167343C5AF16");

        /// <summary>%USERPROFILE%\AppData\LocalLow via the system API.</summary>
        public static string LocalLowPath()
        {
            IntPtr p;
            int hr = SHGetKnownFolderPath(FOLDERID_LocalAppDataLow, 0, IntPtr.Zero, out p);
            if (hr != 0) throw new IOException("Не удалось получить путь к папке LocalLow: 0x" + hr.ToString("X8"));
            try { return Marshal.PtrToStringUni(p); }
            finally { Marshal.FreeCoTaskMem(p); }
        }

        // ---------- files, junctions ----------

        const uint GENERIC_WRITE = 0x40000000;
        const uint FILE_SHARE_ALL = 7;
        const uint OPEN_EXISTING = 3;
        const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
        const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
        const uint FSCTL_SET_REPARSE_POINT = 0x000900A4;
        const uint FSCTL_GET_REPARSE_POINT = 0x000900A8;
        const uint IO_REPARSE_TAG_MOUNT_POINT = 0xA0000003;
        const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
            uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, int inSize,
            byte[] outBuf, int outSize, out int returned, IntPtr overlapped);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool RemoveDirectory(string path);

        /// <summary>Creates junction link pointing to target. link must not exist.</summary>
        public static void CreateJunction(string link, string target)
        {
            target = Path.GetFullPath(target).TrimEnd('\\');
            if (!Directory.Exists(target)) throw new IOException("Нет папки " + target);
            if (Directory.Exists(link) || File.Exists(link)) throw new IOException("Уже существует " + link);

            Directory.CreateDirectory(link);
            bool ok = false;
            try
            {
                string subst = "\\??\\" + target;
                byte[] substB = Encoding.Unicode.GetBytes(subst);
                byte[] printB = Encoding.Unicode.GetBytes(target);
                int pathBuf = substB.Length + 2 + printB.Length + 2;
                int dataLen = 8 + pathBuf;
                byte[] buf = new byte[8 + dataLen];
                BitConverter.GetBytes(IO_REPARSE_TAG_MOUNT_POINT).CopyTo(buf, 0);
                BitConverter.GetBytes((ushort)dataLen).CopyTo(buf, 4);
                BitConverter.GetBytes((ushort)0).CopyTo(buf, 8);                       // SubstituteNameOffset
                BitConverter.GetBytes((ushort)substB.Length).CopyTo(buf, 10);          // SubstituteNameLength
                BitConverter.GetBytes((ushort)(substB.Length + 2)).CopyTo(buf, 12);    // PrintNameOffset
                BitConverter.GetBytes((ushort)printB.Length).CopyTo(buf, 14);          // PrintNameLength
                substB.CopyTo(buf, 16);
                printB.CopyTo(buf, 16 + substB.Length + 2);

                using (SafeFileHandle h = CreateFile(link, GENERIC_WRITE, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING,
                    FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero))
                {
                    if (h.IsInvalid) throw new IOException("Не удалось открыть " + link + ": ошибка " + Marshal.GetLastWin32Error());
                    int ret;
                    if (!DeviceIoControl(h, FSCTL_SET_REPARSE_POINT, buf, buf.Length, null, 0, out ret, IntPtr.Zero))
                        throw new IOException("Не удалось создать ссылку " + link + ": ошибка " + Marshal.GetLastWin32Error());
                }
                ok = true;
            }
            finally
            {
                if (!ok) RemoveDirectory(link);   // remove the empty folder just created
            }
        }

        public static bool IsReparsePoint(string path)
        {
            if (!Directory.Exists(path)) return false;
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }

        /// <summary>Junction target, or null if it is not a junction.</summary>
        public static string JunctionTarget(string link)
        {
            if (!IsReparsePoint(link)) return null;
            using (SafeFileHandle h = CreateFile(link, 0, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING,
                FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero))
            {
                if (h.IsInvalid) return null;
                byte[] buf = new byte[16 * 1024];
                int ret;
                if (!DeviceIoControl(h, FSCTL_GET_REPARSE_POINT, null, 0, buf, buf.Length, out ret, IntPtr.Zero)) return null;
                uint tag = BitConverter.ToUInt32(buf, 0);
                if (tag != IO_REPARSE_TAG_MOUNT_POINT) return null;
                int off = BitConverter.ToUInt16(buf, 8);
                int len = BitConverter.ToUInt16(buf, 10);
                string s = Encoding.Unicode.GetString(buf, 16 + off, len);
                if (s.StartsWith("\\??\\")) s = s.Substring(4);
                return s;
            }
        }

        /// <summary>Deletes the junction itself, not its target. Does not delete a regular folder.</summary>
        public static void DeleteJunction(string link)
        {
            if (!IsReparsePoint(link)) throw new IOException(link + " — не ссылка, удалять её нельзя");
            if (!RemoveDirectory(link))
                throw new IOException("Не удалось удалить ссылку " + link + ": ошибка " + Marshal.GetLastWin32Error());
        }

        /// <summary>Deletes an empty regular folder. Not empty: returns false and touches nothing.</summary>
        public static bool RemoveEmptyDirectory(string path)
        {
            return RemoveDirectory(path);
        }

        /// <summary>true: SSD, false: HDD, null: unknown.</summary>
        public static bool? IsSsd(string driveRoot)
        {
            try
            {
                string dev = "\\\\.\\" + driveRoot.Substring(0, 2);
                using (SafeFileHandle h = CreateFile(dev, 0, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero))
                {
                    if (h.IsInvalid) return null;
                    byte[] query = new byte[12];
                    BitConverter.GetBytes(7).CopyTo(query, 0);   // StorageDeviceSeekPenaltyProperty
                    BitConverter.GetBytes(0).CopyTo(query, 4);   // PropertyStandardQuery
                    byte[] outBuf = new byte[12];
                    int ret;
                    if (!DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, query, query.Length, outBuf, outBuf.Length, out ret, IntPtr.Zero))
                        return null;
                    if (ret < 9) return null;
                    return outBuf[8] == 0;
                }
            }
            catch { return null; }
        }

        // ---------- processes ----------

        [StructLayout(LayoutKind.Sequential)]
        struct IO_COUNTERS
        {
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
            public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetProcessIoCounters(IntPtr h, out IO_COUNTERS c);

        /// <summary>Bytes the process has written since it started; -1 if unavailable.</summary>
        public static long ProcessWriteBytes(int pid)
        {
            IntPtr h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (h == IntPtr.Zero) return -1;
            try
            {
                IO_COUNTERS c;
                if (!GetProcessIoCounters(h, out c)) return -1;
                return (long)c.WriteTransferCount;
            }
            finally { CloseHandle(h); }
        }

        // ---------- windows ----------

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindow(string cls, string title);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr h, int cmd);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr h);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr h);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);

        public const int EM_SETCUEBANNER = 0x1501;
    }
}
