using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Audio;
using DeskCaption.Config;
using DeskCaption.Engine;
using DeskCaption.Local;
using DeskCaption.Models;
using DeskCaption.Platform;
using DeskCaption.Services;
using DeskCaption.Speech;
using DeskCaption.Tests;
using DeskCaption.Translation;
using Xunit;

[assembly: AssemblyFixture(typeof(PrivateHome))]

namespace DeskCaption.Tests
{
    /// What all tests need. The log and the usage counter go to a folder of their own, not to the one of an installed DeskCaption.
    public sealed class PrivateHome : IDisposable
    {
        readonly TempFolder folder = new TempFolder();

        public PrivateHome()
        {
            Environment.SetEnvironmentVariable("DESKCAPTION_HOME", folder.Path);
            // the fakes keep some busy; Windows would add only one or two a second, and everything else would wait
            ThreadPool.SetMinThreads(100, 100);
        }

        public void Dispose() => folder.Dispose();
    }

    /// Which settings lead to which recognizer, translator and options.
    public class BackendTests : IDisposable
    {
        readonly FakeModels pc = new FakeModels("speech-nano", "translate-small");
        readonly List<IDisposable> toClose = new List<IDisposable>();

        public void Dispose()
        {
            foreach (var d in Enumerable.Reverse(toClose))
                d.Dispose();
            pc.Dispose();
        }

        T Closed<T>(T d)
            where T : IDisposable
        {
            toClose.Add(d);
            return d;
        }

        Backend New(Settings s) => Closed(new Backend(s, "2.0.0", pc.Hardware, pc.Catalog, _ => { }, pc.Home));

        Settings Local(string speech = "speech-nano", string translation = "translate-small") =>
            new Settings
            {
                Mode = AppMode.ThisPc,
                ModelHome = pc.Home,
                TargetLanguage = "ko",
                Speech = new ServiceChoice { Provider = "local", Model = speech },
                Translation = new ServiceChoice { Provider = "local", Model = translation },
            };

        Settings Api(string speech, string translation, string url = "", string model = "") =>
            new Settings
            {
                Mode = AppMode.ThisPc,
                ModelHome = pc.Home,
                TargetLanguage = "ko",
                Speech = new ServiceChoice
                {
                    Provider = speech,
                    BaseUrl = url,
                    Model = model,
                },
                Translation = new ServiceChoice
                {
                    Provider = translation,
                    BaseUrl = url,
                    Model = model,
                },
            };

        [Fact]
        public void The_tests_do_not_write_into_the_folder_of_an_installed_app() =>
            Assert.StartsWith(Path.GetTempPath(), AppPaths.Home, StringComparison.OrdinalIgnoreCase);

        // ---------------- who does the work ----------------

        [Fact]
        public void Models_on_this_PC()
        {
            var s = Local();
            var b = New(s);
            Assert.Equal("speech-nano", Assert.IsType<LocalRecognizer>(Closed(b.Recognizer(s))).Model.Model.Id);
            Assert.Equal("translate-small", Assert.IsType<LocalTranslator>(Closed(b.Translator(s))).Model.Model.Id);
            Assert.True(b.TranslationReady(s));
            Assert.IsType<CaptionEngine>(Closed(b.Create(s, new ManualAudio())));
            Assert.Empty(pc.Starts); // nothing is loaded before it is needed
        }

        [Fact]
        public void Services()
        {
            foreach (var p in Providers.ForSpeech)
                Assert.IsType<ApiRecognizer>(Recognizer(p.Id));
            foreach (var p in Providers.ForTranslation)
            {
                if (p.Id == "deepl")
                    Assert.IsType<DeepLTranslator>(Translator(p.Id));
                else
                    Assert.IsType<ChatTranslator>(Translator(p.Id));
                Assert.True(New(Api("openai", p.Id)).TranslationReady(Api("openai", p.Id)));
            }
            foreach (var none in new[] { "none", "", null })
            {
                Assert.Null(Translator(none));
                Assert.False(New(Api("openai", none)).TranslationReady(Api("openai", none)));
            }
            ISpeechRecognizer Recognizer(string id)
            {
                var s = Api(id, "none");
                return Closed(New(s).Recognizer(s));
            }
            ITranslator Translator(string id)
            {
                var s = Api("openai", id);
                return New(s).Translator(s);
            }
        }

