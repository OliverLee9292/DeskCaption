using System;
using System.Collections.Generic;
using System.Linq;
using DeskCaption.Audio;
using DeskCaption.Config;
using DeskCaption.Local;
using DeskCaption.Models;
using DeskCaption.Platform;
using DeskCaption.Services;
using DeskCaption.Speech;
using DeskCaption.Translation;

namespace DeskCaption.Engine
{
    /// Turns settings into running parts: a team server, or speech and translation on this PC with a downloaded model or a
    /// service each. The one place that knows which settings lead where.
    public sealed class Backend : IDisposable
    {
        public readonly Catalog Catalog;
        public readonly Hardware Hardware;
        public readonly string Version;
        public Usage Usage { get; }
        public Store Store { get; private set; }
        public DownloadQueue Downloads { get; private set; }

        /// Something about a download changed, also after the folder was changed. Raised on background threads.
        public event Action<DownloadJob> DownloadChanged;
        readonly Action<string> log;
        readonly string home;

        /// <param name="home">Folder of the programs and test results; null = the app's own.</param>
        public Backend(
            Settings s,
            string version,
            Hardware hardware = null,
            Catalog catalog = null,
            Action<string> log = null,
            string home = null
        )
        {
            this.home = home ?? AppPaths.Home;
            this.log = log ?? Log.Write;
            Version = version;
            Catalog = catalog ?? Catalog.BuiltIn;
            Hardware = hardware ?? Hardware.Detect();
            Usage = new Usage();
            UseFolder(s.ModelHome);
            foreach (var p in Catalog.Packages.Where(p => p.Kind == PackageKind.Engine))
                Store.RemoveOldEngines(p);
        }

        /// Points the model store somewhere else; a running download stops.
        public void UseFolder(string models)
        {
            var next = new Store(models, null, log, home);
            if (Store != null && string.Equals(next.Home, Store.Home, StringComparison.OrdinalIgnoreCase))
                return;
            Downloads?.Dispose();
            Store = next;
            Downloads = new DownloadQueue(Store, Catalog, Hardware.Arm64, log);
            Downloads.Changed += j => DownloadChanged?.Invoke(j);
        }

        public Package Model(ServiceChoice c) => c.Provider == Providers.Local ? Catalog.Get(c.Model) : null;

        /// Something of a model is in the folder, perhaps only a part of a file.
        public bool HasModelFiles => Catalog.Packages.Any(p => p.Kind != PackageKind.Engine && Store.Remaining(p) < p.Size);

        /// The model can run now.
        public bool Installed(Package p) => Store.Installed(p) && Store.EngineToRun(Catalog.EngineFor(p, Hardware.Arm64)) != null;

        /// Something is still to download, if only a newer version of the program that runs it.
        public bool NeedsDownload(Package p) => !Store.Installed(p) || !Store.Installed(Catalog.EngineFor(p, Hardware.Arm64));

        /// Before a download of something that cannot be used although all files are here: the damaged part has to go first.
        public void Repair(Package p, string error)
        {
            if (NeedsDownload(p))
                return;
            Downloads.Remove(p.Id);
            var damaged = error == ErrorCodes.RuntimeRemoved ? Catalog.EngineFor(p, Hardware.Arm64) : p;
            try
            {
                Store.Remove(damaged);
            }
            catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException)
            {
                log($"{damaged.Id} is damaged and could not be removed: {e.Message}");
            }
        }

        /// The device the user fixed, else what the test found, else the processor, which always works.
        public string DeviceFor(Settings s, Package p)
        {
            if (!string.IsNullOrEmpty(s.Device))
                return s.Device;
            var r = new CheckResults(Store).Get(p, Catalog, Hardware.Arm64);
            return r != null && r.Ok ? r.Device : Devices.Cpu;
        }

        LocalModel Local(Settings s, Package p) =>
            new LocalModel(p, Store, Devices.Cpu, Hardware, log, Catalog)
            {
                PickDevice = () => DeviceFor(s, p),
                MovedToProcessor = m =>
                {
                    try
                    {
                        new CheckResults(Store).Set(
                            p,
                            Catalog,
                            Hardware.Arm64,
                            new DeviceResult
                            {
                                Model = p.Id,
                                Device = Devices.Cpu,
                                Detail = "the graphics device failed: " + m.FellBack,
                            }
                        );
                    }
                    catch (Exception e)
                    {
                        log("test result not saved: " + e.Message);
                    }
                },
            };

        /// A service that can do it; false for "none" and for one this version does not know.
        static bool Translates(ServiceChoice c) => Providers.Get(c.Provider)?.Translates == true;

        static string ModelOf(ServiceChoice c, string standard) => string.IsNullOrEmpty(c.Model) ? standard : c.Model;

