using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Platform;
using DeskCaption.Speech;

namespace DeskCaption.Models
{
    public enum JobState
    {
        Waiting,
        Downloading,
        Retrying,
        Verifying,
        Unpacking,
        Paused,
        Failed,
        Ready,
    }

    /// One line of the download screen: a model together with the program that runs it.
    public sealed class DownloadJob
    {
        public string Id;
        public Package Model;
        public List<Package> Packages;
        public JobState State;
        public long Done,
            Total;

        /// Bytes per second over the last seconds, 0 = not known yet.
        public double Speed;
        public string ErrorCode,
            Detail;
        public double SecondsLeft => Speed > 0 ? (Total - Done) / Speed : -1;
        public int Percent => Total == 0 ? 100 : (int)Math.Min(100, 100 * Done / Total);
    }

    /// Downloads the chosen models one after the other in the background, speech first. Belongs to the app, not to a window: the
    /// translation model keeps coming while captions already run.
    public sealed class DownloadQueue : IDisposable
    {
        readonly Store store;
        readonly Catalog catalog;
        readonly bool arm64;
        readonly Action<string> log;
        readonly object gate = new object();
        readonly List<DownloadJob> jobs = new List<DownloadJob>();
        CancellationTokenSource cts;
        Task worker = Task.CompletedTask;
        readonly Queue<(double At, long Bytes)> recent = new Queue<(double, long)>();
        readonly Stopwatch clock = Stopwatch.StartNew();

        /// Something about a job changed. Raised on background threads, at most a few times a second per job.
        public event Action<DownloadJob> Changed;

        public DownloadQueue(Store store, Catalog catalog, bool arm64, Action<string> log = null)
        {
            this.store = store;
            this.catalog = catalog;
            this.arm64 = arm64;
            this.log = log ?? (_ => { });
        }

        public Store Store => store;
        public IReadOnlyList<DownloadJob> Jobs
        {
            get
            {
                lock (gate)
                    return jobs.ToArray();
            }
        }

        public DownloadJob JobFor(string model)
        {
            lock (gate)
                return jobs.FirstOrDefault(j => j.Model.Id == model);
        }

        public bool Busy
        {
            get
            {
                lock (gate)
                    return cts != null;
            }
        }

        /// After Pause: until the last worker has let go of its file, normally milliseconds.
        public void WaitIdle()
        {
            Task last;
            lock (gate)
                last = worker;
            Task.WaitAny(new[] { last }, 5000);
        }

        /// Adds a model unless it is there or on its way. Speech models go to the front.
        public DownloadJob Add(Package model)
        {
            lock (gate)
            {
                var j = jobs.FirstOrDefault(x => x.Model.Id == model.Id);
                if (j != null && j.State != JobState.Ready)
                    return j;
                if (j != null)
                    jobs.Remove(j);
                var packages = new List<Package> { catalog.EngineFor(model, arm64), model };
                j = new DownloadJob
                {
                    Id = model.Kind == PackageKind.Speech ? "speech" : "translation",
                    Model = model,
                    Packages = packages,
                    Total = packages.Sum(p => p.Size),
                };
                j.Done = packages.Sum(p => p.Size - store.Remaining(p));
                j.State = packages.All(store.Installed) ? JobState.Ready : JobState.Waiting;
                if (model.Kind == PackageKind.Speech)
                    jobs.Insert(0, j);
                else
                    jobs.Add(j);
                SpeechFirst();
                return j;
            }
        }

        /// Takes a model off the list. If it is the one being downloaded, the next one starts. Its files are free afterwards, so
        /// that they can be deleted.
        public void Remove(string model)
        {
            DownloadJob j;
            Task last;
            lock (gate)
            {
                j = jobs.FirstOrDefault(x => x.Model.Id == model);
                if (j == null)
                    return;
                jobs.Remove(j);
                if (!Running(j) && j.State != JobState.Paused)
                    return;
                last = worker;
                if (Running(j))
                    Interrupt(j, JobState.Paused);
            }
            Task.WaitAny(new[] { last }, 2000); // until it has closed the file, a matter of milliseconds
            Changed?.Invoke(j);
        }

        /// Downloads what waits, was paused or has failed.
        public void Start()
        {
            lock (gate)
            {
                foreach (var j in jobs.Where(j => j.State == JobState.Paused || j.State == JobState.Failed))
                {
                    j.State = JobState.Waiting;
                    j.ErrorCode = j.Detail = null;
                }
                if (cts == null)
                    Run();
                else
                    SpeechFirst();
            }
        }

        /// Keeps what is there; Start continues.
        public void Pause()
        {
            List<DownloadJob> stopped;
            lock (gate)
            {
                cts?.Cancel();
                cts = null;
                stopped = jobs.Where(j => j.State != JobState.Ready && j.State != JobState.Failed).ToList();
                foreach (var j in stopped)
                {
                    j.State = JobState.Paused;
                    j.Speed = 0;
                }
            }
            foreach (var j in stopped)
                Changed?.Invoke(j);
        }