        [Fact]
        public async Task Address_key_and_model_of_a_service_come_from_the_settings()
        {
            using (
                var web = new FakeService(r =>
                    r.Path.EndsWith("/transcriptions")
                        ? FakeService.Reply.Json("{\"text\":\"Hello.\"}")
                        : FakeService.Reply.Json("{\"choices\":[{\"message\":{\"content\":\"안녕하세요.\"}}]}")
                )
            )
            {
                var s = Api("groq", "custom", web.Url);
                s.Speech.Model = "whisper-large-v3";
                s.Translation.Model = "my-model";
                s.Keys["groq"] = "key-of-groq";
                s.Keys[Providers.KeyName(s.Translation)] = "key-of-my-server";
                s.Keys["custom"] = "key-of-another-server";
                var b = New(s);
                Assert.Equal("Hello.", (await b.Recognizer(s).RecognizeAsync(new float[16000], null, true, CancellationToken.None)).Text);
                Assert.Equal(
                    "안녕하세요.",
                    await b.Translator(s).TranslateAsync(new TranslationRequest { Text = "Hello." }, CancellationToken.None)
                );
                s.Speech.Model = ""; // the usual one of the service
                await b.Recognizer(s).RecognizeAsync(new float[16000], null, true, CancellationToken.None);
                var r = web.Requests.ToArray();
                Assert.Equal(
                    new[] { "Bearer key-of-groq", "Bearer key-of-my-server", "Bearer key-of-groq" },
                    r.Select(x => x.Headers["Authorization"])
                );
                Assert.Contains("whisper-large-v3\r\n", r[0].Text);
                Assert.Equal("my-model", Json.Object(r[1].Text).Str("model"));
                Assert.Contains("Korean", r[1].Text);
                Assert.Contains("whisper-large-v3-turbo\r\n", r[2].Text);
                Assert.Equal(2, b.Usage.ThisMonth("groq").Requests); // counted where the settings page looks
            }
        }

        [Theory]
        [InlineData("local", "a-model-of-tomorrow")]
        [InlineData("a-service-of-tomorrow", "")]
        [InlineData("deepl", "")] // cannot do speech
        [InlineData("anthropic", "")] // cannot do speech
        public async Task Settings_this_version_cannot_follow_are_said_and_do_not_end_the_app(string provider, string model)
        {
            var s = Api(provider, provider, model: model);
            var b = New(s);
            var asr = b.Recognizer(s);
            Assert.False(asr.Ready);
            Assert.Equal(
                ErrorCodes.ModelMissing,
                (await Assert.ThrowsAsync<ServiceException>(() => asr.PrepareAsync(CancellationToken.None))).Code
            );
            if (provider == "local" || Providers.Get(provider) == null)
            {
                Assert.Null(b.Translator(s));
                Assert.False(b.TranslationReady(s));
            }
            var e = Closed(b.Create(s, new ManualAudio()));
            var rec = new Recorder(e);
            e.Start();
            rec.Until(r => r.States.Contains(SourceState.Failed), "failed state");
            Assert.Equal(ErrorCodes.ModelMissing, rec.Of(CaptionEventKind.Error).Single().Code);
        }

        [Fact]
        public void Translation_with_a_model_waits_for_the_model_and_its_program()
        {
            var s = Local();
            var b = New(s);
            Assert.True(b.TranslationReady(s));
            File.Delete(Path.Combine(pc.Engine, "llama-server.exe")); // a virus scanner took it
            Assert.False(b.TranslationReady(s));
            FakeProgram.PutInto(pc.Engine);
            File.Delete(b.Store.PathOf(pc.Catalog.Require("translate-small")));
            Assert.False(b.TranslationReady(s));
            s.Mode = AppMode.Team;
            Assert.True(b.TranslationReady(s)); // the server does it
        }

        // ---------------- options ----------------

        [Fact]
        public void Languages_and_parallel_translations()
        {
            var s = Local();
            s.TargetLanguage = "ja";
            var b = New(s);
            var o = b.Options(s);
            Assert.Equal((null, "ja", 1), (o.SpokenLanguage, o.TargetLanguage, o.ParallelTranslations)); // one model answers one at a time
            s.SpokenLanguage = "en";
            Assert.Equal("en", b.Options(s).SpokenLanguage);
            Assert.Equal(3, b.Options(Api("openai", "openai")).ParallelTranslations);
        }

