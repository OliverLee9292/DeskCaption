using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using DeskCaption.Audio;
using DeskCaption.Config;
using DeskCaption.Engine;
using DeskCaption.Local;
using DeskCaption.Models;
using DeskCaption.Platform;
using DeskCaption.Services;
using DeskCaption.Speech;
using Microsoft.Win32;
using Timer = System.Windows.Forms.Timer;

namespace DeskCaption
{
    /// The caption window: one always-on-top window drawn pixel by pixel. This file holds what it does; Drawing, Input and
    /// Accessibility hold how it looks, how it is operated, and how screen readers see it.
    ///
    /// The original speech is shown by itself; translation mode adds the translation below each sentence. Newest at the bottom.
    sealed partial class CaptionForm : Form
    {
        sealed class Entry
        {
            public int Id,
                Seq = -1;
            public string Original = "",
                Translated;
            public bool SameLanguage;
            public DateTime Began,
                Ended;

            // wrapped lines and what they were wrapped for (CaptionForm.layout); cleared whenever the text changes
            public List<Line> Lines;
            public int Height,
                Layout;

            public void Changed() => Lines = null;

            public Sentence ToSentence() =>
                new Sentence
                {
                    Began = Began,
                    Ended = Ended,
                    Original = SameLanguage ? Translated ?? Original : Original,
                    Translation = SameLanguage ? null : Translated,
                };
        }

        const int MaxEntries = 2000; // on screen for scrolling back (two to three hours); all of them are kept for saving

        readonly Backend backend;
        readonly Func<Settings, IAudioSource> newAudio;
        Settings cfg;
        ICaptionSource source;
        bool running,
            begun;
        int idBase,
            idMax; // every source numbers its sentences from 1; the window needs them unique

        readonly List<Entry> entries = new List<Entry>();
        readonly Dictionary<int, Entry> byId = new Dictionary<int, Entry>();
        readonly SortedDictionary<int, Sentence> transcript = new SortedDictionary<int, Sentence>();
        int unsaved;
        string interim = "";

        // what the status line is made of, most urgent first (see CurrentStatus)
        SourceState state = SourceState.Starting;
        AudioProblem soundProblem;
        string errorCode,
            errorDetail,
            loading;
        bool errorIsTranslation;
        string flash;
        DateTime flashUntil;
        string flashFolder;
        Update update;
        int updatePercent = -1;
        int movePercent = -1; // the model files are on their way to another folder
        CancellationTokenSource moveStop;
        Task moveWork;
        Task<string> move;
        string moveTo;

        public CaptionForm(Backend backend, Settings settings, Func<Settings, IAudioSource> newAudio)
        {
            this.backend = backend;
            this.newAudio = newAudio;
            cfg = settings;
            InitWindow();
            InitInput();
            backend.DownloadChanged += OnDownload;
            SystemEvents.PowerModeChanged += OnPower;
            SystemEvents.UserPreferenceChanged += OnPreference;
            Shown += (s, e) =>
            {
                Render();
                Begin();
            };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                SystemEvents.PowerModeChanged -= OnPower;
                SystemEvents.UserPreferenceChanged -= OnPreference;
                backend.DownloadChanged -= OnDownload;
            }
            base.Dispose(disposing);
        }

        void UI(Action a)
        {
            if (IsHandleCreated && !IsDisposed)
                try
                {
                    BeginInvoke(a);
                }
                catch (InvalidOperationException) { }
        }

        /// A second start of the app. It may have brought an invite.
        public void ComeForward() =>
            UI(() =>
            {
                if (WindowState == FormWindowState.Minimized)
                    WindowState = FormWindowState.Normal;
                Activate();
                if (Installer.NewInvite(cfg) is TeamServer invite)
                    RunSetup(invite);
            });

        // ---------------- captions on and off ----------------

        void Begin()
        {
            if (SourceForTest != null)
            {
                StartRun();
                return;
            }
            ResumeDownloads();
            StartRun();
            CheckForUpdate(); // never before captions: somebody may be in a meeting already
        }

