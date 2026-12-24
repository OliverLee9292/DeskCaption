using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using DeskCaption.Engine;
using DeskCaption.Net;
using DeskCaption.Speech;

namespace DeskCaption.Local
{
    /// The Visual C++ runtime the engines need. Most PCs have it from other programs; a fresh Windows does not, and an old one
    /// makes them crash. Only Microsoft's own installer can add it (administrator rights).
    public static class VcRuntime
    {
        static readonly Version Oldest = new Version(14, 40);
        static readonly string[] Files = { "msvcp140.dll", "vcruntime140.dll", "vcruntime140_1.dll" };

        public static bool Ok => Problem(Environment.SystemDirectory) == null;

        /// Null, or what is missing.
        internal static string Problem(string folder)
        {
            foreach (var f in Files)
            {
                string path = Path.Combine(folder, f);
                if (!File.Exists(path))
                    return f + " is missing";
                var v = FileVersionInfo.GetVersionInfo(path);
                if (new Version(v.FileMajorPart, v.FileMinorPart) < Oldest)
                    return $"{f} {v.FileVersion} is too old";
            }
            return null;
        }

        public static string Address(bool arm64) => "https://aka.ms/vc14/vc_redist." + (arm64 ? "arm64" : "x64") + ".exe";

        /// Downloads Microsoft's installer, checks Microsoft's signature on it and runs it (Windows asks for permission).
        /// False when the user said no.
        public static async Task<bool> InstallAsync(bool arm64, CancellationToken ct)
        {
            string file = Path.Combine(Path.GetTempPath(), "DeskCaption-vc_redist-" + Guid.NewGuid().ToString("N") + ".exe");
            Tls.Init();
            try
            {
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    limit.CancelAfter(TimeSpan.FromMinutes(5)); // for all of it, about 25 MB
                    using (var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan })
                    using (
                        var r = await http.GetAsync(Address(arm64), HttpCompletionOption.ResponseHeadersRead, limit.Token)
                            .ConfigureAwait(false)
                    )
                    using (limit.Token.Register(r.Dispose)) // the only way to end a read that hangs
                    {
                        if (!r.IsSuccessStatusCode || r.RequestMessage.RequestUri.Scheme != "https")
                            throw new ServiceException(ErrorCodes.DownloadBlocked, "HTTP " + (int)r.StatusCode);
                        using (var f = File.Create(file))
                            await r.Content.CopyToAsync(f).ConfigureAwait(false);
                        limit.Token.ThrowIfCancellationRequested();
                    }
                }
                if (!Signature.IsFrom(file, "Microsoft Corporation"))
                    throw new ServiceException(ErrorCodes.DownloadDamaged, "the installer is not signed by Microsoft");
                ct.ThrowIfCancellationRequested();
                Process p;
                try
                {
                    p = Process.Start(
                        new ProcessStartInfo(file, "/install /passive /norestart") { UseShellExecute = true, Verb = "runas" }
                    );
                }
                catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223)
                {
                    return false;
                }
                catch (System.ComponentModel.Win32Exception e)
                {
                    throw new ServiceException(
                        ErrorCodes.RuntimeMissing,
                        $"the installer could not start: {e.Message} ({e.NativeErrorCode})",
                        inner: e
                    );
                } // forbidden by policy
                using (p)
                {
                    await Task.Run(() => p.WaitForExit()).ConfigureAwait(false);
                    if (p.ExitCode == 1602)
                        return false;
                    if (!new[] { 0, 1638, 3010 }.Contains(p.ExitCode))
                        // 1638: newer one present, 3010: restart later
                        throw new ServiceException(ErrorCodes.RuntimeMissing, "installer exit code " + p.ExitCode);
                    return true;
                }
            }
            catch (Exception e)
                when (!ct.IsCancellationRequested
                    && (e is HttpRequestException || e is IOException || e is ObjectDisposedException || e is OperationCanceledException)
                )
            {
                throw new ServiceException(ErrorCodes.Offline, e.GetBaseException().Message, inner: e);
            }
            catch (Exception e) when (ct.IsCancellationRequested && !(e is OperationCanceledException))
            {
                throw new OperationCanceledException(ct);
            }
            finally
            {
                try
                {
                    File.Delete(file);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            }
        }
    }

    /// Windows' own check of a program's signature.
    public static class Signature
    {
        public static bool IsFrom(string file, string organization)
        {
            if (!Valid(file))
                return false;
            using (var c = new X509Certificate2(X509Certificate.CreateFromSignedFile(file)))
                return c.Subject.Split(',').Any(p => p.Trim() == "O=" + organization);
        }

        public static bool SameSigner(string a, string b)
        {
            if (!Valid(a) || !Valid(b))
                return false;
            using (var x = new X509Certificate2(X509Certificate.CreateFromSignedFile(a)))
            using (var y = new X509Certificate2(X509Certificate.CreateFromSignedFile(b)))
                return x.Subject == y.Subject;
        }

        public static bool Valid(string file)
        {
            var info = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)), pcwszFilePath = file };
            IntPtr p = Marshal.AllocHGlobal(Marshal.SizeOf(info));
            try
            {
                Marshal.StructureToPtr(info, p, false);
                var data = new WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_DATA)),
                    dwUIChoice = 2,
                    dwUnionChoice = 1,
                    pFile = p,
                }; // no windows, a file
                var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
                return WinVerifyTrust(new IntPtr(-1), ref action, ref data) == 0;
            }
            finally
            {
                Marshal.DestroyStructure(p, typeof(WINTRUST_FILE_INFO));
                Marshal.FreeHGlobal(p);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct WINTRUST_FILE_INFO
        {
            public uint cbStruct;

            [MarshalAs(UnmanagedType.LPWStr)]
            public string pcwszFilePath;
            public IntPtr hFile,
                pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct WINTRUST_DATA
        {
            public uint cbStruct;
            public IntPtr pPolicy,
                pSip;
            public uint dwUIChoice,
                fdwRevocationChecks,
                dwUnionChoice;
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hState,
                pwszUrl;
            public uint dwProvFlags,
                dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll")]
        static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);
    }
}
