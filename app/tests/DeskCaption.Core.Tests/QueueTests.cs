using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using DeskCaption.Engine;
using DeskCaption.Models;
using Xunit;
using Reply = DeskCaption.Tests.FakeService.Reply;
using Request = DeskCaption.Tests.FakeService.Request;

namespace DeskCaption.Tests
{
    /// The download screen's queue against a local server that a test can hold, break and repair.
    public class QueueTests
    {
        /// A small catalog, the server it is downloaded from and a queue into an empty folder.
        sealed class Shop : IDisposable
        {
            readonly TempFolder folder = new TempFolder();
            readonly FakeService web;
            readonly Dictionary<string, byte[]> files = new Dictionary<string, byte[]>();
            readonly HashSet<string> held = new HashSet<string>(),
                broken = new HashSet<string>();
            readonly List<(string Model, JobState State)> events = new List<(string, JobState)>();
            public readonly Package Engine,
                Speech,
                OtherSpeech,
                Small,
                Large;
            public readonly Catalog Catalog;
            public Store Store;
            public DownloadQueue Queue;
            public TimeSpan Delay;

            public Shop(int speechFiles = 1)
            {
                web = new FakeService(Answer);
                var zip = new MemoryStream();
                using (var z = new ZipArchive(zip, ZipArchiveMode.Create, true))
                using (var s = z.CreateEntry("server.exe", CompressionLevel.NoCompression).Open())
                    s.Write(Noise(1, 50_000), 0, 50_000);
                Engine = new Package
                {
                    Id = "tool-x64",
                    Kind = PackageKind.Engine,
                    Extract = new[] { "server.exe" },
                    UnpackedSize = 50_000,
                    Files = new[] { File("tool.zip", zip.ToArray()) },
                };
                Speech = Model(
                    "speech",
                    PackageKind.Speech,
                    Enumerable.Range(0, speechFiles).Select(i => Noise(10 + i, 200_000 / speechFiles)).ToArray()
                );
                OtherSpeech = Model("other", PackageKind.Speech, Noise(19, 150_000));
                Small = Model("small", PackageKind.Translation, Noise(20, 300_000));
                Large = Model("large", PackageKind.Translation, Noise(21, 400_000));
                Catalog = new Catalog { Packages = new[] { Engine, Speech, OtherSpeech, Small, Large } };
                Restart();
            }

            static byte[] Noise(int seed, int size)
            {
                var b = new byte[size];
                new Random(seed).NextBytes(b);
                return b;
            }

            Package Model(string id, PackageKind kind, params byte[][] parts) =>
                new Package
                {
                    Id = id,
                    Kind = kind,
                    Engine = "tool",
                    Files = parts.Select((b, i) => File(parts.Length == 1 ? id : id + i, b)).ToArray(),
                };

            ModelFile File(string name, byte[] b)
            {
                files["/" + name] = b;
                using (var sha = SHA256.Create())
                    return new ModelFile
                    {
                        Name = name,
                        Size = b.Length,
                        Sha256 = string.Concat(sha.ComputeHash(b).Select(x => x.ToString("x2"))),
                        Urls = new[] { web.Url + "/" + name },
                    };
            }

            /// The app closes and starts again.
            public void Restart()
            {
                Queue?.Dispose();
                Store = new Store(
                    folder.Path,
                    new Downloader
                    {
                        Backoff = new[] { 0.01 },
                        TriesPerSource = 2,
                        AllowUrl = u => u.StartsWith("http://127.0.0.1"),
                    }
                )
                {
                    SpaceReserve = 0,
                };
                Queue = new DownloadQueue(Store, Catalog, false);
                Queue.Changed += j =>
                {
                    lock (events)
                        events.Add((j.Model.Id, j.State));
                };
            }

            /// A held file stops after 100 kB until it is let go; the connection stays open.
            public void Hold(string name)
            {
                lock (held)
                    held.Add("/" + name);
            }

            public void Release(string name)
            {
                lock (held)
                    held.Remove("/" + name);
            }

            public void Break(string name)
            {
                lock (held)
                    broken.Add("/" + name);
            }

            public void Repair(string name)
            {
                lock (held)
                    broken.Remove("/" + name);
            }

