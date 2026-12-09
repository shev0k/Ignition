using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Ignition
{
    sealed partial class ModInstaller
    {
        static void CheckId(string id)
        {
            if (string.IsNullOrEmpty(id) || !Regex.IsMatch(id, @"^[A-Za-z0-9][A-Za-z0-9_.-]*$") || id.EndsWith("."))
                throw new IOException("Invalid catalog mod ID: " + id);
        }

        void CheckTarget(string path)
        {
            string physical = ManagedSaveBackup.PhysicalPath(path);
            if (ManagedClient.Under(physical, pkg.Root))
            {
                string[] parts = physical.Substring(pkg.Root.Length + 1).Split('\\');
                if (parts.Length > 5 && parts[0].Equals("accounts", StringComparison.OrdinalIgnoreCase)
                    && Regex.IsMatch(parts[1], "^[a-z0-9]{1,32}$") && parts[2].Equals("data", StringComparison.OrdinalIgnoreCase)
                    && parts[3].Equals("7952987A", StringComparison.OrdinalIgnoreCase) && parts[4].Equals("saves", StringComparison.OrdinalIgnoreCase))
                    return;
                if (parts.Any(p => p.StartsWith(".ignition-", StringComparison.OrdinalIgnoreCase))
                    || new[] { ".runs", "accounts", "backups", "data", "installed-mods.json", "launcher.ini" }.Contains(parts[0], StringComparer.OrdinalIgnoreCase)
                    || ManagedClient.Same(physical, pkg.LarpExe)
                    || ManagedClient.Same(physical, Path.Combine(pkg.Bin, "larp-diagnostics.exe")))
                    throw new IOException("This path is owned by the managed client: " + path);
                string vise = Vise.Folder(pkg);
                if (ManagedClient.Under(physical, vise) && ManagedOverlay.BaseOriginal(ManagedClient.Profile, pkg.Root, physical, out _))
                    throw new IOException("VI-Clients owns this VISE component: " + path + ". Install additional plugins and scripts under a different name.");
                if (ManagedClient.Same(physical, Path.Combine(pkg.ModBin, "xinput1_4.dll")))
                    throw new IOException("Managed VISE and controller support use the client input path. Choose Independent clients for a replacement input provider.");
                return;
            }
            string game = pkg.ReadGameDir();
            if (ManagedClient.Under(physical, ManagedSaveBackup.Shared) || Package.IsGameDir(game) && ManagedClient.Under(physical, game)) return;
            throw new IOException("A mod entry points outside the current profile: " + path);
        }

        static void CheckOwnership(Dictionary<string, Record> records, string path, string section = null, string key = null)
        {
            foreach (var kv in records)
            {
                if (kv.Value.Files.Any(f => ManagedClient.Same(f[0], path)) ||
                    kv.Value.Ini.Any(i => ManagedClient.Same(i[0], path) && (key == null ||
                        string.Equals(i[1] ?? "", section ?? "", StringComparison.OrdinalIgnoreCase) && string.Equals(i[2], key, StringComparison.OrdinalIgnoreCase))))
                    throw new IOException("This change also belongs to " + kv.Key + ": " + path + (key == null ? "" : " [" + section + "] " + key) + ". Remove that mod before replacing its file or setting.");
            }
        }

        void ValidateManagedRecords(Dictionary<string, Record> records)
        {
            foreach (var kv in records)
            {
                CheckId(kv.Key);
                if (kv.Value == null || kv.Value.Files == null || kv.Value.Ini == null) throw new IOException("Incomplete mod receipt: " + kv.Key);
                foreach (var row in kv.Value.Files)
                {
                    if (row == null || row.Length < 2) throw new IOException("Incomplete mod file receipt: " + kv.Key);
                    CheckTarget(row[0]);
                    foreach (string backup in row.Skip(1).Take(2).Where(s => s != null))
                        if (!ManagedClient.Under(ManagedOverlay.CheckedPath(backup), Path.Combine(BackupRoot, kv.Key)))
                            throw new IOException("Invalid mod original or disabled-file path: " + kv.Key);
                    if (row.Length >= 4 && row[3] != null && Path.GetFileName(row[3]) != row[3]) throw new IOException("Invalid plugin filename: " + kv.Key);
                }
                foreach (var row in kv.Value.Ini)
                {
                    if (row == null || row.Length < 4) throw new IOException("Incomplete mod INI receipt: " + kv.Key);
                    CheckTarget(row[0]);
                }
            }
        }

        static ModInstaller ForOverlay(string root) => new ModInstaller(new Package(root), () => null);

        static HashSet<string> RecordedTargets(string root, Func<Record, List<string[]>> rows)
        {
            var records = ForOverlay(root).ReadRecords();
            return new HashSet<string>(records.Values.Where(r => !r.Off).SelectMany(rows).Select(r => Path.GetFullPath(r[0])), StringComparer.OrdinalIgnoreCase);
        }

        internal static HashSet<string> ManagedOverrides(string runtimeRoot) => RecordedTargets(runtimeRoot, r => r.Files);
        internal static HashSet<string> ManagedIniTargets(string runtimeRoot) => RecordedTargets(runtimeRoot, r => r.Ini);

        // Compare every key: one INI can contain both a mod's changes and unrelated edits by the player.
        static Dictionary<string, string> IniValues(string path, out string layout)
        {
            string section = "";
            var other = new List<string>();
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in Lines(path))
            {
                string text = line.Trim();
                if (text.StartsWith("[") && text.EndsWith("]")) section = text.Substring(1, text.Length - 2).Trim();
                else if (text.Length != 0 && !text.StartsWith("#") && !text.StartsWith(";") && text.IndexOf('=') > 0)
                {
                    int equal = line.IndexOf('=');
                    string key = section + "\0" + line.Substring(0, equal).Trim();
                    if (result.ContainsKey(key)) throw new IOException("Resolve the duplicate INI key in " + path + " before refreshing the client.");
                    result.Add(key, line.Substring(equal + 1).Trim());
                    continue;
                }
                else if (text.Length != 0) other.Add(section + "\0" + line);
            }
            layout = string.Join("\n", other);
            return result;
        }

        internal static void ReapplyManagedIni(string runtimeRoot, string newBin, HashSet<string> refreshedIni, string previousIniRoot)
        {
            string bin = Path.Combine(runtimeRoot, "bin");
            foreach (string current in refreshedIni)
            {
                if (!ManagedClient.Under(current, bin)) throw new IOException("Invalid managed INI path: " + current);
                string relative = Path.GetFullPath(current).Substring(bin.Length + 1);
                string stage = Path.Combine(newBin, relative);
                var previous = IniValues(Path.Combine(previousIniRoot, relative), out string previousLayout);
                var local = IniValues(current, out string localLayout);
                if (previousLayout != localLayout)
                    throw new IOException("The comments or unrecognized lines changed in " + current + ". Preserve your edits and reconcile this file before refreshing.");
                var active = ForOverlay(runtimeRoot).ReadRecords().Values.Where(r => !r.Off).SelectMany(r => r.Ini)
                    .Where(r => ManagedClient.Same(r[0], current)).Select(r => (r[1] ?? "") + "\0" + r[2]);
                var pinned = new HashSet<string>(active, StringComparer.OrdinalIgnoreCase);
                foreach (var key in previous.Keys.Union(local.Keys, StringComparer.OrdinalIgnoreCase))
                {
                    previous.TryGetValue(key, out string original);
                    local.TryGetValue(key, out string value);
                    if (value == original && !pinned.Contains(key)) continue;
                    string[] parts = key.Split('\0');
                    if (value != null) { Directory.CreateDirectory(Path.GetDirectoryName(stage)); IniSet(stage, parts[0], parts[1], value); }
                    else if (File.Exists(stage)) IniRemove(stage, parts[0], parts[1]);
                }
            }
        }

        string ManagedBase(string path)
        {
            if (ManagedClient.Owns(pkg) && ManagedClient.Under(path, pkg.Bin)
                && ManagedOverlay.BaseOriginal(ManagedClient.Profile, pkg.Root, path, out string original)) return original;
            return null;
        }

        bool WasBaseFile(string path)
        {
            string original = ManagedBase(path);
            if (original == null || !File.Exists(path)) return false;
            using (var hash = SHA256.Create())
            using (var one = File.OpenRead(original))
            using (var two = File.OpenRead(path))
                return one.Length == two.Length && hash.ComputeHash(one).SequenceEqual(hash.ComputeHash(two));
        }

        internal static string HashFile(string path)
        {
            using (var hash = SHA256.Create())
            using (var file = File.OpenRead(path)) return Convert.ToBase64String(hash.ComputeHash(file));
        }

        void CheckEdited(string[] row, string path)
        {
            if (ManagedClient.Owns(pkg) && row.Length > 5 && row[5] != null && File.Exists(path) && HashFile(path) != row[5])
                throw new IOException("This installed mod file has changed since installation. Keep your edited copy elsewhere before continuing: " + path);
        }

        string OriginalSource(string[] row)
        {
            bool wasBase = row.Length > 4 && row[4] == "base";
            string source = wasBase || row[1] == null ? ManagedBase(row[0]) : null;
            // A retired package file has no current preimage. Never reinstall its old per-mod backup.
            if (!wasBase && source == null) source = row[1];
            return source;
        }

        internal static void CheckRestored(string path, string expected)
        {
            if (expected == null ? File.Exists(path) || Directory.Exists(path) :
                !File.Exists(path) || !File.Exists(expected) || HashFile(path) != HashFile(expected))
                throw new IOException("The restored file changed while the mod was off. Preserve or move the edit before continuing: " + path);
        }

        internal static void ReorderManagedFiles(List<(string From, string To, bool Active)> plan)
        {
            var sources = new HashSet<string>(plan.Where(r => r.Active).Select(r => r.From), StringComparer.OrdinalIgnoreCase);
            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var staged = new List<(string Temp, string To)>();
            foreach (var r in plan)
            {
                if (!targets.Add(r.To) || Directory.Exists(r.To) || File.Exists(r.To) && !sources.Contains(r.To))
                    throw new IOException("Another file occupies the requested plugin order: " + r.To);
                if (r.Active && !File.Exists(r.From)) throw new IOException("A plugin is missing from its recorded position: " + r.From);
            }
            foreach (var r in plan.Where(r => r.Active))
            {
                string temp = Path.Combine(Path.GetDirectoryName(r.From), Guid.NewGuid().ToString("N") + ".reorder");
                ManagedModTransaction.Before(r.From); ManagedModTransaction.Before(r.To); ManagedModTransaction.Before(temp);
                File.Move(r.From, temp);
                staged.Add((temp, r.To));
            }
            foreach (var r in staged) File.Move(r.Temp, r.To);
        }

        void RestoreOriginal(string[] row)
        {
            string source = OriginalSource(row);
            if (source != null && File.Exists(source)) File.Copy(source, row[0], true);
        }

        string OriginalIni(string[] row)
        {
            string previous = row[3];
            if (ManagedClient.Owns(pkg))
            {
                bool wasBase = row.Length > 5 && row[5] == "base";
                string original = ManagedBase(row[0]);
                if (wasBase || previous == null && original != null) previous = original == null ? null : IniGet(original, row[1], row[2]);
            }
            return previous;
        }

        void RestoreIni(string[] row)
        {
            if (ManagedClient.Owns(pkg) && row.Length >= 5 && IniGet(row[0], row[1], row[2]) != row[4]) return;
            string previous = OriginalIni(row);
            if (previous != null) IniSet(row[0], row[1], row[2], previous);
            else if (File.Exists(row[0])) IniRemove(row[0], row[1], row[2]);
        }
    }
}
