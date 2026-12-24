using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using DeskCaption.Audio;
using DeskCaption.Config;
using DeskCaption.Platform;
using DeskCaption.Services;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Xunit;

namespace DeskCaption.Tests
{
    /// Everything about settings.json that has to hold for every field and every value. Not in parallel with ConfigTests:
    /// one of its tests makes the encryption fail for a moment.
    [CollectionDefinition("Secrets", DisableParallelization = true)]
    public class SecretsCollection { }

    [Collection("Secrets")]
    public class SettingsPropertyTests : IDisposable
    {
        const string Seed = "20261223,1234567891";
        readonly TempFolder t = new TempFolder();

        public void Dispose() => t.Dispose();

        /// Data protection refuses SSH key sessions, see ConfigTests.
        static SettingsPropertyTests()
        {
            Secrets.Protect("probe");
            if (!Secrets.Unavailable)
                return;
            Func<byte[], byte[]> flip = b => b.Select(x => (byte)(x ^ 0x5A)).ToArray();
            Secrets.Encrypt = flip;
            Secrets.Decrypt = flip;
        }

        static readonly FieldInfo[] Fields = typeof(Settings).GetFields(BindingFlags.Public | BindingFlags.Instance);

        /// A value other than the default for every field. A new field has to be added here.
        static Settings Unusual()
        {
            var values = new Dictionary<string, object>
            {
                ["Mode"] = AppMode.Team,
                ["Team"] = new TeamServer
                {
                    Host = "192.0.2.10",
                    Port = 4443,
                    Token = "token-1",
                    CertSha256 = new string('B', 64),
                    Name = "팀 \"A\"",
                },
                ["Speech"] = new ServiceChoice
                {
                    Provider = "custom",
                    Model = "whisper",
                    BaseUrl = "http://localhost:8000/v1",
                },
                ["Translation"] = new ServiceChoice
                {
                    Provider = "deepl",
                    Model = "m",
                    BaseUrl = "https://example.com",
                },
                ["Keys"] = new Dictionary<string, string> { ["deepl"] = "0000-1111:fx", ["custom@localhost:8000"] = "열쇠" },
                ["SpokenLanguage"] = "sv",
                ["TargetLanguage"] = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "uk" ? "pl" : "uk",
                ["LiveTextWithApi"] = true,
                ["ModelHome"] = @"D:\모델 folder\",
                ["Device"] = "Vulkan1",
                ["SoundDevice"] = "{0.0.0.00000000}.{1f2e}",
                ["UiLanguage"] = "ko",
                ["FontSize"] = 11.3f,
                ["Translate"] = true,
                ["Opacity"] = 55,
                ["Bounds"] = new[] { -1920, 5, 640, 200 },
                ["HideFromCapture"] = true,
                ["StartWithWindows"] = true,
                ["CheckForUpdates"] = false,
                ["UpdateChecked"] = "2026-12-23",
                ["SaveFolder"] = @"\\server\자막",
                ["SaveFormat"] = "md",
                ["InvitesUsed"] = new List<string> { "0a1b2c3d", "4e5f6071" },
                ["AskToSave"] = false,
                ["SetupStep"] = "download",
            };
            Assert.Equal(Fields.Select(f => f.Name).OrderBy(n => n), values.Keys.OrderBy(n => n));
            var s = new Settings();
            foreach (var f in Fields)
            {
                Assert.NotEqual(Show(f.GetValue(s)), Show(values[f.Name]));
                f.SetValue(s, values[f.Name]);
            }
            return s;
        }

        static string Show(object v) =>
            v == null ? "null"
            : v is string || v is ValueType ? Convert.ToString(v, CultureInfo.InvariantCulture)
            : v is Dictionary<string, string> d ? string.Join(";", d.OrderBy(k => k.Key).Select(k => k.Key + "=" + k.Value))
            : v is int[] a ? string.Join(",", a)
            : v is List<string> l ? string.Join(",", l)
            : string.Join(";", v.GetType().GetFields().Select(f => f.Name + "=" + Show(f.GetValue(v))));