            Reply Answer(Request r)
            {
                bool hold;
                lock (held)
                {
                    if (broken.Contains(r.Path))
                        return new Reply { Status = 404 };
                    hold = held.Contains(r.Path);
                }
                var b = files[r.Path];
                int from = r.Headers.TryGetValue("Range", out var range) ? int.Parse(range.Replace("bytes=", "").TrimEnd('-')) : 0;
                var a = new Reply
                {
                    Status = from > 0 ? 206 : 200,
                    Type = "application/octet-stream",
                    Body = b.Skip(from).Take(hold ? 100_000 : int.MaxValue).ToArray(),
                    Delay = Delay,
                }.With("Content-Length", (b.Length - from).ToString());
                return from > 0 ? a.With("Content-Range", $"bytes {from}-{b.Length - 1}/{b.Length}") : a;
            }

            public IEnumerable<Request> Asks(string name) => web.Requests.Where(r => r.Path == "/" + name);

            public string[] Asked => web.Requests.Select(r => r.Path.Substring(1)).ToArray();
            public Request LastRequest => web.Requests.Last();
            public List<(string Model, JobState State)> Events
            {
                get
                {
                    lock (events)
                        return events.ToList();
                }
            }

            public string PartOf(Package p) => Store.PathOf(p) + ".part";

            /// Waits until a held file has got as far as it can.
            public void UntilHeld(Package p) =>
                Until(() => new FileInfo(PartOf(p)) is FileInfo f && f.Exists && f.Length >= 60_000, p + " under way");

            public void UntilFree(Package p) =>
                Until(
                    () =>
                    {
                        try
                        {
                            using (new FileStream(PartOf(p), FileMode.Open, FileAccess.Read, FileShare.None))
                                return true;
                        }
                        catch (IOException)
                        {
                            return false;
                        }
                    },
                    p + " let go of"
                );

            public void Until(Func<bool> done, string what)
            {
                var end = DateTime.UtcNow.AddSeconds(15);
                while (!done())
                {
                    if (DateTime.UtcNow > end)
                        throw new Xunit.Sdk.XunitException(
                            $"timed out waiting for {what}; jobs: "
                                + string.Join(
                                    ", ",
                                    Queue.Jobs.Select(j => $"{j.Model} {j.State} {j.Done}/{j.Total} {j.ErrorCode} {j.Detail}")
                                )
                        );
                    Thread.Sleep(5);
                }
            }

            public void Until(DownloadJob j, JobState s) => Until(() => j.State == s, $"{j.Model} {s}");

            public void UntilIdle() => Until(() => !Queue.Busy, "the end of the queue");

            public void Dispose()
            {
                Queue.Dispose();
                web.Dispose();
                folder.Dispose();
            }
        }

        [Fact]
        public void Speech_comes_first_and_a_shared_program_once()
        {
            using (var s = new Shop())
            {
                var small = s.Queue.Add(s.Small);
                var speech = s.Queue.Add(s.Speech);
                Assert.Equal(new[] { speech, small }, s.Queue.Jobs);
                Assert.Equal(("speech", "translation"), (speech.Id, small.Id));
                Assert.All(s.Queue.Jobs, j => Assert.Equal((JobState.Waiting, 0L, 0), (j.State, j.Done, j.Percent)));
                Assert.False(s.Queue.Busy);
                s.Queue.Start();
                s.UntilIdle();
                Assert.Equal(new[] { "tool.zip", "speech", "small" }, s.Asked);
                Assert.All(s.Queue.Jobs, j =>
                {
                    Assert.Equal((JobState.Ready, j.Total, 100, 0.0), (j.State, j.Done, j.Percent, j.Speed));
                    Assert.Null(j.ErrorCode);
                });
                Assert.True(s.Store.Installed(s.Engine) && s.Store.Installed(s.Speech) && s.Store.Installed(s.Small));
                var ready = s.Events.Where(e => e.State == JobState.Ready).Select(e => e.Model);
                Assert.Equal(new[] { "speech", "small" }, ready); // said once each, the window goes on when it hears it
            }
        }

        [Fact]
        public void Adding_twice_is_the_same_job_and_installed_models_need_nothing()
        {
            using (var s = new Shop())
            {
                var j = s.Queue.Add(s.Small);
                Assert.Same(j, s.Queue.Add(s.Small));
                Assert.Same(j, s.Queue.JobFor("small"));
                Assert.Null(s.Queue.JobFor("speech"));
                s.Queue.Start();
                s.UntilIdle();
                s.Restart();
                Assert.Equal((JobState.Ready, 100), (s.Queue.Add(s.Small).State, s.Queue.JobFor("small").Percent));
                int before = s.Asked.Length;
                s.Queue.Start();
                s.UntilIdle();
                Assert.Equal(before, s.Asked.Length);

                File.Delete(s.Store.PathOf(s.Small)); // by hand, while the app runs
                Assert.Equal(JobState.Waiting, s.Queue.Add(s.Small).State);
                s.Queue.Start();
                s.UntilIdle();
                Assert.True(s.Store.Installed(s.Small));
            }
        }

