using System;
using System.Collections.Generic;
using System.Linq;
using DeskCaption.Audio;
using NAudio.Wave;
using Shouldly;
using Xunit;

namespace DeskCaption.Tests
{
    /// Whatever format the sound device of a PC has, speech recognition gets the same: 16 kHz mono in frames of 100 ms, loud enough.
    public class AudioConverterTests
    {
        const double Tone = 440,
            Seconds = 2;

        static WaveFormat Format(string kind, int rate, int channels) =>
            kind == "float" ? WaveFormat.CreateIeeeFloatWaveFormat(rate, channels)
            : kind == "double"
                ? WaveFormat.CreateCustomFormat(WaveFormatEncoding.IeeeFloat, rate, channels, rate * channels * 8, channels * 8, 64)
            : kind == "extensible" ? new WaveFormatExtensible(rate, 32, channels) // what Windows reports for most devices: float inside
            : new WaveFormat(rate, int.Parse(kind), channels);

        static byte[] Bytes(string kind, double x) =>
            kind == "float" || kind == "extensible" ? BitConverter.GetBytes((float)x)
            : kind == "double" ? BitConverter.GetBytes(x)
            : kind == "16" ? BitConverter.GetBytes((short)Math.Round(x * 32767))
            : kind == "24" ? BitConverter.GetBytes((int)Math.Round(x * 8388607)).Take(3).ToArray()
            : BitConverter.GetBytes((int)Math.Round(x * 2147483647.0));

        static byte[] Sound(string kind, int rate, int channels, double level, double seconds = Seconds) =>
            Enumerable
                .Range(0, (int)(rate * seconds))
                .SelectMany(i =>
                    Enumerable.Repeat(Bytes(kind, level * Math.Sin(2 * Math.PI * Tone * i / rate)), channels).SelectMany(b => b)
                )
                .ToArray();

        /// Converts in the uneven pieces in which Windows delivers sound.
        static short[] Convert(AudioConverter c, WaveFormat f, byte[] sound)
        {
            var frames = new List<short[]>();
            int at = 0,
                piece = f.BlockAlign * 441;
            while (at < sound.Length)
            {
                int n = Math.Min(piece, sound.Length - at);
                c.Convert(sound.Skip(at).Take(n).ToArray(), n, frames.Add);
                at += n;
                piece = f.BlockAlign * (441 + at / f.BlockAlign % 97);
            }
            frames.ShouldAllBe(x => x.Length == AudioConverter.FrameSamples);
            return frames.SelectMany(x => x).ToArray();
        }

        static double Frequency(short[] x) => x.Skip(1).Zip(x, (b, a) => a < 0 && b >= 0 ? 1 : 0).Sum() / (x.Length / 16000.0);

        [Theory]
        [InlineData("float", 48000, 2)]
        [InlineData("extensible", 48000, 2)]
        [InlineData("extensible", 48000, 8)] // a 7.1 receiver or a virtual device
        [InlineData("float", 44100, 2)]
        [InlineData("float", 192000, 2)]
        [InlineData("float", 16000, 1)] // a hands-free Bluetooth headset
        [InlineData("float", 8000, 1)]
        [InlineData("double", 48000, 2)]
        [InlineData("16", 44100, 2)]
        [InlineData("24", 96000, 6)]
        [InlineData("32", 48000, 2)]
        public void Every_format_becomes_the_same_sound(string kind, int rate, int channels)
        {
            var f = Format(kind, rate, channels);
            var x = Convert(new AudioConverter(f), f, Sound(kind, rate, channels, 0.3));
            x.Length.ShouldBeInRange((int)(16000 * (Seconds - 0.2)), (int)(16000 * Seconds));
            Frequency(x).ShouldBe(Tone, 5);
            x.Skip(1600).Max(v => Math.Abs((int)v)).ShouldBeInRange(14000, 19000); // about half of the range
        }

        [Fact]
        public void A_PC_turned_down_low_is_made_louder_and_a_loud_one_is_left_alone()
        {
            var f = Format("float", 48000, 2);
            var quiet = new AudioConverter(f);
            Convert(quiet, f, Sound("float", 48000, 2, 0.001)).Skip(1600).Max(v => Math.Abs((int)v)).ShouldBeInRange(14000, 19000);
            quiet.Peak.ShouldBe(0.001f, 0.0001f);
            quiet.Gain.ShouldBeGreaterThan(400);
            var loud = new AudioConverter(f);
            Convert(loud, f, Sound("float", 48000, 2, 1)).Max(v => Math.Abs((int)v)).ShouldBeGreaterThan(32000);
            loud.Gain.ShouldBe(1f);
        }

        [Fact]
        public void Silence_stays_silence()
        {
            var f = Format("float", 48000, 2);
            Convert(new AudioConverter(f), f, new byte[48000 * f.BlockAlign]).ShouldAllBe(v => v == 0);
        }

        [Fact]
        public void One_broken_sample_does_not_end_the_captions()
        {
            var f = Format("float", 48000, 2);
            var sound = Sound("float", 48000, 2, 0.3);
            BitConverter.GetBytes(float.NaN).CopyTo(sound, 4000 * f.BlockAlign);
            BitConverter.GetBytes(float.PositiveInfinity).CopyTo(sound, 5000 * f.BlockAlign);
            Frequency(Convert(new AudioConverter(f), f, sound)).ShouldBe(Tone, 5);
        }
    }
}
