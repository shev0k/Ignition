// The Saves tab, the save manager: the game's saves as cards (the picture a save keeps, when it has one; its name, when
// it was saved and its size), with Back up now, Restore (the saves from a backup), Import (an exported save), Open folder
// Transfer saves (copies them in from another launcher) and Refresh. A card opens the save's own window (SaveWindow): rename, play from it, export, delete. Nothing changes a
// save while the game runs, and every change that replaces or removes one backs every save up first.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Ignition
{
    sealed class SavesPage : Control
    {
        readonly Package pkg;
        readonly Action<string> log;
        readonly Label summary, empty;
        readonly PillButton backup, restore, import, transfer, openFolder, refresh;
        readonly Func<bool> gameRunning;
        readonly Action play;
        readonly StayPanel host;
        readonly SaveCards cards;
        readonly Dictionary<string, Image> pictures = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        bool loading;

        int S(float v) => (int)Math.Round(v * DeviceDpi / 96f * Theme.Zoom);

        public SavesPage(Package pkg, Action<string> log, Func<bool> gameRunning, Action play)
        {
            this.pkg = pkg; this.log = log; this.gameRunning = gameRunning; this.play = play;
            BackColor = Theme.Dialog;
            Font = Theme.Z(Theme.Body);
            DoubleBuffered = true;
            summary = new Label { AutoSize = true, ForeColor = Theme.DialogText, UseMnemonic = false, Font = Theme.Z(Theme.BodyBold) };
            empty = new Label { AutoSize = true, ForeColor = Theme.DialogText, UseMnemonic = false, Text = L.T("Looking for saves…") };
            backup = new PillButton(L.T("Back up now"), true, 9.75f);
            openFolder = new PillButton(L.T("Open folder"), false, 9.75f);
            refresh = new PillButton(L.T("Refresh"), false, 9.75f);
            restore = new PillButton(L.T("Restore…"), false, 9.75f);
            import = new PillButton(L.T("Import…"), false, 9.75f);
            transfer = new PillButton(L.T("Transfer saves…"), false, 9.75f);
            backup.Click += (s, e) => BackUp();
            restore.Click += (s, e) => Restore();
            import.Click += (s, e) => Import();
            transfer.Click += (s, e) => Transfer();
            openFolder.Click += (s, e) => Open(System.IO.Directory.Exists(pkg.DataDir) ? pkg.DataDir : pkg.Root);
            refresh.Click += (s, e) => Reload();
            cards = new SaveCards(id => pictures.TryGetValue(id, out var p) ? p : null);
            cards.Picked += Manage;
            host = new StayPanel { AutoScroll = true, BackColor = Theme.Dialog };
            host.HandleCreated += (s, e) => { try { SetWindowTheme(host.Handle, Theme.Light ? "Explorer" : "DarkMode_Explorer", null); } catch { } };
            host.Controls.Add(cards);
            Controls.AddRange(new Control[] { summary, backup, restore, import, transfer, openFolder, refresh, host, empty });
            // the summary sizes itself to its text: the row is placed again then
            summary.SizeChanged += (s, e) => Arrange();
        }

        [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

        static void Open(string dir) { try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true }); } catch { } }

        /// <summary>Each time the tab is shown: the saves as they are now.</summary>
        public void Opened() => Reload();

        void Reload(string note = null)
        {
            if (loading || IsDisposed) return;
            if (!IsHandleCreated) CreateHandle();
            loading = true;
            refresh.Enabled = false;
            Task.Run(() => Saves.Find(pkg)).ContinueWith(t =>
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke((Action)(() =>
                {
                    loading = false;
                    refresh.Enabled = true;
                    var list = t.IsFaulted ? new List<SaveInfo>() : t.Result;
                    cards.Items = list;
                    string countText = list.Count == 1 ? L.T("1 save") : L.F("{0} saves", list.Count);
                    string topText = list.Count > 0 && list[0].Percent >= 0 ? "  ·  " + list[0].Title + " (" + list[0].Percent + "%)" : "";
                    summary.Text = note ?? (list.Count == 0 ? "" : countText + "  ·  " + Tools.Size(list.Sum(s => s.Size)) + topText);
                    empty.Text = list.Count > 0 ? "" : L.T("No saves yet. They show here once the game has saved.");
                    Arrange();
                    // the pictures the saves keep, one by one
                    foreach (var s in list.Where(x => !pictures.ContainsKey(x.Version)))
                    {
                        var save = s;
                        Task.Run(() => { try { return Saves.Picture(save, System.IO.Path.Combine(pkg.AssetsDir, "thumbs")); } catch { return null; } }).ContinueWith(p =>
                        {
                            if (IsDisposed || !IsHandleCreated) return;
                            BeginInvoke((Action)(() => { pictures[save.Version] = p.Result; cards.Invalidate(); }));
                        });
                    }
                }));
            });
        }

        void BackUp()
        {
            backup.Enabled = false;
            Task.Run(() => { using var lease = ManagedSaveBackup.Lock(pkg); return Tools.BackupSaves(pkg); }).ContinueWith(t =>
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke((Action)(() =>
                {
                    backup.Enabled = true;
                    if (t.IsFaulted) { summary.Text = L.T("Couldn't back up:") + " " + t.Exception.GetBaseException().Message; log?.Invoke("saves backup: " + t.Exception.GetBaseException().Message); }
                    else summary.Text = t.Result == null ? L.T("Nothing to back up yet.") : L.F("Backed up to {0}", "backups\\" + System.IO.Path.GetFileName(t.Result));
                    Arrange();
                }));
            });
        }

        // ---------------------------------------------------------------- the save manager

        void Say(string text) { summary.Text = text; Arrange(); }

        bool Refused()
        {
            if (!gameRunning()) return false;
            Say(L.T("Close the game first, because it may write the save while it runs."));
            return true;
        }

        /// <summary>A card clicked: the save's own window.</summary>
        void Manage(SaveInfo s)
        {
            using (var w = new SaveWindow(pkg, s, pictures.TryGetValue(s.Version, out var p) ? p : null, gameRunning))
            {
                w.ShowDialog(FindForm());
                if (w.Result == SaveWindow.Outcome.None) return;
                log?.Invoke("saves: " + (w.Result == SaveWindow.Outcome.Play ? "play from " : "changed ") + s.FolderName);
                Reload();
                if (w.Result == SaveWindow.Outcome.Play) play?.Invoke();
            }
        }

        /// <summary>Puts back the saves a backup holds, each in its own place under data\ (saves made since stay;
        /// nothing else of data\ changes). Every save is backed up first.</summary>
        void Restore()
        {
            if (Refused()) return;
            string accountId = Accounts.CurrentId(pkg);
            string dir = Tools.BackupDir(pkg);
            string file;
            using (var dlg = new OpenFileDialog
            {
                Title = L.T("Restore saves from a backup"), Filter = L.T("Zip files") + " (*.zip)|*.zip",
                InitialDirectory = System.IO.Directory.Exists(dir) ? dir : pkg.Root,
            })
            {
                if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
                file = dlg.FileName;
            }
            try
            {
                using (var zip = System.IO.Compression.ZipFile.OpenRead(file))
                {
                    var found = Saves.SavesIn(zip).Where(x => x.Path.Contains("/")).ToList();
                    if (found.Count == 0) { Say(L.T("That zip doesn't hold a backup of saves. Use Import for an exported save.")); return; }
                    if (Dialog.Show(FindForm(), L.T("Restore saves"),
                            L.F("Put back the {0} saves from {1}? Each one replaces the save with the same name, and saves made since then stay. Ignition backs up every save first.", found.Count, System.IO.Path.GetFileName(file)),
                            new[] { L.T("Cancel"), L.T("Restore") }, 1, 0) != 1) return;
                    using var lease = ManagedSaveBackup.Lock(pkg, accountId);
                    string root = System.IO.Path.GetFullPath(pkg.DataDir).TrimEnd('\\') + "\\";
                    Tools.BackupSaves(pkg);
                    int done = 0;
                    foreach (var save in found)
                    {
                        string parent = System.IO.Path.GetFullPath(System.IO.Path.Combine(pkg.DataDir, save.Path.Substring(0, save.Path.LastIndexOf('/')).Replace('/', '\\')));
                        if (!(parent.TrimEnd('\\') + "\\").StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // outside data\
                        parent = ManagedSaveBackup.Slot(pkg, parent);
                        System.IO.Directory.CreateDirectory(parent);
                        Saves.PutBack(save, parent);
                        done++;
                    }
                    log?.Invoke("saves: restored " + done + " from " + file);
                    Say(L.F("Restored {0} saves.", done));
                }
            }
            catch (Exception ex) { Say(L.T("Couldn't restore the saves:") + " " + ex.Message); log?.Invoke("saves restore: " + ex.Message); }
            Reload();
        }

        /// <summary>Puts in the saves of a zip made with Export (or any zip holding a save's folder), beside the game's
        /// saves. One of the same name is replaced, after every save is backed up.</summary>
        void Import()
        {
            if (Refused()) return;
            string accountId = Accounts.CurrentId(pkg);
            string home = Saves.Home(pkg);
            if (home == null)
            {
                Say(Saves.Find(pkg).Count == 0 ? L.T("Save once in the game first, so Ignition knows where its saves go.")
                                               : L.T("The game keeps saves in more than one place, so Ignition can't tell where to put it. Use Open folder to copy it in."));
                return;
            }
            string file;
            using (var dlg = new OpenFileDialog { Title = L.T("Import a save"), Filter = L.T("Zip files") + " (*.zip)|*.zip" })
            {
                if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
                file = dlg.FileName;
            }
            try
            {
                using (var zip = System.IO.Compression.ZipFile.OpenRead(file))
                {
                    var found = Saves.SavesIn(zip);
                    if (found.Count == 0) { Say(L.T("That zip holds no save.")); return; }
                    var have = new HashSet<string>(Saves.Find(pkg).Select(x => x.FolderName), StringComparer.OrdinalIgnoreCase);
                    var replaced = found.Where(x => have.Contains(x.FolderName)).ToList();
                    if (replaced.Count > 0 && Dialog.Show(FindForm(), L.T("Replace saves?"),
                            L.F("{0} of the saves in the zip replace saves you have: {1}. Ignition backs up every save first.", replaced.Count, string.Join(", ", replaced.Select(x => x.Display.Length > 0 ? x.Display : x.Name))),
                            new[] { L.T("Cancel"), L.T("Replace") }, 1, 0) != 1) return;
                    using var lease = ManagedSaveBackup.Lock(pkg, accountId);
                    if (replaced.Count > 0 || ManagedClient.Owns(pkg)) Tools.BackupSaves(pkg);
                    foreach (var save in found) Saves.PutBack(save, ManagedSaveBackup.Slot(pkg, home));
                    log?.Invoke("saves: imported " + found.Count + " from " + file);
                    Say(found.Count == 1 ? L.T("Imported 1 save.") : L.F("Imported {0} saves.", found.Count));
                }
            }
            catch (Exception ex) { Say(L.T("Couldn't import:") + " " + ex.Message); log?.Invoke("saves import: " + ex.Message); }
            Reload();
        }

        /// <summary>Brings in the saves another launcher keeps: the ones found in the usual places, or in a folder
        /// picked by hand. They are copied (the other launcher keeps its own) to the same place under data\. A save
        /// already here of the same name is replaced only when asked, after every save is backed up.</summary>
        void Transfer()
        {
            if (Refused()) return;
            transfer.Enabled = false;
            Say(L.T("Looking for saves from other launchers…"));
            Task.Run(() => Saves.OtherPlaces(pkg)).ContinueWith(t =>
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke((Action)(() =>
                {
                    transfer.Enabled = true;
                    var found = t.IsFaulted ? new List<Saves.Place>() : t.Result;
                    if (found.Count > 0)
                    {
                        string list = string.Join("\n", found.Select(p => "•  " + p.Name + ": " + (p.Saves.Count == 1 ? L.T("1 save") : L.F("{0} saves", p.Saves.Count))));
                        int pick = Dialog.Show(FindForm(), L.T("Transfer saves"),
                            L.F("Saves from another launcher:\n{0}\n\nTransfer copies them here and leaves the originals where they are. If your other launcher keeps them somewhere else, pick its folder.", list),
                            new[] { L.T("Cancel"), L.T("Pick a folder…"), L.T("Transfer") }, 2, 0);
                        if (pick == 2) { Bring(found); return; }
                        if (pick != 1) { Reload(); return; }
                    }
                    PickPlace(found.Count == 0);
                }));
            });
        }

        /// <summary>The other launcher's folder, picked by hand; its saves are then brought in.</summary>
        void PickPlace(bool noneFound)
        {
            string folder;
            using (var dlg = new FolderBrowserDialog
            {
                Description = noneFound ? L.T("Ignition found no saves from other launchers in the usual places. Pick the other launcher's folder, or the folder its saves are in.")
                                        : L.T("The other launcher's folder, or the folder its saves are in"),
                ShowNewFolderButton = false,
            })
            {
                if (dlg.ShowDialog(FindForm()) != DialogResult.OK) { Reload(); return; }
                folder = dlg.SelectedPath;
            }
            if (Saves.Same(folder, pkg.DataDir) || Saves.Same(folder, pkg.Root)) { Say(L.T("Those are the saves this launcher already has.")); return; }
            transfer.Enabled = false;
            Say(L.T("Looking for saves…"));
            Task.Run(() => Saves.PlaceIn(folder)).ContinueWith(t =>
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke((Action)(() =>
                {
                    transfer.Enabled = true;
                    var place = t.IsFaulted ? null : t.Result;
                    if (place == null) { Say(L.T("No saves in that folder.")); return; }
                    if (Saves.Same(place.Dir, pkg.DataDir)) { Say(L.T("Those are the saves this launcher already has.")); return; }
                    Bring(new List<Saves.Place> { place });
                }));
            });
        }

        void Bring(List<Saves.Place> places)
        {
            if (Refused()) return;
            // where each one goes; when two places hold the same save, the newer one
            var plan = new Dictionary<string, (SaveInfo Save, string Dest)>(StringComparer.OrdinalIgnoreCase);
            int nowhere = 0;
            foreach (var s in places.SelectMany(p => p.Saves))
            {
                string dest = Saves.Destination(pkg, s);
                if (dest == null) { nowhere++; log?.Invoke("saves transfer: " + s.FolderName + ": no place for it under data\\ (" + s.Folder + ")"); continue; }
                string target = System.IO.Path.Combine(dest, s.FolderName);
                if (!plan.TryGetValue(target, out var had) || had.Save.Modified < s.Modified) plan[target] = (s, dest);
            }
            if (plan.Count == 0) { Say(L.T("The game keeps saves in more than one place, so Ignition can't tell where to put it. Use Open folder to copy it in.")); return; }
            var clash = plan.Where(kv => System.IO.Directory.Exists(kv.Key)).ToList();
            if (clash.Count > 0)
            {
                int pick = Dialog.Show(FindForm(), L.T("Replace saves?"),
                    L.F("You already have {0} of these saves here: {1}. Replace them with the other launcher's copies? Ignition backs up every save first.",
                        clash.Count, string.Join(", ", clash.Select(kv => kv.Value.Save.Title))),
                    new[] { L.T("Cancel"), L.T("Keep mine"), L.T("Replace") }, 2, 0);
                if (pick == 0) { Reload(); return; }
                if (pick == 1) foreach (var kv in clash) plan.Remove(kv.Key);
            }
            int done = 0, failed = 0;
            try
            {
                using var lease = ManagedSaveBackup.Lock(pkg);
                if (ManagedClient.Owns(pkg))
                {
                    var destinations = plan.Values.Select(item => ManagedSaveBackup.DestinationAccount(pkg.Root,
                        System.IO.Path.Combine(ManagedClient.Profile, "data"), item.Dest)).Distinct().ToList();
                    foreach (var account in destinations) Tools.BackupSaves(pkg, account.Data, account.Id);
                }
                else if (plan.Keys.Any(System.IO.Directory.Exists)) Tools.BackupSaves(pkg);
                foreach (var item in plan.Values)
                {
                    try { Saves.CopyIn(item.Save, ManagedClient.Owns(pkg) ? ManagedSaveBackup.PhysicalPath(item.Dest) : item.Dest); done++; }
                    catch (Exception ex) { failed++; log?.Invoke("saves transfer: " + item.Save.FolderName + ": " + ex.Message); }
                }
            }
            catch (Exception ex) { Say(L.T("Couldn't back up:") + " " + ex.Message); log?.Invoke("saves transfer backup: " + ex.Message); return; }
            log?.Invoke("saves: transferred " + done + " from " + string.Join(", ", places.Select(p => p.Dir)));
            string note = done == 1 ? L.T("Transferred 1 save.") : L.F("Transferred {0} saves.", done);
            if (failed + nowhere > 0) note += "  " + L.F("Ignition couldn't copy {0}. The Log tab says why.", failed + nowhere);
            Reload(note);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); }

        bool arranging;

        void Arrange()
        {
            if (arranging) return;
            arranging = true;
            try { ArrangeNow(); } finally { arranging = false; }
        }

        void ArrangeNow()
        {
            int W = Width, H = Height;
            if (W <= 0) return;
            var row = new[] { refresh, openFolder, transfer, import, restore, backup };
            foreach (var b in row) b.Size = new Size(b.TextWidth + S(48), S(38)); // as the Mods tab's buttons
            // the buttons in a row at the right (a second row above when they don't fit in one); the summary beside the
            // top row when it fits, else on its own line under the buttons
            int bh = backup.Height, gap = S(10);
            bool two = row.Sum(b => b.Width) + gap * (row.Length - 1) > W;
            int x = W, y = two ? bh + gap : 0;
            for (int i = 0; i < row.Length; i++)
            {
                if (two && i == 3) { x = W; y = 0; } // Import, Restore and Back up on the top row
                x -= row[i].Width; row[i].Location = new Point(x, y); x -= gap;
            }
            int buttonsBottom = two ? 2 * bh + gap : bh;
            summary.MaximumSize = new Size(W, 0);
            int top;
            if (summary.PreferredWidth <= x - gap) { summary.Location = new Point(0, (bh - summary.Height) / 2); top = buttonsBottom + S(16); }
            else { summary.Location = new Point(0, buttonsBottom + S(12)); top = summary.Text.Length > 0 ? summary.Bottom + S(14) : buttonsBottom + S(16); }
            host.Bounds = new Rectangle(0, top, W, Math.Max(S(60), H - top));
            int needed = cards.HeightFor(host.ClientSize.Width);
            int cw = host.ClientSize.Width - (needed > host.ClientSize.Height ? SystemInformation.VerticalScrollBarWidth : 0);
            cards.Width = Math.Max(S(200), cw);
            cards.Height = Math.Max(1, cards.HeightFor(cards.Width));
            empty.MaximumSize = new Size(W, 0);
            empty.Location = new Point(0, top + S(4));
            empty.Visible = empty.Text.Length > 0;
            if (empty.Visible) empty.BringToFront();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) foreach (var p in pictures.Values) p?.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>The saves as cards: the save's picture (or a save icon), its name, when it was saved and its size.</summary>
    sealed class SaveCards : Control
    {
        readonly Func<string, Image> pictureOf;
        List<SaveInfo> items = new List<SaveInfo>();
        int hot = -1;
        public event Action<SaveInfo> Picked;

        public SaveCards(Func<string, Image> pictureOf)
        {
            this.pictureOf = pictureOf;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Dialog;
            Cursor = Cursors.Hand;
        }

        public List<SaveInfo> Items { get => items; set { items = value ?? new List<SaveInfo>(); hot = -1; Invalidate(); } }

        float K => DeviceDpi / 96f * Theme.Zoom;
        int Gap => (int)(16 * K);
        int Columns(int w) => Math.Max(1, (w + Gap) / ((int)(240 * K) + Gap));
        int CardW(int w) => (w - (Columns(w) - 1) * Gap) / Columns(w);
        int CardH(int w) => CardW(w) * 9 / 16 + (int)(70 * K);

        public int HeightFor(int w) => items.Count == 0 ? 0 : (items.Count + Columns(w) - 1) / Columns(w) * (CardH(w) + Gap) - Gap;

        Rectangle CardRect(int i)
        {
            int cols = Columns(Width), cw = CardW(Width), ch = CardH(Width);
            return new Rectangle(i % cols * (cw + Gap), i / cols * (ch + Gap), cw, ch);
        }

        int At(Point p) { for (int i = 0; i < items.Count; i++) if (CardRect(i).Contains(p)) return i; return -1; }

        protected override void OnMouseMove(MouseEventArgs e) { int h = At(e.Location); if (h != hot) { hot = h; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e) { base.OnMouseClick(e); int i = At(e.Location); if (i >= 0 && e.Button == MouseButtons.Left) Picked?.Invoke(items[i]); }

        static readonly Font Glyph = Theme.SystemFont("Segoe MDL2 Assets", 30f);
        static readonly Font BadgeFont = Theme.Pick("Text Bold", 7.5f);

        static void DrawBadgePill(Graphics g, string text, Font font, RectangleF bounds, Color back, Color border, Color fore, float radius)
        {
            using (var bp = Theme.Rounded(bounds, radius))
            {
                using (var bb = new SolidBrush(back)) g.FillPath(bb, bp);
                if (border.A > 0)
                    using (var pen = new Pen(border, 1f)) g.DrawPath(pen, bp);
            }
            TextRenderer.DrawText(g, text, font, Rectangle.Round(bounds), fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }

        static string CleanTitle(SaveInfo s)
        {
            string t = s.Title ?? "";
            if (t.StartsWith("(Autosave)", StringComparison.OrdinalIgnoreCase))
                t = t.Substring(10).Trim();
            return t.Length > 0 ? t : s.Title;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            float k = K;
            var title = Theme.Z(Theme.BodyBold); var small = Theme.Z(Theme.Small); var bf = Theme.Z(BadgeFont);
            for (int i = 0; i < items.Count; i++)
            {
                var r = CardRect(i);
                if (!e.ClipRectangle.IntersectsWith(r)) continue;
                var s = items[i];
                bool h = i == hot;
                using (var path = Theme.Rounded(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), 8 * k))
                using (var b = new SolidBrush(h ? Theme.FieldHover : Theme.Field))
                using (var pen = new Pen(h ? Theme.Accent : Theme.DialogLine, 1f))
                { g.FillPath(b, path); g.DrawPath(pen, path); }
                var pic = new RectangleF(r.X + 8 * k, r.Y + 8 * k, r.Width - 16 * k, (r.Width - 16 * k) * 9 / 16);
                var img = pictureOf(s.Version);
                if (img != null) ModArt.Draw(g, img, pic, 6 * k, h ? Theme.FieldHover : Theme.Field);
                else
                {
                    using (var path = Theme.Rounded(pic, 6 * k))
                    using (var b = new SolidBrush(Theme.Dialog)) g.FillPath(b, path);
                    TextRenderer.DrawText(g, "", Theme.Z(Glyph), Rectangle.Round(pic), Theme.Label,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }

                int tx = (int)(r.X + 10 * k), ty = (int)(pic.Bottom + 9 * k), tw = (int)(r.Width - 20 * k);
                string cardTitle = CleanTitle(s);
                int titleW = tw;
                if (s.Percent >= 0)
                {
                    string pctText = s.Percent + "%";
                    var ps = TextRenderer.MeasureText(pctText, bf);
                    float pw = ps.Width + 12 * k, ph = Math.Max(bf.Height + 5 * k, title.Height - 2 * k);
                    var pctRect = new RectangleF(r.Right - 10 * k - pw, ty + (title.Height - ph) / 2f, pw, ph);
                    DrawBadgePill(g, pctText, bf, pctRect,
                        Color.FromArgb(42, Theme.Accent), Color.FromArgb(140, Theme.Accent), Theme.Accent, 5 * k);
                    titleW = Math.Max(40, (int)(pctRect.Left - tx - 6 * k));
                }
                TextRenderer.DrawText(g, cardTitle, title, new Rectangle(tx, ty, titleW, title.Height + 2), Theme.Heading,
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

                int ry = ty + title.Height + (int)(5 * k);
                int subX = tx;
                if (!string.IsNullOrWhiteSpace(s.Mission))
                {
                    string kindText = Theme.Case(s.IsAutosave ? L.T("Autosave") : L.T("Manual"));
                    var ks = TextRenderer.MeasureText(kindText, bf);
                    float kw = ks.Width + 11 * k, kh = Math.Max(bf.Height + 4 * k, small.Height);
                    var kindRect = new RectangleF(tx, ry + (small.Height - kh) / 2f, kw, kh);
                    Color kBack = s.IsAutosave ? Color.FromArgb(42, Theme.Accent) : Theme.Dialog;
                    Color kLine = s.IsAutosave ? Color.FromArgb(140, Theme.Accent) : Theme.FieldLine;
                    Color kFore = s.IsAutosave ? Theme.Accent : Theme.Label;
                    DrawBadgePill(g, kindText, bf, kindRect, kBack, kLine, kFore, 4 * k);
                    subX = (int)(kindRect.Right + 6 * k);
                }

                string slotPart = !string.IsNullOrEmpty(s.Name) && !string.Equals(cardTitle, s.Name, StringComparison.OrdinalIgnoreCase) ? s.Name + " · " : "";
                string sub = slotPart + s.Modified.ToString("d MMM yyyy, HH:mm", L.Culture) + " · " + Tools.Size(s.Size);
                int subW = Math.Max(20, (int)(r.Right - 10 * k - subX));
                TextRenderer.DrawText(g, sub, small, new Rectangle(subX, ry, subW, small.Height + 2), Theme.Label,
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            }
        }
    }
}