        [Fact]
        public void Live_text_costs_money_or_time_so_it_is_off_where_it_would_hurt()
        {
            double Every(Settings s) => New(s).Options(s).Segmenter.InterimEverySec;
            void Tested(double speed, string error = null) =>
                new CheckResults(pc.Store).Set(
                    pc.Catalog.Require("speech-nano"),
                    pc.Catalog,
                    false,
                    new DeviceResult
                    {
                        Device = "cpu",
                        Speed = speed,
                        ErrorCode = error,
                    }
                );
            var api = Api("openai", "none");
            Assert.Equal(0, Every(api));
            api.LiveTextWithApi = true;
            Assert.Equal(1.5, Every(api));

            double normal = new SegmenterOptions().InterimEverySec;
            var local = Local();
            Assert.Equal(normal, Every(local)); // not tested yet: the engine finds out itself
            Tested(0.12);
            Assert.Equal(normal, Every(local));
            Tested(0.45);
            Assert.Equal(0, Every(local));
            Tested(0.12, ErrorCodes.WrongResult);
            Assert.Equal(0, Every(local));
            Tested(0);
            Assert.Equal(normal, Every(local)); // moved to the processor while running: speed not known
        }

        [Fact]
        public void The_device_is_the_users_choice_then_the_tests_then_the_processor()
        {
            var s = Local();
            var b = New(s);
            var p = pc.Catalog.Require("speech-nano");
            void Result(string error) =>
                new CheckResults(b.Store).Set(
                    p,
                    pc.Catalog,
                    false,
                    new DeviceResult
                    {
                        Device = FakeModels.Card,
                        Speed = 0.1,
                        ErrorCode = error,
                    }
                );
            Assert.Equal("cpu", b.DeviceFor(s, p));
            Result(null);
            Assert.Equal(FakeModels.Card, b.DeviceFor(s, p));
            Assert.Equal("cpu", b.DeviceFor(s, pc.Catalog.Require("translate-small"))); // tested separately
            Result(ErrorCodes.WrongResult);
            Assert.Equal("cpu", b.DeviceFor(s, p));
            s.Device = "Another card";
            Assert.Equal("Another card", b.DeviceFor(s, p));
        }

        [Fact]
        public void Another_folder_gives_another_store_and_queue()
        {
            var s = Local();
            var b = New(s);
            var (store, queue) = (b.Store, b.Downloads);
            b.UseFolder(pc.Home.ToUpperInvariant());
            Assert.Same(store, b.Store); // the same place
            Assert.Same(queue, b.Downloads);
            using (var t = new TempFolder())
            {
                b.UseFolder(t.Path);
                Assert.Equal(t.Path, b.Store.Home);
                Assert.NotSame(queue, b.Downloads);
                Assert.Same(b.Store, b.Downloads.Store);
                Assert.False(b.Installed(pc.Catalog.Require("speech-nano")));
            }
            b.UseFolder("");
            Assert.Equal(AppPaths.DefaultModelHome, b.Store.Home);
        }

        // ---------------- from sound to captions ----------------

        sealed class Recording : IAudioSource
        {
            public event Action<short[]> Frame;
            public event Action<AudioProblem> ProblemChanged
            {
                add { }
                remove { }
            }

            public void Start() { }

            public void Stop() { }

            public void Dispose() { }

            /// Three sentences of real speech, as fast as the engine takes them.
            public void Play()
            {
                var x = Fixture.Speech.Value.Concat(new float[16000]).ToArray();
                for (int i = 0; i + 1600 <= x.Length; i += 1600)
                    Frame?.Invoke(x.Skip(i).Take(1600).Select(v => (short)(v * 32767)).ToArray());
            }
        }

