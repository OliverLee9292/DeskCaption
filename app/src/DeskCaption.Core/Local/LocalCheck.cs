using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Audio;
using DeskCaption.Config;
using DeskCaption.Engine;
using DeskCaption.Models;
using DeskCaption.Platform;
using DeskCaption.Services;
using DeskCaption.Speech;
using DeskCaption.Translation;

namespace DeskCaption.Local
{
    /// How a model did on one device of this PC.
    public sealed class DeviceResult
    {
        public string Model,
            Device,
            ErrorCode,
            Detail = "",
            Text = "";

        /// Speech: processing time divided by the length of the sound. Translation: seconds for one sentence.
        public double Speed;
        public bool Ok => ErrorCode == null;

        /// Fast enough that captions keep up with speech.
        public bool KeepsUp(PackageKind kind) => Ok && Speed <= (kind == PackageKind.Speech ? 0.5 : 2.5);

        /// So fast that looking for a faster device is not worth the wait.
        public bool Comfortable(PackageKind kind) => Ok && Speed <= (kind == PackageKind.Speech ? 0.25 : 1.5);

        /// Fast enough to also show text while a sentence is being spoken.
        public bool Live => Ok && Speed <= 0.3;
    }

    /// Runs each model on this PC with a known sentence, because nothing in a hardware list tells whether a driver works:
    /// some graphics drivers crash and some return wrong text without an error.
    public sealed class LocalCheck
    {
        readonly Store store;
        readonly Catalog catalog;
        readonly Hardware hardware;
        readonly Action<string> log;
        public TimeSpan Limit = TimeSpan.FromSeconds(90); // per device; a first Vulkan start compiles shaders
        internal Func<Package, string, ISpeechRecognizer> NewRecognizer;
        internal Func<Package, string, Language, ITranslator> NewTranslator;
        internal Func<Package, List<string>> DevicesFor;

        public LocalCheck(Store store, Catalog catalog, Hardware hardware, Action<string> log = null)
        {
            this.store = store;
            this.catalog = catalog;
            this.hardware = hardware;
            this.log = log ?? (_ => { });
            NewRecognizer = (p, d) =>
                new LocalRecognizer(new LocalModel(p, store, d, hardware, log, catalog) { MayFallBack = false }) { Timeout = Limit };
            NewTranslator = (p, d, t) =>
                new LocalTranslator(new LocalModel(p, store, d, hardware, log, catalog) { MayFallBack = false }, t) { Timeout = Limit };
            DevicesFor = p =>
            {
                var engine = catalog.EngineFor(p, hardware.Arm64);
                return Suggestions.DevicesToTry(
                    p,
                    p.Engine == "llama"
                        ? Devices.List(Path.Combine(store.EngineToRun(engine) ?? store.Folder(engine), "llama-server.exe"), hardware, log)
                        : new List<Device>()
                );
            };
        }

        /// A graphics card that keeps up, else a processor with time to spare, else the fastest that works, else the last failure.
        public async Task<DeviceResult> RunAsync(Package model, Language target, CancellationToken ct)
        {
            DeviceResult best = null,
                failed = null;
            List<string> devices;
            try
            {
                devices = DevicesFor(model);
            }
            catch (ServiceException e) // the program does not even list its devices
            {
                log($"check {model.Id}: {e.Code} {e.Message}");
                if (SameEverywhere(e.Code))
                    return new DeviceResult
                    {
                        Model = model.Id,
                        Device = Devices.Cpu,
                        ErrorCode = e.Code,
                        Detail = e.Message,
                    };
                devices = new List<string> { Devices.Cpu }; // a graphics driver may be the reason
            }
            foreach (var device in devices)
            {
                var r = await OnDevice(model, device, target, ct).ConfigureAwait(false);
                log(
                    $"check {model.Id} on {device}: {(r.Ok ? $"{r.Speed:F2} {(model.Kind == PackageKind.Speech ? "x real time" : "s per sentence")}" : r.ErrorCode + " " + r.Detail)}"
                );
                if (!r.Ok)
                {
                    failed = r;
                    if (SameEverywhere(r.ErrorCode))
                        return r;
                    continue;
                }
                if (best == null || r.Speed < best.Speed)
                    best = r;
                if (device == Devices.Cpu ? r.Comfortable(model.Kind) : r.KeepsUp(model.Kind))
                    break;
            }
            return best ?? failed;
        }

        /// No device helps: a missing Windows component, a blocked or removed program, a missing model.
        static bool SameEverywhere(string code) =>
            code == ErrorCodes.RuntimeMissing
            || code == ErrorCodes.RuntimeBlocked
            || code == ErrorCodes.RuntimeRemoved
            || code == ErrorCodes.ModelMissing;

        async Task<DeviceResult> OnDevice(Package model, string device, Language target, CancellationToken ct)
        {
            var r = new DeviceResult { Model = model.Id, Device = device };
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                limit.CancelAfter(Limit);
                try
                {
                    if (model.Kind == PackageKind.Speech)
                        await Speech(model, device, r, limit.Token).ConfigureAwait(false);
                    else
                        await Translation(model, device, target, r, limit.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    r.ErrorCode = ErrorCodes.TooSlow;
                    r.Detail = $"not finished in {Limit.TotalSeconds:F0} s";
                }
                catch (ServiceException e)
                {
                    r.ErrorCode = e.Code;
                    r.Detail = e.Message;
                }
            }
            return r;
        }

