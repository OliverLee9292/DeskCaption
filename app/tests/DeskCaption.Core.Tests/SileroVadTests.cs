using System;
using System.Diagnostics;
using System.Linq;
using DeskCaption.Audio;
using Xunit;

namespace DeskCaption.Tests
{
    public class SileroVadTests
    {
        readonly ITestOutputHelper output;

        public SileroVadTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        [Fact]
        public void Matches_the_official_implementation()
        {
            var expected = Fixture.Probabilities;
            var x = Fixture.Speech.Value;
            var vad = new SileroVad();
            var w = new float[SileroVad.Window];
            double worst = 0;
            for (int i = 0; i < expected.Length; i++)
            {
                Array.Copy(x, i * w.Length, w, 0, w.Length);
                worst = Math.Max(worst, Math.Abs(vad.Probability(w) - expected[i]));
            }
            output.WriteLine($"{expected.Length} windows, largest difference {worst:E2}");
            Assert.True(expected.Length > 500);
            Assert.InRange(worst, 0, 1e-3);
        }

        [Fact]
        public void Reset_gives_the_same_answers_again()
        {
            var x = Fixture.Speech.Value;
            var vad = new SileroVad();
            float[] Run() =>
                Enumerable
                    .Range(20, 60)
                    .Select(i =>
                    {
                        var w = new float[512];
                        Array.Copy(x, i * 512, w, 0, 512);
                        return vad.Probability(w);
                    })
                    .ToArray();
            vad.Reset();
            var a = Run();
            vad.Reset();
            Assert.Equal(a, Run());
        }

        [Fact]
        public void Runs_far_faster_than_real_time()
        {
            var x = Fixture.Speech.Value;
            var vad = new SileroVad();
            var w = new float[512];
            vad.Probability(w);
            double best = double.MaxValue; // of some short runs: other programs may take the processor away in between
            for (int from = 0; from + 100 * 512 <= x.Length; from += 100 * 512)
            {
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < 100; i++)
                {
                    Array.Copy(x, from + i * 512, w, 0, 512);
                    vad.Probability(w);
                }
                best = Math.Min(best, sw.Elapsed.TotalSeconds / (100 * 0.032));
            }
            output.WriteLine($"real-time factor {best:F4} ({best * 32:F3} ms per window)");
            Assert.InRange(best, 0, 0.2);
        }

        [Fact]
        public void Rejects_a_window_of_the_wrong_size() =>
            Assert.Throws<ArgumentException>(() => new SileroVad().Probability(new float[100]));
    }
}