        static void Same(Settings a, Settings b)
        {
            foreach (var f in Fields)
                Assert.Equal(f.Name + ": " + Show(f.GetValue(a)), f.Name + ": " + Show(f.GetValue(b)));
        }

        [Fact]
        public void Every_field_survives_a_restart()
        {
            var s = Unusual();
            s.Save(t["new folder\\settings.json"]);
            Same(s, Settings.Load(t["new folder\\settings.json"]));
            s.Save(t["new folder\\settings.json"]); // over an earlier one
            Same(s, Settings.Load(t["new folder\\settings.json"]));
            Assert.Equal(new[] { "settings.json" }, Directory.GetFiles(t["new folder"]).Select(Path.GetFileName));
        }

        [Theory]
        [InlineData("fa-IR")]
        [InlineData("de-DE")]
        [InlineData("tr-TR")]
        public void The_region_of_the_PC_does_not_matter(string culture)
        {
            var s = Unusual();
            Same(s, Settings.FromJson(Region.In(culture, s.ToJson)));
            Same(s, Region.In(culture, () => Settings.FromJson(s.ToJson())));
        }

        [Fact]
        public void What_is_not_in_the_file_gets_the_usual_value()
        {
            Same(new Settings(), Settings.FromJson("{}"));
            Same(new Settings(), Settings.FromJson(new Settings().ToJson()));
            Same(new Settings(), Settings.Load(t["missing.json"], t["missing.txt"]));
        }

        [Fact]
        public void A_copy_shares_nothing_with_the_original()
        {
            var s = Unusual();
            var c = s.Clone();
            Same(s, c);
            foreach (var f in Fields.Where(f => !f.FieldType.IsValueType && f.FieldType != typeof(string)))
                Assert.NotSame(f.GetValue(s), f.GetValue(c));
            c.Team.Token = "other";
            c.Speech.Model = "other";
            c.Translation.Provider = "none";
            c.Keys["deepl"] = "other";
            c.Bounds[0] = 7;
            c.AskToSave = true;
            Same(Unusual(), s);
            Assert.Null(new Settings().Clone().Team);
        }

        [Fact]
        public void A_damaged_file_is_kept_for_repair()
        {
            File.WriteAllText(t["settings.json"], "{\"mode\":\"this_pc\",");
            Same(new Settings(), Settings.Load(t["settings.json"]));
            Assert.Equal("{\"mode\":\"this_pc\",", File.ReadAllText(t["settings.json.damaged"]));
        }

        [Fact]
        public void Secrets_from_another_PC_are_asked_for_again()
        {
            string json = Unusual().ToJson();
            var works = Secrets.Decrypt;
            try
            {
                Secrets.Decrypt = _ => throw new System.Security.Cryptography.CryptographicException("another account");
                var r = Settings.FromJson(json);
                Assert.Empty(r.Keys);
                Assert.Equal((AppMode.NotSetUp, (TeamServer)null), (r.Mode, r.Team));
                Assert.Equal(("ko", 55), (r.UiLanguage, r.Opacity)); // the rest still counts
            }
            finally
            {
                Secrets.Decrypt = works;
            }
        }

        static readonly string[] Names = Json.Object(new Settings().ToJson()).Keys.Concat(new[] { "team", "from_the_future" }).ToArray();
        static Gen<string> AnyValue =>
            Gen.Elements(
                "null",
                "true",
                "false",
                "-1",
                "0",
                "7",
                "1e300",
                "-1e300",
                "99999999999",
                "\"\"",
                "\"NaN\"",
                "\"Infinity\"",
                "\"big\"",
                "\"team\"",
                "\"AAAA\"",
                "[]",
                "{}",
                "[1,2,3,4]",
                "[1.5,2,3,4]",
                "[null]",
                "{\"provider\":null,\"model\":5}",
                "{\"host\":\"h\",\"token\":\"AAAA\"}",
                "{\"openai\":[1],\"groq\":null,\"x\":\"not base64!\"}",
                "\"\\u0000\\ud800\""
            );

