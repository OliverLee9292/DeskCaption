using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace DeskCaption.Tests
{
    /// A provider, download host or model server on 127.0.0.1. Raw sockets instead of HttpListener so a test can also break
    /// the rules: cut a connection in the middle, answer slowly, send a wrong length.
    public sealed class FakeService : IDisposable
    {
        public sealed class Request
        {
            public string Method,
                Path;
            public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public byte[] Body = new byte[0];
            public string Text => Encoding.UTF8.GetString(Body);
        }

        public sealed class Reply
        {
            public int Status = 200;
            public string Type = "application/json";
            public byte[] Body = new byte[0];
            public Dictionary<string, string> Headers = new Dictionary<string, string>();
            public TimeSpan Delay;

            /// Close the connection after this many bytes of the body.
            public int? CutAfter;

            public static Reply Json(string body, int status = 200) => new Reply { Status = status, Body = Encoding.UTF8.GetBytes(body) };

            public static Reply Html(string body, int status = 200) =>
                new Reply
                {
                    Status = status,
                    Type = "text/html",
                    Body = Encoding.UTF8.GetBytes(body),
                };

            public Reply With(string header, string value)
            {
                Headers[header] = value;
                return this;
            }
        }

        readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        readonly Func<Request, Reply> answer;
        readonly CancellationTokenSource stop = new CancellationTokenSource();
        public readonly ConcurrentQueue<Request> Requests = new ConcurrentQueue<Request>();
        public string Url { get; }

        public FakeService(Func<Request, Reply> answer)
        {
            this.answer = answer;
            listener.Start();
            Url = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
            Accept(listener, Serve);
        }

        /// Gives every connection a thread of its own (not a pool thread: it blocks) until the listener is stopped.
        internal static void Accept(TcpListener listener, Action<TcpClient> serve) =>
            new Thread(() =>
            {
                while (true)
                    try
                    {
                        var c = listener.AcceptTcpClient();
                        new Thread(() => serve(c)) { IsBackground = true }.Start();
                    }
                    // that client gave up while it waited; the next one counts
                    catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionReset) { }
                    catch (Exception e) when (e is SocketException || e is ObjectDisposedException || e is InvalidOperationException)
                    {
                        return;
                    }
            })
            {
                IsBackground = true,
            }.Start();

        public void Dispose()
        {
            stop.Cancel();
            listener.Stop();
        }

        void Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var s = client.GetStream();
                    while (!stop.IsCancellationRequested)
                    {
                        var r = Read(s);
                        if (r == null)
                            return;
                        Requests.Enqueue(r);
                        var a = answer(r);
                        if (a.Delay > TimeSpan.Zero)
                            stop.Token.WaitHandle.WaitOne(a.Delay);
                        var head = new StringBuilder($"HTTP/1.1 {a.Status} X\r\nContent-Type: {a.Type}\r\n");
                        if (!a.Headers.ContainsKey("Content-Length"))
                            head.Append($"Content-Length: {a.Body.Length}\r\n");
                        foreach (var h in a.Headers)
                            head.Append($"{h.Key}: {h.Value}\r\n");
                        var b = Encoding.ASCII.GetBytes(head + "\r\n");
                        s.Write(b, 0, b.Length);
                        int n = Math.Min(a.CutAfter ?? int.MaxValue, a.Body.Length);
                        if (r.Method != "HEAD")
                            s.Write(a.Body, 0, n);
                        s.Flush();
                        if (a.CutAfter.HasValue)
                        {
                            client.Client.LingerState = new LingerOption(true, 0);
                            return;
                        }
                    }
                }
                catch (Exception e) when (e is IOException || e is SocketException || e is ObjectDisposedException) { }
            }
        }

        static Request Read(Stream s)
        {
            string line = Line(s);
            if (string.IsNullOrEmpty(line))
                return null;
            var p = line.Split(' ');
            var r = new Request { Method = p[0], Path = p[1] };
            while ((line = Line(s)).Length > 0)
            {
                int i = line.IndexOf(':');
                r.Headers[line.Substring(0, i)] = line.Substring(i + 1).Trim();
            }
            if (r.Headers.TryGetValue("Content-Length", out var l))
            {
                r.Body = new byte[int.Parse(l)];
                for (int got = 0; got < r.Body.Length; )
                {
                    int n = s.Read(r.Body, got, r.Body.Length - got);
                    if (n == 0)
                        return null;
                    got += n;
                }
            }
            return r;
        }

        static string Line(Stream s)
        {
            var b = new List<byte>();
            for (int c; (c = s.ReadByte()) >= 0 && c != '\n'; )
                if (c != '\r')
                    b.Add((byte)c);
            return Encoding.ASCII.GetString(b.ToArray());
        }
    }
}
