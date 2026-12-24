using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Audio;
using DeskCaption.Engine;
using DeskCaption.Speech;
using Xunit;

namespace DeskCaption.Tests
{
    /// What the engine does when a model or a service fails, and when two languages meet.
    public class EngineRecoveryTests : IDisposable
    {
        readonly ManualAudio audio = new ManualAudio();
        readonly FakeRecognizer asr = new FakeRecognizer();
        readonly FakeTranslator mt = new FakeTranslator();
        readonly LoudnessDetector ear = new LoudnessDetector();
        readonly CaptionEngine engine;
        readonly Recorder rec;

        public EngineRecoveryTests()
        {
            engine = new CaptionEngine(audio, asr, mt, new EngineOptions(), () => ear) { RetryTranslationSec = 0.01 };
            rec = new Recorder(engine);
        }

        public void Dispose() => engine.Dispose();

        void Start(bool translate = false)
        {
            engine.Translate = translate;
            engine.Start();
        }

        void Sentence()
        {
            audio.Say(1.5);
            audio.Quiet(.8);
        }

        static ServiceException Passing(string code = ErrorCodes.ServiceDown) =>
            new ServiceException(code, "later", transient: true, retryAfter: TimeSpan.FromMilliseconds(30));

        [Fact]
        public void An_unfinished_sentence_is_not_joined_with_one_in_another_language()
        {
            int n = 0;
            asr.Answer = (a, l, f) =>
                !f ? new SpeechResult { Text = "" }
                : Interlocked.Increment(ref n) == 1
                    ? new SpeechResult
                    {
                        Text = "We expect",
                        Language = "en",
                        LanguageProbability = .99,
                    }
                : new SpeechResult
                {
                    Text = "来期は増益です。",
                    Language = "ja",
                    LanguageProbability = .99,
                };
            Start(translate: true);
            audio.Say(2.5);
            audio.Quiet(.8);
            rec.UntilCount(CaptionEventKind.Translation, 1);
            audio.Say(2.5);
            audio.Quiet(.8);
            rec.UntilCount(CaptionEventKind.Translation, 2);
            Assert.Equal(new[] { 2 }, rec.Of(CaptionEventKind.Translation)[1].Ids);
            Assert.Equal(new[] { ("We expect", "en"), ("来期は増益です。", "ja") }, mt.Calls.Select(c => (c.Text, c.SourceLanguage)));
        }

        [Fact]
        public void A_sentence_without_a_known_language_is_translated()
        {
            int n = 0; // Korean is certain, a short English sentence is not: the recognizer leaves it open
            asr.Answer = (a, l, f) =>
                !f ? new SpeechResult { Text = "" }
                : Interlocked.Increment(ref n) <= 3
                    ? new SpeechResult
                    {
                        Text = "안녕하세요.",
                        Language = "ko",
                        LanguageProbability = 1,
                    }
                : new SpeechResult { Text = "Revenue grew 12%." };
            Start(translate: true);
            for (int i = 1; i <= 4; i++)
            {
                audio.Say(2.5);
                audio.Quiet(.8);
                rec.UntilCount(CaptionEventKind.Translation, i);
            }
            Assert.Equal(new[] { true, true, true, false }, rec.Of(CaptionEventKind.Translation).Select(t => t.Same));
            Assert.Equal(("Revenue grew 12%.", null), mt.Calls.Select(c => (c.Text, c.SourceLanguage)).Single());
        }

        [Fact]
        public void A_sentence_without_a_known_language_belongs_to_the_one_before_it()
        {
            int n = 0;
            asr.Answer = (a, l, f) =>
                !f ? new SpeechResult { Text = "" }
                : Interlocked.Increment(ref n) == 1
                    ? new SpeechResult
                    {
                        Text = "And we expect to",
                        Language = "en",
                        LanguageProbability = .99,
                    }
                : new SpeechResult { Text = "outgrow peers." };
            Start(translate: true);
            audio.Say(2.5);
            audio.Quiet(.8);
            rec.UntilCount(CaptionEventKind.Translation, 1);
            audio.Say(2.5);
            audio.Quiet(.8);
            rec.UntilCount(CaptionEventKind.Translation, 2);
            Assert.Equal(new[] { 1, 2 }, rec.Of(CaptionEventKind.Translation)[1].Ids);
            Assert.Equal("en", mt.Calls.Last().SourceLanguage);
        }

