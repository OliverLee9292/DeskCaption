using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using DeskCaption.Config;
using DeskCaption.Engine;
using DeskCaption.Local;
using DeskCaption.Models;
using DeskCaption.Platform;
using DeskCaption.Services;
using DeskCaption.Speech;

namespace DeskCaption.Ui
{
    enum SetupStep
    {
        Where,
        Models,
        Key,
        Team,
        Download,
        Check,
    }

    /// First-time setup, at most four screens: where captions are made, what that place needs, the download, and one test.
    /// Nothing is saved as finished until captions can really start; a download goes on after the app was closed.
    sealed class SetupWindow : Shell
    {
        readonly Backend backend;
        readonly Settings s; // the settings being made
        readonly TeamServer invite;
        readonly string languageBefore = T.IsEnglish ? "en" : "ko"; // for when setup is given up
        string homeBefore;
        readonly CancellationTokenSource closed = new CancellationTokenSource();
        readonly StackPanel page = new StackPanel { Margin = new Thickness(36, 8, 36, 20) };
        readonly DockPanel footer = new DockPanel { LastChildFill = false, Margin = new Thickness(36, 14, 36, 20) };
        readonly ScrollViewer scroller;
        ComboBox language;
        Button back,
            primary;
        StackPanel links;
        SetupStep step;
        Action leave; // undoes what the current page listens to, and ends a check it runs

        public Settings Result { get; private set; }

        public SetupWindow(Backend backend, Settings current, TeamServer invite)
            : base(T.SetupTitle, 720, 660)
        {
            this.backend = backend;
            this.invite = invite;
            homeBefore = backend.Store.Home;
            s = current.Clone();
            var top = new DockPanel { LastChildFill = false, Margin = new Thickness(36, 18, 36, 0) };
            language = Combo(
                "appLanguage",
                T.AppLanguage,
                new[] { Item("ko", "한국어"), Item("en", "English") },
                T.IsEnglish ? "en" : "ko",
                ChangeLanguage
            );
            language.MinWidth = 110;
            DockPanel.SetDock(language, Dock.Right);
            top.Children.Add(language);
            scroller = new ScrollViewer
            {
                Content = page,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Focusable = false,
            };
            var root = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(top);
            root.Children.Add(footer);
            root.Children.Add(scroller);
            Content = root;
            place =
                invite != null ? "team"
                : s.Mode == AppMode.Team ? "team"
                : s.Mode == AppMode.ThisPc && s.Speech.Provider != Providers.Local ? "api"
                : Standard.Fit == Fit.No || !Environment.Is64BitOperatingSystem ? ""
                : "local";
            translate = s.Mode == AppMode.NotSetUp && s.SetupStep != "download" ? Standard.Fit == Fit.Good : s.Translate;
            // for some languages only the translation differs
            var large = Suggestions.Accurate(backend.Hardware, backend.Catalog, s.SpokenLanguage);
            bool Uses(ServiceChoice c, Package better, Package usual) =>
                better != usual && c.Provider == Providers.Local && c.Model == better?.Id;
            accurate = Uses(s.Speech, large.Speech, Standard.Speech) || Uses(s.Translation, large.Translation, Standard.Translation);
            Go(
                invite != null ? SetupStep.Team
                : s.SetupStep == "download" && s.Mode == AppMode.NotSetUp ? SetupStep.Download
                : SetupStep.Where
            );
            KeyDown += (o, e) =>
            {
                if (e.Key == Key.Escape && Owner == null && s.Mode != AppMode.NotSetUp)
                    Close();
            };
        }

        void ChangeLanguage(string code)
        {
            s.UiLanguage = code;
            T.Language = code;
            Title = T.SetupTitle;
            AutomationProperties.SetName(language, T.AppLanguage);
            Go(step);
        }

        // ---------------- pages ----------------

        /// The keyboard stays where it was when a page is only rebuilt, and starts at the title of a new one.
        internal void Go(SetupStep to) => KeepFocus(() => Build(to), "title");

        void Build(SetupStep to)
        {
            leave?.Invoke();
            leave = null;
            rebuilt = step == to;
            step = to;
            page.Children.Clear();
            footer.Children.Clear();
            links = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            back = Button(T.Back, "back", () =>
                Go(
                    to == SetupStep.Check ? SetupStep.Models
                    : to == SetupStep.Download ? SetupStep.Models
                    : SetupStep.Where
                )
            );
            back.Visibility = to == SetupStep.Where ? Visibility.Collapsed : Visibility.Visible;
            footer.Children.Add(back);
            primary = null;
            switch (to)
            {
                case SetupStep.Where:
                    Where();
                    break;
                case SetupStep.Models:
                    ModelsPage();
                    break;
                case SetupStep.Key:
                    KeyPage();
                    break;
                case SetupStep.Team:
                    TeamPage();
                    break;
                case SetupStep.Download:
                    DownloadPage();
                    break;
                case SetupStep.Check:
                    CheckPage();
                    break;
            }
            if (OnFiles)
                Lock();
            scroller.ScrollToTop();
        }

        string filesAtWork; // what happens to the model files now, in words
        bool OnFilePage => step == SetupStep.Models || step == SetupStep.Download;
        bool OnFiles => filesAtWork != null && OnFilePage;

        void Lock()
        {
            Busy(true);
            Say(problem, filesAtWork);
        }

