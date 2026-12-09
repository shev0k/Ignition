// Settings > Accounts > MANAGE ACCOUNTS: the accounts in a list (picture, name, which one plays now), with Use, Edit and
// Delete beside each; ADD ACCOUNT and Edit open the second window, a name and a picture. Both look like Dialog's popups
// (SmallWindow). The accounts themselves are in Accounts.cs.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Ignition
{
    /// <summary>An account's picture in a circle, or the first letter of its name on the accent color.</summary>
    sealed class AccountPicture : Control
    {
        Image picture;
        string name = "";

        public AccountPicture()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        /// <summary>The picture (taken over: this control disposes it) and the name its letter comes from.</summary>
        public void Set(Image image, string accountName)
        {
            picture?.Dispose();
            picture = image;
            name = accountName ?? "";
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e) => Draw(e.Graphics, new Rectangle(0, 0, Width, Height), picture, name, DeviceDpi);

        /// <summary>A picture in a circle filling <paramref name="r"/>, or the name's first letter on the accent color.</summary>
        internal static void Draw(Graphics g, Rectangle r, Image picture, string name, int dpi)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            var circle = new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1);
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(circle);
                if (picture != null)
                {
                    // the picture as the circle's fill: a smooth edge, where a clip would cut it with steps
                    using (var tb = new TextureBrush(picture, WrapMode.Clamp))
                    {
                        tb.TranslateTransform(circle.X, circle.Y);
                        tb.ScaleTransform(circle.Width / (float)picture.Width, circle.Height / (float)picture.Height);
                        g.FillPath(tb, path);
                    }
                    return;
                }
                using (var b = new SolidBrush(Theme.Accent)) g.FillPath(b, path);
            }
            string t = (name ?? "").Trim();
            string letter = t.Length > 0 ? char.ToUpper(t[0]).ToString() : "?";
            using (var f = Theme.Pick("Text Bold", r.Height * 0.42f * 72f / dpi))
                TextRenderer.DrawText(g, letter, f, r, Theme.OnAccent,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { picture?.Dispose(); picture = null; }
            base.Dispose(disposing);
        }
    }

    /// <summary>The account in use at the top right of the main window, by the tabs: its picture (or first letter) in a
    /// circle, with a ring in the accent color under the mouse. MainForm opens the account menu on a click.</summary>
    sealed class AccountButton : OverlayControl
    {
        Image picture;
        string name = "";

        public AccountButton() { Cursor = Cursors.Hand; }

        /// <summary>The account to show (its picture is read here and kept).</summary>
        public void Show(Accounts.Account a)
        {
            picture?.Dispose();
            picture = Accounts.Picture(a);
            name = a.Name;
            AccessibleName = a.Name;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int ring = Math.Max(2, (int)Math.Round(2 * DeviceDpi / 96f * Theme.Zoom)), inset = ring + Math.Max(1, ring / 2);
            AccountPicture.Draw(g, Rectangle.Inflate(new Rectangle(0, 0, Width, Height), -inset, -inset), picture, name, DeviceDpi);
            float h = hoverF.Value;
            if (h <= 0) return;
            using (var pen = new Pen(Color.FromArgb((int)(255 * h), Theme.Accent), ring))
                g.DrawEllipse(pen, ring / 2f, ring / 2f, Width - ring - 1, Height - ring - 1);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Invalidate(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { picture?.Dispose(); picture = null; }
            base.Dispose(disposing);
        }
    }

    /// <summary>The list of accounts: Use, Edit and Delete beside each, and ADD ACCOUNT.</summary>
    sealed class AccountsWindow : SmallWindow
    {
        static readonly Font Small = Theme.Pick("Text Regular", 9f);
        readonly Package pkg;
        readonly Func<bool> running;
        Panel list; // the rows; Fill builds a new one and swaps it in
        readonly Label error;
        readonly PillButton add, done;
        readonly int listTop;

        public AccountsWindow(Package pkg, Func<bool> running) : base(L.T("Accounts"))
        {
            this.pkg = pkg;
            this.running = running;
            AddText(L.T("Each account has its own saves and game settings. The game starts with the account you use here."));
            listTop = y;
            // room for two lines: a translated message can be long
            error = new Label { AutoSize = false, Font = Theme.Z(DialogHeader.BodyFont), ForeColor = Theme.Bad, Size = new Size(textW, S(50)), BackColor = Color.Transparent, UseMnemonic = false };
            Controls.Add(error);
            add = new PillButton(L.T("Add account"), false, 11f);
            done = new PillButton(L.T("Done"), true, 11f);
            add.Click += (s, e) => Edit(null);
            done.Click += (s, e) => Close();
            Fill();
        }

        /// <summary>The rows again, from the accounts as they are now; then the window's size.</summary>
        void Fill()
        {
            // the new rows are built hidden and shown at once, then the old ones go: no row draws on its own while
            // they change (Use, Edit, Delete). Solid, so nothing behind them draws again either.
            var old = list;
            list = new Panel { Location = new Point(left, y), Width = textW, BackColor = Theme.Dialog, Visible = false };
            string now = Accounts.CurrentId(pkg);
            int rowH = S(64), top = 0;
            foreach (var a in Accounts.All(pkg))
            {
                var row = new Panel { Location = new Point(0, top), Size = new Size(textW, rowH), BackColor = Theme.Dialog };
                var pic = new AccountPicture { Size = new Size(S(44), S(44)), Location = new Point(0, (rowH - S(44)) / 2) };
                pic.Set(Accounts.Picture(a), a.Name);
                row.Controls.Add(pic);

                // the links in columns from the right, so each one lines up from row to row: Delete (not for the first
                // account), Edit, Use (not for the one in use)
                int x = textW;
                LinkLabel Link(string text, bool shown, Action click)
                {
                    var l = new LinkLabel
                    {
                        Text = text, AutoSize = true, Font = Theme.Z(DialogHeader.BodyFont), LinkColor = Theme.Link, ActiveLinkColor = Theme.LinkHover,
                        VisitedLinkColor = Theme.Link, LinkBehavior = LinkBehavior.HoverUnderline, BackColor = Color.Transparent, UseMnemonic = false,
                    };
                    l.LinkClicked += (s, e) => click();
                    x -= l.PreferredWidth;
                    l.Location = new Point(x, (rowH - l.PreferredHeight) / 2);
                    x -= S(18);
                    if (shown) row.Controls.Add(l); else l.Dispose();
                    return l;
                }
                Link(L.T("Delete"), !a.IsDefault, () => Delete(a));
                Link(L.T("Edit"), true, () => Edit(a));
                Link(L.T("Use"), a.Id != now, () => Use(a));

                int textLeft = pic.Right + S(14), textWidth = Math.Max(S(60), x - textLeft);
                var name = new Label
                {
                    Text = a.Name, AutoSize = false, AutoEllipsis = true, Font = Theme.Z(DialogHeader.BodyFont), ForeColor = Theme.DialogText,
                    BackColor = Color.Transparent, UseMnemonic = false, Size = new Size(textWidth, S(28)),
                };
                row.Controls.Add(name);
                if (a.Id == now)
                {
                    var playing = new Label
                    {
                        Text = L.T("Playing now"), AutoSize = true, Font = Theme.Z(Small), ForeColor = Theme.Good,
                        BackColor = Color.Transparent, UseMnemonic = false,
                    };
                    row.Controls.Add(playing);
                    int both = name.Height + playing.PreferredHeight;
                    name.Location = new Point(textLeft, (rowH - both) / 2);
                    playing.Location = new Point(textLeft, name.Bottom);
                }
                else name.Location = new Point(textLeft, (rowH - name.Height) / 2);
                Drag(row);
                Drag(name);
                list.Controls.Add(row);
                top += rowH + S(6);
            }
            list.Height = top;
            Controls.Add(list);
            list.Visible = true;
            old?.Dispose();
            y = list.Bottom + S(8);
            error.Location = new Point(left, y);
            y = error.Bottom;
            AddButtons(add, done);
        }

        void Use(Accounts.Account a)
        {
            if (running()) { error.Text = L.T("Stop the game first, then switch accounts."); return; }
            try { Accounts.Use(pkg, a.Id); error.Text = ""; }
            catch (Exception ex) { error.Text = ex.Message; return; }
            Refill();
        }

        void Edit(Accounts.Account a)
        {
            using (var w = new AccountEditWindow(pkg, a))
            {
                w.ShowDialog(this);
                if (!w.Saved) return;
            }
            error.Text = "";
            Refill();
        }

        void Delete(Accounts.Account a)
        {
            bool inUse = a.Id == Accounts.CurrentId(pkg);
            if ((inUse || ManagedClient.Owns(pkg)) && running()) { error.Text = L.T("Stop the game first, then delete the account."); return; }
            if (Dialog.Show(this, L.T("Delete account"),
                    L.F("Delete {0}? Ignition moves its saves and game settings into the backups folder, so you can still get them back.", a.Name),
                    new[] { L.T("Cancel"), L.T("Delete") }) != 1) return;
            try { Accounts.Delete(pkg, a); error.Text = ""; }
            catch (Exception ex) { error.Text = ex.Message; return; }
            Refill();
        }

        /// <summary>Fills the list again, keeping the window's top where it is.</summary>
        void Refill()
        {
            SuspendLayout();
            y = listTop;
            Fill();
            ResumeLayout();
        }
    }

    /// <summary>A new account, or one to change: its name and its picture.</summary>
    sealed class AccountEditWindow : SmallWindow
    {
        /// <summary>Whether Save made or changed the account.</summary>
        public bool Saved { get; private set; }

        readonly Package pkg;
        readonly Accounts.Account account;
        readonly TextBox box;
        readonly AccountPicture preview;
        readonly Label error;
        string chosen;      // a picture file chosen here, not yet saved
        bool removed;       // Remove the picture pressed

        public AccountEditWindow(Package pkg, Accounts.Account account) : base(account == null ? L.T("Add account") : L.T("Edit account"))
        {
            this.pkg = pkg;
            this.account = account;
            AddText(L.T("The name and picture show in Ignition. A new account starts with no saves."));

            AddText(L.T("NAME"), Theme.Pick("Text Bold", 8.25f), Theme.Label, after: 8);
            var frame = new Panel { BackColor = Theme.Field, Location = new Point(left, y), Size = new Size(textW, S(48)) };
            box = new TextBox
            {
                BorderStyle = BorderStyle.None, BackColor = Theme.Field, ForeColor = Theme.FieldText, Font = Theme.Z(DialogHeader.BodyFont),
                Location = new Point(S(16), 0), Width = textW - S(32), MaxLength = Accounts.MaxName, Text = account?.Name ?? "",
            };
            box.Top = (frame.Height - box.PreferredHeight) / 2;
            frame.Controls.Add(box);
            frame.Click += (s, e) => box.Focus();
            frame.Paint += (s, e) => { using (var pen = new Pen(box.Focused ? Theme.FieldLineFocus : Theme.FieldLine)) e.Graphics.DrawRectangle(pen, 0, 0, frame.Width - 1, frame.Height - 1); };
            box.GotFocus += (s, e) => frame.Invalidate();
            box.LostFocus += (s, e) => frame.Invalidate();
            box.TextChanged += (s, e) => { error.Text = ""; if (chosen == null && (removed || account == null || !System.IO.File.Exists(account.Picture))) preview.Set(null, box.Text); };
            box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Save(); } };
            Controls.Add(frame);
            y = frame.Bottom + S(18);

            AddText(L.T("PICTURE"), Theme.Pick("Text Bold", 8.25f), Theme.Label, after: 8);
            preview = new AccountPicture { Location = new Point(left, y), Size = new Size(S(96), S(96)) };
            preview.Set(account != null ? Accounts.Picture(account) : null, box.Text);
            Controls.Add(preview);
            int linkX = preview.Right + S(20);
            LinkLabel Link(string text, int top, Action click)
            {
                var l = new LinkLabel
                {
                    Text = text, AutoSize = true, Font = Theme.Z(DialogHeader.BodyFont), Location = new Point(linkX, top), LinkColor = Theme.Link,
                    ActiveLinkColor = Theme.LinkHover, VisitedLinkColor = Theme.Link, LinkBehavior = LinkBehavior.HoverUnderline,
                    BackColor = Color.Transparent, UseMnemonic = false,
                };
                l.LinkClicked += (s, e) => click();
                Controls.Add(l);
                return l;
            }
            var choose = Link(L.T("Choose a picture…"), preview.Top + S(18), Choose);
            Link(L.T("Remove the picture"), choose.Bottom + S(10), () => { chosen = null; removed = true; preview.Set(null, box.Text); });
            y = preview.Bottom + S(12);

            // room for two lines: a translated message can be long
            error = new Label { AutoSize = false, Font = Theme.Z(DialogHeader.BodyFont), ForeColor = Theme.Bad, Location = new Point(left, y), Size = new Size(textW, S(50)), BackColor = Color.Transparent, UseMnemonic = false };
            Controls.Add(error);
            y = error.Bottom;

            var cancel = new PillButton(L.T("Cancel"), false, 11f);
            var save = new PillButton(L.T("Save"), true, 11f);
            cancel.Click += (s, e) => Close();
            save.Click += (s, e) => Save();
            AddButtons(cancel, save);
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); box.Focus(); box.SelectAll(); }

        void Choose()
        {
            using (var dlg = new OpenFileDialog { Title = L.T("The account's picture"), Filter = L.T("Pictures") + " (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                Image img;
                try { img = Accounts.LoadImage(dlg.FileName); }
                catch { error.Text = L.T("Ignition can't read that picture. Choose a PNG, JPG, BMP or GIF file."); return; }
                chosen = dlg.FileName;
                removed = false;
                error.Text = "";
                preview.Set(img, box.Text);
            }
        }

        void Save()
        {
            string name = box.Text.Trim();
            if (name.Length == 0) { error.Text = L.T("Type a name for the account first."); box.Focus(); return; }
            if (Accounts.All(pkg).Any(a => a.Id != account?.Id && string.Equals(a.Name, name, StringComparison.CurrentCultureIgnoreCase)))
            {
                error.Text = L.T("Another account already has that name.");
                box.Focus();
                return;
            }
            try
            {
                var a = account ?? Accounts.Add(pkg, name);
                if (account != null) Accounts.Rename(a, name);
                if (chosen != null) Accounts.SetPicture(a, chosen);
                else if (removed) Accounts.RemovePicture(a);
            }
            catch (Exception ex) { error.Text = ex.Message; return; }
            Saved = true;
            Close();
        }
    }
}
