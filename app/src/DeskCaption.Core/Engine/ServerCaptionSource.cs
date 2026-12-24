using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Audio;
using DeskCaption.Config;
using DeskCaption.Net;

namespace DeskCaption.Engine
{
    /// Streams the PC's sound to a team server and receives the captions (docs/protocol.md). Reconnects by itself.
    public sealed class ServerCaptionSource : ICaptionSource
    {
        public event Action<CaptionEvent> Event;
        public event Action<SourceState> StateChanged;

        readonly TeamServer server;
        readonly IAudioSource audio;
        readonly string appVersion;
        readonly Action<string> log;
        readonly BlockingCollection<short[]> queue = new BlockingCollection<short[]>(200); // 20 s
        CancellationTokenSource cts;
        volatile bool translate,
            modeChanged;
        volatile ClientWebSocket connected; // the connection that takes sound now; an old one that ends late must not switch off a new one
        readonly string target;
        int idBase,
            idMax; // the server numbers sentences from 1 on every connection; the window needs them unique

        /// Waits some seconds before the next attempt; tests do not want to.
        internal Func<int, CancellationToken, Task> Pause = (seconds, ct) => Task.Delay(TimeSpan.FromSeconds(seconds), ct);

        /// <param name="target">Language to translate into, for servers that can choose; others use their own.</param>
        public ServerCaptionSource(
            TeamServer server,
            IAudioSource audio,
            string appVersion,
            string target = null,
            Action<string> log = null
        )
        {
            this.target = target;
            this.server = server;
            this.audio = audio;
            this.appVersion = appVersion;
            this.log = log ?? (_ => { });
            audio.Frame += OnFrame;
        }

        public bool Translate
        {
            get => translate;
            set
            {
                translate = value;
                modeChanged = true;
            }
        }

        public void Start()
        {
            if (cts != null)
                return;
            cts = new CancellationTokenSource();
            var ct = cts.Token;
            StateChanged?.Invoke(SourceState.Connecting);
            audio.Start();
            Task.Run(() => RunAsync(ct));
        }

        public void Stop()
        {
            if (cts == null)
                return;
            cts.Cancel();
            cts = null;
            audio.Stop();
            StateChanged?.Invoke(SourceState.Stopped);
        }

        public void Dispose()
        {
            Stop();
            audio.Frame -= OnFrame;
            audio.Dispose();
        }

        void OnFrame(short[] frame)
        {
            if (connected != null)
                queue.TryAdd(frame);
        }

        async Task RunAsync(CancellationToken ct)
        {
            int backoff = 1;
            string refused = null;
            while (!ct.IsCancellationRequested)
            {
                using (var ws = new ClientWebSocket())
                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    try
                    {
                        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(15); // some networks cut a silent connection after 30 s
                        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            timeout.CancelAfter(TimeSpan.FromSeconds(15));
                            // another invite for the same address may have been tried meanwhile
                            Tls.Pin(server.Host, server.Port, server.CertSha256);
                            await ws.ConnectAsync(new Uri(server.SocketUrl), timeout.Token);
                        }
                        modeChanged = false;
                        await SendJson(
                            ws,
                            new Dictionary<string, object>
                            {
                                { "type", "hello" },
                                { "token", server.Token },
                                { "client", Environment.MachineName },
                                { "app_version", appVersion },
                                { "translate", translate },
                                { "target", target ?? "" },
                            },
                            ct
                        );
                        while (queue.TryTake(out _)) { }
                        idBase = idMax;
                        connected = ws;
                        var receive = ReceiveLoop(
                            ws,
                            () =>
                            {
                                backoff = 1;
                                refused = null;
                            },
                            code => refused = code,
                            linked.Token
                        );
                        var send = Task.Run(() => SendLoop(ws, linked.Token));
                        var ended = await Task.WhenAny(receive, send);
                        linked.Cancel();
                        await ended; // surface the reason
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception e)
                    {
                        log(
                            "connection: "
                                + e.GetType().Name
                                + " "
                                + e.Message
                                + (e.InnerException != null ? " / " + e.InnerException.Message : "")
                        );
                        if (Untrusted(e))
                            // a new certificate on the server, or somebody in between
                            Event?.Invoke(CaptionEvent.Error(ErrorCodes.TlsBlocked, e.GetBaseException().Message));
                    }
                    finally
                    {
                        Interlocked.CompareExchange(ref connected, null, ws);
                    }
                }
                if (ct.IsCancellationRequested)
                    return;
                if (refused == ErrorCodes.Auth)
                {
                    StateChanged?.Invoke(SourceState.Failed);
                    return;
                } // needs a new invite code; asking again cannot help
                if (refused == ErrorCodes.Busy)
                    backoff = 15;
                StateChanged?.Invoke(SourceState.Reconnecting);
                try
                {
                    await Pause(backoff, ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                backoff = Math.Min(backoff * 2, 15);
            }
        }