        async Task Speech(Package model, string device, DeviceResult r, CancellationToken ct)
        {
            using (var asr = NewRecognizer(model, device))
            {
                var x = ServiceCheck.SampleAudio();
                await asr.PrepareAsync(ct).ConfigureAwait(false);
                await asr.RecognizeAsync(x, "en", true, ct).ConfigureAwait(false); // the first one compiles and allocates
                var clock = Stopwatch.StartNew();
                r.Text = (await asr.RecognizeAsync(x, "en", true, ct).ConfigureAwait(false)).Text;
                r.Speed = clock.Elapsed.TotalSeconds / (x.Length / (double)SileroVad.SampleRate);
                double wrong = ErrorRate(ServiceCheck.SampleText, r.Text);
                if (wrong > 0.25)
                {
                    r.ErrorCode = ErrorCodes.WrongResult;
                    r.Detail = $"{wrong:P0} of the letters differ from the known sentence";
                }
            }
        }

        async Task Translation(Package model, string device, Language target, DeviceResult r, CancellationToken ct)
        {
            using (var mt = NewTranslator(model, device, target))
            {
                string source = target.Code == "en" ? "안녕하세요. 오늘 회의를 시작하겠습니다." : ServiceCheck.SampleText;
                await mt.PrepareAsync(ct).ConfigureAwait(false);
                await mt.TranslateAsync(new TranslationRequest { Text = source }, ct).ConfigureAwait(false);
                var clock = Stopwatch.StartNew();
                r.Text = await mt.TranslateAsync(new TranslationRequest { Text = source }, ct).ConfigureAwait(false);
                r.Speed = clock.Elapsed.TotalSeconds;
                if (!Plausible(source, r.Text, target))
                {
                    r.ErrorCode = ErrorCodes.WrongResult;
                    r.Detail = "the answer is not a translation";
                }
            }
        }

        /// Right script, not the language it came from, sensible length, no endless repetition.
        internal static bool Plausible(string source, string text, Language target)
        {
            if (text?.Any(char.IsLetter) != true || text.Length > source.Length * 4 + 20 || text == source)
                return false;
            if (TextRules.CollapseRepeats(text) != text)
                return false;
            string found = TextRules.GuessLanguage(text);
            if (TextRules.HasOwnLetters(target.Code))
                return found == target.Code;
            // other languages are guessed by their common words: too unsure to demand the right one
            return found == null || found == target.Code || (!TextRules.HasOwnLetters(found) && found != TextRules.GuessLanguage(source));
        }

        /// Character error rate, ignoring case, punctuation and spaces.
        internal static double ErrorRate(string expected, string actual)
        {
            string Plain(string s) =>
                new string((s ?? "").Normalize(NormalizationForm.FormKC).ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
            string a = Plain(expected),
                b = Plain(actual);
            var row = Enumerable.Range(0, b.Length + 1).ToArray();
            for (int i = 1; i <= a.Length; i++)
            {
                int diagonal = row[0];
                row[0] = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    int up = row[j];
                    row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                    diagonal = up;
                }
            }
            return a.Length == 0 ? 0 : row[b.Length] / (double)a.Length;
        }
    }

    /// What the checks found on this PC. A result counts only for the program that runs now; a new one is tested again.
    public sealed class CheckResults
    {
        static readonly object Saving = new object();
        readonly string file;
        readonly Store store;
        Dictionary<string, object> all;

        public CheckResults(Store store)
        {
            this.store = store;
            file = store.ChecksFile;
            lock (Saving)
                all = Read();
        }

        Dictionary<string, object> Read()
        {
            try
            {
                return File.Exists(file) ? Json.Object(File.ReadAllText(file)) : new Dictionary<string, object>();
            }
            catch (Exception e)
                when (e is FormatException
                    || e is ArgumentException
                    || e is InvalidOperationException
                    || e is IOException
                    || e is UnauthorizedAccessException
                )
            {
                return new Dictionary<string, object>();
            }
        }

        public DeviceResult Get(Package model, Catalog c, bool arm64)
        {
            var d = all.Obj(model.Id);
            string program = Program(model, c, arm64);
            if (d == null || program != null && d.Str("engine") != program)
                return null;
            return new DeviceResult
            {
                Model = model.Id,
                Device = d.Str("device", Devices.Cpu),
                Speed = d.Num("speed"),
                ErrorCode = d.Str("error"),
                Detail = d.Str("detail", ""),
            };
        }

        /// The version that runs now: after an update of the app the old one, until the new one has arrived.
        string Program(Package model, Catalog c, bool arm64) => Path.GetFileName(store.EngineToRun(c.EngineFor(model, arm64)));

        public void Set(Package model, Catalog c, bool arm64, DeviceResult r)
        {
            lock (Saving)
            {
                all = Read(); // the test of another model may have ended meanwhile
                all[model.Id] = new Dictionary<string, object>
                {
                    ["engine"] = Program(model, c, arm64),
                    ["device"] = r.Device,
                    ["speed"] = Math.Round(r.Speed, 3),
                    ["error"] = r.ErrorCode,
                    ["detail"] = r.Detail,
                    ["date"] = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                };
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, Json.Pretty(all));
            }
        }
    }
}
