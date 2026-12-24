using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Engine;
using DeskCaption.Models;
using DeskCaption.Platform;
using DeskCaption.Services;
using DeskCaption.Speech;

namespace DeskCaption.Local
{
    /// A downloaded model running in its own process. Starts on demand, restarts after a crash, and moves from the graphics
    /// card to the processor when the card fails twice, so captions go on whatever a driver does.
    public sealed class LocalModel : IDisposable
    {
        public Package Model { get; }

        /// Where it runs: "cpu" or a device name. Changes when the graphics card fails.
        public string Device { get; private set; }

        /// Why it left the graphics card, or null.
        public string FellBack { get; private set; }

        readonly Store store;
        readonly Package engine;
        string programs; // folder of the engine that runs
        readonly Hardware hardware;
        readonly Action<string> log;
        readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        ChildServer server;
        Tuple<ChildServer, ApiClient> live; // the last one that answered, and the way to ask it
        ChildServer crashed; // the last one that was counted
        int crashes;
        readonly Stopwatch sinceAnswer = new Stopwatch();
        volatile bool disposed;

        /// Asked for the device whenever the server starts: the device test may finish while captions already run.
        public Func<string> PickDevice;

        /// Told when the model moved to the processor, so the next start goes there at once.
        public Action<LocalModel> MovedToProcessor;

        /// Allow moving to the processor; the device test turns it off to see each device's own result.
        public bool MayFallBack = true;

        public LocalModel(Package model, Store store, string device, Hardware hardware, Action<string> log = null, Catalog catalog = null)
        {
            Model = model;
            this.store = store;
            this.hardware = hardware;
            this.log = log ?? (_ => { });
            engine = (catalog ?? Catalog.BuiltIn).EngineFor(model, hardware.Arm64);
            // whisper.cpp has no Vulkan build for Windows
            Device = string.IsNullOrEmpty(device) || model.Engine == "whisper" ? Devices.Cpu : device;
        }

        public bool Ready => live?.Item1.Ready == true;
        internal int ProcessId => server.ProcessId;

        public async Task EnsureAsync(CancellationToken ct)
        {
            if (Ready)
                return;
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (Ready)
                    return;
                if (disposed)
                    throw new OperationCanceledException();
                if (PickDevice != null && FellBack == null && Model.Engine != "whisper")
                    Device = PickDevice() is string d && d.Length > 0 ? d : Devices.Cpu;
                while (true)
                {
                    try
                    {
                        await StartAsync(ct).ConfigureAwait(false);
                        return;
                    }
                    catch (ServiceException e)
                        when (Device != Devices.Cpu && MayFallBack && (e.Code == ErrorCodes.ModelFailed || e.Code == ErrorCodes.OutOfMemory)
                        )
                    {
                        ToProcessor(e.Message);
                    }
                }
            }
            finally
            {
                gate.Release();
            }
        }

        void ToProcessor(string why)
        {
            log($"{Model.Id}: {Device} failed ({why}); using the processor");
            FellBack = why;
            Device = Devices.Cpu;
            crashes = 0;
            MovedToProcessor?.Invoke(this);
        }

        async Task StartAsync(CancellationToken ct)
        {
            if (!store.Installed(Model))
                throw new ServiceException(ErrorCodes.ModelMissing, Model.Id + " is not downloaded");
            programs = store.EngineToRun(engine);
            if (programs == null)
                throw new ServiceException(ErrorCodes.RuntimeRemoved, "missing: " + string.Join(", ", store.MissingEngineFiles(engine)));
            server?.Dispose();
            string key = Random(24),
                path = "/" + Random(12);
            var s = Model.Engine == "whisper" ? Whisper(path) : Llama(key);
            server = s;
            await s.EnsureAsync(ct).ConfigureAwait(false);
            sinceAnswer.Restart();
            live = Tuple.Create(
                s,
                new ApiClient(
                    new Provider
                    {
                        Id = "local",
                        Key = KeyUse.None,
                        OnThisPc = true,
                        Speech = new SpeechApi { Format = "json" },
                        Chat = new ChatApi(),
                    },
                    s.Url + (Model.Engine == "whisper" ? path : ""),
                    Model.Engine == "whisper" ? "" : key
                )
            );
        }

        static string Random(int bytes)
        {
            var b = new byte[bytes];
            using (var r = RandomNumberGenerator.Create())
                r.GetBytes(b);
            return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();
        }

        /// Cores for one model: the video being captioned and the other model need the rest.
        int Threads => Math.Max(2, Math.Min(8, hardware.Cores > 4 ? hardware.Cores - 2 : hardware.Cores));

