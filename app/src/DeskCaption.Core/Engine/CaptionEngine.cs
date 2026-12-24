using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Audio;
using DeskCaption.Speech;
using DeskCaption.Translation;

namespace DeskCaption.Engine
{
    public sealed class EngineOptions
    {
        public SegmenterOptions Segmenter = new SegmenterOptions();

        /// Whisper code of the language being spoken, or null to detect it for every sentence.
        public string SpokenLanguage;

        /// Whisper code of the language to translate into; speech already in it is shown as is.
        public string TargetLanguage = "ko";

        /// A sentence without final punctuation is translated again together with the next one within this time.
        public double MergeWindowSec = 4;

        /// Translations in flight at once (1 for a local model).
        public int ParallelTranslations = 1;

        /// Finished speech waiting for recognition: above this the live line is switched off until the PC catches up...
        public double BusyBacklogSec = 6;

        /// ...and above this the oldest sentences are skipped, with a notice, so captions stay near what is being said.
        public double MaxBacklogSec = 45;
    }

    /// Captions on this PC without a server: sound -> sentences -> recognition -> translation. Follows the same rules as
    /// server/deskcaption_server (sentence breaks, language switching, re-translating merged sentences), for one user.
    ///
    /// Threads: the audio source calls OnFrame; one thread runs speech detection; one task recognizes, finished sentences
    /// before the live line; translations run beside it.
    public sealed class CaptionEngine : ICaptionSource
    {
        public event Action<CaptionEvent> Event;
        public event Action<SourceState> StateChanged;

        readonly IAudioSource audio;
        readonly ISpeechRecognizer asr;
        readonly ITranslator translator; // null: no translation configured
        readonly EngineOptions opt;
        readonly Func<IVoiceDetector> newDetector;
        readonly Action<string> log;

        sealed class Run // everything that belongs to one Start..Stop
        {
            public readonly CancellationTokenSource Cts = new CancellationTokenSource();
            public readonly DateTime Began = DateTime.Now;

            // 60 s
            public readonly BlockingCollection<short[]> Frames = new BlockingCollection<short[]>(new ConcurrentQueue<short[]>(), 600);
            public readonly SemaphoreSlim Work = new SemaphoreSlim(0);
            public readonly object Gate = new object();
            public readonly LinkedList<Utterance> Finals = new LinkedList<Utterance>();
            public Utterance Interim; // only the newest one is worth recognizing
            public int Speaking; // id of the sentence in progress, 0 = none
            public bool InterimsPaused;
            public bool InterimsOff; // the service asked us to slow down
            public DateTime NextInterim; // a slow PC gets the live line less often
            public string Refused; // why the recognizer does not answer at the moment, null = it does (recognizer task only)
            public CancellationTokenSource Live; // the live line being recognized; a finished sentence does not wait for it
        }

        Run run;
        volatile bool translate;
        int idBase; // sentence numbers keep rising across pause and resume

        // recognition state (recognizer task only)
        string language;
        int languageSure;
        int refusals; // sentences in a row that the recognizer refused; after three it is not about the sentence

        // translation state (under translationLock)
        readonly object translationLock = new object();
        List<(int Id, string Text, string Spoken, DateTime Ended)> pending = new List<(int, string, string, DateTime)>();
        readonly List<string> context = new List<string>();
        int seq,
            waitingTranslations;
        readonly Dictionary<int, int> newestSeq = new Dictionary<int, int>(); // first sentence id -> its newest request
        const int MaxWaitingTranslations = 6; // a slow PC leaves older sentences untranslated rather than falling behind
        internal double RetryTranslationSec = 2; // tests do not want to wait
        readonly SemaphoreSlim translationSlots;

        public CaptionEngine(
            IAudioSource audio,
            ISpeechRecognizer asr,
            ITranslator translator,
            EngineOptions options = null,
            Func<IVoiceDetector> newDetector = null,
            Action<string> log = null
        )
        {
            this.audio = audio;
            this.asr = asr;
            this.translator = translator;
            opt = options ?? new EngineOptions();
            this.newDetector = newDetector ?? (() => new SileroVad());
            this.log = log ?? (_ => { });
            translationSlots = new SemaphoreSlim(Math.Max(1, opt.ParallelTranslations));
            audio.Frame += OnFrame;
        }

