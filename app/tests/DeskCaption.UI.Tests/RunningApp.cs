using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Axe.Windows.Automation;
using Axe.Windows.Automation.Data;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Shouldly;

namespace DeskCaption.Tests
{
    /// The real program in a folder of its own, operated through UI Automation: the interface screen readers use. Works
    /// without a visible desktop, so a build server can run it; nothing is clicked with the mouse.
    sealed class RunningApp : IDisposable
    {
        public readonly string Home;
        public Process Process { get; private set; }
        readonly UIA3Automation ui = new UIA3Automation();
        public static readonly string Built = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DeskCaption.exe");

        /// The program alone in a folder, as users have it: next to the tests are the libraries that it carries inside.
        static readonly Lazy<string> Exe = new Lazy<string>(() =>
        {
            string exe = Path.Combine(NewHome(), "DeskCaption.exe");
            File.Copy(Built, exe);
            return exe;
        });

        public static void DeleteProgram()
        {
            if (Exe.IsValueCreated)
                try
                {
                    Directory.Delete(Path.GetDirectoryName(Exe.Value), true);
                }
                catch (Exception x) when (x is IOException || x is UnauthorizedAccessException) { }
        }

        public static string NewHome()
        {
            // a user name most Windows PCs in Korea have, with a space
            string home = Path.Combine(Path.GetTempPath(), "DeskCaption tests", "홍길동 é " + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(home);
            return home;
        }

        public static void CopyFolder(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string f in Directory.GetFiles(from))
                File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
            foreach (string d in Directory.GetDirectories(from))
                CopyFolder(d, Path.Combine(to, Path.GetFileName(d)));
        }

        public RunningApp(string home, string settings = null, string arguments = "--language en", string exe = null)
        {
            Home = home;
            if (settings != null)
                File.WriteAllText(Path.Combine(home, "settings.json"), settings, new UTF8Encoding(false));
            Process = Start(home, arguments, exe);
        }

        /// After Close: the next day.
        public void StartAgain() => Process = Start(Home, Process.StartInfo.Arguments, Process.StartInfo.FileName);

        /// The program ended and started itself again from the same file, as after an update.
        public void FollowRestart(int seconds = 30)
        {
            string exe = Process.StartInfo.FileName;
            Process.WaitForExit(seconds * 1000).ShouldBeTrue("the app did not restart\n" + Log);
            Process.ExitCode.ShouldBe(0);
            Process next = null;
            for (int i = 0; i < seconds * 10 && next == null; i++)
            {
                Thread.Sleep(100);
                next = Process
                    .GetProcessesByName(Path.GetFileNameWithoutExtension(exe))
                    .FirstOrDefault(p =>
                    {
                        try
                        {
                            return p.MainModule.FileName == exe;
                        }
                        catch (Exception x) when (x is System.ComponentModel.Win32Exception || x is InvalidOperationException)
                        {
                            return false;
                        }
                    });
            }
            Process = next.ShouldNotBeNull("the app did not start again\n" + Log);
            Process.Handle.ShouldNotBe(IntPtr.Zero); // kept open: without it nobody learns the exit code
        }

        public static Process Start(string home, string arguments, string exe = null)
        {
            var i = new ProcessStartInfo(exe ?? Exe.Value, arguments) { UseShellExecute = false, WorkingDirectory = home };
            i.EnvironmentVariables["DESKCAPTION_HOME"] = home;
            return Process.Start(i);
        }

        public string Log
        {
            get
            {
                try
                {
                    return File.ReadAllText(Path.Combine(Home, "app.log"));
                }
                catch (IOException)
                {
                    return "";
                }
            }
        }

        // ---------------- windows ----------------

        delegate bool Each(IntPtr hwnd, IntPtr x);

        [DllImport("user32.dll")]
        static extern bool EnumWindows(Each f, IntPtr x);

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetWindowText(IntPtr hwnd, StringBuilder s, int max);

        [DllImport("user32.dll")]
        static extern int GetWindowLong(IntPtr hwnd, int index);

        // IsWindowVisible is false for everything where there is no desktop
        static bool IsShown(IntPtr hwnd) => (GetWindowLong(hwnd, -16) & 0x10000000) != 0;

        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr hwnd, int m, IntPtr w, IntPtr l);

        IntPtr Find(string title)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows(
                (h, _) =>
                {
                    GetWindowThreadProcessId(h, out int pid);
                    var s = new StringBuilder(200);
                    if (pid == Process.Id && GetWindowText(h, s, 200) > 0 && s.ToString() == title && IsShown(h))
                    {
                        found = h;
                        return false;
                    }
                    return true;
                },
                IntPtr.Zero
            );
            return found;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassName(IntPtr hwnd, StringBuilder s, int max);

