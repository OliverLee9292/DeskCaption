using System;
using System.Collections.Generic;
using System.Linq;
using DeskCaption.Audio;
using Xunit;

namespace DeskCaption.Tests
{
    public class SegmenterTests
    {
        static (List<Utterance> Finals, List<Utterance> Interims, Segmenter S) New(SegmenterOptions o = null, IVoiceDetector vad = null)
        {
            var s = new Segmenter(vad ?? new LoudnessDetector(), o);
            var f = new List<Utterance>();
            var i = new List<Utterance>();
            s.Final += f.Add;
            s.Interim += i.Add;
            return (f, i, s);
        }

        static void Feed(Segmenter s, double seconds, float level)
        {
            var x = Enumerable.Repeat(level, (int)(seconds * 16000)).ToArray();
            s.Feed(x, x.Length);
        }

        [Fact]
        public void A_pause_ends_a_sentence()
        {
            var (f, _, s) = New();
            Feed(s, 1, 0);
            Feed(s, 2, .5f);
            Feed(s, 1, 0);
            Feed(s, 1.5, .5f);
            Feed(s, 1, 0);
            Assert.Equal(new[] { 1, 2 }, f.Select(u => u.Id));
            Assert.InRange(f[0].Seconds, 2.7, 3.1); // speech + 0.3 s before + 0.6 s pause
            Assert.All(f, u => Assert.False(u.Cut));
        }

        [Fact]
        public void A_short_hesitation_does_not_split()
        {
            var (f, _, s) = New();
            Feed(s, 1, .5f);
            Feed(s, 0.4, 0);
            Feed(s, 1, .5f);
            Feed(s, 1, 0);
            Assert.Single(f);
        }

        [Fact]
        public void Long_speech_is_cut_at_the_maximum_and_nothing_is_lost()
        {
            var (f, _, s) = New();
            Feed(s, 30, .5f);
            Feed(s, 1, 0);
            Assert.Equal(3, f.Count);
            Assert.True(f[0].Cut && f[1].Cut && !f[2].Cut);
            Assert.InRange(f.Sum(u => u.Audio.Count(v => v > 0)) / 16000.0, 29.9, 30.05);
        }

        /// Speech probability by volume, for "speech" that gets quieter between words without a pause.
        sealed class VolumeDetector : IVoiceDetector
        {
            public float Probability(float[] w) => Math.Min(1, w.Max(Math.Abs));

            public void Reset() { }
        }

        [Fact]
        public void Endless_speech_is_cut_between_words()
        {
            var (f, i, s) = New(null, new VolumeDetector());
            Feed(s, 9, .9f);
            Feed(s, 0.12, .45f);
            Feed(s, 6, .9f);
            Feed(s, 1, 0);
            Assert.Equal(2, f.Count);
            Assert.InRange(f[0].Seconds, 8.95, 9.2); // not 12
            Assert.True(f[0].Cut);
            Assert.Equal(15.12, f.Sum(u => u.Audio.Count(v => v > 0)) / 16000.0, 1);
            Assert.Contains(i, u => u.Id == 2); // the live line goes on with the rest
        }

        [Fact]
        public void Long_sentences_end_at_shorter_pauses()
        {
            int Sentences(double speech, double pause)
            {
                var (f, _, s) = New();
                Feed(s, speech, .5f);
                Feed(s, pause, 0);
                Feed(s, 1, .5f);
                Feed(s, 1, 0);
                return f.Count;
            }
            Assert.Equal(1, Sentences(3, 0.45));
            Assert.Equal(2, Sentences(7, 0.45));
            Assert.Equal(1, Sentences(7, 0.3));
            Assert.Equal(2, Sentences(10.5, 0.3));
        }

        [Fact]
        public void Live_line_updates_every_second_while_speaking()
        {
            var (_, i, s) = New();
            Feed(s, 5.2, .5f);
            Feed(s, 1, 0);
            Assert.InRange(i.Count, 4, 5);
            Assert.True(i.Zip(i.Skip(1), (a, b) => b.Seconds > a.Seconds).All(x => x));
        }

        [Fact]
        public void No_live_line_when_switched_off()
        {
            var (_, i, s) = New(new SegmenterOptions { InterimEverySec = 0 });
            Feed(s, 5, .5f);
            Assert.Empty(i);
        }

        [Fact]
        public void The_live_line_goes_on_after_a_long_sentence_was_cut()
        {
            var (f, i, s) = New(new SegmenterOptions { MaxSec = 6 });
            Feed(s, 6.5, .5f);
            Assert.Single(f);
            int before = i.Count;
            Feed(s, 2, .5f); // no silence that would start a new count
            Assert.InRange(i.Count - before, 1, 3);
            Assert.All(i.Skip(before), x => Assert.Equal(f[0].Id + 1, x.Id));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(160)]
        [InlineData(511)]
        [InlineData(512)]
        [InlineData(1600)]
        [InlineData(5000)]
        public void Result_does_not_depend_on_how_the_audio_is_chopped(int chunk)
        {
            var x = Fixture.Speech.Value;
            List<Utterance> Run(int size)
            {
                var (f, _, s) = New(null, new SileroVad());
                for (int i = 0; i < x.Length; i += size)
                {
                    var part = x.Skip(i).Take(size).ToArray();
                    s.Feed(part, part.Length);
                }
                return f;
            }
            if (chunk < 100)
                x = x.Take(16000 * 2).ToArray(); // one sample at a time is slow
            Assert.Equal(Run(1024).Select(u => (u.Id, u.Audio.Length)), Run(chunk).Select(u => (u.Id, u.Audio.Length)));
        }

        [Fact]
        public void Real_speech_gives_one_sentence_per_speaker()
        {
            var (f, _, s) = New(null, new SileroVad());
            var x = Fixture.Speech.Value;
            s.Feed(x, x.Length);
            Feed(s, 1, 0);
            Assert.Equal(3, f.Count); // three FLEURS sentences with 1.2 s between them
        }
    }
}