        /// Copies or moves model files. Meanwhile the pages that would touch them too are locked, also when they are opened again.
        /// Returns what went wrong.
        internal async Task<string> WithFiles(string what, Func<Task> work)
        {
            backend.Downloads.Pause();
            filesAtWork = what;
            Lock();
            try
            {
                await work();
                return null;
            }
            catch (OperationCanceledException)
            {
                return "";
            } // setup was closed
            catch (ServiceException e)
            {
                return T.Error(e.Code, e.Message);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return e.Message;
            }
            finally
            {
                filesAtWork = null;
            }
        }

        bool rebuilt; // the page was there already, in another language or before a change

        /// While something is checked the page cannot be changed; Back ends the check.
        void Busy(bool on)
        {
            foreach (UIElement c in page.Children)
                if (c != problem)
                    c.IsEnabled = !on;
            foreach (UIElement c in footer.Children)
                if (c != back)
                    c.IsEnabled = !on;
            if (!on)
                primary.Focus();
        }

        void Head(string title, string sub)
        {
            var t = Text(title, "Title", "title");
            t.Focusable = true;
            t.FocusVisualStyle = null;
            KeyboardNavigation.SetIsTabStop(t, false);
            page.Children.Add(t);
            page.Children.Add(Text(sub, "Soft", "subtitle", new Thickness(0, 6, 0, 18)));
        }

        Button Primary(string text, Action click)
        {
            primary = Button(text, "next", click, "Primary");
            primary.IsDefault = true;
            DockPanel.SetDock(primary, Dock.Right);
            footer.Children.Add(primary);
            return primary;
        }

        Button Second(string text, string id, Action click)
        {
            var b = Button(text, id, click);
            b.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(b, Dock.Right);
            footer.Children.Add(b);
            return b;
        }

        /// A choice drawn as a card: name, a tag, one or two sentences.
        RadioButton Card(
            string group,
            string id,
            string title,
            string text,
            bool on,
            bool enabled,
            Action chosen,
            string tag = null,
            string warning = null
        )
        {
            var name = Text(title);
            name.FontSize = 15;
            name.FontWeight = FontWeights.SemiBold;
            var head = Across(name);
            if (tag != null)
            {
                var t = Text(tag);
                t.FontSize = 12;
                t.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
                t.Margin = new Thickness(10, 2, 0, 0);
                head.Children.Add(t);
            }
            var body = Stack(head, Text(text, "Soft", null, new Thickness(0, 3, 0, 0)));
            if (warning != null)
            {
                var w = Text(warning, "Soft", null, new Thickness(0, 3, 0, 0));
                w.SetResourceReference(TextBlock.ForegroundProperty, "WarnText");
                body.Children.Add(w);
            }
            var r = new RadioButton
            {
                GroupName = group,
                Content = body,
                IsChecked = on,
                IsEnabled = enabled,
            };
            r.SetResourceReference(StyleProperty, "CardChoice");
            AutomationProperties.SetAutomationId(r, id);
            AutomationProperties.SetName(r, title);
            AutomationProperties.SetHelpText(r, text + (warning == null ? "" : " " + warning));
            r.Checked += (o, e) => chosen();
            return r;
        }

        // ---------------- 1: where ----------------

        string place; // "local", "api", "team" or ""
        bool translate; // with models on this PC; off at first where that would be slow
        bool? translateChosen; // what the user said in this setup
        Suggestion Standard => Suggestions.Standard(backend.Hardware, backend.Catalog, s.SpokenLanguage);

        long SizeOf(Suggestion x, bool withTranslation) =>
            x.Packages(backend.Catalog, backend.Hardware.Arm64, withTranslation).Sum(p => p.Size);

        void Where()
        {
            Head(T.WhereTitle, T.WhereSub);
            var standard = Standard;
            string why =
                !Environment.Is64BitOperatingSystem ? T.Need64Bit
                : standard.Fit == Fit.No ? T.NoMemory
                : null;
            void Choose(string p)
            {
                place = p;
                primary.IsEnabled = true;
            }
            Primary(T.Next, () =>
                Go(
                    place == "local" ? SetupStep.Models
                    : place == "api" ? SetupStep.Key
                    : SetupStep.Team
                )
            );
            primary.IsEnabled = place.Length > 0;
            page.Children.Add(
                Card(
                    "where",
                    "whereLocal",
                    T.WhereLocal,
                    T.WhereLocalText(T.Size(SizeOf(standard, true))),
                    place == "local",
                    why == null,
                    () => Choose("local"),
                    why == null && standard.Fit == Fit.Good ? T.Recommended : null,
                    why != null ? T.WhereLocalImpossible(why)
                        : standard.Fit == Fit.Slow ? T.WhyNot(standard.Why)
                        : null
                )
            );
            page.Children.Add(Card("where", "whereApi", T.WhereApi, T.WhereApiText, place == "api", true, () => Choose("api")));
            // most people have no team server; those who do were sent an invite
            if (place == "team")
                page.Children.Add(Card("where", "whereTeam", T.WhereTeam, T.WhereTeamText, true, true, () => Choose("team")));
            else
                page.Children.Add(
                    Button(
                        T.HaveInvite,
                        "whereTeam",
                        () =>
                        {
                            place = "team";
                            Go(SetupStep.Team);
                        },
                        "Link"
                    )
                );
            page.Children.Add(Text(T.RecordingNotice, "Soft", null, new Thickness(2, 8, 0, 0)));
            page.Children.Add(Text(T.AiNotice, "Soft", null, new Thickness(2, 2, 0, 0)));
            page.Children.Add(Text(T.LicenseNotice, "Soft", "licenseNotice", new Thickness(2, 12, 0, 0)));
            page.Children.Add(Text(T.LicenseAccept, "Soft", null, new Thickness(2, 2, 0, 0)));
            page.Children.Add(Button(T.ReadLicense, "readLicense", () => LicenseWindow.Own(this), "Link"));
        }

