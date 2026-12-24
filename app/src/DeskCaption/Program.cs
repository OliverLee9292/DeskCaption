using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DeskCaption
{
    static class Program
    {
        static readonly Dictionary<string, Assembly> Loaded = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);

        [STAThread]
        static int Main(string[] args)
        {
#if !DEBUG
            if (Planted() is string file)
            {
                MessageBoxW(
                    IntPtr.Zero,
                    "프로그램 옆에 이 앱의 것이 아닌 파일이 있어 시작하지 않습니다. 이 파일을 지우거나 프로그램을 빈 폴더로 옮겨 다시 여세요.\n\nNot started: a file beside the program would run in its place. Delete that file, or move the program to an empty folder.\n\n"
                        + file,
                    "DeskCaption",
                    0x30
                );
                return 1;
            }
#endif
            AppDomain.CurrentDomain.AssemblyResolve += LoadEmbedded; // before anything that needs the libraries is compiled
            return Start(args);
        }

        /// .NET looks beside the exe before it asks LoadEmbedded, for the libraries and for translated resources in a folder like
        /// "ko", and Windows looks there first for some of its own libraries. In a folder full of downloads such a file can be
        /// somebody else's. (What Windows loads before Main cannot be checked here.)
        internal static string Planted(string home = null)
        {
            home = home ?? AppDomain.CurrentDomain.BaseDirectory;
            IEnumerable<string> Places(string folder, string name) =>
                new[] { name + ".dll", name + ".exe", Path.Combine(name, name + ".dll"), Path.Combine(name, name + ".exe") }.Select(n =>
                    Path.Combine(folder, n)
                );
            try
            {
                return typeof(Program)
                    .Assembly.GetManifestResourceNames()
                    .Where(n => n.StartsWith("lib/", StringComparison.Ordinal))
                    .SelectMany(n => Places(home, n.Substring(4, n.Length - 8)))
                    .Concat(Directory.EnumerateDirectories(home).SelectMany(d => Places(d, "DeskCaption.resources")))
                    .Concat(
                        Directory
                            .EnumerateFiles(home, "*.dll")
                            .Where(f => File.Exists(Path.Combine(Environment.SystemDirectory, Path.GetFileName(f))))
                    )
                    .FirstOrDefault(File.Exists);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return null;
            } // a folder that cannot be listed
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int MessageBoxW(IntPtr owner, string text, string title, uint kind);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static int Start(string[] args) => App.Run(args);

        /// The app is one file: its libraries are resources of the exe (see the project file) and are loaded from memory.
        static Assembly LoadEmbedded(object sender, ResolveEventArgs e)
        {
            string name = new AssemblyName(e.Name).Name;
            lock (Loaded)
            {
                if (Loaded.TryGetValue(name, out var known))
                    return known;
                using (var s = typeof(Program).Assembly.GetManifestResourceStream("lib/" + name + ".dll"))
                {
                    if (s == null)
                        return null;
                    var b = new byte[s.Length];
                    for (int at = 0, n; at < b.Length && (n = s.Read(b, at, b.Length - at)) > 0; )
                        at += n;
                    return Loaded[name] = Assembly.Load(b);
                }
            }
        }
    }
}