        [Property(MaxTest = 1000, Replay = Seed)]
        public Property Any_value_in_any_field_gives_usable_settings() =>
            Prop.ForAll(
                (from name in Gen.Elements(Names) from value in AnyValue select (name, value))
                    .ListOf()
                    .ToArbitrary(),
                fields =>
                {
                    string json =
                        "{" + string.Join(",", fields.GroupBy(f => f.name).Select(f => "\"" + f.Key + "\":" + f.First().value)) + "}";
                    var s = Settings.FromJson(json).Clone();
                    Assert.InRange(s.FontSize, Settings.MinFont, Settings.MaxFont);
                    Assert.InRange(s.Opacity, Settings.MinOpacity, 100);
                    Assert.True(s.Bounds.Length == 0 || (s.Bounds.Length == 4 && s.Bounds[2] > 0 && s.Bounds[3] > 0));
                    Assert.NotNull(Languages.Get(s.TargetLanguage));
                    Assert.NotNull(s.Speech.Provider);
                    Assert.NotNull(s.Translation.Provider);
                    Assert.Contains(s.SaveFormat, DeskCaption.Engine.Transcript.Formats);
                    Assert.True(s.Mode != AppMode.Team || s.Team != null);
                    foreach (var f in Fields.Where(f => f.FieldType == typeof(string)))
                        Assert.NotNull(f.GetValue(s));
                    Same(s, Settings.FromJson(s.ToJson()));
                }
            );
    }

    public class InviteTests
    {
        const string Seed = "20261223,1234567891";
        static readonly TeamServer Server = new TeamServer
        {
            Host = "192.0.2.10",
            Port = 18443,
            Token = "abcDEF_-123",
            CertSha256 = new string('A', 64),
            Name = "Research team",
        };
        static readonly string Code = InviteCode.Encode(Server);

        static string Show(TeamServer s) => s == null ? null : string.Join("|", s.Host, s.Port, s.Token, s.CertSha256, s.Name);

        static Gen<string> Text(int least) =>
            Gen.Elements(
                    "a",
                    "Z",
                    "0",
                    "-",
                    "_",
                    "+",
                    "/",
                    "=",
                    " ",
                    "\"",
                    "\\",
                    "<",
                    "&",
                    "é",
                    "팀",
                    "字",
                    "\uD83D\uDE00",
                    "\r\n",
                    "\u200B",
                    "-0123abcd"
                )
                .ListOf()
                .Where(x => x.Count >= least)
                .Select(x => string.Concat(x));

        static Arbitrary<TeamServer> Servers =>
            (
                from host in Gen.Elements("192.0.2.10", "2001:db8::1:2", "captions.example.com", "PC-01", "localhost")
                from port in Gen.Choose(1, 65535)
                from token in Text(1)
                from cert in Gen.ArrayOf(Gen.Elements("0123456789abcdefABCDEF".ToCharArray()), 64)
                from name in Text(0)
                select new TeamServer
                {
                    Host = host,
                    Port = port,
                    Token = token,
                    CertSha256 = new string(cert),
                    Name = InviteCode.Shown(name),
                }
            ).ToArbitrary();

        [Property(MaxTest = 500, Replay = Seed)]
        public Property What_is_encoded_is_decoded() => Prop.ForAll(Servers, s =>
            {
                string code = InviteCode.Encode(s);
                Assert.Matches("^[A-Za-z0-9_-]+$", code); // no character a messenger or a shell changes
                Assert.Equal(Show(s), Show(InviteCode.Decode(code)));
                Assert.Equal(InviteCode.Fingerprint(s), InviteCode.Fingerprint(InviteCode.Decode(code)));
                Assert.DoesNotContain(InviteCode.Fingerprint(s), code);
            });

        static readonly string[] Breaks = { " ", "\r\n", "\t", "\u200B", "\uFEFF", "\u00A0" };

