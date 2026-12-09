using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Ignition
{
    // Managed mode is chosen by the packaged shortcut/entry point, before stock auto-detection.
    // No executable, arguments or deployment path is taken from a mod catalog or editable INI.
    static class ManagedClient
    {
        internal const string Profile = @"C:\GTA 6\Merged\HDR-Ultrawide";
        internal const string Runtime = @"C:\GTA 6\Merged\Ignition\profiles\merged";
        internal const string StandaloneRoot = @"C:\GTA 6\Merged\Ignition\profiles\independent";
        internal static string Launcher => Path.Combine(Profile, "larp-launcher.exe");
        internal static bool Standalone => Environment.GetCommandLineArgs().Skip(1).Any(a => a.Equals("--independent", StringComparison.OrdinalIgnoreCase))
            || Environment.GetEnvironmentVariable("VI_IGNITION_INDEPENDENT") == "1";
        internal static bool Selected => !Standalone && (Environment.GetCommandLineArgs().Skip(1).Any(a => a.Equals("--merged", StringComparison.OrdinalIgnoreCase))
            || Path.GetFileName(Application.ExecutablePath).Equals("Ignition-Merged.exe", StringComparison.OrdinalIgnoreCase)
            || Same(Path.GetDirectoryName(Application.ExecutablePath), @"C:\GTA 6\Merged\Ignition")
            || Under(Application.ExecutablePath, Profile));

        internal static bool Same(string a, string b) =>
            string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        internal static bool Under(string path, string folder) =>
            Path.GetFullPath(path).StartsWith(Path.GetFullPath(folder).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

        internal static bool Owns(Package pkg) => Same(pkg.Root, Runtime) && !pkg.IsDarner;

        // The private launcher keeps this lease across the handoff to the trusted process. Another
        // Ignition instance cannot recover an intentional no-mods journal during that handoff.
        internal static FileStream Session(string runtime)
        {
            Directory.CreateDirectory(ManagedOverlay.CheckedPath(runtime));
            string path = ManagedOverlay.CheckedPath(Path.Combine(runtime, ".ignition-session.lock"));
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) { throw new IOException("A managed launch or mod change is already in progress. Wait for it to finish.", ex); }
        }

        internal static string CacheDir()
        {
            string selection = Path.Combine(Profile, "cache-dir.txt");
            string saved = File.Exists(selection) ? File.ReadAllText(selection).Trim() : "";
            return !string.IsNullOrEmpty(saved) && Path.IsPathRooted(saved) && Directory.Exists(Path.GetPathRoot(saved))
                ? Path.GetFullPath(saved) : Path.Combine(Profile, "cache");
        }

        internal static bool Running()
        {
            foreach (string name in new[] { "larp", "larp-diagnostics" })
                foreach (var p in Process.GetProcessesByName(name))
                    using (p)
                    {
                        try { if (Under(p.MainModule.FileName, Runtime) || Under(p.MainModule.FileName, Profile)) return true; }
                        catch (InvalidOperationException) { }
                        catch (System.ComponentModel.Win32Exception) { return true; }
                    }
            return false;
        }

        internal static void RequirePackage()
        {
            foreach (string name in new[] { "larp-launcher.exe", @"bin\launch.ps1", @"bin\larp.exe", @"bin\f10-rows.json", "SHA256SUMS.txt" })
                if (!File.Exists(Path.Combine(Profile, name)))
                    throw new FileNotFoundException("The merged profile is missing " + name + ". Restore it with the VI-Clients pass deployment tool.", Path.Combine(Profile, name));
        }

        internal static ProcessStartInfo Command(string verb, Package pkg)
        {
            if (!Owns(pkg)) throw new InvalidOperationException("This action requires the managed VI-Clients profile.");
            if (!new[] { "--ignition-settings", "--ignition-startup", "--ignition-play", "--ignition-precompile", "--ignition-updates", "--ignition-cache" }.Contains(verb))
                throw new ArgumentException("Unknown merged launcher action.", nameof(verb));
            RequirePackage();
            var start = new ProcessStartInfo(Launcher, verb) { UseShellExecute = false, WorkingDirectory = Profile };
            start.EnvironmentVariables["VI_IGNITION_RUNTIME_ROOT"] = Runtime;
            start.EnvironmentVariables.Remove("VI_IGNITION_ACCOUNT_DATA");
            if (Accounts.CurrentId(pkg) != Accounts.DefaultId) start.EnvironmentVariables["VI_IGNITION_ACCOUNT_DATA"] = pkg.DataDir;
            return start;
        }
    }

    sealed partial class MainForm
    {
        Process managedHost;
        Timer managedWatch;
        StreamReader managedLog;
        FileStream managedSession;
        internal string ExpectedAccount { get; set; }
        internal bool PrecompileShortcut { get; set; }

        void ReadManagedLog()
        {
            try
            {
                string path = preloading ? Path.Combine(ManagedClient.Profile, "logs", "ignition-precompile.log") : pkg.LogFile;
                if (managedLog == null && File.Exists(path))
                    managedLog = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                for (int n = 0; managedLog != null && n < 128; n++)
                {
                    string line = managedLog.ReadLine();
                    if (line == null) break;
                    GameLine(line);
                }
            }
            catch (IOException) { }
        }
        bool IsProfileRunning() => game != null || ManagedClient.Owns(pkg) && ManagedClient.Running();

        void OpenManagedAction(string verb)
        {
            try
            {
                var start = ManagedClient.Command(verb, pkg);
                AccountName(start);
                start.EnvironmentVariables.Remove("LARP_NO_MODS");
                if (Package.ReadIni(pkg.LauncherIni).TryGetValue("no_mods", out string hold) && hold == "1") start.EnvironmentVariables["LARP_NO_MODS"] = "1";
                using (Process.Start(start)) { }
            }
            catch (Exception ex) { Dialog.Show(this, "VI-Clients", ex.Message); }
        }

        void OpenIndependent()
        {
            try
            {
                var start = new ProcessStartInfo(Application.ExecutablePath, "--independent") { UseShellExecute = false };
                using (Process.Start(start)) { }
            }
            catch (Exception ex) { Dialog.Show(this, "Ignition", ex.Message); }
        }

        void LaunchManaged(bool preload)
        {
            if (IsProfileRunning() || updating || modsPage.Busy || reshadeBusy)
            {
                SetStatus(L.T("Wait for the running game or installation to finish."), Theme.PictureWarn);
                return;
            }
            string id = Guid.NewGuid().ToString("N");
            string pidFile = ManagedOverlay.CheckedPath(Path.Combine(pkg.Root, ".runs", id + ".pid"));
            string exitFile = ManagedOverlay.CheckedPath(Path.Combine(pkg.Root, ".runs", id + ".exit"));
            string errorFile = ManagedOverlay.CheckedPath(Path.Combine(pkg.Root, ".runs", id + ".error"));
            try
            {
                ProcessStartInfo start;
                managedSession = ManagedClient.Session(pkg.Root);
                using (ManagedOverlay.Lock(pkg.Root))
                {
                    if (ExpectedAccount != null && Accounts.CurrentId(pkg) != ExpectedAccount)
                        throw new IOException("The selected account has changed. Reopen this account's settings before starting the game.");
                    ManagedModTransaction.RecoverLocked(pkg);
                    ManagedOverlay.EnsureLocked(ManagedClient.Profile, pkg.Root);
                    start = ManagedClient.Command(preload ? "--ignition-precompile" : "--ignition-play", pkg);
                    start.EnvironmentVariables["VI_IGNITION_RUN_ID"] = id;
                    AccountName(start);
                    start.EnvironmentVariables.Remove("LARP_NO_MODS");
                    if (Package.ReadIni(pkg.LauncherIni).TryGetValue("no_mods", out string hold) && hold == "1")
                    {
                        start.EnvironmentVariables["LARP_NO_MODS"] = "1";
                        ModsHold.Hold(pkg);
                    }
                }
                managedHost = Process.Start(start);
                game = managedHost;
                preloading = preload;
                stoppedByUser = false;
                logBox.Clear();
                SetRunning(true);
                SetStatus(L.T("Starting the merged client…"), Theme.Good);
                managedWatch = new Timer { Interval = 500 };
                managedWatch.Tick += (s, e) =>
                {
                    // Track the actual game for its window, pause/stop, audio and presence. The trusted launcher
                    // owns the run until its child exits and it finishes writing logs and the final exit code.
                    if (game == managedHost && File.Exists(pidFile))
                    {
                        Process child = null;
                        try
                        {
                            if (int.TryParse(File.ReadAllText(pidFile).Trim(), out int pid))
                            {
                                child = Process.GetProcessById(pid);
                                var pinnedHandle = child.Handle;
                                if (ManagedClient.Same(child.MainModule.FileName, pkg.LarpExe) && child.StartTime >= managedHost.StartTime)
                                {
                                    game = child;
                                    child = null;
                                    if (!preload) { gameStarted = DateTime.Now; WatchGameWindow(game); WatchQuitKeys(); StartShaderWatch(); }
                                    UpdatePlaytime();
                                    UpdatePresence();
                                }
                            }
                        }
                        catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception) { }
                        finally { child?.Dispose(); }
                    }
                    if (game != managedHost) ReadManagedLog();
                    if (!managedHost.HasExited) return;
                    if (game != managedHost && !game.HasExited) return;
                    if (managedLog != null && !managedLog.EndOfStream) return;
                    int code = managedHost.ExitCode;
                    try
                    {
                        if (File.Exists(exitFile) && int.TryParse(File.ReadAllText(exitFile).Trim(), out int scriptExit)) code = scriptExit;
                    }
                    catch (IOException) { }
                    if (game != managedHost) managedHost.Dispose();
                    managedWatch.Dispose(); managedWatch = null;
                    managedLog?.Dispose(); managedLog = null;
                    managedHost = null;
                    try { File.Delete(pidFile); File.Delete(exitFile); } catch (IOException) { }
                    managedSession.Dispose(); managedSession = null;
                    if (ExpectedAccount != null) { Environment.ExitCode = code; closeWhenGameEnds = true; }
                    OnGameExited(code);
                    if (code != 0 && File.Exists(errorFile))
                    {
                        try
                        {
                            char[] message = new char[4096];
                            string detail;
                            using (var r = File.OpenText(errorFile)) detail = new string(message, 0, r.ReadBlock(message, 0, message.Length)).Trim();
                            File.Delete(errorFile);
                            if (detail.Length != 0) { Log(detail); SetStatus(detail, Theme.Bad); }
                        }
                        catch (IOException) { }
                    }
                    if (ExpectedAccount != null && preload) BeginInvoke((Action)Close);
                };
                managedWatch.Start();
            }
            catch (Exception ex)
            {
                managedSession?.Dispose(); managedSession = null;
                if (managedHost == null) try { ModsHold.Release(pkg); } catch (IOException) { }
                if (ExpectedAccount != null) { Environment.ExitCode = 1; return; }
                if (Headless) Reveal();
                Dialog.Show(this, "VI-Clients", ex.Message);
            }
        }
    }
}
