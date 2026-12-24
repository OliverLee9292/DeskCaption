using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Engine;
using DeskCaption.Models;
using DeskCaption.Speech;
using Xunit;
using Reply = DeskCaption.Tests.FakeService.Reply;
using Request = DeskCaption.Tests.FakeService.Request;

namespace DeskCaption.Tests
{
    /// A folder that cleans up after itself, with spaces and Korean letters like a real user folder may have.
    sealed class TempFolder : IDisposable
    {
        public readonly string Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "lc 테스트 " + Guid.NewGuid().ToString("N").Substring(0, 8)
        );

        public TempFolder() => Directory.CreateDirectory(Path);

        public string this[string name] => System.IO.Path.Combine(Path, name);

        /// Tries for two seconds: a program that has just ended, a worker or a virus scanner may still hold a file.
        public void Dispose()
        {
            for (int i = 0; i < 200 && Directory.Exists(Path); i++)
                try
                {
                    Directory.Delete(Path, true);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    Thread.Sleep(10);
                }
        }
    }

    /// Every way a download went wrong for users of similar apps, played by a local server.
    public class DownloadTests
    {
        static readonly byte[] Data = Enumerable.Range(0, 600_000).Select(i => (byte)(i * 31 + i / 255)).ToArray();

        static string Sha(byte[] b)
        {
            using (var s = SHA256.Create())
                return string.Concat(s.ComputeHash(b).Select(x => x.ToString("x2")));
        }

        static ModelFile Pinned(params string[] urls) =>
            new ModelFile
            {
                Name = "model.bin",
                Size = Data.Length,
                Sha256 = Sha(Data),
                Urls = urls,
            };

        static Downloader Fast() =>
            new Downloader
            {
                Backoff = new[] { 0.01 },
                TriesPerSource = 4,
                StallTimeout = TimeSpan.FromMilliseconds(400),
                ConnectTimeout = TimeSpan.FromSeconds(3),
                AllowUrl = u => u.StartsWith("http://127.0.0.1"),
            };

        /// A correct file server: whole file, or the rest of it when asked for a range.
        static Reply Serve(Request r, byte[] data = null, int? cutAfter = null)
        {
            data = data ?? Data;
            if (!r.Headers.TryGetValue("Range", out var range))
                return new Reply
                {
                    Type = "application/octet-stream",
                    Body = data,
                    CutAfter = cutAfter,
                };
            int from = int.Parse(range.Replace("bytes=", "").TrimEnd('-'));
            if (from >= data.Length)
                return new Reply { Status = 416 };
            return new Reply
            {
                Status = 206,
                Type = "application/octet-stream",
                Body = data.Skip(from).ToArray(),
                CutAfter = cutAfter,
            }.With("Content-Range", $"bytes {from}-{data.Length - 1}/{data.Length}");
        }

        sealed class Log : IProgress<DownloadProgress>
        {
            public readonly List<DownloadProgress> All = new List<DownloadProgress>();

            public void Report(DownloadProgress p)
            {
                lock (All)
                    All.Add(p);
            }
        }

        static async Task<(string Path, Log Progress)> Get(TempFolder t, ModelFile f, Downloader d = null)
        {
            var log = new Log();
            await (d ?? Fast()).FetchAsync(f, t["models\\model.bin"], log, CancellationToken.None);
            Assert.Equal(Data, File.ReadAllBytes(t["models\\model.bin"]));
            Assert.False(File.Exists(t["models\\model.bin.part"]));
            Assert.DoesNotContain(log.All, p => p.Done > f.Size);
            return (t["models\\model.bin"], log);
        }

        static async Task<string> FailsWith(TempFolder t, ModelFile f, Downloader d = null) =>
            (
                await Assert.ThrowsAsync<ServiceException>(() =>
                    (d ?? Fast()).FetchAsync(f, t["models\\model.bin"], null, CancellationToken.None)
                )
            ).Code;

        [Fact]
        public async Task Straight_download()
        {
            using (var t = new TempFolder())
            using (var s = new FakeService(r => Serve(r)))
            {
                var log = (await Get(t, Pinned(s.Url + "/a"))).Progress;
                Assert.Equal(DownloadState.Verifying, log.All.Last().State);
                Assert.Single(s.Requests);
            }
        }

        [Fact]
        public async Task Continues_after_a_cut_connection()
        {
            using (var t = new TempFolder())
            using (var s = new FakeService(r => Serve(r, cutAfter: 200_000)))
            {
                await Get(t, Pinned(s.Url + "/a"));
                var ranges = s.Requests.Select(r => r.Headers.TryGetValue("Range", out var x) ? x : "").ToArray();
                Assert.Equal("", ranges[0]);
                Assert.All(ranges.Skip(1), x => Assert.StartsWith("bytes=", x));
            }
        }

        [Fact]
        public async Task Continues_what_an_earlier_run_left()
        {
            using (var t = new TempFolder())
            using (var s = new FakeService(r => Serve(r)))
            {
                Directory.CreateDirectory(t["models"]);
                File.WriteAllBytes(t["models\\model.bin.part"], Data.Take(400_000).ToArray());
                await Get(t, Pinned(s.Url + "/a"));
                Assert.Equal("bytes=400000-", s.Requests.Single().Headers["Range"]);
            }
        }

        [Fact]
        public async Task Server_that_ignores_ranges_starts_over_without_exceeding_100_percent()
        {
            using (var t = new TempFolder())
            using (var s = new FakeService(r => new Reply { Type = "application/octet-stream", Body = Data }))
            {
                Directory.CreateDirectory(t["models"]);
                File.WriteAllBytes(t["models\\model.bin.part"], Data.Take(400_000).ToArray());
                await Get(t, Pinned(s.Url + "/a"));
            }
        }

        [Fact]
        public async Task Early_clean_end_is_not_success()
        {
            int n = 0;
            using (var t = new TempFolder())
            using (
                var s = new FakeService(r =>
                    ++n == 1
                        ? new Reply { Type = "application/octet-stream", Body = Data.Take(100_000).ToArray() }
                            .With("Content-Length", Data.Length.ToString())
                            .With("Connection", "close")
                        : Serve(r)
                )
            )
                await Get(t, Pinned(s.Url + "/a"));
        }

        [Fact]
        public async Task Stalled_connection_is_replaced()
        {
            int n = 0;
            using (var t = new TempFolder())
            using (
                var s = new FakeService(r =>
                {
                    if (++n > 1)
                        return Serve(r);
                    return new Reply { Type = "application/octet-stream", Body = Data.Take(50_000).ToArray() }.With(
                        "Content-Length",
                        Data.Length.ToString()
                    ); // then silence
                })
            )
                await Get(t, Pinned(s.Url + "/a"));
        }

        [Fact]
        public async Task Damaged_leftover_is_thrown_away_and_fetched_again()
        {
            using (var t = new TempFolder())
            using (var s = new FakeService(r => Serve(r)))
            {
                Directory.CreateDirectory(t["models"]);
                File.WriteAllBytes(t["models\\model.bin.part"], new byte[300_000]);
                await Get(t, Pinned(s.Url + "/a"));
                Assert.Equal(2, s.Requests.Count);
            }
        }

        [Fact]
        public async Task Next_source_when_the_first_is_blocked()
        {
            using (var t = new TempFolder())
            using (var good = new FakeService(r => Serve(r)))
            using (var gone = new FakeService(r => new Reply { Status = 404 }))
            using (var page = new FakeService(r => Reply.Html("<html>Sign in</html>")))
            using (var wrong = new FakeService(r => Serve(r, Enumerable.Reverse(Data).ToArray())))
            using (var longer = new FakeService(r => Serve(r, Data.Concat(new byte[9]).ToArray())))
                await Get(t, Pinned(gone.Url + "/a", page.Url + "/a", wrong.Url + "/a", longer.Url + "/a", good.Url + "/a"));
        }

        [Fact]
        public async Task Redirects_keep_the_range_and_resume_starts_at_the_pinned_address()
        {
            using (var t = new TempFolder())
            using (
                var s = new FakeService(r =>
                    r.Path == "/a" ? new Reply { Status = 302 }.With("Location", "/cdn?sig=1") : Serve(r, cutAfter: 350_000)
                )
            )
            {
                await Get(t, Pinned(s.Url + "/a"));
                Assert.Equal(new[] { "/a", "/cdn?sig=1", "/a", "/cdn?sig=1" }, s.Requests.Select(r => r.Path));
                Assert.StartsWith("bytes=", s.Requests.Last().Headers["Range"]);
            }
        }

        [Fact]
        public async Task Never_follows_to_an_insecure_address()
        {
            using (var t = new TempFolder())
            using (var s = new FakeService(r => new Reply { Status = 302 }.With("Location", "http://example.com/x")))
                Assert.Equal(ErrorCodes.DownloadBlocked, await FailsWith(t, Pinned(s.Url + "/a")));
            using (var t = new TempFolder())
                Assert.Equal(ErrorCodes.DownloadBlocked, await FailsWith(t, Pinned("http://127.0.0.1:1/a"), new Downloader()));
        }

        [Fact]
        public async Task Waits_as_long_as_a_busy_server_asks()
        {
            int n = 0;
            using (var t = new TempFolder())
            using (
                var s = new FakeService(r =>
                    ++n == 1 ? new Reply { Status = 429 }.With("RateLimit", "\"resolvers\";r=0;t=1")
                    : n == 2 ? new Reply { Status = 503 }
                    : Serve(r)
                )
            )
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                await Get(t, Pinned(s.Url + "/a"));
                Assert.InRange(clock.Elapsed.TotalSeconds, 0.95, 10);
            }
        }

        [Fact]
        public async Task Always_damaged_or_unreachable_gives_a_reason()
        {
            using (var t = new TempFolder())
            using (var s = new FakeService(r => Serve(r, Enumerable.Reverse(Data).ToArray())))
            {
                Assert.Equal(ErrorCodes.DownloadDamaged, await FailsWith(t, Pinned(s.Url + "/a")));
                Assert.False(File.Exists(t["models\\model.bin"]));
            }
            string closed;
            using (var s = new FakeService(r => new Reply()))
                closed = s.Url;
            using (var t = new TempFolder())
                Assert.Equal(
                    ErrorCodes.Offline,
                    await FailsWith(
                        t,
                        Pinned(closed + "/a"),
                        new Downloader
                        {
                            Backoff = new[] { 0.01 },
                            TriesPerSource = 1,
                            AllowUrl = u => true,
                        }
                    )
                );
            using (var t = new TempFolder())
            using (var s = new FakeService(r => new Reply { Status = 407 }))
                Assert.Equal(ErrorCodes.ProxyLogin, await FailsWith(t, Pinned(s.Url + "/a")));
        }

        [Fact]
        public async Task Pausing_keeps_the_part_and_two_copies_do_not_fight()
        {
            using (var t = new TempFolder())
            using (
                var s = new FakeService(r =>
                    new Reply { Type = "application/octet-stream", Body = Data.Take(100_000).ToArray() }.With(
                        "Content-Length",
                        Data.Length.ToString()
                    )
                )
            )
            using (var cts = new CancellationTokenSource())
            {
                var d = Fast();
                d.StallTimeout = TimeSpan.FromSeconds(30);
                var started = new TaskCompletionSource<bool>();
                var run = d.FetchAsync(
                    Pinned(s.Url + "/a"),
                    t["models\\model.bin"],
                    new Relay(p =>
                    {
                        if (p.State == DownloadState.Starting)
                            started.TrySetResult(true);
                    }),
                    cts.Token
                );
                await started.Task;
                Assert.Equal(ErrorCodes.DownloadBusy, await FailsWith(t, Pinned(s.Url + "/a")));
                for (int i = 0; i < 200 && new FileInfo(t["models\\model.bin.part"]).Length < 60_000; i++)
                    await Task.Delay(20);
                cts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
                Assert.True(new FileInfo(t["models\\model.bin.part"]).Length > 0);
            }
        }

        sealed class Relay : IProgress<DownloadProgress>
        {
            readonly Action<DownloadProgress> a;

            public Relay(Action<DownloadProgress> a)
            {
                this.a = a;
            }

            public void Report(DownloadProgress p) => a(p);
        }

        // ---------------- packages ----------------

        static byte[] Zip(params (string Name, string Text)[] files)
        {
            var ms = new MemoryStream();
            using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
                foreach (var f in files)
                    using (var w = new StreamWriter(z.CreateEntry(f.Name).Open()))
                        w.Write(f.Text);
            return ms.ToArray();
        }

        static Package Engine(byte[] zip, string url, params string[] extract) =>
            new Package
            {
                Id = "tool-x64",
                Kind = PackageKind.Engine,
                Extract = extract,
                UnpackedSize = 100,
                Files = new[]
                {
                    new ModelFile
                    {
                        Name = "tool.zip",
                        Size = zip.Length,
                        Sha256 = Sha(zip),
                        Urls = new[] { url + "/tool.zip" },
                    },
                },
            };

        [Fact]
        public async Task Programs_are_unpacked_file_by_file()
        {
            var zip = Zip(
                ("Release/server.exe", "x"),
                ("Release/ggml-cpu-a.dll", "a"),
                ("Release/ggml-cpu-b.dll", "b"),
                ("Release/other-tool.exe", "no"),
                ("../../evil.dll", "no"),
                ("C:/evil2.dll", "no")
            );
            using (var t = new TempFolder())
            using (var s = new FakeService(r => Serve(r, zip)))
            {
                var store = new Store(t.Path, Fast()) { SpaceReserve = 0 };
                var p = Engine(zip, s.Url, "server.exe", "ggml-*");
                Assert.False(store.Installed(p));
                await store.InstallAsync(p, null, CancellationToken.None);
                Assert.True(store.Installed(p));
                Assert.Equal(0, store.Remaining(p));
                Assert.Equal(
                    new[] { "ggml-cpu-a.dll", "ggml-cpu-b.dll", "installed.txt", "server.exe" },
                    Directory.GetFiles(store.Folder(p)).Select(Path.GetFileName).OrderBy(x => x)
                );
                Assert.Empty(Directory.GetFiles(t["engines"])); // the archive is gone
                await store.InstallAsync(p, null, CancellationToken.None);
                Assert.Single(s.Requests);

                File.Delete(Path.Combine(store.Folder(p), "ggml-cpu-a.dll")); // as a virus scanner does
                Assert.False(store.Installed(p));
                Assert.Equal(new[] { "ggml-cpu-a.dll" }, store.MissingEngineFiles(p));
                await store.InstallAsync(p, null, CancellationToken.None); // repair
                Assert.True(store.Installed(p));
                store.Remove(p);
                Assert.False(Directory.Exists(store.Folder(p)));
            }
        }

        [Fact]
        public async Task An_archive_that_a_virus_scanner_still_reads_does_not_spoil_the_download()
        {
            var zip = Zip(("server.exe", "x"));
            using (var t = new TempFolder())
            using (var s = new FakeService(r => Serve(r, zip)))
            {
                var store = new Store(t.Path, Fast()) { SpaceReserve = 0 };
                var p = Engine(zip, s.Url, "server.exe");
                Directory.CreateDirectory(t["engines"]);
                File.WriteAllBytes(t["engines\\tool.zip"], zip);
                using (File.Open(t["engines\\tool.zip"], FileMode.Open, FileAccess.Read, FileShare.Read))
                    await store.InstallAsync(p, null, CancellationToken.None);
                Assert.True(store.Installed(p));
                store.RemoveOldEngines(p); // the next start
                Assert.Empty(Directory.GetFiles(t["engines"]));
            }
        }

        [Fact]
        public async Task A_file_that_cannot_be_written_gives_a_reason()
        {
            using (var t = new TempFolder())
            using (var s = new FakeService(r => Serve(r)))
            {
                Directory.CreateDirectory(t["models"]);
                using (var other = new FileStream(t["models\\model.bin.part"], FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite))
                {
                    other.Lock(100_000, 1000);
                    Assert.Equal(ErrorCodes.Offline, await FailsWith(t, Pinned(s.Url + "/a")));
                }
            }
        }

        [Fact]
        public async Task Archive_without_the_program_is_refused()
        {
            var zip = Zip(("readme.txt", "x"));
            using (var t = new TempFolder())
            using (var s = new FakeService(r => Serve(r, zip)))
            {
                var store = new Store(t.Path, Fast()) { SpaceReserve = 0 };
                var e = await Assert.ThrowsAsync<ServiceException>(() =>
                    store.InstallAsync(Engine(zip, s.Url, "server.exe"), null, CancellationToken.None)
                );
                Assert.Equal(ErrorCodes.DownloadDamaged, e.Code);
                Assert.Empty(Directory.GetDirectories(t["engines"]));
            }
        }

        [Fact]
        public async Task Files_from_another_PC_are_recognized_by_content()
        {
            using (var t = new TempFolder())
            using (var stick = new TempFolder())
            {
                var p = new Package
                {
                    Id = "m",
                    Kind = PackageKind.Speech,
                    Files = new[] { Pinned() },
                };
                var store = new Store(t.Path, Fast()) { SpaceReserve = 0 };
                File.WriteAllBytes(stick["wrong.bin"], Enumerable.Reverse(Data).ToArray());
                Assert.Empty(await store.ImportAsync(new[] { stick.Path }, new[] { p }, null, CancellationToken.None));
                Directory.CreateDirectory(stick["sub"]);
                File.WriteAllBytes(stick["sub\\renamed (1).bin"], Data);
                Assert.Equal(new[] { p }, await store.ImportAsync(new[] { stick.Path }, new[] { p }, null, CancellationToken.None));
                Assert.True(store.Installed(p));
                Assert.Equal(Data, File.ReadAllBytes(store.PathOf(p)));
            }
        }

        [Fact]
        public void Too_little_space_is_said_before_the_download()
        {
            using (var t = new TempFolder())
            {
                var p = new Package
                {
                    Id = "m",
                    Kind = PackageKind.Speech,
                    Files = new[]
                    {
                        new ModelFile
                        {
                            Name = "a",
                            Size = 1L << 52,
                            Sha256 = "",
                        },
                    },
                };
                Assert.Equal(ErrorCodes.DiskFull, Assert.Throws<ServiceException>(() => new Store(t.Path).CheckTarget(new[] { p })).Code);
                File.WriteAllText(t["a file"], "");
                Assert.Equal(
                    ErrorCodes.FolderNotWritable,
                    Assert.Throws<ServiceException>(() => new Store(t["a file\\models"]).CheckTarget(new[] { p })).Code
                );
            }
            Assert.True(Store.FreeSpace(Path.GetTempPath()) > 0);
        }

        [Fact]
        public void The_catalog_is_pinned_completely()
        {
            var c = Catalog.BuiltIn;
            Assert.Equal(c.Packages.Length, c.Packages.Select(p => p.Id).Distinct().Count());
            foreach (var p in c.Packages)
            {
                Assert.NotEmpty(p.Files);
                Assert.False(string.IsNullOrEmpty(p.Name) || string.IsNullOrEmpty(p.License) || string.IsNullOrEmpty(p.Publisher));
                Assert.StartsWith("https://", p.LicenseUrl);
                foreach (var f in p.Files)
                {
                    Assert.Matches("^[A-Za-z0-9._-]+$", f.Name);
                    Assert.Matches("^[0-9a-f]{64}$", f.Sha256);
                    Assert.True(f.Size > 0);
                    Assert.NotEmpty(f.Urls);
                    Assert.All(f.Urls, u => Assert.StartsWith("https://", u));
                    Assert.All(f.Urls.Where(u => u.Contains("huggingface.co")), u => Assert.Matches("/resolve/[0-9a-f]{40}/", u)); // a commit, not "main"
                }
                if (p.Kind != PackageKind.Engine)
                {
                    Assert.NotNull(c.EngineFor(p, false));
                    Assert.NotNull(c.EngineFor(p, true));
                    Assert.True(p.Memory > p.Size / 2);
                }
                else
                    Assert.NotEmpty(p.Extract);
            }
        }
    }
}
