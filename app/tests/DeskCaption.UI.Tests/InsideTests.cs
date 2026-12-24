using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Media;
using DeskCaption.Audio;
using DeskCaption.Config;
using DeskCaption.Engine;
using DeskCaption.Ui;
using Shouldly;
using Xunit;
using Button = System.Windows.Controls.Button;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBoxBase = System.Windows.Controls.Primitives.TextBoxBase;

namespace DeskCaption.Tests
{
    /// Windows of the app inside the test program, for moments that cannot be met from outside: between the end of a piece of
    /// work and the answer to it.
    public class InsideTests
    {
        static readonly object one = new object();

        /// On a thread for windows. One at a time: the language of the app is there only once.
        internal static void OnWindowThread(Action a)
        {
            ExceptionDispatchInfo wrong = null;
            var t = new Thread(() =>
            {
                // as in the app: what follows an await runs here
                SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
                try
                {
                    T.Edition = "";
                    T.Language = "en";
                    a();
                }
                catch (Exception e)
                {
                    wrong = ExceptionDispatchInfo.Capture(e);
                }
                finally
                {
                    App.UseEdition("");
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            lock (one)
            {
                t.Start();
                t.Join();
            }
            wrong?.Throw();
        }

        static void Until(Func<bool> done, string what)
        {
            for (int i = 0; i < 400; i++)
            {
                if (done())
                    return;
                SelfTest.Wait(25);
            }
            throw new ShouldAssertException(what + " did not happen in 10 s");
        }

        static Settings Service() =>
            new Settings
            {
                Mode = AppMode.ThisPc,
                UiLanguage = "en",
                TargetLanguage = "ko",
                CheckForUpdates = false,
                Speech = new ServiceChoice { Provider = "custom", BaseUrl = "http://127.0.0.1:9/v1" },
                Translation = new ServiceChoice { Provider = "custom", BaseUrl = "http://127.0.0.1:9/v1" },
            };

        sealed class Folder : IDisposable
        {
            public readonly string Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "DeskCaption tests",
                Guid.NewGuid().ToString("N")
            );

            public Folder() => Directory.CreateDirectory(Path);

            public string this[string name] => System.IO.Path.Combine(Path, name);

            public void Dispose() => Directory.Delete(Path, true);

            /// What a download that was stopped leaves.
            public string PartOfAModel(string home)
            {
                string file = System.IO.Path.Combine(
                    this[home],
                    "models",
                    "speech-nano",
                    new Backend(new Settings(), "2.0.0").Catalog.Require("speech-nano").Files[0].Name + ".part"
                );
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file));
                File.WriteAllText(file, "the first bytes");
                return file;
            }

            public List<string> Files(string home)
            {
                try
                {
                    return Directory.GetFiles(this[home], "*", SearchOption.AllDirectories).ToList();
                }
                catch (DirectoryNotFoundException)
                {
                    return new List<string>();
                }
                catch (UnauthorizedAccessException)
                {
                    return new List<string>(); // what Windows says about a folder that is just being deleted
                }
            }
        }

        // ---------------- the caption window ----------------

        [Theory]
        [InlineData(30, 5, true)]
        [InlineData(700, 5, true)]
        [InlineData(700, 5, false)]
        [InlineData(700, 150, true)]
        [InlineData(700, 150, false)]
        public void The_sentences_being_read_stay_on_screen_when_all_are_laid_out_again(int count, int back, bool on) =>
            OnWindowThread(() =>
            {
                var s = Service();
                s.Translate = on;
                using (var backend = new Backend(s, "2.0.0"))
                {
                    var script = new SelfTest.Script();
                    using (var f = new CaptionForm(backend, s, null) { SourceForTest = () => script, KeepFrame = true })
                    {
                        f.Show();
                        SelfTest.Wait(100);
                        f.SizeForTest(96, 900, 400);
                        for (int i = 1; i <= count; i++)
                        {
                            script.Say(CaptionEvent.Final(i, $"Sentence number {i} of the meeting.", "en"));
                            script.Say(CaptionEvent.Translation(new[] { i }, i + "번째 문장입니다.", false, i));
                        }
                        Until(() => f.OnScreenForTest.Contains(count), "the last sentence");
                        f.WheelForTest(back);
                        int lowest = f.LowestForTest;
                        lowest.ShouldBeLessThan(count);
                        void Stays(string after)
                        {
                            SelfTest.Wait(900);
                            f.LowestForTest.ShouldBe(lowest, after);
                            f.OnScreenForTest.ShouldContain(lowest);
                        } // the others are wrapped meanwhile
                        f.KeyForTest(Keys.Control | Keys.T);
                        Stays("translation switched");
                        f.KeyForTest(Keys.Control | Keys.T);
                        Stays("switched back");
                        f.SizeForTest(96, 260, 400);
                        Stays("a narrow window");
                        f.SizeForTest(144, 900, 400);
                        Stays("another scaling");
                        script.Say(CaptionEvent.Final(count + 1, "A new sentence.", "en"));
                        Stays("a new sentence");
                        f.KeyForTest(Keys.End);
                        f.OnScreenForTest.Max().ShouldBe(count + 1);
                        f.CloseForTest();
                    }
                }
            });

