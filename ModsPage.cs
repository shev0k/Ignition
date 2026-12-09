// The Mods tab's page, laid out like a mod site (Nexus Mods, mod.io): VISE along the top (the loader, its version,
// the switch that turns every mod on or off), then a search box and filters, then a grid of mod cards (picture,
// name, author, summary, category; every mod in the list has a cover). A card opens the mod's own page: a big picture, Install / Uninstall, the whole
// description. The Load order view lists the installed mods in the order VISE loads them, each with its own
// switch. Every control is made once, here: controls added later, while the card slid in, weren't drawn.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Ignition
{
    sealed class ModsPage : Panel
    {
        readonly Package pkg;
        readonly ModInstaller installer;
        readonly Func<bool> gameRunning;
        readonly Action<string> log;

        // VISE
        readonly BoxCheck viseOn;
        readonly Label viseState;
        readonly PillButton viseButton;
        (Version Version, GitHub.Asset Asset)? viseLatest;

        // the browse view
        readonly TextBox search;
        readonly Panel searchField;
        readonly PillRadio showAll, showInstalled, showUpdates, showSaves, showOrder;
        readonly Panel gridHost;
        readonly ModGrid grid;
        readonly ModViewBar viewBar; // grid or list, and the cards' size
        readonly PillButton refresh; // looks for new versions now
        readonly Label count;
        readonly ToolTip tips = new ToolTip();
        readonly ModOrderList orderList;
        readonly Label empty;

        // a mod's page
        readonly LinkLabel back, page;
        readonly Panel pageHost; // a mod's page scrolls: a small card (the classic layout's) can't show it all
        readonly ModGallery gallery; // the cover, then the pictures and videos the mod's README shows
        readonly Label name, byline, state, description;
        readonly PillButton action, toggle, branchButton; // branchButton: another version of the mod (Modmee's testing)

        readonly Label status;
        readonly Dictionary<string, Image> pictures = new Dictionary<string, Image>(); // by address
        readonly HashSet<string> fetching = new HashSet<string>();
        readonly Dictionary<string, List<ModMedia>> galleries = new Dictionary<string, List<ModMedia>>(); // by mod
        List<ModInfo> mods = new List<ModInfo>();
        ModInfo open; // the mod whose page is shown, or null for the grid
        bool busy, loaded, settingSwitch;
        CancellationTokenSource cancel;

        /// <summary>A mod was installed or taken out, or VISE turned on or off.</summary>
        public event EventHandler Changed;

        int S(float v) => (int)Math.Round(v * DeviceDpi / 96f * Theme.Zoom);

        public ModsPage(Package pkg, Func<string> gameDir, Func<bool> gameRunning, Action<string> log)
        {
            this.pkg = pkg;
            this.gameRunning = gameRunning;
            this.log = log;
            installer = new ModInstaller(pkg, gameDir);
            BackColor = Theme.Dialog;
            ForeColor = Theme.Text;
            Font = Theme.Z(Theme.Body);
            DoubleBuffered = true;

            viseOn = new BoxCheck(ManagedClient.Owns(pkg) ? L.T("Trainer menu") : L.T("Mods on (VISE)")) { Font = Theme.Z(Theme.BodyBold) };
            viseOn.CheckedChanged += (s, e) => ToggleVise();
            viseState = new Label { AutoSize = true, ForeColor = Theme.DialogText, UseMnemonic = false };
            viseButton = new PillButton(L.T("Install VISE"), true, 9.75f) { Visible = false };
            viseButton.Click += (s, e) => { if (ManagedClient.Owns(pkg)) OpenManagedVise(); else InstallVise(); };

            search = new TextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Field, ForeColor = Theme.Text, Font = Theme.Z(Theme.Body) };
            searchField = new Panel { BackColor = Theme.Field, Cursor = Cursors.IBeam };
            searchField.Controls.Add(search);
            searchField.Click += (s, e) => search.Focus();
            searchField.Paint += (s, e) =>
            {
                // a magnifier, then the text; a hint while empty
                var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
                float k = S(1), cx = S(17), cy = searchField.Height / 2f - k;
                using (var pen = new Pen(Theme.Label, 1.6f * k)) { g.DrawEllipse(pen, cx - 5 * k, cy - 5 * k, 10 * k, 10 * k); g.DrawLine(pen, cx + 3.6f * k, cy + 3.6f * k, cx + 7.5f * k, cy + 7.5f * k); }
                using (var pen = new Pen(search.Focused ? Theme.Accent : Theme.DialogLine)) g.DrawRectangle(pen, 0, 0, searchField.Width - 1, searchField.Height - 1);
            };
            search.GotFocus += (s, e) => searchField.Invalidate();
            search.LostFocus += (s, e) => searchField.Invalidate();
            search.TextChanged += (s, e) => Filter();
            showAll = new PillRadio(L.T("All")) { Checked = true };
            showInstalled = new PillRadio(L.T("Installed"));
            showUpdates = new PillRadio(L.T("Updates"));
            showSaves = new PillRadio(L.T("Save files"));
            showOrder = new PillRadio(L.T("Load order"));
            foreach (var r in new[] { showAll, showInstalled, showUpdates, showSaves, showOrder }) r.CheckedChanged += (s, e) => { if (((PillRadio)s).Checked) Filter(); };

            grid = new ModGrid(PictureOf, id => installer.Installed(id), id => installer.IsOff(id));
            grid.Picked += m => OpenMod(m);
            var ini = Package.ReadIni(pkg.LauncherIni);
            grid.AsList = ini.TryGetValue("mods_view", out string view) && view.Equals("list", StringComparison.OrdinalIgnoreCase);
            grid.CardSize = ini.TryGetValue("mods_card_size", out string size) ? Array.IndexOf(new[] { "small", "medium", "large" }, size.ToLowerInvariant()) : 1;
            if (grid.CardSize < 0) grid.CardSize = 1;
            viewBar = new ModViewBar { AsList = grid.AsList, CardSize = grid.CardSize };
            viewBar.Hovered += text => tips.SetToolTip(viewBar, text);
            viewBar.Changed += () =>
            {
                grid.AsList = viewBar.AsList;
                grid.CardSize = viewBar.CardSize;
                try { Package.WriteIni(pkg.LauncherIni, new Dictionary<string, string> { ["mods_view"] = grid.AsList ? "list" : "grid", ["mods_card_size"] = new[] { "small", "medium", "large" }[grid.CardSize] }); }
                catch (Exception ex) { log?.Invoke("launcher.ini: " + ex.Message); }
                Arrange();
                grid.Invalidate();
            };
            count = new Label { AutoSize = true, ForeColor = Theme.Label, UseMnemonic = false };
            refresh = new PillButton(L.T("Refresh"), false, 9.75f);
            refresh.Click += (s, e) => Scan(true);
            orderList = new ModOrderList { Visible = false };
            orderList.Toggled += id => Change(() => installer.SetEnabled(id, installer.IsOff(id)),
                id2 => installer.IsOff(id2) ? L.F("{0} is off. It stays installed but doesn't load.", NameOf(id2)) : L.F("{0} is on. The game uses it the next time it starts.", NameOf(id2)), id);
            orderList.Moved += (id, by) => Change(() => installer.Move(id, by), null, id);
            orderList.Removed += id => Uninstall(id, NameOf(id));
            orderList.Opened += id => { var m = mods.FirstOrDefault(x => x.Id == id); if (m != null) OpenMod(m); };
            gridHost = new StayPanel { AutoScroll = true, BackColor = Theme.Dialog };
            gridHost.Controls.Add(grid);
            gridHost.Controls.Add(orderList);
            gridHost.HandleCreated += (s, e) => { try { SetWindowTheme(gridHost.Handle, Theme.Light ? "Explorer" : "DarkMode_Explorer", null); } catch { } };
            empty = new Label { AutoSize = true, ForeColor = Theme.DialogText, UseMnemonic = false, Text = L.T("Loading mods…") };

            back = new LinkLabel { AutoSize = true, Text = "‹  " + L.T("All mods"), LinkColor = Theme.Accent, ActiveLinkColor = Theme.Accent, LinkBehavior = LinkBehavior.HoverUnderline, Visible = false, Font = Theme.Z(Theme.BodyBold) };
            back.LinkClicked += (s, e) => CloseMod();
            gallery = new ModGallery(ImageOf) { Visible = false };
            gallery.Play += media => { if (media.Video.StartsWith("https://")) try { Process.Start(media.Video); } catch { } };
            gallery.Hovered += text => tips.SetToolTip(gallery, text);
            name = new Label { AutoSize = true, Font = Theme.Z(Theme.Pick("Text Bold", 17f)), ForeColor = Theme.Heading, UseMnemonic = false, Visible = false };
            byline = new Label { AutoSize = true, ForeColor = Theme.Label, UseMnemonic = false, Visible = false };
            state = new Label { AutoSize = true, ForeColor = Theme.Good, Font = Theme.Z(Theme.Section), UseMnemonic = false, Visible = false };
            description = new Label { AutoSize = true, ForeColor = Theme.DialogText, UseMnemonic = false, Visible = false };
            // the mod's original repository, at the end of its description
            page = new LinkLabel { AutoSize = true, Text = "", ForeColor = Theme.DialogText, LinkColor = Theme.Accent, ActiveLinkColor = Theme.Accent, LinkBehavior = LinkBehavior.HoverUnderline, UseMnemonic = false, Visible = false };
            page.LinkClicked += (s, e) => { if (open?.Page != null && open.Page.StartsWith("https://")) try { Process.Start(open.Page); } catch { } };
            action = new PillButton(L.T("Install"), true, 11f) { Visible = false };
            action.Click += (s, e) => Act();
            toggle = new PillButton(L.T("Turn off"), false, 11f) { Visible = false };
            toggle.Click += (s, e) => { if (open != null) { string id = open.Id; Change(() => installer.SetEnabled(id, installer.IsOff(id)),
                id2 => installer.IsOff(id2) ? L.F("{0} is off. It stays installed but doesn't load.", NameOf(id2)) : L.F("{0} is on. The game uses it the next time it starts.", NameOf(id2)), id); } };
            branchButton = new PillButton(L.T("Switch version"), false, 11f) { Visible = false };
            branchButton.Click += (s, e) => SwitchBranch();
            status = new Label { AutoSize = true, ForeColor = Theme.DialogText, UseMnemonic = false };

            pageHost = new StayPanel { AutoScroll = true, BackColor = Theme.Dialog, Visible = false };
            pageHost.HandleCreated += (s, e) => { try { SetWindowTheme(pageHost.Handle, Theme.Light ? "Explorer" : "DarkMode_Explorer", null); } catch { } };
            pageHost.ClientSizeChanged += (s, e) => { if (!arranging) Arrange(); }; // the scroll bar came or went
            pageHost.Controls.AddRange(new Control[] { back, gallery, name, byline, state, description, page, action, toggle, branchButton });
            Controls.AddRange(new Control[] { viseOn, viseState, viseButton, searchField, showAll, showInstalled, showUpdates, showSaves, showOrder, viewBar, count, refresh, gridHost, empty,
                                              pageHost, status });
            Paint += (s, e) => { using (var pen = new Pen(Theme.DialogLine)) e.Graphics.DrawLine(pen, 0, StripH, Width, StripH); };
            ShowVise();
        }

        [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string appName, string idList);

        int StripH => S(52); // the VISE strip, then a line

        /// <summary>Loads the catalog and looks for a newer VISE, the first time the page is shown.</summary>
        public void Opened()
        {
            ShowVise();
            AutoUpdateVise();
            if (loaded) return;
            Scan(false);
        }

        /// <summary>How many installed mods have a newer version, after each scan (0 when none or unknown).</summary>
        public event Action<int> UpdatesFound;
        bool scanning;
        double lastScan = -1e9;

        /// <summary>Looks on GitHub for the mods' newest versions (and VISE's): when Ignition opens, after each game start
        /// and close, and with Refresh. An automatic scan less than three minutes after the last one is skipped, as
        /// GitHub answers each address only 60 times an hour; Refresh always asks.</summary>
        public void Scan(bool manual)
        {
            if (scanning || IsDisposed) return;
            if (!manual && loaded && Anim.Now - lastScan < 3 * 60 * 1000) return;
            if (!IsHandleCreated) CreateHandle();
            scanning = true; lastScan = Anim.Now;
            bool fresh = manual || loaded; // the first load may take GitHub's answer from the last hour
            loaded = true;
            refresh.Enabled = false;
            if (!ManagedClient.Owns(pkg)) Task.Run(() => { try { return Vise.Latest(fresh); } catch { return null; } }).ContinueWith(t =>
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke((Action)(() => { viseLatest = t.Result ?? viseLatest; ShowVise(); AutoUpdateVise(); }));
            });
            Task.Run(() => ModCatalog.Load(fresh, pkg.IsDarner)).ContinueWith(t =>
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke((Action)(() =>
                {
                    scanning = false;
                    refresh.Enabled = true;
                    if (!t.IsFaulted && manual) Say(L.T("Mod list checked."), Theme.Good);
                    if (t.IsFaulted)
                    {
                        var error = t.Exception.GetBaseException();
                        if (error is System.Net.WebException we && we.Response is System.Net.HttpWebResponse r && r.StatusCode == System.Net.HttpStatusCode.NotFound)
                        {
                            // the list isn't published (yet): no mods to show, not a fault
                            empty.Text = L.T("The mod list isn't online yet. Check again later.");
                            loaded = false;
                            Arrange();
                            return;
                        }
                        string why = error.Message;
                        int cut = why.IndexOfAny(new[] { (char)13, (char)10 });
                        why = L.T("Couldn't load the mods") + ": " + (cut > 0 ? why.Substring(0, cut) : why.Length > 200 ? why.Substring(0, 200) + "…" : why);
                        if (mods.Count > 0) { if (manual) Say(why, Theme.Bad); return; } // a later scan that failed: the list from before stays
                        empty.Text = why;
                        loaded = false; // tried again the next time the tab is opened
                        Arrange();
                        return;
                    }
                    mods = t.Result;
                    Filter();
                    UpdatesFound?.Invoke(mods.Count(HasUpdate));
                }));
            });
        }

        // ---------------------------------------------------------------- VISE

        void ShowVise()
        {
            bool have = Vise.Installed(pkg);
            string mine = Vise.InstalledVersion(pkg);
            settingSwitch = true;
            viseOn.Checked = have && Vise.Enabled(pkg) && (!ManagedClient.Owns(pkg) ||
                !Package.ReadIni(pkg.OptionsIni).TryGetValue("trainer", out string trainer) || !string.Equals(trainer, "off", StringComparison.OrdinalIgnoreCase));
            settingSwitch = false;
            viseOn.Enabled = have && !busy && !gameRunning();
            if (ManagedClient.Owns(pkg))
            {
                viseOn.Enabled = false;
                viseState.Text = have ? L.T("VISE mods are available. Startup settings control the trainer menu.")
                    : L.F("Missing {0}. Restore the current VI-Clients package, then reopen Ignition.", Vise.MissingComponent(pkg));
                viseButton.Text = have ? L.T("Startup settings") : L.T("Client updates");
                viseButton.Visible = true;
                viseButton.Enabled = !busy && !gameRunning();
                viseButton.Size = new Size(viseButton.TextWidth + S(48), S(38));
                Arrange();
                return;
            }
            bool newer = viseLatest.HasValue && (!have || mine == null || !Version.TryParse(mine, out var v) || viseLatest.Value.Version > v);
            viseState.Text = !have ? L.T("VISE, the mod loader, isn't installed yet, and mods need it.")
                : (mine != null ? "VISE v" + mine : "VISE") + "  ·  " + L.F("by {0}", "Letilav") + (newer ? "  ·  " + L.F("v{0} is out", viseLatest.Value.Version) : "")
                  + "  ·  " + L.T("F4 or Insert opens its menu in the game.");
            viseButton.Text = have ? L.T("Update VISE") : L.T("Install VISE");
            viseButton.Visible = !have || newer;
            viseButton.Enabled = !busy && (!have || viseLatest.HasValue);
            viseButton.Size = new Size(viseButton.TextWidth + S(48), S(38));
            Arrange();
        }

        void ToggleVise()
        {
            if (settingSwitch) return;
            if (gameRunning()) { ShowVise(); Say(L.T("Stop the game first. Mods can only change while it isn't running."), Theme.Bad); return; }
            try
            {
                bool reshade = ReShade.Installed(pkg);
                ManagedModTransaction.Run(pkg, () =>
                {
                    Vise.SetEnabled(pkg, viseOn.Checked);
                    installer.PauseAll(!viseOn.Checked);
                    ReShade.Pause(pkg, !viseOn.Checked);
                });
                Say(viseOn.Checked ? L.T("Mods are on. They load the next time the game starts.")
                    : reshade ? L.T("Mods are off. The game starts without VISE, ReShade and every mod.") : L.T("Mods are off. The game starts without VISE and every mod."), Theme.Good);
                Changed?.Invoke(this, EventArgs.Empty); UpdatesFound?.Invoke(mods.Count(HasUpdate));
            }
            catch (Exception ex) { Say(ex.Message, Theme.Bad); }
            ShowVise();
            Filter();
            ShowState();
        }

        void OpenManagedVise()
        {
            try { using (Process.Start(ManagedClient.Command(Vise.Installed(pkg) ? "--ignition-startup" : "--ignition-updates", pkg))) { } }
            catch (Exception ex) { Say(ex.Message, Theme.Bad); }
        }

        /// <summary>Installing or taking out a mod, or VISE, right now: the game waits until it's done.</summary>
        public bool Busy => busy;

        /// <summary>Looks for a newer VISE (when the launcher starts and after the game closes) and puts it in by itself.</summary>
        public void CheckVise()
        {
            if (ManagedClient.Owns(pkg) || !Vise.Installed(pkg)) return;
            Task.Run(() => { try { return Vise.Latest(false); } catch { return null; } }).ContinueWith(t =>
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke((Action)(() => { viseLatest = t.Result ?? viseLatest; ShowVise(); AutoUpdateVise(); }));
            });
        }

        Version autoTried; // the VISE version already tried (a failed download isn't tried again and again)

        /// <summary>VISE keeps itself up to date: a newer one is installed as soon as it's known, unless the game is
        /// running (then the next time). Mods update only when the user says so.</summary>
        void AutoUpdateVise()
        {
            if (busy || gameRunning() || !viseLatest.HasValue || !Vise.Installed(pkg)) return;
            var latest = viseLatest.Value.Version;
            string mine = Vise.InstalledVersion(pkg);
            if (mine != null && Version.TryParse(mine, out var have) && latest <= have) return;
            if (autoTried == latest) return;
            autoTried = latest;
            log?.Invoke("VISE " + (mine ?? "?") + " -> " + latest + ": updating by itself");
            Run(token => InstallViseNow(token), L.F("VISE is updated to v{0}.", latest));
        }

        /// <summary>VISE is there but off: every mod is off with it, and can't be turned on alone.</summary>
        bool ViseOff => !ManagedClient.Owns(pkg) && Vise.Installed(pkg) && !Vise.Enabled(pkg);

        void InstallVise() => Run(token => InstallViseNow(token), L.T("VISE is installed. Mods load the next time the game starts."));

        void InstallViseNow(CancellationToken token)
        {
            if (ManagedClient.Owns(pkg)) throw new IOException("Restore the managed VISE component from VI-Clients updates, then reopen Ignition.");
            var latest = viseLatest ?? Vise.Latest(true) ?? throw new InvalidOperationException(L.T("Ignition found no VISE release with a Windows bundle."));
            viseLatest = latest;
            Vise.Install(pkg, latest.Version, latest.Asset, p => Say(L.F("Downloading VISE… {0}%", (int)(p * 100)), Theme.DialogText), token);
            log?.Invoke("VISE " + latest.Version + " installed in bin\\");
        }

        // ---------------------------------------------------------------- the grid

        /// <summary>The mod as its installed version gets updates: from its releases, or from the branch it was installed
        /// from (null while that branch can't be read).</summary>
        ModInfo Current(ModInfo m) { string have = installer.Installed(m.Id); return have == null ? m : m.On(ModInfo.BranchOf(have)); }

        bool HasUpdate(ModInfo m) { string have = installer.Installed(m.Id); var c = Current(m); return have != null && c?.Version != null && have != c.Version; }

        /// <summary>The versions of a mod there are to choose: null for its releases, then its branches, without the one
        /// installed now.</summary>
        List<string> Versions(ModInfo m)
        {
            string have = installer.Installed(m.Id);
            var all = new string[] { null }.Concat(m.Branches.Select(b => b.Name)).Where(b => m.On(b)?.Download != null);
            return (have == null ? all : all.Where(b => b != ModInfo.BranchOf(have))).ToList();
        }

        /// <summary>Asks which version of a mod with branches to install: the mod as it installs from that one, or null.</summary>
        ModInfo ChooseVersion(ModInfo m, bool switching)
        {
            var options = Versions(m);
            if (options.Count == 0) return null;
            if (!switching && options.Count == 1) return m.On(options[0]);
            var buttons = new[] { L.T("Cancel") }.Concat(options.Select(b => m.BranchLabel(b))).ToArray();
            int a = Dialog.Show(FindForm(), switching ? L.T("Switch versions?") : L.T("Which version?"),
                (switching ? L.F("Ignition puts the other version of {0} in place of this one, in the same place in the load order.", m.Name)
                           : L.F("Choose which version of {0} to install.", m.Name))
                + " " + L.T("Normal is the released version. The other versions come straight from the mod's branches on GitHub. They have the newest changes before they come out, and they can have bugs."),
                buttons, primary: options.Contains(null) ? 1 + options.IndexOf(null) : 1);
            return a >= 1 ? m.On(options[a - 1]) : null;
        }

        void SwitchBranch()
        {
            var m = open;
            if (m == null || busy) return;
            if (gameRunning()) { Say(L.T("Stop the game first. Mods can only change while it isn't running."), Theme.Bad); return; }
            var target = ChooseVersion(m, true);
            if (target == null) return;
            Run(token =>
            {
                installer.Install(target, text => Say(text, Theme.DialogText), token);
                log?.Invoke("mod " + m.Id + " " + target.Version + " installed");
            }, L.F("{0} is now on {1}. The game uses it the next time it starts.", m.Name, m.BranchLabel(target.Branch)));
        }

        /// <summary>A save file to download: its category says so, or it puts files beside the saves.</summary>
        static bool IsSaveFile(ModInfo m) =>
            (m.Category ?? "").IndexOf("save", StringComparison.OrdinalIgnoreCase) >= 0
            || m.Steps.Any(st => st.TryGetValue("to", out object to) && Convert.ToString(to).Replace('\\', '/').TrimStart('/').StartsWith("saves", StringComparison.OrdinalIgnoreCase));

        void Filter()
        {
            string q = search.Text.Trim();
            IEnumerable<ModInfo> shown = mods;
            if (q.Length > 0)
                shown = shown.Where(m => new[] { m.Name, m.Author, m.Summary, m.Category, m.Description }.Any(x => x != null && x.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0));
            if (showInstalled.Checked) shown = shown.Where(m => installer.Installed(m.Id) != null);
            if (showUpdates.Checked) shown = shown.Where(HasUpdate);
            if (showSaves.Checked) shown = shown.Where(IsSaveFile);
            var list = shown.ToList();
            grid.Items = list;
            count.Text = list.Count == 1 ? L.T("1 mod") : L.F("{0} mods", list.Count);
            if (showOrder.Checked)
            {
                var rows = installer.List().Where(e => q.Length == 0 || (e.Name ?? e.Id).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                orderList.Items = rows.Select(e =>
                {
                    var m = mods.FirstOrDefault(x => x.Id == e.Id);
                    return new ModOrderList.Row { Id = e.Id, Name = m?.Name ?? e.Name, Off = e.Off,
                                                  Version = m != null ? m.VersionText(e.Version) : string.IsNullOrEmpty(e.Version) ? null : "v" + e.Version.TrimStart('v'),
                                                  Update = m != null && HasUpdate(m), Known = m != null };
                }).ToList();
                orderList.Searching = q.Length > 0;
                orderList.Locked = ViseOff;
                empty.Text = rows.Count == 0 ? (q.Length > 0 ? L.T("No mods match.") : L.T("No mods installed yet. Install one from All, then set its place here.")) : "";
            }
            else
                empty.Text = !loaded ? L.T("Loading mods…")
                    : mods.Count == 0 ? L.T("No mods yet. Mods show up in the list once they've been checked. Check again later.")
                    : list.Count == 0 ? L.T("No mods match.") : "";
            foreach (var m in list) PictureOf(m); // start fetching the pictures
            Arrange();
        }

        /// <summary>A mod's cover once it is downloaded, or null (fetched in the background, then drawn).</summary>
        Image PictureOf(ModInfo m) => ImageOf(m.Picture);

        /// <summary>A picture once it is downloaded, or null: fetched in the background, then drawn. Big ones are made
        /// smaller here, once (a screenshot is often 2560 wide).</summary>
        Image ImageOf(string url)
        {
            if (string.IsNullOrEmpty(url) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
            if (pictures.TryGetValue(url, out var img)) return img;
            if (!fetching.Add(url)) return null;
            Task.Run(() =>
            {
                byte[] bytes;
                // a YouTube video without a full-size thumbnail has the small one (4:3, with bars)
                try { bytes = ModCatalog.GetBytes(url); }
                catch when (url.EndsWith("/maxresdefault.jpg")) { bytes = ModCatalog.GetBytes(url.Replace("/maxresdefault.jpg", "/hqdefault.jpg")); }
                using (var ms = new MemoryStream(bytes))
                using (var src = Image.FromStream(ms))
                {
                    int w = Math.Min(src.Width, 1600), h = Math.Max(1, src.Height * w / src.Width);
                    var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(src, 0, 0, w, h);
                    }
                    return (Image)bmp;
                }
            }).ContinueWith(t =>
            {
                if (IsDisposed || !IsHandleCreated) { if (!t.IsFaulted) t.Result.Dispose(); return; }
                BeginInvoke((Action)(() =>
                {
                    pictures[url] = t.IsFaulted ? null : t.Result;
                    grid.Invalidate();
                    gallery.Invalidate();
                }));
            });
            return null;
        }

        /// <summary>A mod's gallery: its cover at once, then the pictures and videos of its README once they are read.</summary>
        void ShowGallery()
        {
            var m = open;
            if (m == null) return;
            if (galleries.TryGetValue(m.Id, out var list)) { gallery.Items = list; return; }
            gallery.Items = new List<ModMedia> { new ModMedia { Picture = m.Picture } };
            galleries[m.Id] = gallery.Items; // read once
            Task.Run(() => ModCatalog.Gallery(m)).ContinueWith(t =>
            {
                if (IsDisposed || !IsHandleCreated || t.IsFaulted) return;
                BeginInvoke((Action)(() =>
                {
                    galleries[m.Id] = t.Result;
                    if (open?.Id == m.Id) { gallery.Update(t.Result); Arrange(); }
                }));
            });
        }

        string NameOf(string id) => mods.FirstOrDefault(x => x.Id == id)?.Name ?? installer.List().FirstOrDefault(x => x.Id == id)?.Name ?? id;

        /// <summary>A quick change to an installed mod (on or off, its place): done here, then the page shows it.</summary>
        void Change(Action work, Func<string, string> done, string id)
        {
            if (busy) return;
            if (gameRunning()) { Say(L.T("Stop the game first. Mods can only change while it isn't running."), Theme.Bad); return; }
            try
            {
                ManagedModTransaction.Run(pkg, work);
                Say(done?.Invoke(id) ?? "", Theme.Good);
                log?.Invoke("mod " + id + (installer.IsOff(id) ? " off" : " on") + ", load order: " + string.Join(", ", installer.List().Select(e => e.Id)));
            }
            catch (Exception ex) { Say(ex.Message, Theme.Bad); }
            Changed?.Invoke(this, EventArgs.Empty); UpdatesFound?.Invoke(mods.Count(HasUpdate));
            Filter();
            ShowState();
        }

        void Uninstall(string id, string title)
        {
            if (busy) return;
            if (gameRunning()) { Say(L.T("Stop the game first. Mods can only change while it isn't running."), Theme.Bad); return; }
            if (Dialog.Show(FindForm(), L.F("Uninstall {0}?", title), L.T("Ignition removes its files and puts back any file it replaced."), new[] { L.T("Cancel"), L.T("Uninstall") }) != 1) return;
            Run(token => { installer.Uninstall(id); log?.Invoke("mod " + id + " uninstalled"); }, L.F("{0} is uninstalled.", title));
        }

        // ---------------------------------------------------------------- a mod's page

        void OpenMod(ModInfo m)
        {
            open = m;
            pageHost.AutoScrollPosition = Point.Empty; // a new page starts at its top
            name.Text = m.Name;
            byline.Text = string.Join("   ·   ", new[] { m.Author != null ? L.F("by {0}", m.Author) : null, m.VersionText(Current(m)?.Version ?? m.Version), m.Category }.Where(x => !string.IsNullOrEmpty(x)));
            description.Text = string.IsNullOrEmpty(m.Description) ? m.Summary ?? "" : m.Description;
            // (not page.Visible: it reads false while the page is still hidden)
            if (m.Page != null && m.Page.StartsWith("https://"))
            {
                string lead = L.T("Original:") + " ", shown = System.Text.RegularExpressions.Regex.Replace(m.Page, "^https://(www[.])?", "").TrimEnd('/');
                page.Text = lead + shown;
                page.LinkArea = new LinkArea(lead.Length, shown.Length);
            }
            status.Text = "";
            ShowGallery();
            ShowState();
        }

        void CloseMod() { open = null; status.Text = ""; grid.Invalidate(); Filter(); }

        void ShowState()
        {
            if (open == null) { Arrange(); return; }
            string have = installer.Installed(open.Id);
            bool update = HasUpdate(open);
            bool off = have != null && installer.IsOff(open.Id);
            string which = have != null && open.Branches.Count > 0 ? " (" + open.BranchLabel(ModInfo.BranchOf(have)) + ")" : ""; // a mod with versions to choose: which one
            state.Text = have == null ? "" : update ? L.F("Installed: {0}. An update is there.", open.VersionText(have) ?? "")
                       : off && ViseOff ? L.T("Installed, off while VISE is off") + which : off ? L.T("Installed, turned off") + which : "✓  " + L.T("Installed") + which;
            state.ForeColor = update ? Theme.Accent : off ? Theme.Label : Theme.Good;
            action.Text = have == null ? L.T("Install") : update ? L.T("Update") : L.T("Uninstall");
            action.Enabled = !busy;
            action.Invalidate();
            toggle.Text = off ? L.T("Turn on") : L.T("Turn off");
            toggle.Enabled = !busy && !ViseOff;
            toggle.Invalidate();
            var others = have != null ? Versions(open) : new List<string>();
            branchButton.Text = others.Count == 1 ? L.F("Switch to {0}", open.BranchLabel(others[0])) : L.T("Switch version");
            branchButton.Enabled = !busy;
            branchButton.Invalidate();
            Arrange();
        }

        void Act()
        {
            var m = open;
            if (m == null || busy) return;
            if (gameRunning()) { Say(L.T("Stop the game first. Mods can only change while it isn't running."), Theme.Bad); return; }
            bool have = installer.Installed(m.Id) != null;
            if (have && !HasUpdate(m)) { Uninstall(m.Id, m.Name); return; }
            // an update stays on its version; a new install of a mod with branches asks which version
            var target = have ? Current(m) : m.Branches.Count > 0 ? ChooseVersion(m, false) : m;
            if (target == null) return;
            Run(token =>
            {
                if (!Vise.Installed(pkg)) InstallViseNow(token); // mods need the loader
                installer.Install(target, text => Say(text, Theme.DialogText), token);
                if (ViseOff) installer.PauseAll(true); // VISE is off: so is the new mod, until VISE is on
                log?.Invoke("mod " + m.Id + (target.Version != null ? " " + target.Version : "") + " installed");
            }, L.F("{0} is installed. The game uses it the next time it starts.", m.Name));
        }

        /// <summary>Runs an install or uninstall on a worker thread, with the page's buttons off meanwhile.</summary>
        void Run(Action<CancellationToken> work, string done)
        {
            if (busy) return;
            if (gameRunning()) { Say(L.T("Close the game before changing mods or VISE."), Theme.Bad); return; }
            busy = true;
            action.Enabled = toggle.Enabled = branchButton.Enabled = viseButton.Enabled = viseOn.Enabled = false;
            Say("", Theme.DialogText);
            cancel = new CancellationTokenSource();
            var token = cancel.Token;
            Task.Run(() => ManagedModTransaction.Run(pkg, () => work(token))).ContinueWith(t =>
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke((Action)(() =>
                {
                    busy = false;
                    if (t.IsCanceled) Say(L.T("Cancelled."), Theme.DialogText);
                    else if (t.IsFaulted) Say(L.T("Couldn't install:") + " " + t.Exception.GetBaseException().Message, Theme.Bad);
                    else Say(done, Theme.Good);
                    Changed?.Invoke(this, EventArgs.Empty); UpdatesFound?.Invoke(mods.Count(HasUpdate));
                    grid.Invalidate();
                    Filter();
                    ShowState();
                    ShowVise();
                }));
            });
        }

        void Say(string text, Color color)
        {
            if (InvokeRequired) { try { BeginInvoke((Action)(() => Say(text, color))); } catch { } return; }
            status.ForeColor = color;
            status.Text = text;
            Arrange();
        }

        // ---------------------------------------------------------------- layout

        protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); }

        bool arranging;

        void Arrange()
        {
            if (Width <= 0 || Height <= 0 || arranging) return;
            arranging = true;
            try
            {
                int before = pageHost.ClientSize.Width;
                ArrangeNow();
                if (pageHost.ClientSize.Width != before) ArrangeNow(); // its scroll bar came or went: the page is narrower or wider
            }
            finally { arranging = false; }
        }

        void ArrangeNow()
        {
            int W = Width, H = Height;
            bool browsing = open == null;

            // VISE strip
            int mid = StripH / 2;
            viseOn.Location = new Point(0, mid - viseOn.Height / 2);
            viseButton.Location = new Point(W - viseButton.Width, mid - viseButton.Height / 2);
            int sx = viseOn.Right + S(20);
            viseState.MaximumSize = new Size(Math.Max(S(100), (viseButton.Visible ? viseButton.Left : W) - sx - S(16)), 0);
            viseState.Location = new Point(sx, mid - viseState.Height / 2);

            int top = StripH + S(16);
            int statusH = status.Text.Length > 0 ? S(30) : 0;
            status.MaximumSize = new Size(W, 0);

            // browse: search and filters, then the grid
            foreach (Control c in new Control[] { searchField, showAll, showInstalled, showUpdates, showSaves, showOrder, gridHost, empty }) c.Visible = browsing;
            viewBar.Visible = count.Visible = browsing && !showOrder.Checked && loaded && mods.Count > 0;
            refresh.Visible = browsing && !showOrder.Checked;
            if (browsing)
            {
                int fh = S(38);
                var pills = new[] { showOrder, showSaves, showUpdates, showInstalled, showAll };
                int pillsW = pills.Sum(r => Math.Max(S(96), r.TextWidth + S(40))) + (pills.Length - 1) * S(8);
                // a narrow page (the classic layout's card): the search box on its own row, the filters under it
                bool twoRows = W - pillsW - S(20) < S(240);
                int py = twoRows ? top + fh + S(10) : top;
                // too narrow even on a row of their own (a small window, longer words): tighter, then a second row
                int pgap = S(8);
                var pws = pills.Select(r => Math.Max(S(96), r.TextWidth + S(40))).ToArray();
                if (twoRows && pws.Sum() + (pills.Length - 1) * pgap > W) { pws = pills.Select(r => r.TextWidth + S(26)).ToArray(); pgap = S(6); }
                int right = W;
                for (int i = 0; i < pills.Length; i++)
                {
                    if (right - pws[i] < 0 && right < W) { right = W; py += fh + S(8); }
                    pills[i].Bounds = new Rectangle(right - pws[i], py, pws[i], fh);
                    right = pills[i].Left - pgap;
                }
                searchField.Bounds = new Rectangle(0, top, twoRows ? W : showAll.Left - S(20), fh);
                search.Bounds = new Rectangle(S(34), (fh - search.PreferredHeight) / 2, searchField.Width - S(44), search.PreferredHeight);
                int gy = py + fh + S(14);
                if (refresh.Visible)
                {
                    // how many are shown, then Refresh, grid or list and the cards' size
                    viewBar.Size = viewBar.PreferredSize;
                    viewBar.Location = new Point(W - viewBar.Width, gy);
                    refresh.Size = new Size(refresh.TextWidth + S(36), viewBar.Visible ? viewBar.Height : S(32));
                    int rowH = viewBar.Visible ? viewBar.Height : refresh.Height;
                    refresh.Location = new Point((viewBar.Visible ? viewBar.Left - S(12) : W) - refresh.Width, gy + (rowH - refresh.Height) / 2);
                    count.Location = new Point(0, gy + (rowH - count.Height) / 2);
                    gy += rowH + S(12);
                }
                else gy += S(4);
                gridHost.Bounds = new Rectangle(0, gy, W, Math.Max(S(60), H - gy - statusH));
                bool ordering = showOrder.Checked;
                grid.Visible = !ordering;
                orderList.Visible = ordering;
                int needed = ordering ? orderList.HeightFor() : grid.HeightFor(grid.Width);
                int gw = gridHost.ClientSize.Width - (needed > gridHost.ClientSize.Height ? SystemInformation.VerticalScrollBarWidth : 0);
                grid.Width = orderList.Width = Math.Max(S(200), gw);
                grid.Height = Math.Max(grid.HeightFor(grid.Width), 1);
                orderList.Height = Math.Max(orderList.HeightFor(), 1);
                empty.MaximumSize = new Size(W, 0);
                empty.Location = new Point(0, gy + S(4));
                empty.Visible = empty.Text.Length > 0;
                if (empty.Visible) empty.BringToFront(); // above the grid's panel, which covers the same place
            }

            // a mod's page: back, the picture beside the name and Install, then the description
            pageHost.Visible = !browsing;
            foreach (Control c in new Control[] { back, gallery, name, byline, state, description, action }) c.Visible = !browsing;
            toggle.Visible = !browsing && installer.Installed(open.Id) != null;
            branchButton.Visible = toggle.Visible && open.Branches.Count > 0 && Versions(open).Count > 0;
            page.Visible = !browsing && open?.Page != null && open.Page.StartsWith("https://");
            if (!browsing)
            {
                pageHost.Bounds = new Rectangle(0, top, W, Math.Max(S(60), H - top - statusH));
                int oy = pageHost.AutoScrollPosition.Y; // laid out from the top of the page, however far it is scrolled
                int full = W;
                W = pageHost.ClientSize.Width; // without the scroll bar, when it shows
                back.Location = new Point(0, oy);
                int y = back.Bottom + S(14);
                // the gallery beside the name and Install; on a narrow page (the classic layout's card) above them
                bool stacked = W < S(720);
                int bw = stacked ? Math.Min(Math.Min(W, S(640)), Math.Max(S(240), pageHost.ClientSize.Height * 16 / 9 / 2)) // about half the page high, so the name and Install show too
                                 : Math.Min(S(560), W * 11 / 20);
                gallery.Bounds = new Rectangle(0, y, bw, gallery.HeightFor(bw));
                int rx = stacked ? 0 : bw + S(28), rw = W - rx;
                if (stacked) y = gallery.Bottom + S(18);
                foreach (var l in new Label[] { name, byline, state }) l.MaximumSize = new Size(rw, 0);
                name.Location = new Point(rx, y);
                byline.Location = new Point(rx, name.Bottom + S(6));
                state.Location = new Point(rx, byline.Bottom + S(12));
                action.Size = new Size(Math.Max(S(170), action.TextWidth + S(64)), S(50));
                action.Location = new Point(rx, (state.Text.Length > 0 ? state.Bottom : byline.Bottom) + S(16));
                toggle.Size = new Size(Math.Max(S(130), toggle.TextWidth + S(48)), S(50));
                toggle.Location = new Point(action.Right + S(10), action.Top);
                // the other version beside them, or under them when the row is full
                branchButton.Size = new Size(Math.Max(S(130), branchButton.TextWidth + S(48)), S(50));
                bool fits = toggle.Right + S(10) + branchButton.Width <= rx + rw;
                branchButton.Location = fits ? new Point(toggle.Right + S(10), action.Top) : new Point(rx, action.Bottom + S(10));
                int dy = Math.Max(stacked ? 0 : gallery.Bottom, branchButton.Visible ? branchButton.Bottom : action.Bottom) + S(22);
                description.MaximumSize = new Size(Math.Max(S(100), W - S(8)), 0);
                description.Location = new Point(0, dy);
                page.Location = new Point(0, description.Bottom + S(12));
                int bottom = (page.Visible ? page.Bottom : description.Bottom) - oy + S(16);
                pageHost.AutoScrollMinSize = new Size(0, bottom);
                W = full;
            }

            status.Location = new Point(0, H - (statusH > 0 ? status.Height : 0));
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { cancel?.Cancel(); tips.Dispose(); foreach (var i in pictures.Values) i?.Dispose(); }
            base.Dispose(disposing);
        }
    }

    /// <summary>A scrolling panel that stays where it was scrolled to: WinForms otherwise scrolls the focused control
    /// back into view whenever the window is activated again.</summary>
    sealed class StayPanel : Panel
    {
        protected override Point ScrollToControl(Control activeControl) => DisplayRectangle.Location;
    }

    /// <summary>The installed mods in load order, one row each (a mod manager's load order page): its place, a switch
    /// that turns it on or off, its name and version, arrows that move it up or down, and Uninstall.</summary>
    sealed class ModOrderList : Control
    {
        public sealed class Row { public string Id, Name, Version; public bool Off, Update, Known; }

        List<Row> items = new List<Row>();
        (int Row, int Part) hot = (-1, 0); // parts: 1 the switch, 2 up, 3 down, 4 uninstall, 5 the name

        public event Action<string> Toggled, Removed, Opened;
        public event Action<string, int> Moved;

        /// <summary>Only some mods are shown (a search): moving them is off, as their neighbours aren't shown.</summary>
        public bool Searching;

        /// <summary>VISE is off, and every mod with it: the switches can't be used.</summary>
        public bool Locked;

        public ModOrderList()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Dialog;
        }

        public List<Row> Items { get => items; set { items = value ?? new List<Row>(); hot = (-1, 0); Invalidate(); } }

        float K => DeviceDpi / 96f * Theme.Zoom;
        int Head => items.Count == 0 ? 0 : (int)(34 * K);
        int RowH => (int)(62 * K);
        int Gap => (int)(8 * K);

        public int HeightFor() => items.Count == 0 ? 0 : Head + items.Count * (RowH + Gap);

        Rectangle RowRect(int i) => new Rectangle(0, Head + i * (RowH + Gap), Width - 1, RowH);

        static readonly Font NameFont = Theme.Pick("Text Bold", 10.5f);
        static readonly Font SmallFont = Theme.Pick("Text Regular", 8.25f);
        static readonly Font PlaceFont = Theme.Pick("Text Bold", 12f);
        static readonly Font LinkFont = Theme.Pick("Text Bold", 9f);

        Rectangle Part(int i, int part)
        {
            var r = RowRect(i);
            float k = K;
            int b = (int)(34 * k), cy = r.Y + (r.Height - b) / 2;
            int remove = TextRenderer.MeasureText(L.T("Uninstall"), Theme.Z(LinkFont)).Width + (int)(28 * k);
            switch (part)
            {
                case 1: return new Rectangle(r.X + (int)(54 * k), r.Y + (r.Height - (int)(22 * k)) / 2, (int)(40 * k), (int)(22 * k));
                case 4: return new Rectangle(r.Right - (int)(10 * k) - remove, cy, remove, b);
                case 3: return new Rectangle(r.Right - (int)(18 * k) - remove - b, cy, b, b);
                case 2: return new Rectangle(r.Right - (int)(24 * k) - remove - 2 * b, cy, b, b);
                default:
                    int x = r.X + (int)(110 * k);
                    return new Rectangle(x, r.Y, Math.Max(0, Part(i, 2).Left - (int)(12 * k) - x), r.Height);
            }
        }

        bool CanMove(int i, int by) => !Searching && i + by >= 0 && i + by < items.Count;

        (int, int) At(Point p)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (!RowRect(i).Contains(p)) continue;
                foreach (int part in new[] { 1, 2, 3, 4, 5 })
                    if (Part(i, part).Contains(p))
                    {
                        if ((part == 1 && Locked) || (part == 2 && !CanMove(i, -1)) || (part == 3 && !CanMove(i, 1)) || (part == 5 && !items[i].Known)) return (i, 0);
                        return (i, part);
                    }
                return (i, 0);
            }
            return (-1, 0);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var h = At(e.Location);
            if (h != hot) { hot = h; Cursor = h.Item2 > 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hot = (-1, 0); Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            var (i, part) = At(e.Location);
            if (i < 0) return;
            string id = items[i].Id;
            switch (part)
            {
                case 1: Toggled?.Invoke(id); break;
                case 2: Moved?.Invoke(id, -1); break;
                case 3: Moved?.Invoke(id, 1); break;
                case 4: Removed?.Invoke(id); break;
                case 5: Opened?.Invoke(id); break;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (items.Count == 0) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float k = K;
            var sf = Theme.Z(SmallFont);
            string hint = Locked ? L.T("VISE is off, so every mod is off. Turn VISE on to use them.")
                : Searching ? L.T("Clear the search to change the order.")
                : L.T("Mods higher up load first. A mod that's off stays installed but doesn't load.");
            TextRenderer.DrawText(g, hint, sf, new Rectangle(0, 0, Width, Head - (int)(8 * k)), Theme.Label, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            for (int i = 0; i < items.Count; i++)
            {
                var r = RowRect(i);
                if (!r.IntersectsWith(e.ClipRectangle)) continue;
                var m = items[i];
                bool rowHot = hot.Row == i;
                using (var path = Theme.Rounded(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), 8 * k))
                {
                    using (var b = new SolidBrush(rowHot ? Theme.FieldHover : Theme.Field)) g.FillPath(b, path);
                    using (var pen = new Pen(Theme.DialogLine)) g.DrawPath(pen, path);
                }
                // its place
                TextRenderer.DrawText(g, (i + 1).ToString(), Theme.Z(PlaceFont), new Rectangle(r.X, r.Y, (int)(50 * k), r.Height),
                                      m.Off ? Theme.Label : Theme.Heading, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                // the switch
                var sw = Part(i, 1);
                Color track = m.Off ? Anim.Mix(Theme.Label, Theme.Field, Locked ? 0.8f : 0.55f) : Theme.Accent;
                if (rowHot && hot.Part == 1) track = Anim.Mix(track, Color.White, 0.15f);
                using (var tp = Theme.Rounded(sw, sw.Height / 2f)) using (var tb = new SolidBrush(track)) g.FillPath(tb, tp);
                float d = sw.Height - 6 * k, kx = m.Off ? sw.X + 3 * k : sw.Right - 3 * k - d;
                using (var knob = new SolidBrush(Color.White)) g.FillEllipse(knob, kx, sw.Y + 3 * k, d, d);
                // name, then the version and what state it is in
                var nr = Part(i, 5);
                var nf = Theme.Z(NameFont);
                bool nameHot = rowHot && hot.Part == 5;
                int ty = r.Y + (r.Height - nf.Height - sf.Height - (int)(4 * k)) / 2;
                TextRenderer.DrawText(g, m.Name, nf, new Rectangle(nr.X, ty, nr.Width, nf.Height + 2), m.Off ? Theme.Label : nameHot ? Theme.Accent : Theme.Heading,
                                      TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                string sub = string.Join("  ·  ", new[]
                {
                    string.IsNullOrEmpty(m.Version) ? null : m.Version, // as it is shown ("v1.2", "Testing c244827")
                    m.Off ? L.T("Off") : null,
                    m.Update ? L.T("An update is there") : null,
                }.Where(x => x != null));
                TextRenderer.DrawText(g, sub, sf, new Rectangle(nr.X, ty + nf.Height + (int)(4 * k), nr.Width, sf.Height + 2), m.Update ? Theme.Accent : Theme.Label,
                                      TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                // up, down
                foreach (int part in new[] { 2, 3 })
                {
                    var br = Part(i, part);
                    bool can = CanMove(i, part == 2 ? -1 : 1), on = can && rowHot && hot.Part == part;
                    using (var bp = Theme.Rounded(new RectangleF(br.X + 0.5f, br.Y + 0.5f, br.Width - 1, br.Height - 1), 6 * k))
                    {
                        if (on) using (var hb = new SolidBrush(Anim.Mix(Theme.Field, Color.White, 0.08f))) g.FillPath(hb, bp);
                        using (var pen = new Pen(on ? Theme.Accent : Theme.DialogLine)) g.DrawPath(pen, bp);
                    }
                    float cx = br.X + br.Width / 2f, cy = br.Y + br.Height / 2f, a = 5 * k;
                    var pts = part == 2 ? new[] { new PointF(cx - a, cy + a / 2), new PointF(cx, cy - a / 2), new PointF(cx + a, cy + a / 2) }
                                        : new[] { new PointF(cx - a, cy - a / 2), new PointF(cx, cy + a / 2), new PointF(cx + a, cy - a / 2) };
                    using (var pen = new Pen(can ? (on ? Theme.Accent : Theme.Text) : Anim.Mix(Theme.Label, Theme.Field, 0.5f), 1.8f * k) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawLines(pen, pts);
                }
                // uninstall
                var ur = Part(i, 4);
                bool uh = rowHot && hot.Part == 4;
                using (var up = Theme.Rounded(new RectangleF(ur.X + 0.5f, ur.Y + 0.5f, ur.Width - 1, ur.Height - 1), ur.Height / 2f))
                using (var pen = new Pen(uh ? Theme.Bad : Theme.DialogLine)) g.DrawPath(pen, up);
                TextRenderer.DrawText(g, L.T("Uninstall"), Theme.Z(LinkFont), ur, uh ? Theme.Bad : Theme.DialogText,
                                      TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }
    }
}
