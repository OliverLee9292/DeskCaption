using System;
using System.Collections.Generic;
using System.Linq;

namespace DeskCaption.Engine
{
    public enum CaptionEventKind
    {
        Interim,
        Final,
        Translation,
        Notice,
        Error,
    }

    /// What the caption window shows, whichever source it comes from: a team server (docs/protocol.md) or the engine on
    /// this PC. The fields mirror the server's JSON messages.
    public sealed class CaptionEvent
    {
        public CaptionEventKind Kind;

        /// Sentence number (Interim, Final).
        public int Id;
        public string Text = "";

        /// Whisper language code of the speech (Final).
        public string Lang;

        /// When the sentence was spoken (Final); null when the source does not say.
        public DateTime? Began,
            Ended;

        /// Sentences this translation covers, joined into one (Translation).
        public int[] Ids = new int[0];

        /// The speech was already in the target language; Text is the original (Translation).
        public bool Same;

        /// A later translation of the same sentence replaces an earlier one (Translation).
        public int Seq;

        /// Notice: "loading", "ready", "slow", "skipped". Error: see <see cref="ErrorCodes"/>.
        public string Code;

        /// "speech" or "translation"; an error without it is about the captions themselves.
        public string What;

        /// Error detail for the log or a tooltip; never contains caption text or keys.
        public string Detail;

        public static CaptionEvent Interim(int id, string text) =>
            new CaptionEvent
            {
                Kind = CaptionEventKind.Interim,
                Id = id,
                Text = text,
            };

        public static CaptionEvent Final(int id, string text, string lang) =>
            new CaptionEvent
            {
                Kind = CaptionEventKind.Final,
                Id = id,
                Text = text,
                Lang = lang,
            };

        public static CaptionEvent Translation(int[] ids, string text, bool same, int seq) =>
            new CaptionEvent
            {
                Kind = CaptionEventKind.Translation,
                Ids = ids,
                Text = text,
                Same = same,
                Seq = seq,
            };

        public static CaptionEvent Notice(string code, string what) =>
            new CaptionEvent
            {
                Kind = CaptionEventKind.Notice,
                Code = code,
                What = what,
            };

        public static CaptionEvent Error(string code, string detail = null, string what = null) =>
            new CaptionEvent
            {
                Kind = CaptionEventKind.Error,
                Code = code,
                Detail = detail,
                What = what,
            };

        /// A message of the server protocol, or null for types this app does not know (newer servers may add some).
        public static CaptionEvent FromServer(Dictionary<string, object> m)
        {
            string S(string k) => m.TryGetValue(k, out var v) ? v as string : null;
            int I(string k) => m.TryGetValue(k, out var v) && v != null ? Convert.ToInt32(v) : 0;
            switch (S("type"))
            {
                case "interim":
                    return Interim(I("id"), S("text") ?? "");
                case "final":
                    var f = Final(I("id"), S("text") ?? "", S("lang"));
                    double seconds = m.TryGetValue("seconds", out var sec) && sec != null ? Convert.ToDouble(sec) : 0,
                        ago = m.TryGetValue("ago", out var a) && a != null ? Convert.ToDouble(a) : 0;
                    if (seconds > 0)
                    {
                        f.Ended = DateTime.Now.AddSeconds(-ago);
                        f.Began = f.Ended.Value.AddSeconds(-seconds);
                    }
                    return f;
                case "translation":
                    var ids =
                        m.TryGetValue("ids", out var list) && list is System.Collections.IEnumerable e
                            ? e.Cast<object>().Select(Convert.ToInt32).ToArray()
                            : new int[0];
                    return Translation(ids, S("text") ?? "", m.TryGetValue("same", out var same) && same is bool b && b, I("seq"));
                case "notice":
                    return Notice(S("code"), S("what"));
                case "error":
                    return Error(S("code"), S("message"));
                default:
                    return null;
            }
        }
    }

    /// Error codes shown to the user with one clear action each (texts in the app's Strings.cs).
    public static class ErrorCodes
    {
        // team server
        public const string Auth = "auth",
            Busy = "busy",
            Translate = "translate";

        // APIs
        public const string KeyRejected = "key_rejected",
            NoCredit = "no_credit",
            RateLimited = "rate_limited",
            ModelNotFound = "model_not_found",
            Offline = "offline",
            ServiceDown = "service_down",
            TlsBlocked = "tls_blocked",
            ProxyLogin = "proxy_login",
            NotAllowed = "not_allowed",
            Rejected = "rejected",
            AddressWrong = "address_wrong",
            LocalServerOff = "local_server_off";

        // local models
        public const string ModelMissing = "model_missing",
            ModelFailed = "model_failed",
            OutOfMemory = "out_of_memory",
            RuntimeBlocked = "runtime_blocked",
            RuntimeMissing = "runtime_missing",
            RuntimeRemoved = "runtime_removed";

        // downloads
        public const string DiskFull = "disk_full",
            DiskFat32 = "disk_fat32",
            FolderNotWritable = "folder_not_writable",
            DownloadBlocked = "download_blocked",
            DownloadDamaged = "download_damaged",
            DownloadBusy = "download_busy";

        // the test after the download
        public const string TooSlow = "too_slow",
            WrongResult = "wrong_result";

        // sound
        public const string NoSoundDevice = "no_sound_device",
            Muted = "muted";
    }

    public enum SourceState
    {
        Starting,
        Connecting,
        Reconnecting,
        Loading,
        Listening,
        Stopped,
        Failed,
    }

    /// Produces captions until stopped. Events may arrive on any thread.
    public interface ICaptionSource : IDisposable
    {
        event Action<CaptionEvent> Event;
        event Action<SourceState> StateChanged;

        /// Translation on or off; may change at any time. Nothing is translated (or sent for translation) while off.
        bool Translate { get; set; }
        void Start();
        void Stop();
    }
}
