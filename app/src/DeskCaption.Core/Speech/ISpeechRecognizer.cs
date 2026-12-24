using System;
using System.Threading;
using System.Threading.Tasks;

namespace DeskCaption.Speech
{
    public sealed class SpeechResult
    {
        public string Text = "";

        /// Whisper language code of the speech, or null when the recognizer does not say.
        public string Language;

        /// 0..1; 1 when the language was given rather than detected.
        public double LanguageProbability = 1;

        /// The recognizer itself judged the audio to hold no speech.
        public bool LikelySilence;
    }

    public interface ISpeechRecognizer : IDisposable
    {
        /// Loads or connects ahead of the first sentence. Throws <see cref="ServiceException"/>.
        Task PrepareAsync(CancellationToken ct);

        /// True when PrepareAsync has nothing left to do, so no "loading" notice is needed.
        bool Ready { get; }

        /// <param name="audio">16 kHz mono, -1..1.</param>
        /// <param name="language">Whisper language code, or null to detect.</param>
        /// <param name="final">A finished sentence (accurate) or the live line (fast).</param>
        Task<SpeechResult> RecognizeAsync(float[] audio, string language, bool final, CancellationToken ct);
    }

    /// A failure with a code the user interface can explain (Engine.ErrorCodes) and whether trying again may help.
    public sealed class ServiceException : Exception
    {
        public string Code { get; }
        public bool Transient { get; }

        /// From a Retry-After header, when the service sent one.
        public TimeSpan? RetryAfter { get; }

        public ServiceException(string code, string message, bool transient = false, TimeSpan? retryAfter = null, Exception inner = null)
            : base(message, inner)
        {
            Code = code;
            Transient = transient;
            RetryAfter = retryAfter;
        }
    }
}