        [Property(MaxTest = 500, Replay = Seed)]
        public Property A_code_is_found_in_any_message() =>
            Prop.ForAll(
                (
                    from before in Gen.Elements(
                        "",
                        "Your code: ",
                        "초대 코드입니다\n",
                        "DESKCAPTION1-",
                        "code=",
                        "DESKCAPTION1-abc-0123abcd ",
                        "\""
                    )
                    from after in Gen.Elements(
                        "",
                        "\r\nBest regards",
                        " and this is it",
                        ".",
                        "\"",
                        "\n감사합니다",
                        "-",
                        " - 0123abcd",
                        "0",
                        " " + Code
                    )
                    from breaks in (from at in Gen.Choose(1, Code.Length - 1) from b in Gen.Elements(Breaks) select (at, b)).ListOf()
                    select (before, after, breaks)
                ).ToArbitrary(),
                x =>
                {
                    string code = Code;
                    foreach (var (at, b) in x.breaks)
                        code = code.Insert(at, b);
                    Assert.Equal(Show(Server), Show(InviteCode.Decode(x.before + code + x.after)));
                }
            );

        [Property(MaxTest = 1000, Replay = Seed)]
        public Property One_wrong_character_is_noticed() =>
            Prop.ForAll(
                (
                    from at in Gen.Choose(0, Code.Length - 1)
                    from c in Gen.Elements("abcXYZ0189-_ .".ToCharArray())
                    select (at, c)
                ).ToArbitrary(),
                x =>
                {
                    string damaged = Code.Remove(x.at, 1).Insert(x.at, x.c.ToString());
                    Assert.Equal(damaged == Code ? Show(Server) : null, Show(InviteCode.Decode(damaged)));
                }
            );

        [Fact]
        public void A_code_that_is_cut_off_is_noticed()
        {
            for (int n = 0; n < Code.Length; n++)
                Assert.Null(InviteCode.Decode(Code.Substring(0, n)));
            for (int n = 1; n < Code.Length; n++)
                Assert.Null(InviteCode.Decode(Code.Substring(n)));
        }

        [Fact]
        public void A_code_that_leads_nowhere_is_refused()
        {
            TeamServer With(Action<TeamServer> change)
            {
                var s = Server.Clone();
                change(s);
                return InviteCode.Decode(InviteCode.Encode(s));
            }
            Assert.NotNull(With(s => { }));
            Assert.Null(With(s => s.Port = 0));
            Assert.Null(With(s => s.Port = 65536));
            Assert.Null(With(s => s.Host = ""));
            Assert.Null(With(s => s.Host = "example.com/path"));
            Assert.Null(With(s => s.Host = "user@example.com"));
            Assert.Null(With(s => s.Token = null));
            Assert.Null(With(s => s.CertSha256 = "AB"));
            Assert.Null(With(s => s.CertSha256 = new string('A', 63) + "\n"));
        }

        [Property(MaxTest = 500, Replay = Seed)]
        public void Other_text_is_no_code(string text)
        {
            Assert.Null(InviteCode.Decode(text));
            Assert.Null(InviteCode.Decode("DESKCAPTION1-" + text));
        }

        // ---------------- files ----------------

        [Fact]
        public void From_a_text_file()
        {
            using (var t = new TempFolder())
            {
                foreach (
                    var encoding in new Encoding[]
                    {
                        new UTF8Encoding(false),
                        new UTF8Encoding(true),
                        Encoding.Unicode,
                        Encoding.BigEndianUnicode,
                    }
                )
                {
                    File.WriteAllText(t["DeskCaption.invite"], "연결 정보\r\n" + Code + "\r\nKeep this file to yourself.\r\n", encoding);
                    Assert.Equal(Show(Server), Show(InviteCode.FromText(t["DeskCaption.invite"])));
                }
                File.WriteAllText(t["large.txt"], Code + new string(' ', 70_000));
                Assert.Null(InviteCode.FromText(t["large.txt"])); // not an invite but somebody's document
                File.WriteAllText(t["empty.txt"], "");
                Assert.Null(InviteCode.FromText(t["empty.txt"]));
                Assert.Null(InviteCode.FromText(t["missing.txt"]));
                using (File.Open(t["DeskCaption.invite"], FileMode.Open, FileAccess.Read, FileShare.None))
                    Assert.Null(InviteCode.FromText(t["DeskCaption.invite"]));
            }
        }