        // ---------------- 2a: models for this PC ----------------

        bool accurate;
        TextBlock total,
            problem;

        Suggestion Chosen => accurate ? Suggestions.Accurate(backend.Hardware, backend.Catalog, s.SpokenLanguage) : Standard;
        List<Package> Wanted => Chosen.Packages(backend.Catalog, backend.Hardware.Arm64, translate).ToList();

        void ModelsPage()
        {
            var h = backend.Hardware;
            Head(
                T.ModelsTitle,
                T.ThisPcIs(
                    h.BestGpu?.Name.Trim() ?? "CPU",
                    (long)Math.Ceiling(h.Memory / (double)(1L << 30)) /* Windows keeps a little for itself */
                )
            );
            var small = Standard;
            var large = Suggestions.Accurate(h, backend.Catalog, s.SpokenLanguage);
            if (large.Fit == Fit.No)
                accurate = false;
            string Names(Suggestion x) => $"{x.Speech.Name}{(translate ? " + " + x.Translation.Name : "")}, {T.Size(SizeOf(x, translate))}";
            page.Children.Add(
                Card(
                    "models",
                    "modelsRecommended",
                    T.Recommended,
                    T.RecommendedText + "\n" + Names(small),
                    !accurate,
                    true,
                    () =>
                    {
                        accurate = false;
                        Total();
                    },
                    null,
                    small.Fit == Fit.Good ? null : T.WhyNot(small.Why)
                )
            );
            if (large.Fit != Fit.No)
                page.Children.Add(
                    Card(
                        "models",
                        "modelsAccurate",
                        T.MoreAccurate,
                        T.MoreAccurateText + "\n" + Names(large),
                        accurate,
                        true,
                        () =>
                        {
                            accurate = true;
                            Total();
                        },
                        null,
                        large.Fit == Fit.Good ? null : T.WhyNot(large.Why)
                    )
                );

            var spoken = Combo("spokenLanguage", T.SpokenLanguage, LanguageChoices(T.DetectLanguage), s.SpokenLanguage, x =>
            {
                s.SpokenLanguage = x;
                Go(SetupStep.Models);
            });
            page.Children.Add(Row(T.SpokenLanguage, spoken));
            var target = Combo("targetLanguage", T.TranslateInto, LanguageChoices(), s.TargetLanguage, x => s.TargetLanguage = x);
            target.IsEnabled = translate;
            page.Children.Add(Row(T.TranslateInto, target));
            page.Children.Add(Check(T.TranslateToo, "translateToo", translate, on =>
                {
                    translateChosen = translate = on;
                    Go(SetupStep.Models);
                }));

            page.Children.Add(total = Text("", "Soft", "downloadSize", new Thickness(0, 14, 0, 0)));
            page.Children.Add(problem = Live("problem"));
            var more = Across(
                Button(T.UseMyFiles, "useMyFiles", () => Import(), "Link"),
                Spaced(Button(T.ModelLicenses, "modelLicenses", () => LicenseWindow.Models(this, backend.Catalog, Wanted), "Link"))
            );
            // models that captions may be using now are moved in the settings, where captions stop meanwhile
            if (s.Mode == AppMode.NotSetUp || !backend.HasModelFiles)
                more.Children.Add(Spaced(Button(T.ChangeFolder, "changeFolder", ChangeFolder, "Link")));
            page.Children.Add(more);
            Primary(T.Download, StartDownload);
            Total();
        }

        static Button Spaced(Button b)
        {
            b.Margin = new Thickness(22, 0, 0, 0);
            return b;
        }

        void Total()
        {
            if (total == null || primary == null)
                return;
            var wanted = Wanted;
            long left = wanted.Sum(backend.Store.Remaining),
                free = Store.FreeSpace(backend.Store.Home);
            string drive = Path.GetPathRoot(backend.Store.Home);
            Put(total, left == 0 ? T.NothingToDownload : T.DownloadTotal(T.Size(left), drive.TrimEnd('\\'), free < 0 ? "?" : T.Size(free)));
            Rename(primary, left == 0 ? T.Next : T.Download);
            primary.IsEnabled = true;
            Say(problem, null);
            try
            {
                backend.Store.CheckTarget(wanted);
            }
            catch (ServiceException e)
            {
                primary.IsEnabled = false;
                Say(problem, T.Error(e.Code, e.Message), "Bad");
                return;
            }
            if (Store.IsSynced(backend.Store.Home))
                Say(problem, T.Synced, "WarnText");
            else if (left > 0 && Network.IsMetered())
                Say(problem, T.Metered, "WarnText");
        }

        async void ChangeFolder()
        {
            if (FolderPicker.Pick(this, backend.Store.Home) is string folder)
                await ChangeFolder(folder);
        }