        /// Sound that is there although the PC says that it is muted.
        sealed class MutedSpeech : IAudioSource
        {
            readonly WaveFileSource speech = new WaveFileSource(Sample.Speech, 4, loop: true);
            public event Action<short[]> Frame
            {
                add { speech.Frame += value; }
                remove { speech.Frame -= value; }
            }
            public event Action<AudioProblem> ProblemChanged;

            public void Start()
            {
                speech.Start();
                ProblemChanged?.Invoke(AudioProblem.Muted);
            }

            public void Stop() => speech.Stop();

            public void Dispose() => speech.Dispose();
        }

        /// The Korean edition on an English Windows: some of these letters are missing in the character set of every Windows.
        [Fact]
        public void A_shortcut_can_have_a_name_in_any_language() =>
            OnWindowThread(() =>
            {
                using (var folder = new Folder())
                {
                    string name = "모두의 자막 é 字幕 субтитры.lnk";
                    Directory.CreateDirectory(folder.Path);
                    Installer.Shortcut(Path.Combine(folder.Path, name));
                    Directory.GetFiles(folder.Path).Select(Path.GetFileName).ShouldBe(new[] { name });
                    dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                    string target = shell.NameSpace(folder.Path).ParseName(name).GetLink.Path;
                    target.ShouldBe(Platform.AppPaths.InstalledExe, StringCompareShould.IgnoreCase);
                }
            });

        [Theory]
        [InlineData("en", true, "DeskCaption", "DeskCaption-Personal-en.exe")]
        [InlineData("ko", false, "모두의 자막", "DeskCaption-Personal-ko.exe")]
        public void Each_download_speaks_its_language_and_is_updated_by_the_same_download(
            string edition,
            bool english,
            string name,
            string file
        ) =>
            OnWindowThread(() =>
            {
                App.UseEdition(edition);
                T.Language = "";
                T.IsEnglish.ShouldBe(english);
                T.AppName.ShouldBe(name);
                App.ReleaseFile.ShouldBe(file);
                if (edition == "ko")
                    new Settings().TargetLanguage.ShouldBe("ko"); // whatever the language of Windows is
                T.Language = english ? "ko" : "en"; // chosen in the settings
                T.IsEnglish.ShouldBe(!english);
                App.ReleaseFile.ShouldBe(file);
            });

        [Fact]
        public void The_language_stays_when_the_team_server_brings_the_other_download() =>
            OnWindowThread(() =>
            {
                var s = new Settings();
                App.UseEdition("en");
                App.KeepLanguage(s);
                App.UseEdition("ko"); // after the update
                App.KeepLanguage(s);
                T.Language = s.UiLanguage;
                T.IsEnglish.ShouldBeTrue();

                var free = new Settings();
                App.UseEdition(""); // a build for everybody goes with Windows
                App.KeepLanguage(free);
                free.UiLanguage.ShouldBe("");
            });

        [Fact]
        public void The_end_of_captions_is_explained_also_on_a_muted_PC() =>
            OnWindowThread(() =>
            {
                using (var go = new ManualResetEventSlim())
                using (
                    var service = Sample.Service(r =>
                    {
                        go.Wait(10_000);
                        return FakeService.Reply.Json(
                            "{\"error\":{\"message\":\"Incorrect API key provided\",\"code\":\"invalid_api_key\"}}",
                            401
                        );
                    })
                )
                {
                    var s = Service();
                    s.Speech = new ServiceChoice
                    {
                        Provider = "custom",
                        BaseUrl = service.Url + "/v1",
                        Model = "test-speech",
                    };
                    using (var backend = new Backend(s, "2.0.0"))
                    using (var f = new CaptionForm(backend, s, _ => new MutedSpeech()) { KeepFrame = true })
                    {
                        f.Show();
                        Until(() => f.StatusForTest.StartsWith("This PC is muted"), "the first note");
                        go.Set();
                        Until(() => f.StatusForTest.StartsWith("The service did not accept this API key"), "the cause");
                        f.CloseForTest();
                    }
                }
            });

