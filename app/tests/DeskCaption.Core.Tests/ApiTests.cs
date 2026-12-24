using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Config;
using DeskCaption.Engine;
using DeskCaption.Services;
using DeskCaption.Speech;
using DeskCaption.Translation;
using Xunit;
using Reply = DeskCaption.Tests.FakeService.Reply;

namespace DeskCaption.Tests
{
    /// Providers as documented (bodies read or recorded on 2026-12-23), played back by a local server: no key, no money.
    public class ApiTests
    {
        const string Key = "sk-test-0123456789abcdef";
        static readonly Language Korean = Languages.Get("ko");

        static ApiClient Api(string provider, string url, string key = Key) =>
            new ApiClient(new ServiceChoice { Provider = provider, BaseUrl = url }, key);

        static readonly float[] Second = Enumerable.Range(0, 16000).Select(i => (float)Math.Sin(i * 0.05) * 0.3f).ToArray();

        static async Task<ServiceException> Fails(Func<Task> f) => await Assert.ThrowsAsync<ServiceException>(f);

        // ---------------- requests ----------------

        [Fact]
        public async Task Speech_request_is_what_servers_expect()
        {
            using (
                var s = new FakeService(r =>
                    Reply.Json(
                        "{\"text\":\" Hello. \",\"language\":\"english\",\"segments\":[{\"no_speech_prob\":0.01,\"avg_logprob\":-0.2}]}"
                    )
                )
            )
            {
                var res = await new ApiRecognizer(Api("groq", s.Url), "").RecognizeAsync(Second, "en", true, CancellationToken.None);
                Assert.Equal("en", res.Language);
                Assert.False(res.LikelySilence);
                Assert.True(s.Requests.TryDequeue(out var q));
                Assert.Equal("/audio/transcriptions", q.Path);
                Assert.Equal("Bearer " + Key, q.Headers["Authorization"]);
                Assert.False(q.Headers.ContainsKey("Expect"));
                string boundary = Regex.Match(q.Headers["Content-Type"], "^multipart/form-data; boundary=([^\"]+)$").Groups[1].Value;
                Assert.NotEqual("", boundary);
                string raw = Encoding.GetEncoding("latin1").GetString(q.Body);
                Assert.Contains("Content-Disposition: form-data; name=\"model\"\r\n\r\nwhisper-large-v3-turbo\r\n", raw);
                Assert.Contains("name=\"response_format\"\r\n\r\nverbose_json\r\n", raw);
                Assert.Contains("name=\"language\"\r\n\r\nen\r\n", raw);
                Assert.Contains("Content-Disposition: form-data; name=\"file\"; filename=\"audio.wav\"\r\n", raw);
                Assert.DoesNotContain("filename*", raw);
                Assert.True(
                    raw.IndexOf("name=\"file\"", StringComparison.Ordinal) > raw.IndexOf("name=\"language\"", StringComparison.Ordinal),
                    "the file must be the last field"
                );
                int wav = raw.IndexOf("RIFF", StringComparison.Ordinal);
                using (var r = new NAudio.Wave.WaveFileReader(new MemoryStream(q.Body, wav, 44 + 32000)))
                {
                    Assert.Equal(16000, r.WaveFormat.SampleRate);
                    Assert.Equal(1, r.WaveFormat.Channels);
                    Assert.Equal(32000, r.Length);
                }
            }
        }

        [Fact]
        public async Task OpenAI_gets_its_own_field_names()
        {
            using (
                var s = new FakeService(r =>
                    r.Path.EndsWith("transcriptions")
                        ? Reply.Json("{\"text\":\"안녕하세요.\",\"languages\":[{\"code\":\"ko\"}]}")
                        : Reply.Json(
                            "{\"choices\":[{\"message\":{\"content\":\"번역\"},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":100,\"completion_tokens\":10}}"
                        )
                )
            )
            {
                var api = Api("openai", s.Url);
                Assert.Equal("ko", (await new ApiRecognizer(api, "").RecognizeAsync(Second, "ko", true, CancellationToken.None)).Language);
                Assert.Equal(
                    "번역",
                    await new ChatTranslator(api, "", Korean).TranslateAsync(
                        new TranslationRequest { Text = "Hi.", Context = "Before." },
                        CancellationToken.None
                    )
                );
                var q = s.Requests.ToArray();
                Assert.Contains("name=\"languages[]\"", q[0].Text);
                Assert.Contains("\r\n\r\njson\r\n", q[0].Text);
                var b = Json.Object(q[1].Text);
                Assert.Equal("gpt-6-luna", b.Str("model"));
                Assert.Equal("none", b.Str("reasoning_effort"));
                Assert.True(b.ContainsKey("max_completion_tokens"));
                Assert.False(b.ContainsKey("max_tokens"));
                Assert.False(b.ContainsKey("temperature"));
                Assert.Contains("Before.", q[1].Text);
                Assert.Contains("Korean", q[1].Text);
            }
        }

