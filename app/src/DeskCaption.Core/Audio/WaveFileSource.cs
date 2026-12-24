using System;
using System.IO;
using System.Threading;
using NAudio.Wave;

namespace DeskCaption.Audio
{
    /// Plays a WAV file into the engine at real-time pace instead of the speaker: for tests, the setup check and machines
    /// without a sound device (command line: --audio-file speech.wav).
    public sealed class WaveFileSource : IAudioSource
    {
        public event Action<short[]> Frame;
        public event Action<AudioProblem> ProblemChanged
        {
            add { }
            remove { }
        }

        readonly Func<Stream> open;
        readonly double speed;
        readonly bool loop;
        Thread thread;
        volatile bool stop;

        /// <param name="speed">1 = real time; 0 = as fast as possible.</param>
        public WaveFileSource(string path, double speed = 1, bool loop = false)
            : this(() => File.OpenRead(path), speed, loop) { }

        public WaveFileSource(Func<Stream> open, double speed = 1, bool loop = false)
        {
            this.open = open;
            this.speed = speed;
            this.loop = loop;
        }

        public void Start()
        {
            stop = false;
            thread = new Thread(Play) { IsBackground = true, Name = "wave file" };
            thread.Start();
        }

        public void Stop()
        {
            stop = true;
            if (thread != null && thread != Thread.CurrentThread)
                thread.Join(1000);
            thread = null;
        }

        public void Dispose() => Stop();

        void Play()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            long sent = 0;
            void Send(short[] f)
            {
                if (stop)
                    return;
                if (speed > 0)
                {
                    var due = TimeSpan.FromSeconds(sent * 0.1 / speed) - clock.Elapsed;
                    if (due > TimeSpan.Zero)
                        Thread.Sleep(due);
                }
                sent++;
                Frame?.Invoke(f);
            }
            do
            {
                using (var r = new WaveFileReader(open()))
                {
                    var c = new AudioConverter(r.WaveFormat);
                    var b = new byte[r.WaveFormat.AverageBytesPerSecond / 10 / r.WaveFormat.BlockAlign * r.WaveFormat.BlockAlign];
                    int n;
                    while (!stop && (n = r.Read(b, 0, b.Length)) > 0)
                        c.Convert(b, n, Send);
                }
            } while (loop && !stop);
            while (!stop && speed > 0)
                Send(new short[AudioConverter.FrameSamples]); // then silence, like a quiet PC
            for (int i = 0; speed <= 0 && i < 20; i++)
                Send(new short[AudioConverter.FrameSamples]);
        }
    }
}
