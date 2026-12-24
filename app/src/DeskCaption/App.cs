using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using DeskCaption.Audio;
using DeskCaption.Config;
using DeskCaption.Engine;
using DeskCaption.Net;
using DeskCaption.Platform;

namespace DeskCaption
{
    /// Start of the app: install or open, one instance, first-time setup, caption window.
    static class App
    {
        public static readonly Version Version = Trim(typeof(App).Assembly.GetName().Version);

        /// owner/name on GitHub whose releases are offered as updates; "" in private builds.
        public static readonly string Repository = Built("UpdateRepository");

        /// The file of a release that replaces this program: each language has its own download.
        public static string ReleaseFile => $"DeskCaption-Personal-{(T.Edition.Length > 0 ? T.Edition : T.IsEnglish ? "en" : "ko")}.exe";

        /// Set before the last window closes: start the app again (after an update or a reset).
        public static bool Restart;

        static Version Trim(Version v) => new Version(v.Major, v.Minor, v.Build);

        /// A property of the build (see the project file), "" if it was not given.
        static string Built(string name) =>
            typeof(App).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == name)?.Value ?? "";

        public static int Run(string[] args)
        {
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("unhandled: " + e.ExceptionObject);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Log.Write("UI exception: " + e.Exception);
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                Log.Write("background: " + e.Exception.GetBaseException());
                e.SetObserved();
            };
            Tls.Init();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Contains("--selftest", StringComparer.OrdinalIgnoreCase))
                SelfTest.DrawWithoutDesktop();
            // WPF resources need one; the message loop is Windows Forms'
            new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            System.Windows.Application.Current.DispatcherUnhandledException += (s, e) =>
            {
                Log.Write("UI exception: " + e.Exception);
                e.Handled = true;
            };

            bool Has(string a) => args.Contains(a, StringComparer.OrdinalIgnoreCase);
            string After(string a)
            {
                int i = Array.FindIndex(args, x => string.Equals(x, a, StringComparison.OrdinalIgnoreCase));
                return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
            }

            bool silent = Has("/S");
            UseEdition(Built("Edition"));
            T.Language = After("--language") ?? "";
            Settings settings;
            try
            {
                settings = Settings.Load(AppPaths.SettingsFile, AppPaths.PredecessorSettingsFile);
            }
            // going on with new settings would overwrite the good ones
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log.Write("settings not read: " + e.Message);
                if (!silent)
                    MessageBox.Show(T.SettingsNotRead(e.Message), T.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
            KeepLanguage(settings);
            T.Language = After("--language") ?? settings.UiLanguage;
            if (Has("/uninstall"))
                return Installer.Uninstall(silent, settings);
            if (After("--selftest") is string prefix)
                return SelfTest.Run(prefix, args);
            if (!Installer.RunsInPlace)
                return Installer.InstallOrOpen(silent, settings);

            using (var one = SingleInstance.TryTake())
            {
                if (one == null)
                    return 0; // the running one was brought to the front
                Installer.RemoveOldVersion(); // not before: the running one may have just downloaded an update
                Installer.Register(); // again at every start: an update brings another version number
                TeamServer own = TakeInvite(settings),
                    invite = own ?? Installer.NewInvite(settings);
                if (Directory.Exists(AppPaths.PredecessorHome))
                {
                    if (!File.Exists(AppPaths.SettingsFile))
                        SaveSettings(settings);
                    System.Threading.Tasks.Task.Run(Predecessor.Remove);
                }
                using (var backend = new Backend(settings, Version.ToString()))
                {
                    Log.Write($"start {Version}, {Environment.OSVersion.VersionString}, .NET {Environment.Version}, {backend.Hardware}");
                    if (settings.Mode == AppMode.NotSetUp || invite != null)
                    {
                        var setup = new Ui.SetupWindow(backend, settings, invite);
                        one.Show = setup.ComeForward;
                        bool done = setup.ShowDialog() == true;
                        if (done)
                            settings = setup.Result;
                        else if (settings.Mode == AppMode.NotSetUp)
                            return 0;
                        if (own == null && invite != null)
                            Installer.ForgetPendingInvite(); // one that came while setup was open is proposed at the next start
                    }
                    Func<Settings, IAudioSource> audio = s => new LoopbackSource(s.SoundDevice, Log.Write);
                    if (After("--audio-file") is string wav)
                        audio = s => new WaveFileSource(wav, 1, loop: true); // tests
                    var form = new CaptionForm(backend, settings, audio);
                    one.Show = form.ComeForward;
                    Application.Run(form);
                }
            }
            if (Restart)
            {
                var again = new ProcessStartInfo(Installer.ThisExe) { WorkingDirectory = AppPaths.Home, UseShellExecute = false };
                if (Installer.Portable)
                    again.EnvironmentVariables["DESKCAPTION_HOME"] = AppPaths.Home; // it may have been relative to another folder
                Process.Start(again);
            }
            return 0;
        }

        /// Each download begins in its own language, and the Korean one suggests Korean translations also on a Windows in another language.
        internal static void UseEdition(string edition)
        {
            T.Edition = edition;
            Settings.UsualTarget = edition == "ko" ? "ko" : null;
        }

        /// The language of the first start stays: the update from a team server may be the download in the other language.
        internal static void KeepLanguage(Settings s)
        {
            if (s.UiLanguage.Length == 0)
                s.UiLanguage = T.Edition;
        }

        /// A team's own copy of the program carries the connection and starts without questions. Each such code counts once, and
        /// it replaces only a connection that came the same way: a personal invite, or the choice to stay on this PC, is the
        /// user's. A code for another server is returned, for setup to propose, and so is a used one when nothing is set up:
        /// after everything was erased, or on a PC that cannot read the saved token.
        internal static TeamServer TakeInvite(Settings s) => TakeInvite(s, InviteCode.FromFile(Installer.ThisExe));

        internal static TeamServer TakeInvite(Settings s, TeamServer own)
        {
            if (own == null)
                return null;
            string code = InviteCode.Fingerprint(own);
            if (s.InvitesUsed.Contains(code))
                return s.Mode == AppMode.NotSetUp && s.SetupStep != "download" ? own : null;
            bool ours = s.Mode == AppMode.NotSetUp || s.Mode == AppMode.Team && s.InvitesUsed.Contains(InviteCode.Fingerprint(s.Team));
            s.InvitesUsed.Add(code);
            if (ours)
            {
                s.Team = own;
                s.Mode = AppMode.Team;
            }
            SaveSettings(s);
            bool known =
                s.Team != null
                && s.Team.Host == own.Host
                && s.Team.Port == own.Port
                && string.Equals(s.Team.CertSha256, own.CertSha256, StringComparison.OrdinalIgnoreCase);
            return known ? null : own;
        }

        public static void SaveSettings(Settings s)
        {
            try
            {
                s.Save(AppPaths.SettingsFile);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log.Write("settings not saved: " + e.Message);
            }
        }
    }

    /// One caption window per user; a second start brings the first one forward.
    sealed class SingleInstance : IDisposable
    {
        // other homes (portable copies, tests) are separate
        static readonly string Name =
            "DeskCaption.SingleInstance"
            + (
                Environment.GetEnvironmentVariable("DESKCAPTION_HOME") is string h && h.Length > 0
                    ? "." + AppPaths.Home.ToLowerInvariant().GetHashCode().ToString("x")
                    : ""
            );
        readonly Mutex mutex;
        readonly EventWaitHandle signal;
        readonly RegisteredWaitHandle wait;
        public Action Show;

        SingleInstance(Mutex mutex)
        {
            this.mutex = mutex;
            signal = new EventWaitHandle(false, EventResetMode.AutoReset, Name + ".Show");
            wait = ThreadPool.RegisterWaitForSingleObject(signal, (s, t) => Show?.Invoke(), null, -1, false);
        }

        public static SingleInstance TryTake()
        {
            Mutex m = null;
            try
            {
                m = new Mutex(false, Name);
                if (m.WaitOne(0))
                    return new SingleInstance(m);
                if (EventWaitHandle.TryOpenExisting(Name + ".Show", out var running))
                    using (running)
                        running.Set();
                if (m.WaitOne(TimeSpan.FromSeconds(4)))
                    return new SingleInstance(m); // it was closing (an update, a quick restart)
            }
            catch (AbandonedMutexException)
            {
                return new SingleInstance(m);
            }
            catch (UnauthorizedAccessException)
            {
                Log.Write("another DeskCaption runs as administrator");
            } // and cannot be reached from here
            m?.Dispose();
            return null;
        }

        public void Dispose()
        {
            wait.Unregister(null);
            signal.Dispose();
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }
}
