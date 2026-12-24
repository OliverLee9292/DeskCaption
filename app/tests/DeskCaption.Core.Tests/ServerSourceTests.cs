using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Audio;
using DeskCaption.Config;
using DeskCaption.Engine;
using DeskCaption.Net;
using Xunit;

namespace DeskCaption.Tests
{
    /// The other end of docs/protocol.md on this PC. TLS from Windows, the WebSocket part by hand, so a test can also break
    /// the rules: cut a connection, send half a message, show another certificate.
    sealed class FakeTeamServer : IDisposable
    {
        public sealed class Connection
        {
            public string Path;
            public Dictionary<string, object> Hello;
            public readonly BlockingCollection<(bool Text, byte[] Data)> Messages = new BlockingCollection<(bool, byte[])>();
            public readonly ManualResetEventSlim Ended = new ManualResetEventSlim(),
                Reading = new ManualResetEventSlim(true);
            internal TcpClient Tcp;
            internal Stream Stream;
            readonly object writing = new object();

            public void Send(string json) => Frame(1, Encoding.UTF8.GetBytes(json));

            public void Ready() => Send("{\"type\":\"ready\"}");

            public void Final(int id, string text) => Send($"{{\"type\":\"final\",\"id\":{id},\"text\":\"{text}\",\"lang\":\"en\"}}");

            /// opcode: 0 continuation, 1 text, 2 binary, 8 close, 9 ping
            public void Frame(int opcode, byte[] data, bool last = true, long? claim = null)
            {
                long n = claim ?? data.Length;
                var head = new List<byte> { (byte)((last ? 0x80 : 0) | opcode) };
                if (n < 126)
                    head.Add((byte)n);
                else if (n < 65536)
                    head.AddRange(new byte[] { 126, (byte)(n >> 8), (byte)n });
                else
                {
                    head.Add(127);
                    for (int i = 56; i >= 0; i -= 8)
                        head.Add((byte)(n >> i));
                }
                lock (writing)
                {
                    Stream.Write(head.Concat(data).ToArray(), 0, head.Count + data.Length);
                    Stream.Flush();
                }
            }

            public void Close(int code) => Frame(8, new[] { (byte)(code >> 8), (byte)code });

            public void Cut()
            {
                Tcp.Client.LingerState = new LingerOption(true, 0);
                Tcp.Close();
            }

            /// The next message that is not sound.
            public Dictionary<string, object> NextText()
            {
                while (Messages.TryTake(out var m, 5000))
                    if (m.Text)
                        return Json.Object(Encoding.UTF8.GetString(m.Data));
                throw new TimeoutException("no message from the app");
            }

            public byte[] NextSound()
            {
                while (Messages.TryTake(out var m, 5000))
                    if (!m.Text)
                        return m.Data;
                throw new TimeoutException("no sound from the app");
            }

            internal void Read()
            {
                try
                {
                    while (true)
                    {
                        Reading.Wait();
                        var h = Bytes(2);
                        long n = h[1] & 0x7f;
                        if (n == 126)
                        {
                            var l = Bytes(2);
                            n = l[0] << 8 | l[1];
                        }
                        else if (n == 127)
                            n = Bytes(8).Aggregate(0L, (a, b) => a << 8 | b);
                        var mask = Bytes(4); // clients must mask
                        var data = Bytes((int)n);
                        for (int i = 0; i < data.Length; i++)
                            data[i] ^= mask[i & 3];
                        int opcode = h[0] & 0xf;
                        if (opcode == 8)
                            return;
                        if (opcode == 9)
                            Frame(10, data);
                        if (opcode == 1 || opcode == 2)
                            Messages.Add((opcode == 1, data));
                    }
                }
                catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is InvalidOperationException) { }
                finally
                {
                    Ended.Set();
                }
            }

            byte[] Bytes(int n)
            {
                var b = new byte[n];
                for (int got = 0, r; got < n; got += r)
                    if ((r = Stream.Read(b, got, n - got)) == 0)
                        throw new EndOfStreamException();
                return b;
            }

