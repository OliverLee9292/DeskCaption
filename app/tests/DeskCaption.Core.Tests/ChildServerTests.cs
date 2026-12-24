using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Engine;
using DeskCaption.Models;
using DeskCaption.Platform;
using DeskCaption.Speech;
using Xunit;

namespace DeskCaption.Tests
{
    /// A stand-in for llama-server and whisper-server, compiled when the tests run. Text files next to it say how it behaves: how long it loads,
    /// which device breaks, what it answers. It writes down how it was started.
    static class FakeProgram
    {
        const string Source =
            @"
using System; using System.Collections; using System.Diagnostics; using System.IO; using System.Linq; using System.Net; using System.Net.Sockets; using System.Text; using System.Threading;
static class Program
{
    static readonly string Here = AppDomain.CurrentDomain.BaseDirectory;
    static string Setting(string name, string other) { string f = Path.Combine(Here, name + "".txt""); return File.Exists(f) ? File.ReadAllText(f) : other; }
    static string After(string[] a, string name) { int i = Array.IndexOf(a, name); return i >= 0 && i + 1 < a.Length ? a[i + 1] : """"; }

    // a virus scanner may hold a new file for a moment
    static void Patiently(Action write) { for (int i = 0; ; i++) try { write(); return; } catch (Exception e) { if (i >= 100 || !(e is IOException || e is UnauthorizedAccessException)) throw; Thread.Sleep(20); } }

    static int Main(string[] a)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        if (a.Contains(""--list-devices"")) { File.WriteAllText(Path.Combine(Here, ""list.pid""), Process.GetCurrentProcess().Id.ToString()); Thread.Sleep(int.Parse(Setting(""list-ms"", ""0""))); Console.Write(Setting(""devices"", ""Available devices:\n"")); Console.Out.Flush(); return int.Parse(Setting(""list-exit"", ""0"")); }
        Patiently(() => File.WriteAllLines(Path.Combine(Here, ""environment.txt""), Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().Select(e => e.Key + ""="" + e.Value)));
        Patiently(() => File.AppendAllText(Path.Combine(Here, ""starts.log""), Process.GetCurrentProcess().Id + ""\u001f"" + Environment.CurrentDirectory + ""\u001f"" + string.Join(""\u001f"", a) + ""\n""));
        string device = After(a, ""--device""), whisper = After(a, ""--request-path"");
        if (device.Length > 0 && Setting(""no-start-on"", """") == device) { Console.Error.WriteLine(""ggml_vulkan: no such luck""); return 5; }
        for (int i = 1, n = int.Parse(Setting(""flood"", ""0"")); i <= n; i++) Console.Error.WriteLine(""line "" + i + new string('.', 100));
        if (After(a, ""--port"") == """") { Thread.Sleep(60000); return 0; }
        var clock = Stopwatch.StartNew();
        var listener = new TcpListener(IPAddress.Loopback, int.Parse(After(a, ""--port"")));
        listener.Start();
        while (true)
        {
            var c = listener.AcceptTcpClient();
            new Thread(() => { try { Serve(c, device, whisper, clock); } catch (IOException) { } finally { c.Close(); } }) { IsBackground = true }.Start();
        }
    }

    static int arrived;
    static readonly object writing = new object();

    static void Serve(TcpClient c, string device, string whisper, Stopwatch clock)
    {
        var s = c.GetStream();
        while (true)
        {
            var head = new StringBuilder();
            while (!head.ToString().EndsWith(""\r\n\r\n"")) { int b = s.ReadByte(); if (b < 0) return; head.Append((char)b); }
            var lines = head.ToString().Split(new[] { ""\r\n"" }, StringSplitOptions.None);
            string path = lines[0].Split(' ')[1], length = lines.FirstOrDefault(l => l.StartsWith(""Content-Length:"", StringComparison.OrdinalIgnoreCase));
            var sent = new byte[length == null ? 0 : int.Parse(length.Substring(15))];
            for (int i = 0; i < sent.Length; i++) sent[i] = (byte)s.ReadByte();
            int status = 200;
            string body = ""{}"";
            if (whisper.Length > 0 && !path.StartsWith(whisper + ""/"")) status = 404;
            else if (whisper.Length > 0 && path == whisper + ""/inference"") { File.WriteAllBytes(Path.Combine(Here, ""form.bin""), sent); body = Setting(""whisper"", ""{}""); }
            else if (path == whisper + ""/health"") { if (clock.ElapsedMilliseconds < int.Parse(Setting(""load-ms"", ""0""))) status = 503; }
            else if (!lines.Contains(""Authorization: Bearer "" + Environment.GetEnvironmentVariable(""LLAMA_API_KEY""))) status = 401;
            else
            {
                lock (writing) File.AppendAllText(Path.Combine(Here, ""requests.log""), device + "" "" + path + ""\n"");
                Interlocked.Increment(ref arrived);
                SpinWait.SpinUntil(() => arrived >= int.Parse(Setting(""together"", ""1"")), 10000);
                if (Setting(""crash-on"", """") == device && File.ReadAllLines(Path.Combine(Here, ""starts.log"")).Length <= int.Parse(Setting(""crash-starts"", ""99""))) Environment.Exit(unchecked((int)0xC0000005));
                body = path.EndsWith(""/transcriptions"") ? ""{\""text\"":\"""" + Setting(""speech"", ""The Internet combines elements of both mass and interpersonal communication."") + ""\""}""
                    : ""{\""choices\"":[{\""message\"":{\""content\"":\"""" + Setting(""translation"", ""\uC778\uD130\uB137\uC740 \uD06C\uB2E4."") + ""\""}}]}"";
            }
            var data = Encoding.UTF8.GetBytes(body);
            var answer = Encoding.ASCII.GetBytes(""HTTP/1.1 "" + status + "" X\r\nContent-Type: application/json\r\nContent-Length: "" + data.Length + ""\r\n\r\n"").Concat(data).ToArray();
            s.Write(answer, 0, answer.Length);
        }
    }
}";

        static readonly Lazy<byte[]> Exe = new Lazy<byte[]>(() =>
        {
            using (var t = new TempFolder())
                return File.ReadAllBytes(Compile(Source, t["program.exe"]));
        });

        public static string PutInto(string folder, string name = "llama-server.exe")
        {
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, name);
            File.WriteAllBytes(path, Exe.Value);
            return path;
        }

        /// What it wrote so far; it may be writing just now.
        public static string[] Lines(string file)
        {
            if (!File.Exists(file))
                return new string[0];
            for (int i = 0; ; i++)
                try
                {
                    using (var r = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
                        return r.ReadToEnd().Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                }
                catch (IOException) when (i < 50)
                {
                    Thread.Sleep(10);
                } // it does not share the file while it writes
        }

        /// Changes how it behaves; it may be reading the file just now.
        public static void Write(string file, string value)
        {
            for (int i = 0; ; i++)
                try
                {
                    File.WriteAllText(file, value);
                    return;
                }
                catch (IOException) when (i < 50)
                {
                    Thread.Sleep(10);
                }
        }

        /// With the C# compiler that is part of Windows' .NET Framework.
        public static string Compile(string source, string exe, params string[] references)
        {
            using (var c = new Microsoft.CSharp.CSharpCodeProvider())
            {
                var r = c.CompileAssemblyFromSource(
                    new CompilerParameters(new[] { "System.dll", "System.Core.dll" }.Concat(references).ToArray(), exe)
                    {
                        GenerateExecutable = true,
                    },
                    source
                );
                if (r.Errors.HasErrors)
                    throw new InvalidOperationException(string.Join(Environment.NewLine, r.Errors.Cast<CompilerError>()));
            }
            return exe;
        }
    }

    /// The model folder of the app with a stand-in engine and models of a few bytes.
    sealed class FakeModels : IDisposable
    {
        public const string Card = "NVIDIA GeForce RTX 3050 Laptop GPU";
        readonly TempFolder folder = new TempFolder();
        public readonly Catalog Catalog;
        public readonly Hardware Hardware = new Hardware
        {
            Memory = 16L << 30,
            Cores = 8,
            Vulkan = true,
            Gpus =
            {
                new Gpu
                {
                    Name = Card,
                    VendorId = 0x10DE,
                    DedicatedMemory = 6L << 30,
                },
            },
        };
        public string Home => folder.Path;
        public string Engine => Path.Combine(Home, "engines", "llama-x64");

        public FakeModels(params string[] installed)
        {
            Package Model(string id, PackageKind kind, int files) =>
                new Package
                {
                    Id = id,
                    Name = id,
                    Kind = kind,
                    Engine = "llama",
                    Memory = 1 << 20,
                    Files = Enumerable.Range(0, files).Select(i => new ModelFile { Name = id + i + ".gguf", Size = 4 }).ToArray(),
                };
            Catalog = new Catalog
            {
                Packages = new[]
                {
                    new Package
                    {
                        Id = "llama-x64",
                        Name = "llama.cpp test",
                        Kind = PackageKind.Engine,
                    },
                    Model("speech-nano", PackageKind.Speech, 2),
                    Model("translate-small", PackageKind.Translation, 1),
                },
            };
            FakeProgram.PutInto(Engine);
            File.WriteAllText(Path.Combine(Engine, "installed.txt"), "llama-server.exe");
            Set("devices", $"Available devices:\r\n  Vulkan0: {Card} (6000 MiB, 5000 MiB free)\r\n");
            foreach (var id in installed)
            {
                Directory.CreateDirectory(Path.Combine(Home, "models", id));
                foreach (var f in Catalog.Require(id).Files)
                    File.WriteAllBytes(Path.Combine(Home, "models", id, f.Name), new byte[f.Size]);
            }
        }

        public Store Store => new Store(Home);

        public void Set(string name, string value) => FakeProgram.Write(Path.Combine(Engine, name + ".txt"), value);

        string[] Lines(string file) => FakeProgram.Lines(Path.Combine(Engine, file));

        /// The device of every start, and of every request.
        public string[] Starts =>
            Lines("starts.log").Select(l => l.Split('\u001f')).Select(a => a[Array.IndexOf(a, "--device") + 1]).ToArray();
        public string[] Requests => Lines("requests.log").Select(l => l.Split(' ')[0]).ToArray();

        public void Dispose() => folder.Dispose();
    }

    /// Real processes: a small program compiled for the test instead of a model server.
    public class ChildServerTests : IDisposable
    {
        readonly TempFolder t = new TempFolder();
        readonly List<string> log = new List<string>();
        static readonly HttpClient Http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };

        ChildServer Server(Func<int, IEnumerable<string>> arguments = null, Func<int, CancellationToken, Task<bool>> ready = null) =>
            new ChildServer(
                "test server",
                FakeProgram.PutInto(t.Path),
                arguments ?? (port => new[] { "--port", port.ToString() }),
                ready ?? Answers,
                m =>
                {
                    lock (log)
                        log.Add(m);
                }
            )
            {
                StartTimeout = TimeSpan.FromSeconds(20),
            };

        static async Task<bool> Answers(int port, CancellationToken ct)
        {
            try
            {
                using (var r = await Http.GetAsync($"http://127.0.0.1:{port}/health", ct))
                    return r.IsSuccessStatusCode;
            }
            catch (HttpRequestException)
            {
                return false;
            }
        }

        void Set(string name, string value) => FakeProgram.Write(t[name + ".txt"], value);

        /// Process id, working folder and arguments of every start.
        List<string[]> Starts => FakeProgram.Lines(t["starts.log"]).Select(l => l.Split('\u001f')).ToList();

        static bool Alive(string pid)
        {
            try
            {
                using (var p = Process.GetProcessById(int.Parse(pid)))
                    return !p.HasExited;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        static bool Ends(string pid) => SpinWait.SpinUntil(() => !Alive(pid), 5000);

        public void Dispose() => t.Dispose();

        [Fact]
        public async Task Runs_until_stopped_and_starts_again_after_it_died()
        {
            using (var s = Server())
            {
                Assert.False(s.Running);
                await s.EnsureAsync(CancellationToken.None);
                await s.EnsureAsync(CancellationToken.None); // already there
                Assert.True(s.Running);
                string first = Assert.Single(Starts)[0];
                using (var p = Process.GetProcessById(int.Parse(first)))
                {
                    Assert.Equal(ProcessPriorityClass.BelowNormal, p.PriorityClass);
                    p.Kill();
                    p.WaitForExit();
                }
                Assert.False(s.Running);
                await s.EnsureAsync(CancellationToken.None);
                Assert.True(await Answers(s.Port, CancellationToken.None));
                Assert.Equal(2, Starts.Count);
                s.Stop();
                Assert.False(s.Running);
                Assert.True(Ends(Starts[1][0]));
                s.Stop(); // twice does no harm
            }
        }

        [Fact]
        public async Task Arguments_and_surroundings_arrive_as_given()
        {
            var odd = new[]
            {
                "plain",
                "two words",
                "",
                "say \"hi\"",
                @"C:\folder\",
                @"C:\my folder\",
                @"back\\slashes\""",
                "tab\there",
                "100%",
                "a&b|c>d^e",
            };
            Environment.SetEnvironmentVariable("LC_TEST_REMOVE", "1");
            Environment.SetEnvironmentVariable("LC_TEST_KEEP", "1");
            Directory.CreateDirectory(t["elsewhere"]);
            using (var s = Server(port => new[] { "--port", port.ToString() }.Concat(odd)))
            {
                s.WorkingDirectory = t["elsewhere"];
                s.Environment["LC_TEST_OWN"] = "한글 값";
                s.RemoveEnvironment = n => n == "LC_TEST_REMOVE";
                await s.EnsureAsync(CancellationToken.None);
                Assert.Equal(t["elsewhere"], Starts[0][1]);
                Assert.Equal(odd, Starts[0].Skip(4));
                var env = File.ReadAllLines(t["environment.txt"]);
                Assert.Contains("LC_TEST_KEEP=1", env);
                Assert.Contains("LC_TEST_OWN=한글 값", env);
                Assert.Contains("GGML_NO_BACKTRACE=1", env);
                Assert.Contains(env, e => e.StartsWith("VK_LOADER_LAYERS_DISABLE=", StringComparison.Ordinal));
                Assert.DoesNotContain(env, e => e.StartsWith("LC_TEST_REMOVE", StringComparison.Ordinal));
            }
        }

        [Fact]
        public async Task A_talkative_program_is_not_held_up_and_its_last_words_are_kept()
        {
            Set("flood", "5000"); // more than a pipe holds
            using (var s = Server())
            {
                await s.EnsureAsync(CancellationToken.None);
                Assert.True(SpinWait.SpinUntil(() => s.LastOutput.Contains("line 5000."), 5000));
                Assert.Equal(60, s.LastOutput.Split('\n').Length);
            }
        }

        [Fact]
        public async Task A_start_that_was_given_up_leaves_nothing_that_looks_ready()
        {
            Set("load-ms", "60000");
            using (var s = Server())
            using (var stop = new CancellationTokenSource())
            {
                var start = s.EnsureAsync(stop.Token);
                Assert.True(SpinWait.SpinUntil(() => Starts.Count == 1, 10_000));
                stop.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
                Assert.False(s.Running); // it was still loading: whoever asks next must wait for it, not send to it
                Set("load-ms", "0");
                await s.EnsureAsync(CancellationToken.None);
                Assert.True(await Answers(s.Port, CancellationToken.None));
            }
        }

        [Fact]
        public async Task Another_program_on_the_same_port_is_noticed()
        {
            var strangers = new List<TcpListener>();
            try
            {
                Task<bool> StrangerAnswers(int port, int until)
                {
                    if (strangers.Count < until)
                    {
                        var l = new TcpListener(IPAddress.Loopback, port);
                        l.Start();
                        strangers.Add(l);
                    }
                    return Task.FromResult(true);
                }
                using (var s = Server(port => new string[0], (port, ct) => StrangerAnswers(port, 1)))
                {
                    await s.EnsureAsync(CancellationToken.None);
                    Assert.NotEqual(((IPEndPoint)strangers[0].LocalEndpoint).Port, s.Port);
                    Assert.Contains(log, m => m.Contains("also used by another program"));
                }
                using (var s = Server(port => new string[0], (port, ct) => StrangerAnswers(port, 99)))
                {
                    var e = await Assert.ThrowsAsync<ServiceException>(() => s.EnsureAsync(CancellationToken.None));
                    Assert.Equal(ErrorCodes.ModelFailed, e.Code);
                    Assert.False(s.Running);
                }
            }
            finally
            {
                foreach (var l in strangers)
                    l.Stop();
            }
        }

        [Theory]
        [InlineData(
            "starts.log",
            "var s = new DeskCaption.Platform.ChildServer(\"x\", a[0], port => new string[0], (port, ct) => Task.FromResult(Told(a[1])), null); s.EnsureAsync(CancellationToken.None).GetAwaiter().GetResult();"
        )]
        [InlineData(
            "list.pid",
            "Task.Run(() => DeskCaption.Local.Devices.List(a[0], new DeskCaption.Platform.Hardware(), null)); SpinWait.SpinUntil(() => Told(a[1]));"
        )] // a graphics driver hangs
        public void Ends_with_the_app_even_when_the_app_is_killed(string tells, string starts)
        {
            string core = Path.Combine(t.Path, "DeskCaption.Core.dll"),
                program = FakeProgram.PutInto(t["program"]);
            FakeProgram.Write(Path.Combine(t["program"], "list-ms.txt"), "60000");
            File.Copy(typeof(ChildServer).Assembly.Location, core);
            string app = FakeProgram.Compile(
                @"
using System; using System.Diagnostics; using System.IO; using System.Threading; using System.Threading.Tasks;
static class App
{
    static bool Told(string file) { return File.Exists(file) && new FileInfo(file).Length > 0; }

    static void Main(string[] a)
    {
        "
                    + starts
                    + @"
        Process.GetCurrentProcess().Kill();
    }
}",
                t["app.exe"],
                core
            );
            using (
                var p = Process.Start(
                    new ProcessStartInfo(app, $"\"{program}\" \"{t["program"]}\\{tells}\"")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    }
                )
            )
            {
                Assert.True(p.WaitForExit(20_000));
                Assert.True(Ends(FakeProgram.Lines(Path.Combine(t["program"], tells)).Single().Split('\u001f')[0]));
            }
        }
    }
}
