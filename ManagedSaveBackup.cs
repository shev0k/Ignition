using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Ignition
{
    static class ManagedSaveBackup
    {
        internal const string Shared = @"C:\GTA 6\Shared-Saves\7952987A";
        static readonly string Junction = Path.Combine(ManagedClient.Profile, @"data\7952987A\saves");

        sealed class SaveLease : IDisposable
        {
            internal FileStream Session, Overlay;
            public void Dispose() { Overlay?.Dispose(); Session?.Dispose(); }
        }

        internal static IDisposable Lock(Package pkg, string expectedAccount = null)
        {
            if (!ManagedClient.Owns(pkg)) return null;
            var guard = LockRoot(pkg.Root);
            try
            {
                if (expectedAccount != null && Accounts.CurrentId(pkg) != expectedAccount)
                    throw new IOException("The selected account changed. Reopen its saves before continuing.");
                return guard;
            }
            catch { guard.Dispose(); throw; }
        }

        internal static IDisposable LockRoot(string root)
        {
            var lease = new SaveLease();
            try
            {
                lease.Session = ManagedClient.Session(root);
                lease.Overlay = ManagedOverlay.Lock(root);
                if (ManagedClient.Running()) throw new IOException("Close the game before changing accounts or saves.");
                return lease;
            }
            catch { lease.Dispose(); throw; }
        }

        internal static (string Id, string Data) DestinationAccount(string root, string defaultData, string folder)
        {
            string path = Path.GetFullPath(folder);
            bool Belongs(string data)
            {
                string home = Path.Combine(data, @"7952987A\saves");
                return ManagedClient.Same(path, home) || ManagedClient.Under(path, home);
            }
            if (Belongs(defaultData)) return (Accounts.DefaultId, defaultData);
            string accounts = Path.Combine(root, "accounts");
            if (ManagedClient.Under(path, accounts))
            {
                string id = path.Substring(accounts.Length + 1).Split('\\')[0];
                string account = ManagedOverlay.CheckedPath(Path.Combine(accounts, id));
                string data = Path.Combine(account, "data");
                if (Accounts.ValidId(id) && id != Accounts.DefaultId && Directory.Exists(account) && Belongs(data))
                    return (id, data);
            }
            throw new IOException("This save target does not belong to an existing managed account: " + folder);
        }

        internal static string Slot(Package pkg, string folder)
        {
            if (!ManagedClient.Owns(pkg)) return folder;
            string home = Path.Combine(pkg.DataDir, @"7952987A\saves");
            if (!ManagedClient.Same(folder, home) && !ManagedClient.Under(folder, home))
                throw new IOException("This save belongs outside the selected account's saves folder: " + folder);
            return PhysicalPath(folder);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFinalPathNameByHandle(SafeFileHandle h, StringBuilder path, uint length, uint flags);

        internal static string PhysicalPath(string path)
        {
            if (!ManagedClient.Same(path, Junction) && !ManagedClient.Under(path, Junction)) return ManagedOverlay.CheckedPath(path);
            using (var handle = CreateFile(Junction, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero))
            {
                var name = new StringBuilder(32768);
                uint length = handle.IsInvalid ? 0 : GetFinalPathNameByHandle(handle, name, (uint)name.Capacity, 0);
                if (length == 0 || length >= name.Capacity || !string.Equals(name.ToString(), @"\\?\" + Shared, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Restore the shared saves junction before changing saves: " + Junction);
            }
            return ManagedOverlay.CheckedPath(Shared + Path.GetFullPath(path).Substring(Junction.Length));
        }

        // Check the source and archive independently, including unexpected or missing members. Descend only
        // after checking a directory; SearchOption.AllDirectories would follow a nested junction first.
        static IEnumerable<KeyValuePair<string, string>> Members(string data)
        {
            var pending = new Stack<string>();
            pending.Push(data);
            while (pending.Count != 0)
            {
                string folder = pending.Pop();
                foreach (string entry in Directory.GetFileSystemEntries(PhysicalPath(folder)))
                {
                    string logical = Path.Combine(folder, Path.GetFileName(entry));
                    string physical = PhysicalPath(logical);
                    if (Directory.Exists(physical)) pending.Push(logical);
                    else yield return new KeyValuePair<string, string>(logical.Substring(data.Length + 1).Replace('\\', '/'), physical);
                }
            }
        }

        internal static void Create(string data, string archive)
        {
            if (ManagedClient.Running()) throw new IOException("Close the game before backing up or changing its saves.");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
                foreach (var member in Members(data))
                    zip.CreateEntryFromFile(member.Value, member.Key, CompressionLevel.Fastest);
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var hash = SHA256.Create())
            {
                foreach (var member in Members(data))
                    using (var src = File.OpenRead(member.Value))
                        files.Add(member.Key, Convert.ToBase64String(hash.ComputeHash(src)));
                using (var zip = ZipFile.OpenRead(archive))
                    foreach (var e in zip.Entries.Where(x => x.Name.Length > 0))
                    {
                        string key = e.FullName.Replace('\\', '/');
                        using (var content = e.Open())
                            if (!files.TryGetValue(key, out string expected) || expected != Convert.ToBase64String(hash.ComputeHash(content)))
                                throw new IOException("Backup verification failed at " + key + ". The save operation was cancelled.");
                        files.Remove(key);
                    }
            }
            if (files.Count != 0) throw new IOException("The save backup is incomplete. The save operation was cancelled.");
        }
    }
}