        [Fact]
        public void A_service_gets_finished_sentences_only_unless_live_text_is_wanted()
        {
            using (
                var web = new FakeService(r =>
                    r.Path.EndsWith("/transcriptions")
                        ? FakeService.Reply.Json("{\"text\":\"Good morning, everyone.\",\"language\":\"english\"}")
                        : FakeService.Reply.Json("{\"choices\":[{\"message\":{\"content\":\"여러분, 안녕하세요.\"}}]}")
                )
            )
            {
                var s = Api("custom", "custom", web.Url, "m");
                s.Translate = true;
                int Speech() => web.Requests.Count(r => r.Path.EndsWith("/transcriptions"));
                int sentences = Listen();
                Assert.Equal(3, sentences);
                Assert.Equal(3, Speech());
                s.LiveTextWithApi = true;
                Listen();
                Assert.True(Speech() > 6);
                Assert.Equal(6, web.Requests.Count(r => r.Path.EndsWith("/chat/completions")));

                int Listen()
                {
                    using (var audio = new Recording())
                    using (var e = New(s).Create(s, audio))
                    {
                        Assert.True(e.Translate);
                        var rec = new Recorder(e);
                        e.Start();
                        // else the live text of a sentence may come after its end
                        rec.Until(r => r.States.Contains(SourceState.Listening), "listening");
                        audio.Play();
                        rec.UntilCount(CaptionEventKind.Translation, 3);
                        Assert.All(rec.Of(CaptionEventKind.Translation), t =>
                            Assert.Equal(("여러분, 안녕하세요.", false), (t.Text, t.Same))
                        );
                        return rec.Of(CaptionEventKind.Final).Count;
                    }
                }
            }
        }

        [Fact]
        public async Task A_card_that_breaks_twice_is_left_for_good()
        {
            var s = Local();
            var b = New(s);
            var p = pc.Catalog.Require("speech-nano");
            new CheckResults(b.Store).Set(p, pc.Catalog, false, new DeviceResult { Device = FakeModels.Card, Speed = 0.1 });
            pc.Set("crash-on", "Vulkan0");
            using (var asr = (LocalRecognizer)b.Recognizer(s))
            {
                // the sentence is not lost
                Assert.Contains("Internet", (await asr.RecognizeAsync(new float[16000], "en", true, CancellationToken.None)).Text);
                Assert.Equal(Devices.Cpu, asr.Model.Device);
                Assert.Equal(new[] { "Vulkan0", "Vulkan0", "none" }, pc.Starts);
            }
            Assert.Equal(Devices.Cpu, b.DeviceFor(s, p)); // the next start goes there at once
            Assert.Contains("graphics device failed", new CheckResults(b.Store).Get(p, pc.Catalog, false).Detail);
        }

        [Fact]
        public async Task One_crash_counts_once_however_many_requests_it_ends()
        {
            var s = Local();
            s.Device = FakeModels.Card;
            pc.Set("crash-on", "Vulkan0");
            pc.Set("crash-starts", "1");
            pc.Set("together", "2");
            using (var asr = (LocalRecognizer)New(s).Recognizer(s))
            {
                var both = await Task.WhenAll(
                    Enumerable.Range(0, 2).Select(_ => asr.RecognizeAsync(new float[16000], "en", true, CancellationToken.None))
                );
                Assert.All(both, r => Assert.Contains("Internet", r.Text));
                Assert.Equal(FakeModels.Card, asr.Model.Device);
            }
            Assert.Equal(new[] { "Vulkan0", "Vulkan0" }, pc.Starts);
        }

        [Fact]
        public async Task A_damaged_program_is_fetched_again_and_not_the_model()
        {
            var s = Local();
            var b = New(s);
            var nano = pc.Catalog.Require("speech-nano");
            File.WriteAllBytes(Path.Combine(pc.Engine, "llama-server.exe"), new byte[1000]);
            using (var asr = b.Recognizer(s))
                Assert.Equal(
                    ErrorCodes.RuntimeRemoved,
                    (await Assert.ThrowsAsync<ServiceException>(() => asr.PrepareAsync(CancellationToken.None))).Code
                );
            Assert.False(b.NeedsDownload(nano));
            b.Repair(nano, ErrorCodes.RuntimeRemoved);
            Assert.True(b.NeedsDownload(nano));
            Assert.True(b.Store.Installed(nano));

            FakeProgram.PutInto(pc.Engine);
            File.WriteAllText(Path.Combine(pc.Engine, "installed.txt"), "llama-server.exe");
            b.Repair(nano, ErrorCodes.ModelMissing); // complete, and the program cannot read it
            Assert.False(b.Store.Installed(nano));
            Assert.True(b.Installed(pc.Catalog.Require("translate-small")));
        }

        [Fact]
        public void A_list_of_programs_that_is_damaged_does_not_keep_the_app_from_starting()
        {
            File.WriteAllBytes(Path.Combine(pc.Engine, "installed.txt"), new byte[40]); // as after a power failure
            Assert.True(New(Local()).NeedsDownload(pc.Catalog.Require("speech-nano")));
        }

