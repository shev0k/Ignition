// Smaller helpers: the graphics card and its driver, the bug report, the shader cache, save backups,
// play time and the desktop shortcut.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Ignition
{
    static class Tools
    {
        // ---------------------------------------------------------------- graphics card

        public sealed class Gpu
        {
            public string Name, Vendor, DriverVersion;
            public DateTime? DriverDate;
            /// <summary>The driver version as the vendor names it: "560.94" for NVIDIA, else Windows' own number.</summary>
            public string VendorVersion
            {
                get
                {
                    if (Vendor != "nvidia" || DriverVersion == null) return DriverVersion;
                    // Windows "32.0.15.6094" is NVIDIA 560.94: the last five digits of the last two parts
                    string[] p = DriverVersion.Split('.');
                    if (p.Length < 4) return DriverVersion;
                    string d = p[2] + p[3].PadLeft(4, '0');
                    if (d.Length < 5) return DriverVersion;
                    d = d.Substring(d.Length - 5);
                    return d.Substring(0, 3) + "." + d.Substring(3);
                }
            }
            public string Describe => Name + (DriverVersion == null ? "" : ", driver " + VendorVersion)
                                      + (DriverDate.HasValue ? " (" + DriverDate.Value.ToString("d MMM yyyy", CultureInfo.InvariantCulture) + ")" : "");
        }

        /// <summary>The PC's graphics cards (NVIDIA, AMD and Intel ones; virtual displays are left out).</summary>
        public static List<Gpu> Gpus()
        {
            var list = new List<Gpu>();
            try
            {
                using (var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                    if (cls != null)
                        foreach (string sub in cls.GetSubKeyNames())
                        {
                            if (!Regex.IsMatch(sub, @"^\d{4}$")) continue;
                            try
                            {
                                using (var k = cls.OpenSubKey(sub))
                                {
                                    string name = (k?.GetValue("DriverDesc") as string) ?? "", provider = (k?.GetValue("ProviderName") as string) ?? "";
                                    string both = name + " " + provider;
                                    string vendor = both.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0 ? "nvidia"
                                                  : Regex.IsMatch(both, @"\b(AMD|Radeon|Advanced Micro Devices|ATI)\b", RegexOptions.IgnoreCase) ? "amd"
                                                  : both.IndexOf("Intel", StringComparison.OrdinalIgnoreCase) >= 0 ? "intel" : null;
                                    if (vendor == null) continue;
                                    var g = new Gpu { Name = name.Trim(), Vendor = vendor, DriverVersion = k.GetValue("DriverVersion") as string };
                                    if (k.GetValue("DriverDate") is string ds && DateTime.TryParseExact(ds, new[] { "M-d-yyyy", "MM-dd-yyyy" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                                        g.DriverDate = dt;
                                    list.Add(g);
                                }
                            }
                            catch { }
                        }
            }
            catch { }
            return list;
        }

        /// <summary>The card larp runs on: the first NVIDIA one, else the first AMD one, else any.</summary>
        public static Gpu MainGpu(List<Gpu> gpus) =>
            gpus.FirstOrDefault(g => g.Vendor == "nvidia") ?? gpus.FirstOrDefault(g => g.Vendor == "amd") ?? gpus.FirstOrDefault();

        /// <summary>A warning when the card's driver is older than about nine months (larp asks for a current one), or null.</summary>
        public static string DriverWarning(Gpu g)
        {
            if (g == null || g.Vendor == "intel" || !g.DriverDate.HasValue) return null;
            if (g.DriverDate.Value > DateTime.Now.AddDays(-270)) return null;
            return "Your " + (g.Vendor == "nvidia" ? "NVIDIA" : "AMD") + " driver is from " + g.DriverDate.Value.ToString("MMMM yyyy", CultureInfo.InvariantCulture)
                 + ". larp needs a current one: get the newest from " + (g.Vendor == "nvidia" ? "nvidia.com" : "amd.com") + ".";
        }

        // ---------------------------------------------------------------- bug report

        /// <summary>What someone helping with a problem needs, sized to fit one Discord message (2000 characters):
        /// the versions, the card and driver, the settings, and the end of play.log.</summary>
        public static string BugReport(Package pkg, string console, string frameRate, string budget, bool intro, bool gameFolderOk, int? lastExit)
        {
            var g = MainGpu(Gpus());
            var head = new StringBuilder();
            head.AppendLine("Ignition " + GitHub.IgnitionVersionText + ", Windows " + Environment.OSVersion.Version + (Environment.Is64BitOperatingSystem ? " (64-bit)" : ""));
            if (pkg.IsDarner) head.AppendLine("Layer: " + Darner.Describe(pkg) + (File.Exists(pkg.DarnerExe) ? "" : " (darner.exe missing)"));
            else head.AppendLine("larp: " + (pkg.BuildInfo().Length > 0 ? pkg.BuildInfo() : "no BUILD.txt"));
            head.AppendLine("GPU: " + (g?.Describe ?? "unknown"));
            head.AppendLine("Settings: " + console + ", " + frameRate + " fps" + (pkg.IsDarner ? "" : ", stream budget " + budget) + (intro ? ", intro" : ""));
            head.AppendLine("Game folder: " + (gameFolderOk ? "set, game_scarlett_master.exe found" : "not set or no game_scarlett_master.exe"));
            if (lastExit.HasValue) head.AppendLine("Last exit code: " + lastExit.Value);
            head.Append(ModsLine(pkg));

            var tail = new List<string>();
            try
            {
                if (File.Exists(pkg.LogFile))
                    using (var fs = new FileStream(pkg.LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var r = new StreamReader(fs))
                    {
                        var q = new Queue<string>();
                        string line;
                        while ((line = r.ReadLine()) != null) { q.Enqueue(line); if (q.Count > 60) q.Dequeue(); }
                        tail = q.ToList();
                    }
            }
            catch { }
            const int Limit = 1900;
            string Compose(IEnumerable<string> lines) =>
                "```\n" + head + (tail.Count > 0 ? "--- end of logs\\play.log ---\n" + string.Join("\n", lines) + "\n" : "No play.log yet.\n") + "```";
            int skip = 0;
            string text = Compose(tail);
            while (text.Length > Limit && skip < tail.Count) text = Compose(tail.Skip(++skip));
            if (text.Length > Limit) text = text.Substring(0, Limit - 4) + "\n```";
            return text;
        }

        /// <summary>For the bug report: the mods that load (VISE, each installed mod, on or off), and the last lines of
        /// VISE's and ViceHook's own logs, which name the module a crash was in. Empty when no mod was ever installed.</summary>
        static string ModsLine(Package pkg)
        {
            var sb = new StringBuilder();
            try
            {
                bool vise = Vise.Installed(pkg), reshade = ReShade.Installed(pkg);
                var mods = new ModInstaller(pkg, () => "").List();
                if (!vise && !reshade && mods.Count == 0) return "";
                bool noMods = !pkg.IsDarner && Package.ReadIni(pkg.LauncherIni).TryGetValue("no_mods", out string nm) && nm == "1";
                var parts = new List<string>();
                if (vise) parts.Add("VISE " + (Vise.InstalledVersion(pkg) ?? "?") + (Vise.Enabled(pkg) ? "" : " (off)"));
                parts.AddRange(mods.Select(m => m.Name + (string.IsNullOrEmpty(m.Version) ? "" : " " + m.Version) + (m.Off ? " (off)" : "")));
                if (reshade) parts.Add("ReShade " + (ReShade.InstalledVersion(pkg)?.ToString() ?? "?") + (ReShade.Enabled(pkg) ? "" : " (off)"));
                sb.AppendLine("Mods: " + string.Join(", ", parts) + (noMods ? "; started without mods" : ""));
                foreach (var log in new[] { Path.Combine(Vise.Folder(pkg), "vise.log"), Path.Combine(pkg.ModsFolder, "ViceHook.log") })
                {
                    var last = LastLines(log, 5);
                    if (last.Count == 0) continue;
                    sb.AppendLine("--- end of " + (log.StartsWith(pkg.Root + "\\", StringComparison.OrdinalIgnoreCase) ? log.Substring(pkg.Root.Length + 1) : Darner.Shown(log)) + " ---");
                    foreach (string l in last) sb.AppendLine(l.Length > 160 ? l.Substring(0, 160) + "…" : l);
                }
            }
            catch { }
            return sb.ToString();
        }

        static List<string> LastLines(string file, int n)
        {
            var q = new Queue<string>();
            try
            {
                if (File.Exists(file))
                    using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var r = new StreamReader(fs))
                    {
                        string line;
                        while ((line = r.ReadLine()) != null) { if (line.Trim().Length == 0) continue; q.Enqueue(line.TrimEnd()); if (q.Count > n) q.Dequeue(); }
                    }
            }
            catch { }
            return q.ToList();
        }

        // ---------------------------------------------------------------- shader cache

        public static long FolderSize(string dir)
        {
            try { return Directory.Exists(dir) ? new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0; }
            catch { return 0; }
        }

        /// <summary>Whether the drive a folder is on is a spinning hard disk (it has a seek penalty), as Windows
        /// reports it; null when it can't tell (a network drive, an old driver).</summary>
        public static bool? OnHardDisk(string path)
        {
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(path));
                if (root == null || root.Length < 2 || root[1] != ':') return null;
                using (var h = Native.CreateFile(@"\\.\" + root.Substring(0, 2), 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                {
                    if (h.IsInvalid) return null;
                    // STORAGE_PROPERTY_QUERY { StorageDeviceSeekPenaltyProperty (7), PropertyStandardQuery (0) }
                    var query = new byte[12];
                    BitConverter.GetBytes(7).CopyTo(query, 0);
                    var answer = new byte[12]; // DEVICE_SEEK_PENALTY_DESCRIPTOR { Version, Size, IncursSeekPenalty }
                    if (!Native.DeviceIoControl(h, 0x2D1400, query, query.Length, answer, answer.Length, out int got, IntPtr.Zero) || got < 9) return null;
                    return answer[8] != 0;
                }
            }
            catch { return null; }
        }

        public static string Size(long bytes) =>
            bytes >= 1L << 30 ? (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " GB"
          : bytes >= 1L << 20 ? Math.Round(bytes / (double)(1L << 20)) + " MB"
          : bytes > 0 ? Math.Max(1, bytes / 1024) + " KB" : "nothing";

        /// <summary>Every folder larp may keep GTA VI's shaders and pipelines in, for every console it ran as:
        /// cache\ beside the launcher, the folder LARP_CACHE_DIR names for larp run on its own, larp's own
        /// default (%LocalAppData%\larp\cache), and a cache\ in the game folder from larp started there.</summary>
        public static List<string> CacheDirs(Package pkg)
        {
            var dirs = new List<string> { pkg.CacheDir };
            if (pkg.IsDarner || ManagedClient.Owns(pkg)) return dirs;
            void add(string d)
            {
                if (string.IsNullOrWhiteSpace(d)) return;
                try { d = Path.GetFullPath(d.Trim()); } catch { return; }
                if (Directory.Exists(d) && !dirs.Any(x => string.Equals(Path.GetFullPath(x).TrimEnd('\\'), d.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
                    dirs.Add(d);
            }
            foreach (var t in new[] { EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
                try { add(Environment.GetEnvironmentVariable("LARP_CACHE_DIR", t)); } catch { }
            add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "larp", "cache"));
            try { string g = pkg.ReadGameDir(); if (!string.IsNullOrEmpty(g)) add(Path.Combine(g, "cache")); } catch { }
            return dirs;
        }

        public static long CacheSize(Package pkg) => CacheDirs(pkg).Sum(FolderSize);

        /// <summary>Empties every shader cache folder, read-only files included (larp makes them again as the game
        /// runs). Returns how many files couldn't go (in use by another program).</summary>
        public static int ClearCache(Package pkg)
        {
            int left = 0;
            foreach (string dir in CacheDirs(pkg))
            {
                if (!Directory.Exists(dir)) continue;
                foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).ToList())
                    try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); } catch { left++; }
                foreach (string d in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).ToList())
                    try { if (!Directory.EnumerateFileSystemEntries(d).Any()) { File.SetAttributes(d, FileAttributes.Directory); Directory.Delete(d); } } catch { }
            }
            return left;
        }

        // ---------------------------------------------------------------- save backups

        public static string BackupDir(Package pkg) => Path.Combine(pkg.Root, "backups");
        /// <summary>larp's saves as saves-(time).zip, Darner's (its own data folder) as darner-saves-(time).zip: ten of each kept.</summary>
        static string BackupPrefix(Package pkg, string accountId = null) => ManagedClient.Owns(pkg) ? "merged-" + (accountId ?? Accounts.CurrentId(pkg)) + "-saves-" : pkg.IsDarner ? "darner-saves-" : "saves-";
        const int KeepBackups = 10;

        /// <summary>Zips data\ (the game's saves and settings) into backups\saves-....zip and keeps the newest ten.
        /// Returns the zip, or null when there is nothing to back up.</summary>
        public static string BackupSaves(Package pkg) => BackupSaves(pkg, pkg.DataDir, Accounts.CurrentId(pkg));

        internal static string BackupSaves(Package pkg, string data, string accountId)
        {
            if (!Directory.Exists(data) || !Directory.EnumerateFileSystemEntries(data).Any()) return null;
            string dir = BackupDir(pkg);
            Directory.CreateDirectory(dir);
            string zip = Path.Combine(dir, BackupPrefix(pkg, accountId) + DateTime.Now.ToString("yyyy-MM-dd-HHmmss-fffffff", CultureInfo.InvariantCulture) + ".zip");
            string part = zip + ".part";
            if (File.Exists(part)) File.Delete(part);
            if (ManagedClient.Owns(pkg)) ManagedSaveBackup.Create(data, part);
            else ZipFile.CreateFromDirectory(data, part, CompressionLevel.Fastest, false);
            File.Move(part, zip);
            foreach (var old in Backups(pkg, accountId).Skip(KeepBackups)) try { old.Delete(); } catch { }
            return zip;
        }

        /// <summary>The save backups, newest first.</summary>
        public static List<FileInfo> Backups(Package pkg, string accountId = null)
        {
            try
            {
                var d = new DirectoryInfo(BackupDir(pkg));
                return d.Exists ? d.GetFiles(BackupPrefix(pkg, accountId) + "*.zip").OrderByDescending(f => f.Name, StringComparer.Ordinal).ToList() : new List<FileInfo>();
            }
            catch { return new List<FileInfo>(); }
        }

        // ---------------------------------------------------------------- play time

        public static string Duration(TimeSpan t) =>
            t.TotalHours >= 1 ? (int)t.TotalHours + " h " + t.Minutes + " min" : Math.Max(1, (int)Math.Round(t.TotalMinutes)) + " min";

        // ---------------------------------------------------------------- desktop shortcut

        static string Desktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        public static string ShortcutPath => Path.Combine(Desktop, "Ignition.lnk");
        public static string GameShortcutPath => Path.Combine(Desktop, "Grand Theft Auto VI.lnk");

        /// <summary>Ignition started with this starts the game at once (the Grand Theft Auto VI shortcut).</summary>
        public const string PlayArg = "--play";
        /// <summary>Ignition started again by itself (MainForm.Restart): --reopen=x,y,width,height,maximized.</summary>
        public const string ReopenArg = "--reopen";

        static string Exe => Path.GetFullPath(typeof(Tools).Assembly.Location);

        /// <summary>Makes (or remakes) Ignition.lnk on the desktop, pointing at this launcher.</summary>
        public static void CreateShortcut() =>
            WriteShortcut(ShortcutPath, "", Exe + ",0", "Ignition, a launcher for larp");

        /// <summary>Makes (or remakes) "Grand Theft Auto VI" on the desktop: Ignition with --play, so the game starts
        /// through it (play time, Discord), with the game's symbol logo as its icon.</summary>
        public static void CreateGameShortcut(string logoPng)
        {
            string ico = GameIcon(logoPng);
            WriteShortcut(GameShortcutPath, PlayArg, ico != null ? ico + ",0" : Exe + ",0", "Grand Theft Auto VI, started by Ignition");
        }

        /// <summary>The game's symbol logo as an .ico (%LOCALAPPDATA%\Ignition\gta6.ico), written from the picture in
        /// assets\logos or Ignition's own; null when it can't be written.</summary>
        public static string GameIcon(string logoPng)
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ignition");
                Directory.CreateDirectory(dir);
                string ico = Path.Combine(dir, "gta6.ico");
                using (var src = logoPng != null && File.Exists(logoPng) ? (System.Drawing.Image)System.Drawing.Image.FromFile(logoPng)
                                 : System.Drawing.Image.FromStream(EmbeddedArt("logos/symbol_logo.png")))
                    WriteIcon(src, ico);
                return ico;
            }
            catch { return null; }
        }

        /// <summary>A picture embedded from art\ ("logos/symbol_logo.png"). The build names it with the folder's own
        /// separator ("art/logos\symbol_logo.png"), so both are looked for.</summary>
        static Stream EmbeddedArt(string path)
        {
            var asm = typeof(Tools).Assembly;
            string want = "art/" + path;
            string name = asm.GetManifestResourceNames().FirstOrDefault(n => n.Replace('\\', '/').Equals(want, StringComparison.OrdinalIgnoreCase));
            return name != null ? asm.GetManifestResourceStream(name) : throw new FileNotFoundException(want);
        }

        /// <summary>An .ico of the picture at 256, 48, 32 and 16 pixels (PNG inside, as Windows Vista and later read).</summary>
        /// <summary>An icon image as a 32-bit DIB: its header, the pixels bottom-up in BGRA, and an all-clear AND mask
        /// (the alpha decides).</summary>
        static byte[] IconBitmap(System.Drawing.Bitmap bmp)
        {
            int n = bmp.Width, maskRow = ((n + 31) / 32) * 4;
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(40); w.Write(n); w.Write(n * 2); w.Write((short)1); w.Write((short)32);
                w.Write(0); w.Write(n * n * 4 + maskRow * n); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
                for (int y = n - 1; y >= 0; y--)
                    for (int x = 0; x < n; x++)
                    {
                        var c = bmp.GetPixel(x, y);
                        w.Write(c.B); w.Write(c.G); w.Write(c.R); w.Write(c.A);
                    }
                w.Write(new byte[maskRow * n]);
                w.Flush();
                return ms.ToArray();
            }
        }

        static void WriteIcon(System.Drawing.Image src, string path)
        {
            int[] sizes = { 256, 48, 32, 16 };
            var pngs = new List<byte[]>();
            foreach (int n in sizes)
                using (var bmp = new System.Drawing.Bitmap(n, n, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    using (var g = System.Drawing.Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                        float f = Math.Min((float)n / src.Width, (float)n / src.Height);
                        float w = src.Width * f, h = src.Height * f;
                        g.DrawImage(src, (n - w) / 2, (n - h) / 2, w, h);
                    }
                    // PNG for 256; the smaller ones as classic 32-bit bitmaps, which every part of Windows reads (the
                    // taskbar showed a blank icon for PNG-held small sizes)
                    if (n >= 256) using (var ms = new MemoryStream()) { bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png); pngs.Add(ms.ToArray()); }
                    else pngs.Add(IconBitmap(bmp));
                }
            using (var fs = File.Create(path))
            using (var w = new BinaryWriter(fs))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                    w.Write(pngs[i].Length); w.Write(offset);
                    offset += pngs[i].Length;
                }
                foreach (var b in pngs) w.Write(b);
            }
        }

        static void WriteShortcut(string path, string args, string icon, string description)
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows Script Host isn't available.");
            object shell = Activator.CreateInstance(shellType);
            try
            {
                object lnk = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { path });
                var t = lnk.GetType();
                void Set(string name, object value) => t.InvokeMember(name, System.Reflection.BindingFlags.SetProperty, null, lnk, new[] { value });
                Set("TargetPath", Exe);
                Set("Arguments", (ManagedClient.Standalone ? "--independent " : ManagedClient.Selected ? "--merged " : "") + args);
                Set("WorkingDirectory", Path.GetDirectoryName(Exe));
                Set("IconLocation", icon);
                Set("Description", description);
                t.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, lnk, null);
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(lnk);
            }
            finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
        }

        // ---------------------------------------------------------------- release notes

        /// <summary>A release's notes as plain text for a prompt: markdown marks taken out, at most a few lines.</summary>
        public static string PlainNotes(string body, int maxLines = 9, int maxChars = 650)
        {
            if (string.IsNullOrWhiteSpace(body)) return null;
            var lines = new List<string>();
            foreach (string raw in body.Replace("\r", "").Split('\n'))
            {
                string l = raw.Trim();
                if (l.Length == 0 || l.StartsWith("<!--")) continue;
                l = Regex.Replace(l, @"!\[[^\]]*\]\([^)]*\)", "");          // pictures
                l = Regex.Replace(l, @"\[([^\]]+)\]\([^)]*\)", "$1");       // links: their text
                l = Regex.Replace(l, @"^#+\s*", "");                       // headings
                l = Regex.Replace(l, @"^[-*+]\s+", "·  ");                  // list items
                l = l.Replace("**", "").Replace("__", "").Replace("`", "");
                if (l.Length == 0) continue;
                lines.Add(l);
            }
            if (lines.Count == 0) return null;
            var sb = new StringBuilder();
            int n = 0;
            foreach (string l in lines)
            {
                if (n == maxLines || sb.Length + l.Length > maxChars) { sb.Append("…"); break; }
                sb.AppendLine(l);
                n++;
            }
            return sb.ToString().TrimEnd();
        }
    }
}
