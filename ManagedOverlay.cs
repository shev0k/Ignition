using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Ignition
{
    static class ManagedOverlay
    {
        const string Receipt = ".ignition-base.json";
        const string BaseIni = ".ignition-base-ini";
        const string Transaction = ".ignition-overlay-txn";
        const string Owner = ".vi-ignition-overlay-v1";
        static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
        static readonly Regex DeviceName = new Regex(@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³])$", RegexOptions.IgnoreCase);
        static readonly HashSet<string> ExcludedFolders = new HashSet<string>(new[] { "cache", "data", "logs", "mods", "plugins", "saves", "scripts" }, Paths);
        static readonly HashSet<string> ExcludedExtensions = new HashSet<string>(new[] { ".cmd", ".bat", ".ps1", ".log" }, Paths);

        sealed class Tree
        {
            public readonly HashSet<string> Directories = new HashSet<string>(Paths);
            public readonly Dictionary<string, string> Files = new Dictionary<string, string>(Paths);
            public readonly Dictionary<string, (long Length, DateTime WriteTime)> Observed = new Dictionary<string, (long, DateTime)>(Paths);
        }

        public static void Ensure(string canonicalProfile, string runtimeRoot)
        {
            CheckRoots(canonicalProfile, runtimeRoot, out string profile, out string runtime);
            using (Lock(runtime)) EnsureLocked(profile, runtime);
        }

        internal static FileStream Lock(string runtimeRoot)
        {
            string runtime = CheckedPath(runtimeRoot);
            Directory.CreateDirectory(runtime);
            string file = CheckedPath(Path.Combine(runtime, ".ignition-overlay.lock"));
            try { return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) { throw new IOException("Another Ignition operation is using this runtime. Try again when it finishes.", ex); }
        }

        internal static void EnsureLocked(string canonicalProfile, string runtimeRoot)
        {
            CheckRoots(canonicalProfile, runtimeRoot, out string profile, out string runtime);
            string bin = CheckedPath(Path.Combine(runtime, "bin"));
            string source = CheckedPath(Path.Combine(profile, "bin"));
            string transaction = CheckedPath(Path.Combine(runtime, Transaction));
            string stage = Path.Combine(transaction, "new");
            string backup = Path.Combine(transaction, "old");
            string marker = Path.Combine(transaction, Owner);

            if (Directory.Exists(transaction))
            {
                NeedClosed();
                Recover(transaction, marker, stage, backup, bin);
            }
            var baseline = Baseline(source);
            if (!baseline.ContainsKey("larp.exe")) throw new FileNotFoundException("The canonical client is missing bin\\larp.exe.", source);
            var previous = ReadReceipt(bin);
            var local = Inventory(bin, false);
            local.Files.Remove(Receipt);
            foreach (string snapshot in local.Files.Keys.Where(p => Below(p, BaseIni)).ToList())
                local.Files.Remove(snapshot);
            local.Directories.RemoveWhere(p => Paths.Equals(p, BaseIni) || Below(p, BaseIni));
            if (local.Files.ContainsKey(BaseIni)) throw Conflict(BaseIni);
            var overrides = ModInstaller.ManagedOverrides(runtime);
            var iniTargets = ModInstaller.ManagedIniTargets(runtime);
            var refreshedIni = new HashSet<string>(Paths);
            var copies = new Dictionary<string, string>(local.Files, Paths);
            bool changed = !SameHashes(baseline, previous);

            foreach (string relative in previous.Keys.Union(baseline.Keys, Paths))
            {
                previous.TryGetValue(relative, out string oldHash);
                baseline.TryGetValue(relative, out string newHash);
                bool baseChanged = oldHash != newHash;
                local.Files.TryGetValue(relative, out string current);
                string destination = Path.Combine(bin, relative);
                bool executable = Paths.Equals(relative, "larp.exe") || Paths.Equals(relative, "larp-diagnostics.exe");
                if (local.Directories.Contains(relative)) throw Conflict(relative);
                if (overrides.Contains(destination))
                {
                    if (executable || current == null) throw Conflict(relative);
                    continue;
                }
                if (iniTargets.Contains(destination))
                {
                    if (!baseChanged) continue;
                    if (executable) throw Conflict(relative);
                    refreshedIni.Add(destination);
                }
                else if (current != null)
                {
                    string currentHash = Hash(current);
                    if (currentHash == newHash)
                    {
                        copies[relative] = Path.Combine(source, relative);
                        continue;
                    }
                    if (currentHash != oldHash)
                    {
                        if (baseChanged || executable) throw Conflict(relative);
                        continue;
                    }
                }

                if (newHash == null) copies.Remove(relative);
                else copies[relative] = Path.Combine(source, relative);
                changed |= baseChanged || current == null;
            }

            if (!changed) return;
            NeedClosed();
            Directory.CreateDirectory(transaction);
            using (var ownership = new FileStream(marker, FileMode.CreateNew)) ownership.Flush(true);
            try
            {
                Directory.CreateDirectory(stage);
                foreach (var copy in copies)
                {
                    string target = Path.Combine(stage, copy.Key);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    CopyVerified(copy.Value, target, baseline.TryGetValue(copy.Key, out string expected)
                        && Paths.Equals(copy.Value, Path.Combine(source, copy.Key)) ? expected : null);
                }
                foreach (string dir in local.Directories)
                {
                    if (copies.ContainsKey(dir) || HasFileParent(dir, copies)) continue;
                    Directory.CreateDirectory(Path.Combine(stage, dir));
                }
                string previousIni = Path.Combine(bin, BaseIni);
                foreach (string path in refreshedIni)
                {
                    string relative = path.Substring(bin.Length + 1);
                    if (!previous.TryGetValue(relative, out string expected)) continue;
                    string snapshot = Path.Combine(previousIni, relative);
                    if (!File.Exists(snapshot) || Hash(snapshot) != expected)
                        throw new IOException("Ignition could not verify the old INI baseline for " + relative + ".");
                }
                ModInstaller.ReapplyManagedIni(runtime, stage, refreshedIni, previousIni);
                foreach (var file in baseline.Where(p => IsIniLike(p.Key)))
                {
                    string snapshot = Path.Combine(stage, BaseIni, file.Key);
                    Directory.CreateDirectory(Path.GetDirectoryName(snapshot));
                    CopyVerified(Path.Combine(source, file.Key), snapshot, file.Value);
                }
                File.WriteAllText(Path.Combine(stage, Receipt), Serializer().Serialize(baseline));
                if (!SameHashes(baseline, Baseline(source)))
                    throw new IOException("The canonical client changed while Ignition was preparing the runtime. Try again after the update finishes.");
                var observed = Inventory(bin, false).Observed;
                if (observed.Count != local.Observed.Count || observed.Any(p => !local.Observed.TryGetValue(p.Key, out var before) || !p.Value.Equals(before)))
                    throw new IOException("The private runtime changed during refresh. Try again once those changes are finished.");
                NeedClosed();
                if (Directory.Exists(bin)) Directory.Move(bin, backup);
                Directory.Move(stage, bin);
            }
            catch
            {
                if (!Directory.Exists(bin) && Directory.Exists(backup)) Directory.Move(backup, bin);
                throw;
            }
            // If cleanup is interrupted, the visible bin already carries the committed receipt.
            Recover(transaction, marker, stage, backup, bin);
        }

        internal static bool BaseOriginal(string canonicalProfile, string runtimeRoot, string target, out string verifiedCanonicalPath)
        {
            CheckRoots(canonicalProfile, runtimeRoot, out string profile, out string runtime);
            verifiedCanonicalPath = null;
            string bin = Path.Combine(runtime, "bin");
            string path = CheckedPath(target);
            if (!Below(path, bin)) return false;
            string relative = Relative(path.Substring(bin.Length + 1));
            if (!ReadReceipt(bin).TryGetValue(relative, out string expected)) return false;
            string source = CheckedPath(Path.Combine(profile, "bin", relative));
            if (!File.Exists(source) || Hash(source) != expected)
                throw new IOException("The canonical client changed. Refresh Ignition before changing the mod that owns " + relative + ".");
            verifiedCanonicalPath = source;
            return true;
        }

        static void Recover(string transaction, string marker, string stage, string backup, string bin)
        {
            string[] contents = Directory.GetFileSystemEntries(transaction);
            if (contents.Length == 0) { Directory.Delete(transaction); return; }
            CheckedPath(marker);
            if (!File.Exists(marker) || new FileInfo(marker).Length != 0
                || contents.Any(p => !Paths.Equals(p, marker) && !Paths.Equals(p, stage) && !Paths.Equals(p, backup)))
                throw new IOException("An unrecognized overlay transaction needs attention: " + transaction);
            Inventory(stage, false);
            Inventory(backup, false);
            if (Directory.Exists(backup) && !Directory.Exists(bin)) Directory.Move(backup, bin);
            if (Directory.Exists(backup) && !File.Exists(CheckedPath(Path.Combine(bin, Receipt))))
                throw new IOException("Ignition found two runtime copies without a committed baseline receipt: " + transaction);
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            if (Directory.Exists(backup)) Directory.Delete(backup, true);
            File.Delete(marker);
            Directory.Delete(transaction);
        }

        static bool HasFileParent(string relative, Dictionary<string, string> files)
        {
            for (string parent = Path.GetDirectoryName(relative); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                if (files.ContainsKey(parent)) return true;
            return false;
        }

        static IOException Conflict(string relative) => new IOException("Ignition found conflicting runtime content at bin\\" + relative
            + ". Keep a copy and resolve the private override before refreshing the client.");

        static void NeedClosed()
        {
            foreach (string name in new[] { "larp", "larp-diagnostics" })
            {
                foreach (var process in Process.GetProcessesByName(name))
                    using (process)
                        if (!process.HasExited) throw new IOException("Close the client before Ignition refreshes its runtime.");
            }
        }

        static void CheckRoots(string canonicalProfile, string runtimeRoot, out string profile, out string runtime)
        {
            profile = CheckedPath(canonicalProfile);
            runtime = CheckedPath(runtimeRoot);
            if (Paths.Equals(profile, runtime) || Below(profile, runtime) || Below(runtime, profile))
                throw new IOException("The canonical and private Ignition profiles must be separate.");
        }

        static bool Below(string path, string folder) => path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        internal static string CheckedPath(string path)
        {
            string full = Path.GetFullPath(path);
            string root = Path.GetPathRoot(full);
            full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (full.Length <= root.TrimEnd(Path.DirectorySeparatorChar).Length)
                throw new IOException("The Ignition runtime requires a dedicated folder: " + path);
            Relative(full.Substring(root.Length));
            var ancestors = new Stack<string>();
            for (string at = full; !string.IsNullOrEmpty(at); at = Path.GetDirectoryName(at)) ancestors.Push(at);
            foreach (string at in ancestors) RejectLink(at);
            return full;
        }

        static FileAttributes? Attributes(string path)
        {
            try { return File.GetAttributes(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        static FileAttributes? RejectLink(string path)
        {
            var attributes = Attributes(path);
            if (attributes.HasValue && (attributes.Value & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Ignition cannot follow a link at " + path);
            return attributes;
        }

        static bool Excluded(string name) => ExcludedFolders.Contains(name) || ExcludedExtensions.Contains(Path.GetExtension(name))
            || Paths.Equals(name, "RTXMFG-Universal.status.json") || Paths.Equals(name, "f10-rows.json")
            || name.StartsWith(".ignition-", StringComparison.OrdinalIgnoreCase);

        static bool IsIniLike(string path)
        {
            string extension = Path.GetExtension(path);
            return Paths.Equals(extension, ".ini") || Paths.Equals(extension, ".cfg") || Paths.Equals(extension, ".conf");
        }

        static string Relative(string relative)
        {
            string[] parts = relative.Split('\\', '/');
            if (parts.Any(p => string.IsNullOrEmpty(p) || p.EndsWith(".") || p.EndsWith(" ") || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                               || p.IndexOf(':') >= 0 || DeviceName.IsMatch(p.Split('.')[0].TrimEnd())))
                throw new IOException("Invalid relative runtime path: " + relative);
            return Path.Combine(parts);
        }

        static Tree Inventory(string root, bool canonical)
        {
            var result = new Tree();
            CheckedPath(root);
            if (File.Exists(root)) throw new IOException("Expected a runtime directory at " + root);
            if (!Directory.Exists(root)) return result;

            void Walk(string folder)
            {
                foreach (string path in Directory.EnumerateFileSystemEntries(folder))
                {
                    string name = Path.GetFileName(path);
                    if (canonical && (Excluded(name) || Paths.Equals(folder, root) && Paths.Equals(name, "vise"))) continue;
                    string relative = Relative(path.Substring(root.Length + 1));
                    if (result.Files.ContainsKey(relative) || result.Directories.Contains(relative)) throw Conflict(relative);
                    var attributes = RejectLink(path) ?? throw new IOException("Runtime entry disappeared: " + path);
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        result.Directories.Add(relative);
                        if (!canonical) result.Observed.Add(relative, (-1, default));
                        Walk(path);
                    }
                    else
                    {
                        result.Files.Add(relative, path);
                        if (!canonical)
                        {
                            var info = new FileInfo(path);
                            result.Observed.Add(relative, (info.Length, info.LastWriteTimeUtc));
                        }
                    }
                }
            }

            Walk(root);
            if (result.Directories.Contains(Receipt)) throw Conflict(Receipt);
            return result;
        }

        static bool VisePath(string relative) => relative.StartsWith(@"vise\", StringComparison.OrdinalIgnoreCase)
            && relative.Split('\\').Skip(1).All(p => !Excluded(p) || Paths.Equals(p, "plugins") || Paths.Equals(p, "scripts") || Paths.Equals(p, "mods"));

        static Dictionary<string, string> Baseline(string source)
        {
            var baseline = Inventory(source, true).Files.ToDictionary(file => file.Key, file => Hash(file.Value), Paths);
            string manifest = CheckedPath(Path.Combine(Path.GetDirectoryName(source), "SHA256SUMS.txt"));
            if (!File.Exists(manifest)) return baseline;
            foreach (string line in File.ReadLines(manifest))
            {
                var match = Regex.Match(line, @"^([0-9a-f]{64})\s+\*?bin[\\/](vise[\\/].*)$", RegexOptions.IgnoreCase);
                if (!match.Success) continue;
                string path = Relative(match.Groups[2].Value);
                if (!VisePath(path)) throw new IOException("Unexpected managed VISE package entry: " + path);
                string digest = match.Groups[1].Value.ToUpperInvariant();
                if (Hash(CheckedPath(Path.Combine(source, path))) != digest)
                    throw new IOException("Restore the pass package. VISE file verification failed: " + path);
                baseline.Add(path, digest);
            }
            return baseline;
        }

        static JavaScriptSerializer Serializer() => new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        static Dictionary<string, string> ReadReceipt(string bin)
        {
            string path = CheckedPath(Path.Combine(bin, Receipt));
            var hashes = new Dictionary<string, string>(Paths);
            if (!File.Exists(path)) return hashes;
            var raw = Serializer().Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
            if (raw == null) throw new IOException("Ignition's runtime baseline receipt is empty: " + path);
            foreach (var pair in raw)
            {
                string relative = Relative(pair.Key);
                if ((!VisePath(relative) && relative.Split(Path.DirectorySeparatorChar).Any(Excluded)) || pair.Value == null
                    || !Regex.IsMatch(pair.Value, "^[0-9A-F]{64}$") || hashes.ContainsKey(relative))
                    throw new IOException("Invalid runtime baseline receipt entry: " + pair.Key);
                hashes.Add(relative, pair.Value);
            }
            return hashes;
        }

        static bool SameHashes(Dictionary<string, string> a, Dictionary<string, string> b) => a.Count == b.Count
            && a.All(file => b.TryGetValue(file.Key, out string hash) && file.Value == hash);

        static string Hash(string path)
        {
            using (var stream = File.OpenRead(CheckedPath(path))) return Hash(stream);
        }

        static string Hash(Stream stream)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        static void CopyVerified(string source, string destination, string expected)
        {
            using (var input = File.OpenRead(CheckedPath(source)))
            {
                using (var output = new FileStream(CheckedPath(destination), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    input.CopyTo(output);
                    output.Flush(true);
                }
                if (expected == null)
                {
                    input.Position = 0;
                    expected = Hash(input);
                }
            }
            if (Hash(destination) != expected) throw new IOException("The staged runtime copy failed its checksum: " + destination);
        }
    }
}