        [Fact]
        public void A_speech_model_added_later_does_not_wait_for_the_translation_model()
        {
            using (var s = new Shop())
            {
                s.Hold("small");
                var small = s.Queue.Add(s.Small);
                s.Queue.Add(s.Large);
                s.Queue.Start();
                s.UntilHeld(s.Small);
                var speech = s.Queue.Add(s.Speech);
                s.Queue.Start(); // the window does this after adding; it runs already
                s.Until(speech, JobState.Ready);
                Assert.NotEqual(JobState.Ready, small.State);
                s.UntilHeld(s.Small);
                s.Release("small");
                s.Queue.Pause();
                s.Queue.Start();
                s.UntilIdle();
                Assert.StartsWith("bytes=", s.Asks("small").Last().Headers["Range"]); // what was there is kept
                Assert.Equal(
                    new[] { "tool.zip", "small", "speech", "small", "large" },
                    s.Asked.Where((x, i) => i == 0 || s.Asked[i - 1] != x)
                );
                Assert.All(s.Queue.Jobs, j => Assert.Equal(JobState.Ready, j.State));
            }
        }

        [Fact]
        public void Choosing_another_speech_model_half_way()
        {
            using (var s = new Shop())
            {
                s.Hold("speech");
                s.Hold("small");
                s.Queue.Add(s.Speech);
                var small = s.Queue.Add(s.Small);
                s.Queue.Start();
                s.UntilHeld(s.Speech);
                s.Queue.Remove("speech"); // as the setup does when it comes to the download page again
                var other = s.Queue.Add(s.OtherSpeech);
                s.Queue.Start();
                s.Until(other, JobState.Ready);
                Assert.Equal(new[] { other, small }, s.Queue.Jobs);
                s.UntilHeld(s.Small);
                Assert.True(s.Queue.Busy);
            }
        }

        [Fact]
        public void Pause_keeps_what_is_there_and_resume_continues()
        {
            using (var s = new Shop())
            {
                s.Hold("speech");
                var speech = s.Queue.Add(s.Speech);
                var small = s.Queue.Add(s.Small);
                s.Queue.Start();
                s.UntilHeld(s.Speech);
                Assert.True(s.Queue.Busy);
                Assert.Equal(JobState.Waiting, small.State);
                s.Queue.Pause();
                Assert.False(s.Queue.Busy);
                Assert.All(s.Queue.Jobs, j => Assert.Equal((JobState.Paused, 0.0, -1.0), (j.State, j.Speed, j.SecondsLeft)));
                Assert.Contains(("small", JobState.Paused), s.Events);
                s.UntilFree(s.Speech);
                long kept = new FileInfo(s.PartOf(s.Speech)).Length;
                Assert.InRange(kept, 60_000, 100_000);
                Assert.Equal(JobState.Paused, s.Events.Last().State);

                s.Release("speech");
                s.Queue.Start();
                s.UntilIdle();
                Assert.Equal(new[] { "tool.zip", "speech", "speech", "small" }, s.Asked);
                Assert.All(s.Queue.Jobs, j => Assert.Equal(JobState.Ready, j.State));
                Assert.Same(speech, s.Queue.JobFor("speech"));
            }
        }

        [Fact]
        public void A_download_goes_on_after_the_app_was_closed()
        {
            using (var s = new Shop())
            {
                s.Hold("speech");
                s.Queue.Add(s.Speech);
                s.Queue.Start();
                s.UntilHeld(s.Speech);
                s.Restart();
                s.UntilFree(s.Speech);
                s.Release("speech");
                long kept = new FileInfo(s.PartOf(s.Speech)).Length;
                var j = s.Queue.Add(s.Speech);
                Assert.Equal((JobState.Waiting, s.Engine.Size + kept), (j.State, j.Done));
                s.Queue.Start();
                s.UntilIdle();
                Assert.Equal(JobState.Ready, j.State);
                Assert.Equal($"bytes={kept}-", s.LastRequest.Headers["Range"]);
            }
        }

        [Fact]
        public void Pressing_pause_and_resume_quickly_does_no_harm()
        {
            using (var s = new Shop())
            {
                s.Queue.Add(s.Speech);
                s.Queue.Add(s.Small);
                for (int i = 0; i < 200; i++)
                {
                    s.Queue.Start();
                    if (i % 3 == 0)
                        Thread.Sleep(1);
                    s.Queue.Pause();
                }
                s.Queue.Start();
                s.UntilIdle();
                Assert.All(s.Queue.Jobs, j => Assert.Equal(JobState.Ready, j.State));
            }
        }

