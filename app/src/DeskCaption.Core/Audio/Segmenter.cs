using System;
using System.Collections.Generic;
using System.Linq;

namespace DeskCaption.Audio
{
    public sealed class SegmenterOptions
    {
        /// Silence that ends a sentence. Long sentences end at shorter pauses, so captions do not wait for a fluent speaker.
        public double PauseSec = 0.6,
            PauseAfter6Sec = 0.35,
            PauseAfter10Sec = 0.2;

        /// Longest sentence before it is cut anyway, at its quietest point.
        public double MaxSec = 12;

        /// Audio kept from before speech was detected, so the first syllable is not cut.
        public double PreRollSec = 0.3;

        /// How often the sentence in progress is recognized again for the live line; 0 = never (saves API cost).
        public double InterimEverySec = 1.0;
        public float SpeechThreshold = 0.5f;

        /// Once speaking, the probability has to fall below this to count as silence (Silero's recommended margin).
        public float SilenceThreshold = 0.35f;
    }

    public sealed class Utterance
    {
        public int Id;

        /// 16 kHz mono, -1..1.
        public float[] Audio;

        /// Cut at MaxSec while the speaker was still talking; the next one continues it.
        public bool Cut;

        /// Seconds of sound fed before this sentence began.
        public double Start;

        /// Seconds of silence at its end, by which the end was noticed. 0 when cut.
        public double Pause;
        public double Seconds => Audio.Length / (double)SileroVad.SampleRate;
    }

    /// Splits a 16 kHz stream into sentences at pauses. Runs on the audio clock (samples fed), never the wall clock, so
    /// it behaves the same live, in tests and when a slow PC delivers audio late. Not thread-safe: feed from one thread.
    public sealed class Segmenter
    {
        readonly IVoiceDetector vad;
        readonly SegmenterOptions opt;
        readonly float[] window = new float[SileroVad.Window];
        int filled;
        readonly List<float[]> speech = new List<float[]>();
        readonly List<float> probability = new List<float>(); // one per window of speech
        readonly Queue<float[]> preRoll = new Queue<float[]>();
        readonly int preRollWindows;
        const double WindowSec = SileroVad.Window / (double)SileroVad.SampleRate;
        bool speaking;
        int silentWindows,
            id;
        long heard; // windows fed so far
        double sinceInterim;

        /// A sentence ended (pause or maximum length).
        public event Action<Utterance> Final;

        /// The sentence so far, about every InterimEverySec while someone is speaking.
        public event Action<Utterance> Interim;

        public Segmenter(IVoiceDetector vad, SegmenterOptions options = null)
        {
            this.vad = vad;
            opt = options ?? new SegmenterOptions();
            preRollWindows = Math.Max(1, (int)(opt.PreRollSec / WindowSec));
        }

        public bool Speaking => speaking;

        /// Id of the sentence in progress, or of the last one.
        public int CurrentId => id;

        public void Feed(float[] samples, int count)
        {
            for (int i = 0; i < count; )
            {
                int n = Math.Min(count - i, window.Length - filled);
                Array.Copy(samples, i, window, filled, n);
                filled += n;
                i += n;
                if (filled < window.Length)
                    return;
                filled = 0;
                Step((float[])window.Clone());
            }
        }

        void Step(float[] w)
        {
            heard++;
            float p = vad.Probability(w);
            if (!speaking)
            {
                if (p < opt.SpeechThreshold)
                {
                    preRoll.Enqueue(w);
                    while (preRoll.Count > preRollWindows)
                        preRoll.Dequeue();
                    return;
                }
                speaking = true;
                id++;
                silentWindows = 0;
                sinceInterim = preRoll.Count * WindowSec; // the live line comes one second into the sound that is kept, not into the speech
                speech.Clear();
                speech.AddRange(preRoll);
                probability.Clear();
                probability.AddRange(preRoll.Select(_ => 0f));
                preRoll.Clear();
            }
            speech.Add(w);
            probability.Add(p);
            silentWindows = p < opt.SilenceThreshold ? silentWindows + 1 : 0;
            double seconds = speech.Count * WindowSec;
            double pause =
                seconds > 10 ? Math.Min(opt.PauseSec, opt.PauseAfter10Sec)
                : seconds > 6 ? Math.Min(opt.PauseSec, opt.PauseAfter6Sec)
                : opt.PauseSec;
            if (silentWindows * WindowSec >= pause)
            {
                End();
                return;
            }
            if (seconds >= opt.MaxSec)
            {
                Split();
                return;
            }
            sinceInterim += WindowSec;
            if (opt.InterimEverySec > 0 && seconds > 1.0 && sinceInterim >= opt.InterimEverySec)
            {
                sinceInterim = 0;
                Interim?.Invoke(new Utterance { Id = id, Audio = Join() });
            }
        }

        void End()
        {
            var u = new Utterance
            {
                Id = id,
                Audio = Join(),
                Start = (heard - speech.Count) * WindowSec,
                Pause = silentWindows * WindowSec,
            };
            speaking = false;
            speech.Clear();
            silentWindows = 0;
            Final?.Invoke(u);
        }

        /// Nobody pauses: cut where speech is least likely (between words), not in the middle of one, and carry on with the rest.
        void Split()
        {
            int from = (int)(speech.Count * 0.3),
                best = speech.Count - 1;
            float lowest = float.MaxValue;
            for (int i = Math.Max(2, from); i < speech.Count - 2; i++)
            {
                float mean = (probability[i - 2] + probability[i - 1] + probability[i] + probability[i + 1] + probability[i + 2]) / 5;
                if (mean <= lowest)
                {
                    lowest = mean;
                    best = i;
                } // the later one of equals: longer sentences read better
            }
            int count = best + 1;
            var u = new Utterance
            {
                Id = id,
                Audio = Join(count),
                Cut = true,
                Start = (heard - speech.Count) * WindowSec,
            };
            speech.RemoveRange(0, count);
            probability.RemoveRange(0, count);
            id++;
            sinceInterim = speech.Count * WindowSec;
            Final?.Invoke(u);
        }

        float[] Join(int count = -1)
        {
            if (count < 0)
                count = speech.Count;
            var a = new float[count * SileroVad.Window];
            for (int i = 0; i < count; i++)
                Array.Copy(speech[i], 0, a, i * SileroVad.Window, SileroVad.Window);
            return a;
        }
    }
}
