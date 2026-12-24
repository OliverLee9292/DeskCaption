using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Audio;
using DeskCaption.Engine;
using DeskCaption.Speech;
using Xunit;

namespace DeskCaption.Tests
{
    public class CaptionEngineTests : IDisposable
    {
        readonly ManualAudio audio = new ManualAudio();
        readonly FakeRecognizer asr = new FakeRecognizer();
        readonly FakeTranslator mt = new FakeTranslator();
        readonly LoudnessDetector ear = new LoudnessDetector();
        CaptionEngine engine;
        Recorder rec;

        void Start(bool translate = false, EngineOptions o = null)
        {
            engine = new CaptionEngine(audio, asr, mt, o, () => ear);
            rec = new Recorder(engine);
            engine.Translate = translate;
            engine.Start();
        }

        public void Dispose() => engine?.Dispose();

        [Fact]
        public void Speech_becomes_a_final_caption()
        {
            Start();
            audio.Say(1.5);
            audio.Quiet(1);
            rec.UntilCount(CaptionEventKind.Final, 1);
            var f = rec.Of(CaptionEventKind.Final).Single();
            Assert.Equal((1, "Hello there.", "en"), (f.Id, f.Text, f.Lang));
            Assert.Empty(mt.Calls); // translation is off: nothing is sent
        }

        [Fact]
        public void Announces_loading_then_listening()
        {
            Start();
            rec.Until(r => r.States.Contains(SourceState.Listening), "listening");
            Assert.Equal(new[] { SourceState.Starting, SourceState.Loading, SourceState.Listening }, rec.States);
            Assert.Equal(new[] { "loading", "ready" }, rec.Of(CaptionEventKind.Notice).Select(e => e.Code));
        }

        [Fact]
        public void Speech_during_loading_is_kept()
        {
            var gate = new TaskCompletionSource<bool>();
            asr.Prepare = () => gate.Task;
            Start();
            audio.Say(1.5);
            audio.Quiet(1);
            gate.SetResult(true);
            rec.UntilCount(CaptionEventKind.Final, 1);
        }

        [Fact]
        public void Unfinished_sentence_is_translated_again_with_the_next_one()
        {
            int n = 0;
            asr.Answer = (a, l, f) =>
                new SpeechResult
                {
                    Text = f ? (Interlocked.Increment(ref n) == 1 ? "We expect" : "growth next year.") : "",
                    Language = "en",
                    LanguageProbability = .99,
                };
            Start(translate: true);
            audio.Say(1.5);
            audio.Quiet(.8);
            rec.UntilCount(CaptionEventKind.Translation, 1);
            audio.Say(1.5);
            audio.Quiet(.8);
            rec.UntilCount(CaptionEventKind.Translation, 2);
            var t = rec.Of(CaptionEventKind.Translation);
            Assert.Equal(new[] { 1 }, t[0].Ids);
            Assert.Equal(new[] { 1, 2 }, t[1].Ids);
            Assert.Equal("[ko] We expect growth next year.", t[1].Text);
            Assert.True(t[1].Seq > t[0].Seq);
        }

        [Fact]
        public void Earlier_sentences_go_along_as_context()
        {
            int n = 0;
            asr.Answer = (a, l, f) =>
                new SpeechResult
                {
                    Text = f ? $"Sentence {Interlocked.Increment(ref n)}." : "",
                    Language = "en",
                    LanguageProbability = .99,
                };
            Start(translate: true);
            for (int i = 1; i <= 4; i++)
            {
                audio.Say(1.5);
                audio.Quiet(.8);
                rec.UntilCount(CaptionEventKind.Translation, i);
            }
            Assert.Equal(
                new[] { "", "Sentence 1.", "Sentence 1. Sentence 2.", "Sentence 2. Sentence 3." },
                mt.Calls.Select(c => c.Context)
            );
        }

        [Fact]
        public void Speech_in_the_target_language_is_not_translated()
        {
            asr.Answer = (a, l, f) =>
                new SpeechResult
                {
                    Text = "안녕하세요.",
                    Language = "ko",
                    LanguageProbability = .99,
                };
            Start(translate: true);
            audio.Say(2.5);
            audio.Quiet(.8);
            rec.UntilCount(CaptionEventKind.Translation, 1);
            Assert.True(rec.Of(CaptionEventKind.Translation).Single().Same);
            Assert.Empty(mt.Calls);
        }