        [Fact]
        public async Task A_card_that_does_not_start_is_replaced_by_the_processor()
        {
            var s = Local();
            pc.Set("no-start-on", "Vulkan0");
            foreach (var device in new[] { FakeModels.Card, "A card that was taken out" })
            {
                s.Device = device;
                using (var mt = (LocalTranslator)New(s).Translator(s))
                {
                    Assert.Equal(
                        "인터넷은 크다.",
                        await mt.TranslateAsync(new TranslationRequest { Text = "The Internet is large." }, CancellationToken.None)
                    );
                    Assert.Equal(Devices.Cpu, mt.Model.Device);
                }
            }
            Assert.Equal(new[] { "Vulkan0", "none", "none" }, pc.Starts);
        }

        [Fact]
        public async Task A_device_test_that_ends_later_counts_from_the_next_start()
        {
            var s = Local();
            var b = New(s);
            using (var asr = (LocalRecognizer)b.Recognizer(s)) // made before the test had a result
            {
                new CheckResults(b.Store).Set(
                    pc.Catalog.Require("speech-nano"),
                    pc.Catalog,
                    false,
                    new DeviceResult { Device = FakeModels.Card, Speed = 0.1 }
                );
                await asr.PrepareAsync(CancellationToken.None);
                Assert.Equal(new[] { "Vulkan0" }, pc.Starts);
            }
        }

        [Fact]
        public void Pausing_while_the_model_loads_and_going_on_works()
        {
            pc.Set("load-ms", "60000");
            var s = Local();
            using (var audio = new Recording())
            using (var e = New(s).Create(s, audio))
            {
                var rec = new Recorder(e);
                e.Start();
                Assert.True(SpinWait.SpinUntil(() => pc.Starts.Length == 1, 10_000));
                Thread.Sleep(100);
                e.Stop();
                pc.Set("load-ms", "0");
                Thread.Sleep(300);
                e.Start();
                rec.Until(r => r.States.Contains(SourceState.Listening), "listening");
                audio.Play();
                rec.UntilCount(CaptionEventKind.Final, 3);
                Assert.Empty(rec.Of(CaptionEventKind.Error));
            }
        }

        // ---------------- a team server ----------------

        [Fact]
        public void A_team_server_does_everything()
        {
            using (var server = new FakeTeamServer())
            {
                var s = Local();
                s.Mode = AppMode.Team;
                s.Team = server.Invite;
                s.Translate = true;
                s.TargetLanguage = "ja";
                using (var source = New(s).Create(s, new ManualAudio()))
                {
                    Assert.IsType<ServerCaptionSource>(source);
                    source.Start();
                    var hello = server.Next().Hello;
                    Assert.Equal((true, "ja", "2.0.0"), (hello.Bool("translate"), hello.Str("target"), hello.Str("app_version")));
                }
            }
        }

        [Fact]
        public async Task Trying_an_invite_tells_what_is_wrong()
        {
            var b = New(new Settings { ModelHome = pc.Home });
            using (var server = new FakeTeamServer())
            {
                async Task<string> Try(string answer, TeamServer invite = null, int ms = 10_000)
                {
                    server.OnHello = c =>
                    {
                        if (answer != null)
                            c.Send(answer);
                    };
                    using (var limit = new CancellationTokenSource(ms))
                        return await b.TryTeamAsync(invite ?? server.Invite, limit.Token);
                }
                Assert.Null(await Try("{\"type\":\"ready\"}"));
                Assert.Equal(ErrorCodes.Auth, await Try("{\"type\":\"error\",\"code\":\"auth\",\"message\":\"wrong token\"}"));
                // the invite is good, there is just no room now
                Assert.Null(await Try("{\"type\":\"error\",\"code\":\"busy\",\"message\":\"full\"}"));
                Assert.Equal(ErrorCodes.Offline, await Try(null, ms: 500)); // connected, but it says nothing
                var wrong = server.Invite.Clone();
                wrong.CertSha256 = new string('0', 64);
                Assert.Equal(ErrorCodes.TlsBlocked, await Try("{\"type\":\"ready\"}", wrong)); // says so at once, not "no answer" after a while
                Assert.Null(await Try("{\"type\":\"ready\"}"));
            }
            var closed = new TcpListener(IPAddress.Loopback, 0);
            closed.Start();
            int port = ((IPEndPoint)closed.LocalEndpoint).Port;
            closed.Stop();
            using (var limit = new CancellationTokenSource(700))
                Assert.Equal(
                    ErrorCodes.Offline,
                    await b.TryTeamAsync(
                        new TeamServer
                        {
                            Host = "127.0.0.1",
                            Port = port,
                            Token = "x",
                            CertSha256 = new string('0', 64),
                        },
                        limit.Token
                    )
                );
        }
    }

