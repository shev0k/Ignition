// ReShade (reshade.me, by crosire): effects drawn over the game's picture. larp draws with Direct3D 12 and loads
// dxgi.dll, so ReShade goes into bin\ beside larp.exe as dxgi.dll; ReShade.ini beside it holds its settings. Ignition
// downloads the setup exe from reshade.me and takes ReShade64.dll out of the zip appended to it (the exe is never run).
// Effects come in packages, the same list ReShade's own setup offers (EffectPackages.ini in crosire/reshade-shaders):
// each is downloaded from its GitHub repository into bin\reshade-shaders\, as the setup does it. A look is a preset
// file Ignition writes into bin\reshade-presets\. Turning ReShade off renames dxgi.dll to dxgi.dll.off.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace Ignition
{
    static class ReShade
    {
        public const string Site = "https://reshade.me";
        const string PackageList = "https://raw.githubusercontent.com/crosire/reshade-shaders/list/EffectPackages.ini";
        static readonly Regex SetupLink = new Regex(@"/downloads/ReShade_Setup_(\d+\.\d+\.\d+)\.exe", RegexOptions.IgnoreCase);
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        static string Dll(Package p) => Path.Combine(p.ModBin, "dxgi.dll");
        static string DllOff(Package p) => Dll(p) + ".off";
        public static string Ini(Package p) => Path.Combine(p.ModBin, "ReShade.ini");
        static string Shaders(Package p) => Path.Combine(p.ModBin, "reshade-shaders");
        /// <summary>Where ReShade looks for effects (EffectSearchPaths): the packages' and the player's own .fx files.</summary>
        public static string EffectsFolder(Package p) => Path.Combine(Shaders(p), "Shaders");
        static string Manifests(Package p) => Path.Combine(Shaders(p), ".ignition");
        static string Looks(Package p) => Path.Combine(p.ModBin, "reshade-presets");
        public static string Folder(Package p) => p.ModBin;
        /// <summary>The folder ReShade goes in, as the player knows it, and the layer it is set up for.</summary>
        public static string FolderName(Package p) => p.IsDarner ? "darner\\" : "bin\\";
        public static string LayerName(Package p) => p.IsDarner ? "Darner" : "larp";

        /// <summary>Whether a DLL is ReShade (by its file details).</summary>
        static bool IsReShade(string file)
        {
            if (!File.Exists(file)) return false;
            try
            {
                var v = FileVersionInfo.GetVersionInfo(file);
                return (v.ProductName ?? "").IndexOf("ReShade", StringComparison.OrdinalIgnoreCase) >= 0
                    || (v.FileDescription ?? "").IndexOf("ReShade", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch { return false; }
        }

        public static bool Installed(Package p) => IsReShade(Dll(p)) || IsReShade(DllOff(p)) || IsReShade(Dll(p) + ModsHold.Ext);
        public static bool Enabled(Package p) => IsReShade(Dll(p));
        /// <summary>A dxgi.dll in bin\ that isn't ReShade (another tool's): Ignition leaves it alone.</summary>
        public static bool Foreign(Package p) => File.Exists(Dll(p)) && !IsReShade(Dll(p));

        public static Version InstalledVersion(Package p)
        {
            string f = File.Exists(Dll(p)) ? Dll(p) : File.Exists(DllOff(p)) ? DllOff(p) : Dll(p) + ModsHold.Ext;
            try { var v = FileVersionInfo.GetVersionInfo(f); return new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart); }
            catch { return null; }
        }

        static HttpWebRequest Request(string url)
        {
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = "Ignition-launcher";
            r.Timeout = 15000;
            r.ReadWriteTimeout = 30000;
            r.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            return r;
        }

        static string GetText(string url)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            using (var resp = Request(url).GetResponse())
            using (var rd = new StreamReader(resp.GetResponseStream()))
                return rd.ReadToEnd();
        }

        /// <summary>The newest ReShade on reshade.me (the setup without add-on support, which works with every
        /// game), or null when the site can't be read.</summary>
        public static (Version Version, string Url)? Latest()
        {
            var best = default((Version, string)?);
            foreach (Match m in SetupLink.Matches(GetText(Site + "/")))
                if (Version.TryParse(m.Groups[1].Value, out var v) && (best == null || v > best.Value.Item1))
                    best = (v, Site + m.Value);
            return best;
        }

        // ---------------------------------------------------------------- installing

        /// <summary>Downloads ReShade's setup and puts ReShade64.dll into bin\ as dxgi.dll (over an older ReShade; off
        /// stays off). ReShade.ini is written the first time, and kept after that.</summary>
        public static void Install(Package p, Version version, string url, Action<double> progress, CancellationToken cancel)
        {
            if (Foreign(p)) throw new InvalidOperationException(L.F("{0} already has a dxgi.dll that isn't ReShade. Remove it first.", FolderName(p)));
            string file = GitHub.Download(new GitHub.Asset { Name = "ReShade_Setup_" + version + ".exe", Url = url }, progress, cancel);
            byte[] dll = ReShade64From(file);
            bool wasOff = File.Exists(DllOff(p)) && !File.Exists(Dll(p));
            string target = wasOff ? DllOff(p) : Dll(p), part = target + ".part";
            ManagedModTransaction.Before(target); ManagedModTransaction.Before(part);
            File.WriteAllBytes(part, dll);
            if (!IsReShade(part)) { File.Delete(part); throw new InvalidDataException(L.T("The download from reshade.me isn't ReShade.")); }
            if (File.Exists(target)) File.Delete(target);
            File.Move(part, target);
            try { File.Delete(file); } catch { }
            Configure(p);
        }

        /// <summary>ReShade64.dll out of the setup exe: a zip is appended to it, with offsets counted from the zip's own
        /// start, so the zip is cut out first.</summary>
        static byte[] ReShade64From(string setup)
        {
            byte[] all = File.ReadAllBytes(setup);
            int end = -1;
            for (int i = all.Length - 22; i >= Math.Max(0, all.Length - 65557); i--)
                if (all[i] == 0x50 && all[i + 1] == 0x4B && all[i + 2] == 5 && all[i + 3] == 6) { end = i; break; }
            if (end < 0) throw new InvalidDataException(L.T("The download from reshade.me isn't ReShade."));
            long dirSize = BitConverter.ToUInt32(all, end + 12), dirAt = BitConverter.ToUInt32(all, end + 16);
            long start = end - dirSize - dirAt;
            if (start < 0 || start >= end) throw new InvalidDataException(L.T("The download from reshade.me isn't ReShade."));
            using (var zip = new ZipArchive(new MemoryStream(all, (int)start, all.Length - (int)start), ZipArchiveMode.Read))
            {
                var e = zip.Entries.FirstOrDefault(x => x.FullName.Equals("ReShade64.dll", StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidDataException(L.T("The download from reshade.me isn't ReShade."));
                using (var s = e.Open())
                using (var m = new MemoryStream())
                {
                    s.CopyTo(m);
                    return m.ToArray();
                }
            }
        }

        /// <summary>ReShade.ini as Ignition sets it up: its effects and textures under reshade-shaders\, Home opens its
        /// menu, Scroll Lock turns the effects on and off, Print Screen saves a screenshot (PNG, into Pictures\Grand
        /// Theft Auto VI), only the effects in use are compiled, the controller is left to the game, and ReShade's
        /// tutorial is skipped. An existing ReShade.ini keeps its values; only missing ones are added.</summary>
        static void Configure(Package p)
        {
            string ini = Ini(p);
            void Default(string section, string key, string value) { if (Get(ini, section, key) == null) Set(ini, section, key, value); }
            Default("GENERAL", "EffectSearchPaths", @".\reshade-shaders\Shaders\**");
            Default("GENERAL", "TextureSearchPaths", @".\reshade-shaders\Textures\**");
            Default("GENERAL", "PresetPath", @".\ReShadePreset.ini");
            Default("GENERAL", "PerformanceMode", "0");
            Default("GENERAL", "SkipLoadingDisabledEffects", "1");
            Default("INPUT", "KeyOverlay", "36,0,0,0");
            Default("INPUT", "KeyEffects", "145,0,0,0");
            Default("INPUT", "KeyScreenshot", "44,0,0,0");
            Default("INPUT", "GamepadNavigation", "0");
            Default("OVERLAY", "TutorialProgress", "4");
            Default("OVERLAY", "ShowFPS", "0");
            Default("SCREENSHOT", "SavePath", DefaultScreenshots);
            Default("SCREENSHOT", "FileFormat", "1");
        }

        public static string DefaultScreenshots =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Grand Theft Auto VI");

        /// <summary>The VISE switch takes ReShade with it: off (<paramref name="pause"/>), a ReShade that is on goes off and
        /// is remembered (launcher.ini's reshade_paused); VISE back on, it comes back.</summary>
        public static void Pause(Package p, bool pause)
        {
            string key = p.ModKey("reshade_paused");
            if (pause)
            {
                if (!Enabled(p)) return;
                SetEnabled(p, false);
                Package.WriteIni(p.LauncherIni, new Dictionary<string, string> { [key] = "1" });
            }
            else if (Paused(p))
            {
                Package.WriteIni(p.LauncherIni, new Dictionary<string, string> { [key] = "" });
                if (Installed(p)) SetEnabled(p, true);
            }
        }

        /// <summary>Whether ReShade is off because VISE was turned off.</summary>
        public static bool Paused(Package p) => Package.ReadIni(p.LauncherIni).TryGetValue(p.ModKey("reshade_paused"), out string v) && v == "1";

        /// <summary>ReShade turned on or off by hand, or taken out: no longer waiting for VISE.</summary>
        public static void ForgetPause(Package p)
        {
            if (Paused(p)) Package.WriteIni(p.LauncherIni, new Dictionary<string, string> { [p.ModKey("reshade_paused")] = "" });
        }

        public static void SetEnabled(Package p, bool on)
        {
            string from = on ? DllOff(p) : Dll(p), to = on ? Dll(p) : DllOff(p);
            if (!IsReShade(from)) return;
            if (File.Exists(to) && ManagedClient.Owns(p)) throw new IOException("A file already occupies the destination. Preserve or move it first: " + to);
            ManagedModTransaction.Before(from); ManagedModTransaction.Before(to);
            if (File.Exists(to)) File.Delete(to);
            File.Move(from, to);
        }

        /// <summary>Takes ReShade out of bin\: its DLL, settings, log, effects and looks go to the Recycle Bin.</summary>
        public static void Uninstall(Package p)
        {
            if (ManagedClient.Owns(p))
            {
                if (Directory.Exists(Manifests(p)))
                    foreach (string manifest in Directory.GetFiles(Manifests(p), "*.txt"))
                        RemoveEffects(p, manifest);
                foreach (string dll in new[] { Dll(p), DllOff(p) })
                    if (IsReShade(dll)) { ManagedModTransaction.Before(dll); Recycle(dll); }
                return; // the player owns their settings, edited effects and presets
            }
            foreach (string f in new[] { Dll(p), DllOff(p) }) if (IsReShade(f)) Recycle(f);
            foreach (string f in new[] { Ini(p), Path.Combine(p.ModBin, "ReShadePreset.ini"), Path.Combine(p.ModBin, "ReShade.log") }) if (File.Exists(f)) Recycle(f);
            foreach (string d in new[] { Shaders(p), Looks(p) }) if (Directory.Exists(d)) Recycle(d);
        }

        static void Recycle(string path)
        {
            const Microsoft.VisualBasic.FileIO.UIOption quiet = Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs;
            const Microsoft.VisualBasic.FileIO.RecycleOption bin = Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin;
            if (Directory.Exists(path)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, quiet, bin);
            else Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, quiet, bin);
        }

        /// <summary>A full larp update replaces bin\ as a whole: ReShade's files come along from the old one.</summary>
        public static void CarryOver(string oldBin, string newBin)
        {
            foreach (string name in new[] { "dxgi.dll", "dxgi.dll.off" })
            {
                string from = Path.Combine(oldBin, name), to = Path.Combine(newBin, name);
                if (IsReShade(from) && !File.Exists(Path.Combine(newBin, "dxgi.dll")) && !File.Exists(to)) File.Copy(from, to);
            }
            foreach (string name in new[] { "ReShade.ini", "ReShadePreset.ini" })
            {
                string from = Path.Combine(oldBin, name), to = Path.Combine(newBin, name);
                if (File.Exists(from) && !File.Exists(to)) File.Copy(from, to);
            }
            foreach (string name in new[] { "reshade-shaders", "reshade-presets" })
            {
                string from = Path.Combine(oldBin, name), to = Path.Combine(newBin, name);
                if (Directory.Exists(from) && !Directory.Exists(to)) CopyTree(from, to);
            }
        }

        static void CopyTree(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
            foreach (string d in Directory.GetDirectories(from)) CopyTree(d, Path.Combine(to, Path.GetFileName(d)));
        }

        // ---------------------------------------------------------------- ReShade.ini (sections, key=value)

        public static string Get(string path, string section, string key)
        {
            if (!File.Exists(path)) return null;
            string current = "";
            foreach (string raw in File.ReadAllLines(path))
            {
                string t = raw.Trim();
                if (t.StartsWith("[") && t.EndsWith("]")) { current = t.Substring(1, t.Length - 2).Trim(); continue; }
                int eq = t.IndexOf('=');
                if (eq > 0 && current.Equals(section, StringComparison.OrdinalIgnoreCase) && t.Substring(0, eq).Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                    return t.Substring(eq + 1).Trim();
            }
            return null;
        }

        public static void Set(string path, string section, string key, string value)
        {
            var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();
            int start = lines.FindIndex(l => l.Trim().Equals("[" + section + "]", StringComparison.OrdinalIgnoreCase));
            string line = key + "=" + value;
            if (start < 0)
            {
                while (lines.Count > 0 && lines[lines.Count - 1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
                if (lines.Count > 0) lines.Add("");
                lines.Add("[" + section + "]");
                lines.Add(line);
            }
            else
            {
                int end = start + 1;
                while (end < lines.Count && !lines[end].TrimStart().StartsWith("[")) end++;
                int at = -1;
                for (int i = start + 1; i < end; i++)
                {
                    int eq = lines[i].IndexOf('=');
                    if (eq > 0 && lines[i].Substring(0, eq).Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) { at = i; break; }
                }
                if (at >= 0) lines[at] = line;
                else
                {
                    int last = end;
                    while (last > start + 1 && lines[last - 1].Trim().Length == 0) last--;
                    lines.Insert(last, line);
                }
            }
            ManagedModTransaction.Before(path);
            File.WriteAllText(path, string.Join("\r\n", lines) + "\r\n", Utf8);
        }

        /// <summary>A key as ReShade.ini keeps it ("36,0,0,0": the key, then Ctrl, Shift and Alt), as its key code.</summary>
        public static int KeyOf(Package p, string name, int fallback)
        {
            string v = Get(Ini(p), "INPUT", name);
            return v != null && int.TryParse(v.Split(',')[0].Trim(), out int k) ? k : fallback;
        }

        public static void SetKey(Package p, string name, int key) => Set(Ini(p), "INPUT", name, key + ",0,0,0");

        // ---------------------------------------------------------------- effect packages

        public sealed class EffectPackage
        {
            public string Name, Description, InstallPath, TextureInstallPath, DownloadUrl, RepositoryUrl;
            public bool Required;
            public string[] DenyEffectFiles = new string[0];
            /// <summary>The file name its manifest is kept under in reshade-shaders\.ignition\.</summary>
            public string Key => Regex.Replace(Name, @"[^A-Za-z0-9]+", "-").Trim('-');
        }

        public static bool HasPackageCache => File.Exists(ListCache);

        static string ListCache => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ignition", "reshade", "EffectPackages.ini");

        /// <summary>ReShade's list of effect packages, read from GitHub (the last copy when it can't be reached; null
        /// when there is none). <paramref name="fresh"/> false takes the copy kept here when there is one.</summary>
        public static List<EffectPackage> Packages(bool fresh)
        {
            string text = null;
            if (!fresh && File.Exists(ListCache)) try { text = File.ReadAllText(ListCache); } catch { }
            if (text == null)
            {
                try
                {
                    text = GetText(PackageList);
                    try { Directory.CreateDirectory(Path.GetDirectoryName(ListCache)); File.WriteAllText(ListCache, text, Utf8); } catch { }
                }
                catch { if (File.Exists(ListCache)) text = File.ReadAllText(ListCache); else throw; }
            }
            var list = new List<EffectPackage>();
            EffectPackage cur = null;
            foreach (string raw in text.Split('\n'))
            {
                string t = raw.Trim();
                if (t.StartsWith("[")) { cur = new EffectPackage(); list.Add(cur); continue; }
                int eq = t.IndexOf('=');
                if (cur == null || eq <= 0) continue;
                string k = t.Substring(0, eq).Trim(), v = t.Substring(eq + 1).Trim();
                switch (k)
                {
                    case "PackageName": cur.Name = v; break;
                    case "PackageDescription": cur.Description = v; break;
                    case "InstallPath": cur.InstallPath = v; break;
                    case "TextureInstallPath": cur.TextureInstallPath = v; break;
                    case "DownloadUrl": cur.DownloadUrl = v; break;
                    case "RepositoryUrl": cur.RepositoryUrl = v; break;
                    case "Required": cur.Required = v == "1"; break;
                    case "DenyEffectFiles": cur.DenyEffectFiles = v.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToArray(); break;
                }
            }
            // only packages that download from https and install under reshade-shaders\
            return list.Where(x => x.Name != null && x.DownloadUrl != null && x.DownloadUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                                   && Inside(x.InstallPath) && (x.TextureInstallPath == null || Inside(x.TextureInstallPath))).ToList();
        }

        static bool Inside(string rel) => rel != null && rel.Replace('/', '\\').StartsWith(@".\reshade-shaders\", StringComparison.OrdinalIgnoreCase) && !rel.Contains("..");

        public const string Standard = "Standard effects", SweetFX = "SweetFX by CeeJay.dk";

        public static bool HasPackage(Package p, EffectPackage e) => File.Exists(Path.Combine(Manifests(p), e.Key + ".txt"));
        public static bool HasPackage(Package p, string name) =>
            File.Exists(Path.Combine(Manifests(p), Regex.Replace(name, @"[^A-Za-z0-9]+", "-").Trim('-') + ".txt"));

        static readonly string[] NeverCopied = { ".exe", ".dll", ".addon", ".addon32", ".addon64", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".msi", ".com", ".scr" };

        /// <summary>Downloads a package and puts its effects and textures where the package says, as ReShade's setup
        /// does: the zip's Shaders and Textures folders (or the folders holding its .fx files and pictures), without the
        /// effects the list denies and without programs. The files it brought are listed in reshade-shaders\.ignition\.</summary>
        public static void InstallPackage(Package p, EffectPackage e, Action<double> progress, CancellationToken cancel)
        {
            string file = GitHub.Download(new GitHub.Asset { Name = "reshade-" + e.Key + ".zip", Url = e.DownloadUrl }, progress, cancel);
            string temp = Path.Combine(GitHub.DownloadDir, "reshade-" + e.Key);
            try
            {
                if (Directory.Exists(temp)) Directory.Delete(temp, true);
                ZipFile.ExtractToDirectory(file, temp);
                var effects = Directory.GetFiles(temp, "*.fx", SearchOption.AllDirectories);
                string fxDir = Directory.EnumerateDirectories(temp, "Shaders", SearchOption.AllDirectories).FirstOrDefault()
                               ?? effects.Select(Path.GetDirectoryName).OrderBy(x => x.Length).FirstOrDefault();
                string texDir = Directory.EnumerateDirectories(temp, "Textures", SearchOption.AllDirectories).FirstOrDefault()
                                ?? new[] { "*.png", "*.jpg", "*.jpeg" }.SelectMany(x => Directory.EnumerateFiles(temp, x, SearchOption.AllDirectories))
                                       .Select(Path.GetDirectoryName).OrderBy(x => x.Length).FirstOrDefault();
                if (fxDir == null) throw new InvalidDataException(L.F("{0} has no effects in it.", e.Name));
                foreach (string deny in e.DenyEffectFiles)
                    foreach (string f in Directory.GetFiles(fxDir, deny, SearchOption.AllDirectories)) File.Delete(f);
                var copied = new List<string>();
                var hashes = ManagedClient.Owns(p) ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) : null;
                string manifest = Path.Combine(Manifests(p), e.Key + ".txt");
                var prior = hashes == null ? null : EffectHashes(manifest);
                Copy(fxDir, Path.GetFullPath(Path.Combine(p.ModBin, e.InstallPath)), p, copied, hashes, prior, manifest, cancel);
                if (texDir != null && e.TextureInstallPath != null && !texDir.StartsWith(fxDir + "\\", StringComparison.OrdinalIgnoreCase))
                    Copy(texDir, Path.GetFullPath(Path.Combine(p.ModBin, e.TextureInstallPath)), p, copied, hashes, prior, manifest, cancel);
                Directory.CreateDirectory(Manifests(p));
                if (hashes != null)
                {
                    if (File.Exists(manifest)) RemoveEffects(p, manifest, new HashSet<string>(copied, StringComparer.OrdinalIgnoreCase));
                    ManagedModTransaction.Before(manifest + ".json");
                    File.WriteAllText(manifest + ".json", new JavaScriptSerializer().Serialize(hashes), Utf8);
                }
                ManagedModTransaction.Before(manifest);
                File.WriteAllLines(manifest, copied, Utf8);
            }
            finally
            {
                try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
                try { File.Delete(file); } catch { }
            }
        }

        static Dictionary<string, string> EffectHashes(string manifest)
        {
            string path = ManagedOverlay.CheckedPath(manifest + ".json");
            return File.Exists(path) ? new Dictionary<string, string>(new JavaScriptSerializer().Deserialize<Dictionary<string, string>>(File.ReadAllText(path)), StringComparer.OrdinalIgnoreCase)
                                     : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        static void Copy(string from, string to, Package pkg, List<string> copied, Dictionary<string, string> hashes, Dictionary<string, string> prior, string manifest, CancellationToken cancel)
        {
            string bin = pkg.ModBin;
            string root = Path.GetFullPath(Path.Combine(bin, "reshade-shaders")) + "\\";
            foreach (string f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                cancel.ThrowIfCancellationRequested();
                if (NeverCopied.Contains(Path.GetExtension(f).ToLowerInvariant())) continue;
                string dest = Path.GetFullPath(Path.Combine(to, f.Substring(from.Length).TrimStart('\\')));
                if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                if (ManagedClient.Under(dest, Manifests(pkg))) throw new IOException("An effect package cannot replace its own receipts.");
                string relative = dest.Substring(bin.TrimEnd('\\').Length + 1);
                if (hashes != null)
                {
                    ManagedOverlay.CheckedPath(dest);
                    string incoming = ModInstaller.HashFile(f);
                    if (File.Exists(dest))
                    {
                        string current = ModInstaller.HashFile(dest);
                        if (!prior.TryGetValue(relative, out string expected))
                        {
                            if (current != incoming) throw new IOException("An existing effect uses this path. Preserve or move it first: " + dest);
                            // Identical files may belong to another package or to the player. A package only
                            // takes ownership if another installed package already records the same bytes.
                            if (Directory.Exists(Manifests(pkg)) && Directory.GetFiles(Manifests(pkg), "*.txt")
                                .Any(m => EffectHashes(m).TryGetValue(relative, out string h) && h == incoming))
                                hashes[relative] = incoming;
                            copied.Add(relative);
                            continue;
                        }
                        if (current != expected) throw new IOException("This installed effect has changed. Preserve or move it first: " + dest);
                        if (current != incoming && Directory.GetFiles(Manifests(pkg), "*.txt").Any(m =>
                            !ManagedClient.Same(m, manifest) && File.ReadAllLines(m).Contains(relative, StringComparer.OrdinalIgnoreCase)))
                            throw new IOException("Another effect package owns " + dest);
                    }
                    hashes[relative] = incoming;
                }
                ManagedModTransaction.Before(dest);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(f, dest, true);
                copied.Add(relative);
            }
        }

        /// <summary>Takes a package's files out (those another installed package also brought stay).</summary>
        public static void RemovePackage(Package p, EffectPackage e)
        {
            RemoveEffects(p, Path.Combine(Manifests(p), e.Key + ".txt"));
        }

        static void RemoveEffects(Package p, string manifest, HashSet<string> retained = null)
        {
            if (!File.Exists(manifest)) return;
            var hashes = ManagedClient.Owns(p) ? EffectHashes(manifest) : null;
            var others = new HashSet<string>(Directory.GetFiles(Manifests(p), "*.txt")
                .Where(m => !m.Equals(manifest, StringComparison.OrdinalIgnoreCase)).SelectMany(File.ReadAllLines), StringComparer.OrdinalIgnoreCase);
            foreach (string rel in File.ReadAllLines(manifest))
            {
                if (others.Contains(rel) || retained?.Contains(rel) == true || rel.Contains("..")) continue;
                string f = Path.GetFullPath(Path.Combine(p.ModBin, rel));
                if (!ManagedClient.Under(f, Shaders(p)) || ManagedClient.Under(f, Manifests(p))) throw new IOException("Invalid effect package path: " + rel);
                if (hashes != null)
                {
                    ManagedOverlay.CheckedPath(f);
                    if (!File.Exists(f) || !hashes.TryGetValue(rel, out string expected) || expected != ModInstaller.HashFile(f)) continue;
                }
                ManagedModTransaction.Before(f);
                if (File.Exists(f)) File.Delete(f);
            }
            ManagedModTransaction.Before(manifest);
            File.Delete(manifest);
            if (hashes != null && File.Exists(manifest + ".json"))
            {
                ManagedModTransaction.Before(manifest + ".json");
                File.Delete(manifest + ".json");
            }
        }

        // ---------------------------------------------------------------- looks

        /// <summary>The looks Ignition offers: a preset each, written into reshade-presets\ the first time it's picked
        /// (changes made in ReShade's menu in the game are saved into it and kept). All but None use SweetFX's effects.
        /// "own" is ReShade's own preset file, ReShadePreset.ini, for effects set up in the game.</summary>
        public static readonly string[] LookIds = { "none", "sharp", "vivid", "cinematic", "own" };

        static string LookFile(string id) => @".\reshade-presets\Ignition-" + id + ".ini";

        public static bool LookNeedsSweetFX(string id) => id == "sharp" || id == "vivid" || id == "cinematic";

        /// <summary>The look ReShade.ini points at: one of Ignition's, or "own" for any other preset.</summary>
        public static string CurrentLook(Package p)
        {
            string path = Get(Ini(p), "GENERAL", "PresetPath") ?? "";
            foreach (string id in LookIds)
                if (id != "own" && path.Equals(LookFile(id), StringComparison.OrdinalIgnoreCase)) return id;
            return "own";
        }

        public static void SetLook(Package p, string id)
        {
            if (id == "own") { Set(Ini(p), "GENERAL", "PresetPath", @".\ReShadePreset.ini"); return; }
            string file = Path.GetFullPath(Path.Combine(p.ModBin, LookFile(id)));
            if (!File.Exists(file))
            {
                ManagedModTransaction.Before(file);
                Directory.CreateDirectory(Looks(p));
                File.WriteAllText(file, LookText(id), Utf8);
            }
            Set(Ini(p), "GENERAL", "PresetPath", LookFile(id));
        }

        static string LookText(string id)
        {
            switch (id)
            {
                case "sharp":
                    return "Techniques=ContrastAdaptiveSharpen@CAS.fx\r\nTechniqueSorting=ContrastAdaptiveSharpen@CAS.fx\r\n\r\n"
                         + "[CAS.fx]\r\nContrast=0.000000\r\nSharpening=0.600000\r\n";
                case "vivid":
                    return "Techniques=Vibrance@Vibrance.fx,Curves@Curves.fx,ContrastAdaptiveSharpen@CAS.fx\r\n"
                         + "TechniqueSorting=Vibrance@Vibrance.fx,Curves@Curves.fx,ContrastAdaptiveSharpen@CAS.fx\r\n\r\n"
                         + "[CAS.fx]\r\nContrast=0.000000\r\nSharpening=0.400000\r\n\r\n"
                         + "[Curves.fx]\r\nContrast=0.150000\r\nFormula=4\r\nMode=0\r\n\r\n"
                         + "[Vibrance.fx]\r\nVibrance=0.250000\r\nVibranceRGBBalance=1.000000,1.000000,1.000000\r\nVibrance_Luma=0\r\n";
                case "cinematic":
                    return "Techniques=Tonemap@Tonemap.fx,Curves@Curves.fx,Vignette@Vignette.fx,FilmGrain@FilmGrain.fx\r\n"
                         + "TechniqueSorting=Tonemap@Tonemap.fx,Curves@Curves.fx,Vignette@Vignette.fx,FilmGrain@FilmGrain.fx\r\n\r\n"
                         + "[Curves.fx]\r\nContrast=0.250000\r\nFormula=4\r\nMode=0\r\n\r\n"
                         + "[FilmGrain.fx]\r\nIntensity=0.150000\r\nMean=0.500000\r\nSignalToNoiseRatio=6\r\nVariance=0.400000\r\n\r\n"
                         + "[Tonemap.fx]\r\nBleach=0.100000\r\nDefog=0.000000\r\nExposure=0.000000\r\nFogColor=0.000000,0.000000,1.000000\r\nGamma=1.000000\r\nSaturation=-0.100000\r\n\r\n"
                         + "[Vignette.fx]\r\nAmount=-0.500000\r\nCenter=0.500000,0.500000\r\nRadius=1.600000\r\nRatio=1.000000\r\nSlope=2\r\nType=0\r\n";
                default:
                    return "Techniques=\r\nTechniqueSorting=\r\n";
            }
        }
    }
}
