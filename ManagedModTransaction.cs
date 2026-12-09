using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace Ignition
{
    // The catalog's receipt and private mod files commit together. The journal stores preimages for
    // individual writes, including the registry, backups, renamed plugins and externally targeted assets.
    sealed class ManagedModTransaction
    {
        const string Name = ".ignition-mod-journal";
        const string Format = "VI-Clients mod journal 1";
        [ThreadStatic] static ManagedModTransaction active;
        readonly Package pkg;
        readonly string dir, index;
        readonly Dictionary<string, string> originals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> savedAccounts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        ManagedModTransaction(Package pkg)
        {
            this.pkg = pkg;
            dir = ManagedOverlay.CheckedPath(Path.Combine(pkg.Root, Name));
            index = Path.Combine(dir, "entries.json");
        }

        internal static void Run(Package pkg, Action work)
        {
            if (!ManagedClient.Owns(pkg) || active != null) { work(); return; }
            RunManaged(pkg, work);
        }

        internal static void RunManaged(Package pkg, Action work)
        {
            using (ManagedClient.Session(pkg.Root))
            using (ManagedOverlay.Lock(pkg.Root))
            {
                if (ManagedClient.Running()) throw new IOException("Close the game before changing mods.");
                RecoverLocked(pkg);
                JournalLocked(pkg, work, false);
            }
        }

        // A no-mods start intentionally leaves a journal open. The next recovery restores the mod
        // files, whether the run exited normally or Ignition was closed while the game was running.
        internal static void JournalLocked(Package pkg, Action work, bool temporary)
        {
            var journal = new ManagedModTransaction(pkg);
            if (Directory.Exists(journal.dir)) throw new IOException("Recover the previous mod transaction before continuing.");
            string staging = ManagedOverlay.CheckedPath(journal.dir + ".new");
            if (Directory.Exists(staging)) DiscardUnstarted(staging);
            Directory.CreateDirectory(staging);
            File.WriteAllText(Path.Combine(staging, "owner"), Format);
            Directory.Move(staging, journal.dir);
            active = journal;
            try
            {
                work();
                if (!temporary) File.WriteAllText(Path.Combine(journal.dir, "done"), Format);
            }
            catch { journal.Restore(); throw; }
            finally { active = null; }
            if (!temporary) journal.Clean();
        }

        internal static void Before(string path)
        {
            if (active == null) return;
            var j = active;
            string target = j.Check(path);
            if (j.originals.ContainsKey(target)) return;
            string data = null;
            if (ManagedClient.Under(target, ManagedSaveBackup.Shared)) data = Path.Combine(ManagedClient.Profile, "data");
            else if (ManagedClient.Under(target, Path.Combine(j.pkg.Root, "accounts")))
            {
                string[] relative = target.Substring(j.pkg.Root.Length + 1).Split('\\');
                if (relative.Length > 5 && relative[2] == "data") data = Path.Combine(j.pkg.Root, relative[0], relative[1], "data");
            }
            if (data != null && j.savedAccounts.Add(data))
            {
                string backupDir = ManagedOverlay.CheckedPath(Path.Combine(j.pkg.Root, "backups", "before-save-mod"));
                Directory.CreateDirectory(backupDir);
                string checkpoint = Path.Combine(backupDir, Guid.NewGuid().ToString("N") + ".zip");
                ManagedSaveBackup.Create(data, checkpoint);
            }
            string copy = null;
            if (File.Exists(target))
            {
                copy = Guid.NewGuid().ToString("N");
                File.Copy(target, Path.Combine(j.dir, copy));
            }
            j.originals.Add(target, copy);
            string scratch = j.index + ".new";
            File.WriteAllText(scratch, new JavaScriptSerializer().Serialize(j.originals));
            if (File.Exists(j.index)) File.Replace(scratch, j.index, null); else File.Move(scratch, j.index);
        }

        string Check(string path)
        {
            string normalized = ManagedSaveBackup.PhysicalPath(path);
            if (ManagedClient.Under(normalized, pkg.Root))
            {
                string[] parts = normalized.Substring(pkg.Root.Length + 1).Split('\\');
                if (parts.Any(p => p.StartsWith(".ignition-", StringComparison.OrdinalIgnoreCase)) || parts[0] == ".runs"
                    || ManagedClient.Same(normalized, pkg.LarpExe) || ManagedClient.Same(normalized, Path.Combine(pkg.Bin, "larp-diagnostics.exe")))
                    throw new IOException("A mod journal attempted to modify managed runtime metadata.");
                return normalized;
            }
            string game = pkg.ReadGameDir();
            if (ManagedClient.Under(normalized, ManagedSaveBackup.Shared) ||
                Package.IsGameDir(game) && ManagedClient.Under(normalized, game)) return normalized;
            throw new IOException("A mod write is outside the profile's supported folders: " + path);
        }

        internal static void RecoverLocked(Package pkg)
        {
            var j = new ManagedModTransaction(pkg);
            if (ManagedClient.Running()) throw new IOException("Close the game before recovering mod files.");
            string staging = ManagedOverlay.CheckedPath(j.dir + ".new");
            if (Directory.Exists(staging)) DiscardUnstarted(staging);
            if (!Directory.Exists(j.dir)) return;
            if (!Directory.EnumerateFileSystemEntries(j.dir).Any()) { Directory.Delete(j.dir); return; }
            if (File.ReadAllText(ManagedOverlay.CheckedPath(Path.Combine(j.dir, "owner"))) != Format)
                throw new IOException("The mod journal is unrecognized: " + j.dir);
            if (!File.Exists(ManagedOverlay.CheckedPath(Path.Combine(j.dir, "done"))))
            {
                if (File.Exists(ManagedOverlay.CheckedPath(j.index)))
                    foreach (var item in new JavaScriptSerializer().Deserialize<Dictionary<string, string>>(File.ReadAllText(j.index)))
                        j.originals.Add(j.Check(item.Key), item.Value);
                j.Restore();
            }
            else j.Clean();
        }

        static void DiscardUnstarted(string dir)
        {
            var entries = Directory.GetFileSystemEntries(dir);
            if (entries.Length == 1 && ManagedClient.Same(entries[0], Path.Combine(dir, "owner")))
                File.Delete(ManagedOverlay.CheckedPath(entries[0]));
            Directory.Delete(dir); // refuses a nonempty or unrecognized directory
        }

        void Restore()
        {
            foreach (var item in originals)
            {
                string path = Check(item.Key);
                if (item.Value == null) { if (File.Exists(path)) File.Delete(path); continue; }
                if (!Guid.TryParseExact(item.Value, "N", out _)) throw new IOException("Invalid mod journal entry for " + path);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.Copy(ManagedOverlay.CheckedPath(Path.Combine(dir, item.Value)), path, true);
            }
            File.WriteAllText(Path.Combine(dir, "done"), Format);
            Clean();
        }

        void Clean()
        {
            foreach (string file in Directory.GetFiles(dir)) ManagedOverlay.CheckedPath(file);
            if (Directory.GetDirectories(dir).Any()) throw new IOException("Unexpected folder in the mod journal: " + dir);
            foreach (string file in Directory.GetFiles(dir))
                if (!new[] { "owner", "done" }.Contains(Path.GetFileName(file))) File.Delete(file);
            string retired = dir + "-" + Guid.NewGuid().ToString("N") + ".complete";
            Directory.Move(dir, retired);
            foreach (string file in Directory.GetFiles(retired)) File.Delete(file);
            Directory.Delete(retired);
        }
    }
}
