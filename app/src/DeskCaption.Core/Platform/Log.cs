using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace DeskCaption.Platform
{
    /// %LOCALAPPDATA%\DeskCaption\app.log, rotated to app.log.1 at 1 MB. Holds events and timings, never caption text; keys
    /// and tokens are masked in case one ends up in an error message.
    public static class Log
    {
        static readonly object gate = new object();
        static readonly Regex Secret = new Regex(
            @"(?i)(bearer\s+|api[-_]?key[""'=:\s]+|token[""'=:\s]+|DeepL-Auth-Key\s+)[A-Za-z0-9_\-\.:]{8,}|\b(sk|gsk|xai|key|AIza|DESKCAPTION1)[-_A-Za-z0-9]{16,}",
            RegexOptions.Compiled | RegexOptions.CultureInvariant
        );

        public static string Mask(string s) => Secret.Replace(s ?? "", m => m.Groups[1].Value + "***");

        public static string[] Tail(int lines) => Tail(AppPaths.LogFile, lines);

        internal static string[] Tail(string file, int lines)
        {
            try
            {
                lock (gate)
                {
                    var all = File.ReadAllLines(file);
                    return all.Skip(Math.Max(0, all.Length - lines)).ToArray();
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return new string[0];
            }
        }

        public static void Write(string s) => Write(AppPaths.LogFile, s);

        internal static void Write(string file, string s)
        {
            try
            {
                lock (gate)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    var fi = new FileInfo(file);
                    if (fi.Exists && fi.Length > 1 << 20)
                    {
                        File.Delete(fi.FullName + ".1");
                        File.Move(fi.FullName, fi.FullName + ".1");
                    }
                    File.AppendAllText(file, DateTime.Now.ToString("s") + " " + Mask(s) + Environment.NewLine);
                }
            }
            catch (Exception) { } // logging must never break captions
        }
    }
}