        ChildServer Llama(string key)
        {
            string exe = Path.Combine(programs, "llama-server.exe");
            string device = "none";
            if (Device != Devices.Cpu)
            {
                var d = Devices.List(exe, hardware, log).Find(x => string.Equals(x.Name, Device, StringComparison.OrdinalIgnoreCase));
                if (d == null)
                    throw new ServiceException(ErrorCodes.ModelFailed, Device + " is not available");
                device = d.Id;
            }
            var a = new List<string>
            {
                "-m",
                store.PathOf(Model),
                "--host",
                "127.0.0.1",
                "--device",
                device,
                "-sm",
                "none",
                "-ngl",
                device == "none" ? "0" : "all",
                "--fit",
                "off",
                "-np",
                "1",
                "-cram",
                "0",
                "--threads",
                Threads.ToString(),
                "--sleep-idle-seconds",
                SleepAfter.ToString(),
                "--no-ui",
                "--no-slots",
                "--cors-origins",
                "localhost",
                "--offline",
            };
            if (Model.Kind == PackageKind.Speech)
            {
                a.AddRange(new[] { "--mmproj", store.PathOf(Model, 1) });
                if (device == "none")
                    a.Add("--no-mmproj-offload");
            }
            else
                a.AddRange(new[] { "-c", "2048", "--reasoning", "off" });
            var s = new ChildServer(
                "llama-server " + Model.Id,
                exe,
                port => new List<string>(a) { "--port", port.ToString() },
                (port, ct) => Health(port, ct),
                log
            );
            // a llama.cpp the user configured for themselves must not change this one: its settings come from these places
            Directory.CreateDirectory(store.NoConfig);
            s.Environment["APPDATA"] = s.Environment["PROGRAMDATA"] = store.NoConfig;
            s.Environment["LLAMA_API_KEY"] = key;
            s.RemoveEnvironment = Devices.IsForeignSetting;
            return s;
        }

        /// whisper-server has no key: a random path keeps web pages and other programs out. It reads its arguments in the
        /// system code page, so it starts in the model's folder and gets a plain file name. It also loads libraries it finds
        /// there, and that folder may be open to other users of the PC: with one in it, the program does not start.
        ChildServer Whisper(string path)
        {
            if (Directory.EnumerateFiles(store.Folder(Model), "*.dll").Any())
                throw new ServiceException(ErrorCodes.ModelMissing, "a library that does not belong there is in the folder of " + Model.Id);
            Directory.CreateDirectory(Path.Combine(store.Folder(Model), "public")); // it serves files from a folder: give it an empty one
            return new ChildServer(
                "whisper-server " + Model.Id,
                Path.Combine(programs, "whisper-server.exe"),
                port =>
                    new[]
                    {
                        "--host",
                        "127.0.0.1",
                        "--port",
                        port.ToString(),
                        "--request-path",
                        path,
                        "-m",
                        Model.Files[0].Name,
                        "-l",
                        "auto",
                        "-t",
                        Threads.ToString(),
                        "-ng",
                        "--public",
                        "public",
                    },
                (port, ct) => Health(port, ct, path),
                log
            )
            {
                WorkingDirectory = store.Folder(Model),
            };
        }