        [Fact]
        public void A_failure_says_why_lets_the_others_go_on_and_can_be_tried_again()
        {
            using (var s = new Shop())
            {
                s.Break("speech");
                var speech = s.Queue.Add(s.Speech);
                var small = s.Queue.Add(s.Small);
                s.Queue.Start();
                s.UntilIdle();
                Assert.Equal(
                    (JobState.Failed, ErrorCodes.DownloadBlocked, "HTTP 404", 0.0),
                    (speech.State, speech.ErrorCode, speech.Detail, speech.Speed)
                );
                Assert.Equal(JobState.Ready, small.State);
                Assert.Contains(("speech", JobState.Failed), s.Events);
                s.Queue.Pause(); // nothing runs: a failure stays a failure
                Assert.Equal(JobState.Failed, speech.State);

                s.Repair("speech");
                s.Queue.Start();
                s.UntilIdle();
                Assert.Equal(JobState.Ready, speech.State);
                Assert.Null(speech.ErrorCode);
                Assert.Null(speech.Detail);
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_failed_one_can_be_tried_again_while_another_runs(bool isSpeech)
        {
            using (var s = new Shop())
            {
                string name = isSpeech ? "speech" : "small";
                s.Break(name);
                s.Hold("large");
                var failed = s.Queue.Add(isSpeech ? s.Speech : s.Small);
                var large = s.Queue.Add(s.Large);
                s.Queue.Start();
                s.UntilHeld(s.Large);
                Assert.Equal(JobState.Failed, failed.State);
                s.Repair(name);
                s.Queue.Start();
                Assert.Null(failed.ErrorCode);
                if (isSpeech)
                    s.Until(failed, JobState.Ready); // goes first
                else
                    Assert.Equal((JobState.Waiting, JobState.Downloading), (failed.State, large.State)); // is next
                Assert.NotEqual(JobState.Ready, large.State);
                s.UntilHeld(s.Large);
                s.Release("large");
                s.Queue.Pause();
                s.Queue.Start();
                s.UntilIdle();
                Assert.All(s.Queue.Jobs, j => Assert.Equal(JobState.Ready, j.State));
            }
        }

        [Fact]
        public void A_full_or_wrong_folder_is_a_failure_with_a_reason()
        {
            using (var s = new Shop())
            {
                s.Store.SpaceReserve = long.MaxValue / 2;
                var j = s.Queue.Add(s.Small);
                s.Queue.Start();
                s.UntilIdle();
                Assert.Equal((JobState.Failed, ErrorCodes.DiskFull), (j.State, j.ErrorCode));
                Assert.Empty(s.Asked);
                s.Store.SpaceReserve = 0;
                s.Queue.Start();
                s.UntilIdle();
                Assert.Equal(JobState.Ready, j.State);
            }
        }

        [Fact]
        public void Removing_the_running_one_frees_its_files_and_the_others_go_on()
        {
            using (var s = new Shop())
            {
                s.Hold("speech");
                var speech = s.Queue.Add(s.Speech);
                var small = s.Queue.Add(s.Small);
                s.Queue.Start();
                s.UntilHeld(s.Speech);
                s.Queue.Remove("speech");
                s.Store.Remove(s.Speech); // as the settings do right after
                Assert.False(Directory.Exists(s.Store.Folder(s.Speech)));
                Assert.Equal(new[] { small }, s.Queue.Jobs);
                s.UntilIdle();
                Assert.Equal(JobState.Ready, small.State);
                Assert.NotEqual(JobState.Ready, speech.State);
                Assert.Equal(new[] { "tool.zip", "speech", "small" }, s.Asked);
            }
        }

        [Theory]
        [InlineData("failed")]
        [InlineData("waiting")]
        [InlineData("ready")]
        [InlineData("not there")]
        public void Removing_one_that_does_not_run_leaves_the_running_one_alone(string which)
        {
            using (var s = new Shop())
            {
                if (which == "failed")
                    s.Break("speech");
                if (which != "not there")
                    s.Queue.Add(s.Speech);
                if (which == "ready")
                {
                    s.Queue.Start();
                    s.UntilIdle();
                }
                s.Hold("small");
                var small = s.Queue.Add(s.Small);
                if (which == "waiting")
                {
                    s.Queue.Remove("speech");
                    s.Queue.Add(s.Large);
                }
                s.Queue.Start();
                s.UntilHeld(s.Small);
                s.Queue.Remove(which == "waiting" ? "large" : "speech");
                Assert.True(s.Queue.Busy);
                Assert.Equal(JobState.Downloading, small.State);
                Assert.Equal(new[] { small }, s.Queue.Jobs);
            }
        }

        [Fact]
        public void Progress_counts_what_is_there_already()
        {
            using (var s = new Shop())
            {
                s.Queue.Add(s.Large);
                s.Queue.Start();
                s.UntilIdle();
                File.Delete(s.Store.PathOf(s.Engine).Replace("tool.zip", "server.exe")); // as a virus scanner does
                s.Restart();
                var j = s.Queue.Add(s.Large);
                Assert.Equal((JobState.Waiting, s.Large.Size, s.Engine.Size), (j.State, j.Done, j.Total - j.Done));
                long least = long.MaxValue;
                s.Queue.Changed += x => least = Math.Min(least, x.Done);
                s.Queue.Start();
                s.UntilIdle();
                Assert.Equal(JobState.Ready, j.State);
                Assert.Equal(s.Large.Size, least); // never back to zero: only the program is fetched again
            }
        }

        [Fact]
        public void Speed_and_time_left_are_plausible()
        {
            using (var s = new Shop(speechFiles: 10))
            {
                var j = s.Queue.Add(s.Speech);
                s.Delay = TimeSpan.FromMilliseconds(250); // before each file, so that it takes almost three seconds
                var seen = new List<(double Speed, double Left, long Missing)>();
                s.Queue.Changed += x =>
                {
                    if (x.State == JobState.Downloading)
                        seen.Add((x.Speed, x.SecondsLeft, x.Total - x.Done));
                };
                s.Queue.Start();
                s.UntilIdle();
                Assert.Equal((JobState.Ready, 0.0), (j.State, j.Speed));
                Assert.Equal(0, seen[0].Speed); // not known yet
                Assert.Equal(-1, seen[0].Left);
                var known = seen.Where(x => x.Speed > 0).ToList();
                Assert.NotEmpty(known);
                Assert.All(known, x =>
                {
                    Assert.InRange(x.Speed, 1, j.Total / 1.5);
                    Assert.Equal(x.Missing / x.Speed, x.Left, 6);
                }); // measured over 1.5 s or more
            }
        }

        [Fact]
        public void Numbers_of_a_job()
        {
            Assert.Equal((100, -1.0), (new DownloadJob().Percent, new DownloadJob().SecondsLeft));
            var j = new DownloadJob
            {
                Total = 3L << 32,
                Done = (3L << 32) - 1,
                Speed = 0.5,
            };
            Assert.Equal((99, 2.0), (j.Percent, j.SecondsLeft)); // 100 only when it is all there
        }

        [Fact]
        public void Common_causes_have_advice_and_others_keep_their_message()
        {
            Assert.Equal(ErrorCodes.RuntimeRemoved, DownloadQueue.CodeOf(new IOException("contains a virus", unchecked((int)0x800700E1))));
            Assert.Equal(
                ErrorCodes.RuntimeRemoved,
                DownloadQueue.CodeOf(new IOException("a virus was removed", unchecked((int)0x800700E2)))
            );
            Assert.Equal(ErrorCodes.RuntimeRemoved, DownloadQueue.CodeOf(new FileNotFoundException("gone while it was unpacked")));
            Assert.Equal(ErrorCodes.FolderNotWritable, DownloadQueue.CodeOf(new UnauthorizedAccessException()));
            Assert.Null(DownloadQueue.CodeOf(new IOException("the device is not ready", unchecked((int)0x80070015))));
        }

        [Fact]
        public void Silent_after_it_was_closed()
        {
            using (var s = new Shop())
            {
                s.Hold("speech");
                s.Queue.Add(s.Speech);
                s.Queue.Add(s.Small);
                s.Queue.Start();
                s.UntilHeld(s.Speech);
                int before = s.Events.Count;
                s.Queue.Dispose();
                Assert.False(s.Queue.Busy);
                s.Release("speech");
                s.UntilFree(s.Speech); // the worker has ended
                Assert.All(s.Events.Skip(before), e => Assert.Equal(("speech", JobState.Downloading), e)); // at most what was on its way
                Assert.DoesNotContain("small", s.Asked);
                s.Queue.Dispose(); // twice is fine
                s.Queue.Remove("speech");
                s.Queue.Add(s.OtherSpeech);
                Assert.False(s.Queue.Busy); // nothing of this starts it again
            }
        }
    }
}
