using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Config;
using DeskCaption.Engine;
using DeskCaption.Net;
using DeskCaption.Services;
using DeskCaption.Speech;
using Xunit;
using Reply = DeskCaption.Tests.FakeService.Reply;
using Request = DeskCaption.Tests.FakeService.Request;

namespace DeskCaption.Tests
{
    /// A fake service behind https with a self-signed certificate, as a team server has one.
    sealed class SecureService : IDisposable
    {
        readonly FakeService plain;
        readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        readonly X509Certificate2 certificate;
        public readonly int Port;
        public string Url => "https://127.0.0.1:" + Port;
        public string CertSha256
        {
            get
            {
                using (var sha = SHA256.Create())
                    return string.Concat(sha.ComputeHash(certificate.RawData).Select(b => b.ToString("X2")));
            }
        }
        public ConcurrentQueue<Request> Requests => plain.Requests;

        public SecureService(Func<Request, Reply> answer)
        {
            using (var key = RSA.Create(2048))
            using (
                var own = new CertificateRequest(
                    "CN=DeskCaption test",
                    key,
                    HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pkcs1
                ).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1))
            )
                // Windows serves only keys it has stored; this one goes when it is disposed
                certificate = new X509Certificate2(own.Export(X509ContentType.Pfx));
            plain = new FakeService(answer);
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            FakeService.Accept(listener, Serve);
        }

        void Serve(TcpClient client)
        {
            try
            {
                using (client)
                using (var s = new SslStream(client.GetStream()))
                using (var inner = new TcpClient("127.0.0.1", new Uri(plain.Url).Port))
                {
                    s.AuthenticateAsServer(certificate, false, SslProtocols.Tls12, false);
                    Task.WaitAny(Copy(s, inner.GetStream()), Copy(inner.GetStream(), s));
                }
            }
            catch (Exception) { } // the test sees a connection that ended; out of this thread it would end the whole test program
        }

        static Task Copy(Stream a, Stream b) =>
            Task.Run(async () =>
            {
                try
                {
                    await a.CopyToAsync(b);
                }
                catch (Exception e) when (e is IOException || e is ObjectDisposedException) { }
            });

        public void Dispose()
        {
            listener.Stop();
            plain.Dispose();
            certificate.Dispose();
        }
    }

    public class UpdatesTests : IDisposable
    {
        const string Repository = "owner/deskcaption";
        static readonly Version Now = new Version(2, 0, 0);
        static readonly byte[] Program = Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7 + i / 253)).ToArray();
        static readonly string Hash = Sha(Program);

        static string Sha(byte[] b)
        {
            using (var s = SHA256.Create())
                return string.Concat(s.ComputeHash(b).Select(x => x.ToString("x2")));
        }

        readonly Func<string, string> github = Updates.GitHub;
        readonly List<string> log = new List<string>();

        public void Dispose() => Updates.GitHub = github;

        // ---------------- GitHub ----------------

        const string File1 = "DeskCaption-Personal-en.exe";

        static string Release(string tag, string extra = "", string asset = File1, string digest = null) =>
            "{\"tag_name\":\""
            + tag
            + "\","
            + extra
            + "\"assets\":[{\"name\":\"SHA256SUMS\",\"digest\":\"sha256:00\",\"browser_download_url\":\"https://example.com/SHA256SUMS\"},{\"name\":\""
            + asset
            + "\",\"size\":300000,"
            + (digest == "none" ? "" : "\"digest\":\"" + (digest ?? "sha256:" + Hash) + "\",")
            + "\"browser_download_url\":\"https://example.com/"
            + tag
            + "/DeskCaption.exe\"}]}";

        async Task<Update> Check(Func<Request, Reply> answer, Version current = null)
        {
            using (var s = new FakeService(answer))
            {
                Updates.GitHub = r => s.Url + "/repos/" + r + "/releases/latest";
                var u = await Updates.CheckAsync(new Settings(), Repository, File1, current ?? Now, log.Add, CancellationToken.None);
                Assert.Equal("/repos/" + Repository + "/releases/latest", s.Requests.Single().Path);
                return u;
            }
        }

        [Fact]
        public async Task A_newer_release_is_found()
        {
            var u = await Check(r => Reply.Json(Release("v2.1.0")));
            Assert.Equal(
                (new Version(2, 1, 0), "https://example.com/v2.1.0/DeskCaption.exe", Hash, 300_000L),
                (u.Version, u.Url, u.Sha256, u.Size)
            );
            Assert.Empty(log);
            Assert.StartsWith("https://api.github.com/repos/" + Repository + "/", github(Repository));
        }

        [Fact]
        public async Task The_check_tells_nothing_about_the_PC()
        {
            Request seen = null;
            await Check(r =>
            {
                seen = r;
                return Reply.Json(Release("v2.1.0"));
            });
            Assert.Equal("GET", seen.Method);
            Assert.Equal("DeskCaption", seen.Headers["User-Agent"]);
            Assert.Subset(new HashSet<string> { "User-Agent", "Host", "Connection" }, new HashSet<string>(seen.Headers.Keys));
        }

        [Theory]
        [InlineData("v2.0.0")]
        [InlineData("v1.9.9")]
        [InlineData("2.0")] // not newer
        [InlineData("v2.1.0-beta")]
        [InlineData("nightly")]
        [InlineData("")] // not a version
        public async Task Nothing_newer(string tag)
        {
            Assert.Null(await Check(r => Reply.Json(Release(tag))));
            Assert.Empty(log);
        }

        [Fact]
        public async Task Releases_that_are_not_for_everybody_or_not_complete_are_left_alone()
        {
            Assert.Null(await Check(r => Reply.Json(Release("v3.0.0", "\"draft\":true,"))));
            Assert.Null(await Check(r => Reply.Json(Release("v3.0.0", "\"prerelease\":true,"))));
            Assert.Null(await Check(r => Reply.Json(Release("v3.0.0", asset: "DeskCaption.zip"))));
            Assert.Null(await Check(r => Reply.Json(Release("v3.0.0", digest: "none"))));
            Assert.Null(await Check(r => Reply.Json(Release("v3.0.0", digest: "md5:" + Hash))));
            Assert.Null(await Check(r => Reply.Json("{\"tag_name\":\"v3.0.0\"}")));
            Assert.Empty(log);
            Assert.Null(await Check(r => Reply.Json(Release("v3.0.0", digest: "sha256:1234"))));
            Assert.Contains("SHA-256", log.Single());
        }

        [Fact]
        public async Task Trouble_is_logged_and_otherwise_ignored()
        {
            foreach (
                var a in new[]
                {
                    Reply.Json("{}", 403),
                    Reply.Json("{}", 404),
                    Reply.Json("", 500),
                    Reply.Html("<html>Sign in</html>"),
                    Reply.Json("[]"),
                    Reply.Json(""),
                    Reply.Json("{\"tag_name\":"),
                    new Reply { Body = new byte[2 << 20] },
                }
            )
            {
                log.Clear();
                Assert.Null(await Check(r => a));
                Assert.StartsWith("update check: ", log.Single());
            }
            string closed;
            using (var s = new FakeService(r => new Reply()))
                closed = s.Url;
            Updates.GitHub = r => closed;
            log.Clear();
            Assert.Null(await Updates.CheckAsync(new Settings(), Repository, File1, Now, log.Add, CancellationToken.None));
            Assert.Single(log);
        }

        [Fact]
        public async Task Without_a_repository_nobody_is_asked()
        {
            Updates.GitHub = r => throw new InvalidOperationException("asked");
            foreach (var none in new[] { null, "" })
            {
                Assert.Null(await Updates.CheckAsync(new Settings(), none, File1, Now, log.Add, CancellationToken.None));
                Assert.Equal("", Updates.Source(new Settings(), none));
            }
            Assert.Empty(log);
            Assert.Equal("github.com", Updates.Source(new Settings(), Repository));
            Assert.Equal(
                "192.0.2.5",
                Updates.Source(
                    new Settings
                    {
                        Mode = AppMode.Team,
                        Team = new TeamServer { Host = "192.0.2.5" },
                    },
                    Repository
                )
            );
            Assert.Equal(
                "github.com",
                Updates.Source(
                    new Settings
                    {
                        Mode = AppMode.ThisPc,
                        Team = new TeamServer { Host = "192.0.2.5" },
                    },
                    Repository
                )
            ); // has left the team
        }

        [Theory]
        [InlineData("v2.1.0", "2.1.0")]
        [InlineData("V2.1", "2.1.0")]
        [InlineData("2.1.3.4", "2.1.3")]
        [InlineData("2", null)]
        [InlineData("v", null)]
        [InlineData("2.1.0-rc1", null)]
        [InlineData("-1.0", null)]
        [InlineData(null, null)]
        public void Version_numbers(string text, string expected) => Assert.Equal(expected, Updates.Parse(text)?.ToString());

        // ---------------- team server ----------------

        static Settings TeamOf(SecureService s, string certificate = null) =>
            new Settings
            {
                Mode = AppMode.Team,
                Team = new TeamServer
                {
                    Host = "127.0.0.1",
                    Port = s.Port,
                    Token = "secret-token",
                    CertSha256 = certificate ?? s.CertSha256,
                },
            };

        static Reply TeamAnswer(Request r) =>
            r.Path == "/app/version"
                ? Reply.Json("{\"version\":\"2.4.0\",\"sha256\":\"" + Hash + "\",\"size\":300000}")
                : new Reply { Type = "application/octet-stream", Body = Program };

        [Fact]
        public async Task A_team_server_hands_out_the_update_itself()
        {
            Updates.GitHub = r => throw new InvalidOperationException("team PCs never ask GitHub");
            using (var t = new TempFolder())
            using (var s = new SecureService(TeamAnswer))
            {
                var u = await Updates.CheckAsync(TeamOf(s), Repository, File1, Now, log.Add, CancellationToken.None);
                Assert.Empty(log);
                Assert.Equal((new Version(2, 4, 0), s.Url + "/app/download", Hash, 300_000L), (u.Version, u.Url, u.Sha256, u.Size));
                var percent = new List<int>();
                await Updates.DownloadAsync(u, t["new.exe"], percent.Add, CancellationToken.None);
                Assert.Equal(Program, File.ReadAllBytes(t["new.exe"]));
                Assert.Equal(percent.OrderBy(p => p), percent);
                Assert.Equal(100, percent.Last());
                Assert.Null(await Updates.CheckAsync(TeamOf(s), Repository, File1, new Version(2, 4, 0), log.Add, CancellationToken.None));
            }
        }

        [Fact]
        public async Task A_server_with_another_certificate_is_not_asked()
        {
            using (var s = new SecureService(TeamAnswer))
            {
                Assert.Null(
                    await Updates.CheckAsync(TeamOf(s, new string('0', 64)), Repository, File1, Now, log.Add, CancellationToken.None)
                );
                Assert.StartsWith("update check: ", log.Single());
                Assert.Empty(s.Requests);
            }
        }

        // ---------------- download ----------------

        static async Task<string> FailsWith(Update u, string path) =>
            (await Assert.ThrowsAsync<ServiceException>(() => Updates.DownloadAsync(u, path, null, CancellationToken.None))).Code;

        [Fact]
        public async Task Only_the_exact_file_over_a_secure_connection_is_accepted()
        {
            using (var t = new TempFolder())
            using (var open = new FakeService(TeamAnswer))
            {
                foreach (var url in new[] { open.Url + "/app/download", "ftp://127.0.0.1/x", "file:///C:/x.exe", "", null })
                    Assert.Equal(ErrorCodes.DownloadBlocked, await FailsWith(new Update { Url = url, Sha256 = Hash }, t["x"]));
                Assert.Empty(open.Requests);
                Assert.False(File.Exists(t["x"]));
            }
            using (var t = new TempFolder())
            using (
                var s = new SecureService(r =>
                    r.Path == "/cut" ? new Reply { Body = Program, CutAfter = 100_000 }
                    : r.Path == "/gone" ? new Reply { Status = 404 }
                    : TeamAnswer(r)
                )
            )
            {
                Tls.Pin("127.0.0.1", s.Port, s.CertSha256);
                Assert.Equal(
                    ErrorCodes.DownloadDamaged,
                    await FailsWith(new Update { Url = s.Url + "/file", Sha256 = Sha(new byte[1]) }, t["x"])
                );
                Assert.Equal(ErrorCodes.Offline, await FailsWith(new Update { Url = s.Url + "/cut", Sha256 = Hash }, t["x"]));
                Assert.Equal(ErrorCodes.Offline, await FailsWith(new Update { Url = s.Url + "/gone", Sha256 = Hash }, t["x"]));
                await Updates.DownloadAsync(
                    new Update { Url = s.Url + "/file", Sha256 = Hash.ToUpperInvariant() },
                    t["x"],
                    null,
                    CancellationToken.None
                ); // over the damaged one
                Assert.Equal(Program, File.ReadAllBytes(t["x"]));
            }
        }

        [Theory]
        [InlineData(40, 0)]
        [InlineData(66, 200)] // while it waits for the rest
        public async Task A_download_can_be_cancelled(int from, int after)
        {
            using (var t = new TempFolder())
            using (var stop = new CancellationTokenSource())
            // then silence
            using (var s = new SecureService(r => new Reply { Body = Program.Take(200_000).ToArray() }.With("Content-Length", "300000")))
            {
                Tls.Pin("127.0.0.1", s.Port, s.CertSha256);
                var run = Updates.DownloadAsync(
                    new Update { Url = s.Url + "/file", Sha256 = Hash },
                    t["x"],
                    p =>
                    {
                        if (p >= from)
                            stop.CancelAfter(after);
                    },
                    stop.Token
                );
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
                File.Delete(t["x"]); // nobody holds it any more
            }
        }
    }
}