        public bool Translate
        {
            get => translate;
            set
            {
                if (translate == value)
                    return;
                translate = value;
                lock (translationLock)
                {
                    pending.Clear();
                    context.Clear();
                } // earlier sentences were not translated; start clean
                if (value && run != null)
                    PrepareTranslator(run);
            }
        }

        public void Start()
        {
            if (run != null)
                return;
            var r = run = new Run();
            StateChanged?.Invoke(SourceState.Starting);
            language = opt.SpokenLanguage;
            languageSure = refusals = 0;
            Task.Run(() => RecognizeLoop(r));
            new Thread(() => DetectLoop(r)) { IsBackground = true, Name = "speech detection" }.Start();
            if (translate)
                PrepareTranslator(r);
            audio.Start();
        }

        public void Stop()
        {
            var r = run;
            if (r == null)
                return;
            run = null;
            audio.Stop();
            r.Frames.CompleteAdding();
            r.Cts.Cancel();
            StateChanged?.Invoke(SourceState.Stopped);
        }

        public void Dispose()
        {
            Stop();
            audio.Frame -= OnFrame;
            audio.Dispose();
            asr.Dispose();
            translator?.Dispose();
        }

        void Emit(Run r, CaptionEvent e)
        {
            if (!r.Cts.IsCancellationRequested)
                Event?.Invoke(e);
        }

        // ---------------- sound -> sentences ----------------

        void OnFrame(short[] frame)
        {
            var r = run;
            if (r == null || r.Frames.IsAddingCompleted)
                return;
            try
            {
                r.Frames.TryAdd(frame);
            } // full only if detection stalls for a minute; dropping is all that is left then
            catch (InvalidOperationException) { } // stopping
        }

        void DetectLoop(Run r)
        {
            var seg = new Segmenter(newDetector(), opt.Segmenter);
            int offset = idBase;
            seg.Final += u =>
            {
                u.Id += offset;
                lock (r.Gate)
                {
                    r.Speaking = 0;
                    r.Interim = null;
                    r.Finals.AddLast(u);
                    r.Live?.Cancel();
                }
                idBase = u.Id;
                r.Work.Release();
            };
            seg.Interim += u =>
            {
                u.Id += offset;
                lock (r.Gate)
                {
                    r.Speaking = u.Id;
                    if (r.InterimsPaused || r.InterimsOff || DateTime.UtcNow < r.NextInterim)
                        return;
                    bool waiting = r.Interim != null;
                    r.Interim = u;
                    if (waiting)
                        return; // replaced one that was not started yet
                }
                r.Work.Release();
            };
            try
            {
                var x = new float[0];
                foreach (var frame in r.Frames.GetConsumingEnumerable(r.Cts.Token))
                {
                    if (x.Length < frame.Length)
                        x = new float[frame.Length];
                    for (int i = 0; i < frame.Length; i++)
                        x[i] = frame[i] / 32768f;
                    seg.Feed(x, frame.Length);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                log("speech detection failed: " + e);
                Emit(r, CaptionEvent.Error(ErrorCodes.ModelFailed, e.Message));
            }
        }

        // ---------------- recognition ----------------

        async Task RecognizeLoop(Run r)
        {
            var ct = r.Cts.Token;
            try
            {
                if (!await PrepareRecognizer(r))
                    return;
                StateChanged?.Invoke(SourceState.Listening);
                while (!ct.IsCancellationRequested)
                {
                    await r.Work.WaitAsync(ct);
                    Utterance u;
                    bool final;
                    lock (r.Gate)
                    {
                        SkipIfFarBehind(r);
                        final = r.Finals.Count > 0;
                        if (final)
                        {
                            u = r.Finals.First.Value;
                            r.Finals.RemoveFirst();
                        }
                        else
                        {
                            u = r.Interim;
                            r.Interim = null;
                        }
                    }
                    if (u == null)
                        continue; // an interim that a final replaced
                    if (!await Recognize(r, u, final))
                    {
                        StateChanged?.Invoke(SourceState.Failed);
                        return;
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                log("recognition stopped: " + e);
                Emit(r, CaptionEvent.Error(ErrorCodes.ModelFailed, e.Message));
                StateChanged?.Invoke(SourceState.Failed);
            }
            finally // nobody takes sound any more: do not collect it
            {
                r.Frames.CompleteAdding();
                lock (r.Gate)
                {
                    r.Finals.Clear();
                    r.Interim = null;
                }
            }
        }

        /// Loads the model or checks the service; keeps trying while the failure may pass (no network yet, service busy).
        async Task<bool> PrepareRecognizer(Run r)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (!asr.Ready)
                    {
                        StateChanged?.Invoke(SourceState.Loading);
                        Emit(r, CaptionEvent.Notice("loading", "speech"));
                        await asr.PrepareAsync(r.Cts.Token);
                        Emit(r, CaptionEvent.Notice("ready", "speech"));
                    }
                    return true;
                }
                catch (ServiceException e)
                {
                    log($"speech recognition not ready: {e.Code} {e.Message}");
                    Emit(r, CaptionEvent.Error(e.Code, e.Message));
                    if (!e.Transient)
                    {
                        StateChanged?.Invoke(SourceState.Failed);
                        return false;
                    }
                    StateChanged?.Invoke(SourceState.Reconnecting);
                    await Task.Delay(e.RetryAfter ?? TimeSpan.FromSeconds(Math.Min(30, 2 << Math.Min(attempt, 4))), r.Cts.Token);
                }
            }
        }