        /// As with the Cohere models and plain services: only the text tells the language.
        [Theory]
        [InlineData("Η δέκατη καταιγίδα της περιόδου ξεκίνησε χθες.")]
        [InlineData("Доброе утро, коллеги, начнём.")]
        [InlineData("OK, let us go on.", true)]
        public void After_a_sentence_in_the_target_language_another_language_is_still_translated(string next, bool same = false)
        {
            int n = 0;
            asr.Answer = (a, l, f) =>
            {
                string text =
                    !f ? ""
                    : Interlocked.Increment(ref n) == 1 ? "This is the first sentence of the meeting."
                    : next;
                string guess = TextRules.GuessLanguage(text);
                return new SpeechResult
                {
                    Text = text,
                    Language = guess,
                    LanguageProbability = guess == null ? 0 : .9,
                };
            };
            Start(translate: true, o: new EngineOptions { TargetLanguage = "en" });
            for (int i = 1; i <= 3; i++)
            {
                audio.Say(2.5);
                audio.Quiet(.8);
                rec.UntilCount(CaptionEventKind.Translation, i);
            }
            Assert.Equal(new[] { true, same, same }, rec.Of(CaptionEventKind.Translation).Select(t => t.Same));
            Assert.Equal(same ? 0 : 2, mt.Calls.Count);
        }

        [Fact]
        public void Follows_a_language_switch_and_reuses_the_language_for_short_replies()
        {
            string speaking = "en";
            asr.Answer = (a, l, f) =>
                new SpeechResult
                {
                    Text = "x.",
                    Language = l ?? speaking,
                    LanguageProbability = .95,
                };
            Start(o: new EngineOptions { Segmenter = new SegmenterOptions { InterimEverySec = 0 } });
            for (int i = 1; i <= 3; i++)
            {
                audio.Say(2.5);
                audio.Quiet(.8);
                rec.UntilCount(CaptionEventKind.Final, i);
            }
            audio.Say(1);
            audio.Quiet(.8);
            rec.UntilCount(CaptionEventKind.Final, 4);
            Assert.Equal("en", asr.Calls.Last().Language); // short: told, not detected
            speaking = "ko";
            audio.Say(2.5);
            audio.Quiet(.8);
            rec.UntilCount(CaptionEventKind.Final, 5);
            Assert.Null(asr.Calls.Last().Language); // long: detected again
            Assert.Equal("ko", rec.Of(CaptionEventKind.Final).Last().Lang);
        }

        [Fact]
        public void A_fixed_spoken_language_is_always_used()
        {
            Start(o: new EngineOptions { SpokenLanguage = "ja" });
            audio.Say(3);
            audio.Quiet(.8);
            rec.UntilCount(CaptionEventKind.Final, 1);
            Assert.All(asr.Calls, c => Assert.Equal("ja", c.Language));
        }

        /// Sentences of two seconds, all said while the recognizer is busy with the first words.
        void SayTooFast(int sentences)
        {
            var busy = new ManualResetEventSlim();
            var answer = asr.Answer;
            asr.Answer = (a, l, f) =>
            {
                busy.Wait(20_000);
                return answer(a, l, f);
            };
            rec.Until(r => r.States.Contains(SourceState.Listening), "listening");
            for (int i = 0; i < sentences; i++)
            {
                audio.Say(2);
                audio.Quiet(.8);
            }
            ear.UntilHeard(sentences * 2.8);
            busy.Set();
        }

        [Fact]
        public void A_slow_PC_gives_up_the_live_line_first_and_says_so()
        {
            Start(o: new EngineOptions { BusyBacklogSec = 4, MaxBacklogSec = 1000 });
            SayTooFast(6);
            rec.Until(r => r.Of(CaptionEventKind.Notice).Any(e => e.Code == "slow"), "slow notice");
            rec.UntilCount(CaptionEventKind.Final, 6); // every sentence still arrives, in order
            Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, rec.Of(CaptionEventKind.Final).Select(e => e.Id));
        }

        [Fact]
        public void Far_behind_skips_the_oldest_sentences_with_a_notice()
        {
            Start(o: new EngineOptions { BusyBacklogSec = 4, MaxBacklogSec = 12 });
            SayTooFast(10);
            rec.Until(r => r.Of(CaptionEventKind.Final).Any(e => e.Id == 10), "newest sentence");
            Assert.Contains(rec.Of(CaptionEventKind.Notice), e => e.Code == "skipped");
            Assert.True(rec.Of(CaptionEventKind.Final).Count < 10);
        }

