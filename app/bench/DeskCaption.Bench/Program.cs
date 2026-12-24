using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Audio;
using DeskCaption.Config;
using DeskCaption.Engine;
using DeskCaption.Local;
using DeskCaption.Models;
using DeskCaption.Platform;
using DeskCaption.Speech;
using DeskCaption.Translation;
using NAudio.Wave;

namespace DeskCaption.Bench
{
    /// Runs the test material through the parts of the app itself: the same programs, models, settings and requests as on a user's
    /// PC. Writes one JSON object per clip or sentence; bench\run.py starts it and bench\score.py compares the texts with the references.
    ///
    ///   DeskCaption.Bench.exe devices   STORE
    ///   DeskCaption.Bench.exe speech    STORE DEVICE MODEL CLIPS.tsv OUT.jsonl
    ///   DeskCaption.Bench.exe translate STORE DEVICE MODEL SENTENCES.tsv LANGUAGE OUT.jsonl
    ///   DeskCaption.Bench.exe live      STORE DEVICE SPEECH-MODEL TRANSLATION-MODEL CLIPS.tsv LANGUAGE OUT.jsonl
    ///
    /// STORE is a folder for models; what is missing is downloaded. DEVICE is cpu or the name of a graphics card.
    static class Program
    {
        static readonly CancellationToken Go = CancellationToken.None;
        static readonly Catalog Catalog = Catalog.BuiltIn;
        static readonly Hardware Hardware = Hardware.Detect();

