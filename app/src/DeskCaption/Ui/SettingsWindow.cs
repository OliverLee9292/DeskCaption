using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DeskCaption.Audio;
using DeskCaption.Config;
using DeskCaption.Engine;
using DeskCaption.Local;
using DeskCaption.Models;
using DeskCaption.Platform;
using DeskCaption.Services;
using DeskCaption.Speech;

namespace DeskCaption.Ui
{
    /// What the settings window asks the caption window to do.
    sealed class SettingsActions
    {
        public Action RunSetup,
            ResetWindow,
            ResetAll;

        /// Starts captions again when an error had ended them.
        public Action TryAgain;
        public Func<bool> Stopped; // by an error

        /// Loads the models again, on the device a new test has found.
        public Action RestartCaptions;

        /// Hide or show the caption window for screen sharing; false when Windows refuses.
        public Func<bool, bool> HideFromCapture;

        /// Moves the model files to a folder and uses it from then on. Null when done, else what went wrong.
        public Func<string, Task<string>> MoveModels;

        /// The move that runs now, also when it was started from a window that has been closed since; null = none.
        public Func<Task<string>> Moving;
        public Func<int> MovePercent;
        public Action CancelMove;
        public Action<string> Announce;
    }

    /// Settings: pages on the left, changes apply at once. Only "Speech and translation" has an Apply button, because a change
    /// there may need a key, a check or a download, and restarts the captions.
    sealed class SettingsWindow : Shell
    {
        readonly Backend backend;
        readonly Func<Settings> current;
        readonly Action<Settings> apply;
        readonly SettingsActions actions;
        readonly CancellationTokenSource closed = new CancellationTokenSource();
        readonly ListBox nav = new ListBox
        {
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Width = 178,
            Margin = new Thickness(14, 18, 0, 14),
        };
        readonly StackPanel page = new StackPanel { Margin = new Thickness(26, 20, 30, 26) };
        readonly ScrollViewer scroller;
        readonly TextBlock engineStatus = Live("engineStatus"); // below the page, always in sight
        readonly Button applyButton;
        readonly DockPanel footer = new DockPanel { Margin = new Thickness(26, 12, 30, 16), Visibility = Visibility.Collapsed };
        readonly DispatcherTimer meter = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        internal static readonly string[] Pages = { "general", "captions", "sound", "engine", "about" };
        string shown;

        public SettingsWindow(Backend backend, Func<Settings> current, Action<Settings> apply, SettingsActions actions)
            : base(T.Settings, 800, 620)
        {
            this.backend = backend;
            this.current = current;
            this.apply = apply;
            this.actions = actions;
            scroller = new ScrollViewer
            {
                Content = page,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Focusable = false,
            };
            applyButton = Button(T.Apply, "apply", () => { }, "Primary");
            applyButton.Margin = new Thickness(16, 0, 0, 0);
            applyButton.VerticalAlignment = VerticalAlignment.Center;
            applyButton.Click += async (s, e) => await ApplyEngine();
            engineStatus.Margin = new Thickness(0);
            engineStatus.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(applyButton, Dock.Right);
            footer.Children.Add(applyButton);
            footer.Children.Add(engineStatus);
            var root = new DockPanel();
            DockPanel.SetDock(nav, Dock.Left);
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(nav);
            root.Children.Add(footer);
            root.Children.Add(scroller);
            Content = root;
            AutomationProperties.SetAutomationId(nav, "pages");
            nav.SelectionChanged += (s, e) =>
            {
                if (!(nav.SelectedItem is ListBoxItem i) || (string)i.Tag == shown && shown == "engine")
                    return;
                if (DraftDropped())
                    Show((string)i.Tag);
                else
                    Dispatcher.BeginInvoke(new Action(() => GoTo("engine"))); // back to what is not applied
            };
            FillNav("general");
            KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                    Close();
            };
            Closed += (s, e) =>
            {
                closed.Cancel();
                meter.Stop();
            };
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            base.OnClosing(e);
            if (!e.Cancel && !closing)
                e.Cancel = !DraftDropped();
        }

        /// The app ends: no questions.
        public void CloseNow()
        {
            closing = true;
            Close();
        }

        bool closing;

        /// False when there are changes that are not applied and the user wants to go back to them.
        bool DraftDropped()
        {
            if (shown != "engine" || draft == null || !DraftChanged)
                return true;
            var answer = asked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool drop = Ask(T.DropDraft);
            if (drop)
            {
                draft = null;
                typed.Clear();
            }
            asked = null;
            answer.SetResult(drop);
            return drop;
        }

        TaskCompletionSource<bool> asked; // the question is open; a check that ends meanwhile applies nothing before the answer

        void FillNav(string select)
        {
            nav.Items.Clear();
            Title = T.Settings;
            AutomationProperties.SetName(nav, T.Settings);
            foreach (
                var (id, name) in Pages.Zip(new[] { T.PageGeneral, T.PageCaptions, T.PageSound, T.PageEngine, T.PageAbout }, (a, b) =>
                    (a, b)
                )
            )
            {
                var i = new ListBoxItem { Content = Text(name), Tag = id };
                i.SetResourceReference(StyleProperty, "Nav");
                AutomationProperties.SetAutomationId(i, "page_" + id);
                AutomationProperties.SetName(i, name);
                nav.Items.Add(i);
            }
            GoTo(select);
        }