        internal async Task ChangeFolder(string folder)
        {
            // a folder of its own: models are not mixed with somebody's files
            if (!string.Equals(Path.GetFileName(folder.TrimEnd('\\')), "DeskCaption", StringComparison.OrdinalIgnoreCase))
                folder = Path.Combine(folder, "DeskCaption");
            if (backend.HasModelFiles) // from a download that was stopped to come back here
            {
                moveTo = folder;
                string error = await WithFiles(T.MovingModels, () =>
                    files = Task.Run(() =>
                    {
                        backend.Downloads.WaitIdle();
                        int told = 0;
                        backend.Store.MoveModels(
                            folder,
                            backend.Catalog,
                            p =>
                            {
                                if (p != told)
                                {
                                    told = p;
                                    Dispatcher.BeginInvoke(
                                        new Action(() =>
                                        {
                                            if (OnFiles)
                                                Put(problem, filesAtWork = $"{T.MovingModels} {p}%");
                                        })
                                    );
                                }
                            },
                            closed.Token
                        );
                    })
                );
                if (closed.IsCancellationRequested)
                    return;
                if (error != null)
                {
                    moveTo = null;
                    if (OnFilePage)
                    {
                        Go(step);
                        Say(problem, error, "Bad");
                    }
                    return;
                }
                Moved();
            }
            else
            {
                backend.UseFolder(folder);
                s.ModelHome = folder;
            }
            if (OnFilePage)
                Go(step);
        }

        Task files; // the last work on them
        string moveTo;

        /// The models are in the new folder, whatever becomes of this setup.
        void Moved()
        {
            homeBefore = s.ModelHome = moveTo;
            backend.UseFolder(moveTo);
            if (Result != null)
                Result.ModelHome = moveTo;
            App.SaveSettings(Result ?? s);
            moveTo = null;
        }

        void StartDownload()
        {
            var c = Chosen;
            s.Speech = new ServiceChoice { Provider = Providers.Local, Model = c.Speech.Id };
            s.Translation = new ServiceChoice { Provider = Providers.Local, Model = c.Translation.Id };
            s.Translate = translate;
            if (s.Mode == AppMode.NotSetUp)
            {
                s.SetupStep = "download";
                App.SaveSettings(s);
            } // the next start goes on here
            Go(SetupStep.Download);
        }

        /// Files brought on a USB stick or from another PC.
        async void Import()
        {
            var d = new Microsoft.Win32.OpenFileDialog
            {
                Multiselect = true,
                Title = T.UseMyFiles,
                Filter = "GGUF, bin, zip|*.gguf;*.bin;*.zip|*.*|*.*",
            };
            if (d.ShowDialog(this) != true)
                return;
            await Import(d.FileNames);
        }

        async Task Import(IEnumerable<string> chosen)
        {
            int count = 0;
            var wanted = step == SetupStep.Download ? backend.Downloads.Jobs.SelectMany(j => j.Packages).Distinct().ToList() : Wanted;
            string error = await WithFiles(T.Importing, async () =>
            {
                var copy = Task.Run(() =>
                {
                    backend.Downloads.WaitIdle();
                    return backend.Store.ImportAsync(chosen, wanted, null, closed.Token);
                });
                files = copy;
                count = (await copy).Count;
            });
            if (closed.IsCancellationRequested || !OnFilePage)
                return;
            if (error == null && count == 0 && wanted.Any(p => !backend.Store.Installed(p)))
                error = T.ImportNothing;
            Go(step);
            if (step == SetupStep.Download)
                backend.Downloads.Start(); // with what was brought, and the rest
            if (error != null)
                Say(problem, error, "Bad");
        }

        // ---------------- 2b: an API key ----------------

        // what was entered; it stays when the page is left and opened again
        ServiceChoice choice;
        string key = "",
            textModel;
        bool typed;

