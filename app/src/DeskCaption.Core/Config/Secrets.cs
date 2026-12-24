using System;
using System.Security.Cryptography;
using System.Text;

namespace DeskCaption.Config
{
    /// Encrypts keys and tokens with Windows data protection for the signed-in user: the settings file is useless when
    /// copied to another account or PC.
    public static class Secrets
    {
        static readonly byte[] Purpose = Encoding.ASCII.GetBytes("DeskCaption.settings.v2");

        // replaced in tests: data protection needs an interactive or password sign-in and refuses SSH key sessions
        internal static Func<byte[], byte[]> Encrypt = b => ProtectedData.Protect(b, Purpose, DataProtectionScope.CurrentUser);
        internal static Func<byte[], byte[]> Decrypt = b => ProtectedData.Unprotect(b, Purpose, DataProtectionScope.CurrentUser);

        /// Windows refused to encrypt in this session. Keys then last until the app closes; they are never written in clear.
        public static bool Unavailable { get; private set; }

        public static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain))
                return "";
            try
            {
                string s = Convert.ToBase64String(Encrypt(Encoding.UTF8.GetBytes(plain)));
                Unavailable = false;
                return s;
            }
            catch (CryptographicException e)
            {
                Unavailable = true;
                Platform.Log.Write("data protection unavailable, keys are not saved: " + e.Message);
                return "";
            }
        }

        /// Empty when the value cannot be read here (another account, damaged file): the user is asked for the key again.
        public static string Unprotect(string stored)
        {
            if (string.IsNullOrEmpty(stored))
                return "";
            try
            {
                return Encoding.UTF8.GetString(Decrypt(Convert.FromBase64String(stored)));
            }
            catch (Exception e) when (e is CryptographicException || e is FormatException)
            {
                return "";
            }
        }
    }
}