        [Fact]
        public async Task Anthropic_and_DeepL_have_their_own_shapes()
        {
            using (
                var s = new FakeService(r =>
                    r.Path == "/messages"
                        ? Reply.Json(
                            "{\"content\":[{\"type\":\"thinking\",\"thinking\":\"x\"},{\"type\":\"text\",\"text\":\"안녕하세요.\"}],\"stop_reason\":\"end_turn\",\"usage\":{\"input_tokens\":9,\"output_tokens\":3}}"
                        )
                        : Reply.Json("{\"translations\":[{\"detected_source_language\":\"EN\",\"text\":\"좋은 아침입니다.\"}]}")
                )
            )
            {
                Assert.Equal(
                    "안녕하세요.",
                    await new ChatTranslator(Api("anthropic", s.Url), "", Korean).TranslateAsync(
                        new TranslationRequest { Text = "Hello." },
                        CancellationToken.None
                    )
                );
                Assert.Equal(
                    "좋은 아침입니다.",
                    await new DeepLTranslator(Api("deepl", s.Url), Korean).TranslateAsync(
                        new TranslationRequest { Text = "Good morning.", Context = "c" },
                        CancellationToken.None
                    )
                );
                var q = s.Requests.ToArray();
                Assert.Equal(Key, q[0].Headers["x-api-key"]);
                Assert.Equal("2023-06-01", q[0].Headers["anthropic-version"]);
                Assert.False(q[0].Headers.ContainsKey("Authorization"));
                var b = Json.Object(q[0].Text);
                Assert.True(b.ContainsKey("system"));
                Assert.Single(b.List("messages"));
                Assert.False(b.ContainsKey("temperature"));
                Assert.Equal("DeepL-Auth-Key " + Key, q[1].Headers["Authorization"]);
                Assert.Equal("KO", Json.Object(q[1].Text).Str("target_lang"));
            }
        }

        [Fact]
        public void DeepL_free_keys_use_the_free_address()
        {
            Assert.Equal("https://api-free.deepl.com", Api("deepl", "", "abc:fx").BaseUrl);
            Assert.Equal("https://api.deepl.com", Api("deepl", "", "abc").BaseUrl);
        }

        [Fact]
        public async Task Unknown_server_is_learned()
        {
            int n = 0;
            using (
                var s = new FakeService(r =>
                {
                    var b = Json.Object(r.Text);
                    n++;
                    if (b.ContainsKey("temperature"))
                        return Reply.Json("{\"error\":{\"message\":\"Unsupported parameter: 'temperature'\"}}", 400);
                    if (b.ContainsKey("max_tokens"))
                        return Reply.Json(
                            "{\"error\":{\"message\":\"Unsupported parameter: 'max_tokens'. Use 'max_completion_tokens' instead.\"}}",
                            400
                        );
                    return Reply.Json("{\"choices\":[{\"message\":{\"content\":\"<think>hm</think>\\n\\\"번역\\\"\"}}]}");
                })
            )
            {
                var t = new ChatTranslator(Api("custom", s.Url, ""), "my-model", Korean);
                Assert.Equal("번역", await t.TranslateAsync(new TranslationRequest { Text = "Hi." }, CancellationToken.None));
                Assert.Equal(3, n);
                await t.TranslateAsync(new TranslationRequest { Text = "Hi again." }, CancellationToken.None);
                Assert.Equal(4, n); // remembered
                Assert.DoesNotContain(s.Requests, r => r.Headers.ContainsKey("Authorization"));
            }
        }

        [Fact]
        public async Task Speech_server_without_verbose_format()
        {
            using (
                var s = new FakeService(r =>
                    r.Text.Contains("verbose_json")
                        ? Reply.Json("{\"detail\":\"response_format not supported\"}", 422)
                        : Reply.Json("{\"text\":\"오늘 회의는 10시에 시작합니다.\"}")
                )
            )
            {
                var a = new ApiRecognizer(Api("custom", s.Url), "whisper-1");
                var r = await a.RecognizeAsync(Second, null, true, CancellationToken.None);
                Assert.Equal("ko", r.Language); // from the script
                await a.RecognizeAsync(Second, null, true, CancellationToken.None);
                Assert.Equal(3, s.Requests.Count);
            }
        }

