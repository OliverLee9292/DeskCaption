using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Engine;
using DeskCaption.Net;
using DeskCaption.Platform;
using DeskCaption.Speech;

namespace DeskCaption.Models
{
    public enum DownloadState
    {
        Starting,
        Downloading,
        Retrying,
        Verifying,
    }

    public sealed class DownloadProgress
    {
        public ModelFile File;
        public DownloadState State;
        public long Done;
    }

    /// Fetches one pinned file: continues where it stopped, survives dropped connections and sleep, tries the next source
    /// when one is blocked, and accepts the result only with the right size and SHA-256. One connection: parallel parts
    /// break behind proxies that ignore ranges, and offices share one address.
    public sealed class Downloader
    {
        public TimeSpan StallTimeout = TimeSpan.FromSeconds(45),
            ConnectTimeout = TimeSpan.FromSeconds(30);
        public int TriesPerSource = 8;

        /// Seconds to wait before each new try; shortened in tests.
        public double[] Backoff = { 1, 2, 4, 8, 16, 30 };
        internal Func<string, bool> AllowUrl = u => u.StartsWith("https://", StringComparison.Ordinal);
        readonly Action<string> log;
        readonly Random random = new Random();
        static readonly HttpClient Http = Create();

        public Downloader(Action<string> log = null)
        {
            this.log = log ?? (_ => { });
        }

        static HttpClient Create()
        {
            Tls.Init();
            // no automatic decompression: the bytes must be the file's own
            var h = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.None,
                UseCookies = false,
            };

            var c = new HttpClient(h) { Timeout = Timeout.InfiniteTimeSpan };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("DeskCaption");
            return c;
        }

        sealed class SourceFailed : Exception
        {
            public ServiceException Reason;

            public SourceFailed(string code, string why)
                : base(why)
            {
                Reason = new ServiceException(code, why);
            }
        }

