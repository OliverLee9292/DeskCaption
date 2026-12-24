using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Config;
using DeskCaption.Engine;
using DeskCaption.Net;
using DeskCaption.Platform;
using DeskCaption.Speech;

namespace DeskCaption.Services
{
    /// One provider account: sends requests and turns every way they can fail into a ServiceException the user interface
    /// can explain. Logs status, provider error code and duration; never keys, bodies, sound or text.
    public sealed class ApiClient
    {
        static readonly HttpClient Http = Create();
        public readonly Provider Provider;
        public string BaseUrl { get; internal set; }
        readonly string key;

        static HttpClient Create()
        {
            Tls.Init();
            ServicePointManager.Expect100Continue = false; // it would add a round trip to every request
            var h = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                UseCookies = false,
            };

            var c = new HttpClient(h) { Timeout = Timeout.InfiniteTimeSpan }; // every request has its own
            c.DefaultRequestHeaders.UserAgent.ParseAdd("DeskCaption");
            return c;
        }

        public ApiClient(ServiceChoice choice, string key)
        {
            Provider = Providers.Get(choice.Provider) ?? throw new ArgumentException("unknown provider " + choice.Provider);
            this.key = (key ?? "").Trim();
            BaseUrl = (string.IsNullOrWhiteSpace(choice.BaseUrl) ? Provider.BaseUrl : choice.BaseUrl).Trim().TrimEnd('/');
            if (
                Provider.Kind == ApiKind.DeepL
                && string.IsNullOrWhiteSpace(choice.BaseUrl)
                && this.key.EndsWith(":fx", StringComparison.Ordinal)
            )
                BaseUrl = "https://api-free.deepl.com";
        }

        /// A server this app started itself.
        internal ApiClient(Provider provider, string baseUrl, string key)
        {
            Provider = provider;
            BaseUrl = baseUrl;
            this.key = key;
        }

        public string Host => Uri.TryCreate(BaseUrl, UriKind.Absolute, out var u) ? u.Host : "";
        bool OnThisPc => Uri.TryCreate(BaseUrl, UriKind.Absolute, out var u) && u.IsLoopback;

        public Task<Dictionary<string, object>> GetAsync(string path, TimeSpan timeout, CancellationToken ct) =>
            SendAsync(HttpMethod.Get, path, null, timeout, ct);

        public Task<Dictionary<string, object>> PostJsonAsync(string path, object body, TimeSpan timeout, CancellationToken ct) =>
            SendAsync(HttpMethod.Post, path, JsonContent(body), timeout, ct);

        internal static HttpContent JsonContent(object body) => new StringContent(Json.Write(body), Encoding.UTF8, "application/json");

        public async Task<Dictionary<string, object>> SendAsync(
            HttpMethod method,
            string path,
            HttpContent content,
            TimeSpan timeout,
            CancellationToken ct
        )
        {
            string problem = Providers.AddressProblem(BaseUrl);
            if (problem != null)
                throw new ServiceException(problem, "address not usable");
            if (key.Length == 0 && Provider.Key == KeyUse.Required)
                throw new ServiceException(ErrorCodes.KeyRejected, "no key");
            if (key.Any(c => c < 33 || c > 126))
                throw new ServiceException(ErrorCodes.KeyRejected, "the key contains characters no key has");
            var clock = Stopwatch.StartNew();
            using (var request = new HttpRequestMessage(method, BaseUrl + path) { Content = content })
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                Authorize(request);
                limit.CancelAfter(timeout);
                try
                {
                    using (
                        var response = await Http.SendAsync(request, HttpCompletionOption.ResponseContentRead, limit.Token)
                            .ConfigureAwait(false)
                    )
                    {
                        string text = response.Content == null ? "" : await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var body = Parse(text);
                        // OpenRouter can answer 200 with an error inside
                        if (response.IsSuccessStatusCode && body != null && !(body.TryGetValue("error", out var inside) && inside != null))
                            return body;
                        var e = Classify((int)response.StatusCode, response.Headers, body, text);
                        Log.Write(
                            $"{Provider.Id} {method} {path}: {(int)response.StatusCode} {ErrorCode(body)} -> {e.Code} after {clock.ElapsedMilliseconds} ms"
                        );
                        throw e;
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    Log.Write($"{Provider.Id} {method} {path}: no answer in {timeout.TotalSeconds:F0} s");
                    throw new ServiceException(ErrorCodes.ServiceDown, $"no answer in {timeout.TotalSeconds:F0} s", transient: true);
                }
                catch (HttpRequestException e)
                {
                    ct.ThrowIfCancellationRequested();
                    var s = Classify(e);
                    Log.Write(
                        $"{Provider.Id} {method} {path}: {e.GetBaseException().GetType().Name} -> {s.Code} after {clock.ElapsedMilliseconds} ms"
                    );
                    throw s;
                }
            }
        }

