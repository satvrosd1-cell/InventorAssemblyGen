using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace InventorAssemblyGen.Core.LLM
{
    /// <summary>Adapter for OpenAI's chat-completions API and OpenAI-compatible servers such as LM Studio.</summary>
    public sealed class OpenAiChatProvider : IStreamingChatProvider
    {
        public const string DefaultBaseUrl = "https://api.openai.com/v1";
        private const string Name = "OpenAI-compatible endpoint";

        private readonly HttpClient _client;
        private readonly Uri _baseUri;
        private readonly string _model;
        private readonly string _apiKey;

        public OpenAiChatProvider(HttpClient client, string baseUrl, string model, string apiKey)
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
                _client, HttpMethod.Get, Endpoint("models"), Headers(), null, Name, _apiKey, cancellationToken)
                .ConfigureAwait(false);
            return ProviderHttp.ReadModelIds(body, Name);
        }

        public async Task<string> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default)
        {
            var normalized = ChatWire.NormalizeAlternating(messages);
            string json = JsonSerializer.Serialize(new
            {
                model = _model,
                messages = normalized.Select(m => new { role = ChatWire.ToWire(m.Role), content = m.Content }).ToArray()
            });

            string body = await ProviderHttp.SendAsync(
                _client, HttpMethod.Post, Endpoint("chat/completions"), Headers(), json, Name, _apiKey, cancellationToken)
                .ConfigureAwait(false);

            using JsonDocument document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("choices", out JsonElement choices) &&
                choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0 &&
                choices[0].TryGetProperty("message", out JsonElement message) &&
                message.TryGetProperty("content", out JsonElement content) &&
                content.ValueKind == JsonValueKind.String)
            {
                return content.GetString();
            }

            throw new InvalidDataException($"{Name} returned no message content.");
        }

        public Task<string> StreamAsync(
            IReadOnlyList<ChatMessage> messages,
            Action<ChatStreamDelta> onDelta,
            CancellationToken cancellationToken = default)
        {
            return OpenAiCompatibleStream.StreamAsync(
                _client, Endpoint("chat/completions"), Headers(), _model, messages, Name, _apiKey, onDelta, cancellationToken);
        }

        private string Endpoint(string path) => _baseUri.ToString().TrimEnd('/') + "/" + path;

        private IReadOnlyDictionary<string, string> Headers()
        {
            var headers = new Dictionary<string, string>();
            if (!string.IsNullOrEmpty(_apiKey))
                headers["Authorization"] = "Bearer " + _apiKey;
            return headers;
        }
    }
}
