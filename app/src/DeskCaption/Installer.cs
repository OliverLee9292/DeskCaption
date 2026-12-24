using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using DeskCaption.Config;
using DeskCaption.Local;
using DeskCaption.Models;
using DeskCaption.Platform;
using Microsoft.Win32;

namespace DeskCaption
{
    /// The program installs itself for the current user, without administrator rights: a copy in %LOCALAPPDATA%\DeskCaption, a
    /// shortcut, and an entry in Windows' list of apps.
    static class Installer
    {
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DeskCaption",
            RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run",
            RunName = "DeskCaption";
        public static readonly string ThisExe = typeof(Installer).Assembly.Location; // Application.ExecutablePath reads "Team%20files" as "Team files"
        static string PendingInviteFile => Path.Combine(AppPaths.Home, "pending.invite");

        /// Started from where it belongs, or told to live elsewhere (DESKCAPTION_HOME: portable use, tests).
        public static bool RunsInPlace => Portable || SamePath(ThisExe, AppPaths.InstalledExe);
        public static bool Portable => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DESKCAPTION_HOME"));

        static bool SamePath(string a, string b) =>
            string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        // ---------------- install and update ----------------

        /// Opened inside a ZIP file, without extracting it: Windows and most archive programs then unpack this one file into a
        /// temporary folder, and the invite that was beside it is missing.
        internal static bool InsideArchive(string exe) =>
            Regex.IsMatch(
                exe,
                @"\\Temp\\([^\\]*\.zip(\.[^\\]*)?|Temp\d+_[^\\]*|7zO[^\\]*|Rar\$[^\\]*|BNZ\.[^\\]*)\\",
                RegexOptions.IgnoreCase
            );