        void StartRun()
        {
            if (movePercent >= 0)
                return; // starts when the files have arrived
            ClearError();
            running = begun = true;
            btnRun.Text = T.Pause;
            if (source == null)
            {
                var audio = SourceForTest == null ? newAudio(cfg) : new NoSound();
                ICaptionSource s;
                try
                {
                    s = SourceForTest?.Invoke() ?? backend.Create(cfg, audio);
                }
                catch (ServiceException e)
                {
                    audio.Dispose();
                    state = SourceState.Failed;
                    SetError(e.Code, e.Message, false);
                    return;
                }
                source = s;
                state = SourceState.Starting; // what the one before said is over
                int offset = idBase = idMax;
                audio.ProblemChanged += p =>
                    UI(() =>
                    {
                        if (source == s)
                        {
                            soundProblem = p;
                            StatusChanged(p != AudioProblem.None);
                        }
                    });
                s.Event += e =>
                    UI(() =>
                    {
                        if (source == s)
                            OnCaption(e, offset);
                    });
                s.StateChanged += x =>
                    UI(() =>
                    {
                        if (source == s)
                            OnState(x);
                    });
                soundProblem = AudioProblem.None;
            }
            source.Start();
            Redraw();
        }

        sealed class NoSound : IAudioSource
        {
            public event Action<short[]> Frame
            {
                add { }
                remove { }
            }
            public event Action<AudioProblem> ProblemChanged
            {
                add { }
                remove { }
            }

            public void Start() { }

            public void Stop() { }

            public void Dispose() { }
        }

        void StopRun()
        {
            running = false;
            btnRun.Text = T.Resume;
            interim = "";
            loading = null;
            soundProblem = AudioProblem.None;
            source?.Stop();
            Redraw();
        }

        void ToggleRun()
        {
            if (movePercent >= 0)
                return;
            if (running)
                StopRun();
            else
                StartRun();
            Announce(CurrentStatus().Text);
        }

        /// Ends the current source for good; its model programs close in the background.
        void DropSource()
        {
            var s = source;
            source = null;
            if (s == null)
                return;
            s.Stop();
            Task.Run(() =>
            {
                try
                {
                    s.Dispose();
                }
                catch (Exception e)
                {
                    Log.Write("closing the engine: " + e.Message);
                }
            });
        }

        void RestartSource()
        {
            bool was = running;
            DropSource();
            interim = "";
            loading = null;
            if (was)
                StartRun();
        }

        void OnState(SourceState s)
        {
            state = s;
            if (s == SourceState.Listening)
            {
                if (!errorIsTranslation)
                    ClearError();
                if (loading != "translation")
                    loading = null;
            }
            else
                interim = "";
            if (s == SourceState.Connecting || s == SourceState.Reconnecting)
                loading = null; // the server says it again
            StatusChanged(false);
        }

