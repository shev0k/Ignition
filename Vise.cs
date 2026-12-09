// VISE (VI Script Extender, github.com/letilav0/VISE): the mod loader the Mods tab installs mods for. It lives in
// bin\ beside larp.exe: xinput1_4.dll (a proxy the game loads) starts vise_core.dll, which loads plugins\*.asi,
// scripts\*.luau and the loose overrides in mods\. Turning mods off renames the proxy to xinput1_4.dll.off, so
// nothing of VISE (and no mod) loads; turning them on renames it back.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Ignition
{
    static class Vise
    {
        public const string Repo = "letilav0/VISE";
        static readonly Regex BundleAsset = new Regex(@"^VISE-Runner-Bundle-(\d+(?:\.\d+){1,3})-windows-x64\.zip$", RegexOptions.IgnoreCase);
        // the bundle's files that aren't VISE's own: left out of bin\
        static readonly string[] Skip = { "README.md", "SHA256SUMS.txt" };

        static string Proxy(Package p) => Path.Combine(p.ModBin, "xinput1_4.dll");
        static string ProxyOff(Package p) => Proxy(p) + ".off";

        internal static string Folder(Package p) => ManagedClient.Owns(p) ? Path.Combine(p.ModBin, "vise") : p.ModBin;
        internal static string MissingComponent(Package p) => new[] { "vise_core.dll", @"plugins\vise-menu.asi", @"plugins\vise-luau.asi", @"plugins\vise-vfs.asi" }
            .FirstOrDefault(name => !File.Exists(Path.Combine(Folder(p), name)));
        public static bool Installed(Package p) => ManagedClient.Owns(p)
            ? MissingComponent(p) == null
            : File.Exists(Path.Combine(p.ModBin, "vise_core.dll")) && (File.Exists(Proxy(p)) || File.Exists(ProxyOff(p)) || File.Exists(Proxy(p) + ModsHold.Ext));
        public static bool Enabled(Package p) => ManagedClient.Owns(p) ? Installed(p) :
            File.Exists(Proxy(p)) && File.Exists(Path.Combine(p.ModBin, "vise_core.dll"));

        public static string InstalledVersion(Package p) =>
            Package.ReadIni(p.LauncherIni).TryGetValue(p.ModKey("vise_version"), out string v) && v.Length > 0 ? v : null;

        /// <summary>vise-mnk.ini, the settings of VISE's own mouse-and-keyboard plugin (vise-mnk.asi).</summary>
        static string MnkIni(Package p) => Path.Combine(Folder(p), "plugins", "vise-mnk.ini");

        /// <summary>Turns VISE's own mouse and keyboard (vise-mnk.asi) on or off. It feeds a virtual Xbox pad from the mouse
        /// and keys; larp has mouse and keyboard of its own and takes that pad for a real one, so with both the camera
        /// jitters, the prompts flip between keys and pad buttons and presses go in twice. Ignition keeps it off unless
        /// the player turns it on (Controls). Nothing is written when VISE or the plugin isn't there.</summary>
        public static void SetMnk(Package p, bool on)
        {
            if (ManagedClient.Owns(p) || !Installed(p) || !File.Exists(Path.Combine(p.ModBin, "plugins", "vise-mnk.asi"))) return;
            string ini = MnkIni(p), want = on ? "1" : "0";
            if (File.Exists(ini) && Package.ReadIni(ini).TryGetValue("enabled", out string now)
                && (now.Trim() == want || (on && now.Trim().ToLowerInvariant() is string t && (t == "true" || t == "yes" || t == "on")))) return;
            Package.WriteIni(ini, new Dictionary<string, string> { ["enabled"] = want });
        }

        /// <summary>Turns VISE, and so every mod it loads, on or off.</summary>
        public static void SetEnabled(Package p, bool on)
        {
            if (ManagedClient.Owns(p)) throw new InvalidOperationException("Use VI-Clients startup settings to change managed VISE.");
            string from = on ? ProxyOff(p) : Proxy(p), to = on ? Proxy(p) : ProxyOff(p);
            if (!File.Exists(from)) return;
            if (File.Exists(to) && ManagedClient.Owns(p)) throw new IOException("A file already occupies the destination. Preserve or move it first: " + to);
            ManagedModTransaction.Before(from); ManagedModTransaction.Before(to);
            if (File.Exists(to)) File.Delete(to);
            File.Move(from, to);
        }

        // what VISE's bundle puts in bin\, besides what it writes there itself (vise.log)
        static readonly string[] OwnFiles = { "xinput1_4.dll", "xinput1_4.dll.off", "vise_core.dll", "vise.ini", "vise.log", "Install-VISE.cmd" };
        static readonly string[] OwnFolders = { "plugins", "scripts", "profiles", "mods", "sdk", "tools" };

        /// <summary>A full larp update replaces bin\: VISE and its folders (with the mods in them) come along from the
        /// old one, where the new build has nothing of the same name.</summary>
        public static void CarryOver(string oldBin, string newBin)
        {
            if (!File.Exists(Path.Combine(oldBin, "vise_core.dll"))) return;
            foreach (string name in OwnFiles)
            {
                string from = Path.Combine(oldBin, name), to = Path.Combine(newBin, name);
                if (File.Exists(from) && !File.Exists(to)) File.Copy(from, to);
            }
            foreach (string name in OwnFolders)
                if (Directory.Exists(Path.Combine(oldBin, name))) Merge(Path.Combine(oldBin, name), Path.Combine(newBin, name));
        }

        static void Merge(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string f in Directory.GetFiles(from)) { string t = Path.Combine(to, Path.GetFileName(f)); if (!File.Exists(t)) File.Copy(f, t); }
            foreach (string d in Directory.GetDirectories(from)) Merge(d, Path.Combine(to, Path.GetFileName(d)));
        }

        /// <summary>The newest VISE release with a Windows bundle, or null.</summary>
        public static (Version Version, GitHub.Asset Asset)? Latest(bool fresh)
        {
            (Version, GitHub.Asset)? best = null;
            foreach (var r in GitHub.Releases(Repo, fresh))
            {
                if (r.Prerelease) continue;
                foreach (var a in r.Assets)
                {
                    var m = BundleAsset.Match(a.Name);
                    if (m.Success && Version.TryParse(m.Groups[1].Value, out var v) && (best == null || v > best.Value.Item1)) best = (v, a);
                }
            }
            return best;
        }

        /// <summary>Downloads the bundle and puts VISE in bin\ (over an older one). vise.ini is kept when there is one,
        /// and VISE stays off when it was off.</summary>
        public static void Install(Package p, Version version, GitHub.Asset asset, Action<double> progress, CancellationToken cancel)
        {
            if (ManagedClient.Owns(p)) throw new InvalidOperationException("Use VI-Clients updates to repair or update the packaged VISE runtime.");
            string file = GitHub.Download(asset, progress, cancel);
            bool wasOff = File.Exists(ProxyOff(p)) && !File.Exists(Proxy(p));
            using (var zip = ZipFile.OpenRead(file))
            {
                var entries = zip.Entries.Where(e => e.Name.Length > 0).ToList();
                // the files sit in one folder named after the bundle: take it off
                string top = entries.Select(e => e.FullName.Replace('\\', '/').Split('/')[0]).Distinct().Count() == 1 && entries.All(e => e.FullName.Contains("/"))
                    ? entries[0].FullName.Replace('\\', '/').Split('/')[0] + "/" : "";
                string bin = Path.GetFullPath(p.ModBin).TrimEnd('\\') + "\\";
                foreach (var e in entries)
                {
                    cancel.ThrowIfCancellationRequested();
                    string rel = e.FullName.Replace('\\', '/').Substring(top.Length);
                    if (Skip.Contains(rel, StringComparer.OrdinalIgnoreCase) || rel.StartsWith("licenses/", StringComparison.OrdinalIgnoreCase)) continue;
                    string target = Path.GetFullPath(Path.Combine(p.ModBin, rel.Replace('/', '\\')));
                    if (!target.StartsWith(bin, StringComparison.OrdinalIgnoreCase)) continue;
                    if (rel.Equals("vise.ini", StringComparison.OrdinalIgnoreCase) && File.Exists(target)) continue; // the player's own settings
                    if (rel.Equals("xinput1_4.dll", StringComparison.OrdinalIgnoreCase) && wasOff) target = ProxyOff(p);
                    ManagedModTransaction.Before(target);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    e.ExtractToFile(target, true);
                }
            }
            try { File.Delete(file); } catch { }
            Package.WriteIni(p.LauncherIni, new Dictionary<string, string> { [p.ModKey("vise_version")] = version.ToString() });
        }
    }
}