    /// The test of the models after the download, where LocalTests leaves off.
    public class ModelCheckTests : IDisposable
    {
        readonly FakeModels pc = new FakeModels("speech-nano", "translate-small");
        Package Nano => pc.Catalog.Require("speech-nano");
        Package Small => pc.Catalog.Require("translate-small");

        static Language Lang(string code) => Languages.Get(code);

        public void Dispose() => pc.Dispose();

        LocalCheck New(Hardware h = null) => new LocalCheck(pc.Store, pc.Catalog, h ?? pc.Hardware) { Limit = TimeSpan.FromSeconds(20) };

        sealed class Timed : ISpeechRecognizer, ITranslator
        {
            public int Ms;
            public int? FirstMs; // the first answer is not timed
            public string Text,
                Error;
            public bool Ready => true;

            public Task PrepareAsync(CancellationToken ct) => Error != null ? throw new ServiceException(Error, "x") : Task.CompletedTask;

            public async Task<SpeechResult> RecognizeAsync(float[] a, string l, bool f, CancellationToken ct)
            {
                await Task.Delay(Ms, ct);
                return new SpeechResult { Text = Text ?? ServiceCheck.SampleText };
            }

            public async Task<string> TranslateAsync(TranslationRequest r, CancellationToken ct)
            {
                int ms = FirstMs ?? Ms;
                FirstMs = null;
                await Task.Delay(ms, ct);
                return Text;
            }

            public void Dispose() { }
        }

        [Fact]
        public async Task Runs_the_real_programs()
        {
            Devices.Forget();
            var r = await New().RunAsync(Nano, Lang("ko"), CancellationToken.None);
            Assert.True(r.Ok, r.Detail);
            Assert.Equal((FakeModels.Card, ServiceCheck.SampleText), (r.Device, r.Text));
            Assert.True(r.KeepsUp(PackageKind.Speech) && r.Live);
            r = await New().RunAsync(Small, Lang("ko"), CancellationToken.None);
            Assert.Equal((null, "인터넷은 크다."), (r.ErrorCode, r.Text));
            Assert.Equal(new[] { "Vulkan0", "Vulkan0" }, pc.Starts);
        }

        [Fact]
        public async Task The_program_that_runs_is_tested_while_a_newer_one_is_on_its_way()
        {
            pc.Catalog.Require("llama-x64").Files = new[]
            {
                new ModelFile
                {
                    Name = "llama.zip",
                    Size = 5,
                    Sha256 = new string('c', 64),
                    Urls = new string[0],
                },
            }; // the catalog of the next version
            Directory.Move(pc.Engine, pc.Engine + "-aaaaaaaa");
            var r = await New().RunAsync(Nano, Lang("ko"), CancellationToken.None);
            Assert.Equal((null, FakeModels.Card), (r.ErrorCode, r.Device));
        }

        [Fact]
        public async Task A_program_that_cannot_run_here_is_a_result_not_a_crash()
        {
            pc.Set("list-exit", unchecked((int)0xC0000135).ToString()); // no Visual C++ runtime: it does not even list its devices
            Assert.Equal(ErrorCodes.RuntimeMissing, (await New().RunAsync(Nano, Lang("ko"), CancellationToken.None)).ErrorCode);
            Assert.Empty(pc.Starts);
        }

        [Fact]
        public async Task A_driver_that_breaks_the_device_list_leaves_the_processor()
        {
            pc.Set("list-exit", unchecked((int)0xC0000005).ToString());
            var r = await New().RunAsync(Nano, Lang("ko"), CancellationToken.None);
            Assert.Equal((null, "cpu"), (r.ErrorCode, r.Device));
        }