        void Authorize(HttpRequestMessage r)
        {
            if (Provider.Kind == ApiKind.Anthropic)
            {
                r.Headers.TryAddWithoutValidation("x-api-key", key);
                r.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
            }
            else if (key.Length > 0)
                r.Headers.TryAddWithoutValidation("Authorization", (Provider.Kind == ApiKind.DeepL ? "DeepL-Auth-Key " : "Bearer ") + key);
        }

        static Dictionary<string, object> Parse(string text)
        {
            text = text.Trim();
            if (text.StartsWith("[", StringComparison.Ordinal))
                text = "{\"list\":" + text + "}"; // Gemini wraps some errors in a list
            if (!text.StartsWith("{", StringComparison.Ordinal))
                return null; // an HTML page from a proxy, or nothing
            try
            {
                var d = Json.Object(text);
                return d.List("list").FirstOrDefault() as Dictionary<string, object> ?? d;
            }
            catch (Exception e) when (e is ArgumentException || e is FormatException || e is InvalidOperationException)
            {
                return null;
            }
        }

        // ---------------- failures ----------------

        /// Machine-readable error code of any of the formats in use: {"error":{"code"|"type"|"status"}}, {"code"}, ...
        static string ErrorCode(Dictionary<string, object> body)
        {
            var e = body.Obj("error") ?? body.Obj("detail") ?? body;
            return e.Str("code") ?? e.Str("status") ?? e.Str("type") ?? "";
        }

        static string ErrorMessage(Dictionary<string, object> body)
        {
            if (body == null)
                return "";
            var e = body.Obj("error") ?? body.Obj("detail");
            return e.Str("message") ?? body.Str("error") ?? body.Str("detail") ?? body.Str("message") ?? "";
        }

        internal string Safe(string message)
        {
            message = Log.Mask(message ?? "");
            if (key.Length > 0)
                message = message.Replace(key, "[key]");
            message = Regex.Replace(message, @"(sk-|gsk_|xai-|AIza|sk-ant-|sk-or-)[A-Za-z0-9_\-*]{4,}", "[key]");
            return message.Length > 300 ? message.Substring(0, 300) + "…" : message;
        }

