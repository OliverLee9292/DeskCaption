using System;
using System.IO;
using System.Linq;
using DeskCaption.Config;
using DeskCaption.Platform;
using Xunit;

namespace DeskCaption.Tests
{
    public class ConfigTests : IDisposable
    {
        readonly TempFolder dir = new TempFolder();

        public void Dispose() => dir.Dispose();

        string F(string n) => dir[n];

        static TeamServer Server =>
            new TeamServer
            {
                Host = "192.168.0.10",
                Port = 18443,
                Token = "abcDEF_-123",
                CertSha256 = new string('A', 64),
                Name = "리서치팀",
            };

        /// Data protection refuses SSH key sessions; the file format is tested with a stand-in there.
        static ConfigTests()
        {
            Secrets.Protect("probe");
            if (!Secrets.Unavailable)
                return;
            Func<byte[], byte[]> flip = b => b.Select(x => (byte)(x ^ 0x5A)).ToArray();
            Secrets.Encrypt = flip;
            Secrets.Decrypt = flip;
        }

        [Fact]
        public void Windows_data_protection_round_trip()
        {
            byte[] b = null;
            try
            {
                b = System.Security.Cryptography.ProtectedData.Protect(
                    new byte[] { 1, 2, 3 },
                    null,
                    System.Security.Cryptography.DataProtectionScope.CurrentUser
                );
            }
            catch (System.Security.Cryptography.CryptographicException) { }
            Assert.SkipWhen(b == null, "data protection is not available in this session");
            Assert.Equal("key-123", Secrets.Unprotect(Secrets.Protect("key-123")));
            Assert.Equal("", Secrets.Unprotect(Convert.ToBase64String(new byte[64])));
        }

        [Fact]
        public void Without_data_protection_a_key_is_dropped_rather_than_written_in_clear()
        {
            var saved = Secrets.Encrypt;
            try
            {
                Secrets.Encrypt = _ => throw new System.Security.Cryptography.CryptographicException("refused");
                var s = new Settings { Mode = AppMode.ThisPc };
                s.Keys["openai"] = "sk-plain-plain-plain-plain";
                s.Save(F("settings.json"));
                Assert.DoesNotContain("sk-plain", File.ReadAllText(F("settings.json")));
                Assert.True(Secrets.Unavailable);
            }
            finally
            {
                Secrets.Encrypt = saved;
            }
        }

        [Fact]
        public async System.Threading.Tasks.Task A_settings_file_that_somebody_holds_for_a_moment_is_waited_for()
        {
            new Settings { FontSize = 23 }.Save(F("settings.json"));
            var scanner = new FileStream(F("settings.json"), FileMode.Open, FileAccess.Read, FileShare.None);
            var release = System.Threading.Tasks.Task.Run(async () =>
            {
                await System.Threading.Tasks.Task.Delay(300);
                scanner.Dispose();
            });
            Assert.Equal(23, Settings.Load(F("settings.json")).FontSize); // not the defaults, which the next save would write over it
            await release;
            Assert.False(File.Exists(F("settings.json.damaged")));
        }

        [Fact]
        public void Settings_survive_a_round_trip()
        {
            var s = new Settings
            {
                Mode = AppMode.Team,
                Team = Server,
                FontSize = 14.5f,
                Opacity = 70,
                Translate = true,
                Bounds = new[] { -1200, 10, 900, 300 },
                TargetLanguage = "ja",
                SpokenLanguage = "en",
            };
            s.Keys["openai"] = "sk-test-0123456789abcdef";
            s.Speech = new ServiceChoice
            {
                Provider = "custom",
                Model = "whisper",
                BaseUrl = "http://localhost:8000/v1",
            };
            s.Save(F("settings.json"));
            var r = Settings.Load(F("settings.json"));
            Assert.Equal(AppMode.Team, r.Mode);
            Assert.Equal((Server.Host, Server.Token, Server.Name), (r.Team.Host, r.Team.Token, r.Team.Name));
            Assert.Equal((14.5f, 70, true, "ja", "en"), (r.FontSize, r.Opacity, r.Translate, r.TargetLanguage, r.SpokenLanguage));
            Assert.Equal(s.Bounds, r.Bounds);
            Assert.Equal("sk-test-0123456789abcdef", r.KeyFor("openai"));
            Assert.Equal(("custom", "whisper", "http://localhost:8000/v1"), (r.Speech.Provider, r.Speech.Model, r.Speech.BaseUrl));
        }

