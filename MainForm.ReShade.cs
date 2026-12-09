// Mods > ReShade: installs ReShade (reshade.me) into bin\ for larp and sets it up: a look (a preset Ignition writes),
// the keys it answers to in the game, its frame-rate counter, performance mode, where screenshots go, and the effect
// packages from ReShade's own list. Built like a Settings section, from the same pieces.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Ignition
{
    partial class MainForm
    {
        Label rsState, rsStatus, rsLookNote, rsShots;
        PillButton rsInstall, rsToggle, rsFolder, rsRemove, rsShotsOpen, rsShotsChange;
        PillRadio[] rsLooks;
        Picker rsMenuKey, rsEffectsKey, rsShotKey;
        BoxCheck rsFps, rsPerformance;
        FlowLayoutPanel rsPackages;
        readonly List<(BoxCheck Box, ReShade.EffectPackage Package)> rsPackageBoxes = new List<(BoxCheck, ReShade.EffectPackage)>();
        List<ReShade.EffectPackage> rsPackageList;
        (Version Version, string Url)? rsLatest;
        bool reshadeBusy, rsSetting, rsLooked;
        readonly List<Control> rsWhenInstalled = new List<Control>(); // shown once ReShade is installed

        // the keys offered (others set in ReShade's own menu show as "Set in the game")
        static readonly (int Key, string Name)[] RsMenuKeys = { (36, "Home"), (35, "End"), (33, "Page Up"), (34, "Page Down") };
        static readonly (int Key, string Name)[] RsEffectsKeys = { (145, "Scroll Lock"), (19, "Pause"), (120, "F9"), (0, null) };
        static readonly (int Key, string Name)[] RsShotKeys = { (44, "Print Screen"), (123, "F12"), (0, null) };

        static readonly string[] RsLookNames = { "None", "Sharper", "Vivid", "Cinematic", "My own" };
        static readonly string[] RsLookNotes =
        {
            "No effects: ReShade is there, but the picture is the game's own.",
            "Contrast Adaptive Sharpening: crisper edges and textures, most of all with an upscaler.",
            "Richer colours (Vibrance), a little more contrast (Curves) and light sharpening.",
            "Filmic colours (Tonemap and Curves), a soft vignette and fine film grain.",
            "ReShade's own preset (ReShadePreset.ini): the effects you switch on in its menu in the game.",
        };

        Panel BuildReShadePage()
        {
            var page = new StayPanel { AutoScroll = true, BackColor = Theme.Dialog };
            page.HandleCreated += (s, e) => DarkScrollbars(page);
            var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, BackColor = Theme.Dialog, Padding = new Padding(0, 0, S(20), S(10)) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            page.Controls.Add(t);
            void Add(Control c) { t.RowStyles.Add(new RowStyle(SizeType.AutoSize)); t.Controls.Add(c); }
            FlowLayoutPanel Row(params Control[] items)
            {
                var row = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, S(4)), Dock = DockStyle.Top };
                for (int i = 0; i < items.Length; i++) { items[i].Margin = new Padding(0, 0, S(12), S(8)); row.Controls.Add(items[i]); }
                return row;
            }

            Add(SectionLabel("RESHADE"));
            rsState = Note("");
            Add(rsState);
            rsInstall = Pill(L.T("INSTALL RESHADE"));
            rsInstall.Click += (s, e) => InstallReShade();
            rsToggle = Pill(L.T("TURN OFF"));
            rsToggle.Click += (s, e) => ToggleReShade();
            rsFolder = Pill(L.T("OPEN ITS FOLDER"));
            rsFolder.Click += (s, e) => OpenFolder(ReShade.Folder(pkg));
            rsRemove = Pill(L.T("UNINSTALL"));
            rsRemove.Click += (s, e) => UninstallReShade();
            Add(Row(rsInstall, rsToggle, rsFolder, rsRemove));
            rsStatus = new Label { AutoSize = true, Font = Theme.Body, ForeColor = Theme.DialogText, UseMnemonic = false, MaximumSize = new Size(S(660), 0), Margin = new Padding(S(1), 0, 0, S(4)) };
            rsStatus.Visible = false;
            Add(rsStatus);

            int installedFrom = t.Controls.Count;
            Add(SectionLabel(L.T("LOOK")));
            rsLooks = RsLookNames.Select(n => new PillRadio(L.T(n))).ToArray();
            for (int i = 0; i < rsLooks.Length; i++) { int look = i; rsLooks[i].CheckedChanged += (s, e) => { if (rsLooks[look].Checked) PickLook(look); }; }
            Add(SegmentRowOf(5, rsLooks));
            rsLookNote = Note("");
            Add(rsLookNote);

            Add(SectionLabel(L.T("IN THE GAME")));
            rsMenuKey = new Picker(RsMenuKeys.Select(k => k.Name).Concat(new[] { L.T("Set in the game") }).ToArray());
            rsMenuKey.Changed += (s, e) => SetReShadeKey("KeyOverlay", rsMenuKey, RsMenuKeys);
            Add(OptionRow(L.T("Open ReShade's menu"), rsMenuKey));
            rsEffectsKey = new Picker(RsEffectsKeys.Select(k => k.Name ?? L.T("No key")).Concat(new[] { L.T("Set in the game") }).ToArray());
            rsEffectsKey.Changed += (s, e) => SetReShadeKey("KeyEffects", rsEffectsKey, RsEffectsKeys);
            Add(OptionRow(L.T("Effects on or off"), rsEffectsKey));
            rsShotKey = new Picker(RsShotKeys.Select(k => k.Name ?? L.T("No key")).Concat(new[] { L.T("Set in the game") }).ToArray());
            rsShotKey.Changed += (s, e) => SetReShadeKey("KeyScreenshot", rsShotKey, RsShotKeys);
            Add(OptionRow(L.T("Screenshot"), rsShotKey));
            rsFps = new BoxCheck(L.T("Show the frame rate in a corner (ReShade's own counter)")) { Margin = new Padding(0, S(6), 0, S(4)) };
            rsFps.CheckedChanged += (s, e) => SetReShadeValue("OVERLAY", "ShowFPS", rsFps.Checked ? "1" : "0");
            Add(rsFps);
            rsPerformance = new BoxCheck(L.T("Performance mode (the effects run faster, but you can't change them in the game)")) { Margin = new Padding(0, S(6), 0, S(4)) };
            rsPerformance.CheckedChanged += (s, e) => SetReShadeValue("GENERAL", "PerformanceMode", rsPerformance.Checked ? "1" : "0");
            Add(rsPerformance);
            Add(Note(L.T("ReShade's menu in the game sets every effect and its values, and saves your changes into the look you're using. You control it with the mouse and keyboard, and the controller keeps controlling the game.")));

            Add(SectionLabel(L.T("SCREENSHOTS")));
            rsShots = Note("");
            Add(rsShots);
            rsShotsOpen = Pill(L.T("OPEN FOLDER"));
            rsShotsOpen.Click += (s, e) => { string d = ReShadeShots(); try { Directory.CreateDirectory(d); } catch { } OpenFolder(d); };
            rsShotsChange = Pill(L.T("CHANGE…"));
            rsShotsChange.Click += (s, e) => ChangeReShadeShots();
            Add(Row(rsShotsOpen, rsShotsChange));

            Add(SectionLabel(L.T("EFFECT PACKAGES")));
            Add(Note(L.T("The packages ReShade's own setup offers. Ignition downloads each one from its GitHub repository. The looks above use SweetFX's effects. If you untick a package, Ignition removes it.")));
            rsPackages = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Top, Margin = new Padding(0) };
            Add(rsPackages);
            var effectsOpen = Pill(L.T("OPEN EFFECTS FOLDER"));
            effectsOpen.Click += (s, e) => { string d = ReShade.EffectsFolder(pkg); try { Directory.CreateDirectory(d); } catch { } OpenFolder(d); };
            Add(Row(effectsOpen));
            Add(Note(L.T("Put your own effects (.fx files, with their .fxh files) in this folder. ReShade's menu lists them the next time the game starts.")));
            try { if (ReShade.HasPackageCache) FillReShadePackages(ReShade.Packages(false)); } catch { }

            rsWhenInstalled.AddRange(t.Controls.Cast<Control>().Skip(installedFrom));
            Add(SectionLabel(L.T("ABOUT RESHADE")));
            Add(Note(L.F("ReShade is made by crosire and isn't part of Ignition or {0}. Ignition downloads it from reshade.me and puts it next to {1} as dxgi.dll. It only ever runs inside the game. If the game doesn't start or its picture looks wrong with ReShade, turn it off here.", ReShade.LayerName(pkg), Path.GetFileName(pkg.LayerExe))));
            var site = Link("reshade.me", () => { try { Process.Start(ReShade.Site); } catch { } });
            site.Margin = new Padding(S(1), 0, 0, S(8));
            Add(site);
            ShowReShade();
            return page;
        }

        string ReShadeShots() => ReShade.Get(ReShade.Ini(pkg), "SCREENSHOT", "SavePath") is string p && p.Length > 0
            ? (Path.IsPathRooted(p) ? p : Path.GetFullPath(Path.Combine(pkg.ModBin, p))) : ReShade.DefaultScreenshots;

        /// <summary>The page opened: ReShade's newest version and its package list are looked up once.</summary>
        void ReShadeOpened()
        {
            ShowReShade();
            if (rsLooked || !GitHubChecksOn) return;
            rsLooked = true;
            Task.Run(() => { try { return ReShade.Latest(); } catch { return null; } }).ContinueWith(r =>
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke((Action)(() => { rsLatest = r.Result ?? rsLatest; ShowReShade(); }));
            });
            Task.Run(() => { try { return ReShade.Packages(true); } catch { return null; } }).ContinueWith(r =>
            {
                if (IsDisposed || !IsHandleCreated || r.Result == null) return;
                BeginInvoke((Action)(() => FillReShadePackages(r.Result)));
            });
        }

        void FillReShadePackages(List<ReShade.EffectPackage> list)
        {
            if (list == null || list.Count == 0) return;
            rsPackageList = list;
            rsPackages.SuspendLayout();
            foreach (Control c in rsPackages.Controls.Cast<Control>().ToList()) c.Dispose();
            rsPackageBoxes.Clear();
            foreach (var p in list)
            {
                var box = new BoxCheck(p.Name) { Margin = new Padding(0, S(6), 0, 0) };
                var package = p;
                box.CheckedChanged += (s, e) => { if (!rsSetting) TogglePackage(box, package); };
                rsPackageBoxes.Add((box, p));
                rsPackages.Controls.Add(box);
                var about = new Label
                {
                    Text = p.Description ?? "", AutoSize = true, Font = Theme.Small, ForeColor = Theme.Label, UseMnemonic = false,
                    MaximumSize = new Size(S(640), 0), Margin = new Padding(S(30), S(2), 0, 0),
                };
                rsPackages.Controls.Add(about);
                if (p.RepositoryUrl != null && p.RepositoryUrl.StartsWith("https://"))
                {
                    var link = Link(p.RepositoryUrl.Replace("https://", ""), () => { try { Process.Start(package.RepositoryUrl); } catch { } });
                    link.Margin = new Padding(S(30), S(2), 0, S(4));
                    rsPackages.Controls.Add(link);
                }
            }
            rsPackages.ResumeLayout();
            ShowReShade();
            rsPackages.Invalidate(true);
        }

        /// <summary>Brings every control in line with what is in bin\.</summary>
        void ShowReShade()
        {
            if (rsState == null) return;
            bool have = ReShade.Installed(pkg), on = have && ReShade.Enabled(pkg), foreign = ReShade.Foreign(pkg);
            var mine = have ? ReShade.InstalledVersion(pkg) : null;
            bool newer = rsLatest.HasValue && (!have || mine == null || rsLatest.Value.Version > mine);
            rsState.Text = foreign ? L.F("{0} already has a dxgi.dll from another tool. Ignition leaves it alone, so ReShade can't go next to it.", ReShade.FolderName(pkg))
                : !have ? L.F("ReShade isn't installed. It draws effects over the game's picture to make it sharper, more colorful or more like a film. Ignition downloads it from reshade.me and sets it up for {0}. Press Home in the game to open its menu.", ReShade.LayerName(pkg))
                : (on ? L.F("ReShade {0} is installed and on. Press Home, or the key below, in the game to open its menu.", mine)
                      : ReShade.Paused(pkg) ? L.F("ReShade {0} is off because the other mods are off (Mods on (VISE) is unticked). It comes back when you turn them on.", mine)
                      : L.F("ReShade {0} is installed but off, so the game starts without it.", mine))
                  + (newer ? " " + L.F("ReShade {0} is out.", rsLatest.Value.Version) : "");
            rsInstall.Text = Theme.Case(have ? (newer ? L.F("UPDATE TO {0}", rsLatest.Value.Version) : L.T("REINSTALL")) : L.T("INSTALL RESHADE"));
            rsInstall.Size = rsInstall.MinimumSize = new Size(rsInstall.TextWidth + S(52), S(44));
            rsInstall.Enabled = !reshadeBusy && !foreign;
            rsToggle.Text = Theme.Case(on ? L.T("TURN OFF") : L.T("TURN ON"));
            rsToggle.Size = rsToggle.MinimumSize = new Size(rsToggle.TextWidth + S(52), S(44));
            foreach (var c in new Control[] { rsToggle, rsFolder, rsRemove }) c.Visible = have;
            rsToggle.Enabled = rsRemove.Enabled = !reshadeBusy;

            rsSetting = true;
            string look = have ? ReShade.CurrentLook(pkg) : "none";
            int li = Math.Max(0, Array.IndexOf(ReShade.LookIds, look));
            rsLooks[li].Jump();
            foreach (var c in rsWhenInstalled) c.Visible = have;
            rsLookNote.Text = L.T(RsLookNotes[li]);
            foreach (var r in rsLooks) r.Enabled = have && !reshadeBusy;
            PickKey(rsMenuKey, RsMenuKeys, ReShade.KeyOf(pkg, "KeyOverlay", 36));
            PickKey(rsEffectsKey, RsEffectsKeys, ReShade.KeyOf(pkg, "KeyEffects", 0));
            PickKey(rsShotKey, RsShotKeys, ReShade.KeyOf(pkg, "KeyScreenshot", 44));
            rsFps.Checked = have && ReShade.Get(ReShade.Ini(pkg), "OVERLAY", "ShowFPS") == "1";
            rsPerformance.Checked = have && ReShade.Get(ReShade.Ini(pkg), "GENERAL", "PerformanceMode") == "1";
            foreach (var c in new Control[] { rsMenuKey, rsEffectsKey, rsShotKey, rsFps, rsPerformance, rsShotsChange }) c.Enabled = have && !reshadeBusy;
            rsShots.Text = L.F("ReShade saves screenshots (PNG) into {0}", ReShadeShots());
            foreach (var (box, p) in rsPackageBoxes)
            {
                box.Checked = have && (ReShade.HasPackage(pkg, p) || p.Required && ReShade.HasPackage(pkg, p));
                box.Enabled = have && !reshadeBusy && !p.Required;
            }
            rsSetting = false;
        }

        static void PickKey(Picker picker, (int Key, string Name)[] keys, int key)
        {
            int i = Array.FindIndex(keys, k => k.Key == key);
            picker.Index = i >= 0 ? i : keys.Length; // the last entry: set in the game
        }

        /// <summary>ReShade reads its settings when the game starts and saves them when it closes: changed meanwhile,
        /// they'd be overwritten.</summary>
        bool ReShadeWaits()
        {
            if (!IsProfileRunning()) return false;
            SayReShade(L.T("Stop the game first, because ReShade reads its settings when the game starts."), Theme.Bad);
            ShowReShade();
            return true;
        }

        void SayReShade(string text, Color color)
        {
            if (InvokeRequired) { try { BeginInvoke((Action)(() => SayReShade(text, color))); } catch { } return; }
            rsStatus.ForeColor = color;
            rsStatus.Text = text;
            rsStatus.Visible = text.Length > 0;
        }

        void SetReShadeKey(string name, Picker picker, (int Key, string Name)[] keys)
        {
            if (rsSetting || picker.Index >= keys.Length) { ShowReShade(); return; } // "set in the game" isn't a key to pick
            if (ReShadeWaits()) return;
            try { ManagedModTransaction.Run(pkg, () => ReShade.SetKey(pkg, name, keys[picker.Index].Key)); SayReShade(L.T("Saved. ReShade uses it the next time the game starts."), Theme.Good); }
            catch (Exception ex) { SayReShade(ex.Message, Theme.Bad); }
            ShowReShade();
        }

        void SetReShadeValue(string section, string key, string value)
        {
            if (rsSetting) return;
            if (ReShadeWaits()) return;
            try { ManagedModTransaction.Run(pkg, () => ReShade.Set(ReShade.Ini(pkg), section, key, value)); SayReShade(L.T("Saved. ReShade uses it the next time the game starts."), Theme.Good); }
            catch (Exception ex) { SayReShade(ex.Message, Theme.Bad); }
            ShowReShade();
        }

        void ChangeReShadeShots()
        {
            if (ReShadeWaits()) return;
            using (var d = new FolderBrowserDialog { Description = L.T("Where ReShade saves its screenshots"), SelectedPath = ReShadeShots(), ShowNewFolderButton = true })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                SetReShadeValue("SCREENSHOT", "SavePath", d.SelectedPath);
            }
        }

        /// <summary>Runs a download or install on a worker thread, with the page's controls off meanwhile.</summary>
        void RunReShade(Action<CancellationToken> work, string done)
        {
            if (reshadeBusy) return;
            if (ReShadeWaits()) return;
            reshadeBusy = true;
            ShowReShade();
            SayReShade("", Theme.DialogText);
            var token = CancellationToken.None;
            Task.Run(() => ManagedModTransaction.Run(pkg, () => work(token))).ContinueWith(t =>
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke((Action)(() =>
                {
                    reshadeBusy = false;
                    if (t.IsFaulted)
                    {
                        string why = t.Exception.GetBaseException().Message;
                        Log("ReShade: " + why);
                        SayReShade(L.T("Couldn't set up ReShade:") + " " + why, Theme.Bad);
                    }
                    else SayReShade(done, Theme.Good);
                    ShowReShade();
                }));
            });
        }

        void Progress(string what, double p) => SayReShade(L.F("Downloading {0}… {1}%", what, (int)(p * 100)), Theme.DialogText);

        List<ReShade.EffectPackage> PackagesNow() => rsPackageList ?? (rsPackageList = ReShade.Packages(true));

        void EnsurePackage(string name, CancellationToken token)
        {
            if (ReShade.HasPackage(pkg, name)) return;
            var p = PackagesNow().FirstOrDefault(x => x.Name == name);
            if (p == null) return;
            ReShade.InstallPackage(pkg, p, f => Progress(p.Name, f), token);
            Log("ReShade: " + p.Name + " installed");
        }

        void InstallReShade()
        {
            bool first = !ReShade.Installed(pkg) && !File.Exists(ReShade.Ini(pkg));
            RunReShade(token =>
            {
                var latest = rsLatest ?? ReShade.Latest() ?? throw new InvalidOperationException(L.T("reshade.me didn't say which ReShade version is the newest."));
                rsLatest = latest;
                ReShade.Install(pkg, latest.Version, latest.Url, f => Progress("ReShade", f), token);
                Log("ReShade " + latest.Version + " installed in " + ReShade.FolderName(pkg) + " as dxgi.dll");
                EnsurePackage(ReShade.Standard, token);
                EnsurePackage(ReShade.SweetFX, token);
                if (first) ReShade.SetLook(pkg, ManagedClient.Owns(pkg) ? "none" : "sharp");
                if (IsHandleCreated) BeginInvoke((Action)(() => { var l = rsPackageList; if (l != null && rsPackageBoxes.Count == 0) FillReShadePackages(l); }));
            }, first && ManagedClient.Owns(pkg) ? L.T("ReShade is installed without a preset. Select a look here or press Home in the game.")
                     : first ? L.T("ReShade is installed with the Sharper look. Press Home in the game to open its menu.")
                     : L.T("ReShade is installed. The game uses it the next time it starts."));
        }

        void ToggleReShade()
        {
            if (reshadeBusy || ReShadeWaits()) return;
            bool on = !ReShade.Enabled(pkg);
            try
            {
                ManagedModTransaction.Run(pkg, () => { ReShade.SetEnabled(pkg, on); ReShade.ForgetPause(pkg); });
                SayReShade(on ? L.T("ReShade is on. The game uses it the next time it starts.") : L.T("ReShade is off: the game starts without it."), Theme.Good);
            }
            catch (Exception ex) { SayReShade(ex.Message, Theme.Bad); }
            ShowReShade();
        }

        void UninstallReShade()
        {
            if (reshadeBusy || ReShadeWaits()) return;
            if (Dialog.Show(this, L.T("Uninstall ReShade?"),
                    ManagedClient.Owns(pkg) ? L.T("Remove ReShade and its installed effects? Your edited effects, settings and presets stay in the profile.")
                    : L.F("Ignition moves ReShade, its settings, effects and looks out of {0} to the Recycle Bin. The game starts without it.", ReShade.FolderName(pkg)),
                    new[] { L.T("Cancel"), L.T("Uninstall") }) != 1) return;
            try { ManagedModTransaction.Run(pkg, () => { ReShade.Uninstall(pkg); ReShade.ForgetPause(pkg); }); Log("ReShade uninstalled"); SayReShade(L.T("ReShade is uninstalled."), Theme.Good); }
            catch (Exception ex) { SayReShade(ex.Message, Theme.Bad); }
            ShowReShade();
        }

        void PickLook(int i)
        {
            if (rsSetting) return;
            string id = ReShade.LookIds[i];
            if (ReShade.CurrentLook(pkg) == id) return;
            if (ReShadeWaits()) return;
            string done = L.F("The {0} look is set. The game uses it the next time it starts.", L.T(RsLookNames[i]));
            if (ReShade.LookNeedsSweetFX(id) && !ReShade.HasPackage(pkg, ReShade.SweetFX))
                RunReShade(token => { EnsurePackage(ReShade.SweetFX, token); ReShade.SetLook(pkg, id); }, done);
            else
            {
                try { ManagedModTransaction.Run(pkg, () => ReShade.SetLook(pkg, id)); SayReShade(done, Theme.Good); }
                catch (Exception ex) { SayReShade(ex.Message, Theme.Bad); }
                ShowReShade();
            }
        }

        void TogglePackage(BoxCheck box, ReShade.EffectPackage p)
        {
            if (reshadeBusy || ReShadeWaits()) return;
            if (box.Checked)
                RunReShade(token => { ReShade.InstallPackage(pkg, p, f => Progress(p.Name, f), token); Log("ReShade: " + p.Name + " installed"); },
                           L.F("Ignition installed {0}. Its effects show in ReShade's menu the next time the game starts.", p.Name));
            else
            {
                try
                {
                    bool lookGone = p.Name == ReShade.SweetFX && ReShade.LookNeedsSweetFX(ReShade.CurrentLook(pkg));
                    ManagedModTransaction.Run(pkg, () => { ReShade.RemovePackage(pkg, p); if (lookGone) ReShade.SetLook(pkg, "none"); });
                    Log("ReShade: " + p.Name + " removed");
                    SayReShade(L.F("{0} is taken out.", p.Name) + (lookGone ? " " + L.T("The look is now None, because the other looks need its effects.") : ""), Theme.Good);
                }
                catch (Exception ex) { SayReShade(ex.Message, Theme.Bad); }
                ShowReShade();
            }
        }
    }
}
