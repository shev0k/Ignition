// The game's saves, as larp keeps them (crates/larp-hle/src/modules/xgamesave.rs): under data\<title>\saves\<user>\
// <configuration>\, one folder per save ("<name>~<hash>"), holding numbered versions (v1, v2, …; the highest is the save).
// A version's "manifest" is length-prefixed strings (u32, little-endian, UTF-8): the save's name, the name the game
// shows, then its data files' names; data file i is the file "i" beside it. Darner keeps them the same way.
// The save manager's changes are made as larp makes a save: a new version is written as "v<n>.new" and renamed to
// "v<n>" when whole, so a save is never half-written; larp drops the older versions when it next reads the save. What
// is inside the data files is the game's own and isn't known, so nothing here changes it.
// Mission names, progress and the mission pictures (art\thumbs) are by ZeroNuxi (github.com/ZeroNuxi, pull request #2).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Ignition
{
    sealed class SaveInfo
    {
        public string Name, Display, Folder, Version;
        public string Mission;
        public int Percent = -1;
        public bool IsAutosave;
        public DateTime Modified;
        public long Size;
        public List<string> Files = new List<string>();
        /// <summary>The data files' names, as the manifest lists them (file i is the i-th).</summary>
        public List<string> Blobs = new List<string>();
        /// <summary>The save's folder name ("&lt;name&gt;~&lt;hash&gt;").</summary>
        public string FolderName => Path.GetFileName(Folder);
        /// <summary>What the list shows: user/manifest name if customized, else ASAV mission title, else slot name.</summary>
        public string Title
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Display) && !Regex.IsMatch(Display.Trim(), @"^SARC\d{4}$", RegexOptions.IgnoreCase))
                    return Display;
                if (!string.IsNullOrWhiteSpace(Mission))
                    return Mission;
                return !string.IsNullOrWhiteSpace(Display) ? Display : Name;
            }
        }
    }

    static class Saves
    {
        static readonly Regex VersionDir = new Regex(@"^v(\d+)$", RegexOptions.IgnoreCase);

        /// <summary>Every save under data\, newest first. Empty when the game hasn't saved yet.</summary>
        public static List<SaveInfo> Find(Package pkg) => Find(pkg.DataDir);

        /// <summary>Every save under the folder <paramref name="dir"/>, newest first.</summary>
        public static List<SaveInfo> Find(string dir)
        {
            var found = new List<SaveInfo>();
            if (!Directory.Exists(dir)) return found;
            IEnumerable<string> manifests;
            try { manifests = Directory.EnumerateFiles(dir, "manifest", SearchOption.AllDirectories).ToList(); }
            catch { return found; }
            // the highest committed version of each save
            foreach (var group in manifests.Where(m => VersionDir.IsMatch(Path.GetFileName(Path.GetDirectoryName(m))))
                                           .GroupBy(m => Path.GetDirectoryName(Path.GetDirectoryName(m)), StringComparer.OrdinalIgnoreCase))
            {
                string manifest = group.OrderByDescending(m => int.Parse(VersionDir.Match(Path.GetFileName(Path.GetDirectoryName(m))).Groups[1].Value)).First();
                var s = Read(manifest);
                if (s != null) found.Add(s);
            }
            return found.OrderByDescending(s => s.Modified).ToList();
        }

        static SaveInfo Read(string manifest)
        {
            try
            {
                var parts = Strings(File.ReadAllBytes(manifest));
                if (parts == null || parts.Count < 2) return null;
                string dir = Path.GetDirectoryName(manifest);
                var s = new SaveInfo { Name = parts[0], Display = parts[1], Version = dir, Folder = Path.GetDirectoryName(dir), Blobs = parts.Skip(2).ToList() };
                for (int i = 0; i < parts.Count - 2; i++)
                {
                    string f = Path.Combine(dir, i.ToString());
                    if (!File.Exists(f)) continue;
                    s.Files.Add(f);
                    s.Size += new FileInfo(f).Length;
                }
                ReadAsavHeader(s);
                // when it was saved, as larp tells the game: the manifest, written last
                s.Modified = File.GetLastWriteTime(manifest);
                return s;
            }
            catch { return null; }
        }

        static List<string> Strings(byte[] b)
        {
            var list = new List<string>();
            int at = 0;
            while (at + 4 <= b.Length)
            {
                int n = BitConverter.ToInt32(b, at);
                at += 4;
                if (n < 0 || at + n > b.Length) return null; // not a manifest after all
                list.Add(Encoding.UTF8.GetString(b, at, n));
                at += n;
            }
            return at == b.Length ? list : null;
        }

        /// <summary>The folder new saves go in (a save mod is copied there): the one folder that holds the saves, or
        /// null when the game hasn't saved yet, or when there are several (more than one configuration).</summary>
        public static string Home(Package pkg)
        {
            var homes = Find(pkg).Select(s => Path.GetDirectoryName(s.Folder)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return homes.Count == 1 ? homes[0] : null;
        }

        // ---------------------------------------------------------------- changes (the game must not be running)

        static byte[] Manifest(string name, string display, IEnumerable<string> blobs)
        {
            var ms = new MemoryStream();
            foreach (string part in new[] { name, display }.Concat(blobs))
            {
                byte[] b = Encoding.UTF8.GetBytes(part);
                ms.Write(BitConverter.GetBytes(b.Length), 0, 4);
                ms.Write(b, 0, b.Length);
            }
            return ms.ToArray();
        }

        /// <summary>The folder name larp gives the save called <paramref name="name"/>: the name with every byte but
        /// letters, digits, - and _ written %XX, cut to 100 characters, then ~ and the name's 64-bit FNV-1a hash.</summary>
        public static string FolderNameOf(string name)
        {
            ulong h = 0xcbf29ce484222325;
            var readable = new StringBuilder();
            foreach (byte b in Encoding.UTF8.GetBytes(name))
            {
                h = (h ^ b) * 0x100000001b3;
                bool plain = b >= 'A' && b <= 'Z' || b >= 'a' && b <= 'z' || b >= '0' && b <= '9' || b == '-' || b == '_';
                readable.Append(plain ? ((char)b).ToString() : "%" + b.ToString("X2"));
            }
            string r = readable.ToString();
            return (r.Length > 100 ? r.Substring(0, 100) : r) + "~" + h.ToString("x16");
        }

        static int Highest(string folder) =>
            Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName)
                .Select(n => Regex.Match(n, @"^v(\d+)(\.new)?$", RegexOptions.IgnoreCase)).Where(m => m.Success)
                .Select(m => int.TryParse(m.Groups[1].Value, out int v) ? v : 0).DefaultIfEmpty(0).Max();

        /// <summary>Gives the save another name in the game's save list: a new version with the same data files.</summary>
        public static void Rename(SaveInfo s, string display)
        {
            if (s.Files.Count != s.Blobs.Count) throw new IOException(L.T("Some of the save's data files are missing."));
            int n = Highest(s.Folder) + 1;
            string staged = Path.Combine(s.Folder, "v" + n + ".new"), done = Path.Combine(s.Folder, "v" + n);
            if (Directory.Exists(staged)) Directory.Delete(staged, true);
            Directory.CreateDirectory(staged);
            try
            {
                for (int i = 0; i < s.Blobs.Count; i++) File.Copy(Path.Combine(s.Version, i.ToString()), Path.Combine(staged, i.ToString()));
                File.WriteAllBytes(Path.Combine(staged, "manifest"), Manifest(s.Name, display, s.Blobs));
                Directory.Move(staged, done);
            }
            catch { try { Directory.Delete(staged, true); } catch { } throw; }
        }

        /// <summary>Makes the save the newest one larp tells the game about (its manifest's time is now).</summary>
        public static void MarkNewest(SaveInfo s) => File.SetLastWriteTime(Path.Combine(s.Version, "manifest"), DateTime.Now);

        /// <summary>Puts the save (its folder, with the current version only) in a zip that Import takes.</summary>
        public static void Export(SaveInfo s, string zip)
        {
            string part = zip + ".part";
            if (File.Exists(part)) File.Delete(part);
            using (var z = System.IO.Compression.ZipFile.Open(part, System.IO.Compression.ZipArchiveMode.Create))
            {
                string v = Path.GetFileName(s.Version);
                foreach (string f in Directory.GetFiles(s.Version))
                    System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(z, f, s.FolderName + "/" + v + "/" + Path.GetFileName(f));
            }
            if (File.Exists(zip)) File.Delete(zip);
            File.Move(part, zip);
        }

        /// <summary>A save inside a zip: where its folder is in the zip, its folder's name and its current version's entries.</summary>
        public sealed class Packed
        {
            public string Path, FolderName, Name, Display;
            public List<System.IO.Compression.ZipArchiveEntry> Entries;
        }

        /// <summary>The saves in a zip (an exported save, or a backup of every save): for each save folder, its highest
        /// version whose manifest reads and whose data files are all there.</summary>
        public static List<Packed> SavesIn(System.IO.Compression.ZipArchive zip)
        {
            var found = new List<Packed>();
            var byDir = zip.Entries.Where(e => e.Name.Length > 0)
                .GroupBy(e => { string f = e.FullName.Replace('\\', '/'); int i = f.LastIndexOf('/'); return i < 0 ? "" : f.Substring(0, i); }, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var best = new Dictionary<string, (int N, Packed P)>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in byDir)
            {
                string dir = kv.Key;
                int cut = dir.LastIndexOf('/');
                string vName = cut < 0 ? dir : dir.Substring(cut + 1), saveDir = cut < 0 ? "" : dir.Substring(0, cut);
                var m = VersionDir.Match(vName);
                if (!m.Success || saveDir.Length == 0 || !int.TryParse(m.Groups[1].Value, out int n)) continue;
                var manifest = kv.Value.FirstOrDefault(e => e.Name.Equals("manifest", StringComparison.OrdinalIgnoreCase));
                if (manifest == null || manifest.Length > 1 << 20) continue;
                List<string> parts;
                using (var st = manifest.Open()) { var ms = new MemoryStream(); st.CopyTo(ms); parts = Strings(ms.ToArray()); }
                if (parts == null || parts.Count < 2) continue;
                string folderName = saveDir.Substring(saveDir.LastIndexOf('/') + 1);
                if (!folderName.Equals(FolderNameOf(parts[0]), StringComparison.OrdinalIgnoreCase)) continue; // not this save's folder
                if (Enumerable.Range(0, parts.Count - 2).Any(i => !kv.Value.Any(e => e.Name == i.ToString()))) continue; // not whole
                if (best.TryGetValue(saveDir, out var had) && had.N >= n) continue;
                best[saveDir] = (n, new Packed { Path = saveDir, FolderName = folderName, Name = parts[0], Display = parts[1], Entries = kv.Value });
            }
            found.AddRange(best.Values.Select(b => b.P));
            return found;
        }

        /// <summary>Puts a save from a zip in the folder <paramref name="dest"/> (its save folder inside it), in place of
        /// the save there of the same name. The new one is written whole beside it first.</summary>
        public static void PutBack(Packed p, string dest)
        {
            string target = Path.Combine(dest, p.FolderName), staged = target + ".ignition-new";
            if (Directory.Exists(staged)) Directory.Delete(staged, true);
            string v = Path.Combine(staged, "v1");
            Directory.CreateDirectory(v);
            try
            {
                foreach (var e in p.Entries)
                {
                    if (e.Name.Contains("/") || e.Name.Contains("\\") || e.Name.Contains("..") || e.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                        throw new InvalidDataException("Invalid filename in the save archive.");
                    System.IO.Compression.ZipFileExtensions.ExtractToFile(e, Path.Combine(v, e.Name), true);
                }
                CommitSave(staged, target);
            }
            catch { try { Directory.Delete(staged, true); } catch { } throw; }
        }

        // ---------------------------------------------------------------- saves from another launcher

        /// <summary>A folder another launcher (or larp on its own) keeps the game's saves in, and the saves in it.</summary>
        public sealed class Place
        {
            public string Name, Dir;
            public List<SaveInfo> Saves;
        }

        static string Full(string dir) { try { return Path.GetFullPath(dir).TrimEnd('\\'); } catch { return dir; } }

        /// <summary>The places other launchers keep saves, that hold any and aren't this package's own: larp's own
        /// folder (%LOCALAPPDATA%\larp\data, where larp keeps them when the launcher that starts it doesn't say where),
        /// a LARP_DATA_DIR set in Windows, and Darner's data folder.</summary>
        public static List<Place> OtherPlaces(Package pkg)
        {
            var places = new List<Place>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Full(pkg.DataDir) };
            void add(string name, Func<string> dir)
            {
                string d;
                try { d = dir(); } catch { return; }
                if (string.IsNullOrWhiteSpace(d) || !seen.Add(Full(d))) return;
                var saves = Find(d);
                if (saves.Count > 0) places.Add(new Place { Name = name, Dir = d, Saves = saves });
            }
            string local = Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            add(L.T("larp's own folder"), () => Path.Combine(local, "larp", "data"));
            add("LARP_DATA_DIR", () => Environment.GetEnvironmentVariable("LARP_DATA_DIR", EnvironmentVariableTarget.User)
                                       ?? Environment.GetEnvironmentVariable("LARP_DATA_DIR", EnvironmentVariableTarget.Machine));
            add("Darner", Darner.DataDir);
            // Ignition's other installs (each keeps its saves in its own data\)
            foreach (string other in Carry.Others(pkg.Root))
                add("Ignition: " + other, () => Path.Combine(other, "data"));
            // a fork of larp started by its own scripts keeps its saves in a folder of its own, as GimzzyLarp's in
            // %APPDATA%\GimzzyLarp\data: any folder with larp in its name there or in %LOCALAPPDATA%
            string roaming = Environment.GetEnvironmentVariable("APPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            foreach (string root in new[] { roaming, local }.Where(r => !string.IsNullOrEmpty(r)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string[] dirs;
                try { dirs = Directory.GetDirectories(root, "*larp*"); } catch { continue; }
                foreach (string d in dirs.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    add(Path.GetFileName(d), () => Path.Combine(d, "data"));
            }
            return places;
        }

        /// <summary>The saves in a folder picked by hand: another launcher's folder (its data\ folder, when it has one
        /// with saves) or the folder the saves are in. Null when it holds none.</summary>
        public static Place PlaceIn(string folder)
        {
            string data = Path.Combine(folder, "data");
            var saves = Directory.Exists(data) ? Find(data) : new List<SaveInfo>();
            if (saves.Count == 0) { data = folder; saves = Find(folder); }
            return saves.Count == 0 ? null : new Place { Name = Path.GetFileName(Full(folder)), Dir = data, Saves = saves };
        }

        /// <summary>Whether two folders are the same one.</summary>
        public static bool Same(string a, string b) => string.Equals(Full(a), Full(b), StringComparison.OrdinalIgnoreCase);

        /// <summary>Where a save from elsewhere goes in this package: the same place under data\ (from the title's
        /// folder on: &lt;title&gt;\saves\&lt;user&gt;\&lt;configuration&gt;), else the folder the saves here are in, else null.</summary>
        public static string Destination(Package pkg, SaveInfo s)
        {
            var parts = Path.GetDirectoryName(s.Folder).Split('\\');
            int at = Array.FindLastIndex(parts, p => p.Equals("saves", StringComparison.OrdinalIgnoreCase));
            if (at >= 1) return Path.Combine(new[] { pkg.DataDir }.Concat(parts.Skip(at - 1)).ToArray());
            return Home(pkg);
        }

        /// <summary>Copies a save (its current version) into the folder <paramref name="dest"/>, in place of the save
        /// there of the same name. The copy is written whole beside it first; the save it was copied from stays.</summary>
        public static void CopyIn(SaveInfo s, string dest)
        {
            if (s.Files.Count != s.Blobs.Count) throw new IOException(L.T("Some of the save's data files are missing."));
            Directory.CreateDirectory(dest);
            string target = Path.Combine(dest, s.FolderName), staged = target + ".ignition-new";
            if (Directory.Exists(staged)) Directory.Delete(staged, true);
            string v = Path.Combine(staged, "v1");
            Directory.CreateDirectory(v);
            try
            {
                for (int i = 0; i < s.Blobs.Count; i++) File.Copy(Path.Combine(s.Version, i.ToString()), Path.Combine(v, i.ToString()));
                string manifest = Path.Combine(v, "manifest");
                File.Copy(Path.Combine(s.Version, "manifest"), manifest);
                File.SetLastWriteTime(manifest, s.Modified); // when it was saved stays as it was
                CommitSave(staged, target);
            }
            catch { try { Directory.Delete(staged, true); } catch { } throw; }
        }

        static void CommitSave(string staged, string target)
        {
            string gone = target + ".gone";
            if (Directory.Exists(gone))
            {
                if (Directory.Exists(target)) throw new IOException("An older save backup still exists. Keep it elsewhere before restoring this slot: " + gone);
                Directory.Move(gone, target);
            }
            if (Directory.Exists(target)) Directory.Move(target, gone);
            try { Directory.Move(staged, target); }
            catch { if (!Directory.Exists(target) && Directory.Exists(gone)) Directory.Move(gone, target); throw; }
            if (Directory.Exists(gone)) try { Directory.Delete(gone, true); } catch (IOException) { }
        }

        /// <summary>Sends the save's folder to the Recycle Bin.</summary>
        public static void Delete(SaveInfo s) =>
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(s.Folder, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);

        static readonly (string Match, string File)[] MissionThumbRules =
        {
            // Chapter 1 + Milestone overrides (longest / exact matches first)
            ("clean up after donnie", "clean-up-donnie.jpg"),
            ("the end of the road", "end-of-the-road.jpg"),
            ("unwanted attention", "unwanted-attention.jpg"),
            ("discharge time", "discharge-time.jpg"),
            ("home sweet home", "home-sweet-home.jpg"),
            ("just a scratch", "just-a-scratch.jpg"),
            ("island dreams", "island-dreams.jpg"),
            ("recalibration", "recalibration.jpg"),
            ("down to earth", "down-to-earth.jpg"),
            ("company cars", "company-cars.jpg"),
            ("gone fishing", "gone-fishing.jpg"),
            ("coming home", "coming-home.jpg"),
            ("clear skies", "clear-skies.jpg"),
            ("day release", "day-release.jpg"),
            ("tourist trap", "tourist-trap.jpg"),
            ("bye bye don", "don-gone.jpg"),
            ("hey arnold", "hey-arnold.jpg"),
            ("jason house", "jason-house.jpg"),
            ("fang shui", "fang-shui.jpg"),
            ("prologue", "prologue.jpg"),
            ("pipework", "pipework.jpg"),
            ("lab fees", "lab-fees.jpg"),
            ("gear up", "gear-up.jpg"),
            ("buck me", "buck-me.jpg"),
            ("swamped", "swamped.jpg"),
            ("don gone", "don-gone.jpg"),
            // Chapter 2: Paradise Lost
            ("prepare for vice city", "prepare-for-vice-city.jpg"),
            ("behind on payments", "behind-on-payments.jpg"),
            ("painkiller supplier", "painkiller-supplier.jpg"),
            ("take care of jason", "take-care-of-jason.jpg"),
            ("overnight charges", "overnight-charges.jpg"),
            ("what's in the bag", "whats-in-the-bag.jpg"),
            ("afternoon delight", "afternoon-delight.jpg"),
            ("ambulance chaser", "ambulance-chaser.jpg"),
            ("how do i look", "how-do-i-look.jpg"),
            ("breakfast run", "breakfast-run.jpg"),
            ("just moved in", "just-moved-in.jpg"),
            ("daily driver", "daily-driver.jpg"),
            ("coffee break", "coffee-break.jpg"),
            ("checking out", "checking-out.jpg"),
            ("girls' trip", "girls-trip.jpg"),
            ("girls trip", "girls-trip.jpg"),
            ("slam dunk", "slam-dunk.jpg"),
            ("new look", "new-look.jpg"),
            ("moses", "chapter3-moses.jpg"),
            // Chapter 3: TADM
            ("sinfrontera national bank", "sinfrontera-national-bank.jpg"),
            ("south leonida real estate", "south-leonida-real-estate.jpg"),
            ("steal the zorruso", "clonin-keys.jpg"),
            ("welcome to vice city", "welcome-to-vice-city.jpg"),
            ("dubious provenance", "dubious-provenance.jpg"),
            ("crosstown traffic", "crosstown-traffic.jpg"),
            ("first impressions", "first-impressions.jpg"),
            ("here, kitty kitty", "here-kitty-kitty.jpg"),
            ("here kitty kitty", "here-kitty-kitty.jpg"),
            ("the cartel heist", "the-cartel-heist.jpg"),
            ("the missing link", "the-missing-link.jpg"),
            ("company property", "company-property.jpg"),
            ("security expert", "security-expert.jpg"),
            ("mami knows best", "mami-knows-best.jpg"),
            ("meet the heders", "meet-the-heders.jpg"),
            ("caught slipping", "caught-slipping.jpg"),
            ("dealer's choice", "dealers-choice.jpg"),
            ("dealers choice", "dealers-choice.jpg"),
            ("hidden charges", "hidden-charges.jpg"),
            ("clonin' keys", "clonin-keys.jpg"),
            ("credit check", "credit-check.jpg"),
            ("boobie time", "boobie-time.jpg"),
            ("top billing", "top-billing.jpg"),
            ("car service", "car-service.jpg"),
            ("ride or die", "ride-or-die.jpg"),
            ("bricked up", "bricked-up.jpg"),
            ("safe word", "safe-word.jpg"),
            ("cooties", "cooties.jpg"),
            ("tyrone", "tyrone.jpg"),
            // Chapter 4: Vice City, Baby
            ("adventures in babysitting", "adventures-in-babysitting.jpg"),
            ("close surveillance", "close-surveillance.jpg"),
            ("starting from zero", "starting-from-zero.jpg"),
            ("too much baggage", "too-much-baggage.jpg"),
            ("delivery method", "delivery-method.jpg"),
            ("cash injections", "cash-injections.jpg"),
            ("fresh evidence", "fresh-evidence.jpg"),
            ("vcia takedown", "vcia-takedown.jpg"),
            ("heavy lifting", "heavy-lifting.jpg"),
            ("team building", "team-building.jpg"),
            ("fully catered", "fully-catered.jpg"),
            ("amateur hour", "amateur-hour.jpg"),
            ("another life", "another-life.jpg"),
            ("making gainz", "making-gainz.jpg"),
            ("child's play", "childs-play.jpg"),
            ("childs play", "childs-play.jpg"),
            ("ocean beach", "ocean-beach.jpg"),
            ("photo/shoot", "photo-shoot.jpg"),
            ("photo shoot", "photo-shoot.jpg"),
            ("party hard", "party-hard.jpg"),
            ("dirty work", "dirty-work.jpg"),
            ("power play", "power-play.jpg"),
            ("headliners", "headliners.jpg"),
            ("lawyer up", "lawyer-up.jpg"),
            ("pool day", "pool-day.jpg"),
            ("watch it", "watch-it.jpg"),
            ("sunset", "sunset.jpg"),
            // Chapter 5: Top of the World, Ma
            ("operation savage glory", "operation-savage-glory.jpg"),
            ("protective custody", "protective-custody.jpg"),
            ("unfinished business", "unfinished-business.jpg"),
            ("taking liberties", "taking-liberties.jpg"),
            ("bird in the hand", "bird-in-the-hand.jpg"),
            ("pay abe's fee", "pay-abes-fee.jpg"),
            ("pay abes fee", "pay-abes-fee.jpg"),
            ("honest abe", "honest-abe.jpg"),
            ("doggie bag", "doggie-bag.jpg"),
            ("vc baby", "vc-baby.jpg"),
            // Milestones / starters
            ("modded starter", "modded-starter.jpg"),
            ("chapter 3", "chapter3-start.jpg"),
            ("chapter 2", "chapter2-progress.jpg"),
            ("chapter 1", "pipework.jpg"),
        };

        static void ReadAsavHeader(SaveInfo s)
        {
            bool isSarc = s.Name != null && Regex.IsMatch(s.Name, @"^SARC\d+$", RegexOptions.IgnoreCase);

            string mission = null;
            int hdrPct = -1;

            // Check Xbox Save Game Header (usually file "1", ~296 bytes, uint32 version = 6) first to match header %,
            // then fall back to the ASAV container (usually file "0", magic "ASAV", UTF-16LE title at 0x28, float % at 0x158).
            foreach (string f in s.Files.OrderBy(p => { try { return new FileInfo(p).Length; } catch { return long.MaxValue; } }))
            {
                byte[] buf = new byte[512];
                int got = 0;
                try
                {
                    using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        int n;
                        while (got < buf.Length && (n = fs.Read(buf, got, buf.Length - got)) > 0) got += n;
                    }
                }
                catch { continue; }

                if (got >= 40 && buf[0] == 6 && buf[1] == 0 && buf[2] == 0 && buf[3] == 0)
                {
                    int hdrWord = buf[26] | (buf[27] << 8);
                    int p = (int)(hdrWord / 65535.0 * 100.0 + 0.5);
                    if (buf[27] == 0xFF || p > 100) p = 100;
                    string t = DecodeUtf16LeZ(buf, 36, got);
                    if (!string.IsNullOrEmpty(t))
                    {
                        mission = t;
                        hdrPct = p;
                        break;
                    }
                }
                else if (got >= 0x160 && buf[0] == 'A' && buf[1] == 'S' && buf[2] == 'A' && buf[3] == 'V')
                {
                    string t = DecodeUtf16LeZ(buf, 0x28, got);
                    float rawPct = BitConverter.ToSingle(buf, 0x158);
                    int p = (!float.IsNaN(rawPct) && !float.IsInfinity(rawPct) && rawPct >= 0f && rawPct <= 100f)
                        ? (int)Math.Round(rawPct)
                        : -1;
                    if (!string.IsNullOrEmpty(t)) mission = t;
                    if (p >= 0) hdrPct = p;
                }
            }

            if (!isSarc && hdrPct <= 0) return;
            s.Mission = mission;
            s.Percent = hdrPct;
            // The game names its own autosaves "... (Autosave)"; nothing else marks one.
            s.IsAutosave = !string.IsNullOrEmpty(mission) && mission.IndexOf("autosave", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static string DecodeUtf16LeZ(byte[] b, int offset, int length)
        {
            var sb = new StringBuilder();
            for (int i = offset; i + 1 < length; i += 2)
            {
                char ch = (char)(b[i] | (b[i + 1] << 8));
                if (ch == '\0') break;
                if (ch >= 0x20 && ch < 0x7F) sb.Append(ch);
            }
            return sb.ToString().Trim();
        }

        /// <summary>A picture kept inside the save (a JPEG or PNG among its data, as GTA V's saves had), or else
        /// the mission picture for its mission name, from <paramref name="thumbsDir"/> or the repository's art\thumbs.</summary>
        public static Image Picture(SaveInfo s, string thumbsDir)
        {
            foreach (string f in s.Files.OrderBy(f => new FileInfo(f).Length))
            {
                byte[] b;
                try
                {
                    using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        b = new byte[(int)Math.Min(fs.Length, 16L << 20)];
                        int got = 0, n;
                        while (got < b.Length && (n = fs.Read(b, got, b.Length - got)) > 0) got += n;
                    }
                }
                catch { continue; }
                var img = Find(b, new byte[] { 0xFF, 0xD8, 0xFF }) ?? Find(b, new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
                if (img != null) return img;
            }
            return MissionThumb(s, thumbsDir);
        }

        /// <summary>Mission pictures that failed to download this run, so each is tried once.</summary>
        static readonly HashSet<string> missingThumbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The picture for the save's mission: kept in <paramref name="dir"/> once downloaded from the
        /// repository's art\thumbs, so it comes from GitHub only the first time.</summary>
        static Image MissionThumb(SaveInfo s, string dir)
        {
            string hay = string.Join(" ", new[] { s.Mission, s.Title, s.Display, s.Name }.Where(x => !string.IsNullOrWhiteSpace(x))).ToLowerInvariant();
            if (hay.Length == 0 || string.IsNullOrEmpty(dir)) return null;
            string file = null;
            foreach (var r in MissionThumbRules)
            {
                if (hay.Contains(r.Match)) { file = r.File; break; }
            }
            if (file == null) return null;
            string path = Path.Combine(dir, file);
            try
            {
                if (File.Exists(path)) return Decode(File.ReadAllBytes(path));
                lock (missingThumbs) if (missingThumbs.Contains(file)) return null;
                byte[] bytes = ModCatalog.GetBytes("https://raw.githubusercontent.com/" + GitHub.IgnitionRepo + "/main/art/thumbs/" + file);
                var img = Decode(bytes);
                if (img == null) { lock (missingThumbs) missingThumbs.Add(file); return null; }
                try
                {
                    Directory.CreateDirectory(dir);
                    File.WriteAllBytes(path + ".new", bytes);
                    if (File.Exists(path)) File.Delete(path + ".new"); else File.Move(path + ".new", path);
                }
                catch { } // shown this time, fetched again next time
                return img;
            }
            catch { lock (missingThumbs) missingThumbs.Add(file); return null; }
        }

        /// <summary>A copy of the picture in <paramref name="bytes"/>, holding no stream open; null if it isn't one.</summary>
        static Image Decode(byte[] bytes)
        {
            try
            {
                using (var ms = new MemoryStream(bytes))
                using (var raw = Image.FromStream(ms, false, true))
                    return new Bitmap(raw);
            }
            catch { return null; }
        }

        /// <summary>The first picture starting with <paramref name="sig"/> that decodes and isn't tiny (an icon).</summary>
        static Image Find(byte[] b, byte[] sig)
        {
            for (int at = IndexOf(b, sig, 0), tries = 0; at >= 0 && tries < 8; at = IndexOf(b, sig, at + 1), tries++)
            {
                try
                {
                    // GDI+ reads to the picture's own end and ignores what follows
                    var ms = new MemoryStream(b, at, b.Length - at, false);
                    using (var raw = Image.FromStream(ms, false, true))
                        if (raw.Width >= 96 && raw.Height >= 54) return new Bitmap(raw);
                }
                catch { }
            }
            return null;
        }

        static int IndexOf(byte[] b, byte[] sig, int from)
        {
            for (int i = from; i <= b.Length - sig.Length; i++)
            {
                if (b[i] != sig[0]) continue;
                int j = 1;
                while (j < sig.Length && b[i + j] == sig[j]) j++;
                if (j == sig.Length) return i;
            }
            return -1;
        }
    }
}