        internal ServiceException Classify(int status, HttpResponseHeaders headers, Dictionary<string, object> body, string raw)
        {
            string code = ErrorCode(body).ToLowerInvariant(),
                said = ErrorMessage(body),
                low = said.ToLowerInvariant();
            string detail = $"{(said.Length > 0 ? Safe(said) : "no details")} (HTTP {status})";
            if (status < 400 && body.Obj("error") != null)
                status = body.Obj("error").Int("code", 502); // an error inside a 200
            TimeSpan? wait = RetryAfter(headers);
            ServiceException Make(string c, bool transient = false) => new ServiceException(c, detail, transient, transient ? wait : null);

            bool aboutKey =
                low.Contains("api key") || low.Contains("api_key") || code == "invalid_api_key" || code == "authentication_error";
            if (status == 407)
                return Make(ErrorCodes.ProxyLogin);
            if (status == 401 || (status == 400 && aboutKey) || (status == 403 && (Provider.Kind == ApiKind.DeepL || aboutKey)))
                return Make(ErrorCodes.KeyRejected);
            if (
                code.Contains("model_not_found")
                || code.Contains("model_decommissioned")
                || (status == 404 && (low.Contains("model") || Provider.Speech == null))
            )
                return Make(ErrorCodes.ModelNotFound);
            if (status == 402 && body.Obj("error").Obj("metadata").Str("limit_source") == "openrouter_in_flight_budget")
                return Make(ErrorCodes.RateLimited, true);
            if (
                status == 402
                || status == 456
                || (
                    status == 429
                    && (code.Contains("credit") || code.Contains("quota") || code.Contains("spend_limit") || code.Contains("usage_limit"))
                )
            )
                return Make(ErrorCodes.NoCredit);
            if (status == 429 || status == 498 || (status == 529 && Provider.Kind == ApiKind.DeepL))
                return Make(ErrorCodes.RateLimited, true);
            if (status == 403)
                return Make(ErrorCodes.NotAllowed);
            if (status == 404)
                return Make(ErrorCodes.AddressWrong);
            if (status == 408 || status >= 500)
                return Make(ErrorCodes.ServiceDown, true);
            // 2xx/3xx without JSON: a sign-in page of the network, or an address that is not an API
            if (status < 400)
                return new ServiceException(ErrorCodes.AddressWrong, $"the answer is not from an API (HTTP {status})");
            return Make(ErrorCodes.Rejected);
        }

        ServiceException Classify(HttpRequestException e)
        {
            var w = e.InnerException as WebException ?? e.GetBaseException() as WebException;
            string detail = Safe(e.GetBaseException().Message);
            if (w != null && (w.Status == WebExceptionStatus.TrustFailure || w.Status == WebExceptionStatus.SecureChannelFailure))
                return new ServiceException(ErrorCodes.TlsBlocked, detail, inner: e);
            if (e.GetBaseException() is System.Security.Authentication.AuthenticationException)
                return new ServiceException(ErrorCodes.TlsBlocked, detail, inner: e);
            if ((w?.Response as HttpWebResponse)?.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
                return new ServiceException(ErrorCodes.ProxyLogin, detail, inner: e);
            return new ServiceException(OnThisPc ? ErrorCodes.LocalServerOff : ErrorCodes.Offline, detail, transient: true, inner: e);
        }

        static TimeSpan? RetryAfter(HttpResponseHeaders h)
        {
            if (h == null)
                return null;
            double s = 0;
            if (
                h.TryGetValues("retry-after-ms", out var ms)
                && double.TryParse(ms.First(), NumberStyles.Float, CultureInfo.InvariantCulture, out var m)
            )
                s = m / 1000;
            else if (h.RetryAfter?.Delta != null)
                s = h.RetryAfter.Delta.Value.TotalSeconds;
            else if (h.RetryAfter?.Date != null)
                s = (h.RetryAfter.Date.Value - DateTimeOffset.UtcNow).TotalSeconds;
            else
                return null;
            return TimeSpan.FromSeconds(Math.Max(0.2, Math.Min(60, s))); // a longer wait is retried after a minute anyway
        }

        // ---------------- models ----------------

        /// Models the service offers this account, for the model menu of local servers.
        public async Task<List<string>> ListModelsAsync(CancellationToken ct)
        {
            var d = await GetAsync("/models", TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            return d.List("data")
                .Concat(d.List("models"))
                .OfType<Dictionary<string, object>>()
                .Select(m => m.Str("id") ?? m.Str("name"))
                .Where(s => !string.IsNullOrEmpty(s))
                .Distinct()
                .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}