        /// The downloaded file was started: install this version unless the installed one is newer, then open the installed app.
        /// A connection in the file that is not the one in use and not new either is proposed by that app, never put in silently.
        public static int InstallOrOpen(bool silent, Settings settings)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.Home);
                bool first = !File.Exists(AppPaths.InstalledExe);
                var installed = InstalledVersion();
                var mine = InviteCode.FromFile(ThisExe);
                string invite = Path.Combine(Path.GetDirectoryName(ThisExe), "DeskCaption.invite");
                var brought = InviteCode.FromText(invite);
                if (!silent && first && mine == null && brought == null && InsideArchive(ThisExe))
                {
                    MessageBox.Show(T.ExtractFirst, T.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 1;
                }
                // 1.x had its server built in; this file would leave the user without one
                bool keep =
                    first
                    && Predecessor.Installed
                    && !Predecessor.Is(ThisExe)
                    && mine == null
                    && brought == null
                    && !silent
                    && MessageBox.Show(
                        T.ReplaceTeamApp,
                        T.AppName,
                        MessageBoxButtons.OKCancel,
                        MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2
                    ) != DialogResult.OK;
                if (
                    !keep
                    && (
                        first
                        || installed < App.Version
                        || installed == App.Version && mine != null && !settings.InvitesUsed.Contains(InviteCode.Fingerprint(mine))
                    )
                )
                {
                    RemoveOldVersion();
                    string next = AppPaths.InstalledExe + ".new";
                    File.Copy(ThisExe, next, true);
                    File.SetAttributes(next, FileAttributes.Normal); // a read-only one could not be replaced later
                    Unblock(next);
                    Replace(next);
                    Log.Write($"installed {App.Version}");
                    Register();
                    Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), T.AppName + ".lnk"));
                    if (first)
                        Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), T.AppName + ".lnk"));
                    // Captions that run go on in a silent installation; the next start is the new version. Otherwise the old window
                    // closes and saves by itself what is not saved. It is never ended by force: its user may be answering a question.
                    if (!silent)
                        foreach (var p in RunningApps())
                            Close(p, 10);
                }
                else if (mine != null)
                    brought = brought ?? mine;
                if (brought != null)
                    File.WriteAllText(PendingInviteFile, InviteCode.Encode(brought));
                string open = keep ? Predecessor.Exe : AppPaths.InstalledExe;
                if (!silent)
                    Process.Start(new ProcessStartInfo(open) { WorkingDirectory = Path.GetDirectoryName(open), UseShellExecute = false });
                return 0;
            }
            catch (Exception e)
            {
                Log.Write("install failed: " + e);
                if (!silent)
                    MessageBox.Show(T.InstallFailed(e.Message), T.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        static Version InstalledVersion()
        {
            try
            {
                var v = FileVersionInfo.GetVersionInfo(AppPaths.InstalledExe);
                return new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart);
            }
            catch (Exception)
            {
                return new Version(0, 0);
            }
        }

        /// The installed app of this user, also when its file was renamed by a newer version (Replace).
        static List<Process> RunningApps() => Running(AppPaths.InstalledExe);

        internal static List<Process> Running(string exe)
        {
            var list = new List<Process>();
            foreach (var p in Process.GetProcesses())
                try
                {
                    if (
                        p.Id == Process.GetCurrentProcess().Id
                        || !p.ProcessName.StartsWith(Path.GetFileNameWithoutExtension(exe), StringComparison.OrdinalIgnoreCase)
                    )
                        continue;
                    if (p.MainModule.FileName.StartsWith(exe, StringComparison.OrdinalIgnoreCase))
                        list.Add(p);
                }
                catch (Exception) { } // another user's
            return list;
        }

        internal static bool Close(Process p, int seconds)
        {
            try
            {
                p.CloseMainWindow();
                return p.WaitForExit(seconds * 1000);
            }
            catch (Exception)
            {
                return true;
            } // gone already
        }

        /// Puts a complete new program file in place. The running one is renamed: Windows allows that, but not overwriting it.
        public static void Replace(string next)
        {
            string target = RunsInPlace ? ThisExe : AppPaths.InstalledExe,
                old = target + ".old";
            try
            {
                if (File.Exists(old))
                    File.Delete(old);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                old = target + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".old";
            } // that one still runs
            if (File.Exists(target))
                File.Move(target, old);
            try
            {
                File.Move(next, target);
            }
            catch (Exception)
            {
                if (File.Exists(old) && !File.Exists(target))
                    File.Move(old, target);
                throw;
            }
        }

        public static void RemoveOldVersion()
        {
            foreach (var f in OldFiles())
                try
                {
                    File.SetAttributes(f, FileAttributes.Normal);
                    File.Delete(f);
                }
                catch (Exception) { }
        }

        static List<string> OldFiles()
        {
            string exe = RunsInPlace ? ThisExe : AppPaths.InstalledExe;
            try
            {
                return Directory
                    .GetFiles(Path.GetDirectoryName(exe), Path.GetFileName(exe) + ".*")
                    .Where(f =>
                        f.EndsWith(".old", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".new", StringComparison.OrdinalIgnoreCase)
                    )
                    .ToList();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return new List<string>();
            }
        }

        /// The user started the downloaded file and answered Windows' question; the installed copy is the same file.
        static void Unblock(string file) => DeleteFile(file + ":Zone.Identifier");

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern bool DeleteFile(string name);

        public static void Register()
        {
            if (Portable)
                return;
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
                {
                    k.SetValue("DisplayName", "DeskCaption");
                    k.SetValue("DisplayVersion", App.Version.ToString());
                    k.SetValue("DisplayIcon", AppPaths.InstalledExe + ",0");
                    k.SetValue("Publisher", "Oliver Lee");
                    k.SetValue("InstallLocation", AppPaths.Home);
                    k.SetValue("UninstallString", "\"" + AppPaths.InstalledExe + "\" /uninstall");
                    k.SetValue("QuietUninstallString", "\"" + AppPaths.InstalledExe + "\" /uninstall /S");
                    k.SetValue("EstimatedSize", (int)(new FileInfo(AppPaths.InstalledExe).Length / 1024), RegistryValueKind.DWord);
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }
            }
            catch (Exception e)
            {
                Log.Write("no entry in the list of apps: " + e.Message);
            }
        }

        internal static void Shortcut(string path)
        {
            try
            {
                var l = (IShellLink)new ShellLink();
                l.SetPath(AppPaths.InstalledExe);
                l.SetWorkingDirectory(AppPaths.Home);
                l.SetDescription(T.ShortcutDescription);
                l.SetIconLocation(AppPaths.InstalledExe, 0);
                ((IPersistFile)l).Save(path, true);
            }
            catch (Exception e)
            {
                Log.Write("no shortcut: " + e.Message);
            } // the app works without one
        }

        // The easier WScript.Shell cannot save a name with letters that are missing in the character set of this Windows.
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLink { }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLink
        {
            void GetPath(IntPtr file, int length, IntPtr data, int flags);
            void GetIDList(out IntPtr list);
            void SetIDList(IntPtr list);
            void GetDescription(IntPtr text, int length);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetWorkingDirectory(IntPtr folder, int length);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
            void GetArguments(IntPtr text, int length);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetHotkey(out short key);
            void SetHotkey(short key);
            void GetShowCmd(out int how);
            void SetShowCmd(int how);
            void GetIconLocation(IntPtr file, int length, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string file, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string file, int reserved);
            void Resolve(IntPtr window, int flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        public static void StartWithWindows(bool on)
        {
            if (Portable)
                return;
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                    if (on)
                        k.SetValue(RunName, "\"" + AppPaths.InstalledExe + "\"");
                    else
                        k.DeleteValue(RunName, false);
            }
            catch (Exception e)
            {
                Log.Write("start with Windows not changed: " + e.Message);
            }
        }

        // ---------------- a connection that came with the program ----------------

        /// A code the user has not answered yet, or null. The one in use already needs no answer.
        public static TeamServer NewInvite(Settings s)
        {
            var next = InviteCode.FromText(PendingInviteFile)
                ?? (
                    Portable && s.Mode == AppMode.NotSetUp
                        ? InviteCode.FromText(Path.Combine(Path.GetDirectoryName(ThisExe), "DeskCaption.invite"))
                        : null
                );
            if (next == null || s.Mode != AppMode.Team || InviteCode.Fingerprint(next) != InviteCode.Fingerprint(s.Team))
                return next;
            ForgetPendingInvite();
            return null;
        }

        public static void ForgetPendingInvite()
        {
            try
            {
                File.Delete(PendingInviteFile);
            }
            catch (Exception) { }
        }

        // ---------------- uninstall ----------------

        /// Removes the program, its settings and the downloaded models. Saved captions stay. Only files the app made are deleted,
        /// never a whole folder the user may have chosen for something else too.
        public static int Uninstall(bool silent, Settings s)
        {
            if (
                !silent
                && MessageBox.Show(T.UninstallConfirm, T.AppName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK
            )
                return 1;
            foreach (var p in RunningApps()) // saves what is not saved, then lets go of the files
            {
                if (Close(p, 15))
                    continue;
                if (!Hangs(p)) // it asks its user something, perhaps whether to save the captions
                {
                    if (!silent)
                        MessageBox.Show(T.UninstallBusy, T.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return 1;
                }
                try
                {
                    p.Kill();
                    p.WaitForExit(2000);
                }
                catch (Exception) { }
            }
            var problems = new List<string>();
            void Try(Action a)
            {
                try
                {
                    a();
                }
                catch (Exception e)
                {
                    problems.Add(e.Message);
                }
            }

            if (!Portable) // a portable copy has none, and must not take those of an installed app
            {
                foreach (var name in new[] { "모두의 자막.lnk", "DeskCaption.lnk" })
                foreach (var f in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Programs })
                    Try(() => File.Delete(Path.Combine(Environment.GetFolderPath(f), name)));
                StartWithWindows(false);
                Try(() => Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false));
            }

            var store = new Store(s.ModelHome, null, null, AppPaths.Home);
            if (!Directory.Exists(Path.GetPathRoot(store.Home)))
                problems.Add(T.UninstallNoDrive(store.Home));
            foreach (var p in Catalog.BuiltIn.Packages)
                Try(() => store.Remove(p));
            // an older model program stays in use until the new one has arrived
            var older = Catalog
                .BuiltIn.Packages.Where(p => p.Kind == PackageKind.Engine)
                .Select(store.EngineToRun)
                .Where(d => d != null)
                .Distinct();
            foreach (var d in store.Leftovers(Catalog.BuiltIn).Concat(older).Concat(new[] { store.NoConfig }).ToList())
                Try(() =>
                {
                    if (Directory.Exists(d))
                        Directory.Delete(d, true);
                });
            foreach (
                var f in new[]
                {
                    "settings.json",
                    "settings.json.damaged",
                    "usage.json",
                    "checks.json",
                    "pending.invite",
                    "app.log",
                    "app.log.1",
                }
                    .Select(n => Path.Combine(AppPaths.Home, n))
                    .Concat(OldFiles())
            )
                Try(() => File.Delete(f));
            foreach (
                var d in new[] { Path.Combine(store.Home, "models"), Path.Combine(AppPaths.Home, "engines"), store.Home, AppPaths.Home }
            )
                RemoveIfEmpty(d);

            // a running file cannot be deleted, but it can be moved, so the folder is free at once
            bool own = SamePath(ThisExe, AppPaths.InstalledExe);
            string moved = Path.Combine(Path.GetTempPath(), "DeskCaption-removed-" + Guid.NewGuid().ToString("N") + ".tmp");
            if (own)
                Try(() => File.Move(ThisExe, moved));
            else if (File.Exists(AppPaths.InstalledExe))
                Try(() => File.Delete(AppPaths.InstalledExe));
            RemoveIfEmpty(AppPaths.Home);
            if (!silent)
                MessageBox.Show(
                    problems.Count == 0 ? T.UninstallDone : T.UninstallPartly(AppPaths.Home, problems[0]),
                    T.AppName,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information
                );
            if (own)
                foreach (var f in new[] { moved, ThisExe }.Where(File.Exists))
                    DeleteLater(f); // both when the temporary folder is on another drive: a move is a copy then
            return problems.Count == 0 ? 0 : 1;
        }

        static bool Hangs(Process p)
        {
            try
            {
                p.Refresh();
                return !p.Responding;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// A program cannot delete its own file; a command line that waits until it has ended can. rd takes only an empty folder.
        static void DeleteLater(string file)
        {
            var i = new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                "/d /c ping -n 5 127.0.0.1 >nul & del \"%DESKCAPTION_OLD%\" & rd \"%DESKCAPTION_DIR%\""
            )
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetTempPath(),
            };
            i.EnvironmentVariables["DESKCAPTION_OLD"] = file;
            i.EnvironmentVariables["DESKCAPTION_DIR"] = AppPaths.Home;
            try
            {
                Process.Start(i);
            }
            catch (Exception e)
            {
                Log.Write("not deleted: " + e.Message);
            }
        }

        internal static void RemoveIfEmpty(string folder)
        {
            try
            {
                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                    Directory.Delete(folder);
            }
            catch (Exception) { }
        }
    }
}