        // ---------------- the caller holds the gate ----------------

        bool Running(DownloadJob j) =>
            cts != null
            && (
                j.State == JobState.Downloading
                || j.State == JobState.Retrying
                || j.State == JobState.Verifying
                || j.State == JobState.Unpacking
            );

        /// There are no captions without a speech model, so it does not wait for gigabytes of translation model. Those go on
        /// afterwards where they stopped.
        void SpeechFirst()
        {
            var j = jobs.FirstOrDefault(Running);
            if (
                j?.Model.Kind == PackageKind.Translation
                && jobs.Any(x => x.Model.Kind == PackageKind.Speech && x.State == JobState.Waiting)
            )
                Interrupt(j, JobState.Waiting);
        }

        /// Goes on with the first job that waits.
        void Interrupt(DownloadJob j, JobState state)
        {
            cts.Cancel();
            j.State = state;
            j.Speed = 0;
            Run();
        }

        void Run()
        {
            cts = new CancellationTokenSource();
            var ct = cts.Token;
            worker = worker.ContinueWith(_ => RunAsync(ct), TaskScheduler.Default).Unwrap(); // after a stopped one has let go of its file
        }

        // ---------------- the worker ----------------

        async Task RunAsync(CancellationToken ct)
        {
            while (true)
            {
                DownloadJob j;
                lock (gate)
                {
                    if (ct.IsCancellationRequested)
                        return; // asked here, or it could take a job from the worker that follows it
                    j = jobs.FirstOrDefault(x => x.State == JobState.Waiting);
                    if (j == null)
                    {
                        cts = null;
                        return;
                    }
                    j.State = JobState.Downloading;
                    recent.Clear();
                }
                await RunAsync(j, ct).ConfigureAwait(false);
                if (!ct.IsCancellationRequested)
                    Changed?.Invoke(j);
            }
        }

        async Task RunAsync(DownloadJob j, CancellationToken ct)
        {
            try
            {
                store.CheckTarget(j.Packages);
                foreach (var p in j.Packages)
                {
                    // an update may bring a new program for a model that is there
                    long others = j.Packages.Where(x => x != p).Sum(x => x.Size - store.Remaining(x));
                    await store.InstallAsync(p, new Inline(x => Report(j, x, others, ct)), ct).ConfigureAwait(false);
                }
                lock (gate)
                {
                    if (ct.IsCancellationRequested)
                        return;
                    j.State = JobState.Ready;
                    j.Done = j.Total;
                    j.Speed = 0;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                var s = e as ServiceException;
                log($"download of {j.Model.Id} stopped: {(s != null ? s.Code + " " + s.Message : e.ToString())}");
                lock (gate)
                {
                    if (ct.IsCancellationRequested)
                        return;
                    j.State = JobState.Failed;
                    j.ErrorCode = s?.Code ?? CodeOf(e);
                    j.Detail = e.Message;
                    j.Speed = 0;
                }
            }
        }

        internal static string CodeOf(Exception e)
        {
            int windows = e.HResult & 0xFFFF;
            if (e is System.IO.FileNotFoundException || e is System.IO.IOException && (windows == 225 || windows == 226))
                return Engine.ErrorCodes.RuntimeRemoved; // a virus scanner took it
            return e is UnauthorizedAccessException ? Engine.ErrorCodes.FolderNotWritable : null; // else the message says it
        }

        void Report(DownloadJob j, InstallProgress x, long others, CancellationToken ct)
        {
            lock (gate)
            {
                if (ct.IsCancellationRequested)
                    return;
                j.State =
                    x.Unpacking ? JobState.Unpacking
                    : x.State == DownloadState.Retrying ? JobState.Retrying
                    : x.State == DownloadState.Verifying ? JobState.Verifying
                    : JobState.Downloading;
                j.Done = Math.Min(j.Total, others + x.Done);
                double now = clock.Elapsed.TotalSeconds;
                if (recent.Count > 0 && j.Done < recent.Last().Bytes)
                    recent.Clear(); // started over
                recent.Enqueue((now, j.Done));
                while (recent.Count > 2 && now - recent.Peek().At > 8)
                    recent.Dequeue();
                double span = now - recent.Peek().At;
                j.Speed =
                    j.State == JobState.Downloading && span > 1.5 ? (j.Done - recent.Peek().Bytes) / span
                    : j.State == JobState.Downloading ? j.Speed
                    : 0;
            }
            Changed?.Invoke(j);
        }

        sealed class Inline : IProgress<InstallProgress>
        {
            readonly Action<InstallProgress> a;

            public Inline(Action<InstallProgress> a)
            {
                this.a = a;
            }

            public void Report(InstallProgress v) => a(v);
        }

        public void Dispose()
        {
            lock (gate)
            {
                cts?.Cancel();
                cts = null;
            }
        }
    }
}
