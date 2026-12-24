using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace DeskCaption.Config
{
    /// How to reach a team server: address, shared token and the SHA-256 of its certificate.
    public sealed class TeamServer
    {
        public string Host;
        public int Port = 18443;
        public string Token;
        public string CertSha256;

        /// Optional name shown to the user ("Research team").
        public string Name = "";
        public string BaseUrl => $"https://{(Host.Contains(":") ? "[" + Host + "]" : Host)}:{Port}";

        public TeamServer Clone() => (TeamServer)MemberwiseClone();

        public string SocketUrl => "wss" + BaseUrl.Substring(5) + "/ws";
    }

    /// One line that carries a team server's connection: "DESKCAPTION1-" + base64url(JSON) + "-" + checksum. The server
    /// administrator creates it (python -m deskcaption_server invite); users paste it, or receive an exe with the same line
    /// appended to it ("make-client"), which connects without asking anything. It grants access, so treat it like a password.
    public static class InviteCode
    {
        const string Prefix = "DESKCAPTION1-";
        static readonly Regex Start = new Regex(Prefix + @"(?=([A-Za-z0-9_\-]+))"),
            Sum = new Regex("-([0-9a-f]{8})");

        public static string Encode(TeamServer s)
        {
            var d = new Dictionary<string, object>
            {
                { "h", s.Host },
                { "p", s.Port },
                { "t", s.Token },
                { "c", s.CertSha256 },
            };
            if (!string.IsNullOrEmpty(s.Name))
                d["n"] = s.Name;
            string body = Convert.ToBase64String(Encoding.UTF8.GetBytes(Json.Write(d))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return Prefix + body + "-" + Checksum(body);
        }

        /// Finds a code anywhere in pasted text (messengers add spaces and line breaks). Null when there is none or it is
        /// damaged.
        public static TeamServer Decode(string text)
        {
            text = Regex.Replace(text ?? "", @"[\s\u200B\uFEFF]", "");
            // without the spaces the next word of the message sticks to the code, so the checksum has to tell where it ends
            foreach (Match start in Start.Matches(text))
            foreach (Match sum in Sum.Matches(start.Groups[1].Value))
            {
                string body = start.Groups[1].Value.Substring(0, sum.Index);
                if (Checksum(body) == sum.Groups[1].Value)
                    return Read(body);
            }
            return null;
        }

        static TeamServer Read(string body)
        {
            try
            {
                string b = body.Replace('-', '+').Replace('_', '/');
                var d = Json.Object(Encoding.UTF8.GetString(Convert.FromBase64String(b + new string('=', (4 - b.Length % 4) % 4))));
                var s = new TeamServer
                {
                    Host = d.Str("h"),
                    Port = d.Int("p", 18443),
                    Token = d.Str("t"),
                    CertSha256 = d.Str("c"),
                    Name = Shown(d.Str("n", "")),
                };
                return IsValid(s) ? s : null;
            }
            catch (Exception e) when (e is FormatException || e is ArgumentException || e is InvalidOperationException)
            {
                return null;
            }
        }

        /// The name comes from whoever made the code: one short line, whatever is in it.
        internal static string Shown(string name)
        {
            name = Regex.Replace(name, @"[\p{C}\p{Z}]+", " ").Trim();
            return name.Length <= 60 ? name : name.Substring(0, 60).TrimEnd();
        }

        static bool IsValid(TeamServer s) =>
            !string.IsNullOrEmpty(s.Host)
            && (IPAddress.TryParse(s.Host, out _) || Uri.CheckHostName(s.Host) == UriHostNameType.Dns)
            && s.Port > 0
            && s.Port < 65536
            && !string.IsNullOrEmpty(s.Token)
            && Regex.IsMatch(s.CertSha256 ?? "", "^[0-9A-Fa-f]{64}$");

        static string Checksum(string body)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return string.Concat(sha.ComputeHash(Encoding.ASCII.GetBytes(body)).Take(4).Select(b => b.ToString("x2")));
        }

        /// Short name of a code that does not reveal it.
        public static string Fingerprint(TeamServer s) => Checksum(Encode(s));

        /// The code in a text file (DeskCaption.invite), or null.
        public static TeamServer FromText(string file)
        {
            try
            {
                var i = new FileInfo(file);
                return i.Exists && i.Length < 64 * 1024 ? Decode(File.ReadAllText(file)) : null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// The code appended to a program file, or null. Looks at the end of the file only; a signature added afterwards
        /// may follow it.
        public static TeamServer FromFile(string exe)
        {
            try
            {
                using (var f = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    int n = (int)Math.Min(f.Length, 64 * 1024);
                    f.Seek(-n, SeekOrigin.End);
                    var b = new byte[n];
                    int got = 0,
                        r;
                    while (got < n && (r = f.Read(b, got, n - got)) > 0)
                        got += r;
                    string tail = Encoding.ASCII.GetString(b, 0, got);
                    int at = tail.LastIndexOf(Prefix, StringComparison.Ordinal);
                    return at < 0 ? null : Decode(tail.Substring(at));
                }
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}
