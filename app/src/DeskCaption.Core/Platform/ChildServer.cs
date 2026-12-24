using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Engine;
using DeskCaption.Speech;

namespace DeskCaption.Platform
{
    /// A model server (whisper-server, llama-server) running hidden next to the app on 127.0.0.1. It is a separate process
    /// so a graphics driver crash costs a restart instead of the captions, and it is tied to the app with a Windows job
    /// object so nothing keeps running or holding memory after the app ends, however it ends.
    public sealed class ChildServer : IDisposable
    {
        readonly string name,
            exe;
        readonly Func<int, IEnumerable<string>> arguments;
        readonly Func<int, CancellationToken, Task<bool>> isReady;
        readonly Action<string> log;
        readonly object gate = new object();
        readonly Queue<string> tail = new Queue<string>(); // last output lines: the reason when it fails
        Process process;

        public int Port { get; private set; }
        public string Url => $"http://127.0.0.1:{Port}";
        public string WorkingDirectory { get; set; }
        public TimeSpan StartTimeout { get; set; } = TimeSpan.FromMinutes(3);
        public Dictionary<string, string> Environment { get; } = new Dictionary<string, string>();

        /// How long to wait for the last lines of a program that has ended, which say why. Usually they are there at once, but
        /// another program that it started may keep the output open.
        internal TimeSpan LastWords = TimeSpan.FromSeconds(3);

        /// Inherited variables the program must not see.
        public Func<string, bool> RemoveEnvironment { get; set; }

        /// <param name="arguments">Command line for a port. Use paths relative to WorkingDirectory: these programs read
        /// their command line in the system code page, so a user folder like C:\Users\홍길동 must not appear in it.</param>
        public ChildServer(
            string name,
            string exe,
            Func<int, IEnumerable<string>> arguments,
            Func<int, CancellationToken, Task<bool>> isReady,
            Action<string> log = null
        )
        {
            this.name = name;
            this.exe = exe;
            this.arguments = arguments;
            this.isReady = isReady;
            this.log = log ?? (_ => { });
        }

        internal int ProcessId
        {
            get
            {
                lock (gate)
                    return process.Id;
            }
        }
        public bool Running
        {
            get
            {
                lock (gate)
                    return process != null && !process.HasExited;
            }
        }

        /// Started, loaded and answering.
        public bool Ready
        {
            get
            {
                lock (gate)
                    return answered && process != null && !process.HasExited;
            }
        }
        bool answered;
        public string LastOutput
        {
            get
            {
                lock (tail)
                    return string.Join(System.Environment.NewLine, tail);
            }
        }

        /// Starts the server if it is not running and waits until it answers. Throws ServiceException.
        public async Task EnsureAsync(CancellationToken ct)
        {
            if (Ready)
                return;
            try
            {
                await StartAsync(ct);
            }
            catch (OperationCanceledException)
            {
                Stop();
                throw;
            } // still loading: it must not look ready to the next one who asks
        }

        async Task StartAsync(CancellationToken ct)
        {
            var clock = Stopwatch.StartNew();
            var p = Launch();
            int strangers = 0; // the port was free a moment ago, and yet another program has it now
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (p.HasExited)
                {
                    // with a time limit of its own it would not wait for the output
                    await Task.WhenAny(Task.Run(() => p.WaitForExit()), Task.Delay(LastWords));
                    if (LastOutput.IndexOf("couldn't bind", StringComparison.OrdinalIgnoreCase) < 0 || ++strangers == 3)
                        throw Failure(p);
                    log($"{name}: port {Port} was taken, using another one");
                    p = Launch();
                    continue;
                }
                if (await isReady(Port, ct))
                {
                    if (Listeners.OnlyOne(Port, p.Id))
                        break;
                    // these servers share a port instead of refusing it: another program may be the one that answers
                    log($"{name}: port {Port} is also used by another program, taking another one");
                    if (++strangers == 3)
                    {
                        Stop();
                        throw new ServiceException(ErrorCodes.ModelFailed, name + ": no port of its own");
                    }
                    Stop();
                    p = Launch();
                    continue;
                }
                if (clock.Elapsed > StartTimeout)
                {
                    Stop();
                    throw new ServiceException(ErrorCodes.ModelFailed, $"{name} did not become ready in {StartTimeout.TotalSeconds:F0} s");
                }
                await Task.Delay(100, ct);
            }
            lock (gate)
                answered = process == p;
            log($"{name} ready in {clock.Elapsed.TotalSeconds:F1} s on port {Port}");
        }