        static bool Untrusted(Exception e)
        {
            for (; e != null; e = e.InnerException)
                if (
                    e is System.Net.WebException w
                    && (
                        w.Status == System.Net.WebExceptionStatus.TrustFailure
                        || w.Status == System.Net.WebExceptionStatus.SecureChannelFailure
                    )
                )
                    return true;
            return false;
        }

        async Task ReceiveLoop(ClientWebSocket ws, Action ready, Action<string> refused, CancellationToken ct)
        {
            var buf = new byte[64 * 1024];
            while (true) // until the server closes it, it breaks or it is cancelled: the last two are exceptions, which say why
            {
                var ms = new MemoryStream();
                WebSocketReceiveResult r;
                do
                {
                    r = await ws.ReceiveAsync(new ArraySegment<byte>(buf), ct);
                    if (r.MessageType == WebSocketMessageType.Close)
                        return;
                    ms.Write(buf, 0, r.Count);
                    if (ms.Length > 4 << 20)
                        throw new InvalidDataException("message too large");
                } while (!r.EndOfMessage);
                if (r.MessageType != WebSocketMessageType.Text)
                    continue;
                var m = Json.Object(Encoding.UTF8.GetString(ms.ToArray()));
                if (m.Str("type") == "ready")
                {
                    ready();
                    StateChanged?.Invoke(SourceState.Listening);
                    continue;
                }
                var e = CaptionEvent.FromServer(m);
                if (e == null)
                    continue;
                if (e.Kind == CaptionEventKind.Error && (e.Code == ErrorCodes.Auth || e.Code == ErrorCodes.Busy))
                    refused(e.Code);
                Renumber(e);
                Event?.Invoke(e);
            }
        }

        void Renumber(CaptionEvent e)
        {
            if (e.Id > 0)
            {
                e.Id += idBase;
                idMax = Math.Max(idMax, e.Id);
            }
            for (int i = 0; i < e.Ids.Length; i++)
                e.Ids[i] += idBase;
        }

        void SendLoop(ClientWebSocket ws, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                if (modeChanged) // only this loop sends after the hello, so the mode message goes here too
                {
                    modeChanged = false;
                    SendJson(
                            ws,
                            new Dictionary<string, object>
                            {
                                { "type", "mode" },
                                { "translate", translate },
                                { "target", target ?? "" },
                            },
                            ct
                        )
                        .GetAwaiter()
                        .GetResult();
                }
                if (!queue.TryTake(out var frame, 500, ct))
                    continue;
                var bytes = new byte[frame.Length * 2];
                Buffer.BlockCopy(frame, 0, bytes, 0, bytes.Length);
                ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Binary, true, ct).GetAwaiter().GetResult();
            }
        }

        static Task SendJson(ClientWebSocket ws, Dictionary<string, object> m, CancellationToken ct) =>
            ws.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(Json.Write(m))), WebSocketMessageType.Text, true, ct);
    }
}
