using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Audio;
using DeskCaption.Config;
using DeskCaption.Engine;
using DeskCaption.Local;
using DeskCaption.Models;
using DeskCaption.Platform;
using DeskCaption.Speech;
using Xunit;

namespace DeskCaption.Tests
{
    /// whisper.cpp's server has no key and reads files from its folder: what the app does about that.
    public class WhisperProgramTests : IDisposable
    {
        readonly TempFolder t = new TempFolder();
        readonly Package model = new Package
        {
            Id = "speech-whisper",
            Name = "Whisper",
            Kind = PackageKind.Speech,
            Engine = "whisper",
            Files = new[]
            {
                new ModelFile { Name = "model.bin", Size = 4 },
            },
        };
        readonly LocalRecognizer whisper;

        string Programs => Path.Combine(t.Path, "engines", "whisper-x64");
        string Models => Path.Combine(t.Path, "models", "speech-whisper");

        public WhisperProgramTests()
        {
            FakeProgram.PutInto(Programs, "whisper-server.exe");
            File.WriteAllText(Path.Combine(Programs, "installed.txt"), "whisper-server.exe");
            Directory.CreateDirectory(Models);
            File.WriteAllBytes(Path.Combine(Models, "model.bin"), new byte[4]);
            var engine = new Package
            {
                Id = "whisper-x64",
                Name = "whisper.cpp test",
                Kind = PackageKind.Engine,
            };
            whisper = new LocalRecognizer(
                new LocalModel(
                    model,
                    new Store(t.Path),
                    "a graphics card",
                    new Hardware { Memory = 16L << 30, Cores = 8 },
                    catalog: new Catalog { Packages = new[] { engine, model } }
                )
            );
        }

        public void Dispose()
        {
            whisper.Dispose();
            t.Dispose();
        }

        string[] Start => Assert.Single(FakeProgram.Lines(Path.Combine(Programs, "starts.log"))).Split('\u001f');