        [Fact]
        public void From_the_end_of_a_program()
        {
            using (var t = new TempFolder())
            {
                var program = new byte[150_000];
                new Random(2).NextBytes(program);
                TeamServer Read(params object[] parts)
                {
                    File.WriteAllBytes(t["app.exe"], parts.SelectMany(p => p as byte[] ?? Encoding.ASCII.GetBytes((string)p)).ToArray());
                    using (File.Open(t["app.exe"], FileMode.Open, FileAccess.Read, FileShare.Read))
                        return InviteCode.FromFile(t["app.exe"]); // running programs are open
                }
                string other = InviteCode.Encode(
                    new TeamServer
                    {
                        Host = "192.0.2.99",
                        Token = "t",
                        CertSha256 = new string('0', 64),
                    }
                );
                Assert.Null(Read(program));
                Assert.Equal(Show(Server), Show(Read(program, "\n" + Code + "\n")));
                Assert.Equal(Show(Server), Show(Read(program, "\n" + Code))); // the last line without its end
                Assert.Equal(Show(Server), Show(Read(program, "\n" + Code + "\n", program.Take(20_000).ToArray()))); // signed afterwards
                Assert.Equal(Show(Server), Show(Read(program, "\n" + other + "\n\n" + Code + "\n"))); // the later one counts
                Assert.Null(Read(program, "\n" + Code.Substring(0, 60) + "\n"));
                Assert.Null(Read(program, "\n" + Code + "\n", program)); // too far from the end to be one of ours
                Assert.Null(Read(""));
                Assert.Equal(Show(Server), Show(Read(Code)));
                Assert.Null(InviteCode.FromFile(t["missing.exe"]));
            }
        }
    }

    public class UsageTests
    {
        static readonly Provider OpenAi = Providers.Get("openai"),
            DeepL = Providers.Get("deepl");
        static string ThisMonth => DateTime.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture);

        [Fact]
        public void Adds_up_over_restarts_and_keeps_services_apart()
        {
            using (var t = new TempFolder())
            {
                for (int i = 0; i < 3; i++)
                    using (var u = new Usage(t["sub\\usage.json"]))
                    {
                        u.AddSpeech(OpenAi, OpenAi.Speech.Model, 1800);
                        u.AddTokens(OpenAi, OpenAi.Chat.Model, 1_000_000, 100_000);
                        u.AddCharacters(DeepL, 40);
                    }
                var m = new Usage(t["sub\\usage.json"]).ThisMonth("openai");
                Assert.Equal((5400.0, 6, 0L, false), (m.SpeechSeconds, m.Requests, m.Characters, m.Incomplete));
                Assert.Equal(
                    1.5 * OpenAi.Speech.UsdPerHour + 3 * OpenAi.Chat.UsdPerMillionIn + 0.3 * OpenAi.Chat.UsdPerMillionOut,
                    m.Usd,
                    4
                );
                var d = new Usage(t["sub\\usage.json"]).ThisMonth("deepl");
                // no price known: said so
                Assert.Equal((0.0, 3, 120L, true, 0.0), (d.SpeechSeconds, d.Requests, d.Characters, d.Incomplete, d.Usd));
                Assert.Equal(0, new Usage(t["sub\\usage.json"]).ThisMonth("groq").Requests);
            }
        }