        void KeyPage()
        {
            Head(T.ApiTitle, T.WhereApiText);
            if (choice == null)
                choice =
                    s.Speech.Provider == Providers.Local || Providers.Get(s.Speech.Provider)?.Speech == null
                        ? new ServiceChoice { Provider = "openai" }
                        : s.Speech.Clone();
            if (textModel == null)
                textModel = s.Translation.Provider == Providers.Custom ? s.Translation.Model : "";
            // a service translates as fast for a slow PC
            bool alsoTranslate = translateChosen ?? (s.Mode == AppMode.NotSetUp || s.Translate);
            StackPanel address = new StackPanel(),
                keyBox = new StackPanel(),
                form = Stack(address, keyBox);
            var note = Text("", "Soft", "apiNote", new Thickness(0, 10, 0, 0));
            problem = Live("problem");
            string keyOf = null;

            void Form()
            {
                address.Children.Clear();
                if (choice.Provider == Providers.Custom)
                {
                    address.Children.Add(Row(T.ServerAddress, Input("serverAddress", T.ServerAddress, choice.BaseUrl, x =>
                            {
                                choice.BaseUrl = x.Trim();
                                Key();
                                Note();
                            })));
                    address.Children.Add(Row(T.ModelName, Input("modelName", T.ModelName, choice.Model, x => choice.Model = x.Trim())));
                    if (alsoTranslate)
                        address.Children.Add(
                            Row(T.TranslationModel, Input("translationModelName", T.TranslationModel, textModel, x => textModel = x.Trim()))
                        );
                }
                Key();
                Note();
            }

            void Key() // the one saved for this address: a key never moves to another server by itself
            {
                string name = Providers.KeyName(choice);
                if (keyOf != null && (typed || name == keyOf))
                    return;
                keyOf = name;
                if (!typed)
                    key = s.KeyFor(name);
                keyBox.Children.Clear();
                keyBox.Children.Add(
                    KeyRow(
                        key,
                        x =>
                        {
                            key = x.Trim();
                            typed = true;
                        },
                        Providers.Get(choice.Provider)
                    )
                );
            }

            void Note()
            {
                var p = Providers.Get(choice.Provider);
                var lines = new List<string> { T.ApiNote(T.ProviderName(choice)) };
                if (p.Speech.UsdPerHour > 0)
                    lines.Add(
                        T.PricePerHour(
                            p.Speech.UsdPerHour.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                            Providers.Checked
                        )
                    );
                if (T.ProviderNote(p.Note).Length > 0)
                    lines.Add(T.ProviderNote(p.Note));
                Put(note, string.Join("\n", lines));
            }

            page.Children.Add(
                Row(
                    T.Service,
                    Combo(
                        "service",
                        T.Service,
                        Providers.ForSpeech.Select(p => Item(p.Id, p.Id == Providers.Custom ? T.OtherService : p.Name)),
                        choice.Provider,
                        x =>
                        {
                            choice = new ServiceChoice { Provider = x };
                            typed = false;
                            keyOf = null;
                            Say(problem, null);
                            Form();
                        }
                    )
                )
            );
            page.Children.Add(form);
            var target = Combo("targetLanguage", T.TranslateInto, LanguageChoices(), s.TargetLanguage, x => s.TargetLanguage = x);
            target.IsEnabled = alsoTranslate;
            var both = Check(T.ApiTranslate, "apiTranslate", alsoTranslate, on =>
            {
                target.IsEnabled = alsoTranslate = on;
                translateChosen = translate = on;
                Form();
            });
            both.Margin = new Thickness(0, 10, 0, 2);
            page.Children.Add(both);
            page.Children.Add(Row(T.TranslateInto, target));
            page.Children.Add(note);
            page.Children.Add(problem);
            var left = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
            leave = left.Cancel;
            Primary(T.CheckAndContinue, async () =>
            {
                var p = Providers.Get(choice.Provider);
                if (p.Key == KeyUse.Required && key.Length == 0)
                {
                    Say(problem, T.KeyEmpty, "Bad");
                    return;
                }
                if (p.Id == Providers.Custom && Providers.AddressProblem(choice.BaseUrl) is string wrong)
                {
                    Say(problem, T.Error(wrong, null), "Bad");
                    return;
                }
                Busy(true);
                Say(problem, T.Checking);
                var next = s.Clone();
                next.Mode = AppMode.ThisPc;
                next.Speech = choice.Clone();
                next.Translation = alsoTranslate
                    ? new ServiceChoice
                    {
                        Provider = choice.Provider,
                        BaseUrl = choice.BaseUrl,
                        Model = p.Id == Providers.Custom ? textModel : "",
                    }
                    : new ServiceChoice { Provider = Providers.None };
                next.Translate = alsoTranslate;
                next.Keys[Providers.KeyName(choice)] = key;
                CheckResult r;
                try
                {
                    r = await EngineCheck.ServiceAsync(backend, next, true, alsoTranslate, left.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                if (left.IsCancellationRequested)
                    return;
                Busy(false);
                if (r.Ok)
                    Finish(next);
                else
                    Say(
                        problem,
                        p.Id == Providers.Custom
                        && (
                            r.ErrorCode == ErrorCodes.ModelNotFound
                            || r.ErrorCode == ErrorCodes.WrongResult
                            || r.ErrorCode == ErrorCodes.Rejected
                        )
                        && (choice.Model.Length == 0 || alsoTranslate && textModel.Length == 0)
                            ? T.ModelNameEmpty
                            : T.Error(r.ErrorCode, r.Detail),
                        "Bad"
                    );
            });
            Form();
        }

        /// Hidden by default, with a button that shows it and a link to the page that makes one.
        internal static UIElement KeyRow(string key, Action<string> changed, Provider p)
        {
            var hidden = Secret("apiKey", T.ApiKey, key, null);
            var shown = Input("apiKeyShown", T.ApiKey, key, null);
            shown.Visibility = Visibility.Collapsed;
            hidden.PasswordChanged += (o, e) =>
            {
                if (hidden.Visibility == Visibility.Visible)
                {
                    shown.Text = hidden.Password;
                    changed(hidden.Password);
                }
            };
            shown.TextChanged += (o, e) =>
            {
                if (shown.Visibility == Visibility.Visible)
                {
                    hidden.Password = shown.Text;
                    changed(shown.Text);
                }
            };
            var box = new Grid();
            box.Children.Add(hidden);
            box.Children.Add(shown);
            var show = Check(T.ShowKey, "showKey", false, on =>
            {
                shown.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                hidden.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            });
            var row = Row(T.ApiKey, box, show);
            if (p.KeyPage.Length == 0)
                return row;
            var link = Button(T.GetKey, "getKey", () => CaptionForm.Open(p.KeyPage), "Link");
            link.Margin = new Thickness(150, 0, 0, 0);
            return Stack(row, link);
        }

        // ---------------- 2c: a team server ----------------

        string code; // as pasted; stays like the fields of the key page

        void TeamPage()
        {
            Head(T.TeamTitle, T.TeamPaste);
            TeamServer team = null;
            var found = Text("", null, "teamServer", new Thickness(0, 12, 0, 0));
            problem = Live("problem");
            Button anyway = null;
            void Read(string text)
            {
                code = text;
                team = InviteCode.Decode(text);
                Put(found, team == null ? "" : T.TeamFound(T.ServerName(team)) + "\n" + T.TeamNote);
                primary.IsEnabled = team != null;
                anyway.Visibility = Visibility.Collapsed;
                Say(problem, team == null && text.Trim().Length > 0 ? T.TeamBadCode : null, "Bad");
            }
            var box = Input("inviteCode", T.TeamTitle, "", Read);
            box.TextWrapping = TextWrapping.Wrap;
            box.AcceptsReturn = true; // else only the first line of a pasted message arrives
            box.PreviewKeyDown += (o, e) =>
            {
                if (e.Key != Key.Enter)
                    return;
                e.Handled = true;
                if (primary.IsEnabled)
                    primary.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            };
            box.Height = 110;
            box.VerticalContentAlignment = VerticalAlignment.Top;
            box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            box.FontFamily = new System.Windows.Media.FontFamily("Consolas");
            page.Children.Add(box);
            page.Children.Add(
                Button(
                    T.TeamOpenFile,
                    "openInvite",
                    () =>
                    {
                        var d = new Microsoft.Win32.OpenFileDialog
                        {
                            Filter = "DeskCaption.invite|*.invite;*.txt;DeskCaption*.exe|*.*|*.*",
                        };
                        if (d.ShowDialog(this) != true)
                            return;
                        var t = InviteCode.FromText(d.FileName) ?? InviteCode.FromFile(d.FileName);
                        if (t == null)
                        {
                            box.Text = "";
                            Say(problem, T.TeamBadCode, "Bad");
                        }
                        else
                            box.Text = InviteCode.Encode(t);
                    },
                    "Link"
                )
            );
            page.Children.Add(found);
            page.Children.Add(problem);
            anyway = Button(T.TeamAnyway, "teamAnyway", () => Finish(TeamSettings(team)), "Link");
            anyway.Visibility = Visibility.Collapsed;
            page.Children.Add(anyway);
            var left = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
            leave = left.Cancel;
            Primary(T.Connect, async () =>
            {
                var t = team;
                Busy(true);
                Say(problem, T.Checking);
                string error = await Task.Run(() => backend.TryTeamAsync(t, left.Token));
                if (left.IsCancellationRequested)
                    return;
                Busy(false);
                if (error == null)
                {
                    Finish(TeamSettings(t));
                    return;
                }
                Say(problem, error == ErrorCodes.Offline ? T.TeamNoAnswer : T.Error(error, null), "Bad");
                anyway.Visibility = error == ErrorCodes.Offline ? Visibility.Visible : Visibility.Collapsed; // set up at home, used at work
            });
            primary.IsEnabled = false;
            box.Text = code
                ?? (
                    invite != null ? InviteCode.Encode(invite)
                    : s.Mode == AppMode.Team && s.Team != null ? InviteCode.Encode(s.Team)
                    : ""
                );
        }

        Settings TeamSettings(TeamServer t)
        {
            var next = s.Clone();
            next.Mode = AppMode.Team;
            next.Team = t;
            return next;
        }

        // ---------------- 3: download ----------------

        void DownloadPage()
        {
            var speech = backend.Model(s.Speech);
            var translation = s.Translate ? backend.Model(s.Translation) : null;
            if (speech == null)
            {
                Go(SetupStep.Models);
                return;
            }
            Head(T.DownloadTitle, translation == null ? T.DownloadSubSpeechOnly : T.DownloadSub);
            var q = backend.Downloads;
            foreach (var j in q.Jobs.Where(j => j.Model != speech && j.Model != translation))
                q.Remove(j.Model.Id); // chosen before, changed since
            var rows = new[] { speech, translation }
                .Where(p => p != null)
                .Select(p => new DownloadRow(q.Add(p), p == speech ? T.Speech : T.Translation))
                .ToList();
            foreach (var r in rows)
                page.Children.Add(r.Panel);
            page.Children.Add(problem = Live("problem"));
            page.Children.Add(links);
            links.Children.Add(
                Across(
                    Button(T.UseMyFiles, "useMyFiles", () => Import(), "Link"),
                    Spaced(
                        Button(
                            T.DownloadList,
                            "copyAddresses",
                            () =>
                                CopyText(
                                    string.Join(
                                        Environment.NewLine,
                                        rows.SelectMany(r => r.Job.Packages)
                                            .Distinct()
                                            .Where(p => !backend.Store.Installed(p))
                                            .SelectMany(p => p.Files)
                                            .Select(f => f.Urls[0])
                                    )
                                ),
                            "Link"
                        )
                    ),
                    Spaced(
                        Button(
                            T.UseApiInstead,
                            "useApi",
                            () =>
                            {
                                q.Pause();
                                place = "api";
                                Go(SetupStep.Key);
                            },
                            "Link"
                        )
                    )
                )
            );
            Primary(T.Next, () => Go(SetupStep.Check));
            Button pause = null;
            pause = Second(T.PauseDownload, "pause", () =>
            {
                if (q.Busy)
                    q.Pause();
                else
                    q.Start();
                Show();
            });

            void Show()
            {
                foreach (var r in rows)
                    r.Show(rows[0].Job.State == JobState.Ready);
                primary.IsEnabled = rows[0].Job.State == JobState.Ready;
                bool all = rows.All(r => r.Job.State == JobState.Ready);
                pause.Visibility = all ? Visibility.Collapsed : Visibility.Visible;
                bool failed = !q.Busy && rows.Any(r => r.Job.State == JobState.Failed);
                Rename(
                    pause,
                    q.Busy ? T.PauseDownload
                        : failed ? T.TryAgain
                        : T.ResumeDownload
                );
            }

            bool pending = false;
            void Changed(DownloadJob j)
            {
                if (pending)
                    return; // one redraw for many reports
                pending = true;
                Dispatcher.BeginInvoke(
                    new Action(() =>
                    {
                        pending = false;
                        if (step != SetupStep.Download || OnFiles || closed.IsCancellationRequested)
                            return;
                        Show();
                        if (rows[0].Job.State == JobState.Ready && IsActive)
                            Go(SetupStep.Check); // nobody has to press Next
                    })
                );
            }
            q.Changed += Changed;
            leave = () => q.Changed -= Changed;
            if (!OnFiles && (!rebuilt || rows.All(r => r.Job.State != JobState.Paused)))
                q.Start(); // another language does not end a pause
            Show();
            if (rows[0].Job.State == JobState.Ready)
                Dispatcher.BeginInvoke(
                    new Action(() =>
                    {
                        if (step == SetupStep.Download)
                            Go(SetupStep.Check);
                    })
                );
        }

        sealed class DownloadRow
        {
            public readonly DownloadJob Job;
            public readonly Border Panel;
            readonly TextBlock text;
            readonly ProgressBar bar = new ProgressBar { Maximum = 1000, Margin = new Thickness(0, 9, 0, 7) };
            JobState? said;

            public DownloadRow(DownloadJob job, string title)
            {
                Job = job;
                var name = Text(title);
                name.FontWeight = FontWeights.SemiBold;
                var model = Text(job.Model.Name, "Soft", null, new Thickness(10, 1, 0, 0));
                text = Text("", "Soft", job.Id + "Status");
                AutomationProperties.SetAutomationId(bar, job.Id + "Progress");
                AutomationProperties.SetName(bar, title);
                Panel = Shell.Panel(Stack(Across(name, model), bar, text));
            }

            public void Show(bool speechReady)
            {
                bar.Value = Job.Total == 0 ? 1000 : 1000.0 * Job.Done / Job.Total;
                string t;
                string colour = "TextSoft";
                switch (Job.State)
                {
                    case JobState.Waiting:
                        t = speechReady || Job.Id == "speech" ? T.ProgressStart(T.Size(Job.Total)) : T.Waiting;
                        break;
                    case JobState.Retrying:
                        t = T.Retrying(T.Size(Job.Done));
                        colour = "WarnText";
                        break;
                    case JobState.Verifying:
                        t = T.Verifying;
                        break;
                    case JobState.Unpacking:
                        t = T.Unpacking;
                        break;
                    case JobState.Paused:
                        t = T.PausedDownload(T.Size(Job.Done));
                        break;
                    case JobState.Failed:
                        t = T.Error(Job.ErrorCode, Job.Detail);
                        colour = "Bad";
                        break;
                    case JobState.Ready:
                        t = T.ReadyText;
                        colour = "Good";
                        break;
                    default:
                        t =
                            Job.SecondsLeft < 0
                                ? T.ProgressStart(T.Size(Job.Total))
                                : T.Progress(T.Size(Job.Done), T.Size(Job.Total), T.Size((long)Job.Speed), T.TimeLeft(Job.SecondsLeft));
                        break;
                }
                // screen readers hear a change of state, not every percent
                AutomationProperties.SetLiveSetting(text, said != Job.State ? AutomationLiveSetting.Polite : AutomationLiveSetting.Off);
                if (said != Job.State)
                {
                    said = Job.State;
                    Say(text, t, colour);
                }
                else
                    Put(text, t);
            }
        }

        /// For pictures: the page with a download half way, without starting one.
        internal void SampleDownload()
        {
            step = SetupStep.Download;
            page.Children.Clear();
            footer.Children.Clear();
            Head(T.DownloadTitle, T.DownloadSub);
            DownloadJob Job(string id, string model, JobState state, double part)
            {
                var p = backend.Catalog.Require(model);
                return new DownloadJob
                {
                    Id = id,
                    Model = p,
                    State = state,
                    Total = p.Size,
                    Done = (long)(p.Size * part),
                    Speed = state == JobState.Downloading ? 11.4e6 : 0,
                };
            }
            foreach (
                var r in new[]
                {
                    new DownloadRow(Job("speech", "speech-nano", JobState.Downloading, 0.62), T.Speech),
                    new DownloadRow(Job("translation", "translate-small", JobState.Waiting, 0), T.Translation),
                }
            )
            {
                r.Show(false);
                page.Children.Add(r.Panel);
            }
            page.Children.Add(
                Across(
                    Button(T.UseMyFiles, "useMyFiles", () => { }, "Link"),
                    Spaced(Button(T.DownloadList, "copyAddresses", () => { }, "Link")),
                    Spaced(Button(T.UseApiInstead, "useApi", () => { }, "Link"))
                )
            );
            footer.Children.Add(Button(T.Back, "back", () => { }));
            Primary(T.Next, () => { }).IsEnabled = false;
            Second(T.PauseDownload, "pause", () => { });
        }

        void CopyText(string text)
        {
            try
            {
                Clipboard.SetText(text);
                Say(problem, T.Copied);
            }
            catch (System.Runtime.InteropServices.COMException) { }
        }

        // ---------------- 4: does it work ----------------

        void CheckPage()
        {
            Head(T.CheckTitle, T.CheckSub);
            var result = new StackPanel();
            var status = Live("checkStatus", null);
            var bar = new ProgressBar { IsIndeterminate = false, Margin = new Thickness(0, 12, 0, 0) };
            page.Children.Add(Panel(Stack(status, result)));
            page.Children.Add(problem = Live("problem"));
            page.Children.Add(links);
            Primary(T.StartCaptions, () => Finish(Ready()));
            primary.IsEnabled = false;
            var skip = Second(T.Skip, "skip", () => Finish(Ready()));
            var stop = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
            leave = stop.Cancel;
            Run();

            async void Run()
            {
                links.Children.Clear();
                result.Children.Clear();
                Say(problem, null);
                Say(status, T.CheckLoading, "Text");
                var check = new LocalCheck(backend.Store, backend.Catalog, backend.Hardware, Log.Write);
                var results = new CheckResults(backend.Store);
                var target = Languages.Get(s.TargetLanguage);
                var models = new[] { backend.Model(s.Speech), s.Translate ? backend.Model(s.Translation) : null }
                    .Where(p => p != null && backend.Installed(p))
                    .ToList(); // a translation model still on its way is tested when it is there
                foreach (var p in models)
                {
                    DeviceResult r;
                    try
                    {
                        r = await Task.Run(() => check.RunAsync(p, target, stop.Token));
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    if (stop.IsCancellationRequested)
                        return;
                    if (!r.Ok)
                    {
                        Failed(r);
                        return;
                    }
                    try
                    {
                        results.Set(p, backend.Catalog, backend.Hardware.Arm64, r);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        Log.Write("test result not saved: " + e.Message);
                    }
                    bool speech = p.Kind == PackageKind.Speech;
                    double length = ServiceCheck.SampleAudio().Length / 16000.0;
                    result.Children.Add(
                        Text(
                            speech ? T.CheckSpeech(length, r.Speed * length) : T.CheckTranslation(r.Speed),
                            null,
                            p.Id == s.Speech.Model ? "speechResult" : "translationResult",
                            new Thickness(0, 10, 0, 0)
                        )
                    );
                    result.Children.Add(Text("“" + r.Text + "”", "Soft", null, new Thickness(0, 2, 0, 0)));
                    result.Children.Add(Text(T.RunsOn(r.Device == Devices.Cpu ? "CPU" : r.Device), "Soft"));
                    if (!r.KeepsUp(p.Kind))
                    {
                        Say(problem, speech ? T.CheckSlow : T.CheckTranslationSlow, "WarnText");
                        Instead();
                    }
                }
                Say(status, T.CheckOk, "Good");
                skip.Visibility = Visibility.Collapsed;
                primary.IsEnabled = true;
                primary.Focus();
            }

            /// Other ways when this one is too slow or fails.
            void Instead()
            {
                if (links.Children.OfType<Button>().Any(b => AutomationProperties.GetAutomationId(b) == "useApi"))
                    return;
                if (accurate)
                    links.Children.Add(
                        Button(
                            T.UseFasterModel,
                            "fasterModel",
                            () =>
                            {
                                accurate = false;
                                Go(SetupStep.Models);
                            },
                            "Link"
                        )
                    );
                links.Children.Add(
                    Button(
                        T.UseApiInstead,
                        "useApi",
                        () =>
                        {
                            place = "api";
                            Go(SetupStep.Key);
                        },
                        "Link"
                    )
                );
            }

            void Failed(DeviceResult r)
            {
                Say(status, null);
                Say(problem, T.Error(r.ErrorCode, null), "Bad");
                if (r.ErrorCode == ErrorCodes.RuntimeMissing)
                {
                    links.Children.Add(Text(T.RuntimeNote, "Soft"));
                    links.Children.Add(Button(T.Install, "installRuntime", async () =>
                        {
                            links.Children.Clear();
                            Say(problem, T.InstallingRuntime);
                            string error = null;
                            try
                            {
                                if (!await Task.Run(() => VcRuntime.InstallAsync(backend.Hardware.Arm64, stop.Token)))
                                    error = T.Error(ErrorCodes.RuntimeMissing, null);
                            }
                            catch (ServiceException e)
                            {
                                error = T.Error(e.Code, e.Message);
                            }
                            catch (OperationCanceledException)
                            {
                                return;
                            }
                            if (error == null)
                                Run();
                            else
                            {
                                Failed(r);
                                Say(problem, error, "Bad");
                            }
                        }));
                }
                else if (r.ErrorCode == ErrorCodes.RuntimeRemoved || r.ErrorCode == ErrorCodes.ModelMissing)
                    links.Children.Add(
                        Button(
                            T.DownloadAgain,
                            "downloadAgain",
                            () =>
                            {
                                backend.Repair(backend.Catalog.Get(r.Model), r.ErrorCode);
                                Go(SetupStep.Download);
                            },
                            "Link"
                        )
                    );
                else
                    links.Children.Add(Button(T.TryAgain, "tryAgain", Run, "Link"));
                Instead();
            }
        }

        Settings Ready()
        {
            var next = s.Clone();
            next.Mode = AppMode.ThisPc;
            return next;
        }

        void Finish(Settings next)
        {
            next.SetupStep = "";
            next.ModelHome = s.ModelHome; // the models may have moved while a service was checked
            if (next.Mode != AppMode.ThisPc || next.Speech.Provider != Providers.Local)
                backend.Downloads.Pause();
            Result = next;
            App.SaveSettings(next);
            if (IsVisible)
                DialogResult = true; // closes
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (e.Cancel)
                return;
            leave?.Invoke();
            leave = null;
            closed.Cancel();
            try
            {
                files?.Wait(10000);
            }
            catch (AggregateException) { } // nothing half copied stays, and models are where they were
            if (moveTo != null && files?.Status == TaskStatus.RanToCompletion)
                Moved(); // too late to stop it
            if (Result != null)
                return;
            backend.UseFolder(homeBefore);
            T.Language = languageBefore;
        }
    }
}
