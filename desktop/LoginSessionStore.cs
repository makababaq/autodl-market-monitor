using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace AutoDLMonitor
{
    internal sealed class LoginSessionStore
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("AutoDLMonitor.Session.v1");
        private readonly string _directory;
        private readonly string _sessionFile;

        public LoginSessionStore()
            : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AutoDLMonitor"))
        {
        }

        internal LoginSessionStore(string directory)
        {
            _directory = directory;
            _sessionFile = Path.Combine(directory, "session.dat");
        }

        public string DataFolder { get { return _directory; } }
        public string BrowserDataFolder { get { return Path.Combine(_directory, "WebView2"); } }

        public string Load()
        {
            try
            {
                if (!File.Exists(_sessionFile))
                    return null;

                byte[] encrypted = File.ReadAllBytes(_sessionFile);
                byte[] plaintext = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
                try
                {
                    return MarketClient.NormalizeAuthorization(Encoding.UTF8.GetString(plaintext));
                }
                finally
                {
                    Array.Clear(plaintext, 0, plaintext.Length);
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (CryptographicException) { return null; }
        }

        public bool Save(string authorization)
        {
            string value = MarketClient.NormalizeAuthorization(authorization);
            if (value == null)
                return false;

            string temp = Path.Combine(_directory, "session-" + Guid.NewGuid().ToString("N") + ".tmp");
            byte[] plaintext = Encoding.UTF8.GetBytes(value);
            try
            {
                byte[] encrypted = ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser);
                Directory.CreateDirectory(_directory);
                File.WriteAllBytes(temp, encrypted);
                if (File.Exists(_sessionFile))
                    File.Replace(temp, _sessionFile, null);
                else
                    File.Move(temp, _sessionFile);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (CryptographicException) { return false; }
            finally
            {
                Array.Clear(plaintext, 0, plaintext.Length);
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        public bool Clear()
        {
            try
            {
                File.Delete(_sessionFile);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}