        void OnPower(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.Resume)
                return;
            UI(async () =>
            {
                Log.Write("woke up");
                await Task.Delay(3000); // sound devices and the network come back first
                if (!running || source == null || IsDisposed)
                    return;
                source.Stop();
                source.Start();
            });
        }

        // ---------------- captions ----------------

        void OnCaption(CaptionEvent e, int offset)
        {
            if (e.Id > 0)
                idMax = Math.Max(idMax, e.Id += offset);
            for (int i = 0; i < e.Ids.Length; i++)
                e.Ids[i] += offset;
            switch (e.Kind)
            {
                case CaptionEventKind.Interim:
                    interim = e.Text;
                    break;
                case CaptionEventKind.Final:
                    interim = "";
                    if (!errorIsTranslation)
                        ClearError();
                    if (e.Text.Length > 0)
                        AddSentence(e);
                    break;
                case CaptionEventKind.Translation:
                    if (errorIsTranslation)
                        ClearError();
                    AddTranslation(e);
                    break;
                case CaptionEventKind.Notice:
                    if (e.Code == "loading")
                        loading = e.What;
                    else if (e.Code == "ready")
                    {
                        if (loading == e.What)
                            loading = null;
                    }
                    else if (errorCode != null)
                        break; // it says why
                    else if (e.Code == "slow")
                        Flash(T.Slow(OnThisPc), 15);
                    else if (e.Code == "skipped")
                        Flash(e.What == "translation" ? T.TranslationSkipped : T.Skipped(OnThisPc), 15);
                    break;
                case CaptionEventKind.Error:
                    Log.Write($"error {e.Code}: {e.Detail}");
                    SetError(e.Code, e.Detail, e.What == "translation" || e.Code == ErrorCodes.Translate);
                    break;
            }
            Redraw();
        }

        bool OnThisPc => cfg.Mode == AppMode.ThisPc && cfg.Speech.Provider == Providers.Local;

        void AddSentence(CaptionEvent e)
        {
            var now = DateTime.Now;
            var en = new Entry
            {
                Id = e.Id,
                Original = e.Text,
                Began = e.Began ?? now.AddSeconds(-Math.Min(12, 1 + e.Text.Length / 14.0)),
                Ended = e.Ended ?? now,
            };
            entries.Add(en);
            byId[en.Id] = en;
            transcript[en.Id] = en.ToSentence(); // kept even when translation is off
            unsaved++;
            while (entries.Count > MaxEntries)
            {
                var old = entries[0];
                if (old.Lines != null)
                    lastTotal -= old.Height + gapFor; // dropping the oldest must not move what is on screen
                if (hasSel && (old == selA.E || old == selB.E))
                    ClearSelection();
                byId.Remove(old.Id);
                entries.RemoveAt(0);
            }
        }

        void AddTranslation(CaptionEvent e)
        {
            var parts = e.Ids.Where(byId.ContainsKey).Select(i => byId[i]).ToList();
            if (parts.Count == 0 || parts[0].Id != e.Ids[0])
                return;
            var head = parts[0];
            if (head.Seq > e.Seq)
                return; // an older translation arriving after a merged one
            head.Seq = e.Seq;
            if (parts.Count > 1)
                head.Original = string.Join(" ", parts.Select(p => p.Original));
            head.Ended = parts[parts.Count - 1].Ended;
            head.Translated = e.Text;
            head.SameLanguage = e.Same;
            head.Changed();
            foreach (var p in parts.Skip(1))
            {
                entries.Remove(p);
                byId.Remove(p.Id);
                transcript.Remove(p.Id);
            }
            if (hasSel && parts.Any(p => p == selA.E || p == selB.E))
                ClearSelection(); // the selected text changed
            transcript[head.Id] = head.ToSentence();
        }

        // ---------------- the status line ----------------

        void SetError(string code, string detail, bool translation)
        {
            bool news = code != errorCode;
            errorCode = code;
            errorDetail = detail;
            errorIsTranslation = translation;
            StatusChanged(news);
        }

        void ClearError()
        {
            errorCode = errorDetail = null;
            errorIsTranslation = false;
        }

        void StatusChanged(bool announce)
        {
            Redraw();
            if (announce)
                Announce(CurrentStatus().Text);
        }

        void Flash(string text, int seconds = 4, string folder = null)
        {
            flash = text;
            flashFolder = folder;
            flashUntil = DateTime.Now.AddSeconds(seconds);
            var t = new Timer { Interval = seconds * 1000 + 200 };
            t.Tick += (s, e) =>
            {
                t.Dispose();
                Redraw();
            };
            t.Start();
            StatusChanged(true);
        }

        /// One line, one colour, at most one action.
        (string Text, bool Good, string ActionText, Action Do) CurrentStatus()
        {
            if (updatePercent >= 0)
                return ($"{T.Updating} {updatePercent}%", true, null, null);
            if (movePercent >= 0)
                return ($"{T.MovingModels} {movePercent}%", false, null, null);
            if (DateTime.Now < flashUntil)
                return (flash, state == SourceState.Listening && running, flashFolder != null ? T.OpenFolder : null, () =>
                    ShowInFolder(flashFolder)
                );
            if (!running)
                return update != null ? UpdateStatus(false) : (T.Paused, false, null, (Action)null);
            if (soundProblem != AudioProblem.None && state != SourceState.Failed)
                return (
                    T.Error(soundProblem == AudioProblem.Muted ? ErrorCodes.Muted : ErrorCodes.NoSoundDevice, null),
                    false,
                    T.OpenSoundSettings,
                    () => Open("ms-settings:sound")
                );
            var speechJob =
                cfg.Mode == AppMode.ThisPc && cfg.Speech.Provider == Providers.Local ? backend.Downloads.JobFor(cfg.Speech.Model) : null;
            // a new program for a model that runs arrives in silence
            if (speechJob != null && speechJob.State != JobState.Ready && !backend.Installed(speechJob.Model))
                switch (speechJob.State)
                {
                    case JobState.Failed:
                        return (T.Error(speechJob.ErrorCode, speechJob.Detail), false, T.TryAgain, backend.Downloads.Start);
                    case JobState.Retrying:
                        return (T.Retrying(""), false, null, null);
                    case JobState.Paused:
                        return (T.PausedDownload(T.Size(speechJob.Done)), false, T.ResumeDownload, backend.Downloads.Start);
                    default:
                        return (T.DownloadingSpeech(speechJob.Percent), false, null, null);
                }
            if (errorCode != null)
            {
                var a = ActionFor(errorCode);
                bool again = state != SourceState.Failed && (errorCode == ErrorCodes.Offline || errorCode == ErrorCodes.ServiceDown);
                return (again ? T.WillRetry(T.Error(errorCode, errorDetail)) : T.Error(errorCode, errorDetail), false, a.Text, a.Do);
            }
            switch (state)
            {
                case SourceState.Starting:
                    return (loading == null ? T.Starting : T.LoadingSpeech, false, null, null);
                case SourceState.Loading:
                    return (T.LoadingSpeech, false, null, null);
                case SourceState.Connecting:
                    return (T.Connecting, false, null, null);
                case SourceState.Reconnecting:
                    return (cfg.Mode == AppMode.Team ? T.Reconnecting : T.Retrying(""), false, null, null);
                case SourceState.Failed:
                    return (T.Error(null, null), false, T.TryAgain, RestartSource);
            }
            if (loading != null)
                return (loading == "translation" ? T.LoadingTranslation : T.LoadingSpeech, false, null, null);
            var job = backend.Downloads.Jobs.FirstOrDefault(j =>
                j.Id == "translation" && j.State != JobState.Ready && !backend.Installed(j.Model)
            );
            if (job != null && job.State == JobState.Failed)
                return (T.Error(job.ErrorCode, job.Detail), true, T.TryAgain, backend.Downloads.Start);
            if (job != null && job.State == JobState.Paused && cfg.Translate)
                return (T.PausedDownload(T.Size(job.Done)), true, T.ResumeDownload, backend.Downloads.Start);
            if (job != null && backend.Downloads.Busy)
                return (T.DownloadingTranslation(job.Percent), true, null, null);
            return update != null ? UpdateStatus(true) : (T.Listening, true, null, (Action)null);
        }

        /// Something is wrong now, and the status line says what: also shown in the empty caption area.
        bool Trouble =>
            running
            && !status.Good
            && (soundProblem != AudioProblem.None || errorCode != null || state == SourceState.Failed || status.ActionText != null);

        (string, bool, string, Action) UpdateStatus(bool good) =>
            (
                T.UpdateAvailable(
                    update.Version.ToString(),
                    cfg.Mode == AppMode.Team && Uri.TryCreate(update.Url, UriKind.Absolute, out var from) ? from.Host : ""
                ),
                good,
                T.Update,
                InstallUpdate
            );

        (string Text, Action Do) ActionFor(string code)
        {
            switch (code)
            {
                case ErrorCodes.Auth:
                    return (T.RunSetup, RunSetup);
                case ErrorCodes.ModelMissing:
                case ErrorCodes.RuntimeRemoved:
                case ErrorCodes.DownloadDamaged:
                    return (T.DownloadAgain, RepairModels);
                case ErrorCodes.RuntimeMissing:
                    return (T.Install, InstallRuntime);
                case ErrorCodes.KeyRejected:
                case ErrorCodes.NoCredit:
                case ErrorCodes.ModelNotFound:
                case ErrorCodes.NotAllowed:
                case ErrorCodes.AddressWrong:
                case ErrorCodes.LocalServerOff:
                case ErrorCodes.OutOfMemory:
                case ErrorCodes.ModelFailed:
                case ErrorCodes.RuntimeBlocked:
                case ErrorCodes.TooSlow:
                case ErrorCodes.WrongResult:
                    return (T.OpenSettings, () => OpenSettings("engine"));
                case ErrorCodes.TlsBlocked:
                case ErrorCodes.ProxyLogin:
                    return (T.TryAgain, RestartSource);
                case ErrorCodes.Rejected:
                    if (state != SourceState.Failed)
                        return (T.OpenSettings, () => OpenSettings("engine"));
                    break; // a refused translation: captions go on
            }
            return state == SourceState.Failed ? (T.TryAgain, RestartSource) : (null, (Action)null); // else the app tries again by itself
        }

        // ---------------- models on this PC ----------------

        /// Downloads what the settings need and is not here: after a start, a change, or a setup that was given up.
        void ResumeDownloads()
        {
            var wanted =
                cfg.Mode != AppMode.ThisPc
                    ? new List<Package>()
                    : new[] { backend.Model(cfg.Speech), cfg.Translate ? backend.Model(cfg.Translation) : null }
                        .Where(p => p != null)
                        .ToList();
            foreach (var j in backend.Downloads.Jobs.Where(j => !wanted.Contains(j.Model)).ToList())
                backend.Downloads.Remove(j.Model.Id);
            var missing = wanted.Where(backend.NeedsDownload).ToList();
            foreach (var p in missing)
                backend.Downloads.Add(p);
            if (missing.Count > 0)
                backend.Downloads.Start();
        }

        async void RepairModels()
        {
            var p = backend.Model(errorIsTranslation ? cfg.Translation : cfg.Speech);
            string code = errorCode;
            ClearError();
            if (p != null)
            {
                var old = source;
                source = null;
                interim = "";
                await Task.Run(() =>
                {
                    old?.Dispose();
                    backend.Repair(p, code);
                }); // the model programs hold their files
            }
            if (IsDisposed)
                return;
            ResumeDownloads();
            if (running)
                StartRun();
            Redraw();
        }

        readonly Dictionary<DownloadJob, JobState> seen = new Dictionary<DownloadJob, JobState>(); // reports come several times a second

        void OnDownload(DownloadJob j) =>
            UI(async () =>
            {
                bool news = !seen.TryGetValue(j, out var before) || before != j.State;
                seen[j] = j.State;
                StatusChanged(news && j.State == JobState.Failed);
                if (!news || j.State != JobState.Ready || cfg.Mode != AppMode.ThisPc)
                    return;
                if (j.Model.Id == cfg.Speech.Model && cfg.Speech.Provider == Providers.Local)
                {
                    await Test(j.Model);
                    RestartSource();
                }
                else if (j.Model.Id == cfg.Translation.Model && cfg.Translation.Provider == Providers.Local)
                {
                    await Test(j.Model);
                    if (source != null)
                        source.Translate = false; // on again: loads the new model
                    TranslationChanged();
                    Redraw();
                }
            });

        /// Moves the downloaded models to another folder; captions stop meanwhile, because the model programs hold the files.
        /// Null when done, else what went wrong: then everything is where it was.
        internal async Task<string> MoveModels(string folder)
        {
            movePercent = 0;
            moveTo = folder;
            backend.Downloads.Pause();
            var old = source;
            source = null;
            interim = "";
            Redraw();
            string error = null;
            moveStop = new CancellationTokenSource();
            var stop = moveStop.Token;
            try
            {
                await (
                    moveWork = Task.Run(() =>
                    {
                        old?.Dispose();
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
                                    UI(() =>
                                    {
                                        if (movePercent >= 0)
                                        {
                                            movePercent = p;
                                            Redraw();
                                        }
                                    });
                                }
                            },
                            stop
                        );
                    })
                );
            }
            catch (OperationCanceledException)
            {
                error = "";
            }
            catch (ServiceException e)
            {
                error = T.Error(e.Code, e.Message);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                error = e.Message;
            }
            movePercent = -1;
            if (IsDisposed)
                return error;
            if (error == null)
            {
                var next = cfg.Clone();
                next.ModelHome = folder;
                Apply(next);
            }
            else
            {
                Log.Write("models not moved: " + error);
                ResumeDownloads();
                if (running)
                    StartRun();
                if (error.Length > 0)
                    Flash(error, 15); // the settings may be closed or show another page by now
            }
            Redraw();
            return error;
        }

        /// Finds the device for a model that arrived while captions run. The result is kept in checks.json.
        async Task Test(Package p)
        {
            var results = new CheckResults(backend.Store);
            if (results.Get(p, backend.Catalog, backend.Hardware.Arm64) != null)
                return;
            var check = new LocalCheck(backend.Store, backend.Catalog, backend.Hardware, Log.Write);
            var target = Languages.Get(cfg.TargetLanguage);
            var r = await Task.Run(() => check.RunAsync(p, target, CancellationToken.None));
            if (r.Ok)
                try
                {
                    results.Set(p, backend.Catalog, backend.Hardware.Arm64, r);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    Log.Write(e.Message);
                }
        }

        async void InstallRuntime()
        {
            Flash(T.InstallingRuntime, 60);
            try
            {
                bool ok = await Task.Run(() => VcRuntime.InstallAsync(backend.Hardware.Arm64, CancellationToken.None));
                flashUntil = DateTime.MinValue;
                if (ok)
                    RestartSource();
            }
            catch (ServiceException e)
            {
                flashUntil = DateTime.MinValue;
                SetError(e.Code, e.Message, false);
            }
            Redraw();
        }

        // ---------------- settings ----------------

        void SetTranslate(bool on)
        {
            var p = cfg.Mode == AppMode.ThisPc ? backend.Model(cfg.Translation) : null;
            if (on && !backend.TranslationReady(cfg))
            {
                if (p == null)
                {
                    OpenSettings("engine");
                    return;
                }
                if (movePercent >= 0)
                    return; // the folder is about to change
                if (
                    MessageBox.Show(
                        this,
                        T.TranslationDownloadQuestion(T.Size(backend.Store.Remaining(p))),
                        T.AppName,
                        MessageBoxButtons.OKCancel,
                        MessageBoxIcon.Question
                    ) != DialogResult.OK
                )
                    return;
                backend.Downloads.Add(p);
                backend.Downloads.Start();
            }
            else if (!on && p != null)
                backend.Downloads.Remove(p.Id); // what arrived of it stays for the next time
            cfg.Translate = on;
            TranslationChanged();
            SaveLayout();
            Announce(on ? T.TranslationOn : T.TranslationOff);
            Redraw();
        }

        /// Hands the choice on to the running captions. While the model is still being downloaded translation waits for it.
        void TranslationChanged()
        {
            if (!cfg.Translate && errorIsTranslation)
                ClearError();
            bool on = cfg.Translate && backend.TranslationReady(cfg);
            if (source != null && source.Translate != on)
                source.Translate = on;
            UpdateTranslateButton();
        }

        void SetFontSize(float size)
        {
            cfg.FontSize = Math.Max(Settings.MinFont, Math.Min(Settings.MaxFont, size));
            FitText();
            SaveLayout();
            Announce(T.TextSize + " " + cfg.FontSize.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture));
            Redraw();
        }

        void SetOpacity(int percent, bool save)
        {
            cfg.Opacity = Math.Max(Settings.MinOpacity, Math.Min(100, percent));
            if (save)
            {
                SaveLayout();
                Announce(T.Opacity(cfg.Opacity));
            } // not while the slider is dragged
            Redraw();
        }

        void SaveLayout()
        {
            var r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            cfg.Bounds = new[] { r.X, r.Y, r.Width, r.Height };
            App.SaveSettings(cfg);
        }

        Ui.SettingsWindow settingsWindow;

        void OpenSettings(string page = null)
        {
            if (settingsWindow != null)
            {
                settingsWindow.Activate();
                if (page != null)
                    settingsWindow.GoTo(page);
                return;
            }
            settingsWindow = new Ui.SettingsWindow(
                backend,
                () => cfg,
                Apply,
                new Ui.SettingsActions
                {
                    RunSetup = RunSetup,
                    ResetWindow = ResetWindow,
                    HideFromCapture = HideFromCapture,
                    ResetAll = ResetAll,
                    MoveModels = f => move = MoveModels(f),
                    Moving = () => movePercent >= 0 ? move : null,
                    MovePercent = () => movePercent,
                    CancelMove = () => moveStop?.Cancel(),
                    TryAgain = () =>
                    {
                        if (state == SourceState.Failed)
                        {
                            ClearError();
                            RestartSource();
                        }
                    },
                    Stopped = () => state == SourceState.Failed,
                    RestartCaptions = RestartSource,
                    Announce = Announce,
                }
            );
            new System.Windows.Interop.WindowInteropHelper(settingsWindow).Owner = Handle; // stays above the always-on-top captions
            System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(settingsWindow);
            settingsWindow.Closed += (s, e) =>
            {
                settingsWindow = null;
                Activate();
            };
            if (page != null)
                settingsWindow.GoTo(page);
            settingsWindow.Show();
        }

        /// Everything that decides where sound goes and what makes the captions.
        static string EngineKey(Settings s) =>
            string.Join(
                "|",
                s.Mode,
                s.Team?.Host,
                s.Team?.Port,
                s.Team?.Token,
                s.Team?.CertSha256,
                s.Speech.Provider,
                s.Speech.Model,
                s.Speech.BaseUrl,
                s.Translation.Provider,
                s.Translation.Model,
                s.Translation.BaseUrl,
                string.Join(",", s.Keys.OrderBy(k => k.Key).Select(k => k.Key + "=" + k.Value)),
                s.SpokenLanguage,
                s.TargetLanguage,
                s.LiveTextWithApi,
                s.ModelHome,
                s.Device,
                s.SoundDevice
            );

        void Apply(Settings next)
        {
            bool engine = EngineKey(next) != EngineKey(cfg),
                autostart = next.StartWithWindows != cfg.StartWithWindows;
            bool updates = Updates.Source(next, App.Repository) != Updates.Source(cfg, App.Repository);
            next.Bounds = cfg.Bounds;
            if (next.UiLanguage != cfg.UiLanguage)
                T.Language = next.UiLanguage; // else the one of the command line stays
            cfg = next;
            if (autostart)
                Installer.StartWithWindows(cfg.StartWithWindows);
            backend.UseFolder(cfg.ModelHome);
            RefreshTexts();
            FitText();
            SaveLayout();
            if (engine)
            {
                ResumeDownloads();
                RestartSource();
            }
            else
                TranslationChanged();
            if (updates)
            {
                update = null;
                CheckForUpdate();
            } // the offer came from the place that was left
            Redraw();
        }

        void RunSetup() => RunSetup(null);

        bool settingUp;

        void RunSetup(TeamServer invite)
        {
            if (settingUp || movePercent >= 0)
                return;
            settingsWindow?.Close();
            if (settingsWindow != null)
                return; // the user went back to a change that is not applied yet
            settingUp = true;
            var setup = new Ui.SetupWindow(backend, cfg.Clone(), invite);
            new System.Windows.Interop.WindowInteropHelper(setup).Owner = Handle;
            bool done;
            try
            {
                done = setup.ShowDialog() == true;
            }
            finally
            {
                settingUp = false;
            }
            if (invite != null)
                Installer.ForgetPendingInvite();
            if (!done)
            {
                ResumeDownloads();
                return;
            } // setup may have stopped or changed them
            Apply(setup.Result);
            if (source == null || !running)
                StartRun();
            else if (state == SourceState.Failed)
                RestartSource(); // the same settings, and what had ended the captions is repaired
        }

        void ResetAll()
        {
            if (!UnsavedAnswered())
                return;
            DropSource();
            if (cfg.StartWithWindows)
                Installer.StartWithWindows(false);
            cfg = new Settings { ModelHome = cfg.ModelHome, InvitesUsed = cfg.InvitesUsed };
            App.SaveSettings(cfg);
            try
            {
                File.Delete(AppPaths.SettingsFile + ".damaged");
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log.Write(e.Message);
            } // holds the keys too
            resetting = answered = App.Restart = true;
            Close();
        }

        bool resetting;

        // ---------------- saving ----------------

        static string Documents => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string SaveFolder => cfg.SaveFolder.Length > 0 ? cfg.SaveFolder : Documents;

        // the same digits and calendar on every PC: a Thai Windows would write the year 2569
        static string Stamp(string format) => DateTime.Now.ToString(format, System.Globalization.CultureInfo.InvariantCulture);

        string SaveTitle => T.TranscriptPrefix + " " + Stamp("yyyy-MM-dd HH:mm");
        string SaveName => T.TranscriptPrefix + "_" + Stamp("yyyyMMdd_HHmm");

        bool SaveTranscript(string folder = null)
        {
            if (transcript.Count == 0)
            {
                Flash(T.NothingToSave);
                return true;
            }
            try
            {
                string path = Transcript.Save(folder ?? SaveFolder, SaveName, cfg.SaveFormat, transcript.Values.ToList(), SaveTitle);
                unsaved = 0;
                Flash(T.Saved(Path.GetFileName(path)), 8, path);
                return true;
            }
            catch (Exception e)
                when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException)
            {
                Flash(T.SaveFailed(e.Message), 10);
                return false;
            }
        }

        void SaveAs()
        {
            if (transcript.Count == 0)
            {
                Flash(T.NothingToSave);
                return;
            }
            using (
                var d = new System.Windows.Forms.SaveFileDialog
                {
                    Filter = "TXT (*.txt)|*.txt|SRT (*.srt)|*.srt|Markdown (*.md)|*.md",
                    FilterIndex = Array.IndexOf(Transcript.Formats, cfg.SaveFormat) + 1,
                    InitialDirectory = SaveFolder,
                    FileName = SaveName,
                    AddExtension = true,
                }
            )
            {
                if (d.ShowDialog(this) != DialogResult.OK)
                    return;
                try
                {
                    Transcript.Write(d.FileName, transcript.Values.ToList(), SaveTitle);
                    unsaved = 0;
                    Flash(T.Saved(Path.GetFileName(d.FileName)), 8, d.FileName);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    Flash(T.SaveFailed(e.Message), 10);
                }
            }
        }

        static void ShowInFolder(string path)
        {
            try
            {
                Process.Start("explorer.exe", "/select,\"" + path + "\"");
            }
            catch (Exception e)
            {
                Log.Write(e.Message);
            }
        }

        internal static void Open(string address)
        {
            try
            {
                Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
            }
            catch (Exception e)
            {
                Log.Write("cannot open " + address + ": " + e.Message);
            }
        }

        bool ManyUnsaved => cfg.AskToSave && unsaved >= 20; // about two minutes of talk: worth one question
        bool answered; // the question was asked before the window closes

        /// False when the user wants to stay.
        bool UnsavedAnswered()
        {
            if (!ManyUnsaved)
                return true;
            var answer = MessageBox.Show(
                this,
                T.UnsavedQuestion(unsaved),
                T.AppName,
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question
            );
            return answer == DialogResult.No || answer == DialogResult.Yes && SaveTranscript();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!answered && e.CloseReason == CloseReason.UserClosing)
            {
                if (!UnsavedAnswered())
                {
                    e.Cancel = true;
                    return;
                }
            }
            // Windows shuts down, or a newer version or the uninstaller closes the app: nobody can wait for an answer
            else if (!answered && ManyUnsaved && !SaveTranscript() && cfg.SaveFolder.Length > 0)
                SaveTranscript(Documents);
            base.OnFormClosing(e);
            settingsWindow?.CloseNow();
            if (!resetting)
                SaveLayout();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            var s = source;
            source = null;
            s?.Dispose(); // here, not in the background: the model programs have to be gone when the app is
            moveStop?.Cancel(); // the models stay where they were
            try
            {
                moveWork?.Wait(10000);
            }
            catch (AggregateException) { }
            if (movePercent >= 0 && moveWork?.Status == TaskStatus.RanToCompletion)
            {
                cfg.ModelHome = moveTo;
                App.SaveSettings(cfg);
            } // too late to stop it
            base.OnFormClosed(e);
        }

        // ---------------- updates ----------------

        async void CheckForUpdate()
        {
            string today = Stamp("yyyy-MM-dd");
            if (!cfg.CheckForUpdates || (cfg.Mode != AppMode.Team && cfg.UpdateChecked == today))
                return;
            var found = await Task.Run(() =>
                Updates.CheckAsync(cfg, App.Repository, App.ReleaseFile, App.Version, Log.Write, CancellationToken.None)
            );
            cfg.UpdateChecked = today;
            if (found == null || IsDisposed)
                return;
            update = found;
            Redraw();
        }

        async void InstallUpdate()
        {
            var u = update;
            if (u == null || updatePercent >= 0)
                return;
            string next = Installer.ThisExe + ".new";
            updatePercent = 0;
            Redraw();
            try
            {
                await Task.Run(() =>
                    Updates.DownloadAsync(
                        u,
                        next,
                        p =>
                            UI(() =>
                            {
                                if (updatePercent >= 0)
                                {
                                    updatePercent = p;
                                    Redraw();
                                }
                            }),
                        CancellationToken.None
                    )
                );
                // a signed program is only replaced by one with the same signer
                if (Signature.Valid(Installer.ThisExe) && !Signature.SameSigner(Installer.ThisExe, next))
                    throw new ServiceException(ErrorCodes.DownloadDamaged, "the update is not signed by the same publisher");
                updatePercent = -1;
                if (IsDisposed)
                    return;
                Redraw();
                if (!UnsavedAnswered())
                {
                    File.Delete(next);
                    return;
                } // stays; the offer does too
                Installer.Replace(next);
                Log.Write($"updated {App.Version} -> {u.Version}");
                answered = App.Restart = true;
                Close();
            }
            catch (Exception e)
            {
                Log.Write("update failed: " + e.Message);
                try
                {
                    File.Delete(next);
                }
                catch (Exception) { }
                updatePercent = -1;
                update = null;
                Flash(T.UpdateFailed, 10);
            }
        }
    }
}