        public void GoTo(string id)
        {
            nav.SelectedIndex = Math.Max(0, Array.IndexOf(Pages, id));
        }

        void Show(string id)
        {
            bool same = shown == id;
            double at = scroller.VerticalOffset;
            shown = id;
            meter.Stop();
            page.IsEnabled = true;
            page.Children.Clear();
            footer.Visibility = id == "engine" ? Visibility.Visible : Visibility.Collapsed;
            switch (id)
            {
                case "general":
                    General();
                    break;
                case "captions":
                    Captions();
                    break;
                case "sound":
                    Sound();
                    break;
                case "engine":
                    if (!same)
                    {
                        draft = null;
                        typed.Clear();
                        Say(engineStatus, null);
                    }
                    Engine();
                    break;
                case "about":
                    About();
                    break;
            }
            if (same)
                scroller.ScrollToVerticalOffset(at);
            else
                scroller.ScrollToTop();
        }

        void Change(Action<Settings> edit)
        {
            var next = current().Clone();
            edit(next);
            apply(next);
        }

        void Head(string title) => page.Children.Add(Text(title, "Title", "title", new Thickness(0, 0, 0, 14)));

        void Heading(string text) => page.Children.Add(Text(text, "Heading"));

        void Soft(string text, string id = null, double left = 0) =>
            page.Children.Add(Text(text, "Soft", id, new Thickness(left, 2, 0, 6)));

        void Line(params UIElement[] items)
        {
            foreach (var i in items)
                page.Children.Add(i);
        }

        static T1 Gap<T1>(T1 e, double top = 6)
            where T1 : FrameworkElement
        {
            e.Margin = new Thickness(e.Margin.Left, top, 0, 0);
            return e;
        }

        // ---------------- general ----------------

        void General()
        {
            var s = current();
            Head(T.PageGeneral);
            Line(
                Row(
                    T.AppLanguage,
                    Combo(
                        "uiLanguage",
                        T.AppLanguage,
                        new[] { Item("ko", "한국어"), Item("en", "English") },
                        T.IsEnglish ? "en" : "ko",
                        x =>
                        {
                            Change(n => n.UiLanguage = x);
                            KeepFocus(() => FillNav("general"));
                        }
                    )
                )
            );
            if (!Installer.Portable)
                Line(
                    Gap(Check(T.StartWithWindows, "startWithWindows", s.StartWithWindows, on => Change(n => n.StartWithWindows = on)), 14)
                );
            var refused = Live("hideFailed");
            CheckBox hide = null;
            bool undoing = false;
            hide = Check(T.HideFromCapture, "hideFromCapture", s.HideFromCapture, on =>
            {
                if (undoing)
                    return;
                bool ok = actions.HideFromCapture(on);
                if (ok)
                    Change(n => n.HideFromCapture = on);
                else
                {
                    undoing = true;
                    hide.IsChecked = false;
                    undoing = false;
                } // the warning stays
                Say(refused, ok ? null : T.HideFromCaptureFailed, "Bad");
            });
            Line(Gap(hide));
            Soft(T.HideFromCaptureNote, null, 28);
            Line(refused);
            Heading(T.CheckUpdates);
            string source = Updates.Source(s, App.Repository);
            if (string.IsNullOrEmpty(source))
            {
                Soft(T.NoUpdates);
                return;
            }
            Line(Check(T.CheckUpdates, "checkUpdates", s.CheckForUpdates, on => Change(n => n.CheckForUpdates = on)));
            Soft(T.CheckUpdatesNote(source, s.Mode == AppMode.Team), null, 28);
        }

        // ---------------- captions ----------------

