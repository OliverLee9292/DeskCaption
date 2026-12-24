using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Config;
using DeskCaption.Engine;
using DeskCaption.Local;
using DeskCaption.Models;
using DeskCaption.Platform;
using DeskCaption.Speech;
using DeskCaption.Translation;
using Xunit;

namespace DeskCaption.Tests
{
    /// Choosing models and devices for very different PCs.
    public class LocalTests
    {
        const long GB = 1L << 30;
        static readonly Gpu Rtx = new Gpu
        {
            Name = "NVIDIA GeForce RTX 5080",
            VendorId = 0x10DE,
            DedicatedMemory = 16 * GB - 300 * (1 << 20),
        };
        static readonly Gpu Rtx6 = new Gpu
        {
            Name = "NVIDIA GeForce RTX 3050 Laptop GPU",
            VendorId = 0x10DE,
            DedicatedMemory = 6 * GB - 200 * (1 << 20),
        };
        static readonly Gpu Iris = new Gpu
        {
            Name = "Intel(R) Iris(R) Xe Graphics",
            VendorId = 0x8086,
            DedicatedMemory = 128 << 20,
            IsIntegrated = true,
        };

        static Hardware Pc(int gb, int cores, params Gpu[] gpus) =>
            new Hardware
            {
                Memory = gb * GB - GB / 5,
                Cores = cores,
                Avx = true,
                Avx2 = true,
                Vulkan = true,
                Gpus = gpus.ToList(),
            };

        static Catalog C => Catalog.BuiltIn;

        [Fact]
        public void A_model_that_loads_again_after_a_pause_gets_more_time_than_an_answer()
        {
            var answer = TimeSpan.FromSeconds(60);
            Assert.Equal(answer, LocalModel.Patience(answer, TimeSpan.FromMinutes(9)));
            Assert.Equal(TimeSpan.FromMinutes(3), LocalModel.Patience(answer, TimeSpan.FromMinutes(10)));
            Assert.Equal(TimeSpan.FromMinutes(5), LocalModel.Patience(TimeSpan.FromMinutes(5), TimeSpan.FromHours(1)));
        }

        [Fact]
        public void The_small_set_suits_ordinary_PCs()
        {
            foreach (
                var pc in new[]
                {
                    Pc(16, 6, Iris),
                    Pc(32, 8),
                    Pc(8, 4, Rtx6),
                    Pc(64, 20, Rtx, Iris),
                    new Hardware
                    {
                        Memory = 16 * GB,
                        Cores = 8,
                        Arm64 = true,
                    },
                }
            )
            {
                var s = Suggestions.Standard(pc, C, "");
                Assert.Equal("speech-nano", s.Speech.Id);
                Assert.Equal("translate-small", s.Translation.Id);
                Assert.Equal(Fit.Good, s.Fit);
            }
            Assert.Equal(Fit.Slow, Suggestions.Standard(Pc(8, 4, Iris), C, "").Fit);
            Assert.Equal(Fit.Slow, Suggestions.Standard(Pc(16, 2, Iris), C, "").Fit);
            Assert.Equal(Fit.No, Suggestions.Standard(Pc(4, 2, Iris), C, "").Fit);
        }

        [Fact]
        public void The_large_set_needs_a_real_graphics_card()
        {
            Assert.Equal(Fit.Good, Suggestions.Accurate(Pc(64, 20, Iris, Rtx), C, "").Fit);
            Assert.Equal(Fit.No, Suggestions.Accurate(Pc(64, 20, Iris), C, "").Fit);
            Assert.Equal(Fit.No, Suggestions.Accurate(Pc(16, 8, Rtx6), C, "").Fit);
            Gpu Card(int gb) =>
                new Gpu
                {
                    Name = gb + " GB",
                    VendorId = 0x10DE,
                    DedicatedMemory = gb * GB - 200 * (1 << 20),
                };
            Assert.Equal(
                new[] { Fit.No, Fit.Slow, Fit.Good },
                new[] { 8, 10, 12 }.Select(gb => Suggestions.Accurate(Pc(32, 8, Card(gb)), C, "").Fit)
            ); // both models together take nearly 9 GB
            var noDriver = Pc(64, 20, Rtx);
            noDriver.Vulkan = false;
            Assert.Equal(Fit.No, Suggestions.Accurate(noDriver, C, "").Fit);
        }

