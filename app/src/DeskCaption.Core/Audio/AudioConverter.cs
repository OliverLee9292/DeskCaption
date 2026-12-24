using System;
using System.Collections.Generic;
using NAudio.Dsp;
using NAudio.Wave;

namespace DeskCaption.Audio
{
    /// Any capture format -> 100 ms frames of 16 kHz mono 16-bit, with automatic gain.
    public sealed class AudioConverter
    {
        public const int OutRate = 16000,
            FrameSamples = 1600;

        readonly WaveFormat format;
        readonly WdlResampler resampler = new WdlResampler();
        readonly List<short> pending = new List<short>();
        float envelope;

        /// Largest input sample since the last read, and the gain in use (diagnostics).
        public float Peak { get; set; }
        public float Gain { get; private set; } = 1f;

        public AudioConverter(WaveFormat format)
        {
            this.format = format;
            resampler.SetMode(true, 2, false);
            resampler.SetFilterParms();
            resampler.SetFeedMode(true);
            resampler.SetRates(format.SampleRate, OutRate);
        }

        public void Convert(byte[] buffer, int bytes, Action<short[]> frame)
        {
            var mono = ToMono(buffer, bytes);
            if (mono.Length == 0)
                return;
            resampler.ResamplePrepare(mono.Length, 1, out float[] input, out int offset);
            Array.Copy(mono, 0, input, offset, mono.Length);
            var x = new float[(int)((long)mono.Length * OutRate / format.SampleRate) + 64];
            int n = resampler.ResampleOut(x, 0, mono.Length, x.Length, 1);
            float gain = AutoGain(x, n);
            var pcm = new short[n];
            for (int i = 0; i < n; i++)
                pcm[i] = (short)(Math.Max(-1f, Math.Min(1f, x[i] * gain)) * 32767);
            Add(pcm, frame);
        }

        /// Also used for silence, so frames stay 100 ms long and in order.
        public void Add(short[] pcm, Action<short[]> frame)
        {
            pending.AddRange(pcm);
            while (pending.Count >= FrameSamples)
            {
                frame(pending.GetRange(0, FrameSamples).ToArray());
                pending.RemoveRange(0, FrameSamples);
            }
        }

        float[] ToMono(byte[] b, int bytes)
        {
            int channels = format.Channels,
                width = format.BitsPerSample / 8;
            int frames = bytes / (width * channels);
            bool isFloat =
                format.Encoding == WaveFormatEncoding.IeeeFloat
                || (format is WaveFormatExtensible x && x.SubFormat == NAudio.Dmo.AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT);
            var mono = new float[frames];
            for (int i = 0; i < frames; i++)
            {
                float s = 0;
                for (int c = 0; c < channels; c++)
                {
                    int o = (i * channels + c) * width;
                    if (isFloat)
                        s += width == 8 ? (float)BitConverter.ToDouble(b, o) : BitConverter.ToSingle(b, o);
                    else if (width == 2)
                        s += BitConverter.ToInt16(b, o) / 32768f;
                    else if (width == 3)
                        s += ((b[o] << 8 | b[o + 1] << 16 | b[o + 2] << 24) >> 8) / 8388608f;
                    else if (width == 4)
                        s += BitConverter.ToInt32(b, o) / 2147483648f;
                }
                mono[i] = float.IsNaN(s) || float.IsInfinity(s) ? 0 : s / channels; // one such sample would silence everything after it
                Peak = Math.Max(Peak, Math.Abs(mono[i]));
            }
            return mono;
        }

        /// Loopback sound comes after the volume control on many drivers, so a quiet PC gives a tiny signal. Follows the
        /// recent peak (halves every 3 s) and brings it to about -6 dBFS, by at most +60 dB.
        float AutoGain(float[] x, int n)
        {
            float peak = 0f;
            for (int i = 0; i < n; i++)
                peak = Math.Max(peak, Math.Abs(x[i]));
            envelope = Math.Max(peak, envelope * (float)Math.Pow(0.5, n / (OutRate * 3.0)));
            if (envelope < 1e-5f)
                return 1f; // digital silence stays silence
            return Gain = Math.Max(1f, Math.Min(1000f, 0.5f / envelope));
        }
    }
}
