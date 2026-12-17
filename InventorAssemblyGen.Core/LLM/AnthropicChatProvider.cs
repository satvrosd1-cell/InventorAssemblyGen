using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace InventorAssemblyGen.Core.LLM
{
    /// <summary>Adapter for Anthropic's Messages API.</summary>
    public sealed class AnthropicChatProvider : IChatProvider
    {
        public const string DefaultBaseUrl = "https://api.anthropic.com";
        private const string Name = "Anthropic";
        private const string ApiVersion = "2023-06-01";
        private const int MaxOutputTokens = 8192;

        private readonly HttpClient _client;
        private readonly Uri _baseUri;
        private readonly string _model;
        private readonly string _apiKey;

        public AnthropicChatProvider(HttpClient client, string baseUrl, string model, string apiKey)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            if (string.IsNullOrWhiteSpace(model))
                throw new ArgumentException("A model is required.", nameof(model));

            _baseUri = ProviderHttp.ParseBaseUrl(baseUrl, Name);
            ProviderHttp.RequireKeyForRemote(_baseUri, apiKey, Name);
            _model = model;
            _apiKey = apiKey;
        }

        public string DisplayName => Name;

        public bool IsRemote => !ProviderHttp.IsLocal(_baseUri);

        public async Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken cancellationToken = default)
        {
            string body = await ProviderHttp.SendAsync(
                _client, HttpMethod.Get, Endpoint("v1/models"), Headers(), null, Name, _apiKey, cancellationToken)
                .ConfigureAwait(false);
            return ProviderHttp.ReadModelIds(body, Name);
        }

        public async Task<string> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default)
        {
            ChatWire.ValidateMessages(messages);

            // Anthropic takes the system prompt as a separate field, not as a conversation turn.
            string system = string.Join("\n\n", messages.Where(m => m.Role == ChatRole.System).Select(m => m.Content));
            var turns = messages
                .Where(m => m.Role != ChatRole.System)
                .Select(m => new { role = ChatWire.ToWire(m.Role), content = m.Content })
                .ToArray();

            var payload = new Dictionary<string, object>
            {
                ["model"] = _model,
                ["max_tokens"] = MaxOutputTokens,
                ["messages"] = turns
            };
            if (system.Length > 0)
                payload["system"] = system;

            string body = await ProviderHttp.SendAsync(
                _client, HttpMethod.Post, Endpoint("v1/messages"), Headers(), JsonSerializer.Serialize(payload), Name, _apiKey, cancellationToken)
                .ConfigureAwait(false);

            using JsonDocument document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("content", out JsonElement blocks) || blocks.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException($"{Name} returned no content blocks.");

            var text = new StringBuilder();
            foreach (JsonElement block in blocks.EnumerateArray())
            {
                if (block.TryGetProperty("type", out JsonElement type) && type.GetString() == "text" &&
                    block.TryGetProperty("text", out JsonElement value) && value.ValueKind == JsonValueKind.String)
                {
                    text.Append(value.GetString());
                }
            }

            if (text.Length == 0)
                throw new InvalidDataException($"{Name} returned no text content.");
            return text.ToString();
        }

        private string Endpoint(string path) => _baseUri.ToString().TrimEnd('/') + "/" + path;

        private IReadOnlyDictionary<string, string> Headers()
        {
            var headers = new Dictionary<string, string> { ["anthropic-version"] = ApiVersion };
            if (!string.IsNullOrEmpty(_apiKey))
                headers["x-api-key"] = _apiKey;
            return headers;
        }
    }
}