        [Fact]
        public void Languages_outside_the_default_model_get_Whisper()
        {
            Assert.Equal("speech-nano", Suggestions.SpeechFor(C, "ja").Id);
            Assert.Equal("speech-whisper", Suggestions.SpeechFor(C, "th").Id);
            Assert.Equal("speech-whisper", Suggestions.Accurate(Pc(64, 20, Rtx), C, "ru").Speech.Id);
            // two engines, each once and before the models
            Assert.Equal(
                new[] { "whisper-x64", "llama-x64", "speech-whisper", "translate-small" },
                Suggestions.Standard(Pc(16, 8), C, "th").Packages(C, false, true).Select(p => p.Id)
            );
            Assert.Equal(
                new[] { "llama-arm64", "speech-nano" },
                Suggestions.Standard(Pc(16, 8), C, "").Packages(C, true, false).Select(p => p.Id)
            );
        }

        [Fact]
        public void Reads_the_device_list_of_the_engine()
        {
            var list = Devices.Parse(
                "Available devices:\r\n  Vulkan0: NVIDIA GeForce RTX 5080 (15977 MiB, 14826 MiB free)\r\n  Vulkan1: Intel(R) Iris(R) Xe Graphics (36931 MiB, 36931 MiB free)\r\n",
                Pc(64, 20, Rtx, Iris)
            );
            Assert.Equal(new[] { "Vulkan0", "Vulkan1" }, list.Select(d => d.Id));
            Assert.Equal(new[] { false, true }, list.Select(d => d.Integrated));
            // not by size: shared memory is not faster
            Assert.Equal(new[] { Rtx.Name, "cpu", Iris.Name }, Suggestions.DevicesToTry(C.Require("speech-nano"), list));
            Assert.Equal(new[] { "cpu" }, Suggestions.DevicesToTry(C.Require("speech-whisper"), list));
            Assert.Empty(Devices.Parse("Available devices:\n  (none)\n", Pc(8, 4)));
        }

        // ---------------- the test after the download ----------------

        sealed class Recognizer : ISpeechRecognizer
        {
            public Func<CancellationToken, Task<string>> Say;
            public bool Ready => true;

            public Task PrepareAsync(CancellationToken ct) => Task.CompletedTask;

            public async Task<SpeechResult> RecognizeAsync(float[] a, string l, bool f, CancellationToken ct) =>
                new SpeechResult { Text = await Say(ct) };

            public void Dispose() { }
        }

        static async Task<DeviceResult> Check(
            Hardware pc,
            Dictionary<string, Func<CancellationToken, Task<string>>> devices,
            List<string> tried,
            int limit = 20
        )
        {
            using (var t = new TempFolder())
            {
                var check = new LocalCheck(new Store(t.Path), C, pc)
                {
                    Limit = TimeSpan.FromSeconds(limit),
                    DevicesFor = _ => devices.Keys.ToList(),
                };
                check.NewRecognizer = (p, d) =>
                {
                    tried.Add(d);
                    return new Recognizer { Say = devices[d] };
                };
                return await check.RunAsync(C.Require("speech-nano"), Languages.Get("ko"), CancellationToken.None);
            }
        }

        const string Right = "the internet combines elements of both mass and interpersonal communication";

        static Func<CancellationToken, Task<string>> After(int ms, string text) =>
            async ct =>
            {
                await Task.Delay(ms, ct);
                return text;
            };

        static Func<CancellationToken, Task<string>> Fails(string code) => ct => throw new ServiceException(code, "x");

        [Fact]
        public async Task Steps_down_when_a_device_fails_hangs_or_writes_nonsense()
        {
            var hangs = After(60_000, Right);
            foreach (var bad in new[] { Fails(ErrorCodes.ModelFailed), Fails(ErrorCodes.OutOfMemory), hangs, After(1, "ggggggggggggggg") })
            {
                var tried = new List<string>();
                var r = await Check(
                    Pc(16, 8, Rtx6),
                    new Dictionary<string, Func<CancellationToken, Task<string>>> { [Rtx6.Name] = bad, ["cpu"] = After(10, Right) },
                    tried,
                    bad == hangs ? 3 : 20
                );
                Assert.True(r.Ok);
                Assert.Equal("cpu", r.Device);
                Assert.Equal(new[] { Rtx6.Name, "cpu" }, tried);
            }
        }

        [Fact]
        public async Task The_test_ends_as_soon_as_a_device_is_good_enough()
        {
            var tried = new List<string>();
            var r = await Check(
                Pc(16, 8, Rtx6),
                new Dictionary<string, Func<CancellationToken, Task<string>>> { [Rtx6.Name] = After(5, Right), ["cpu"] = After(1, Right) },
                tried
            );
            Assert.Equal(Rtx6.Name, r.Device);
            Assert.Single(tried);
            tried.Clear(); // a processor with time to spare: no wait for the first start of the shared-memory chip
            r = await Check(
                Pc(16, 8, Iris),
                new Dictionary<string, Func<CancellationToken, Task<string>>> { ["cpu"] = After(5, Right), [Iris.Name] = After(1, Right) },
                tried
            );
            Assert.Equal("cpu", r.Device);
            Assert.Single(tried);
            r = await Check(
                Pc(16, 8, Iris),
                new Dictionary<string, Func<CancellationToken, Task<string>>>
                {
                    ["cpu"] = Fails(ErrorCodes.ModelFailed),
                    [Iris.Name] = After(1, Right),
                },
                tried
            );
            Assert.Equal(Iris.Name, r.Device);
        }