        static double Seconds(IEnumerable<Utterance> list) => list.Sum(u => u.Seconds);

        /// The PC is slower than the speech. First give up the live line, then the oldest sentences; the user is told.
        void SkipIfFarBehind(Run r) // under Gate
        {
            double backlog = Seconds(r.Finals.Skip(1)); // the first one is about to be recognized
            if (backlog > opt.BusyBacklogSec && !r.InterimsPaused)
            {
                r.InterimsPaused = true;
                r.Interim = null;
                log($"behind by {backlog:F0} s of speech: live line off");
                Emit(r, CaptionEvent.Notice("slow", "speech"));
            }
            else if (r.InterimsPaused && r.Finals.Count <= 1)
            {
                r.InterimsPaused = false;
            }
            if (backlog <= opt.MaxBacklogSec)
                return;
            int skipped = 0;
            while (r.Finals.Count > 1 && Seconds(r.Finals.Skip(1)) > opt.MaxBacklogSec / 2)
            {
                r.Finals.RemoveFirst();
                skipped++;
            }
            if (skipped == 0)
                return;
            log($"behind by {backlog:F0} s of speech: skipped {skipped} sentences");
            Emit(r, CaptionEvent.Notice("skipped", "speech"));
        }

        /// False when asking again cannot help until the user changes something (key rejected, model gone).
        async Task<bool> Recognize(Run r, Utterance u, bool final)
        {
            // Detect the language of every sentence of 2 s or more, so a switch (English -> Korean) is followed from the
            // next sentence. Very short ones ("Yes.") are unreliable to detect and reuse the confirmed language.
            bool detect = opt.SpokenLanguage == null && (languageSure < 2 || (final && u.Seconds >= 2));
            SpeechResult res;
            CancellationTokenSource live = null;
            if (!final)
            {
                live = CancellationTokenSource.CreateLinkedTokenSource(r.Cts.Token);
                lock (r.Gate)
                {
                    if (r.Finals.Count > 0)
                        return true;
                    r.Live = live;
                }
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                res = await asr.RecognizeAsync(u.Audio, detect ? null : language, final, live?.Token ?? r.Cts.Token);
            }
            catch (OperationCanceledException) when (!r.Cts.IsCancellationRequested)
            {
                return true;
            }
            catch (ServiceException e)
            {
                log($"recognition failed: {e.Code} {e.Message}");
                if (e.Code == ErrorCodes.RateLimited)
                    r.InterimsOff = true;
                if (!final)
                    return true; // the finished sentence will say so if it is still true
                if (r.Refused != e.Code)
                    Emit(r, CaptionEvent.Error(e.Code, e.Message)); // once, not at every attempt
                if (e.Transient)
                {
                    await Requeue(r, u, e);
                    return true;
                }
                r.Refused = null;
                return !IsPermanent(e.Code) && ++refusals < 3;
            }
            finally
            {
                lock (r.Gate)
                    r.Live = null;
                live?.Dispose();
            }
            if (r.Refused != null)
            {
                r.Refused = null;
                StateChanged?.Invoke(SourceState.Listening);
            }
            if (final)
                refusals = 0;
            // A local model finishes a live line it has started, even if a sentence ends meanwhile. So the live line may use
            // only part of the time: 0.3 s of work -> every second, 1 s -> every 2.5 s, more than 2 s -> one try in half a minute,
            // because the PC may have been busy with something else.
            else if (clock.Elapsed.TotalSeconds is double took && took > 0.4)
                lock (r.Gate)
                {
                    r.NextInterim = DateTime.UtcNow.AddSeconds(took > 2 ? 30 : 1.5 * took);
                    r.Interim = null; // one that came meanwhile would start at once
                    if (took > 2)
                        log($"live line pauses: it took {took:F1} s");
                }
            string text = TextRules.Clean(res.Text, u.Seconds, res.LikelySilence);
            if (!final)
            {
                bool still;
                lock (r.Gate)
                    still = r.Speaking == u.Id;
                if (still && text.Length > 0)
                    Emit(r, CaptionEvent.Interim(u.Id, text));
                return true;
            }
            if (detect && !string.IsNullOrEmpty(res.Language))
                FollowLanguage(res);
            // A recognizer that names no language: most likely it is the one before, unless its letters would have shown it. Then
            // nobody knows (null), and the sentence is translated.
            string spoken = opt.SpokenLanguage
                ?? (detect ? res.Language : null)
                ?? (detect && !TextRules.CanBe(language, text) ? null : language);
            var said = CaptionEvent.Final(u.Id, text, spoken);
            said.Began = r.Began.AddSeconds(u.Start);
            said.Ended = said.Began.Value.AddSeconds(u.Seconds - u.Pause);
            Emit(r, said);
            if (text.Length > 0 && translate)
                QueueTranslation(r, u.Id, text, spoken, said.Ended.Value);
            return true;
        }