        [Fact]
        public void When_translation_falls_behind_the_user_is_told()
        {
            var gate = new TaskCompletionSource<bool>();
            mt.Answer = async r =>
            {
                await gate.Task;
                return "[ko] " + r.Text;
            };
            Start(translate: true);
            for (int i = 1; i <= 12; i++)
            {
                audio.Say(1.5);
                audio.Quiet(.8);
                rec.UntilCount(CaptionEventKind.Final, i);
            }
            gate.SetResult(true);
            rec.Until(r => r.Of(CaptionEventKind.Notice).Any(e => e.Code == "skipped" && e.What == "translation"), "the notice");
        }

        [Fact]
        public void The_end_of_a_sentence_is_the_end_of_speech_not_of_the_pause_after_it()
        {
            Start();
            audio.Say(1.5);
            audio.Quiet(1);
            rec.UntilCount(CaptionEventKind.Final, 1);
            var f = rec.Of(CaptionEventKind.Final).Single();
            Assert.InRange((f.Ended.Value - f.Began.Value).TotalSeconds, 1.4, 1.65);
        }

        [Fact]
        public void A_passing_failure_keeps_the_sentence()
        {
            int n = 0;
            asr.Answer = (a, l, f) =>
                Interlocked.Increment(ref n) == 1
                    ? throw new ServiceException(
                        ErrorCodes.RateLimited,
                        "slow down",
                        transient: true,
                        retryAfter: TimeSpan.FromMilliseconds(50)
                    )
                    : new SpeechResult
                    {
                        Text = "Still here.",
                        Language = "en",
                        LanguageProbability = .9,
                    };
            Start(o: new EngineOptions { Segmenter = new SegmenterOptions { InterimEverySec = 0 } });
            audio.Say(2);
            audio.Quiet(.8);
            rec.UntilCount(CaptionEventKind.Final, 1);
            Assert.Equal(ErrorCodes.RateLimited, rec.Of(CaptionEventKind.Error).Single().Code);
            Assert.Equal("Still here.", rec.Of(CaptionEventKind.Final).Single().Text);
        }

        [Fact]
        public void A_rejected_key_stops_instead_of_asking_again()
        {
            asr.Answer = (a, l, f) => throw new ServiceException(ErrorCodes.KeyRejected, "401");
            Start(o: new EngineOptions { Segmenter = new SegmenterOptions { InterimEverySec = 0 } });
            for (int i = 0; i < 3; i++)
            {
                audio.Say(2);
                audio.Quiet(.8);
            }
            rec.Until(r => r.States.Contains(SourceState.Failed), "failed state");
            Thread.Sleep(200);
            Assert.Single(asr.Calls);
        }

        [Fact]
        public void Translation_failure_leaves_the_original()
        {
            mt.Answer = r => throw new ServiceException(ErrorCodes.ServiceDown, "503", transient: true);
            Start(translate: true);
            audio.Say(2);
            audio.Quiet(.8);
            rec.UntilCount(CaptionEventKind.Error, 1);
            Assert.Single(rec.Of(CaptionEventKind.Final));
        }

        [Fact]
        public void Numbers_keep_rising_after_pause_and_resume()
        {
            Start();
            audio.Say(1.5);
            audio.Quiet(.8);
            rec.UntilCount(CaptionEventKind.Final, 1);
            engine.Stop();
            engine.Start();
            rec.Until(r => r.States.Count(s => s == SourceState.Listening) == 2, "listening again");
            audio.Say(1.5);
            audio.Quiet(.8);
            rec.UntilCount(CaptionEventKind.Final, 2);
            Assert.Equal(new[] { 1, 2 }, rec.Of(CaptionEventKind.Final).Select(e => e.Id)); // otherwise saved captions overwrite each other
        }