        [Fact]
        public async Task Only_this_app_knows_the_address_and_no_file_can_be_read()
        {
            await whisper.PrepareAsync(CancellationToken.None);
            Assert.True(whisper.Ready);
            var start = Start;
            string After(string name) => start[Array.IndexOf(start, name) + 1];
            Assert.Equal("127.0.0.1", After("--host"));
            Assert.Equal(1 + 24, After("--request-path").Length); // 12 random bytes
            Assert.Equal("model.bin", After("-m")); // a path with Korean letters would not arrive
            Assert.Equal(Models, start[1], ignoreCase: true);
            Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(Models, After("--public"))));
            Assert.Equal(Devices.Cpu, whisper.Model.Device); // there is no build for graphics cards
        }

        [Fact]
        public async Task Speech_and_language_are_sent_and_the_answer_is_read()
        {
            FakeProgram.Write(
                Path.Combine(Programs, "whisper.txt"),
                "{\"text\":\" Guten Morgen.\",\"language\":\"german\",\"segments\":[{\"no_speech_prob\":0.01,\"avg_logprob\":-0.2}]}"
            );
            var found = await whisper.RecognizeAsync(new float[1600], null, true, CancellationToken.None);
            Assert.Equal(("Guten Morgen.", "de", false), (found.Text.Trim(), found.Language, found.LikelySilence));
            string form = Encoding.ASCII.GetString(File.ReadAllBytes(Path.Combine(Programs, "form.bin")));
            Assert.Contains("RIFF", form);
            Assert.Contains("auto", form);

            await whisper.RecognizeAsync(new float[1600], "ko", true, CancellationToken.None);
            form = Encoding.ASCII.GetString(File.ReadAllBytes(Path.Combine(Programs, "form.bin")));
            Assert.Contains("ko", form);
            Assert.DoesNotContain("auto", form);
        }

        [Fact]
        public async Task Does_not_start_next_to_a_library_that_somebody_put_there()
        {
            File.WriteAllBytes(Path.Combine(Models, "version.dll"), new byte[1]);
            var e = await Assert.ThrowsAsync<ServiceException>(() => whisper.PrepareAsync(CancellationToken.None));
            Assert.Equal(ErrorCodes.ModelMissing, e.Code);
            Assert.Empty(FakeProgram.Lines(Path.Combine(Programs, "starts.log")));
        }
    }

    public class WaveFileSourceTests
    {
        static readonly string Speech = Fixture.PathOf("speech_en_ko_en.wav");

        static (WaveFileSource, List<short[]>) Source(double speed, bool loop = false)
        {
            var source = new WaveFileSource(Speech, speed, loop);
            var frames = new List<short[]>();
            source.Frame += f =>
            {
                lock (frames)
                    frames.Add(f);
            };
            return (source, frames);
        }

        static int Count(List<short[]> frames)
        {
            lock (frames)
                return frames.Count;
        }

        /// The same sound, maybe louder: the converter raises quiet recordings.
        static bool Same(IEnumerable<float> expected, short[] frame)
        {
            double a = 0,
                b = 0,
                ab = 0;
            foreach (var (x, y) in expected.Zip(frame, (x, y) => (x, y / 32768.0)))
            {
                a += x * x;
                b += y * y;
                ab += x * y;
            }
            return a < 1e-4 || ab / Math.Sqrt(a * b) > .999;
        }

        [Fact]
        public void The_whole_file_arrives_and_then_silence()
        {
            var (source, frames) = Source(speed: 0);
            using (source)
            {
                int whole = Fixture.Speech.Value.Length / AudioConverter.FrameSamples;
                source.Start();
                Assert.True(SpinWait.SpinUntil(() => Count(frames) >= whole + 20, 10_000));
                for (int i = 0; i < whole; i++)
                    Assert.True(Same(Fixture.Speech.Value.Skip(i * AudioConverter.FrameSamples), frames[i]), "frame " + i);
                Assert.All(frames.Skip(Count(frames) - 20), f => Assert.All(f, x => Assert.Equal(0, x)));
            }
        }

        [Fact]
        public void Comes_at_the_speed_of_speech_and_ends_when_told()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var (source, frames) = Source(speed: 10);
            source.Start();
            Assert.True(SpinWait.SpinUntil(() => Count(frames) > 50, 10_000)); // five seconds of sound
            Assert.True(clock.ElapsedMilliseconds >= 490, clock.ElapsedMilliseconds + " ms");
            source.Dispose();
            int then = Count(frames);
            Thread.Sleep(50);
            Assert.Equal(then, Count(frames));
        }

        [Fact]
        public void Starts_over_when_it_should_and_can_be_ended_from_inside()
        {
            var (source, frames) = Source(speed: 0, loop: true);
            int twice = Fixture.Speech.Value.Length / AudioConverter.FrameSamples * 2;
            var ended = new ManualResetEventSlim();
            source.Frame += f =>
            {
                if (Count(frames) != twice)
                    return;
                source.Stop();
                ended.Set();
            };
            source.Start();
            Assert.True(ended.Wait(10_000));
            Thread.Sleep(50);
            Assert.Equal(twice, Count(frames));
        }
    }

    public class LogTests
    {
        [Fact]
        public void Keeps_the_last_lines_and_no_keys()
        {
            using (var t = new TempFolder())
            {
                string file = Path.Combine(t.Path, "not there yet", "app.log");
                Assert.Empty(Log.Tail(file, 5));
                for (int i = 1; i <= 7; i++)
                    Log.Write(file, "event " + i);
                Log.Write(file, "refused: Bearer abcdefgh12345678");
                Assert.Equal(new[] { "event 7", "refused: Bearer ***" }, Log.Tail(file, 2).Select(l => l.Substring(20)));
                Assert.Equal(8, Log.Tail(file, 100).Length);
            }
        }

        [Fact]
        public void Never_grows_beyond_two_files()
        {
            using (var t = new TempFolder())
            {
                string file = t["app.log"];
                for (int i = 1; i <= 3; i++)
                {
                    File.WriteAllText(file, new string((char)('0' + i), (1 << 20) + 1));
                    Log.Write(file, "new " + i);
                }
                Assert.Equal(2, Directory.GetFiles(t.Path).Length);
                Assert.EndsWith("new 3", Assert.Single(Log.Tail(file, 100)));
                Assert.StartsWith("333", File.ReadAllText(file + ".1"));
            }
        }

        [Fact]
        public void A_file_that_cannot_be_written_does_not_stop_captions()
        {
            using (var t = new TempFolder())
            using (File.Open(t["app.log"], FileMode.Create, FileAccess.Write, FileShare.None))
            {
                Log.Write(t["app.log"], "lost");
                Assert.Empty(Log.Tail(t["app.log"], 5));
            }
        }
    }

    public class PlaceTests
    {
        [Fact]
        public void A_folder_that_goes_to_the_cloud_is_known()
        {
            using (var t = new TempFolder())
            {
                string before = Environment.GetEnvironmentVariable("OneDriveCommercial");
                Environment.SetEnvironmentVariable("OneDriveCommercial", t["OneDrive - Company"] + "\\");
                try
                {
                    Assert.True(Store.IsSynced(t["OneDrive - Company"]));
                    Assert.True(Store.IsSynced(t["onedrive - company"] + "\\models"));
                    Assert.False(Store.IsSynced(t["OneDrive - Company 2"]));
                    Assert.False(Store.IsSynced(t.Path));
                }
                finally
                {
                    Environment.SetEnvironmentVariable("OneDriveCommercial", before);
                }
            }
        }

        [Fact]
        public void Asking_whether_the_connection_costs_money_never_fails() => Assert.Contains(Network.IsMetered(), new[] { true, false });
    }
}
