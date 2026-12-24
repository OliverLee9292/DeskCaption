using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Audio;
using DeskCaption.Engine;
using DeskCaption.Speech;
using DeskCaption.Translation;

namespace DeskCaption.Tests
{
    /// Loud = speech. Lets a test write its own "conversation" as a list of durations.
    sealed class LoudnessDetector : IVoiceDetector
    {
        int windows;

        public float Probability(float[] w)
        {
            Interlocked.Increment(ref windows);
            return w.Max(Math.Abs) > 0.1f ? 0.95f : 0.02f;
        }

        public void Reset() { }

        /// Waits until so much sound was split into sentences.
        public void UntilHeard(double seconds)
        {
            if (!SpinWait.SpinUntil(() => Volatile.Read(ref windows) >= (int)Math.Round(seconds * 10) * 1600 / SileroVad.Window, 20_000))
                throw new TimeoutException("the detector is stuck");
        }
    }

    sealed class ManualAudio : IAudioSource
    {
        public event Action<short[]> Frame;
        public event Action<AudioProblem> ProblemChanged
        {
            add { }
            remove { }
        }
        public bool Started;

        public void Start() => Started = true;

        public void Stop() => Started = false;

        public void Dispose() { }

        public void Say(double seconds) => Play(seconds, 12000);

        public void Quiet(double seconds) => Play(seconds, 0);

        void Play(double seconds, short level)
        {
            for (int i = 0; i < (int)Math.Round(seconds * 10); i++)
                Frame?.Invoke(Enumerable.Repeat(level, 1600).ToArray());
        }
    }

    sealed class FakeRecognizer : ISpeechRecognizer
    {
        public Func<float[], string, bool, SpeechResult> Answer = (a, l, f) =>
            new SpeechResult
            {
                Text = "Hello there.",
                Language = "en",
                LanguageProbability = 0.99,
            };
        public TimeSpan Delay = TimeSpan.Zero;
        public Func<Task> Prepare = () => Task.CompletedTask;
        public readonly ConcurrentQueue<(double Seconds, string Language, bool Final)> Calls =
            new ConcurrentQueue<(double, string, bool)>();
        public bool Ready { get; set; }

        public async Task PrepareAsync(CancellationToken ct)
        {
            await Prepare();
            Ready = true;
        }

        public async Task<SpeechResult> RecognizeAsync(float[] audio, string language, bool final, CancellationToken ct)
        {
            Calls.Enqueue((audio.Length / 16000.0, language, final));
            if (Delay > TimeSpan.Zero)
                await Task.Delay(Delay, ct);
            return Answer(audio, language, final);
        }

        public void Dispose() { }
    }

    sealed class FakeTranslator : ITranslator
    {
        public Func<TranslationRequest, Task<string>> Answer = r => Task.FromResult("[ko] " + r.Text);
        public readonly ConcurrentQueue<TranslationRequest> Calls = new ConcurrentQueue<TranslationRequest>();
        public bool Ready { get; set; } = true;

        public Task PrepareAsync(CancellationToken ct)
        {
            Ready = true;
            return Task.CompletedTask;
        }

        public Task<string> TranslateAsync(TranslationRequest r, CancellationToken ct)
        {
            Calls.Enqueue(r);
            return Answer(r);
        }

        public void Dispose() { }
    }

    /// Collects engine events and waits for them without fixed sleeps.
    sealed class Recorder
    {
        readonly List<CaptionEvent> events = new List<CaptionEvent>();
        public readonly List<SourceState> States = new List<SourceState>();

        public Recorder(ICaptionSource s)
        {
            s.Event += e =>
            {
                lock (events)
                {
                    events.Add(e);
                    Monitor.PulseAll(events);
                }
            };
            s.StateChanged += x =>
            {
                lock (events)
                {
                    States.Add(x);
                    Monitor.PulseAll(events);
                }
            };
        }

        public List<CaptionEvent> All
        {
            get
            {
                lock (events)
                    return events.ToList();
            }
        }

        public List<CaptionEvent> Of(CaptionEventKind k) => All.Where(e => e.Kind == k).ToList();

        public void Until(Func<Recorder, bool> done, string what, int seconds = 10)
        {
            var end = DateTime.UtcNow.AddSeconds(seconds);
            lock (events)
                while (!done(this))
                {
                    var left = end - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero)
                        throw new Xunit.Sdk.XunitException(
                            $"timed out waiting for {what}; got: "
                                + string.Join(" | ", events.Select(e => $"{e.Kind}:{e.Id}{e.Code}:{e.Text}"))
                        );
                    Monitor.Wait(events, left);
                }
        }

        public void UntilCount(CaptionEventKind k, int n) => Until(r => r.Of(k).Count >= n, $"{n} x {k}");
    }
}