        [Fact]
        public void A_move_that_ends_while_the_window_closes_is_remembered() =>
            OnWindowThread(() =>
            {
                using (var folder = new Folder())
                {
                    folder.PartOfAModel("before");
                    var s = Service();
                    s.ModelHome = folder["before"];
                    using (var backend = new Backend(s, "2.0.0"))
                    using (var f = new CaptionForm(backend, s, null) { SourceForTest = () => new SelfTest.Script(), KeepFrame = true })
                    {
                        f.Show();
                        SelfTest.Wait(50);
                        var move = f.MoveModels(folder["after"]);
                        SpinWait
                            .SpinUntil(() => folder.Files("after").Count == 1 && folder.Files("before").Count == 0, 10_000)
                            .ShouldBeTrue();
                        move.IsCompleted.ShouldBeFalse(); // this thread has not heard of it yet
                        f.CloseForTest();
                        Settings.Load(Platform.AppPaths.SettingsFile).ModelHome.ShouldBe(folder["after"]);
                    }
                }
            });

        // ---------------- keyboard ----------------

        [Fact]
        public void The_caption_window_can_be_used_without_a_mouse() =>
            OnWindowThread(() =>
            {
                var s = Service();
                s.Translate = true;
                using (var backend = new Backend(s, "2.0.0"))
                {
                    var script = new SelfTest.Script();
                    using (var f = new CaptionForm(backend, s, null) { SourceForTest = () => script, KeepFrame = true })
                    {
                        f.Show();
                        SelfTest.Wait(100);
                        f.SizeForTest(96, 900, 400);
                        for (int i = 1; i <= 60; i++)
                            script.Say(CaptionEvent.Final(i, $"Sentence number {i} of the meeting.", "en"));
                        Until(() => f.OnScreenForTest.Contains(60), "the last sentence");

                        f.KeyForTest(Keys.Control | Keys.T);
                        s.Translate.ShouldBeFalse();
                        var size = s.FontSize;
                        f.KeyForTest(Keys.Control | Keys.Oemplus);
                        s.FontSize.ShouldBe(size + 1);
                        f.KeyForTest(Keys.Control | Keys.OemMinus);
                        s.FontSize.ShouldBe(size);
                        f.KeyForTest(Keys.Home);
                        f.OnScreenForTest.ShouldContain(1);
                        f.KeyForTest(Keys.PageDown);
                        f.LowestForTest.ShouldBeInRange(5, 59);
                        f.KeyForTest(Keys.PageUp);
                        f.OnScreenForTest.ShouldContain(1);
                        f.KeyForTest(Keys.End);
                        f.OnScreenForTest.ShouldContain(60);
                        for (int i = 0; i < 30; i++)
                            f.KeyForTest(Keys.Up);
                        int up = f.LowestForTest;
                        up.ShouldBeLessThan(60);
                        for (int i = 0; i < 9; i++)
                            f.KeyForTest(Keys.Down);
                        f.LowestForTest.ShouldBeGreaterThan(up);
                        var before = f.Bounds;
                        f.KeyForTest(Keys.Control | Keys.Shift | Keys.Left);
                        f.Width.ShouldBeLessThan(before.Width);
                        f.KeyForTest(Keys.Control | Keys.Down);
                        f.Top.ShouldBeGreaterThan(before.Top);

                        // Tab reaches everything that a click reaches, and comes back to the first
                        var reached = new List<string>();
                        do
                        {
                            f.KeyForTest(Keys.Tab);
                            reached.Add(f.FocusForTest);
                        } while (reached.Count < 50 && (reached.Count == 1 || f.FocusForTest != reached[0]));
                        reached.Skip(1).ShouldBe(f.ButtonsForTest.Skip(1).Concat(f.ButtonsForTest.Take(1)));
                        f.KeyForTest(Keys.Shift | Keys.Tab);
                        f.FocusForTest.ShouldBe(f.ButtonsForTest.Last());

                        bool paused = f.PausedForTest;
                        f.KeyForTest(Keys.Escape); // no button has the focus now
                        f.KeyForTest(Keys.Space);
                        f.PausedForTest.ShouldBe(!paused);
                        f.KeyForTest(Keys.Space);
                        f.PausedForTest.ShouldBe(paused);
                        f.CloseForTest();
                    }
                }
            });