        static bool IsPermanent(string code) =>
            code == ErrorCodes.KeyRejected
            || code == ErrorCodes.NoCredit
            || code == ErrorCodes.ModelNotFound
            || code == ErrorCodes.ModelMissing
            || code == ErrorCodes.RuntimeBlocked
            || code == ErrorCodes.NotAllowed
            || code == ErrorCodes.AddressWrong
            || code == ErrorCodes.TlsBlocked
            || code == ErrorCodes.ProxyLogin;

        async Task Requeue(Run r, Utterance u, ServiceException e)
        {
            if (r.Refused == null)
                StateChanged?.Invoke(SourceState.Reconnecting); // until something is recognized again
            r.Refused = e.Code;
            await Task.Delay(e.RetryAfter ?? TimeSpan.FromSeconds(2), r.Cts.Token);
            lock (r.Gate)
                r.Finals.AddFirst(u); // the backlog limit drops it if the service stays away
            r.Work.Release();
        }

        void FollowLanguage(SpeechResult res)
        {
            if (res.Language == language && res.LanguageProbability > 0.8)
                languageSure++;
            else if (res.LanguageProbability > 0.7)
            {
                language = res.Language;
                languageSure = 1;
            }
            else
                languageSure = 0;
        }

        // ---------------- translation ----------------

        void PrepareTranslator(Run r)
        {
            if (translator == null || translator.Ready)
                return;
            Task.Run(async () =>
            {
                CaptionEvent error = null;
                Emit(r, CaptionEvent.Notice("loading", "translation"));
                try
                {
                    await translator.PrepareAsync(r.Cts.Token);
                }
                catch (OperationCanceledException) { }
                catch (ServiceException e)
                {
                    log($"translation not ready: {e.Code} {e.Message}");
                    error = CaptionEvent.Error(e.Code, e.Message, "translation");
                }
                catch (Exception e)
                {
                    log("translation not ready: " + e);
                    error = CaptionEvent.Error(ErrorCodes.Translate, e.Message, "translation");
                }
                Emit(r, CaptionEvent.Notice("ready", "translation")); // loading is over, one way or the other
                if (error != null)
                    Emit(r, error);
            });
        }