        /// For a button that opens a dialog: pressing it comes back only when the dialog is closed.
        public void PressWithoutWaiting(AutomationElement window, string id)
        {
            var e = WaitFor(() => window.FindFirstDescendant(id) is AutomationElement x && x.IsEnabled ? x : null, $"enabled '{id}'");
            new Thread(() =>
            {
                try
                {
                    e.Patterns.Invoke.Pattern.Invoke();
                }
                catch (Exception x) when (x is COMException || x is TimeoutException) { }
            })
            {
                IsBackground = true,
            }.Start();
        }

        public Window Window(string title, int seconds = 20) =>
            WaitFor(() => Find(title) is IntPtr h && h != IntPtr.Zero ? ui.FromHandle(h).AsWindow() : null, $"window '{title}'", seconds);

        public bool Has(string title) => Find(title) != IntPtr.Zero;

        public Window Setup => Window("DeskCaption setup");
        public Window Captions => Window("DeskCaption");
        public Window Settings => Window("Settings");

        public T WaitFor<T>(Func<T> look, string what, int seconds = 15)
            where T : class
        {
            var clock = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    if (look() is T x)
                        return x;
                }
                catch (Exception e)
                    when (e is COMException
                        || e is System.ComponentModel.Win32Exception
                        || e is TimeoutException
                        || e is FlaUI.Core.Exceptions.PropertyNotSupportedException
                        || e is FlaUI.Core.Exceptions.ElementNotAvailableException
                    ) { } // the window changed while it was read
                if (Process.HasExited)
                    throw new ShouldAssertException($"the app ended (exit code {Process.ExitCode}) while waiting for {what}\n{Log}");
                if (clock.Elapsed.TotalSeconds > seconds)
                    throw new ShouldAssertException($"{what} did not appear in {seconds} s\nwindows: {string.Join(", ", Titles())}\n{Log}");
                Thread.Sleep(50);
            }
        }

        public void WaitUntil(Func<bool> check, string what, int seconds = 15) => WaitFor(() => check() ? this : null, what, seconds);

        // ---------------- dialogs of Windows ----------------
        // Their title depends on the language of Windows, and UI Automation does not show what is in them in every session. So their
        // controls are asked directly.

        [DllImport("user32.dll")]
        static extern bool EnumChildWindows(IntPtr parent, Each f, IntPtr x);

        [DllImport("user32.dll")]
        static extern int GetDlgCtrlID(IntPtr hwnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr w, string text);

        static string Read(IntPtr hwnd, Func<IntPtr, StringBuilder, int, int> what)
        {
            var s = new StringBuilder(2000);
            what(hwnd, s, 2000);
            return s.ToString();
        }

        static List<IntPtr> Controls(IntPtr dialog)
        {
            var l = new List<IntPtr>();
            EnumChildWindows(
                dialog,
                (h, _) =>
                {
                    if (IsShown(h))
                        l.Add(h);
                    return true;
                },
                IntPtr.Zero
            );
            return l;
        }

        List<string> Titles()
        {
            var l = new List<string>();
            EnumWindows(
                (h, _) =>
                {
                    GetWindowThreadProcessId(h, out int pid);
                    if (pid == Process.Id && IsShown(h))
                        l.Add(
                            $"'{Read(h, GetWindowText)}' ({string.Join(" | ", Controls(h).Select(c => Read(c, GetWindowText)).Where(t => t.Length > 0))})"
                        );
                    return true;
                },
                IntPtr.Zero
            );
            return l;
        }

        object Control(string text, int id, string kind)
        {
            object found = null;
            EnumWindows(
                (h, _) =>
                {
                    GetWindowThreadProcessId(h, out int pid);
                    if (pid != Process.Id || !IsShown(h) || Read(h, GetClassName) != "#32770")
                        return true;
                    var controls = Controls(h);
                    if (text == null || controls.Any(c => Read(c, GetWindowText).Contains(text)))
                        found = controls.Where(c => GetDlgCtrlID(c) == id && Read(c, GetClassName) == kind).Cast<object>().FirstOrDefault();
                    return found == null;
                },
                IntPtr.Zero
            );
            return found;
        }

        /// Presses a button of the question that contains the text: 1 = OK, 2 = Cancel.
        /// The question gets what a click sends it. The click itself (BM_CLICK) can fail while another window is the active one.
        public void Answer(string text, int button)
        {
            var control = (IntPtr)WaitFor(() => Control(text, button, "Button"), $"a question with '{text}'");
            PostMessage(
                GetParent(control),
                0x111 /* WM_COMMAND */
                ,
                (IntPtr)button,
                control
            );
        }

        /// Presses OK in a dialog for files or folders. These need the click itself.
        void Confirm() =>
            PostMessage(
                (IntPtr)WaitFor(() => Control(null, 1, "Button"), "the dialog"),
                0xF5 /* click */
                ,
                IntPtr.Zero,
                IntPtr.Zero
            );

        [DllImport("user32.dll")]
        static extern IntPtr GetParent(IntPtr hwnd);

        public void WaitForQuestion(string text) => WaitFor(() => Control(text, 2, "Button"), $"a question with '{text}'");

        /// Types a folder into Windows' folder dialog and chooses it.
        public void ChooseFolder(string folder)
        {
            SendMessage(
                (IntPtr)WaitFor(() => Control(null, 1152, "Edit"), "the folder dialog"),
                0xC /* set text */
                ,
                IntPtr.Zero,
                folder
            );
            Confirm();
        }

        /// Types files into Windows' dialog for opening files and chooses them.
        public void ChooseFiles(IEnumerable<string> files)
        {
            SendMessage(
                (IntPtr)WaitFor(() => Control(null, 1148, "Edit"), "the file dialog"),
                0xC /* set text */
                ,
                IntPtr.Zero,
                string.Join(" ", files.Select(f => $"\"{f}\""))
            );
            Confirm();
        }

        public AutomationElement Get(AutomationElement window, string id, int seconds = 15) =>
            WaitFor(() => window.FindFirstDescendant(id), id, seconds);

        public void Press(AutomationElement window, string id, int seconds = 15)
        {
            var e = WaitFor(
                () => window.FindFirstDescendant(id) is AutomationElement x && x.IsEnabled ? x : null,
                $"enabled '{id}'",
                seconds
            );
            if (e.Patterns.Invoke.IsSupported)
                e.Patterns.Invoke.Pattern.Invoke();
            else if (e.Patterns.SelectionItem.IsSupported)
                e.Patterns.SelectionItem.Pattern.Select();
            else
                e.Patterns.Toggle.Pattern.Toggle();
        }

        public void Type(AutomationElement window, string id, string text) => Get(window, id).Patterns.Value.Pattern.SetValue(text);

        /// Chooses an entry of a drop-down list by its text.
        public void Choose(AutomationElement window, string id, string entry)
        {
            var box = Get(window, id).AsComboBox();
            box.Patterns.ExpandCollapse.Pattern.Expand();
            var item = WaitFor(
                () => box.FindAllDescendants(c => c.ByControlType(ControlType.ListItem)).FirstOrDefault(i => i.Name == entry),
                $"entry '{entry}' of {id}"
            );
            item.Patterns.SelectionItem.Pattern.Select();
            box.Patterns.ExpandCollapse.Pattern.Collapse();
        }

        /// Like a click on the X, without waiting for anything.
        public static void TellToClose(IntPtr window)
        {
            const int close = 0x10;
            PostMessage(window, close, IntPtr.Zero, IntPtr.Zero).ShouldBeTrue();
        }

        [DllImport("user32.dll")]
        static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);

        public bool IsHiddenFromCapture => GetWindowDisplayAffinity(Find("DeskCaption"), out uint a) && a == 0x11;

        /// The captions on screen, as a screen reader gets them.
        public List<string> Sentences => Get(Captions, "captions").FindAllChildren().Select(e => e.Name).ToList();

        // ---------------- accessibility rules ----------------

        /// Microsoft's rules for accessible Windows programs; every finding is an error.
        public void ShouldBeAccessible(AutomationElement window, int atLeast)
        {
            var hwnd = window.Properties.NativeWindowHandle.Value;
            window.FindAllDescendants().Length.ShouldBeGreaterThanOrEqualTo(atLeast); // an empty window would have no errors either
            var scanner = ScannerFactory.CreateScanner(
                Axe.Windows.Automation.Config.Builder.ForProcessId(Process.Id).WithOutputFileFormat(OutputFileFormat.None).Build()
            );
            var found = scanner
                .Scan(new ScanOptions(scanRootWindowHandle: hwnd))
                .WindowScanOutputs.SelectMany(w => w.Errors)
                .Select(e =>
                    $"{e.Rule.ID}: {string.Join(", ", new[] { "AutomationId", "Name", "ControlType" }.Where(e.Element.Properties.ContainsKey).Select(k => e.Element.Properties[k]))}: {e.Rule.Description}"
                )
                .Distinct()
                .ToList();
            found.ShouldBeEmpty();
        }

        // ---------------- the end ----------------

        public int Close()
        {
            PostMessage(
                Find("DeskCaption"),
                0x10 /* WM_CLOSE */
                ,
                IntPtr.Zero,
                IntPtr.Zero
            );
            Process.WaitForExit(15000).ShouldBeTrue("the app did not close\n" + Log);
            return Process.ExitCode;
        }

        public void Dispose()
        {
            try
            {
                if (!Process.HasExited)
                {
                    Process.Kill();
                    Process.WaitForExit(5000);
                }
            }
            catch (InvalidOperationException) { }
            ui.Dispose();
            for (int i = 0; i < 20; i++)
                try
                {
                    Directory.Delete(Home, true);
                    return;
                }
                catch (IOException)
                {
                    Thread.Sleep(100);
                }
                catch (UnauthorizedAccessException)
                {
                    Thread.Sleep(100);
                }
        }
    }
}