        [Fact]
        public async Task A_missing_Windows_component_is_reported_at_once()
        {
            var tried = new List<string>();
            var r = await Check(
                Pc(16, 8, Rtx6),
                new Dictionary<string, Func<CancellationToken, Task<string>>>
                {
                    [Rtx6.Name] = Fails(ErrorCodes.RuntimeMissing),
                    ["cpu"] = After(1, Right),
                },
                tried
            );
            Assert.Equal(ErrorCodes.RuntimeMissing, r.ErrorCode);
            Assert.Single(tried);
        }

        [Fact]
        public void Tells_translations_from_nonsense()
        {
            var ko = Languages.Get("ko");
            Assert.True(LocalCheck.Plausible("The Internet is large.", "인터넷은 큽니다.", ko));
            Assert.True(LocalCheck.Plausible("안녕하세요.", "Hello.", Languages.Get("en")));
            Assert.False(LocalCheck.Plausible("The Internet is large.", "The Internet is large.", ko));
            Assert.False(LocalCheck.Plausible("The Internet is large.", "El internet es grande.", ko));
            Assert.False(LocalCheck.Plausible("The Internet is large.", "인터넷 인터넷 인터넷 인터넷 인터넷 인터넷", ko));
            Assert.False(LocalCheck.Plausible("Hi.", "", ko));
            Assert.Equal(0, LocalCheck.ErrorRate("Hello, World!", "hello world"));
            Assert.Equal(1, LocalCheck.ErrorRate("abc", ""));
            Assert.Equal(0.25, LocalCheck.ErrorRate("abcd", "abxd"));
        }

        [Fact]
        public void Results_count_only_for_the_same_engine()
        {
            using (var t = new TempFolder())
            {
                var store = new Store(t.Path);
                var nano = C.Require("speech-nano");
                Assert.Null(new CheckResults(store).Get(nano, C, false));
                new CheckResults(store).Set(nano, C, false, new DeviceResult { Device = Iris.Name, Speed = 0.12 });
                var r = new CheckResults(store).Get(nano, C, false);
                Assert.Equal((Iris.Name, 0.12, true, true), (r.Device, r.Speed, r.Ok, r.Live));
                var newer = Catalog.Parse(CatalogText().Replace("llama.cpp b13368", "llama.cpp b99999"));
                Assert.NotNull(new CheckResults(store).Get(newer.Require("speech-nano"), newer, false)); // the old program still runs
                void Arrive(Catalog c)
                {
                    string engine = store.Folder(c.Require("llama-x64"));
                    Directory.CreateDirectory(engine);
                    File.WriteAllText(Path.Combine(engine, "installed.txt"), "");
                }
                newer.Require("llama-x64").Files[0].Sha256 = new string('9', 64);
                Arrive(C);
                // the old one broke the card while the new one was on its way
                new CheckResults(store).Set(newer.Require("speech-nano"), newer, false, new DeviceResult { Device = Devices.Cpu });
                Assert.Equal(Devices.Cpu, new CheckResults(store).Get(newer.Require("speech-nano"), newer, false).Device);
                Arrive(newer);
                Assert.Null(new CheckResults(store).Get(newer.Require("speech-nano"), newer, false)); // the new one gets its own test
                File.WriteAllText(t["checks.json"], "{broken");
                Assert.Null(new CheckResults(store).Get(nano, C, false));
            }
        }

        static string CatalogText()
        {
            using (var r = new StreamReader(typeof(Catalog).Assembly.GetManifestResourceStream("models.json")))
                return r.ReadToEnd();
        }

        // ---------------- a program that fails to start ----------------

        [Fact]
        public void Exit_codes_become_reasons()
        {
            Assert.Equal(ErrorCodes.RuntimeMissing, ChildServer.Explain("x", 0xC0000135, "").Code);
            Assert.Equal(ErrorCodes.RuntimeBlocked, ChildServer.Explain("x", 0xC0000022, "").Code);
            Assert.Equal(
                ErrorCodes.OutOfMemory,
                ChildServer.Explain("x", 1, "ggml_vulkan: Device memory allocation failed: ErrorOutOfDeviceMemory").Code
            );
            Assert.Equal(ErrorCodes.ModelFailed, ChildServer.Explain("x", 0xC0000005, "").Code);
            Assert.Equal(ErrorCodes.RuntimeRemoved, ChildServer.Explain("x", 0xC000012F, "").Code); // a library full of zeros
            foreach (int gone in new[] { 2, 225, 226, 193, 1392 })
                Assert.Equal(ErrorCodes.RuntimeRemoved, ChildServer.CannotStart("x", new System.ComponentModel.Win32Exception(gone)).Code);
            Assert.Equal(ErrorCodes.RuntimeBlocked, ChildServer.CannotStart("x", new System.ComponentModel.Win32Exception(4551)).Code);
        }