        public ISpeechRecognizer Recognizer(Settings s)
        {
            if (s.Speech.Provider == Providers.Local)
            {
                var p = Model(s.Speech);
                return p == null ? (ISpeechRecognizer)new Missing() : new LocalRecognizer(Local(s, p));
            }
            if (Providers.Get(s.Speech.Provider)?.Speech == null)
                return new Missing();
            var api = new ApiClient(s.Speech, s.KeyFor(Providers.KeyName(s.Speech)));
            return new ApiRecognizer(api, ModelOf(s.Speech, api.Provider.Speech.Model), Usage);
        }

        /// Null when translation is not set up.
        public ITranslator Translator(Settings s)
        {
            var target = Languages.Get(s.TargetLanguage);
            if (s.Translation.Provider == Providers.Local)
            {
                var p = Model(s.Translation);
                return p == null ? null : new LocalTranslator(Local(s, p), target);
            }
            if (!Translates(s.Translation))
                return null;
            var api = new ApiClient(s.Translation, s.KeyFor(Providers.KeyName(s.Translation)));
            return api.Provider.Kind == ApiKind.DeepL
                ? (ITranslator)new DeepLTranslator(api, target, Usage)
                : new ChatTranslator(api, ModelOf(s.Translation, api.Provider.Chat.Model), target, Usage);
        }

        internal EngineOptions Options(Settings s)
        {
            var o = new EngineOptions
            {
                SpokenLanguage = s.SpokenLanguage.Length > 0 ? s.SpokenLanguage : null,
                TargetLanguage = s.TargetLanguage,
                ParallelTranslations = s.Translation.Provider == Providers.Local ? 1 : 3,
            };
            if (s.Speech.Provider != Providers.Local)
                o.Segmenter.InterimEverySec = s.LiveTextWithApi ? 1.5 : 0;
            else if (
                Model(s.Speech) is Package p
                && new CheckResults(Store).Get(p, Catalog, Hardware.Arm64) is DeviceResult r
                && r.Speed > 0
                && !r.Live
            )
                o.Segmenter.InterimEverySec = 0;
            return o;
        }

        public ICaptionSource Create(Settings s, IAudioSource audio)
        {
            if (s.Mode == AppMode.Team)
                return new ServerCaptionSource(s.Team, audio, Version, s.TargetLanguage, log) { Translate = s.Translate };
            return new CaptionEngine(audio, Recognizer(s), Translator(s), Options(s), null, log)
            {
                Translate = s.Translate && TranslationReady(s),
            };
        }

        sealed class Silence : IAudioSource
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

        /// Connects to a team server once. Null when it welcomed us, else an error code; ErrorCodes.Offline = no answer.
        public async System.Threading.Tasks.Task<string> TryTeamAsync(TeamServer team, System.Threading.CancellationToken ct)
        {
            var result = new System.Threading.Tasks.TaskCompletionSource<string>(
                System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously
            );
            using (var limit = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(ct))
            using (var s = new ServerCaptionSource(team, new Silence(), Version, null, log))
            {
                s.StateChanged += x =>
                {
                    if (x == SourceState.Listening)
                        result.TrySetResult(null);
                };
                s.Event += e =>
                {
                    if (
                        e.Kind == CaptionEventKind.Error
                        && (e.Code == ErrorCodes.Auth || e.Code == ErrorCodes.Busy || e.Code == ErrorCodes.TlsBlocked)
                    )
                        result.TrySetResult(e.Code == ErrorCodes.Busy ? null : e.Code);
                }; // full right now, but ours
                limit.CancelAfter(TimeSpan.FromSeconds(12));
                using (limit.Token.Register(() => result.TrySetResult(ErrorCodes.Offline)))
                {
                    s.Start();
                    return await result.Task.ConfigureAwait(false);
                }
            }
        }

        /// Translation can be switched on right away.
        public bool TranslationReady(Settings s) =>
            s.Mode == AppMode.Team
            || (s.Translation.Provider == Providers.Local ? Model(s.Translation) is Package p && Installed(p) : Translates(s.Translation));

        public void Dispose()
        {
            Downloads.Dispose();
            Usage.Dispose();
        }

        /// Settings that name a model or service this version does not know, or a service that cannot do speech.
        sealed class Missing : ISpeechRecognizer
        {
            public bool Ready => false;

            public System.Threading.Tasks.Task PrepareAsync(System.Threading.CancellationToken ct) =>
                throw new ServiceException(ErrorCodes.ModelMissing, "no speech model chosen");

            public System.Threading.Tasks.Task<SpeechResult> RecognizeAsync(
                float[] audio,
                string language,
                bool final,
                System.Threading.CancellationToken ct
            ) => throw new ServiceException(ErrorCodes.ModelMissing, "no speech model chosen");

            public void Dispose() { }
        }
    }
}