        [Fact]
        public async Task When_nothing_keeps_up_the_fastest_is_kept()
        {
            var check = New();
            var tried = new List<string>();
            check.DevicesFor = _ => new List<string> { "slow card", "cpu" };
            check.NewTranslator = (p, d, t) =>
            {
                tried.Add(d);
                return new Timed
                {
                    FirstMs = 0,
                    Ms = d == "cpu" ? 4000 : 2600,
                    Text = "인터넷은 크다.",
                };
            };
            var r = await check.RunAsync(Small, Lang("ko"), CancellationToken.None);
            Assert.Equal(("slow card", true, false), (r.Device, r.Ok, r.KeepsUp(PackageKind.Translation)));
            Assert.Equal(new[] { "slow card", "cpu" }, tried);
        }

        [Fact]
        public async Task When_nothing_works_the_last_reason_is_given()
        {
            var check = New();
            check.DevicesFor = _ => new List<string> { FakeModels.Card, "cpu" };
            check.NewRecognizer = (p, d) => new Timed { Error = d == "cpu" ? ErrorCodes.OutOfMemory : ErrorCodes.ModelFailed };
            var r = await check.RunAsync(Nano, Lang("ko"), CancellationToken.None);
            Assert.Equal((false, ErrorCodes.OutOfMemory, "cpu"), (r.Ok, r.ErrorCode, r.Device));
        }

        [Fact]
        public async Task Leaving_the_page_ends_the_test()
        {
            var check = New();
            check.DevicesFor = _ => new List<string> { "cpu" };
            check.NewRecognizer = (p, d) => new Timed { Ms = 60_000 };
            using (var stop = new CancellationTokenSource(100))
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check.RunAsync(Nano, Lang("ko"), stop.Token)); // not "too slow"
        }

        [Fact]
        public async Task A_translation_is_judged_by_what_it_says_and_how_long_it_takes()
        {
            var check = New();
            check.DevicesFor = _ => new List<string> { FakeModels.Card, "cpu" };
            check.NewTranslator = (p, d, t) =>
                new Timed { Ms = 5, Text = d == "cpu" ? "인터넷은 대중 매체와 대인 의사소통의 요소를 결합합니다." : "?????" };
            var r = await check.RunAsync(Small, Lang("ko"), CancellationToken.None);
            Assert.Equal((true, "cpu"), (r.Ok, r.Device));
            Assert.InRange(r.Speed, 0.001, 2.5);
            check.NewTranslator = (p, d, t) => new Timed { Text = "The Internet combines elements." };
            Assert.Equal(ErrorCodes.WrongResult, (await check.RunAsync(Small, Lang("ko"), CancellationToken.None)).ErrorCode);
        }

        /// Languages in Latin letters are recognized by their common words, which must not count against them.
        /// All but the last are answers of the small translation model.
        [Theory]
        [InlineData("ko", "인터넷은 대중적 커뮤니케이션과 대인 커뮤니케이션의 요소를 결합합니다.")]
        [InlineData("ja", "インターネットは、大衆コミュニケーションと対人コミュニケーションの要素を組み合わせたものである。")]
        [InlineData("zh", "互联网结合了大众传播与人际传播的要素。")]
        [InlineData("es", "Internet combina elementos tanto de la comunicación masiva como de la interpersonal.")]
        [InlineData("fr", "Internet combine des éléments de la communication de masse et de la communication interpersonnelle.")]
        [InlineData("de", "Das Internet kombiniert Elemente sowohl der Massen- als auch der interpersonellen Kommunikation.")]
        [InlineData("it", "Internet combina elementi sia della comunicazione di massa che interpersonale.")]
        [InlineData("pt", "A Internet combina elementos tanto da comunicação de massa quanto da interpessoal.")]
        [InlineData("ru", "Интернет объединяет элементы массовой и межличностной коммуникации.")]
        [InlineData("vi", "Internet kết hợp các yếu tố của giao tiếp đại chúng và giao tiếp cá nhân.")]
        [InlineData("th", "อินเทอร์เน็ตผสมผสานองค์ประกอบของการสื่อสารในวงกว้างและการสื่อสารระหว่างบุคคลเข้าด้วยกัน")]
        [InlineData("id", "Internet menggabungkan elemen komunikasi massal dan antarpribadi.")]
        [InlineData("hi", "इंटरनेट, सामूहिक एवं आंतर-व्यक्तिगत संचार दोनों के तत्वों को एकीकृत करता है।")]
        [InlineData("ar", "الإنترنت يجمع عناصر الاتصال الجماعي والاتصال الشخصي معًا.")]
        [InlineData("tr", "İnternet, hem kitle hem de kişilerarası iletişimin unsurlarını bir araya getirir.")]
        [InlineData("pl", "Internet łączy elementy zarówno komunikacji masowej, jak i interpersonalnej.")]
        [InlineData("nl", "Het internet combineert elementen van zowel massacommunicatie als interpersoonlijke communicatie.")]
        [InlineData("uk", "Інтернет поєднує елементи як масової, так і міжособистісної комунікації.")]
        // recognized as Portuguese, the one above is not
        [InlineData("pt", "A Internet combina elementos da comunicação de massa e da comunicação interpessoal.")]
        public void Good_translations_pass_in_every_language(string code, string text)
        {
            Assert.True(LocalCheck.Plausible(ServiceCheck.SampleText, text, Lang(code)));
            Assert.False(
                LocalCheck.Plausible(
                    ServiceCheck.SampleText,
                    "The Internet has elements of the mass media and of talking to a person.",
                    Lang(code)
                )
            ); // still English
        }