            internal bool Handshake()
            {
                var text = new StringBuilder();
                while (!text.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                {
                    int c = Stream.ReadByte();
                    if (c < 0)
                        return false;
                    text.Append((char)c);
                }
                var lines = text.ToString().Split(new[] { "\r\n" }, StringSplitOptions.None);
                Path = lines[0].Split(' ')[1];
                string key = lines.First(l => l.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase)).Substring(18).Trim();
                using (var sha = SHA1.Create())
                {
                    string accept = Convert.ToBase64String(
                        sha.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"))
                    );
                    var answer = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: "
                            + accept
                            + "\r\n\r\n"
                    );
                    Stream.Write(answer, 0, answer.Length);
                }
                return true;
            }
        }

        readonly TcpListener listener;
        readonly X509Certificate2 certificate;
        readonly bool ownCertificate;
        readonly BlockingCollection<Connection> welcome = new BlockingCollection<Connection>();
        readonly ConcurrentBag<Connection> all = new ConcurrentBag<Connection>();

        /// Connections, and those that got as far as a request: an app that refuses the certificate sends none.
        public int Knocks,
            Requests;

        /// Hang up at once instead of answering.
        public volatile bool Closed;

        /// Answer to every hello by itself; without it the test calls Next and answers.
        public Action<Connection> OnHello;
        public TeamServer Invite { get; }

        public FakeTeamServer(IPAddress at = null, FakeTeamServer sameCertificateAs = null)
        {
            ownCertificate = sameCertificateAs == null;
            certificate = sameCertificateAs?.certificate ?? SelfSigned();
            listener = new TcpListener(at ?? IPAddress.Loopback, 0);
            listener.Server.ReceiveBufferSize = 16 * 1024; // so an app that is not read from notices soon
            listener.Start();
            var here = (IPEndPoint)listener.LocalEndpoint;
            using (var sha = SHA256.Create())
                Invite = new TeamServer
                {
                    Host = here.Address.ToString(),
                    Port = here.Port,
                    Token = "team-token",
                    CertSha256 = BitConverter.ToString(sha.ComputeHash(certificate.RawData)).Replace("-", "").ToLowerInvariant(),
                };
            FakeService.Accept(listener, Serve);
        }

        static X509Certificate2 SelfSigned()
        {
            using (var rsa = RSA.Create(2048))
            using (
                var c = new CertificateRequest(
                    "CN=DeskCaption test",
                    rsa,
                    HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pkcs1
                ).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1))
            )
                // Windows' TLS cannot use a key that is only in memory
                return new X509Certificate2(c.Export(X509ContentType.Pfx, "x"), "x");
        }

        void Serve(TcpClient tcp)
        {
            Interlocked.Increment(ref Knocks);
            using (tcp)
                try
                {
                    if (Closed)
                        return;
                    var tls = new SslStream(tcp.GetStream());
                    tls.AuthenticateAsServer(certificate, false, SslProtocols.Tls12, false);
                    var c = new Connection { Tcp = tcp, Stream = tls };
                    all.Add(c);
                    if (!c.Handshake())
                        return;
                    Interlocked.Increment(ref Requests);
                    var reader = new Thread(c.Read) { IsBackground = true };
                    reader.Start();
                    c.Hello = c.NextText();
                    if (OnHello != null)
                        OnHello(c);
                    else
                        welcome.Add(c);
                    c.Ended.Wait();
                }
                catch (Exception) { } // the test sees a connection that ended; out of this thread it would end the whole test program
        }

        /// The next app that connected and said hello.
        public Connection Next() => welcome.TryTake(out var c, 10_000) ? c : throw new TimeoutException("the app did not connect");

        public bool NobodyComes(int ms) => !welcome.TryTake(out _, ms);

        public void Dispose()
        {
            listener.Stop();
            foreach (var c in all)
            {
                c.Reading.Set();
                try
                {
                    c.Tcp.Close();
                }
                catch (Exception) { }
            }
            if (ownCertificate)
                certificate.Dispose(); // also deletes its key file
        }
    }

    public class ServerSourceTests : IDisposable
    {
        readonly ManualAudio audio = new ManualAudio();
        readonly FakeTeamServer server = new FakeTeamServer();
        readonly ConcurrentQueue<int> waits = new ConcurrentQueue<int>();
        ServerCaptionSource source;
        Recorder rec;

        ServerCaptionSource Create(TeamServer to = null, bool translate = false, string target = "ko", Action<string> log = null) =>
            new ServerCaptionSource(to ?? server.Invite, audio, "2.0.0", target, log)
            {
                Translate = translate,
                Pause = (s, ct) =>
                {
                    waits.Enqueue(s);
                    return Task.Delay(20, ct);
                },
            };

        void Start(TeamServer to = null, bool translate = false, string target = "ko", Action<string> log = null)
        {
            source = Create(to, translate, target, log);
            rec = new Recorder(source);
            source.Start();
        }

        /// Connected, welcomed and listening.
        FakeTeamServer.Connection Open(bool translate = false)
        {
            Start(translate: translate);
            return Welcome(1);
        }

        FakeTeamServer.Connection Welcome(int times)
        {
            var c = server.Next();
            c.Ready();
            rec.Until(r => r.States.Count(s => s == SourceState.Listening) == times, "listening");
            return c;
        }

        public void Dispose()
        {
            source?.Dispose();
            server.Dispose();
        }

        // ---------------- a normal meeting ----------------

        [Fact]
        public void Introduces_itself_first()
        {
            Start(translate: true, target: "ja");
            var c = server.Next();
            Assert.Equal("/ws", c.Path);
            Assert.Equal(new[] { "app_version", "client", "target", "token", "translate", "type" }, c.Hello.Keys.OrderBy(k => k));
            Assert.Equal(
                ("hello", "team-token", Environment.MachineName, "2.0.0", true, "ja"),
                (
                    c.Hello.Str("type"),
                    c.Hello.Str("token"),
                    c.Hello.Str("client"),
                    c.Hello.Str("app_version"),
                    c.Hello.Bool("translate"),
                    c.Hello.Str("target")
                )
            );
            Assert.True(audio.Started);
            Assert.Equal(new[] { SourceState.Connecting }, rec.States); // not listening before the server said so
            c.Ready();
            rec.Until(r => r.States.Contains(SourceState.Listening), "listening");
            Assert.Equal(new[] { SourceState.Connecting, SourceState.Listening }, rec.States);
        }

        [Fact]
        public void Sends_the_sound_as_it_is_and_none_from_before_the_connection()
        {
            source = Create();
            rec = new Recorder(source);
            audio.Say(1); // nobody to send it to yet
            source.Start();
            var c = Welcome(1);
            audio.Quiet(0.1);
            audio.Say(0.1);
            audio.Quiet(0.1);
            var got = Enumerable.Range(0, 3).Select(_ => c.NextSound()).ToArray();
            Assert.All(got, b => Assert.Equal(3200, b.Length)); // 100 ms of 16 kHz 16-bit
            Assert.Equal(new short[] { 0, 12000, 0 }, got.Select(b => (short)(b[0] | b[1] << 8)));
            Assert.Empty(c.Messages); // translation was set before the start: no extra message about it
        }

        [Fact]
        public void Captions_and_translations_arrive()
        {
            var c = Open(translate: true);
            c.Send("{\"type\":\"interim\",\"id\":1,\"text\":\"We ex\"}");
            c.Send("{\"type\":\"final\",\"id\":1,\"text\":\"We expect growth.\",\"lang\":\"en\",\"seconds\":2.5,\"ago\":1}");
            c.Send("{\"type\":\"translation\",\"ids\":[1],\"text\":\"성장을 예상합니다.\",\"same\":false,\"seq\":4}");
            c.Send("{\"type\":\"notice\",\"code\":\"loading\",\"what\":\"translation\"}");
            c.Send("{\"type\":\"error\",\"code\":\"translate\",\"message\":\"no answer\"}");
            rec.UntilCount(CaptionEventKind.Error, 1);
            Assert.Equal(
                new[]
                {
                    CaptionEventKind.Interim,
                    CaptionEventKind.Final,
                    CaptionEventKind.Translation,
                    CaptionEventKind.Notice,
                    CaptionEventKind.Error,
                },
                rec.All.Select(e => e.Kind)
            );
            var f = rec.All[1];
            Assert.Equal((1, "We expect growth.", "en"), (f.Id, f.Text, f.Lang));
            Assert.Equal(2.5, (f.Ended.Value - f.Began.Value).TotalSeconds, 3);
            Assert.InRange((DateTime.Now - f.Ended.Value).TotalSeconds, 1, 6);
            var t = rec.All[2];
            Assert.Equal(("성장을 예상합니다.", false, 4), (t.Text, t.Same, t.Seq));
            Assert.Equal(new[] { 1 }, t.Ids);
            Assert.Equal(("loading", "translation"), (rec.All[3].Code, rec.All[3].What));
            Assert.Equal((ErrorCodes.Translate, "no answer"), (rec.All[4].Code, rec.All[4].Detail));
            Assert.DoesNotContain(SourceState.Reconnecting, rec.States); // a failed translation does not end the connection
        }

        [Fact]
        public void Messages_in_pieces_are_put_together_and_unknown_ones_ignored()
        {
            var c = Open();
            c.Send("{\"type\":\"weather\",\"text\":\"from a newer server\"}");
            c.Frame(2, new byte[] { 1, 2, 3 });
            var b = Encoding.UTF8.GetBytes("{\"type\":\"final\",\"id\":1,\"text\":\"안녕하세요.\",\"lang\":\"ko\"}");
            c.Frame(1, b.Take(33).ToArray(), last: false); // in the middle of a letter
            c.Frame(9, new byte[] { 7 }); // a ping between the pieces
            c.Frame(0, b.Skip(33).ToArray());
            rec.UntilCount(CaptionEventKind.Final, 1);
            Assert.Equal("안녕하세요.", rec.All.Single().Text);
            Assert.Equal(1, server.Knocks);
        }

        [Fact]
        public void Switching_translation_is_passed_on()
        {
            var c = Open();
            source.Translate = true;
            var m = c.NextText();
            Assert.Equal(("mode", true, "ko"), (m.Str("type"), m.Bool("translate"), m.Str("target")));
            source.Translate = false;
            Assert.False(c.NextText().Bool("translate", true));
        }

        // ---------------- refused ----------------

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_wrong_token_is_not_tried_again(bool politely)
        {
            Start();
            var c = server.Next();
            c.Send("{\"type\":\"error\",\"code\":\"auth\",\"message\":\"wrong token\"}");
            rec.UntilCount(CaptionEventKind.Error, 1);
            if (politely)
                c.Close(4001);
            else
                c.Cut();
            rec.Until(r => r.States.Contains(SourceState.Failed), "failed state");
            Assert.Equal(ErrorCodes.Auth, rec.All.Single().Code);
            Assert.True(server.NobodyComes(200));
            Assert.Empty(waits);
        }

        [Fact]
        public void A_full_server_is_asked_again_every_15_seconds()
        {
            Start();
            for (int i = 0; i < 2; i++)
            {
                var c = server.Next();
                c.Send("{\"type\":\"error\",\"code\":\"busy\",\"message\":\"full\"}");
                c.Close(4002);
            }
            var admitted = Welcome(1);
            Assert.Equal(2, rec.Of(CaptionEventKind.Error).Count(e => e.Code == ErrorCodes.Busy));
            admitted.Cut();
            server.Next();
            Assert.Equal(new[] { 15, 15, 1 }, waits); // once let in, a cut is an ordinary one
        }

        [Fact]
        public void Another_certificate_is_refused_before_anything_is_sent()
        {
            using (var other = new FakeTeamServer())
            {
                var wrong = server.Invite.Clone();
                wrong.CertSha256 = other.Invite.CertSha256;
                Start(wrong);
                rec.Until(r => r.States.Count(s => s == SourceState.Reconnecting) == 2, "two failed attempts");
                Assert.True(server.Knocks >= 2);
                Assert.Equal(0, server.Requests);
                Assert.DoesNotContain(SourceState.Listening, rec.States);
                source.Dispose();
            }
            var right = server.Invite.Clone();
            right.CertSha256 = right.CertSha256.ToUpperInvariant();
            Start(right); // a new invite for the same address counts at once
            Welcome(1);
        }

        [Fact]
        public void Trying_a_wrong_invite_does_not_lock_out_the_captions_that_run()
        {
            var first = Open();
            var wrong = server.Invite.Clone();
            wrong.CertSha256 = new string('0', 64);
            using (var trial = new ServerCaptionSource(wrong, new ManualAudio(), "2.0.0"))
            {
                var tried = new Recorder(trial);
                trial.Start();
                tried.Until(r => r.States.Contains(SourceState.Reconnecting), "the refusal");
            }
            first.Cut();
            Welcome(2);
        }

        [Fact]
        public void A_certificate_counts_for_one_address_only()
        {
            using (var neighbour = new FakeTeamServer(sameCertificateAs: server))
            {
                Open();
                var r = WebRequest.CreateHttp(neighbour.Invite.BaseUrl);
                r.Proxy = null;
                Assert.Equal(WebExceptionStatus.TrustFailure, Assert.Throws<WebException>(() => r.GetResponse()).Status);
                Assert.Equal(0, neighbour.Requests);
            }
        }

        [Theory]
        [InlineData("::1")]
        [InlineData("0:0:0:0:0:0:0:1")]
        public void An_IPv6_address_works_however_it_is_written(string host)
        {
            if (!Socket.OSSupportsIPv6)
                Assert.Skip("no IPv6 on this PC");
            using (var six = new FakeTeamServer(IPAddress.IPv6Loopback) { OnHello = c => c.Ready() })
            {
                var invite = six.Invite.Clone();
                invite.Host = host;
                Start(invite);
                rec.Until(r => r.States.Contains(SourceState.Listening), "listening");
                source.Dispose();
            }
        }

        // ---------------- trouble on the way ----------------

        [Fact]
        public void Comes_back_after_a_break_and_keeps_numbers_unique()
        {
            var first = Open();
            first.Final(1, "One.");
            first.Final(2, "Two.");
            first.Send("{\"type\":\"interim\",\"id\":3,\"text\":\"Thr\"}"); // shown, never finished
            rec.UntilCount(CaptionEventKind.Interim, 1);
            source.Translate = true;
            Assert.True(first.NextText().Bool("translate"));
            first.Close(1001);
            var second = Welcome(2);
            Assert.True(second.Hello.Bool("translate")); // as it is now, not as it was at the start
            second.Final(1, "Four.");
            second.Send("{\"type\":\"translation\",\"ids\":[1],\"text\":\"넷.\",\"seq\":1}");
            rec.UntilCount(CaptionEventKind.Translation, 1);
            Assert.Equal(new[] { 1, 2, 4 }, rec.Of(CaptionEventKind.Final).Select(e => e.Id));
            Assert.Equal(new[] { 4 }, rec.Of(CaptionEventKind.Translation).Single().Ids);
            Assert.Equal(
                new[] { SourceState.Connecting, SourceState.Listening, SourceState.Reconnecting, SourceState.Listening },
                rec.States
            );
        }

        [Fact]
        public void Waits_longer_each_time_while_the_server_is_away()
        {
            server.Closed = true;
            Start();
            Assert.True(SpinWait.SpinUntil(() => waits.Count >= 6, 10_000));
            server.Closed = false;
            var c = Welcome(1);
            Assert.Equal(new[] { 1, 2, 4, 8, 15, 15 }, waits.Take(6));
            while (waits.TryDequeue(out _)) { }
            c.Cut();
            server.Next();
            Assert.Equal(new[] { 1 }, waits); // it was back, so the next break starts over
        }

        static readonly Dictionary<string, Action<FakeTeamServer.Connection>> Nonsense = new Dictionary<
            string,
            Action<FakeTeamServer.Connection>
        >
        {
            ["not json"] = c => c.Send("<html>"),
            ["a list"] = c => c.Send("[1,2]"),
            ["nothing"] = c => c.Send(""),
            ["a word for a number"] = c => c.Send("{\"type\":\"final\",\"id\":\"one\",\"text\":\"x\"}"),
            ["a number too large"] = c => c.Send("{\"type\":\"final\",\"id\":99999999999,\"text\":\"x\"}"),
            ["words for numbers"] = c => c.Send("{\"type\":\"translation\",\"ids\":[\"a\"],\"text\":\"x\"}"),
            ["a thousand brackets"] = c => c.Send("{\"type\":" + new string('[', 1000) + new string(']', 1000) + "}"),
            ["5 MB"] = c =>
            {
                try
                {
                    for (int i = 0; i < 5; i++)
                        c.Frame(i == 0 ? 1 : 0, new byte[1 << 20], last: i == 4);
                }
                catch (IOException) { }
            }, // the app hangs up on the way
            ["an unknown kind of frame"] = c => c.Frame(3, new byte[4]),
            ["half a message"] = c =>
            {
                c.Frame(1, new byte[10], claim: 1L << 40);
                c.Cut();
            },
        };

        [Theory]
        [InlineData("not json")]
        [InlineData("a list")]
        [InlineData("nothing")]
        [InlineData("a word for a number")]
        [InlineData("a number too large")]
        [InlineData("words for numbers")]
        [InlineData("a thousand brackets")]
        [InlineData("5 MB")]
        [InlineData("an unknown kind of frame")]
        [InlineData("half a message")]
        public void Nonsense_costs_a_new_connection_not_the_captions(string what)
        {
            var c = Open();
            c.Final(1, "Before.");
            rec.UntilCount(CaptionEventKind.Final, 1);
            Nonsense[what](c);
            Welcome(2).Final(1, "After.");
            rec.UntilCount(CaptionEventKind.Final, 2);
            Assert.Equal(new[] { "Before.", "After." }, rec.All.Select(e => e.Text));
        }

        // ---------------- stopping ----------------

        [Fact]
        public void Pause_ends_the_connection_and_resume_opens_a_new_one()
        {
            var c = Open();
            c.Final(1, "One.");
            rec.UntilCount(CaptionEventKind.Final, 1);
            source.Stop();
            Assert.True(c.Ended.Wait(5000));
            Assert.False(audio.Started);
            Assert.True(server.NobodyComes(200));
            source.Stop(); // twice does no harm
            source.Start();
            source.Start();
            Welcome(2).Final(1, "Two.");
            rec.UntilCount(CaptionEventKind.Final, 2);
            Assert.Equal(new[] { 1, 2 }, rec.All.Select(e => e.Id));
            Assert.Equal(
                new[] { SourceState.Connecting, SourceState.Listening, SourceState.Stopped, SourceState.Connecting, SourceState.Listening },
                rec.States
            );
            Assert.Equal(2, server.Requests);
        }

        [Fact]
        public void A_quick_stop_ends_with_stopped()
        {
            for (int i = 0; i < 20; i++)
            {
                source = Create();
                rec = new Recorder(source);
                source.Start();
                source.Stop();
                Thread.Sleep(5);
                Assert.Equal(new[] { SourceState.Connecting, SourceState.Stopped }, rec.States);
                source.Dispose();
            }
        }

        [Fact]
        public void An_old_connection_that_ends_late_does_not_silence_the_new_one()
        {
            using (var held = new ManualResetEventSlim())
            using (var holding = new ManualResetEventSlim())
            {
                int first = 0;
                Start(log: m =>
                {
                    if (Interlocked.Increment(ref first) == 1)
                    {
                        holding.Set();
                        held.Wait(10_000);
                    }
                });
                Welcome(1).Cut();
                Assert.True(holding.Wait(5000)); // the old connection is about to clean up after itself
                source.Stop();
                source.Start();
                var c = Welcome(2);
                held.Set();
                Thread.Sleep(200);
                audio.Say(0.1);
                Assert.Equal(3200, c.NextSound().Length);
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Closing_leaves_nothing_running(bool stuck)
        {
            var old = OpenAndClose(stuck);
            // a loop or thread that still runs would keep the object alive
            for (int i = 0; i < 100 && old.IsAlive; i++)
            {
                Thread.Sleep(50);
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            Assert.False(old.IsAlive);
            Assert.Equal(1, server.Knocks);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        WeakReference OpenAndClose(bool stuck)
        {
            var c = Open();
            if (stuck)
            {
                c.Reading.Reset(); // the network takes nothing more: the app waits in the middle of sending
                for (int i = 0; i < 20; i++)
                {
                    audio.Say(20);
                    Thread.Sleep(10);
                }
            }
            var s = source;
            source = null;
            rec = null;
            s.Dispose();
            Assert.False(audio.Started);
            c.Reading.Set();
            Assert.True(c.Ended.Wait(5000));
            if (stuck)
                Assert.InRange(c.Messages.Count, 1, 2000); // of 4000: it really was stuck
            return new WeakReference(s);
        }
    }
}