        // ---------------- failures: recorded answers -> what the user is told ----------------

        [Theory]
        [InlineData(
            "openai",
            401,
            "{\"error\":{\"message\":\"Incorrect API key provided: sk-inval****0000\",\"type\":\"invalid_request_error\",\"param\":null,\"code\":\"invalid_api_key\"}}",
            "key_rejected",
            false
        )]
        [InlineData(
            "gemini",
            400,
            "[{\"error\":{\"code\":400,\"message\":\"Please pass a valid API key\",\"status\":\"INVALID_ARGUMENT\"}}]",
            "key_rejected",
            false
        )]
        [InlineData("deepl", 403, "{\"message\":\"Authentication failed\"}", "key_rejected", false)]
        [InlineData(
            "anthropic",
            401,
            "{\"type\":\"error\",\"error\":{\"type\":\"authentication_error\",\"message\":\"invalid x-api-key\"}}",
            "key_rejected",
            false
        )]
        [InlineData("custom", 401, "{\"detail\":\"Invalid API Key\"}", "key_rejected", false)]
        [InlineData(
            "openai",
            403,
            "{\"error\":{\"message\":\"Country, region, or territory not supported\",\"code\":\"unsupported_country_region_territory\"}}",
            "not_allowed",
            false
        )]
        [InlineData(
            "openai",
            429,
            "{\"error\":{\"message\":\"You exceeded your current quota\",\"type\":\"insufficient_quota\",\"code\":\"insufficient_quota\"}}",
            "no_credit",
            false
        )]
        [InlineData("openai", 429, "{\"error\":{\"message\":\"x\",\"code\":\"credit_balance_exhausted\"}}", "no_credit", false)]
        [InlineData("openrouter", 402, "{\"error\":{\"message\":\"Insufficient credits\",\"code\":402}}", "no_credit", false)]
        [InlineData("deepl", 456, "", "no_credit", false)]
        [InlineData(
            "openai",
            429,
            "{\"error\":{\"message\":\"Rate limit reached\",\"code\":\"rate_limit_exceeded\"}}",
            "rate_limited",
            true
        )]
        [InlineData("groq", 498, "{\"error\":{\"message\":\"capacity\"}}", "rate_limited", true)]
        [InlineData(
            "openai",
            404,
            "{\"error\":{\"message\":\"The model `x` does not exist\",\"code\":\"model_not_found\"}}",
            "model_not_found",
            false
        )]
        [InlineData(
            "groq",
            400,
            "{\"error\":{\"message\":\"The model has been decommissioned\",\"code\":\"model_decommissioned\"}}",
            "model_not_found",
            false
        )]
        [InlineData("custom", 404, "<html>not here</html>", "address_wrong", false)]
        [InlineData("custom", 200, "<html>Sign in to the guest network</html>", "address_wrong", false)]
        [InlineData("openai", 302, "", "address_wrong", false)]
        [InlineData("openai", 500, "", "service_down", true)]
        [InlineData(
            "anthropic",
            529,
            "{\"type\":\"error\",\"error\":{\"type\":\"overloaded_error\",\"message\":\"Overloaded\"}}",
            "service_down",
            true
        )]
        [InlineData("openrouter", 200, "{\"error\":{\"message\":\"Provider returned error\",\"code\":502}}", "service_down", true)]
        [InlineData("openai", 413, "<html>too large</html>", "rejected", false)]
        [InlineData("openai", 407, "", "proxy_login", false)]
        public async Task Failures_become_one_clear_code(string provider, int status, string body, string code, bool transient)
        {
            using (
                var s = new FakeService(r => new Reply
                {
                    Status = status,
                    Body = Encoding.UTF8.GetBytes(body),
                    Type = body.StartsWith("<") ? "text/html" : "application/json",
                })
            )
            {
                var e = await Fails(() => Api(provider, s.Url).GetAsync("/x", TimeSpan.FromSeconds(5), CancellationToken.None));
                Assert.Equal(code, e.Code);
                Assert.Equal(transient, e.Transient);
            }
        }

