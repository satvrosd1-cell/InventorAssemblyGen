using System;
using System.IO;
using System.Text.Json;

namespace InventorAssemblyGen.Core.Assistant
{
    /// <summary>The assistant window's saved choices. Older files with only Endpoint and Model still load.</summary>
    public sealed class AssistantSettings
    {
        public const string DefaultProvider = "lmstudio";
        public const string DefaultEndpoint = "http://localhost:1234/v1";

        public string Provider { get; set; } = DefaultProvider;
        public string Endpoint { get; set; } = DefaultEndpoint;
        public string Model { get; set; }
        public string SaveFolder { get; set; }

        public static AssistantSettings Load(string path)
        {
            AssistantSettings settings = null;
            try
            {
                if (File.Exists(path))
                    settings = JsonSerializer.Deserialize<AssistantSettings>(File.ReadAllText(path));
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException)
            {
                settings = null;
            }

            settings ??= new AssistantSettings();
            if (string.IsNullOrWhiteSpace(settings.Provider))
                settings.Provider = DefaultProvider;
            if (string.IsNullOrWhiteSpace(settings.Endpoint))
                settings.Endpoint = DefaultEndpoint;
            return settings;
        }

        private static readonly object SaveLock = new object();

        /// <summary>Writes atomically. Saves from this process are serialised, so the last call wins.</summary>
        public void Save(string path)
        {
            string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            lock (SaveLock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                string temp = path + ".tmp";
                File.WriteAllText(temp, json);
                File.Move(temp, path, overwrite: true);
            }
        }
    }
}
