using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using DeskCaption.Engine;
using DeskCaption.Platform;
using DeskCaption.Speech;

namespace DeskCaption.Local
{
    /// A graphics device as llama.cpp names it. The number behind "Vulkan" can change after a driver update or docking, so
    /// choices are remembered by Name.
    public sealed class Device
    {
        public string Id,
            Name;

        /// As reported; "free" is unreliable with Vulkan (it ignores other programs), so a test run decides, not this number.
        public long Memory;
        public bool Integrated;

        public override string ToString() => $"{Id} ({Name})";
    }

    public static class Devices
    {
        public const string Cpu = "cpu";
        static readonly ConcurrentDictionary<string, List<Device>> Known = new ConcurrentDictionary<string, List<Device>>(
            StringComparer.OrdinalIgnoreCase
        );
        static readonly Regex Line = new Regex(@"^\s{2}(\S+): (.+) \((\d+) MiB, (\d+) MiB free\)\s*$", RegexOptions.Multiline);

        /// Asks the engine itself: what it does not list, it cannot use. Empty when there is only the processor.
        public static List<Device> List(string llamaServer, Hardware hardware, Action<string> log = null) =>
            Known.GetOrAdd(llamaServer, _ =>
            {
                string text = Run(llamaServer, "--list-devices", TimeSpan.FromSeconds(60), out int code);
                if (code != 0)
                    throw ChildServer.Explain("llama-server", unchecked((uint)code), text);
                var list = Parse(text, hardware);
                log?.Invoke("devices: " + (list.Count == 0 ? "processor only" : string.Join(", ", list)));
                return list;
            });

        internal static List<Device> Parse(string text, Hardware hardware) =>
            Line.Matches(text.Replace("\r", ""))
                .Cast<Match>()
                .Select(m => new Device
                {
                    Id = m.Groups[1].Value,
                    Name = m.Groups[2].Value,
                    Memory = long.Parse(m.Groups[3].Value) << 20,
                    Integrated = hardware.Gpus.Any(g =>
                        g.IsIntegrated && string.Equals(g.Name.Trim(), m.Groups[2].Value.Trim(), StringComparison.OrdinalIgnoreCase)
                    ),
                })
                .ToList();

        public static void Forget() => Known.Clear();

        /// Settings for a llama.cpp of the user's own. The list and the servers must agree, or device 0 would be another card in each.
        /// One stays: it hides a graphics card that must not be used.
        internal static bool IsForeignSetting(string n) =>
            (n.StartsWith("LLAMA_", StringComparison.OrdinalIgnoreCase) || n.StartsWith("GGML_", StringComparison.OrdinalIgnoreCase))
            && !n.Equals("GGML_VK_VISIBLE_DEVICES", StringComparison.OrdinalIgnoreCase);

        static string Run(string exe, string arguments, TimeSpan limit, out int code)
        {
            var info = new ProcessStartInfo(exe, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetDirectoryName(exe),
            };
            foreach (var n in info.EnvironmentVariables.Keys.Cast<string>().Where(IsForeignSetting).ToList())
                info.EnvironmentVariables.Remove(n);
            if (!info.EnvironmentVariables.ContainsKey("VK_LOADER_LAYERS_DISABLE"))
                info.EnvironmentVariables["VK_LOADER_LAYERS_DISABLE"] = "~implicit~"; // as in ChildServer
            var output = new StringBuilder();
            using (var p = new Process { StartInfo = info })
            {
                p.OutputDataReceived += (s, e) =>
                {
                    if (e.Data != null)
                        lock (output)
                            output.AppendLine(e.Data);
                };
                p.ErrorDataReceived += (s, e) => { };
                ChildServer.QuietErrors();
                try
                {
                    p.Start();
                }
                catch (System.ComponentModel.Win32Exception e)
                {
                    throw ChildServer.CannotStart(Path.GetFileName(exe), e);
                }
                ChildServer.EndWithApp(p, Log.Write); // a graphics driver may hang in it
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit((int)limit.TotalMilliseconds))
                {
                    try
                    {
                        p.Kill();
                    }
                    catch (InvalidOperationException) { }
                    throw new ServiceException(ErrorCodes.ModelFailed, "the engine did not list its devices in time");
                }
                p.WaitForExit(); // also waits for the last output lines
                code = p.ExitCode;
                lock (output)
                    return output.ToString();
            }
        }
    }
}