        [Fact]
        public void Keys_and_tokens_are_never_readable_in_the_file()
        {
            var s = new Settings { Mode = AppMode.Team, Team = Server };
            s.Keys["groq"] = "gsk_secret_value_1234567890";
            s.Save(F("settings.json"));
            string text = File.ReadAllText(F("settings.json"));
            Assert.DoesNotContain("gsk_secret", text);
            Assert.DoesNotContain(Server.Token, text);
        }

        [Fact]
        public void Fields_of_a_newer_version_are_kept()
        {
            File.WriteAllText(F("settings.json"), "{\"version\":9,\"mode\":\"this_pc\",\"from_the_future\":{\"x\":1}}");
            var s = Settings.Load(F("settings.json"));
            s.Save(F("settings.json"));
            Assert.Contains("from_the_future", File.ReadAllText(F("settings.json")));
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("[1,2]")]
        [InlineData("{\"mode\":")]
        [InlineData("{\"font_size\":\"big\",\"opacity\":9999,\"bounds\":[1],\"mode\":\"team\"}")]
        public void A_damaged_file_gives_usable_defaults(string content)
        {
            File.WriteAllText(F("settings.json"), content);
            var s = Settings.Load(F("settings.json"));
            Assert.Equal(AppMode.NotSetUp, s.Mode);
            Assert.InRange(s.Opacity, Settings.MinOpacity, 100);
            Assert.InRange(s.FontSize, Settings.MinFont, Settings.MaxFont);
        }

        [Fact]
        public void Version_1_window_settings_carry_over()
        {
            File.WriteAllLines(F("settings.txt"), new[] { "v=3", "font=13", "tr=1", "op=75", "bounds=10,20,800,240" });
            var s = Settings.Load(F("settings.json"), F("settings.txt"));
            Assert.Equal((13f, true, 75), (s.FontSize, s.Translate, s.Opacity));
            Assert.Equal(new[] { 10, 20, 800, 240 }, s.Bounds);
        }

        [Fact]
        public void Invite_code_round_trip_even_when_a_messenger_mangles_it()
        {
            string code = InviteCode.Encode(Server);
            string pasted = "Here is your code:\r\n  " + code.Substring(0, 30) + "\r\n " + code.Substring(30) + "\u200B\n감사합니다";
            var s = InviteCode.Decode(pasted);
            Assert.NotNull(s);
            Assert.Equal(
                (Server.Host, Server.Port, Server.Token, Server.CertSha256, Server.Name),
                (s.Host, s.Port, s.Token, s.CertSha256, s.Name)
            );
        }

        [Fact]
        public void A_damaged_invite_code_is_refused()
        {
            string code = InviteCode.Encode(Server);
            Assert.Null(InviteCode.Decode(code.Substring(0, code.Length - 3)));
            Assert.Null(InviteCode.Decode(code.Replace(code[20], code[20] == 'A' ? 'B' : 'A')));
            Assert.Null(InviteCode.Decode("DESKCAPTION1-abc-00000000"));
            Assert.Null(InviteCode.Decode(null));
            Assert.Null(
                InviteCode.Decode(
                    InviteCode.Encode(
                        new TeamServer
                        {
                            Host = "bad host/",
                            Token = "t",
                            CertSha256 = new string('0', 64),
                        }
                    )
                )
            );
        }

        [Fact]
        public void Finds_the_code_appended_to_a_program()
        {
            string exe = F("app.exe");
            var junk = new byte[200000];
            new Random(1).NextBytes(junk);
            File.WriteAllBytes(exe, junk);
            Assert.Null(InviteCode.FromFile(exe));
            using (var f = new FileStream(exe, FileMode.Append))
            {
                var b = System.Text.Encoding.ASCII.GetBytes("\n" + InviteCode.Encode(Server) + "\n");
                f.Write(b, 0, b.Length);
            }
            Assert.Equal(Server.Host, InviteCode.FromFile(exe)?.Host);
            using (var f = new FileStream(exe, FileMode.Append))
                f.Write(junk, 0, 9000); // a signature added afterwards
            Assert.Equal(Server.Host, InviteCode.FromFile(exe)?.Host);
        }

        [Theory]
        [InlineData("Authorization: Bearer sk-abcdefghijklmnopqrstuvwx failed")]
        [InlineData("key gsk_abcdefghijklmnopqrstuvwx1234")]
        [InlineData("api_key=abcdefgh12345678")]
        [InlineData("AIzaSyA-1234567890abcdefghij")]
        public void The_log_masks_keys(string line)
        {
            string masked = Log.Mask(line);
            Assert.Contains("***", masked);
            Assert.DoesNotContain("12345678", masked);
            Assert.DoesNotContain("abcdefghijklmnopqrstuvwx", masked);
        }
    }
}