        [Theory]
        [InlineData(1, true)] // close together, however long recognition takes
        [InlineData(20, false)] // far apart, even if both were recognized at once
        public void Parts_of_a_sentence_are_joined_by_when_they_were_spoken(double silence, bool joined)
        {
            var loaded = new TaskCompletionSource<bool>();
            asr.Prepare = () => loaded.Task;
            int n = 0;
            asr.Answer = (a, l, f) =>
            {
                if (!f)
                    return new SpeechResult { Text = "" };
                if (joined && n == 0)
                    Thread.Sleep(3500); // a slow PC
                return new SpeechResult
                {
                    Text = Interlocked.Increment(ref n) == 1 ? "We expect" : "a good year.",
                    Language = "en",
                    LanguageProbability = .99,
                };
            };
            Start(translate: true);
            audio.Say(1.5);
            audio.Quiet(silence);
            audio.Say(1.5);
            audio.Quiet(.8);
            loaded.SetResult(true);
            rec.UntilCount(CaptionEventKind.Final, 2);
            rec.Until(r => r.Of(CaptionEventKind.Translation).Any(t => t.Ids.Contains(2)), "the second part");
            Assert.Equal(joined ? new[] { 1, 2 } : new[] { 2 }, rec.Of(CaptionEventKind.Translation).Last(t => t.Ids.Contains(2)).Ids);
        }

        [Theory]
        [InlineData(1, true)]
        [InlineData(2, true)]
        [InlineData(3, false)]
        public void A_translation_that_fails_in_passing_is_tried_again(int failures, bool arrives)
        {
            mt.Answer = r => mt.Calls.Count <= failures ? throw Passing() : Task.FromResult("[ko] " + r.Text);
            Start(translate: true);
            Sentence();
            if (arrives)
            {
                rec.UntilCount(CaptionEventKind.Translation, 1);
                Assert.Empty(rec.Of(CaptionEventKind.Error));
            }
            else
            {
                rec.UntilCount(CaptionEventKind.Error, 1);
                Assert.Equal(
                    ("translation", ErrorCodes.ServiceDown),
                    (rec.Of(CaptionEventKind.Error)[0].What, rec.Of(CaptionEventKind.Error)[0].Code)
                ); // the captions themselves go on
                Assert.Equal(3, mt.Calls.Count);
            }
        }

        [Fact]
        public void A_translation_that_is_refused_is_not_tried_again()
        {
            mt.Answer = r => throw new ServiceException(ErrorCodes.KeyRejected, "no");
            Start(translate: true);
            Sentence();
            rec.UntilCount(CaptionEventKind.Error, 1);
            Assert.Single(mt.Calls);
        }

        [Theory]
        [InlineData(ErrorCodes.OutOfMemory)]
        [InlineData(null)] // something nobody thought of
        public void Loading_ends_when_the_translation_model_cannot_be_loaded(string code)
        {
            using (var e = new CaptionEngine(audio, asr, new Unloadable { Code = code }, new EngineOptions(), () => ear))
            {
                var r = new Recorder(e);
                e.Translate = true;
                e.Start();
                r.Until(x => x.Of(CaptionEventKind.Error).Count > 0, "the error");
                var told = r.All.Where(x => x.What == "translation").Select(x => x.Code);
                Assert.Equal(new[] { "loading", "ready", code ?? ErrorCodes.Translate }, told);
            }
        }

        sealed class Unloadable : Translation.ITranslator
        {
            public string Code;
            public bool Ready => false;

            public Task PrepareAsync(CancellationToken ct) =>
                throw (Code == null ? new System.IO.IOException("a file is in the way") : (Exception)new ServiceException(Code, "full"));

            public Task<string> TranslateAsync(Translation.TranslationRequest r, CancellationToken ct) =>
                throw new ServiceException(Code, "full");

            public void Dispose() { }
        }

        [Fact]
        public void A_service_that_stays_away_is_reported_once_until_it_answers()
        {
            int finals = 0;
            asr.Answer = (a, l, f) =>
                f && Interlocked.Increment(ref finals) <= 4
                    ? throw Passing(ErrorCodes.Offline)
                    : new SpeechResult
                    {
                        Text = "Hello there.",
                        Language = "en",
                        LanguageProbability = .99,
                    };
            Start();
            Sentence();
            rec.UntilCount(CaptionEventKind.Final, 1);
            Assert.Single(rec.Of(CaptionEventKind.Error));
            var after = rec.States.SkipWhile(s => s != SourceState.Reconnecting).ToList();
            Assert.Equal(new[] { SourceState.Reconnecting, SourceState.Listening }, after); // no "listening" between the attempts
        }

        [Fact]
        public void After_a_final_refusal_no_sound_is_collected()
        {
            asr.Answer = (a, l, f) => throw new ServiceException(ErrorCodes.KeyRejected, "no");
            Start();
            Sentence();
            rec.Until(r => r.States.Contains(SourceState.Failed), "the end");
            int calls = asr.Calls.Count;
            Sentence(); // the sound goes on until somebody presses a button
            audio.Quiet(3);
            Assert.Equal(calls, asr.Calls.Count);
            Assert.Single(rec.Of(CaptionEventKind.Error));
        }
    }
}