        [Theory]
        [InlineData("Retry-After", "7", 7)]
        [InlineData("retry-after-ms", "1500", 1.5)]
        [InlineData("Retry-After", "86400", 60)]
        public async Task Retry_after_is_followed(string header, string value, double seconds)
        {
            using (var s = new FakeService(r => Reply.Json("{}", 429).With(header, value)))
            {
                var e = await Fails(() => Api("groq", s.Url).GetAsync("/x", TimeSpan.FromSeconds(5), CancellationToken.None));
                Assert.Equal(seconds, e.RetryAfter.Value.TotalSeconds, 2);
            }
        }

        [Fact]
        public async Task Silence_refusal_and_closed_port()
        {
            using (var s = new FakeService(r => new Reply { Delay = TimeSpan.FromSeconds(5) }))
            {
                var e = await Fails(() => Api("openai", s.Url).GetAsync("/x", TimeSpan.FromMilliseconds(300), CancellationToken.None));
                Assert.Equal((ErrorCodes.ServiceDown, true), (e.Code, e.Transient));
                using (var cts = new CancellationTokenSource(200)) // stopping captions is not an error of the service
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                        Api("openai", s.Url).GetAsync("/x", TimeSpan.FromSeconds(5), cts.Token)
                    );
            }
            using (var closed = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                closed.Bind(new IPEndPoint(IPAddress.Loopback, 0)); // it does not listen, and no other program can take the port meanwhile
                Assert.Equal(
                    ErrorCodes.LocalServerOff,
                    (
                        await Fails(() =>
                            Api("ollama", "http://" + closed.LocalEndPoint)
                                .GetAsync("/models", TimeSpan.FromSeconds(20), CancellationToken.None)
                        )
                    ).Code
                );
            }
        }

        [Fact]
        public async Task Empty_answers_are_errors_not_blank_captions()
        {
            using (
                var s = new FakeService(r => Reply.Json("{\"choices\":[{\"message\":{\"content\":\"\"},\"finish_reason\":\"length\"}]}"))
            )
                Assert.Equal(
                    ErrorCodes.Translate,
                    (
                        await Fails(() =>
                            new ChatTranslator(Api("groq", s.Url), "", Korean).TranslateAsync(
                                new TranslationRequest { Text = "x" },
                                CancellationToken.None
                            )
                        )
                    ).Code
                );
        }

        // ---------------- keys ----------------

        [Fact]
        public async Task Keys_never_leave_in_messages_or_logs()
        {
            const string key = "my-odd-key-without-a-known-prefix-42";
            using (var s = new FakeService(r => Reply.Json("{\"error\":{\"message\":\"bad key " + key + " or sk-abcdef123456\"}}", 401)))
            {
                var e = await Fails(() => Api("custom", s.Url, key).GetAsync("/x", TimeSpan.FromSeconds(5), CancellationToken.None));
                Assert.DoesNotContain(key, e.Message);
                Assert.DoesNotContain("abcdef123456", e.Message);
            }
        }

        [Theory]
        [InlineData("http://example.com/v1", "address_not_secure")]
        [InlineData("http://8.8.8.8/v1", "address_not_secure")]
        [InlineData("ftp://example.com", "address_invalid")]
        [InlineData("https://user:pass@example.com", "address_invalid")]
        [InlineData("example.com/v1", "address_invalid")]
        [InlineData("https://example.com/v1", null)]
        [InlineData("http://localhost:11434/v1", null)]
        [InlineData("http://192.168.0.10:8000/v1", null)]
        [InlineData("http://gpu-pc:8000/v1", null)]
        public void Plain_http_only_on_private_networks(string url, string problem) => Assert.Equal(problem, Providers.AddressProblem(url));

        [Fact]
        public void A_key_belongs_to_one_server()
        {
            string Name(string url) => Providers.KeyName(new ServiceChoice { Provider = "custom", BaseUrl = url });
            Assert.Equal(Name("https://a.example/v1"), Name("https://A.example/other"));
            Assert.NotEqual(Name("https://a.example/v1"), Name("https://b.example/v1"));
            Assert.NotEqual(Name("http://localhost:1/v1"), Name("http://localhost:2/v1"));
        }

        [Fact]
        public async Task Pasted_key_with_line_break_or_korean_text()
        {
            using (var s = new FakeService(r => Reply.Json("{\"data\":[{\"id\":\"b\"},{\"id\":\"a\"}]}")))
            {
                Assert.Equal(new[] { "a", "b" }, await Api("openai", s.Url, "  " + Key + "\r\n").ListModelsAsync(CancellationToken.None));
                Assert.Equal("Bearer " + Key, s.Requests.Single().Headers["Authorization"]);
                Assert.Equal(
                    ErrorCodes.KeyRejected,
                    (
                        await Fails(() =>
                            Api("openai", s.Url, "키를 여기에").GetAsync("/x", TimeSpan.FromSeconds(1), CancellationToken.None)
                        )
                    ).Code
                );
                Assert.Equal(
                    ErrorCodes.KeyRejected,
                    (await Fails(() => Api("openai", s.Url, "").GetAsync("/x", TimeSpan.FromSeconds(1), CancellationToken.None))).Code
                );
                Assert.Single(s.Requests); // nothing was sent with an unusable key
            }
        }