        Process Launch()
        {
            lock (gate)
            {
                lock (tail)
                    tail.Clear();
                answered = false;
                if (!File.Exists(exe))
                    throw new ServiceException(ErrorCodes.ModelMissing, $"{name}: {Path.GetFileName(exe)} is missing");
                Port = FreePort();
                log($"{name} starts on port {Port}");
                var info = new ProcessStartInfo(exe, string.Join(" ", arguments(Port).Select(Quote)))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    WorkingDirectory = WorkingDirectory ?? Path.GetDirectoryName(exe),
                };
                if (RemoveEnvironment != null)
                    foreach (var n in info.EnvironmentVariables.Keys.Cast<string>().Where(RemoveEnvironment).ToList())
                        info.EnvironmentVariables.Remove(n);
                if (!info.EnvironmentVariables.ContainsKey("VK_LOADER_LAYERS_DISABLE"))
                    // game overlays and screen recorders hook into graphics programs and crash them
                    info.EnvironmentVariables["VK_LOADER_LAYERS_DISABLE"] = "~implicit~";
                info.EnvironmentVariables["GGML_NO_BACKTRACE"] = "1"; // after a crash: end at once instead of looking for a debugger
                foreach (var kv in Environment)
                    info.EnvironmentVariables[kv.Key] = kv.Value;
                var p = new Process { StartInfo = info };
                // both pipes are drained all the time: a full pipe would stop the server
                p.OutputDataReceived += (s, e) => Keep(e.Data);
                p.ErrorDataReceived += (s, e) => Keep(e.Data);
                QuietErrors();
                try
                {
                    p.Start();
                }
                catch (System.ComponentModel.Win32Exception e)
                {
                    throw CannotStart(name, e);
                }
                EndWithApp(p, log);
                try
                {
                    p.PriorityClass = ProcessPriorityClass.BelowNormal;
                    FullSpeed(p.Handle);
                }
                catch (Exception) { } // the video being captioned comes first
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                return process = p;
            }
        }

        void Keep(string line)
        {
            if (line == null)
                return;
            lock (tail)
            {
                tail.Enqueue(line);
                while (tail.Count > 60)
                    tail.Dequeue();
            }
        }

        ServiceException Failure(Process p)
        {
            string output = LastOutput;
            log($"{name} exited with code 0x{p.ExitCode:X8}:{System.Environment.NewLine}{output}");
            return Explain(name, unchecked((uint)p.ExitCode), output);
        }

        internal static void EndWithApp(Process p, Action<string> log) => Job.Add(p, log);

        /// A crash of the server ends it silently instead of showing Windows' error box over the video.
        internal static void QuietErrors() => SetErrorMode(SetErrorMode(0) | 0x8003); // critical errors, crash box, missing files

        [DllImport("kernel32.dll")]
        static extern uint SetErrorMode(uint mode);

        internal static ServiceException CannotStart(string name, System.ComponentModel.Win32Exception e)
        {
            // 2 file gone, 225/226 virus scanner, 193/1392/1393 file damaged; 5, 577, 1260, 4551, 4556: policy or Smart App Control
            int n = e.NativeErrorCode;
            return new ServiceException(
                n == 2 || n == 225 || n == 226 || n == 193 || n == 1392 || n == 1393
                    ? ErrorCodes.RuntimeRemoved
                    : ErrorCodes.RuntimeBlocked,
                $"{name} could not start: {e.Message} ({n})",
                inner: e
            );
        }

        internal static ServiceException Explain(string name, uint code, string output)
        {
            string low = output.ToLowerInvariant();
            bool memory = new[]
            {
                "out of memory",
                "erroroutofdevicememory",
                "failed to allocate",
                "unable to allocate",
                "insufficient memory",
                "bad allocation",
            }.Any(low.Contains);
            if (memory)
                return new ServiceException(ErrorCodes.OutOfMemory, $"{name}: not enough memory");
            if (code == 0xC0000022 || code == 0xC0E90002)
                return new ServiceException(ErrorCodes.RuntimeBlocked, $"{name} was blocked by Windows (0x{code:X8})");
            // the same on every device: do not hide it behind a second try on the processor
            if (
                new[] { "no such file", "failed to open", "invalid magic", "not within the file bounds", "failed to read" }.Any(
                    low.Contains
                )
            )
                return new ServiceException(ErrorCodes.ModelMissing, $"{name}: the model file cannot be read");
            if (code == 0xC0000135 || code == 0xC0000139 || code == 0xC0000142)
                return new ServiceException(ErrorCodes.RuntimeMissing, $"{name}: a Windows component is missing or too old (0x{code:X8})");
            // a crash while an old Windows component is here: that is the likely reason, and one the user can do something about
            if (code >= 0xC0000000 && Local.VcRuntime.Problem(System.Environment.SystemDirectory) is string old)
                return new ServiceException(ErrorCodes.RuntimeMissing, $"{name} stopped (0x{code:X8}); {old}");
            if (code == 0xC000007B || code == 0xC000012F || code == 0xC0000221)
                return new ServiceException(ErrorCodes.RuntimeRemoved, $"{name}: a program file is damaged (0x{code:X8})");
            return new ServiceException(ErrorCodes.ModelFailed, $"{name} stopped (0x{code:X8})");
        }

        /// Windows slows down programs without a window on battery; captions need the full speed.
        static void FullSpeed(IntPtr process)
        {
            var s = new POWER_THROTTLING
            {
                Version = 1,
                ControlMask =
                    1 /* execution speed */
                ,
                StateMask = 0,
            };
            try
            {
                SetProcessInformation(
                    process,
                    4 /* ProcessPowerThrottling */
                    ,
                    ref s,
                    Marshal.SizeOf(s)
                );
            }
            catch (EntryPointNotFoundException) { }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct POWER_THROTTLING
        {
            public uint Version,
                ControlMask,
                StateMask;
        }

        [DllImport("kernel32.dll")]
        static extern bool SetProcessInformation(IntPtr process, int what, ref POWER_THROTTLING info, int size);

        static class Listeners
        {
            [DllImport("iphlpapi.dll")]
            static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int kind, int reserved);

            /// The process is the only one listening on the port. True as well when Windows cannot tell.
            public static bool OnlyOne(int port, int pid)
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    int n = 0;
                    GetExtendedTcpTable(
                        IntPtr.Zero,
                        ref n,
                        false,
                        2 /* IPv4 */
                        ,
                        3 /* listeners with their process */
                        ,
                        0
                    );
                    IntPtr b = Marshal.AllocHGlobal(n += 24 * 16); // room for listeners that appear meanwhile
                    try
                    {
                        if (GetExtendedTcpTable(b, ref n, false, 2, 3, 0) != 0)
                            continue;
                        for (int i = 0, c = Marshal.ReadInt32(b); i < c; i++)
                        {
                            int row = 4 + i * 24,
                                p = Marshal.ReadInt32(b, row + 8);
                            if ((((p & 0xff) << 8) | ((p >> 8) & 0xff)) == port && Marshal.ReadInt32(b, row + 20) != pid)
                                return false;
                        }
                        return true;
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(b);
                    }
                }
                return true;
            }
        }

        public void Stop()
        {
            Process p;
            lock (gate)
            {
                p = process;
                process = null;
            }
            if (p == null)
                return;
            try
            {
                if (!p.HasExited)
                {
                    p.Kill();
                    p.WaitForExit(5000);
                }
            }
            catch (Exception e)
            {
                log($"{name} stop: {e.Message}");
            }
            p.Dispose();
        }

        public void Dispose() => Stop();

        static readonly Random Ports = new Random(Guid.NewGuid().GetHashCode());

        /// Not from the range Windows hands out by itself (49152 and up, one after another): between this look and the start of
        /// the server, any outgoing connection, even the first question whether the server is ready, could take the port.
        static int FreePort()
        {
            for (int i = 0; ; i++)
            {
                int port = 0;
                if (i < 50)
                    lock (Ports)
#pragma warning disable CA5394 // which port does not matter; the key that protects it comes from the random numbers for secrets
                        port = Ports.Next(20000, 45000);
#pragma warning restore CA5394
                var l = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
                try
                {
                    l.Start();
                    return ((IPEndPoint)l.LocalEndpoint).Port;
                }
                catch (SocketException) when (i < 50) { } // in use, or reserved by Windows
                finally
                {
                    l.Stop();
                }
            }
        }

        /// Windows command-line quoting (CommandLineToArgvW rules).
        internal static string Quote(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0)
                return a;
            var sb = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in a)
            {
                if (c == '\\')
                {
                    slashes++;
                    continue;
                }
                sb.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
                slashes = 0;
                sb.Append(c);
            }
            return sb.Append('\\', slashes * 2).Append('"').ToString();
        }

        /// One job object for the app's lifetime; Windows ends its processes when the app's handle closes, even after a crash.
        static class Job
        {
            static IntPtr handle;
            static readonly object gate = new object();

            public static void Add(Process p, Action<string> log)
            {
                lock (gate)
                {
                    if (handle == IntPtr.Zero)
                    {
                        handle = CreateJobObject(IntPtr.Zero, null);
                        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                        info.Basic.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                        SetInformationJobObject(handle, 9, ref info, Marshal.SizeOf(info));
                    }
                    if (!AssignProcessToJobObject(handle, p.Handle))
                        log("could not tie the model server to the app: " + Marshal.GetLastWin32Error());
                }
            }

            [StructLayout(LayoutKind.Sequential)]
            struct IO_COUNTERS
            {
                public ulong A,
                    B,
                    C,
                    D,
                    E,
                    F;
            }

            [StructLayout(LayoutKind.Sequential)]
            struct JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                public long PerProcessUserTimeLimit,
                    PerJobUserTimeLimit;
                public uint LimitFlags;
                public UIntPtr MinWs,
                    MaxWs;
                public uint ActiveProcessLimit;
                public UIntPtr Affinity;
                public uint PriorityClass,
                    SchedulingClass;
            }

            [StructLayout(LayoutKind.Sequential)]
            struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                public JOBOBJECT_BASIC_LIMIT_INFORMATION Basic;
                public IO_COUNTERS Io;
                public UIntPtr ProcessMemory,
                    JobMemory,
                    PeakProcess,
                    PeakJob;
            }

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
            static extern IntPtr CreateJobObject(IntPtr attributes, string name);

            [DllImport("kernel32.dll")]
            static extern bool SetInformationJobObject(
                IntPtr job,
                int infoClass,
                ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info,
                int length
            );

            [DllImport("kernel32.dll", SetLastError = true)]
            static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        }
    }
}
