// The Saves tab's popup for one save (a card clicked): its picture, the name the game's save list shows (which can be
// changed), when it was saved, its size and folder; and what can be done with it: play from it, export it to a zip,
// open its folder, or delete it (to the Recycle Bin). Every change is refused while the game runs, and Delete backs
// every save up first. The window's frame is Dialog's and ControlsWindow's.
using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Ignition
{
    sealed class SaveWindow : Form
    {
        /// <summary>What the player did that the Saves tab acts on.</summary>
        public enum Outcome { None, Changed, Play }

        readonly SaveInfo save;
        readonly Package pkg;
        readonly Func<bool> gameRunning;
        readonly Image picture;
        readonly TextBox nameBox;
        readonly Label status;
        Point dragFrom;
        bool closing;

        public Outcome Result { get; private set; }

        int S(float v) => (int)Math.Round(v * DeviceDpi / 96f * Theme.Zoom);

        public SaveWindow(Package pkg, SaveInfo save, Image picture, Func<bool> gameRunning)
        {
            this.pkg = pkg; this.save = save; this.picture = picture; this.gameRunning = gameRunning;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            BackColor = Theme.Dialog;
            ForeColor = Theme.Text;
            Font = Theme.Z(Theme.Body);
            KeyPreview = true;
            DoubleBuffered = true;
            Text = save.Title;

            int W = S(860), right = S(44);
            var header = new DialogHeader(save.Title) { Dock = DockStyle.Top };
            header.Height = header.PreferredHeight;
            header.CloseClicked += (s, e) => CloseWith(Outcome.None);
            Drag(header);
            int left = header.TextLeft, top = header.Height + S(18);

            // the picture, at the left
            int picW = S(320), picH = picW * 9 / 16;
            var pic = new PictureFrame(picture) { Location = new Point(left, top), Size = new Size(picW, picH) };

            // what it is, at the right
            int x = left + picW + S(28), w = W - right - x;
            var details = new TableLayoutPanel { Location = new Point(x, top - S(14)), Width = w, AutoSize = true, ColumnCount = 1, BackColor = Theme.Dialog };
            details.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Add(details, Section(L.T("Name in the save list")));
            nameBox = new TextBox { Text = save.Display, BackColor = Theme.Field, ForeColor = Theme.Text, BorderStyle = BorderStyle.None, Font = Theme.Z(Theme.Body), MaxLength = 200 };
            Add(details, Field(nameBox, w));
            if (!string.IsNullOrWhiteSpace(save.Mission))
                Add(details, Fact(L.T("Mission"), save.Mission));
            if (save.Percent >= 0)
                Add(details, Fact(L.T("Progress"), save.Percent + "%"));
            if (!string.IsNullOrWhiteSpace(save.Mission))
                Add(details, Fact(L.T("Type"), save.IsAutosave ? L.T("Autosave") : L.T("Manual save")));
            Add(details, Fact(L.T("Saved"), save.Modified.ToString("d MMM yyyy, HH:mm", L.Culture)));
            Add(details, Fact(L.T("Size"), Tools.Size(save.Size)));
            Add(details, Fact(L.T("Save slot"), save.Name));

            int y = Math.Max(pic.Bottom, details.Top + details.PreferredSize.Height) + S(24);
            var actions = new FlowLayoutPanel { Location = new Point(left, y), Width = W - right - left, AutoSize = false, WrapContents = true, BackColor = Theme.Dialog };
            var play = Small(L.T("Play from this save"), true);
            var export = Small(L.T("Export…"), false);
            var open = Small(L.T("Open folder"), false);
            var delete = Small(L.T("Delete…"), false);
            play.Click += (s, e) => Play();
            export.Click += (s, e) => Export();
            open.Click += (s, e) => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + save.Folder + "\"") { UseShellExecute = true }); } catch { } };
            delete.Click += (s, e) => Delete();
            actions.Controls.AddRange(new Control[] { play, export, open, delete });
            var note = new Label
            {
                Text = L.T("Play from this save makes it the newest save larp tells the game about, then starts the game. If the game doesn't start on it, load it from the game's menu. The name is the one larp keeps for the save, and the game may show a different one. Ignition can't change what's inside a save (money, progress), because that's the game's own format.")
                    + " " + L.F("{0} added the mission names, progress and pictures.", "ZeroNuxi"),
                AutoSize = true, MaximumSize = new Size(W - right - left, 0), ForeColor = Theme.DialogText, UseMnemonic = false,
                Location = new Point(left, 0), Margin = new Padding(0),
            };
            status = new Label { AutoSize = true, MaximumSize = new Size(W - right - left, 0), ForeColor = Theme.DialogText, UseMnemonic = false, Font = Theme.Z(Theme.BodyBold) };

            // buttons, bottom right, the main one white (as in the popups)
            var saveButton = Button(L.T("Save"), true);
            var cancel = Button(L.T("Cancel"), false);
            saveButton.Click += (s, e) => SaveName();
            cancel.Click += (s, e) => CloseWith(Outcome.None);

            Controls.AddRange(new Control[] { pic, details, actions, note, status, saveButton, cancel });
            Controls.Add(header);
            Drag(this);
            Paint += (s, e) => { using (var pen = new Pen(Theme.DialogLine)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1); };

            // placed once the actions have wrapped to their width
            Load += (s, e) =>
            {
                actions.Height = actions.GetPreferredSize(new Size(actions.Width, 0)).Height;
                note.Location = new Point(left, actions.Bottom + S(6));
                status.Location = new Point(left, note.Bottom + S(10));
                int by = Math.Max(note.Bottom, status.Bottom) + S(26);
                int bx = W - right;
                foreach (var b in new[] { saveButton, cancel }) { bx -= b.Width; b.Location = new Point(bx, by); bx -= S(16); }
                ClientSize = new Size(W, by + saveButton.Height + S(30));
            };
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { CloseWith(Outcome.None); return true; }
            if (keyData == Keys.Enter && nameBox.Focused) { SaveName(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        bool Refused()
        {
            if (!gameRunning()) return false;
            Say(L.T("Close the game first, because it may write the save while it runs."), Theme.PictureWarn);
            return true;
        }

        void Say(string text, Color color) { status.Text = text; status.ForeColor = color; }

        void SaveName()
        {
            string name = nameBox.Text.Trim();
            if (name == save.Display) { CloseWith(Outcome.None); return; }
            if (name.Length == 0) { Say(L.T("Give the save a name."), Theme.PictureWarn); return; }
            if (Refused()) return;
            try { using var lease = ManagedSaveBackup.Lock(pkg); if (ManagedClient.Owns(pkg)) { ManagedSaveBackup.Slot(pkg, save.Folder); Tools.BackupSaves(pkg); } Saves.Rename(save, name); }
            catch (Exception ex) { Say(L.T("Couldn't change the save:") + " " + ex.Message, Theme.Bad); return; }
            CloseWith(Outcome.Changed);
        }

        void Play()
        {
            if (Refused()) return;
            try { using var lease = ManagedSaveBackup.Lock(pkg); if (ManagedClient.Owns(pkg)) { ManagedSaveBackup.Slot(pkg, save.Folder); Tools.BackupSaves(pkg); } Saves.MarkNewest(save); }
            catch (Exception ex) { Say(L.T("Couldn't change the save:") + " " + ex.Message, Theme.Bad); return; }
            CloseWith(Outcome.Play);
        }

        void Export()
        {
            using (var dlg = new SaveFileDialog
            {
                Title = L.T("Export the save"), Filter = L.T("Zip files") + " (*.zip)|*.zip", DefaultExt = "zip", AddExtension = true,
                FileName = FileNameOf(save.Title) + ".zip", OverwritePrompt = true,
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try { Saves.Export(save, dlg.FileName); Say(L.F("Exported to {0}", dlg.FileName), Theme.Good); }
                catch (Exception ex) { Say(L.T("Couldn't export the save:") + " " + ex.Message, Theme.Bad); }
            }
        }

        void Delete()
        {
            if (Refused()) return;
            if (Dialog.Show(this, L.T("Delete the save?"),
                    L.F("\"{0}\" goes to the Recycle Bin. Ignition backs up every save first, so you can get it back.", save.Title),
                    new[] { L.T("Cancel"), L.T("Delete") }, 1, 0) != 1) return;
            try
            {
                using var lease = ManagedSaveBackup.Lock(pkg);
                ManagedSaveBackup.Slot(pkg, save.Folder);
                Tools.BackupSaves(pkg);
                Saves.Delete(save);
            }
            catch (Exception ex) { Say(L.T("Couldn't delete the save:") + " " + ex.Message, Theme.Bad); return; }
            CloseWith(Outcome.Changed);
        }

        // ---------------------------------------------------------------- pieces

        static void Add(TableLayoutPanel t, Control c) { t.RowStyles.Add(new RowStyle(SizeType.AutoSize)); t.Controls.Add(c); }

        Label Section(string text) => new Label
        {
            Text = Theme.Case(text), Font = Theme.Z(Theme.Section), ForeColor = Theme.Label, AutoSize = true, UseMnemonic = false,
            Margin = new Padding(S(1), S(14), 0, S(8)),
        };

        /// <summary>A text box in a rounded field, drawn as the Settings' fields (MainForm.Field).</summary>
        Control Field(TextBox box, int width)
        {
            var p = new Panel { Size = new Size(width, S(44)), BackColor = Theme.Dialog, Margin = new Padding(0, 0, 0, S(8)) };
            p.Padding = new Padding(S(18), 0, S(18), 0);
            box.Dock = DockStyle.None;
            box.BackColor = Theme.Field;
            box.ForeColor = Theme.FieldText;
            p.Controls.Add(box);
            void Place() { box.Width = p.ClientSize.Width - p.Padding.Horizontal; box.Location = new Point(p.Padding.Left, (p.Height - box.Height) / 2); }
            p.Resize += (s, e) => Place();
            box.FontChanged += (s, e) => Place();
            Place();
            p.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                var r = new RectangleF(1, 1, p.Width - 3, p.Height - 3);
                using (var path = Theme.Rounded(r, r.Height / 2))
                {
                    using (var b = new SolidBrush(Theme.Field)) g.FillPath(b, path);
                    using (var pen = new Pen(box.Focused ? Theme.FieldLineFocus : Theme.DialogLine, 1.2f)) g.DrawPath(pen, path);
                }
            };
            box.GotFocus += (s, e) => p.Invalidate();
            box.LostFocus += (s, e) => p.Invalidate();
            return p;
        }

        /// <summary>A name with the characters a file name can't have taken out.</summary>
        static string FileNameOf(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = name.Trim().TrimEnd('.');
            return name.Length == 0 ? "save" : name.Length > 80 ? name.Substring(0, 80) : name;
        }

        Control Fact(string label, string value)
        {
            var row = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(S(1), S(4), 0, S(4)) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(110)));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.Controls.Add(new Label { Text = label, AutoSize = true, ForeColor = Theme.Label, UseMnemonic = false, Margin = new Padding(0) }, 0, 0);
            row.Controls.Add(new Label { Text = value, AutoSize = true, ForeColor = Theme.Heading, UseMnemonic = false, Margin = new Padding(0), MaximumSize = new Size(S(300), 0) }, 1, 0);
            return row;
        }

        PillButton Small(string text, bool primary)
        {
            var b = new PillButton(text, primary, 9.75f);
            b.Size = new Size(b.TextWidth + S(48), S(38)); // as the Saves tab's buttons
            b.Margin = new Padding(0, 0, S(10), S(10));
            return b;
        }

        PillButton Button(string text, bool primary)
        {
            var b = new PillButton(text, primary, 11f);
            b.Size = new Size(Math.Max(S(170), b.TextWidth + S(64)), S(54)); // as Dialog's buttons
            return b;
        }

        /// <summary>The save's picture, rounded, or a save icon when it keeps none (as its card).</summary>
        sealed class PictureFrame : Control
        {
            static readonly Font Glyph = Theme.SystemFont("Segoe MDL2 Assets", 40f);
            readonly Image img;
            public PictureFrame(Image img)
            {
                this.img = img;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                BackColor = Theme.Dialog;
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                float k = DeviceDpi / 96f * Theme.Zoom;
                var r = new RectangleF(0, 0, Width - 1, Height - 1);
                if (img != null) { ModArt.Draw(g, img, r, 8 * k, Theme.Dialog); return; }
                using (var path = Theme.Rounded(r, 8 * k))
                using (var b = new SolidBrush(Theme.Field))
                using (var pen = new Pen(Theme.DialogLine)) { g.FillPath(b, path); g.DrawPath(pen, path); }
                TextRenderer.DrawText(g, "", Theme.Z(Glyph), Rectangle.Round(r), Theme.Label,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        // ---------------------------------------------------------------- the frame (as Dialog's)

        void CloseWith(Outcome outcome)
        {
            if (closing) return;
            closing = true;
            Result = outcome;
            Anim.FadeForm(this, 0, 110, Close);
        }

        void Drag(Control c)
        {
            c.MouseDown += (s, e) => dragFrom = Cursor.Position;
            c.MouseMove += (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                var p = Cursor.Position;
                Location = new Point(Location.X + p.X - dragFrom.X, Location.Y + p.Y - dragFrom.Y);
                dragFrom = p;
            };
        }

        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; } // CS_DROPSHADOW
        }

        protected override void OnLoad(EventArgs e) { Opacity = 0; base.OnLoad(e); }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Native.RoundCorners(Handle); }
        protected override void OnShown(EventArgs e) { base.OnShown(e); Anim.FadeForm(this, 1, 160); nameBox.SelectionStart = nameBox.TextLength; }
    }
}