        static int Main(string[] a)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            try
            {
                var store = new Store(a[1], null, Console.Error.WriteLine);
                switch (a[0])
                {
                    case "devices":
                        Devices(store);
                        break;
                    case "speech":
                        Speech(Model(store, a[3], a[2]), a[4], a[5]).Wait();
                        break;
                    case "translate":
                        Translate(Model(store, a[3], a[2]), a[4], Languages.Get(a[5]), a[6]).Wait();
                        break;
                    case "live":
                        Live(Model(store, a[3], a[2]), Model(store, a[4], a[2]), a[5], Languages.Get(a[6]), a[7]).Wait();
                        break;
                    default:
                        throw new ArgumentException("unknown command " + a[0]);
                }
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e is AggregateException x ? x.Flatten().InnerException : e);
                return 1;
            }
        }

        static void Devices(Store store)
        {
            var engine = Catalog.EngineFor(Catalog.Require("speech-nano"), Hardware.Arm64);
            store.InstallAsync(engine, null, Go).Wait();
            foreach (var d in Local.Devices.List(Path.Combine(store.EngineToRun(engine), "llama-server.exe"), Hardware))
                Console.WriteLine(d.Name);
        }

        static LocalModel Model(Store store, string id, string device)
        {
            var p = Catalog.Require(id);
            store.InstallAsync(p, null, Go).Wait();
            store.InstallAsync(Catalog.EngineFor(p, Hardware.Arm64), null, Go).Wait();
            return new LocalModel(p, store, device, Hardware, Console.Error.WriteLine, Catalog) { MayFallBack = false };
        }

        static List<string[]> Rows(string file) => File.ReadLines(file).Select(l => l.Split('\t')).ToList();

        static float[] Read(string file)
        {
            using (var r = new WaveFileReader(file))
            {
                var b = new byte[r.Length];
                int n = r.Read(b, 0, b.Length);
                return Enumerable.Range(0, n / 2).Select(i => BitConverter.ToInt16(b, 2 * i) / 32768f).ToArray();
            }
        }

        static async Task Speech(LocalModel model, string clips, string result)
        {
            using (var asr = new LocalRecognizer(model))
            using (var o = new StreamWriter(result))
            {
                await asr.PrepareAsync(Go);
                foreach (var c in Rows(clips))
                {
                    var sound = Read(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(clips)), c[0]));
                    var clock = Stopwatch.StartNew();
                    var r = await asr.RecognizeAsync(sound, c[1], true, Go);
                    long ms = clock.ElapsedMilliseconds;
                    double seconds = sound.Length / 16000.0;
                    Write(
                        o,
                        ("clip", c[0]),
                        ("language", c[1]),
                        ("seconds", Math.Round(seconds, 2)),
                        ("ms", ms),
                        ("text", TextRules.Clean(r.Text, seconds, r.LikelySilence))
                    );
                }
                Memory(o, model);
            }
        }

        static async Task Translate(LocalModel model, string sentences, Language target, string result)
        {
            using (var mt = new LocalTranslator(model, target))
            using (var o = new StreamWriter(result))
            {
                await mt.PrepareAsync(Go);
                foreach (var s in Rows(sentences))
                {
                    var clock = Stopwatch.StartNew();
                    string text = await mt.TranslateAsync(new TranslationRequest { Text = s[2], SourceLanguage = s[1] }, Go);
                    Write(o, ("sentence", s[0]), ("language", s[1]), ("ms", clock.ElapsedMilliseconds), ("text", text));
                }
                Memory(o, model);
            }
        }

        /// The clips one after the other at the speed of speech, as a video would play them, with 1.5 s between them. Measures from the
        /// end of what was said to its text and its translation: what somebody in front of the screen waits.
        static async Task Live(LocalModel speech, LocalModel translation, string clips, Language target, string result)
        {
            var sound = new List<byte>();
            foreach (var c in Rows(clips))
            {
                foreach (float x in Read(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(clips)), c[0])))
                    sound.AddRange(BitConverter.GetBytes((short)(x * 32767)));
                sound.AddRange(new byte[48000]);
            }
            var wave = new MemoryStream();
            using (var w = new WaveFileWriter(new NAudio.Utils.IgnoreDisposeStream(wave), new WaveFormat(16000, 16, 1)))
                w.Write(sound.ToArray(), 0, sound.Count);

            var asr = new LocalRecognizer(speech);
            var mt = new LocalTranslator(translation, target);
            await asr.PrepareAsync(Go);
            await mt.PrepareAsync(Go);
            using (var o = new StreamWriter(result))
            using (
                var engine = new CaptionEngine(
                    new WaveFileSource(() => new MemoryStream(wave.ToArray())),
                    asr,
                    mt,
                    new EngineOptions { TargetLanguage = target.Code },
                    null,
                    Console.Error.WriteLine
                )
                {
                    Translate = true,
                }
            )
            {
                var ended = new Dictionary<int, DateTime>();
                engine.Event += e =>
                {
                    lock (ended)
                    {
                        if (e.Kind == CaptionEventKind.Final && e.Text.Length > 0)
                        {
                            ended[e.Id] = e.Ended.Value;
                            Write(o, ("kind", "text"), ("id", e.Id), ("ms", Since(e.Ended.Value)), ("text", e.Text));
                        }
                        else if (e.Kind == CaptionEventKind.Translation && !e.Same)
                            Write(o, ("kind", "translation"), ("id", e.Ids.Last()), ("ms", Since(ended[e.Ids.Last()])), ("text", e.Text));
                        else if (e.Kind == CaptionEventKind.Error || e.Kind == CaptionEventKind.Notice)
                            Write(o, ("kind", "notice"), ("code", e.Code));
                    }
                };
                engine.Start();
                await Task.Delay(TimeSpan.FromSeconds(sound.Count / 32000.0 + 15));
                engine.Stop();
                lock (ended)
                {
                    Memory(o, speech);
                    Memory(o, translation);
                }
            }
        }

        static long Since(DateTime t) => (long)(DateTime.Now - t).TotalMilliseconds;

        /// Of the program that runs the model. On a graphics card this is only the part outside its own memory.
        static void Memory(TextWriter o, LocalModel m)
        {
            using (var p = Process.GetProcessById(m.ProcessId))
                Write(o, ("model", m.Model.Id), ("device", m.Device), ("memory_mb", p.PeakWorkingSet64 >> 20));
        }

        static void Write(TextWriter o, params (string Name, object Value)[] values)
        {
            o.WriteLine(Json.Write(values.ToDictionary(v => v.Name, v => v.Value)));
            o.Flush();
        }
    }
}