        static readonly HttpClient Http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };

        static async Task<bool> Health(int port, CancellationToken ct, string path = "")
        {
            try
            {
                using (var r = await Http.GetAsync($"http://127.0.0.1:{port}{path}/health", ct).ConfigureAwait(false))
                    return r.IsSuccessStatusCode;
            }
            catch (HttpRequestException)
            {
                return false;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return false;
            }
        }

        /// llama-server unloads its model after this many seconds without work, and loads it again for the next request.
        const int SleepAfter = 600;

        /// How long to wait for an answer. Loading 5 GB again took 46 seconds from a hard disk: that is no reason to stop the program.
        internal static TimeSpan Patience(TimeSpan timeout, TimeSpan sinceAnswer) =>
            sinceAnswer.TotalSeconds < 0.95 * SleepAfter
                ? timeout
                : TimeSpan.FromTicks(Math.Max(timeout.Ticks, TimeSpan.FromMinutes(3).Ticks));

        /// One request; the server is started, or restarted after a crash, as needed.
        public async Task<Dictionary<string, object>> SendAsync(string path, Func<HttpContent> body, TimeSpan timeout, CancellationToken ct)
        {
            for (int attempt = 0; ; attempt++)
            {
                await EnsureAsync(ct).ConfigureAwait(false);
                var (s, api) = live;
                try
                {
                    var patience = Model.Engine == "whisper" ? timeout : Patience(timeout, sinceAnswer.Elapsed);
                    var d = await api.SendAsync(HttpMethod.Post, path, body(), patience, ct).ConfigureAwait(false);
                    crashes = 0;
                    sinceAnswer.Restart();
                    return d;
                }
                catch (ServiceException e) when (!disposed && (e.Code == ErrorCodes.LocalServerOff || e.Code == ErrorCodes.ServiceDown))
                {
                    bool hung = s.Running;
                    log(
                        $"{Model.Id} on {Device}: {(hung ? "no usable answer" : "the server stopped")} ({e.Message}){Environment.NewLine}{s.LastOutput}"
                    );
                    s.Stop(); // a hanging driver does not recover by itself
                    if (Interlocked.Exchange(ref crashed, s) != s)
                        crashes++; // one crash may end several requests
                    if (crashes >= 2 && Device != Devices.Cpu && MayFallBack)
                        ToProcessor("stopped twice");
                    else if (crashes >= 4)
                        throw new ServiceException(ErrorCodes.ModelFailed, e.Message, inner: e);
                    if (attempt >= 2)
                        throw new ServiceException(ErrorCodes.ModelFailed, e.Message, transient: true, inner: e);
                }
            }
        }

        public void Dispose()
        {
            disposed = true;
            server?.Dispose();
        }
    }

    public sealed class LocalRecognizer : ISpeechRecognizer
    {
        public readonly LocalModel Model;

        /// Generous: a slow PC is handled by skipping, not by giving up on a sentence halfway.
        public TimeSpan Timeout = TimeSpan.FromSeconds(60);

        public LocalRecognizer(LocalModel model)
        {
            Model = model;
        }

        public bool Ready => Model.Ready;

        public void Dispose() => Model.Dispose();

        /// Loads and runs once: the first run reads the file from disk and, on a graphics card, compiles for seconds.
        public async Task PrepareAsync(CancellationToken ct)
        {
            await Model.EnsureAsync(ct).ConfigureAwait(false);
            await RecognizeAsync(new float[Audio.SileroVad.SampleRate], "en", false, ct).ConfigureAwait(false);
        }

        public async Task<SpeechResult> RecognizeAsync(float[] audio, string language, bool final, CancellationToken ct)
        {
            var wav = Wav.Encode(audio);
            if (Model.Model.Engine == "whisper")
            {
                var w = await Model
                    .SendAsync(
                        "/inference",
                        () =>
                            ApiRecognizer.Multipart(
                                wav,
                                ("language", string.IsNullOrEmpty(language) ? "auto" : language),
                                ("response_format", "verbose_json"),
                                ("temperature", "0"),
                                ("temperature_inc", final ? "0.2" : "0"),
                                ("no_language_probabilities", "true"),
                                ("token_timestamps", "false"),
                                ("suppress_nst", "true")
                            ),
                        Timeout,
                        ct
                    )
                    .ConfigureAwait(false);
                return ApiRecognizer.Read(w, language);
            }
            // The language is written into the model's prompt as is: only names it knows, and nothing to let it detect.
            if (!string.IsNullOrEmpty(language) && !Model.Model.Understands(language))
                language = null;
            var fields = new List<(string, string)> { ("response_format", "json"), ("temperature", "0"), ("max_tokens", "256") };
            if (!string.IsNullOrEmpty(language))
                fields.Add(("language", language));
            var d = await Model
                .SendAsync("/v1/audio/transcriptions", () => ApiRecognizer.Multipart(wav, fields.ToArray()), Timeout, ct)
                .ConfigureAwait(false);
            return ApiRecognizer.Read(d, language);
        }
    }

    /// Hy-MT3: a translation model with its own fixed prompt and no system message.
    public sealed class LocalTranslator : Translation.ITranslator
    {
        public readonly LocalModel Model;
        readonly Config.Language target;
        public TimeSpan Timeout = TimeSpan.FromSeconds(60);

        public LocalTranslator(LocalModel model, Config.Language target)
        {
            Model = model;
            this.target = target;
        }

        public bool Ready => Model.Ready;

        public void Dispose() => Model.Dispose();

        public async Task PrepareAsync(CancellationToken ct)
        {
            await Model.EnsureAsync(ct).ConfigureAwait(false);
            await TranslateAsync(new Translation.TranslationRequest { Text = "Hello." }, ct).ConfigureAwait(false);
        }

        public async Task<string> TranslateAsync(Translation.TranslationRequest r, CancellationToken ct)
        {
            var body = new Dictionary<string, object>
            {
                ["messages"] = new[]
                {
                    new Dictionary<string, object> { ["role"] = "user", ["content"] = Translation.TranslationPrompt.HyMt(r, target) },
                },
                ["temperature"] = 0,
                ["repeat_penalty"] = 1.05,
                ["max_tokens"] = 400,
            };
            var d = await Model.SendAsync("/v1/chat/completions", () => ApiClient.JsonContent(body), Timeout, ct).ConfigureAwait(false);
            string text = Translation.ChatTranslator.Text(d);
            return Translation.TranslationPrompt.Clean(text, r.Text);
        }
    }
}