        [Fact]
        public async Task A_server_that_exits_is_explained_and_leaves_nothing_behind()
        {
            string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            using (
                var s = new ChildServer(
                    "test",
                    cmd,
                    port => new[] { "/c", "echo failed to allocate buffer 1>&2 & exit 3" },
                    (p, ct) => Task.FromResult(false)
                )
            )
            {
                var e = await Assert.ThrowsAsync<ServiceException>(() => s.EnsureAsync(CancellationToken.None));
                Assert.Equal(ErrorCodes.OutOfMemory, e.Code);
                Assert.False(s.Running);
            }
            // the last words arrive a second after the program has ended
            using (
                var s = new ChildServer(
                    "test",
                    cmd,
                    port => new[] { "/c", "start /b cmd /c ping -n 2 127.0.0.1 ^>nul ^& echo failed to allocate buffer & exit 3" },
                    (p, ct) => Task.FromResult(false)
                )
                {
                    LastWords = TimeSpan.FromSeconds(30),
                }
            )
                Assert.Equal(
                    ErrorCodes.OutOfMemory,
                    (await Assert.ThrowsAsync<ServiceException>(() => s.EnsureAsync(CancellationToken.None))).Code
                );
            using (
                var s = new ChildServer("test", cmd, port => new[] { "/c", "ping -n 60 127.0.0.1" }, (p, ct) => Task.FromResult(false))
                {
                    StartTimeout = TimeSpan.FromMilliseconds(300),
                }
            )
                Assert.Equal(
                    ErrorCodes.ModelFailed,
                    (await Assert.ThrowsAsync<ServiceException>(() => s.EnsureAsync(CancellationToken.None))).Code
                );
            using (var s = new ChildServer("test", @"C:\missing\x.exe", port => new string[0], (p, ct) => Task.FromResult(false)))
                await Assert.ThrowsAsync<ServiceException>(() => s.EnsureAsync(CancellationToken.None));
        }

        [Fact]
        public void This_PC_can_be_read()
        {
            var h = Hardware.Detect();
            Assert.True(h.Memory > GB && h.Cores >= 1);
            Assert.Contains("cores", h.ToString());
        }

        [Fact]
        public void Visual_C_runtime_problems_are_named()
        {
            using (var t = new TempFolder())
                Assert.Contains("missing", VcRuntime.Problem(t.Path));
            Assert.True(Signature.IsFrom(typeof(object).Assembly.Location, "Microsoft Corporation"));
            Assert.False(Signature.IsFrom(typeof(LocalTests).Assembly.Location, "Microsoft Corporation"));
        }

        /// An update is accepted only from the one who signed the program that runs.
        [Fact]
        public void A_changed_program_has_no_valid_signature()
        {
            string signed = typeof(object).Assembly.Location,
                unsigned = typeof(LocalTests).Assembly.Location;
            Assert.True(Signature.SameSigner(signed, signed));
            Assert.False(Signature.SameSigner(signed, unsigned));
            Assert.False(Signature.SameSigner(unsigned, unsigned));
            using (var t = new TempFolder())
            {
                var bytes = System.IO.File.ReadAllBytes(signed);
                System.IO.File.WriteAllBytes(t["same.dll"], bytes);
                Assert.True(Signature.SameSigner(signed, t["same.dll"]));
                bytes[bytes.Length / 2] ^= 1;
                System.IO.File.WriteAllBytes(t["changed.dll"], bytes);
                Assert.False(Signature.Valid(t["changed.dll"]));
                Assert.False(Signature.SameSigner(signed, t["changed.dll"]));
            }
        }

        [Fact]
        public void The_local_translation_prompt_is_the_one_the_model_knows()
        {
            string p = TranslationPrompt.HyMt(new TranslationRequest { Text = "Good morning.", Context = "Earlier." }, Languages.Get("ko"));
            Assert.EndsWith("[polite spoken Korean, sentences end in -습니다 or -요]:\n\nGood morning.", p); // the wordings of the model card
            p = TranslationPrompt.HyMt(new TranslationRequest { Text = "Good morning.", Context = "Earlier." }, Languages.Get("ja"));
            Assert.Equal(
                "Translate the following text into Japanese. Note that you should only output the translated result without any additional explanation:\n\nGood morning.",
                p
            );
        }
    }
}