        [Fact]
        public void Setup_and_settings_can_be_used_without_a_mouse() =>
            OnWindowThread(() =>
            {
                var s = new Settings { UiLanguage = "en", TargetLanguage = "ko" };
                using (var backend = new Backend(s, "2.0.0"))
                {
                    var setup = Setup(backend, s);
                    foreach (var step in new[] { SetupStep.Where, SetupStep.Models, SetupStep.Key, SetupStep.Team })
                    {
                        setup.Go(step);
                        IsReachedWithTheKeyboard(setup, "setup, " + step).ShouldBeGreaterThan(2);
                    }
                    setup.Close();
                    var used = Service();
                    var settings = new SettingsWindow(backend, () => used, _ => { }, new SettingsActions())
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -20000,
                        Top = -20000,
                        ShowInTaskbar = false,
                        ShowActivated = false,
                    };
                    settings.Show();
                    foreach (var page in SettingsWindow.Pages)
                    {
                        settings.GoTo(page);
                        IsReachedWithTheKeyboard(settings, "settings, " + page).ShouldBeGreaterThan(2);
                    }
                    settings.CloseNow();
                }
            });

        /// Goes through the window with Tab until it is back at the first place. Everything that can be operated has to be on the way;
        /// of a group of choices one is enough, because the arrows lead to the others. Returns how many there are.
        static int IsReachedWithTheKeyboard(Window w, string where)
        {
            w.UpdateLayout();
            SelfTest.Wait(50);
            var wanted = All(w)
                .Where(e =>
                    e.IsVisible
                    && e.IsEnabled
                    && e.TemplatedParent == null
                    && (e is ButtonBase || e is Selector || e is TextBoxBase || e is PasswordBox || e is Slider)
                )
                .ToList();
            var reached = new List<DependencyObject>();
            w.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            while (Keyboard.FocusedElement is DependencyObject at && !reached.Contains(at))
            {
                reached.Add(at);
                var next = new TraversalRequest(FocusNavigationDirection.Next);
                if (at is UIElement u)
                    u.MoveFocus(next);
                else
                    ((ContentElement)at).MoveFocus(next);
            }
            bool Is(FrameworkElement e) => reached.Any(r => r == e || r is Visual v && e.IsAncestorOf(v));
            var missed = wanted.Where(e =>
                !Is(e) && !(e is RadioButton && wanted.Any(o => o is RadioButton && o.Parent == e.Parent && Is(o)))
            );
            missed
                .Select(e => $"{e.GetType().Name} {AutomationProperties.GetAutomationId(e)} {AutomationProperties.GetName(e)}")
                .ShouldBeEmpty(where);
            return wanted.Count;
        }

        // ---------------- setup ----------------

