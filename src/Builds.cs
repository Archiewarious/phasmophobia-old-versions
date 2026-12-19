using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace PhasmoLauncher
{
    /// <summary>A drive (or custom folder) where builds can be downloaded.</summary>
    public sealed class DiskChoice
    {
        public string Root;          // ...\PhasmoLauncher
        public string Drive;         // E:\
        public string Label;
        public string Format;
        public bool? Ssd;
        public long Free;
        public bool SteamLibrary;
        public bool Custom;

        public string Display
        {
            get
            {
                string kind = Ssd == true ? "SSD" : Ssd == false ? "HDD" : "диск";
                string label = string.IsNullOrEmpty(Label) ? "" : " «" + Label + "»";
                return Drive.TrimEnd('\\') + label + " · " + kind + " · свободно " + Fmt.Size(Free) + " · " + Root;
            }
        }

        public override string ToString() { return Display; }
    }

    /// <summary>A downloaded build.</summary>
    public sealed class BuildInfo
    {
        public string Version;
        public string Dir;
        public string Root;
        public long Size = -1;
        public string Manifest;
        public string Downloaded;
        public long Own = -1;          // bytes only this build has (hard links, 6з); -1: not counted

        public string Exe { get { return Path.Combine(Dir, "Phasmophobia.exe"); } }
    }

    public static class Builds
    {
        public const string FolderName = "PhasmoLauncher";

        /// <summary>Local NTFS/ReFS drives only: network drives can't hold a junction, FAT32 can't hold files over 4 GB.</summary>
        public static List<DiskChoice> ListDisks(SteamEnv env)
        {
            List<DiskChoice> r = new List<DiskChoice>();
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    string fmt = d.DriveFormat;
                    if (fmt != "NTFS" && fmt != "ReFS") continue;
                    DiskChoice c = new DiskChoice();
                    c.Drive = d.Name;
                    c.Label = d.VolumeLabel;
                    c.Format = fmt;
                    c.Free = d.AvailableFreeSpace;
                    c.Ssd = Native.IsSsd(d.Name);
                    string lib = LibraryOnDrive(env, d.Name);
                    c.SteamLibrary = lib != null;
                    c.Root = Path.Combine(lib ?? d.Name, FolderName);
                    r.Add(c);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return r;
        }

        static string LibraryOnDrive(SteamEnv env, string drive)
        {
            if (env == null) return null;
            foreach (string lib in env.Libraries)
                if (string.Equals(Path.GetPathRoot(lib), drive, StringComparison.OrdinalIgnoreCase)) return lib;
            return null;
        }

        /// <summary>Default: the Steam library drive with the most free space.</summary>
        public static DiskChoice DefaultDisk(List<DiskChoice> disks)
        {
            DiskChoice best = null;
            foreach (DiskChoice d in disks)
                if (d.SteamLibrary && (best == null || d.Free > best.Free)) best = d;
            if (best != null) return best;
            foreach (DiskChoice d in disks)
                if (best == null || d.Free > best.Free) best = d;
            return best;
        }

        public static DiskChoice CustomDisk(string root)
        {
            DiskChoice c = new DiskChoice();
            c.Root = root;
            c.Drive = Path.GetPathRoot(root);
            c.Custom = true;
            try
            {
                DriveInfo d = new DriveInfo(c.Drive);
                c.Label = d.VolumeLabel;
                c.Format = d.DriveFormat;
                c.Free = d.AvailableFreeSpace;
                c.Ssd = Native.IsSsd(c.Drive);
            }
            catch (Exception) { c.Free = -1; }
            return c;
        }

        /// <summary>All places where builds may be.</summary>
        public static List<string> CandidateRoots(SteamEnv env, IEnumerable<string> extra)
        {
            List<string> roots = new List<string>();
            Action<string> add = delegate (string p)
            {
                foreach (string r in roots) if (FileUtil.SamePath(r, p)) return;
                roots.Add(p);
            };
            if (extra != null) foreach (string p in extra) if (!string.IsNullOrEmpty(p)) add(p);
            if (SaveLayout.IsTest) return roots;   // tests: only the folders given, never the real disks and Steam libraries
            if (env != null) foreach (string lib in env.Libraries) add(Path.Combine(lib, FolderName));
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType == DriveType.Fixed && d.IsReady) add(Path.Combine(d.Name, FolderName));
                }
                catch (IOException) { }
            }
            return roots;
        }

        /// <summary>Finds downloaded builds (in the background, so a sleeping HDD doesn't block the window).</summary>
        public static List<BuildInfo> Scan(IEnumerable<string> roots)
        {
            List<BuildInfo> r = new List<BuildInfo>();
            foreach (string root in roots)
            {
                string bd = Path.Combine(root, "builds");
                try
                {
                    if (!Directory.Exists(bd)) continue;
                    foreach (string dir in Directory.GetDirectories(bd))
                    {
                        if (!File.Exists(Path.Combine(dir, "Phasmophobia.exe"))) continue;
                        BuildInfo b = new BuildInfo();
                        b.Dir = dir;
                        b.Root = root;
                        b.Version = Path.GetFileName(dir);
                        string ini = Path.Combine(dir, "build.ini");
                        if (File.Exists(ini))
                        {
                            Ini i = Ini.Load(ini);
                            b.Version = i.Get("build", "version", b.Version);
                            b.Manifest = i.Get("build", "manifest");
                            b.Size = i.GetLong("build", "size", -1);
                            b.Downloaded = i.Get("build", "downloaded");
                            b.Own = i.GetLong("dedup", "own", -1);
                        }
                        r.Add(b);
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return r;
        }

        /// <summary>Quick check without walking the tree: the folder sits directly in &lt;root&gt;\PhasmoLauncher\builds\.</summary>
        public static bool InBuildsFolder(string dir)
        {
            try
            {
                string full = Path.GetFullPath(dir).TrimEnd('\\');
                string builds = Path.GetDirectoryName(full);
                if (string.IsNullOrEmpty(builds) || Path.GetFileName(full).Trim('.').Length == 0) return false;
                string root = Path.GetDirectoryName(builds);
                return string.Equals(Path.GetFileName(builds), "builds", StringComparison.OrdinalIgnoreCase)
                    && root != null && string.Equals(Path.GetFileName(root), FolderName, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// Inventory of a build before deletion. null: it can be deleted; otherwise the reason, and nothing is deleted.
        /// Checks that the path is inside &lt;root&gt;\PhasmoLauncher\builds\, Phasmophobia.exe exists and there are no links inside.
        /// </summary>
        public static string PlanDelete(string dir, out TreePlan plan)
        {
            plan = null;
            if (!InBuildsFolder(dir)) return "папка не в PhasmoLauncher\\builds: " + dir;
            if (!File.Exists(Path.Combine(dir, "Phasmophobia.exe"))) return "в папке нет Phasmophobia.exe: " + dir;
            return FileUtil.PlanTree(dir, out plan);
        }

        /// <summary>Deletes a build permanently by its inventory. Phasmophobia.exe goes last, so an interrupted delete keeps the version listed.</summary>
        public static void Delete(TreePlan plan, Action<long> progress)
        {
            FileUtil.DeleteTree(plan, progress, Path.Combine(plan.Dir, "Phasmophobia.exe"));
            Log.Write("Сборка удалена: " + plan.Dir + " (" + Fmt.Size(plan.Bytes) + ")");
        }

        public static void WriteLibraryMarker(string root)
        {
            string f = Path.Combine(root, "library.ini");
            if (File.Exists(f)) return;
            Ini i = new Ini();
            i.Set("library", "created", Fmt.Now());
            i.Set("library", "note", "Сборки Phasmophobia для PhasmoLauncher. Папку builds можно переносить вместе с этим файлом.");
            i.Save(f);
        }

        public static void WriteBuildFiles(string dir, GameVersion v, long size)
        {
            File.WriteAllText(Path.Combine(dir, "steam_appid.txt"), Catalog.AppId);
            Ini i = new Ini();
            i.Set("build", "version", v.Name);
            i.Set("build", "manifest", v.Manifest);
            i.Set("build", "buildid", v.Build);
            i.Set("build", "size", size);
            i.Set("build", "downloaded", DateTime.Now.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture));
            i.Save(Path.Combine(dir, "build.ini"));
        }
    }
}