        // ---------------- check, cost, languages ----------------

        [Fact]
        public async Task Check_uses_the_key_then_a_real_request()
        {
            using (
                var s = new FakeService(r =>
                    r.Path == "/models"
                        ? Reply.Json("{\"data\":[]}")
                        : Reply.Json("{\"text\":\"The Internet combines elements.\",\"language\":\"en\"}")
                )
            )
            {
                var c = new ServiceChoice { Provider = "groq", BaseUrl = s.Url };
                Assert.True((await ServiceCheck.KeyAsync(c, Key, CancellationToken.None)).Ok);
                var r = await ServiceCheck.SpeechAsync(new ApiRecognizer(new ApiClient(c, Key), ""), CancellationToken.None);
                Assert.True(r.Ok);
                Assert.StartsWith("The Internet", r.Text);
                Assert.InRange(ServiceCheck.SampleAudio().Length, 5 * 16000, 7 * 16000);
            }
            using (var s = new FakeService(r => Reply.Json("{\"error\":{\"message\":\"Invalid API Key\"}}", 401)))
                Assert.Equal(
                    "key_rejected",
                    (
                        await ServiceCheck.KeyAsync(new ServiceChoice { Provider = "groq", BaseUrl = s.Url }, Key, CancellationToken.None)
                    ).ErrorCode
                );
        }

        [Fact]
        public void Cost_follows_the_price_list()
        {
            string f = Path.Combine(Path.GetTempPath(), "lc_usage_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                using (var u = new Usage(f))
                {
                    var groq = Providers.Get("groq");
                    u.AddSpeech(groq, groq.Speech.Model, 4); // billed as 10 s
                    u.AddSpeech(groq, groq.Speech.Model, 26);
                    var m = u.ThisMonth("groq");
                    Assert.Equal(30, m.SpeechSeconds, 3);
                    Assert.Equal(36 / 3600.0 * 0.04, m.Usd, 8);
                    Assert.False(m.Incomplete);
                    u.AddTokens(groq, "another-model", 1000, 1000);
                    Assert.True(u.ThisMonth("groq").Incomplete);
                    u.AddTokens(Providers.Get("ollama"), "x", 5, 5);
                    Assert.Equal(0, u.ThisMonth("ollama").Requests);
                }
                Assert.Equal(30, new Usage(f).ThisMonth("groq").SpeechSeconds, 1);
            }
            finally
            {
                File.Delete(f);
            }
        }

        [Theory]
        [InlineData("english", "en")]
        [InlineData("Korean", "ko")]
        [InlineData("chinese", "zh")]
        [InlineData("en-US", "en")]
        [InlineData("ja", "ja")]
        [InlineData("swedish", "sv")]
        [InlineData("", null)]
        [InlineData("klingon", null)]
        public void Language_names(string said, string code) => Assert.Equal(code, SpokenLanguages.Code(said));

        [Theory]
        [InlineData("S&P 500 지수가 올랐습니다", "ko")]
        [InlineData("今日は良い天気です", "ja")]
        [InlineData("今天天气很好", "zh")]
        [InlineData("Good morning", null)]
        [InlineData("123", null)]
        public void Language_from_script(string text, string code) => Assert.Equal(code, TextRules.GuessLanguage(text));

        [Fact]
        public void Every_provider_is_complete()
        {
            Assert.Equal(Providers.All.Length, Providers.All.Select(p => p.Id).Distinct().Count());
            foreach (var p in Providers.All.Where(p => p.Id != Providers.Custom))
            {
                Assert.Null(Providers.AddressProblem(p.BaseUrl));
                Assert.True(p.Translates || p.Speech != null);
                if (p.Key == KeyUse.Required)
                {
                    Assert.StartsWith("https://", p.KeyPage);
                    Assert.StartsWith("https://", p.BillingPage);
                    Assert.StartsWith("https://", p.BaseUrl);
                }
                if (p.Speech != null)
                    Assert.NotEqual("", p.Speech.Model);
            }
        }
    }
}
