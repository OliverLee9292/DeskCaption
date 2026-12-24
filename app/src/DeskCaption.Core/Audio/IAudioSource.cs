using System;

namespace DeskCaption.Audio
{
    public enum AudioProblem
    {
        None,
        NoDevice,
        Muted,
    }

    /// Delivers sound as 100 ms frames of 16 kHz mono 16-bit samples, silence included, from Start until Stop.
    public interface IAudioSource : IDisposable
    {
        event Action<short[]> Frame;

        /// The default speaker is missing or muted, or is fine again. Raised on changes only.
        event Action<AudioProblem> ProblemChanged;
        void Start();
        void Stop();
    }
}