        [Fact]
        public void Nothing_arrives_after_stop()
        {
            ManualResetEventSlim asked = new ManualResetEventSlim(),
                stopped = new ManualResetEventSlim();
            asr.Answer = (a, l, f) =>
            {
                asked.Set();
                stopped.Wait(20_000);
                return new SpeechResult
                {
                    Text = "Too late.",
                    Language = "en",
                    LanguageProbability = .99,
                };
            };
            Start(o: new EngineOptions { Segmenter = new SegmenterOptions { InterimEverySec = 0 } });
            audio.Say(1.5);
            audio.Quiet(.8);
            Assert.True(asked.Wait(10_000));
            engine.Stop();
            stopped.Set();
            Thread.Sleep(300);
            Assert.Empty(rec.Of(CaptionEventKind.Final));
            Assert.False(audio.Started);
        }
    }

    /// A local model finishes a live line it has started, even if a sentence ends meanwhile. So the live line may use only part
    /// of a slow PC's time.
    public class SlowPcTests
    {
        /// Someone speaks without a pause until the live line was recognized so many times, or for so many seconds of sound.
        /// Gives the start and the end of each recognition, in seconds.
        static List<(double From, double To)> Lives(int ms, int times, int longest)
        {
            var clock = Stopwatch.StartNew();
            var lives = new List<(double From, double To)>();
            var audio = new ManualAudio();
            var asr = new FakeRecognizer { Ready = true };
            asr.Answer = (a, l, f) =>
            {
                double from = clock.Elapsed.TotalSeconds;
                Thread.Sleep(ms);
                lock (lives)
                    lives.Add((from, clock.Elapsed.TotalSeconds));
                return new SpeechResult { Text = "And so on" };
            };
            using (
                var e = new CaptionEngine(
                    audio,
                    asr,
                    null,
                    new EngineOptions
                    {
                        SpokenLanguage = "en",
                        Segmenter = new SegmenterOptions { MaxSec = 1000 },
                    },
                    () => new LoudnessDetector()
                )
            )
            {
                e.Start();
                for (int i = 0; i < longest * 10; i++)
                {
                    lock (lives)
                        if (lives.Count >= times)
                            break;
                    audio.Say(0.1);
                    Thread.Sleep(20); // five times faster than real
                }
                Assert.DoesNotContain(asr.Calls, c => c.Final);
                lock (lives)
                    return lives.ToList();
            }
        }

        [Fact]
        // 7 unless this PC is very busy
        public void A_fast_PC_updates_the_live_line_every_second() => Assert.InRange(Lives(0, 100, 8).Count, 5, 7);

        [Fact]
        public void A_slow_PC_rests_after_each_live_line()
        {
            var lives = Lives(500, 4, 200);
            Assert.Equal(4, lives.Count);
            for (int i = 1; i < 4; i++)
                Assert.True(lives[i].From - lives[i - 1].To > 1.4 * (lives[i - 1].To - lives[i - 1].From), string.Join(" ", lives));
        }

        [Fact]
        public void A_very_slow_PC_gets_no_live_line() => Assert.Single(Lives(2100, 2, 20));
    }

    public class TextRulesTests
    {
        [Theory]
        [InlineData("The Internet combines elements of both mass and interpersonal communication.", "en")]
        [InlineData("Así que creo que es una buena idea para los próximos años.", "es")]
        [InlineData("Je pense que c'est une bonne idée pour les prochaines années.", "fr")]
        [InlineData("Ich denke, das ist eine gute Idee für die nächsten Jahre.", "de")]
        [InlineData("Penso che sia una buona idea per gli anni che verranno, anche per noi.", "it")]
        [InlineData("Acho que não é uma boa ideia para os próximos anos.", "pt")]
        [InlineData("Ik denk dat het een goed idee is voor de komende jaren.", "nl")]
        [InlineData("Myślę, że to jest dobry pomysł na przyszłość.", "pl")]
        [InlineData("Tôi nghĩ đây là một ý tưởng tốt cho những năm tới.", "vi")]
        [InlineData("이번 분기 S&P 500 EPS는 좋습니다.", "ko")]
        [InlineData("OK.", null)]
        [InlineData("NVIDIA, Apple.", null)]
        [InlineData("", null)]
        public void Guesses_the_language_from_the_text(string text, string expected) =>
            Assert.Equal(expected, TextRules.GuessLanguage(text));

        [Theory]
        [InlineData("[Music]", 5, "")]
        [InlineData("(applause)", 3, "")]
        [InlineData("♪ la la la ♪", 6, "")]
        [InlineData("Thank you.", 1.2, "")]
        [InlineData("Thank you.", 3, "Thank you.")]
        [InlineData("감사합니다.", 1.2, "감사합니다.")]
        [InlineData("시청해주셔서 감사합니다.", 1.5, "")]
        [InlineData("  two   spaces ", 3, "two spaces")]
        [InlineData("(Q3) revenue rose.", 3, "(Q3) revenue rose.")]
        [InlineData("no no no", 2, "no no no")]
        [InlineData("I see I see I see I see I see it", 4, "I see it")]
        [InlineData("네 네 네 네 네 네 네", 4, "네")]
        public void Clean(string text, double seconds, string expected) => Assert.Equal(expected, TextRules.Clean(text, seconds, false));

        [Theory]
        [InlineData("Done.", true)]
        [InlineData("끝났습니다.", true)]
        [InlineData("本当？", true)]
        [InlineData("and then", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void EndsSentence(string text, bool ends) => Assert.Equal(ends, TextRules.EndsSentence(text));
    }
}