        [Fact]
        public void English_from_Korean_passes()
        {
            const string source = "안녕하세요. 오늘 회의를 시작하겠습니다.";
            foreach (var t in new[] { "Hello. Let's start today's meeting.", "Hello. We are going to begin the meeting for today." })
                Assert.True(LocalCheck.Plausible(source, t, Lang("en")));
            foreach (var t in new[] { "안녕하세요. 오늘 회의 시작합니다.", "?????", "@@@ @@@", "12:30" })
                Assert.False(LocalCheck.Plausible(source, t, Lang("en")));
        }

        [Fact]
        public void Results_of_two_tests_at_the_same_time_are_both_kept()
        {
            CheckResults first = new CheckResults(pc.Store),
                second = new CheckResults(pc.Store); // each test opens the file when it begins
            first.Set(Nano, pc.Catalog, false, new DeviceResult { Device = FakeModels.Card, Speed = 0.1 });
            second.Set(
                Small,
                pc.Catalog,
                false,
                new DeviceResult
                {
                    Device = "cpu",
                    Speed = 1.234567,
                    ErrorCode = ErrorCodes.TooSlow,
                    Detail = "not finished in 90 s",
                }
            );
            var now = new CheckResults(pc.Store);
            Assert.Equal(FakeModels.Card, now.Get(Nano, pc.Catalog, false)?.Device);
            var r = now.Get(Small, pc.Catalog, false);
            Assert.Equal((false, ErrorCodes.TooSlow, "not finished in 90 s", 1.235), (r.Ok, r.ErrorCode, r.Detail, r.Speed));
            Assert.NotNull(second.Get(Nano, pc.Catalog, false));
        }

        [Theory]
        [InlineData("th-TH")]
        [InlineData("ar-SA")]
        public void The_day_of_a_test_is_the_same_whatever_calendar_Windows_shows(string culture)
        {
            Region.In(culture, () =>
            {
                new CheckResults(pc.Store).Set(Nano, pc.Catalog, false, new DeviceResult { Device = "cpu" });
                return 0;
            });
            string day = Json.Object(File.ReadAllText(Path.Combine(pc.Home, "checks.json"))).Obj(Nano.Id).Str("date");
            Assert.InRange((DateTime.Today - DateTime.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture)).TotalDays, 0, 1);
        }

        [Fact]
        public void Limits_for_keeping_up()
        {
            DeviceResult At(double speed, string error = null) => new DeviceResult { Speed = speed, ErrorCode = error };
            Assert.Equal(new[] { true, true, false }, new[] { 0.1, 0.5, 0.51 }.Select(x => At(x).KeepsUp(PackageKind.Speech)));
            Assert.Equal(new[] { true, true, false }, new[] { 0.6, 2.5, 2.6 }.Select(x => At(x).KeepsUp(PackageKind.Translation)));
            Assert.Equal(new[] { true, false }, new[] { 0.3, 0.31 }.Select(x => At(x).Live));
            Assert.False(At(0.1, ErrorCodes.WrongResult).KeepsUp(PackageKind.Speech) || At(0.1, ErrorCodes.WrongResult).Live);
        }
    }
}
