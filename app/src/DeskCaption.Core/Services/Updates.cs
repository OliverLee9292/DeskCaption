using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Config;
using DeskCaption.Engine;
using DeskCaption.Models;
using DeskCaption.Net;
using DeskCaption.Speech;

namespace DeskCaption.Services
{
    public sealed class Update
    {
        public Version Version;
        public string Url,
            Sha256;

        /// 0 = not known.
        public long Size;
    }

    /// Looks for a newer version: at the team server for team PCs, else at the project's GitHub releases. The file is accepted
    /// only with the SHA-256 that came with the version number over a verified connection.
    public static class Updates
    {
        const long Largest = 200L << 20;
        static readonly HttpClient Http = Create();

        static HttpClient Create()
        {
            Tls.Init();
            var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 1 << 20 };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("DeskCaption");
            return c;
        }

        /// Where the check goes; "" = nowhere (a private build without a repository).
        public static string Source(Settings s, string repository) =>
            s.Mode == AppMode.Team && s.Team != null ? s.Team.Host
            : string.IsNullOrEmpty(repository) ? ""
            : "github.com";

        internal static Func<string, string> GitHub = repository => $"https://api.github.com/repos/{repository}/releases/latest";

        /// Null when there is nothing newer or it cannot be told. <paramref name="file"/> is the one to take from a release.
        public static async Task<Update> CheckAsync(
            Settings s,
            string repository,
            string file,
            Version current,
            Action<string> log,
            CancellationToken ct
        )
        {
            try
            {
                Update u;
                if (s.Mode == AppMode.Team && s.Team != null)
                {
                    Tls.Pin(s.Team.Host, s.Team.Port, s.Team.CertSha256);
                    var d = Json.Object(await Get(s.Team.BaseUrl + "/app/version", ct).ConfigureAwait(false));
                    u = new Update
                    {
                        Version = Parse(d.Str("version")),
                        Sha256 = d.Str("sha256", ""),
                        Size = (long)d.Num("size"),
                        Url = s.Team.BaseUrl + "/app/download",
                    };
                }
                else
                {
                    if (string.IsNullOrEmpty(repository))
                        return null;
                    u = FromGitHub(await Get(GitHub(repository), ct).ConfigureAwait(false), file);
                }
                if (u?.Version == null || u.Version <= current)
                    return null;
                if (!Regex.IsMatch(u.Sha256 ?? "", "^[0-9a-fA-F]{64}$"))
                {
                    log($"update {u.Version} has no SHA-256, ignored");
                    return null;
                }
                return u;
            }
            catch (Exception e)
                when (e is HttpRequestException
                    || e is OperationCanceledException
                    || e is FormatException
                    || e is ArgumentException
                    || e is InvalidOperationException
                    || e is IOException
                )
            {
                log("update check: " + e.GetBaseException().Message);
                return null;
            }
        }

        internal static Update FromGitHub(string json, string file)
        {
            var d = Json.Object(json);
            if (d.Bool("draft") || d.Bool("prerelease"))
                return null;
            var a = d.List("assets")
                .OfType<System.Collections.Generic.Dictionary<string, object>>()
                .FirstOrDefault(x => x.Str("name") == file);
            string digest = a?.Str("digest", "") ?? "";
            if (a == null || !digest.StartsWith("sha256:", StringComparison.Ordinal))
                return null;
            return new Update
            {
                Version = Parse(d.Str("tag_name")),
                Url = a.Str("browser_download_url"),
                Sha256 = digest.Substring(7),
                Size = (long)a.Num("size"),
            };
        }

        internal static Version Parse(string s) =>
            Version.TryParse((s ?? "").TrimStart('v', 'V'), out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;

        static async Task<string> Get(string url, CancellationToken ct)
        {
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                limit.CancelAfter(TimeSpan.FromSeconds(15));
                using (var r = await Http.GetAsync(url, limit.Token).ConfigureAwait(false))
                {
                    r.EnsureSuccessStatusCode();
                    return await r.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
            }
        }

        /// Downloads to <paramref name="path"/> and checks the hash. Throws ServiceException.
        public static async Task DownloadAsync(Update u, string path, Action<int> percent, CancellationToken ct)
        {
            if (u.Url?.StartsWith("https://", StringComparison.Ordinal) != true)
                throw new ServiceException(ErrorCodes.DownloadBlocked, "not a secure address");
            try
            {
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    limit.CancelAfter(TimeSpan.FromMinutes(10));
                    using (var r = await Http.GetAsync(u.Url, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false))
                    {
                        r.EnsureSuccessStatusCode();
                        long size = u.Size > 0 ? u.Size : r.Content.Headers.ContentLength ?? 0,
                            done = 0;
                        using (limit.Token.Register(r.Dispose))
                        using (var from = await r.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var to = File.Create(path))
                        {
                            var b = new byte[1 << 16];
                            int n;
                            while ((n = await from.ReadAsync(b, 0, b.Length, limit.Token).ConfigureAwait(false)) > 0)
                            {
                                if ((done += n) > Largest)
                                    throw new ServiceException(ErrorCodes.DownloadBlocked, "too large");
                                to.Write(b, 0, n);
                                if (size > 0)
                                    percent?.Invoke((int)Math.Min(100, 100 * done / size));
                            }
                        }
                    }
                }
                using (var f = File.OpenRead(path))
                    if (!string.Equals(Downloader.Hash(f, ct), u.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new ServiceException(ErrorCodes.DownloadDamaged, "the update does not match its SHA-256");
            }
            catch (Exception e)
                when (e is HttpRequestException || e is IOException || e is OperationCanceledException || e is ObjectDisposedException)
            {
                ct.ThrowIfCancellationRequested(); // a read that was cancelled ends with any of these
                throw new ServiceException(ErrorCodes.Offline, e.GetBaseException().Message, inner: e);
            }
        }
    }
}