        /// Returns when <paramref name="path"/> is complete and verified. The partial file stays when it fails or is cancelled.
        public async Task FetchAsync(ModelFile f, string path, IProgress<DownloadProgress> progress, CancellationToken ct)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string part = path + ".part";
            void Report(DownloadState s, long done) =>
                progress?.Report(
                    new DownloadProgress
                    {
                        File = f,
                        State = s,
                        Done = done,
                    }
                );
            ServiceException last = null;
            FileStream file = null;
            try
            {
                try
                {
                    file = new FileStream(part, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 1 << 16);
                }
                catch (UnauthorizedAccessException e)
                {
                    throw new ServiceException(ErrorCodes.FolderNotWritable, e.Message, inner: e);
                }
                catch (IOException e) when (Sharing(e))
                {
                    throw new ServiceException(ErrorCodes.DownloadBusy, "another copy of the app is downloading this file", inner: e);
                }
                if (file.Length > f.Size)
                    file.SetLength(0);
                file.Seek(0, SeekOrigin.End);
                Report(DownloadState.Starting, file.Length);
                bool damagedOnce = false;
                for (int s = 0; s < f.Urls.Length; s++)
                {
                    try
                    {
                        await FromSource(f, f.Urls[s], file, Report, ct).ConfigureAwait(false);
                    }
                    catch (SourceFailed e)
                    {
                        log($"download {f.Name} from {Host(f.Urls[s])}: {e.Message}");
                        if (last == null || last.Code == ErrorCodes.Offline || e.Reason.Code != ErrorCodes.Offline)
                            last = e.Reason;
                        continue;
                    }
                    Report(DownloadState.Verifying, file.Length);
                    file.Flush(true);
                    if (await Task.Run(() => Hash(file, ct), ct).ConfigureAwait(false) == f.Sha256.ToLowerInvariant())
                    {
                        file.Dispose();
                        file = null;
                        await Rename(part, path, ct).ConfigureAwait(false);
                        log($"download {f.Name}: complete, {f.Size:N0} bytes verified");
                        return;
                    }
                    log($"download {f.Name} from {Host(f.Urls[s])}: wrong SHA-256, discarded");
                    file.SetLength(0);
                    last = new ServiceException(ErrorCodes.DownloadDamaged, $"{f.Name} from {Host(f.Urls[s])} does not match its SHA-256");
                    if (!damagedOnce && s == f.Urls.Length - 1)
                    {
                        damagedOnce = true;
                        s = -1;
                    } // a cut resumed file: once more from the start
                }
                throw last ?? new ServiceException(ErrorCodes.DownloadBlocked, "no source for " + f.Name);
            }
            catch (IOException e) when (DiskFull(e))
            {
                throw new ServiceException(ErrorCodes.DiskFull, e.Message, inner: e);
            }
            finally
            {
                try
                {
                    file?.Dispose();
                }
                catch (IOException) { }
            } // writes what is left once more; the reason is known already
        }

        async Task FromSource(ModelFile f, string url, FileStream file, Action<DownloadState, long> report, CancellationToken ct)
        {
            int failures = 0;
            string why = "";
            string code = ErrorCodes.Offline;
            while (file.Length < f.Size)
            {
                ct.ThrowIfCancellationRequested();
                long before = file.Length;
                TimeSpan? wait = null;
                try
                {
                    await Once(f, url, file, report, ct).ConfigureAwait(false);
                    if (file.Length >= f.Size)
                        return;
                    why = "the connection ended early";
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    why = "no data for " + StallTimeout.TotalSeconds.ToString("F0") + " s";
                }
                catch (TryAgain e)
                {
                    why = e.Message;
                    wait = e.Wait;
                    code = e.Code;
                }
                catch (HttpRequestException e)
                {
                    var w = e.GetBaseException() as WebException;
                    if (
                        w?.Status == WebExceptionStatus.TrustFailure
                        || w?.Status == WebExceptionStatus.SecureChannelFailure
                        || e.GetBaseException() is System.Security.Authentication.AuthenticationException
                    )
                        throw new SourceFailed(ErrorCodes.TlsBlocked, e.GetBaseException().Message);
                    if ((w?.Response as HttpWebResponse)?.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
                        throw new SourceFailed(ErrorCodes.ProxyLogin, "the proxy asks for a sign-in");
                    why = e.GetBaseException().Message;
                }
                catch (IOException e) when (!DiskFull(e))
                {
                    why = e.GetBaseException().Message;
                }
                catch (WebException e)
                {
                    why = e.Message;
                }
                ct.ThrowIfCancellationRequested();
                failures = file.Length > before ? 1 : failures + 1;
                if (failures >= TriesPerSource)
                    throw new SourceFailed(code, why);
                double s = Backoff[Math.Min(failures - 1, Backoff.Length - 1)];
                lock (random)
#pragma warning disable CA5394 // spreads the tries of many PCs; not a secret
                    s *= 0.75 + random.NextDouble() / 2;
#pragma warning restore CA5394
                if (wait.HasValue)
                    s = Math.Max(s, wait.Value.TotalSeconds);
                log($"download {f.Name}: {why}; {file.Length:N0} of {f.Size:N0} bytes kept, trying again in {s:F0} s");
                report(DownloadState.Retrying, file.Length);
                await Task.Delay(TimeSpan.FromSeconds(s), ct).ConfigureAwait(false);
            }
        }

        sealed class TryAgain : Exception
        {
            public TimeSpan? Wait;
            public string Code;

            public TryAgain(string why, string code = null, TimeSpan? wait = null)
                : base(why)
            {
                Wait = wait;
                Code = code ?? ErrorCodes.ServiceDown;
            }
        }

        /// One request, appended to the file as far as it goes.
        async Task Once(ModelFile f, string url, FileStream file, Action<DownloadState, long> report, CancellationToken ct)
        {
            using (var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct)) // cancelled when nothing arrives for a while
            using (var response = await Open(url, file.Length, quiet, ct).ConfigureAwait(false))
            {
                int status = (int)response.StatusCode;
                if (status == 416)
                {
                    file.SetLength(0);
                    throw new TryAgain("the server refused to continue");
                }
                if (status == 407)
                    throw new SourceFailed(ErrorCodes.ProxyLogin, "the proxy asks for a sign-in");
                if (status == 429)
                    throw new TryAgain("too many requests", ErrorCodes.RateLimited, RateLimitWait(response.Headers));
                if (status == 408 || status >= 500)
                    throw new TryAgain("HTTP " + status);
                if (status != 200 && status != 206)
                    throw new SourceFailed(ErrorCodes.DownloadBlocked, "HTTP " + status);
                var h = response.Content.Headers;
                if (h.ContentType?.MediaType == "text/html")
                    throw new SourceFailed(ErrorCodes.DownloadBlocked, "a web page instead of the file");
                if (status == 206)
                {
                    var range = h.ContentRange;
                    if (range?.From != file.Length || (range.Length.HasValue && range.Length != f.Size))
                    {
                        file.SetLength(0);
                        throw new TryAgain("the server continued at the wrong place");
                    }
                }
                else
                {
                    if (h.ContentLength.HasValue && h.ContentLength != f.Size)
                        throw new SourceFailed(ErrorCodes.DownloadBlocked, $"{h.ContentLength:N0} bytes offered, {f.Size:N0} expected");
                    if (file.Length > 0)
                    {
                        file.SetLength(0);
                        report(DownloadState.Downloading, 0);
                    } // the server ignored the range: its answer starts at zero
                }
                using (quiet.Token.Register(response.Dispose)) // the only way to end a hanging read on .NET Framework
                using (var body = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                {
                    var buffer = new byte[1 << 17];
                    var clock = Stopwatch.StartNew();
                    while (true)
                    {
                        quiet.CancelAfter(StallTimeout);
                        int n;
                        try
                        {
                            n = await body.ReadAsync(buffer, 0, buffer.Length, quiet.Token).ConfigureAwait(false);
                        }
                        catch (Exception) when (quiet.IsCancellationRequested)
                        {
                            throw new OperationCanceledException();
                        }
                        if (n == 0)
                            break;
                        if (file.Length + n > f.Size)
                        {
                            file.SetLength(0);
                            throw new SourceFailed(ErrorCodes.DownloadBlocked, "more bytes than the file has");
                        }
                        await file.WriteAsync(buffer, 0, n, ct).ConfigureAwait(false);
                        if (clock.ElapsedMilliseconds < 200)
                            continue;
                        clock.Restart();
                        report(DownloadState.Downloading, file.Length);
                    }
                }
                report(DownloadState.Downloading, file.Length);
            }
        }

        async Task<HttpResponseMessage> Open(string url, long have, CancellationTokenSource quiet, CancellationToken ct)
        {
            // Redirects are followed here, not by the framework: the range is kept, nothing but https is accepted, and a resume
            // always starts from the pinned address because the storage addresses expire within the hour.
            for (int hop = 0; hop < 8; hop++)
            {
                if (!AllowUrl(url))
                    throw new SourceFailed(ErrorCodes.DownloadBlocked, "not a secure address");
                var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (have > 0)
                    request.Headers.Range = new RangeHeaderValue(have, null);
                quiet.CancelAfter(ConnectTimeout);
                var r = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, quiet.Token).ConfigureAwait(false);
                int s = (int)r.StatusCode;
                if (s < 300 || s >= 400)
                    return r;
                var to = r.Headers.Location;
                r.Dispose();
                if (to == null)
                    throw new SourceFailed(ErrorCodes.DownloadBlocked, "HTTP " + s + " without an address");
                url = (to.IsAbsoluteUri ? to : new Uri(new Uri(url), to)).AbsoluteUri;
            }
            throw new SourceFailed(ErrorCodes.DownloadBlocked, "too many redirects");
        }

        static TimeSpan? RateLimitWait(HttpResponseHeaders h)
        {
            double s = h.RetryAfter?.Delta?.TotalSeconds ?? 0;
            if (s <= 0 && h.TryGetValues("RateLimit", out var v)) // Hugging Face: "resolvers";r=0;t=120
            {
                var t = string.Join(";", v)
                    .Split(';')
                    .Select(x => x.Trim())
                    .FirstOrDefault(x => x.StartsWith("t=", StringComparison.Ordinal));
                if (t != null)
                    double.TryParse(t.Substring(2), NumberStyles.Float, CultureInfo.InvariantCulture, out s);
            }
            return s > 0 ? TimeSpan.FromSeconds(Math.Min(s, 300)) : (TimeSpan?)null;
        }

        static string Hash(FileStream f, CancellationToken ct)
        {
            f.Seek(0, SeekOrigin.Begin);
            return Hash((Stream)f, ct);
        }

        public static string Hash(Stream s, CancellationToken ct)
        {
            using (var sha = SHA256.Create())
            {
                var b = new byte[1 << 20];
                int n;
                while ((n = s.Read(b, 0, b.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    sha.TransformBlock(b, 0, n, null, 0);
                }
                sha.TransformFinalBlock(b, 0, 0);
                return string.Concat(sha.Hash.Select(x => x.ToString("x2")));
            }
        }

        /// Virus scanners hold new files open for a moment.
        internal static async Task Rename(string from, string to, CancellationToken ct)
        {
            for (int i = 0; ; i++)
            {
                try
                {
                    if (File.Exists(to))
                        File.Delete(to);
                    File.Move(from, to);
                    return;
                }
                catch (Exception e) when ((e is IOException || e is UnauthorizedAccessException) && i < 20 && File.Exists(from))
                {
                    await Task.Delay(500, ct).ConfigureAwait(false);
                }
            }
        }

        static string Host(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "?";

        static bool Sharing(IOException e) => (e.HResult & 0xFFFF) == 32 || (e.HResult & 0xFFFF) == 33;

        internal static bool DiskFull(IOException e) => (e.HResult & 0xFFFF) == 112 || (e.HResult & 0xFFFF) == 39;
    }
}