        [Fact]
        public void Models_without_a_known_price_are_said_to_be_missing()
        {
            using (var t = new TempFolder())
            using (var u = new Usage(t["usage.json"]))
            {
                u.AddSpeech(OpenAi, "another-model", 60);
                Assert.Equal(
                    (60.0, 0.0, true),
                    (u.ThisMonth("openai").SpeechSeconds, u.ThisMonth("openai").Usd, u.ThisMonth("openai").Incomplete)
                );
                u.AddSpeech(Providers.Get(Providers.Custom), "", 60);
                Assert.True(u.ThisMonth(Providers.Custom).Incomplete);
            }
        }

        [Fact]
        public void Earlier_months_stay_in_the_file_but_do_not_count()
        {
            using (var t = new TempFolder())
            {
                var old = Enumerable
                    .Range(0, 80)
                    .ToDictionary(
                        i => $"{1950 + i / 12}-{i % 12 + 1:00}/openai",
                        i => (object)new Dictionary<string, object> { ["requests"] = i, ["usd"] = 1.5 }
                    );
                File.WriteAllText(t["usage.json"], Json.Write(old));
                using (var u = new Usage(t["usage.json"]))
                {
                    Assert.Equal(0, u.ThisMonth("openai").Requests);
                    u.AddCharacters(OpenAi, 1);
                }
                var saved = Json.Object(File.ReadAllText(t["usage.json"]));
                Assert.Equal(60, saved.Count); // five years are enough
                Assert.Contains(ThisMonth + "/openai", saved.Keys);
                Assert.Contains("1956-08/openai", saved.Keys);
                Assert.DoesNotContain("1950-01/openai", saved.Keys);
                Assert.Equal(79, saved.Obj("1956-08/openai").Int("requests"));
            }
        }

        [Theory]
        [InlineData("ar-SA")]
        [InlineData("th-TH")]
        [InlineData("fa-IR")]
        public void Months_are_those_of_the_bill_whatever_calendar_Windows_shows(string culture)
        {
            using (var t = new TempFolder())
            {
                Region.In(culture, () =>
                {
                    using (var u = new Usage(t["usage.json"]))
                        u.AddCharacters(DeepL, 5);
                    return 0;
                });
                Assert.Equal(ThisMonth + "/deepl", Json.Object(File.ReadAllText(t["usage.json"])).Keys.Single());
                Assert.Equal(5, new Usage(t["usage.json"]).ThisMonth("deepl").Characters);
            }
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("[]")]
        [InlineData("{\"2026-12/openai\":5}")]
        public void A_damaged_file_does_not_stop_the_counting(string content)
        {
            using (var t = new TempFolder())
            {
                File.WriteAllText(t["usage.json"], content);
                using (var u = new Usage(t["usage.json"]))
                    u.AddCharacters(DeepL, 5);
                Assert.Equal(5, new Usage(t["usage.json"]).ThisMonth("deepl").Characters);
            }
        }

        [Fact]
        public void Nothing_is_lost_when_the_file_is_in_use_for_a_moment()
        {
            using (var t = new TempFolder())
            {
                File.WriteAllText(t["usage.json"], "{}");
                var u = new Usage(t["usage.json"]);
                u.AddCharacters(DeepL, 5);
                using (File.Open(t["usage.json"], FileMode.Open, FileAccess.Read, FileShare.None))
                    u.Save(); // a backup program, a virus scanner
                u.Dispose();
                Assert.Equal(5, new Usage(t["usage.json"]).ThisMonth("deepl").Characters);
            }
        }

        [Fact]
        public void Nothing_used_writes_nothing()
        {
            using (var t = new TempFolder())
            {
                using (var u = new Usage(t["usage.json"]))
                    u.AddTokens(Providers.Get("ollama"), "x", 5, 5);
                Assert.False(File.Exists(t["usage.json"]));
            }
        }

