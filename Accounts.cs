// Accounts: each one has its own saves and game settings, the way each Xbox profile has its own. The first account
// ("default") keeps the folders Ignition always used (data\ for larp, Darner's own data folder), so nothing moves for
// anyone who played before accounts. Another account keeps its own in accounts\<id>\data (larp) and
// accounts\<id>\darner-data (Darner), and the game starts with them through LARP_DATA_DIR or DARNER_DATA_DIR.
// An account's name is in accounts\<id>\name.txt and its picture in accounts\<id>\picture.png; launcher.ini's
// account= says which one is in use.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Ignition
{
    static class Accounts
    {
        public const string DefaultId = "default";
        /// <summary>The longest name, in characters.</summary>
        public const int MaxName = 32;

        public sealed class Account
        {
            public string Id, Name, Dir;
            public bool IsDefault => Id == DefaultId;
            public string Picture => Path.Combine(Dir, "picture.png");
        }

        static string current; // the account in use, read from launcher.ini once

        static string Home(Package pkg) => Path.Combine(pkg.Root, "accounts");
        internal static bool ValidId(string id) => Regex.IsMatch(id ?? "", "^[a-z0-9]{1,32}$");

        /// <summary>The id of the account in use: launcher.ini's account=, or the default one.</summary>
        public static string CurrentId(Package pkg)
        {
            if (current == null || ManagedClient.Owns(pkg))
            {
                string id = Package.ReadIni(pkg.LauncherIni).TryGetValue("account", out string v) ? v.Trim() : "";
                current = id != DefaultId && ValidId(id) && Directory.Exists(Path.Combine(Home(pkg), id)) ? id : DefaultId;
            }
            return current;
        }

        public static Account Current(Package pkg) => Read(pkg, CurrentId(pkg));

        /// <summary>Every account, the default one first, then in the order they were made.</summary>
        public static List<Account> All(Package pkg)
        {
            var list = new List<Account> { Read(pkg, DefaultId) };
            if (Directory.Exists(Home(pkg)))
                foreach (string d in Directory.GetDirectories(Home(pkg)).OrderBy(Directory.GetCreationTimeUtc))
                {
                    string id = Path.GetFileName(d);
                    if (id != DefaultId && ValidId(id)) list.Add(Read(pkg, id));
                }
            return list;
        }

        static Account Read(Package pkg, string id)
        {
            string dir = Path.Combine(Home(pkg), id), name = null;
            try { name = File.ReadAllText(Path.Combine(dir, "name.txt"), Encoding.UTF8).Trim(); } catch { }
            if (string.IsNullOrEmpty(name)) name = id == DefaultId ? L.T("Player") : L.T("Account");
            return new Account { Id = id, Dir = dir, Name = name };
        }

        /// <summary>The save folder the game uses: <paramref name="normal"/> (the folder without accounts) for the
        /// default account, the account's own for another.</summary>
        public static string DataDir(Package pkg, string normal)
        {
            string id = CurrentId(pkg);
            return id == DefaultId ? normal : Path.Combine(Home(pkg), id, pkg.IsDarner ? "darner-data" : "data");
        }

        public static Account Add(Package pkg, string name)
        {
            string id = Guid.NewGuid().ToString("N").Substring(0, 12);
            var a = new Account { Id = id, Dir = Path.Combine(Home(pkg), id) };
            Rename(a, name);
            return a;
        }

        public static void Rename(Account a, string name)
        {
            Directory.CreateDirectory(a.Dir);
            a.Name = name.Trim();
            File.WriteAllText(Path.Combine(a.Dir, "name.txt"), a.Name, new UTF8Encoding(false));
        }

        /// <summary>Makes the account's picture from an image file: its middle square, 256 pixels wide.</summary>
        public static void SetPicture(Account a, string file)
        {
            using (var src = LoadImage(file))
            using (var bmp = new Bitmap(256, 256))
            {
                int side = Math.Min(src.Width, src.Height);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(src, new Rectangle(0, 0, 256, 256), new Rectangle((src.Width - side) / 2, (src.Height - side) / 2, side, side), GraphicsUnit.Pixel);
                }
                Directory.CreateDirectory(a.Dir);
                string part = a.Picture + ".part";
                bmp.Save(part, ImageFormat.Png);
                File.Copy(part, a.Picture, true);
                File.Delete(part);
            }
        }

        public static void RemovePicture(Account a)
        {
            if (File.Exists(a.Picture)) File.Delete(a.Picture);
        }

        /// <summary>The account's picture, or null when it has none. The file stays free to change.</summary>
        public static Image Picture(Account a)
        {
            try { return File.Exists(a.Picture) ? LoadImage(a.Picture) : null; }
            catch { return null; }
        }

        /// <summary>An image read into memory, so the file isn't held open.</summary>
        public static Image LoadImage(string file)
        {
            using (var fs = File.OpenRead(file))
            using (var img = Image.FromStream(fs))
                return new Bitmap(img);
        }

        public static void Use(Package pkg, string id)
        {
            using var lease = ManagedSaveBackup.Lock(pkg);
            if (ManagedClient.Owns(pkg) && (!ValidId(id) || id != DefaultId && !Directory.Exists(ManagedOverlay.CheckedPath(Path.Combine(Home(pkg), id)))))
                throw new IOException("The selected account is no longer available.");
            Select(pkg, id);
        }

        static void Select(Package pkg, string id)
        {
            Package.WriteIni(pkg.LauncherIni, new Dictionary<string, string> { ["account"] = id });
            current = id;
        }

        /// <summary>Moves an account (not the default one) with its saves into backups\accounts\, and returns where
        /// it went. The default account takes over if it was the one in use.</summary>
        public static string Delete(Package pkg, Account a)
        {
            if (a.IsDefault) throw new InvalidOperationException("The first account can't be deleted.");
            using var lease = ManagedSaveBackup.Lock(pkg);
            if (ManagedClient.Owns(pkg))
            {
                if (!ValidId(a.Id) || !ManagedClient.Same(ManagedOverlay.CheckedPath(a.Dir), Path.Combine(Home(pkg), a.Id)))
                    throw new IOException("Invalid managed account.");
                Tools.BackupSaves(pkg, Path.Combine(a.Dir, "data"), a.Id);
            }
            string to = Path.Combine(Tools.BackupDir(pkg), "accounts", a.Id + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            if (Directory.Exists(a.Dir)) Directory.Move(a.Dir, to);
            if (CurrentId(pkg) == a.Id) Select(pkg, DefaultId);
            return to;
        }
    }
}