        void QueueTranslation(Run r, int id, string text, string spoken, DateTime ended)
        {
            int[] ids;
            string joined,
                ctx;
            int mySeq;
            lock (translationLock)
            {
                // translate at once; an unfinished sentence is kept and translated again together with what follows, unless
                // that comes much later or in another language
                var parts = pending.All(p => (ended - p.Ended).TotalSeconds <= opt.MergeWindowSec && p.Spoken == spoken)
                    ? pending.ToList()
                    : new List<(int Id, string Text, string Spoken, DateTime Ended)>();
                parts.Add((id, text, spoken, ended));
                bool complete = TextRules.EndsSentence(text);
                pending = complete || parts.Count >= 3 ? new List<(int, string, string, DateTime)>() : parts;
                ids = parts.Select(p => p.Id).ToArray();
                joined = string.Join(" ", parts.Select(p => p.Text));
                ctx = string.Join(" ", context.Skip(Math.Max(0, context.Count - 2)));
                mySeq = ++seq;
                newestSeq[ids[0]] = mySeq;
                foreach (var old in newestSeq.Keys.Where(k => k < id - 50).ToList())
                    newestSeq.Remove(old);
                if (complete)
                {
                    context.Add(joined);
                    if (context.Count > 4)
                        context.RemoveAt(0);
                }
            }
            if (translator == null)
                return;
            if (spoken == opt.TargetLanguage)
            {
                Emit(r, CaptionEvent.Translation(ids, joined, true, mySeq));
                return;
            }
            Interlocked.Increment(ref waitingTranslations);
            Task.Run(async () =>
            {
                bool counted = true;
                void Started()
                {
                    if (counted)
                    {
                        counted = false;
                        Interlocked.Decrement(ref waitingTranslations);
                    }
                }
                try
                {
                    await translationSlots.WaitAsync(r.Cts.Token);
                    try
                    {
                        // replaced meanwhile by the merged sentence, or too far behind to catch up
                        bool Stale()
                        {
                            lock (translationLock)
                                return newestSeq.TryGetValue(ids[0], out var newest) && newest != mySeq;
                        }
                        bool behind = Volatile.Read(ref waitingTranslations) > MaxWaitingTranslations;
                        Started();
                        if (Stale())
                            return;
                        if (behind)
                        {
                            log("translation is behind: left one sentence untranslated");
                            Emit(r, CaptionEvent.Notice("skipped", "translation"));
                            return;
                        }
                        string t;
                        for (int attempt = 0; ; attempt++)
                            try
                            {
                                t = await translator.TranslateAsync(
                                    new TranslationRequest
                                    {
                                        Text = joined,
                                        Context = ctx,
                                        SourceLanguage = spoken,
                                    },
                                    r.Cts.Token
                                );
                                break;
                            }
                            catch (ServiceException e) when (e.Transient && attempt < 2)
                            {
                                log($"translation failed, trying again: {e.Code} {e.Message}");
                                await Task.Delay(
                                    TimeSpan.FromSeconds(Math.Min(10, e.RetryAfter?.TotalSeconds ?? RetryTranslationSec)),
                                    r.Cts.Token
                                );
                                if (Stale())
                                    return;
                            }
                        // recognizers that do not name the language: an unchanged text was in the target language already
                        bool same = spoken == null && string.Equals(t.Trim(), joined.Trim(), StringComparison.OrdinalIgnoreCase);
                        Emit(r, CaptionEvent.Translation(ids, t, same, mySeq));
                    }
                    finally
                    {
                        translationSlots.Release();
                    }
                }
                catch (OperationCanceledException) { }
                catch (ServiceException e)
                {
                    log($"translation failed: {e.Code} {e.Message}");
                    Emit(r, CaptionEvent.Error(e.Code, e.Message, "translation"));
                }
                catch (Exception e)
                {
                    log("translation failed: " + e);
                    Emit(r, CaptionEvent.Error(ErrorCodes.Translate, e.Message, "translation"));
                }
                finally
                {
                    Started();
                }
            });
        }
    }
}
