using System;
using System.Collections.Generic;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace DeskCaption.Audio
{
    /// What the PC is playing (WASAPI loopback). By itself it listens to the default speaker and moves to another one when only
    /// that one is playing: calls often go to a headset while the default stays on the speakers. Waits for a speaker when there
    /// is none, and fills silence so a sentence can end while nothing plays. The microphone is never used.
    public sealed class LoopbackSource : IAudioSource
    {
        public event Action<short[]> Frame;
        public event Action<AudioProblem> ProblemChanged;

        readonly Action<string> log;

        // gate: opening and closing. dataGate: the converter. The capture thread takes only dataGate, because closing waits
        // for that thread to end while holding gate.
        readonly object gate = new object(),
            dataGate = new object();
        volatile bool lost;
        WasapiLoopbackCapture capture;
        AudioConverter converter;
        string deviceId;
        DateTime lastSound;
        Timer silence,
            watch;
        AudioProblem problem;
        volatile bool started;
        readonly string wanted; // the speaker the user chose, "" = the one that is playing
        readonly SpeakerChoice choice = new SpeakerChoice();

        public LoopbackSource(string deviceId = "", Action<string> log = null)
        {
            wanted = deviceId ?? "";
            this.log = log ?? (_ => { });
        }

        /// Speakers and headsets that are connected: id and name.
        public static List<KeyValuePair<string, string>> Speakers()
        {
            var list = new List<KeyValuePair<string, string>>();
            try
            {
                using (var devices = new MMDeviceEnumerator())
                    foreach (var d in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                        using (d)
                            list.Add(new KeyValuePair<string, string>(d.ID, d.FriendlyName));
            }
            catch (Exception) { } // no audio service
            return list;
        }

        /// How loud a speaker is right now, 0 to 1; "" = the loudest one.
        public static float Level(string deviceId)
        {
            float peak = 0;
            try
            {
                using (var devices = new MMDeviceEnumerator())
                    foreach (var d in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                        using (d)
                            if (string.IsNullOrEmpty(deviceId) || d.ID == deviceId)
                                peak = Math.Max(peak, d.AudioMeterInformation.MasterPeakValue);
            }
            catch (Exception) { }
            return peak;
        }

        public void Start()
        {
            lock (gate)
            {
                if (started)
                    return;
                started = true;
                Open(null);
                silence = new Timer(_ => FillSilence(), null, 100, 100);
                watch = new Timer(_ => Watch(), null, 2000, 2000); // default device changed, unplugged, muted
            }
        }

        public void Stop()
        {
            lock (gate)
            {
                started = false;
                silence?.Dispose();
                watch?.Dispose();
                silence = watch = null;
                Close();
                problem = AudioProblem.None; // the next start tells again
            }
        }

        public void Dispose() => Stop();

        void Open(string id) // under gate; null = the chosen speaker, else the default one
        {
            try
            {
                using (var devices = new MMDeviceEnumerator())
                {
                    var device = Find(devices, id ?? wanted) ?? devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    capture = new WasapiLoopbackCapture(device);
                    deviceId = device.ID;
                }
                choice.Opened(DateTime.UtcNow);
                lost = false;
                lock (dataGate)
                {
                    converter = new AudioConverter(capture.WaveFormat);
                    lastSound = DateTime.UtcNow;
                }
                capture.DataAvailable += OnData;
                capture.RecordingStopped += OnStopped;
                capture.StartRecording();
                log(
                    $"capture start {capture.WaveFormat.SampleRate} Hz {capture.WaveFormat.Channels} ch {capture.WaveFormat.Encoding} {capture.WaveFormat.BitsPerSample} bit"
                );
                SetProblem(AudioProblem.None);
            }
            catch (Exception e)
            {
                log("no sound device: " + e.Message);
                Close();
                SetProblem(AudioProblem.NoDevice);
            }
        }

        static MMDevice Find(MMDeviceEnumerator devices, string id)
        {
            if (string.IsNullOrEmpty(id))
                return null;
            try
            {
                var d = devices.GetDevice(id);
                return d.State == DeviceState.Active ? d : null;
            }
            catch (Exception)
            {
                return null;
            } // unplugged: the default one until it is back
        }

        void Close() // under gate
        {
            var c = capture;
            capture = null;
            deviceId = null;
            if (c == null)
                return;
            c.DataAvailable -= OnData;
            c.RecordingStopped -= OnStopped;
            try
            {
                c.StopRecording();
                c.Dispose();
            }
            catch (Exception e)
            {
                log("capture close: " + e.Message);
            }
        }

        void OnStopped(object sender, StoppedEventArgs e)
        {
            if (e.Exception != null)
                log("capture stopped: " + e.Exception.Message);
            lost = true; // device gone; Watch opens it again
        }

        void OnData(object sender, WaveInEventArgs e)
        {
            if (e.BytesRecorded == 0)
                return;
            lock (dataGate)
            {
                lastSound = DateTime.UtcNow;
                converter.Convert(e.Buffer, e.BytesRecorded, f => Frame?.Invoke(f));
                Diagnose();
            }
        }

        void FillSilence()
        {
            lock (dataGate)
            {
                if (!started || (DateTime.UtcNow - lastSound).TotalMilliseconds <= 250)
                    return;
                var quiet = new short[AudioConverter.FrameSamples];
                if (converter != null)
                    converter.Add(quiet, f => Frame?.Invoke(f));
                else
                    Frame?.Invoke(quiet);
            }
        }

        void Watch()
        {
            if (!Monitor.TryEnter(gate))
                return; // the next tick will do
            try
            {
                if (!started)
                    return;
                bool muted = false;
                string next = null; // the speaker to change to
                try
                {
                    using (var devices = new MMDeviceEnumerator())
                    {
                        string id;
                        using (var d = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                            id = d.ID;
                        using (var chosen = Find(devices, wanted))
                            next = choice.Next(deviceId, id, chosen?.ID, Levels(devices), DateTime.UtcNow);
                        using (var d = Find(devices, next ?? deviceId))
                            if (d != null)
                                muted = d.AudioEndpointVolume.Mute || d.AudioEndpointVolume.MasterVolumeLevelScalar <= 0f;
                    }
                }
                catch (Exception) { } // no speaker at all
                if (capture == null || lost || next != null)
                {
                    if (capture != null)
                        log(lost ? "capture lost, reopening" : "listening to another speaker now");
                    Close();
                    Open(next);
                }
                if (capture != null)
                    SetProblem(muted ? AudioProblem.Muted : AudioProblem.None);
            }
            finally
            {
                Monitor.Exit(gate);
            }
        }

        static IEnumerable<(string Id, float Peak)> Levels(MMDeviceEnumerator devices)
        {
            foreach (var d in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                using (d)
                    yield return (d.ID, d.AudioMeterInformation.MasterPeakValue);
        }

        void SetProblem(AudioProblem p)
        {
            if (p == problem)
                return;
            problem = p;
            log("sound: " + p);
            ProblemChanged?.Invoke(p);
        }

        DateTime diagnosed = DateTime.UtcNow;

        void Diagnose() // is sound arriving and how loud: the first question for "no captions" reports
        {
            if ((DateTime.UtcNow - diagnosed).TotalSeconds < 30)
                return;
            diagnosed = DateTime.UtcNow;
            log($"sound peak={converter.Peak:F4} gain={converter.Gain:F0}");
            converter.Peak = 0;
        }
    }

    /// Which speaker to listen to, from what Windows reports at each look (every 2 s). Apart from the devices so the rules
    /// can be tested.
    internal sealed class SpeakerChoice
    {
        const float Audible = 0.003f;
        string defaultId,
            other; // the default speaker, and a different one that was playing at the last look
        DateTime quietSince = DateTime.MaxValue; // the current speaker

        public void Opened(DateTime now) => quietSince = now;

        /// The id of the speaker to change to, null to stay.
        /// <param name="chosen">The speaker the user picked, null when there is none or it is not connected.</param>
        /// <param name="levels">Every connected speaker with its peak right now; read only when needed.</param>
        public string Next(string current, string standard, string chosen, IEnumerable<(string Id, float Peak)> levels, DateTime now)
        {
            bool changed = defaultId != null && standard != defaultId;
            defaultId = standard;
            if (chosen != null)
                return chosen != current ? chosen : null;
            return changed && standard != current ? standard : PlayingElsewhere(current, levels, now);
        }

        /// Another speaker that has been playing for two looks in a row while ours was silent, else null.
        string PlayingElsewhere(string current, IEnumerable<(string Id, float Peak)> levels, DateTime now)
        {
            string found = null;
            foreach (var d in levels)
            {
                bool playing = d.Peak > Audible;
                if (d.Id == current)
                {
                    if (playing || quietSince == DateTime.MaxValue)
                        quietSince = now;
                }
                else if (playing && (found == null || d.Id == defaultId))
                    found = d.Id;
            }
            bool again = found != null && found == other && (now - quietSince).TotalSeconds > 5;
            other = found;
            return again ? found : null;
        }
    }
}