        void Captions()
        {
            var s = current();
            Head(T.PageCaptions);
            var original = new TextBlock
            {
                Text = T.PreviewText,
                Foreground = Brushes.White,
                TextWrapping = TextWrapping.Wrap,
            };
            var translated = new TextBlock { Text = T.PreviewTranslation, TextWrapping = TextWrapping.Wrap };
            var glass = new Border
            {
                Child = Stack(original, translated),
                Padding = new Thickness(18, 14, 18, 14),
                CornerRadius = new CornerRadius(6),
                MinHeight = 96,
            };
            var behind = new Border
            {
                Child = glass,
                CornerRadius = new CornerRadius(6),
                Background = new LinearGradientBrush(Color.FromRgb(0xE8, 0xEC, 0xF2), Color.FromRgb(0x9F, 0xB4, 0xCF), 30),
                Margin = new Thickness(0, 0, 0, 14),
            };
            AutomationProperties.SetName(behind, T.Preview);
            void Preview()
            {
                var x = current();
                // the colours of the caption window
                glass.Background = new SolidColorBrush(Color.FromArgb((byte)(x.Opacity * 2.55), 24, 24, 24));
                original.FontSize = translated.FontSize = x.FontSize * 96 / 72;
                translated.Foreground = x.Opacity < 80 ? Brushes.White : new SolidColorBrush(Color.FromRgb(190, 190, 190));
                translated.Visibility = x.Translate ? Visibility.Visible : Visibility.Collapsed;
            }
            Line(behind);
            Line(
                Row(
                    T.TextSize,
                    Number(
                        "textSize",
                        T.TextSize,
                        Settings.MinFont,
                        Settings.MaxFont,
                        s.FontSize,
                        v => v + " pt",
                        v =>
                        {
                            Change(n => n.FontSize = v);
                            Preview();
                        }
                    )
                )
            );
            Line(
                Row(
                    T.OpacityName,
                    Number(
                        "opacity",
                        T.OpacityName,
                        Settings.MinOpacity,
                        100,
                        s.Opacity,
                        v => v + "%",
                        v =>
                        {
                            Change(n => n.Opacity = v);
                            Preview();
                        },
                        5
                    )
                )
            );
            if (backend.TranslationReady(s))
                Line(Gap(Check(T.ShowTranslation, "showTranslation", s.Translate, on =>
                        {
                            Change(n => n.Translate = on);
                            Preview();
                        })));
            Line(Gap(Button(T.ResetWindow, "resetWindow", actions.ResetWindow, "Link"), 4));

            Heading(T.Saving);
            var folder = Input(
                "saveFolder",
                T.SaveTo,
                s.SaveFolder.Length > 0 ? s.SaveFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                null
            );
            folder.IsReadOnly = true;
            var synced = Live("saveFolderSynced");
            void Synced() => Say(synced, Store.IsSynced(folder.Text) ? T.SavedIsSynced : null);
            var change = Button(T.Change, "changeSaveFolder", () =>
            {
                if (FolderPicker.Pick(this, folder.Text) is string f)
                {
                    Change(n => n.SaveFolder = f);
                    folder.Text = f;
                    Synced();
                }
            });
            AutomationProperties.SetName(change, T.SaveTo + ": " + T.Change);
            Line(Row(T.SaveTo, folder, change), synced);
            Synced();
            Line(
                Row(
                    T.Format,
                    Combo(
                        "saveFormat",
                        T.Format,
                        new[] { Item("txt", T.FormatTxt), Item("srt", T.FormatSrt), Item("md", T.FormatMd) },
                        s.SaveFormat,
                        x => Change(n => n.SaveFormat = x)
                    )
                )
            );
            Line(Gap(Check(T.AskToSave, "askToSave", s.AskToSave, on => Change(n => n.AskToSave = on))));
            Preview();
        }

        static FrameworkElement Number(
            string id,
            string name,
            int min,
            int max,
            double value,
            Func<int, string> label,
            Action<int> changed,
            int tick = 1
        )
        {
            var text = Text(label((int)Math.Round(value)));
            text.Width = 52;
            text.TextAlignment = TextAlignment.Right;
            text.VerticalAlignment = VerticalAlignment.Center;
            var slider = new Slider
            {
                Minimum = min,
                Maximum = max,
                Value = value,
                SmallChange = tick,
                LargeChange = tick * 2,
                TickFrequency = tick,
                IsSnapToTickEnabled = true,
            };
            AutomationProperties.SetAutomationId(slider, id);
            AutomationProperties.SetName(slider, name);
            slider.ValueChanged += (s, e) =>
            {
                int v = (int)Math.Round(slider.Value);
                text.Text = label(v);
                changed(v);
            };
            var p = new DockPanel();
            DockPanel.SetDock(text, Dock.Right);
            p.Children.Add(text);
            p.Children.Add(slider);
            return p;
        }

        // ---------------- sound ----------------

