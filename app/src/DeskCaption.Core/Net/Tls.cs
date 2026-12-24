using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DeskCaption.Net
{
    /// TLS rules for the whole app. Normal hosts: Windows decides, using its certificate store, so corporate proxies whose
    /// root is installed work and nothing is ever switched off. Team servers use a self-signed certificate. For their address
    /// one more certificate is accepted: the one with the exact SHA-256 from the invite code.
    public static class Tls
    {
        static readonly object gate = new object();

        // host:port -> SHA-256
        static readonly Dictionary<string, string> pins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static bool installed;

        public static void Init()
        {
            lock (gate)
            {
                if (installed)
                    return;
                installed = true;
                // SystemDefault: TLS 1.2, and 1.3 where Windows has it
                ServicePointManager.SecurityProtocol = SecurityProtocolType.SystemDefault;
                ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, 16);
                ServicePointManager.ServerCertificateValidationCallback = Check;
                // company proxies that ask for the Windows sign-in; for web requests and the connection to a team server alike
                if (WebRequest.DefaultWebProxy != null)
                    WebRequest.DefaultWebProxy.Credentials = CredentialCache.DefaultCredentials;
            }
        }

        public static void Pin(string host, int port, string sha256)
        {
            Init();
            // as a request will name it: 0:0:0:0:0:0:0:1 becomes ::1
            if (Uri.TryCreate($"https://{(host.Contains(":") ? "[" + host + "]" : host)}:{port}", UriKind.Absolute, out var u))
                host = u.Host.Trim('[', ']');
            lock (gate)
                pins[host + ":" + port] = sha256;
        }

        static bool Check(object sender, X509Certificate cert, X509Chain chain, SslPolicyErrors errors)
        {
            // A certificate Windows trusts for this address is fine for a team server too: networks with TLS inspection
            // re-sign the server's certificate with the organization's own root.
            if (errors == SslPolicyErrors.None)
                return true;
            if (cert == null || !(sender is HttpWebRequest request))
                return false;
            string want;
            lock (gate)
                if (!pins.TryGetValue(request.Address.Host.Trim('[', ']') + ":" + request.Address.Port, out want))
                    return false;
            using (var sha = SHA256.Create())
            {
                string got = BitConverter.ToString(sha.ComputeHash(cert.GetRawCertData())).Replace("-", "");
                return string.Equals(got, want, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