        [Fact]
        public void Counts_from_several_threads()
        {
            using (var t = new TempFolder())
            using (var u = new Usage(t["usage.json"]))
            {
                Parallel.For(0, 1000, i => u.AddCharacters(DeepL, 1));
                Assert.Equal((1000L, 1000), (u.ThisMonth("deepl").Characters, u.ThisMonth("deepl").Requests));
            }
        }
    }

    public class LogMaskTests
    {
        const string Seed = "20261223,1234567891";

        [Theory]
        [InlineData("x-api-key: {0}", "0123456789abcdef")]
        [InlineData("API_KEY={0}", "0123456789abcdef")]
        [InlineData("{{\"apiKey\":\"{0}\"}}", "0123456789abcdef")]
        [InlineData("BEARER {0}", "0123456789abcdef")]
        [InlineData("Authorization: Bearer {0}", "a.b-c_d.e-f_g")]
        [InlineData("Authorization: DeepL-Auth-Key {0}", "0123abcd-0123-4567-89ab-0123456789ab:fx")]
        [InlineData("?token={0}&x=1", "Zm9vYmFyMTIzNDU2Nzg5MA")]
        [InlineData("\"token\": \"{0}\"", "Zm9vYmFyMTIzNDU2Nzg5MA")]
        [InlineData("refused: {0}", "sk-proj-0123456789abcdefghij")]
        [InlineData("refused: {0}", "sk-ant-api03-0123456789abcdefghij")]
        [InlineData("refused: {0}", "sk-or-v1-0123456789abcdefghij")]
        [InlineData("refused: {0}.", "gsk_0123456789abcdefghij")]
        [InlineData("({0})", "xai-0123456789abcdefghij")]
        [InlineData("key={0}", "AIzaSy0123456789abcdefghij")]
        public void No_key_or_token_reaches_the_file(string line, string secret)
        {
            string masked = Log.Mask(string.Format(line, secret));
            Assert.Contains("***", masked);
            Assert.DoesNotContain(secret, masked);
            Assert.DoesNotContain(secret.Substring(secret.Length - 6), masked);
        }

        [Fact]
        public void An_invite_code_is_a_secret_too()
        {
            string code = InviteCode.Encode(
                new TeamServer
                {
                    Host = "192.0.2.10",
                    Token = "t-0123456789",
                    CertSha256 = new string('A', 64),
                }
            );
            Assert.Equal("no team server behind ***", Log.Mask("no team server behind " + code));
        }

        [Theory]
        [InlineData("download speech-nano: complete, 89,564,544 bytes verified")]
        [InlineData("error offline: No such host is known")]
        [InlineData("groq POST /audio/transcriptions: 401 invalid_api_key -> key_rejected after 120 ms")]
        [InlineData("start 2.0.0, Microsoft Windows NT 10.0.26100.0, .NET 4.0.30319.42000")]
        [InlineData("update check: HTTP 404")]
        [InlineData("")]
        public void Ordinary_lines_are_left_alone(string line) => Assert.Equal(line, Log.Mask(line));

        [Property(MaxTest = 500, Replay = Seed)]
        public Property Keys_are_masked_in_any_company() =>
            Prop.ForAll(
                (
                    from prefix in Gen.Elements("sk-", "sk-ant-", "gsk_", "xai-", "AIza", "Bearer ", "api_key=", "token: ")
                    from key in Gen.ArrayOf(Gen.Elements("abcXYZ0189-_".ToCharArray()), 24)
                    from before in Gen.Elements("", " ", "\"", "failed: ", "키: ", "=", "/")
                    from after in Gen.Elements("", " ", "\"", ", retry", "\r\n", "입니다")
                    select (before, prefix, key: new string(key), after)
                ).ToArbitrary(),
                x =>
                {
                    string masked = Log.Mask(x.before + x.prefix + x.key + x.after);
                    Assert.DoesNotContain(x.key, masked);
                    Assert.StartsWith(x.before, masked);
                    Assert.EndsWith(x.after, masked);
                    Assert.Equal(masked, Log.Mask(masked));
                }
            );

        [Property(MaxTest = 500, Replay = Seed)]
        public void Never_throws(string text) => Assert.NotNull(Log.Mask(text));

        /// On a Turkish Windows "I" is not the capital of "i" for a pattern that was not told otherwise: keys would get past the
        /// mask. The patterns are made once, so nothing but a run of all tests with --culture tr-TR shows it as it happens.
        [Fact]
        public void Patterns_that_ignore_case_do_so_in_every_region()
        {
            var patterns = typeof(Log)
                .Assembly.GetTypes()
                .SelectMany(t => t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                .Where(f => f.FieldType == typeof(Regex))
                .Select(f => (Regex)f.GetValue(null))
                .Where(r => r.Options.HasFlag(RegexOptions.IgnoreCase) || r.ToString().Contains("(?i)"))
                .ToList();
            Assert.InRange(patterns.Count, 3, 100);
            Assert.All(patterns, r => Assert.True(r.Options.HasFlag(RegexOptions.CultureInvariant), r.ToString()));
        }
    }

    public class SegmenterPropertyTests
    {
        const string Seed = "20261223,1234567891";
        const int Window = SileroVad.Window;

        /// The conversation is noise in windows of random loudness, so every piece of it can be found again.
        [Property(MaxTest = 200, EndSize = 60, Replay = Seed)]
        public Property Sentences_are_pieces_of_the_input_and_no_speech_is_left_out() =>
            Prop.ForAll(
                (
                    from talk in (
                        from windows in Gen.Choose(1, 60)
                        from loud in Gen.Elements(true, true, false)
                        select (windows, loud)
                    ).ListOf()
                    from chunk in Gen.Elements(160, 512, 1600, 5000)
                    from pause in Gen.Elements(0.2, 0.6, 1.5)
                    from longest in Gen.Elements(1.0, 3.0, 12.0)
                    select (talk, chunk, pause, longest)
                ).ToArbitrary(),
                x =>
                {
                    var random = new Random(1);
                    // in the end everybody is quiet
                    var loud = x.talk.SelectMany(p => Enumerable.Repeat(p.loud, p.windows)).Concat(Enumerable.Repeat(false, 60)).ToArray();
                    var input = loud.SelectMany(l =>
                            Enumerable.Range(0, Window).Select(i => (float)(random.NextDouble() - 0.5) * (l ? 1 : 0.1f))
                        )
                        .ToArray();
                    var s = new Segmenter(new LoudnessDetector(), new SegmenterOptions { PauseSec = x.pause, MaxSec = x.longest });
                    var sentences = new List<Utterance>();
                    var live = new List<Utterance>();
                    s.Final += sentences.Add;
                    s.Interim += live.Add;
                    for (int i = 0; i < input.Length; i += x.chunk)
                    {
                        var part = new float[Math.Min(x.chunk, input.Length - i)];
                        Array.Copy(input, i, part, 0, part.Length);
                        s.Feed(part, part.Length);
                    }

                    var covered = new bool[loud.Length];
                    int end = 0;
                    foreach (var u in sentences)
                    {
                        int from = (int)Math.Round(u.Start * SileroVad.SampleRate);
                        Assert.True(from >= end); // in order, nothing twice
                        end = from + u.Audio.Length;
                        Assert.True(Same(input, from, u.Audio, u.Audio.Length));
                        Assert.True(u.Seconds <= x.longest + 0.04);
                        for (int w = from / Window; w < end / Window; w++)
                            covered[w] = true;
                    }
                    Assert.Equal(Enumerable.Range(1, sentences.Count), sentences.Select(u => u.Id));
                    Assert.DoesNotContain(Enumerable.Range(0, loud.Length), w => loud[w] && !covered[w]);
                    Assert.All(live, l =>
                    {
                        var whole = sentences.Single(u => u.Id == l.Id).Audio;
                        Assert.True(Same(whole, 0, l.Audio, Math.Min(whole.Length, l.Audio.Length)));
                    });
                    Assert.False(s.Speaking);
                }
            );

        // Assert.Equal takes a minute for this many samples
        static bool Same(float[] a, int at, float[] b, int n)
        {
            for (int i = 0; i < n; i++)
                if (a[at + i] != b[i])
                    return false;
            return true;
        }
    }
}