        void Sound()
        {
            var s = current();
            Head(T.PageSound);
            var devices = new List<Choice> { Item("", T.SoundAuto) };
            try
            {
                devices.AddRange(LoopbackSource.Speakers().Select(d => Item(d.Key, d.Value)));
            }
            catch (Exception e)
            {
                Log.Write("speakers: " + e.Message);
            }
            KeepChoice(devices, s.SoundDevice, "");
            Line(Row(T.SoundFrom, Combo("soundDevice", T.SoundFrom, devices, s.SoundDevice, x => Change(n => n.SoundDevice = x))));
            var level = new ProgressBar { Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(level, "soundLevel");
            AutomationProperties.SetName(level, T.SoundLevel);
            Line(Row(T.SoundLevel, level));
            Line(Gap(Button(T.OpenSoundSettings, "openSound", () => CaptionForm.Open("ms-settings:sound"), "Link")));
            Soft(T.SoundNote);
            meter.Tag = level;
            meter.Tick -= Measure;
            meter.Tick += Measure;
            meter.Start();
        }

        /// A device that was chosen and is not connected now is shown as such; the first entry would hide that it is still chosen.
        static void KeepChoice(List<Choice> list, string chosen, string name)
        {
            if (chosen.Length > 0 && list.All(i => i.Key != chosen))
                list.Add(Item(chosen, T.NotFound(name)));
        }

        async void Measure(object sender, EventArgs e)
        {
            if (!(meter.Tag is ProgressBar bar) || measuring)
                return;
            measuring = true;
            string device = current().SoundDevice;
            float v = await Task.Run(() =>
            {
                try
                {
                    return LoopbackSource.Level(device);
                }
                catch (Exception)
                {
                    return 0f;
                }
            }); // a driver may take its time
            measuring = false;
            bar.Value = Math.Sqrt(Math.Max(0, v)); // quiet speech stays visible
        }

        bool measuring;

        // ---------------- speech and translation ----------------

        Settings draft; // what is being chosen; null = nothing yet
        CancellationTokenSource test;
        bool moving;

        bool DraftChanged
        {
            get
            {
                Settings d = draft,
                    s = current();
                return Differs(d, s, x => x.Speech)
                    || Differs(d, s, x => x.Translation)
                    || d.SpokenLanguage != s.SpokenLanguage
                    || d.LiveTextWithApi != s.LiveTextWithApi
                    || d.Device != s.Device
                    || typed.Any(k => (k.Key == d.Speech || k.Key == d.Translation) && k.Value != s.KeyFor(Providers.KeyName(k.Key)));
            }
        }

        /// Without a change it is a second try, when an error had ended the captions.
        bool CanApply => !moving && (DraftChanged || actions.Stopped?.Invoke() == true);

        /// After every change of the draft.
        void Touch()
        {
            Say(engineStatus, null);
            applyButton.IsEnabled = CanApply;
        }

        void Engine()
        {
            if (!moving && actions.Moving?.Invoke() is Task<string> running)
            {
                Follow(running);
                return;
            } // started from an earlier window
            var s = current();
            Head(T.PageEngine);
            string where =
                s.Mode == AppMode.Team ? T.BadgeTeam + ": " + T.ServerName(s.Team)
                : s.Speech.Provider == Providers.Local ? T.MethodLocal
                : T.ProviderName(s.Speech);
            var elsewhere = Button(T.Change, "runSetup", actions.RunSetup);
            AutomationProperties.SetName(elsewhere, T.WhereNow + ": " + T.Change);
            Line(Panel(Row(T.WhereNow, Text(where, null, "whereNow", new Thickness(0, 7, 0, 7)), elsewhere)));
            Rename(applyButton, T.Apply);
            applyButton.Visibility = s.Mode == AppMode.Team ? Visibility.Collapsed : Visibility.Visible;
            if (s.Mode == AppMode.Team)
            {
                Line(
                    Row(
                        T.TranslateInto,
                        Combo("targetLanguage", T.TranslateInto, LanguageChoices(), s.TargetLanguage, x =>
                            Change(n => n.TargetLanguage = x)
                        )
                    )
                );
                Soft(T.LeavesTeam(T.ServerName(s.Team)));
                if (HasModels)
                    ModelFiles();
                return;
            }
            if (draft == null)
                draft = s.Clone();
            var d = draft;
            keyRows.Clear();
            applyButton.IsEnabled = CanApply;

            Heading(T.Speech);
            Line(
                Row(
                    T.Method,
                    Combo("speechMethod", T.Speech + ": " + T.Method, Services(Providers.ForSpeech, false), d.Speech.Provider, x =>
                    {
                        d.Speech = new ServiceChoice
                        {
                            Provider = x,
                            Model = x == Providers.Local ? Suggestions.SpeechFor(backend.Catalog, d.SpokenLanguage).Id : "",
                        };
                        Again();
                    })
                )
            );
            if (d.Speech.Provider == Providers.Local)
                Line(Row(T.Model, LocalModels("speechModel", backend.Catalog.Speech, d.Speech)));
            else
                Line(Service(d.Speech, true));
            Line(Row(T.SpokenLanguage, Combo("spokenLanguage", T.SpokenLanguage, LanguageChoices(T.DetectLanguage), d.SpokenLanguage, x =>
                    {
                        d.SpokenLanguage = x;
                        // a model that does not know the language would write nonsense
                        if (d.Speech.Provider == Providers.Local && backend.Model(d.Speech) is Package p && !p.Understands(x))
                            d.Speech.Model = Suggestions.SpeechFor(backend.Catalog, x).Id;
                        Again();
                    })));
            if (d.Speech.Provider != Providers.Local)
            {
                Line(Gap(Check(T.LiveText, "liveText", d.LiveTextWithApi, on =>
                        {
                            d.LiveTextWithApi = on;
                            Touch();
                        })));
                Soft(T.LiveTextNote, null, 28);
            }

            Heading(T.Translation);
            Line(
                Row(
                    T.Method,
                    Combo(
                        "translationMethod",
                        T.Translation + ": " + T.Method,
                        Services(Providers.ForTranslation, true),
                        string.IsNullOrEmpty(d.Translation.Provider) ? Providers.None : d.Translation.Provider,
                        x =>
                        {
                            d.Translation = new ServiceChoice
                            {
                                Provider = x,
                                Model = x == Providers.Local ? "translate-small" : "",
                                BaseUrl = x == Providers.Custom && d.Speech.Provider == x ? d.Speech.BaseUrl : "",
                            };
                            Again();
                        }
                    )
                )
            );
            if (d.Translation.Provider == Providers.Local)
                Line(Row(T.Model, LocalModels("translationModel", backend.Catalog.Translation, d.Translation)));
            else if (d.Translation.Provider != Providers.None && !string.IsNullOrEmpty(d.Translation.Provider))
                Line(Service(d.Translation, false));
            if (d.Translation.Provider != Providers.None)
                Line(Row(T.TranslateInto, Combo("targetLanguage", T.TranslateInto, LanguageChoices(), d.TargetLanguage, x =>
                        {
                            d.TargetLanguage = x;
                            Change(n => n.TargetLanguage = x);
                        }))); // needs no check: at once

            bool local = d.Speech.Provider == Providers.Local || d.Translation.Provider == Providers.Local;
            if (local)
            {
                Heading(T.Performance);
                var run = new List<Choice> { Item("", T.RunOnAuto) };
                run.AddRange(GraphicsDevices().Select(x => Item(x, x)));
                run.Add(Item(Devices.Cpu, "CPU"));
                KeepChoice(run, d.Device, d.Device);
                var again = Button(T.TestAgain, "testAgain", Test);
                again.IsEnabled = !moving;
                Line(Row(T.RunOn, Combo("runOn", T.RunOn, run, d.Device, x =>
                        {
                            d.Device = x;
                            Touch();
                        }), again));
                var results = new CheckResults(backend.Store);
                foreach (var p in new[] { backend.Model(d.Speech), backend.Model(d.Translation) }.Where(p => p != null))
                    if (results.Get(p, backend.Catalog, backend.Hardware.Arm64) is DeviceResult r && r.Speed > 0)
                        Soft(
                            T.Measured(
                                p.Name + ", " + (r.Device == Devices.Cpu ? "CPU" : r.Device),
                                p.Kind == PackageKind.Speech ? T.TimesRealTime(1 / r.Speed) : T.CheckTranslation(r.Speed)
                            )
                        );
            }

            if (local || HasModels)
                ModelFiles();
        }

        bool HasModels => backend.HasModelFiles || backend.Store.Leftovers(backend.Catalog).Count > 0;

        void Again()
        {
            Say(engineStatus, null);
            KeepFocus(() => Show("engine"));
        }

        IEnumerable<Choice> Services(IEnumerable<Provider> list, bool none)
        {
            if (none)
                yield return Item(Providers.None, T.MethodNone);
            yield return Item(Providers.Local, T.MethodLocal);
            foreach (var p in list)
                yield return Item(
                    p.Id,
                    p.Id == Providers.Custom ? T.OtherService
                        : p.OnThisPc ? $"{p.Name} ({T.MethodLocal})"
                        : p.Name
                );
        }

        ComboBox LocalModels(string id, IEnumerable<Package> models, ServiceChoice c) =>
            Combo(
                id,
                (id == "speechModel" ? T.Speech : T.Translation) + ": " + T.Model,
                models.Select(p => Item(p.Id, $"{p.Name}, {T.Size(p.Size)}{(backend.Installed(p) ? "" : ", " + T.NotDownloaded)}")),
                c.Model,
                x =>
                {
                    c.Model = x;
                    Touch();
                }
            );

        UIElement Service(ServiceChoice c, bool speech)
        {
            var p = Providers.Get(c.Provider);
            if (p == null)
                return Text(T.Error(ErrorCodes.ModelNotFound, null), "Soft"); // settings of a later version
            string prefix = speech ? "speech" : "translation",
                job = (speech ? T.Speech : T.Translation) + ": "; // two fields of the same name are told apart by ear
            var box = new StackPanel();
            if (p.Id == Providers.Custom || p.OnThisPc)
                box.Children.Add(
                    Row(T.ServerAddress, Input(prefix + "Address", job + T.ServerAddress, c.BaseUrl.Length > 0 ? c.BaseUrl : p.BaseUrl, x =>
                        {
                            c.BaseUrl = x.Trim();
                            foreach (var k in keyRows)
                                k();
                            Touch();
                        }))
                );
            if (p.Kind != ApiKind.DeepL)
                box.Children.Add(
                    Row(
                        T.ModelName,
                        Input(
                            prefix + "ModelName",
                            job + T.ModelName,
                            c.Model.Length > 0 ? c.Model
                                : speech ? p.Speech.Model
                                : p.Chat.Model,
                            x =>
                            {
                                c.Model = x.Trim();
                                Touch();
                            }
                        )
                    )
                );
            var keyBox = new StackPanel();
            box.Children.Add(keyBox);
            string keyOf = null;
            void Key() // the one saved for this address: a key never moves to another server by itself
            {
                // one key per service: shown once when both jobs use the same
                string name =
                    p.Key != KeyUse.None && (speech || Providers.KeyName(draft.Speech) != Providers.KeyName(c)) ? Providers.KeyName(c) : "";
                if (name == keyOf || name.Length > 0 && keyOf?.Length > 0 && typed.ContainsKey(c))
                    return;
                keyOf = name;
                keyBox.Children.Clear();
                if (name.Length == 0)
                    typed.Remove(c); // it was for the address before
                else
                    keyBox.Children.Add(
                        SetupWindow.KeyRow(
                            typed.TryGetValue(c, out var t) ? t : draft.KeyFor(name),
                            x =>
                            {
                                typed[c] = x.Trim();
                                Touch();
                            },
                            p
                        )
                    );
            }
            Key();
            keyRows.Add(Key);
            if (T.ProviderNote(p.Note).Length > 0)
                box.Children.Add(Text(T.ProviderNote(p.Note), "Soft", null, new Thickness(150, 0, 0, 6)));
            return box;
        }

        // keys as typed; stored under the server's address, which may still change while typing
        readonly Dictionary<ServiceChoice, string> typed = new Dictionary<ServiceChoice, string>();
        readonly List<Action> keyRows = new List<Action>(); // shows the key that belongs to the address now

        IEnumerable<string> GraphicsDevices()
        {
            var engine = backend.Catalog.Get(backend.Hardware.Arm64 ? "llama-arm64" : "llama-x64");
            string programs = engine == null ? null : backend.Store.EngineToRun(engine);
            if (programs == null)
                return Enumerable.Empty<string>();
            try
            {
                return Devices
                    .List(Path.Combine(programs, "llama-server.exe"), backend.Hardware, Log.Write)
                    .Select(x => x.Name)
                    .Distinct()
                    .ToList();
            }
            catch (ServiceException e)
            {
                Log.Write("device list: " + e.Message);
                return Enumerable.Empty<string>();
            } // the page still works, on the processor
        }

        async Task ApplyEngine()
        {
            TextBlock status = engineStatus;
            Button button = applyButton;
            var before = current();
            var d = draft;
            if (d == null)
                return;
            foreach (var kv in typed)
                if (kv.Key == d.Speech || kv.Key == d.Translation)
                    d.Keys[Providers.KeyName(kv.Key)] = kv.Value;
            if (string.IsNullOrEmpty(d.Translation.Provider))
                d.Translation.Provider = Providers.None;
            foreach (var c in new[] { d.Speech, d.Translation })
            {
                var p = Providers.Get(c.Provider);
                if (p == null)
                    continue;
                if (p.Key == KeyUse.Required && d.KeyFor(Providers.KeyName(c)).Length == 0)
                {
                    Say(status, p.Name + ": " + T.KeyEmpty, "Bad");
                    return;
                }
                if ((p.Id == Providers.Custom || c.BaseUrl.Length > 0) && Providers.AddressProblem(c.BaseUrl) is string wrong)
                {
                    Say(status, T.Error(wrong, null), "Bad");
                    return;
                }
            }
            bool GoesOut(ServiceChoice now, ServiceChoice was) =>
                Providers.Leaves(now) && !(Providers.Leaves(was) && was.Provider == now.Provider && was.BaseUrl == now.BaseUrl);
            if (GoesOut(d.Speech, before.Speech) && !Ask(T.SwitchToApi(T.ProviderName(d.Speech))))
                return;
            if (GoesOut(d.Translation, before.Translation) && !Ask(T.TranslateWithApi(T.ProviderName(d.Translation))))
                return;
            bool speechNew = Differs(d, before, x => x.Speech),
                textNew = Differs(d, before, x => x.Translation);
            if (
                speechNew
                && backend.Model(d.Speech) is Package wanted
                && !backend.Installed(wanted)
                && !Ask(T.SpeechDownloadQuestion(T.Size(backend.Store.Remaining(wanted))))
            )
                return;
            if (
                speechNew && d.Speech.Provider != Providers.Local
                || textNew && d.Translation.Provider != Providers.Local && d.Translation.Provider != Providers.None
            )
            {
                page.IsEnabled = button.IsEnabled = false; // what is checked is what is applied
                Say(status, T.Checking);
                CheckResult r;
                try
                {
                    r = await EngineCheck.ServiceAsync(backend, d, speechNew, textNew, closed.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                if (asked != null)
                    await asked.Task;
                if (closed.IsCancellationRequested || d != draft)
                    return; // the user went to another page
                page.IsEnabled = button.IsEnabled = true;
                button.Focus();
                if (!r.Ok)
                {
                    Say(status, T.Error(r.ErrorCode, r.Detail), "Bad");
                    return;
                }
            }
            var next = current().Clone(); // only what this page is about: the caption window may have changed meanwhile
            var chosen = d.Clone();
            bool first = string.IsNullOrEmpty(before.Translation.Provider) || before.Translation.Provider == Providers.None;
            // choosing a way to translate switches it on, a new key does not
            next.Translate = d.Translation.Provider != Providers.None && (next.Translate || first);
            next.Speech = chosen.Speech;
            next.Translation = chosen.Translation;
            next.Keys = chosen.Keys;
            next.SpokenLanguage = d.SpokenLanguage;
            next.LiveTextWithApi = d.LiveTextWithApi;
            next.Device = d.Device;
            typed.Clear();
            draft = null;
            apply(next);
            actions.TryAgain?.Invoke();
            if (shown != "engine")
                return;
            Again();
            Say(status, T.Applied, "Good");
        }

        static bool Differs(Settings a, Settings b, Func<Settings, ServiceChoice> which)
        {
            ServiceChoice x = which(a),
                y = which(b);
            return x.Provider != y.Provider
                || x.Model != y.Model
                || x.BaseUrl != y.BaseUrl
                || a.KeyFor(Providers.KeyName(x)) != b.KeyFor(Providers.KeyName(y));
        }

        /// The test of the setup, again: after new drivers, another graphics card, another model.
        async void Test()
        {
            if (test != null || moving)
                return;
            test = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
            Say(engineStatus, T.Testing);
            Devices.Forget();
            var check = new LocalCheck(backend.Store, backend.Catalog, backend.Hardware, Log.Write);
            string error = null;
            bool moved = false; // a model in use belongs on another device now
            var results = new CheckResults(backend.Store);
            var target = Languages.Get(draft.TargetLanguage);
            try
            {
                foreach (
                    var p in new[] { backend.Model(draft.Speech), backend.Model(draft.Translation) }
                        .Where(p => p != null && backend.Installed(p))
                        .ToList()
                )
                {
                    var r = await Task.Run(() => check.RunAsync(p, target, test.Token));
                    if (!r.Ok)
                    {
                        error = T.Error(r.ErrorCode, r.Detail);
                        continue;
                    }
                    moved |=
                        InUse(p)
                        && current().Device.Length == 0
                        && results.Get(p, backend.Catalog, backend.Hardware.Arm64)?.Device != r.Device;
                    results.Set(p, backend.Catalog, backend.Hardware.Arm64, r);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                error = e.Message;
            }
            finally
            {
                test.Dispose();
                test = null;
            }
            if (moved)
                actions.RestartCaptions?.Invoke();
            if (shown != "engine")
                return;
            Again();
            if (error != null)
                Say(engineStatus, error, "Bad");
        }

        bool InUse(Package p)
        {
            var s = current();
            return s.Mode == AppMode.ThisPc && (backend.Model(s.Speech) == p || backend.Model(s.Translation) == p);
        }

        void ModelFiles()
        {
            Heading(T.ModelFiles);
            Soft(backend.Store.Home, "modelFolder");
            foreach (var p in backend.Catalog.Packages.Where(p => p.Kind != PackageKind.Engine && backend.Store.Remaining(p) < p.Size))
            {
                bool used = InUse(p);
                var delete = Button(T.Delete, "delete_" + p.Id, () =>
                {
                    if (!Ask(T.DeleteQuestion(p.Name)))
                        return;
                    backend.Downloads.Remove(p.Id);
                    try
                    {
                        backend.Store.Remove(p);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        MessageBox.Show(this, e.Message, T.AppName);
                    }
                    Again();
                });
                delete.IsEnabled = !used;
                if (used)
                {
                    delete.ToolTip = T.InUse;
                    ToolTipService.SetShowOnDisabled(delete, true);
                    AutomationProperties.SetHelpText(delete, T.InUse);
                }
                AutomationProperties.SetName(delete, T.Delete + " " + p.Name);
                Line(Row(p.Name, Text(T.Size(p.Size - backend.Store.Remaining(p)), "Soft", null, new Thickness(0, 9, 0, 0)), delete, 260));
            }
            var old = backend.Store.Leftovers(backend.Catalog);
            if (old.Count > 0)
                Line(
                    Button(
                        T.DeleteOld,
                        "deleteOld",
                        () =>
                        {
                            if (!Ask(T.DeleteQuestion(string.Join("\n", old.Select(Path.GetFileName)))))
                                return;
                            foreach (var f in old)
                                try
                                {
                                    Directory.Delete(f, true);
                                }
                                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                                {
                                    Log.Write(e.Message);
                                }
                            Again();
                        },
                        "Link"
                    )
                );
            if (moving)
                return;
            Line(
                Button(
                    T.ChangeFolder,
                    "changeModelFolder",
                    () =>
                    {
                        string folder = FolderPicker.Pick(this, backend.Store.Home);
                        if (folder == null)
                            return;
                        if (!string.Equals(Path.GetFileName(folder.TrimEnd('\\')), "DeskCaption", StringComparison.OrdinalIgnoreCase))
                            folder = Path.Combine(folder, "DeskCaption");
                        if (!string.Equals(folder, backend.Store.Home, StringComparison.OrdinalIgnoreCase))
                            MoveTo(folder);
                    },
                    "Link"
                )
            );
        }

        void MoveTo(string folder)
        {
            if (test != null)
                return; // it uses the files; the page says that it runs
            if (Store.IsSynced(folder) && !Ask(T.Synced))
                return;
            long size = backend.Catalog.Packages.Where(p => p.Kind != PackageKind.Engine).Sum(p => p.Size - backend.Store.Remaining(p));
            if (size > 0 && !Ask(T.MoveQuestion(T.Size(size), folder)))
                return;
            Follow(actions.MoveModels(folder));
        }

        /// Shows a move until it ends. It goes on when this window is closed, and the next window shows it again.
        async void Follow(Task<string> move)
        {
            moving = true;
            Again();
            var cancel = Button(T.Cancel, "cancelMove", actions.CancelMove);
            DockPanel.SetDock(cancel, Dock.Right);
            footer.Children.Insert(0, cancel);
            Say(engineStatus, T.MovingModels);
            var look = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            look.Tick += (s, e) =>
            {
                string text = $"{T.MovingModels} {Math.Max(0, actions.MovePercent())}%";
                if (engineStatus.Visibility == Visibility.Visible)
                    Put(engineStatus, text);
                else
                    Say(engineStatus, text); // another page was shown meanwhile
            };
            look.Start();
            string error = await move;
            look.Stop();
            moving = false;
            footer.Children.Remove(cancel);
            if (closed.IsCancellationRequested)
                return;
            if (shown == "engine")
                Again();
            Say(engineStatus, error ?? T.Applied, error == null ? "Good" : "Bad");
        }

        // ---------------- about ----------------

        void About()
        {
            var s = current();
            Head(T.PageAbout);
            Soft($"{T.AppName} {App.Version}", "version");
            if (App.Repository.Length > 0)
                Line(
                    Button(
                        "github.com/" + App.Repository,
                        "homePage",
                        () => CaptionForm.Open("https://github.com/" + App.Repository),
                        "Link"
                    )
                );
            Soft(T.LicenseNotice, "licenseNotice");
            Soft(T.AiNotice);
            Soft(T.RecordingNotice);

            Heading(T.WhatLeaves);
            Soft(Leaving(s), "whatLeaves");
            string update = Updates.Source(s, App.Repository);
            if (s.CheckForUpdates && !string.IsNullOrEmpty(update))
                Soft(T.CheckUpdatesNote(update, s.Mode == AppMode.Team));
            foreach (var p in Providers.All)
            {
                var m = backend.Usage.ThisMonth(p.Id);
                if (m.Requests > 0)
                    Soft(T.UsageThisMonth(p.Id == Providers.Custom ? T.OtherService : p.Name, m) + "\n" + T.UsageNote, "usage_" + p.Id);
            }

            Heading(T.Troubleshooting);
            var said = Live("aboutStatus");
            Line(Across(Button(T.CopyDiagnostics, "copyDiagnostics", () =>
                    {
                        try
                        {
                            Clipboard.SetText(Diagnostics.Text(s, backend));
                            Say(said, T.Copied, "Good");
                        }
                        catch (System.Runtime.InteropServices.COMException) { }
                    }), Beside(Button(T.OpenLogs, "openLogs", () => CaptionForm.Open(AppPaths.Home))), Beside(Button(T.Licenses, "licenses", () => LicenseWindow.All(this)))));
            Soft(T.CopyDiagnosticsNote);
            Line(said);
            Line(
                Gap(
                    Button(
                        T.ResetAll,
                        "resetAll",
                        () =>
                        {
                            if (Ask(T.ResetAllConfirm))
                                actions.ResetAll();
                        },
                        "Link"
                    ),
                    18
                )
            );
        }

        static Button Beside(Button b)
        {
            b.Margin = new Thickness(10, 0, 0, 0);
            return b;
        }

        /// Where sound and text go with the present settings, in words.
        internal static string Leaving(Settings s)
        {
            if (s.Mode == AppMode.Team)
                return T.LeavesTeam(T.ServerName(s.Team));
            var lines = new List<string>();
            if (Providers.Leaves(s.Speech))
                lines.Add(T.LeavesApiSpeech(T.ProviderName(s.Speech)));
            if (Providers.Leaves(s.Translation))
                lines.Add(T.LeavesApiText(T.ProviderName(s.Translation)));
            return lines.Count == 0 ? T.LeavesLocal : string.Join("\n", lines);
        }
    }

    /// Text a user can paste into a bug report: versions, hardware, choices. No captions, keys, names or addresses.
    static class Diagnostics
    {
        public static string Text(Settings s, Backend b)
        {
            var results = new CheckResults(b.Store);
            string Result(Package p) =>
                results.Get(p, b.Catalog, b.Hardware.Arm64) is DeviceResult r
                    ? $"{r.Device}, {r.Speed:0.00}{(r.Ok ? "" : ", " + r.ErrorCode)}"
                    : "not tested";
            var lines = new List<string>
            {
                $"DeskCaption {App.Version}, {Environment.OSVersion.VersionString}, .NET Framework {Environment.Version}",
                b.Hardware.ToString(),
                $"mode {s.Mode}, speech {s.Speech.Provider} {s.Speech.Model}, translation {s.Translation.Provider} {s.Translation.Model}, on {s.Translate}, spoken {(s.SpokenLanguage.Length == 0 ? "auto" : s.SpokenLanguage)}, target {s.TargetLanguage}, device {(s.Device.Length == 0 ? "auto" : s.Device)}",
            };
            lines.AddRange(
                b.Catalog.Packages.Where(b.Store.Installed)
                    .Select(p => $"{p.Id}: {p.Name}{(p.Kind == PackageKind.Engine ? "" : ", " + Result(p))}")
            );
            lines.Add("--- last log lines");
            lines.AddRange(Log.Tail(60));
            string text = Log.Mask(string.Join(Environment.NewLine, lines));
            // people paste this into public reports: no names of the user, the PC, the team server
            foreach (
                var (what, name) in new[]
                {
                    (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "%USERPROFILE%"),
                    (s.Team?.Host, "<team server>"),
                    (s.Team?.Name, "<team>"),
                    (Environment.MachineName, "<PC>"),
                    (Environment.UserName, "<user>"),
                }
            )
                if (what?.Length > 2)
                    text = Regex.Replace(
                        text,
                        Regex.Escape(what),
                        name.Replace("$", "$$"),
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
                    );
            return text;
        }
    }

    /// Licence texts that travel inside the program.
    static class LicenseWindow
    {
        sealed class Reader : Shell
        {
            public Reader(string title, string text)
                : base(title, 720, 560)
            {
                var box = Input("licenseText", title, text, null);
                box.IsReadOnly = true;
                box.TextWrapping = TextWrapping.Wrap;
                box.VerticalContentAlignment = VerticalAlignment.Top;
                box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                box.FontFamily = new FontFamily("Consolas, Malgun Gothic");
                box.FontSize = 12;
                box.Margin = new Thickness(16);
                Content = box;
                KeyDown += (s, e) =>
                {
                    if (e.Key == Key.Escape)
                        Close();
                };
            }
        }

        static void Show(Window owner, string title, string text) =>
            new Reader(title, text) { Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner }.ShowDialog();

        static string Resource(string name)
        {
            using (var r = typeof(LicenseWindow).Assembly.GetManifestResourceStream(name))
                return r == null ? "" : new StreamReader(r).ReadToEnd();
        }

        public static void Own(Window owner) => Show(owner, T.Licenses, Resource("LICENSE"));

        public static void All(Window owner) =>
            Show(
                owner,
                T.Licenses,
                Resource("LICENSE") + "\r\n\r\n----------------------------------------\r\n\r\n" + Resource("THIRD_PARTY_NOTICES.md")
            );

        public static void Models(Window owner, Catalog c, IEnumerable<Package> packages) =>
            Show(
                owner,
                T.ModelLicenses,
                string.Join("\r\n\r\n", packages.Select(p => $"{p.Name}\r\n{p.Publisher}\r\n{p.License}\r\n{p.LicenseUrl}"))
            );
    }
}
