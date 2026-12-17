using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace InventorAssemblyGen.Core.Services
{
    /// <summary>Stores provider API keys encrypted for the current Windows user. Keys are never written as plain text.</summary>
    public sealed class ProtectedKeyStore
    {
        private static readonly Regex ProviderIdPattern = new Regex("^[a-z0-9_-]{1,64}$", RegexOptions.CultureInvariant);

        private readonly string _directory;

        public ProtectedKeyStore(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
                throw new ArgumentException("A key directory is required.", nameof(directory));
            _directory = Path.GetFullPath(directory);
        }

        public bool Contains(string providerId) => File.Exists(PathFor(providerId));

        public void Save(string providerId, string apiKey)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new ArgumentException("An API key is required.", nameof(apiKey));

            string path = PathFor(providerId);
            Directory.CreateDirectory(_directory);
            byte[] protectedBytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(apiKey), null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(path, protectedBytes);
        }

        public string Load(string providerId)
        {
            string path = PathFor(providerId);
            if (!File.Exists(path))
                return null;

            byte[] clear = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(clear);
        }

        public void Delete(string providerId)
        {
            string path = PathFor(providerId);
            if (File.Exists(path))
                File.Delete(path);
        }

        private string PathFor(string providerId)
        {
            if (providerId == null || !ProviderIdPattern.IsMatch(providerId))
                throw new ArgumentException("Provider ids may contain only lowercase letters, digits, hyphens, and underscores.", nameof(providerId));
            return Path.Combine(_directory, providerId + ".key");
        }
    }
}