        static IEnumerable<FrameworkElement> All(DependencyObject at)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++)
            {
                var c = VisualTreeHelper.GetChild(at, i);
                if (c is FrameworkElement e)
                    yield return e;
                foreach (var x in All(c))
                    yield return x;
            }
        }

        static FrameworkElement Find(Window w, string id)
        {
            w.UpdateLayout();
            return All(w).FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);
        }

        static string Said(Window w, string id) => ((TextBlock)Find(w, id)).Text;

        static void Press(Window w, string id) =>
            Find(w, id).ShouldBeOfType<Button>().RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

        static SetupWindow Setup(Backend backend, Settings s)
        {
            var w = new SetupWindow(backend, s, null)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
                ShowInTaskbar = false,
                ShowActivated = false,
            };
            w.Show();
            return w;
        }

        [Fact]
        public void Setup_that_goes_on_remembers_that_translation_was_not_wanted() =>
            OnWindowThread(() =>
            {
                foreach (bool wanted in new[] { true, false })
                {
                    var s = new Settings
                    {
                        UiLanguage = "en",
                        TargetLanguage = "ko",
                        SetupStep = "download",
                        Translate = wanted,
                    }; // without a model: the download page leads to the choice
                    using (var backend = new Backend(s, "2.0.0"))
                    {
                        var w = Setup(backend, s);
                        w.Go(SetupStep.Models);
                        ((System.Windows.Controls.CheckBox)Find(w, "translateToo")).IsChecked.ShouldBe(wanted);
                        w.Close();
                    }
                }
            });

        [Fact]
        public void Pages_about_model_files_are_locked_while_these_are_copied() =>
            OnWindowThread(() =>
            {
                using (var folder = new Folder())
                {
                    var s = new Settings
                    {
                        UiLanguage = "en",
                        TargetLanguage = "ko",
                        ModelHome = folder["here"],
                    };
                    using (var backend = new Backend(s, "2.0.0"))
                    {
                        var w = Setup(backend, s);
                        w.Go(SetupStep.Models);
                        var copied = new TaskCompletionSource<bool>();
                        var work = w.WithFiles("Copying", () => copied.Task);
                        void Locked()
                        {
                            Find(w, "next").IsEnabled.ShouldBeFalse();
                            Find(w, "translateToo").IsEnabled.ShouldBeFalse();
                            Find(w, "back").IsEnabled.ShouldBeTrue();
                            Said(w, "problem").ShouldBe("Copying");
                        }
                        Locked();
                        w.Go(SetupStep.Models); // as after another language of the app
                        Locked();
                        Press(w, "back");
                        Find(w, "whereApi").IsEnabled.ShouldBeTrue();
                        Press(w, "next");
                        Locked();
                        copied.SetResult(true);
                        Until(() => work.IsCompleted, "the end");
                        work.Result.ShouldBeNull();
                        w.Go(SetupStep.Models);
                        Find(w, "translateToo").IsEnabled.ShouldBeTrue();
                        Said(w, "problem").ShouldNotBe("Copying");
                        w.Close();
                    }
                }
            });

        [Fact]
        public void Another_folder_in_setup_takes_along_what_was_downloaded() =>
            OnWindowThread(() =>
            {
                using (var folder = new Folder())
                {
                    string part = folder.PartOfAModel("before"),
                        after = Path.Combine(folder["after"], "DeskCaption"); // never loose among somebody's files
                    var s = new Settings
                    {
                        UiLanguage = "en",
                        TargetLanguage = "ko",
                        ModelHome = folder["before"],
                    };
                    using (var backend = new Backend(s, "2.0.0"))
                    {
                        var w = Setup(backend, s);
                        w.Go(SetupStep.Models);
                        var change = w.ChangeFolder(folder["after"]);
                        Until(() => change.IsCompleted, "the move");
                        change.GetAwaiter().GetResult();
                        folder.Files("before").ShouldBeEmpty();
                        folder.Files("after").Select(Path.GetFileName).ShouldBe(new[] { Path.GetFileName(part) });
                        backend.Store.Home.ShouldBe(after);
                        Find(w, "translateToo").IsEnabled.ShouldBeTrue();
                        w.Close(); // setup is given up; the files are there all the same
                        Settings.Load(Platform.AppPaths.SettingsFile).ModelHome.ShouldBe(after);
                        backend.Store.Home.ShouldBe(after);
                    }
                }
            });

        [Fact]
        public void A_move_in_setup_that_ends_while_the_window_closes_is_remembered() =>
            OnWindowThread(() =>
            {
                using (var folder = new Folder())
                {
                    folder.PartOfAModel("before");
                    var s = new Settings
                    {
                        UiLanguage = "en",
                        TargetLanguage = "ko",
                        ModelHome = folder["before"],
                    };
                    using (var backend = new Backend(s, "2.0.0"))
                    {
                        var w = Setup(backend, s);
                        w.Go(SetupStep.Models);
                        var change = w.ChangeFolder(folder["after"]);
                        SpinWait
                            .SpinUntil(() => folder.Files("after").Count == 1 && folder.Files("before").Count == 0, 10_000)
                            .ShouldBeTrue();
                        change.IsCompleted.ShouldBeFalse();
                        w.Close();
                        Settings.Load(Platform.AppPaths.SettingsFile).ModelHome.ShouldBe(Path.Combine(folder["after"], "DeskCaption"));
                    }
                }
            });

        [Fact]
        public void Models_in_use_are_not_left_behind_by_a_second_setup() =>
            OnWindowThread(() =>
            {
                using (var folder = new Folder())
                {
                    folder.PartOfAModel("here");
                    var s = Service();
                    s.ModelHome = folder["here"];
                    using (var backend = new Backend(s, "2.0.0"))
                    {
                        var w = Setup(backend, s);
                        w.Go(SetupStep.Models);
                        Find(w, "changeFolder").ShouldBeNull(); // the settings move them
                        Directory.Delete(folder["here"], true);
                        w.Go(SetupStep.Models);
                        Find(w, "changeFolder").ShouldNotBeNull();
                        w.Close();
                    }
                }
            });
    }
}
