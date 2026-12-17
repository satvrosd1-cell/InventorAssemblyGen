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
    /// <summary>One piece of a streamed reply: visible content and/or model reasoning text.</summary>
    public sealed record ChatStreamDelta(string Content, string Reasoning);

    /// <summary>A provider that can deliver its reply piece by piece while it is generated.</summary>
    public interface IStreamingChatProvider : IChatProvider
    {
        /// <summary>Streams the reply to <paramref name="onDelta"/> and returns the full content text.</summary>
        Task<string> StreamAsync(
            IReadOnlyList<ChatMessage> messages,
            Action<ChatStreamDelta> onDelta,
            CancellationToken cancellationToken = default);
    }

    /// <summary>Parses OpenAI-compatible server-sent events (chat.completion.chunk), one line at a time.</summary>
    public sealed class SseChatStreamParser
    {
        private static readonly IReadOnlyList<ChatStreamDelta> None = Array.Empty<ChatStreamDelta>();

        public bool IsDone { get; private set; }

        public IReadOnlyList<ChatStreamDelta> PushLine(string line)
        {
            if (line == null)
                return None;
            line = line.TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith(":", StringComparison.Ordinal) ||
                !line.StartsWith("data:", StringComparison.Ordinal))
                return None;

            string data = line.Substring(5).Trim();
            if (data == "[DONE]")
            {
                IsDone = true;
                return None;
            }

            using JsonDocument document = JsonDocument.Parse(data);
            JsonElement root = document.RootElement;
            if (root.TryGetProperty("error", out JsonElement error))
            {
                string message = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out JsonElement text)
                    ? text.ToString()
                    : error.ToString();
                throw new InvalidOperationException("The AI server reported an error: " + message);
            }

            if (!root.TryGetProperty("choices", out JsonElement choices) ||
                choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                return None;

            JsonElement choice = choices[0];
            if (choice.TryGetProperty("finish_reason", out JsonElement finish) && finish.ValueKind == JsonValueKind.String)
                IsDone = true;

            if (!choice.TryGetProperty("delta", out JsonElement delta) || delta.ValueKind != JsonValueKind.Object)
                return None;

            string content = ReadString(delta, "content");
            string reasoning = ReadString(delta, "reasoning_content") ?? ReadString(delta, "reasoning");
            if (string.IsNullOrEmpty(content) && string.IsNullOrEmpty(reasoning))
                return None;
            return new[] { new ChatStreamDelta(content ?? string.Empty, reasoning ?? string.Empty) };
        }

        private static string ReadString(JsonElement element, string name) =>
            element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
    }

    /// <summary>Shared streaming request for OpenAI-compatible chat-completions endpoints.</summary>
    internal static class OpenAiCompatibleStream
    {
        public const string CutOffMessage = "The reply was cut off before it finished.";

        public static async Task<string> StreamAsync(
            HttpClient client,
            string url,
            IReadOnlyDictionary<string, string> headers,
            string model,
            IReadOnlyList<ChatMessage> messages,
            string providerName,
            string secret,
            Action<ChatStreamDelta> onDelta,
            CancellationToken cancellationToken)
        {
            var normalized = ChatWire.NormalizeAlternating(messages);
            string json = JsonSerializer.Serialize(new
            {
                model,
                messages = normalized.Select(m => new { role = ChatWire.ToWire(m.Role), content = m.Content }).ToArray(),
                stream = true
            });

            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            foreach (KeyValuePair<string, string> header in headers)
                request.Headers.TryAddWithoutValidation(header.Key, header.Value);

            HttpResponseMessage response;
            try
            {
                response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException($"Could not reach {providerName}. Check the endpoint and network connection.", ex);
            }

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    throw new HttpRequestException(
                        $"{providerName} returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}): {ProviderHttp.Redact(body, secret)}",
                        null,
                        response.StatusCode);
                }

                using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var parser = new SseChatStreamParser();
                var text = new StringBuilder();
                while (!parser.IsDone)
                {
                    string line;
                    try
                    {
                        line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when ((ex is IOException || ex is HttpRequestException) && !cancellationToken.IsCancellationRequested)
                    {
                        // The server or connection went away mid-reply (e.g. LM Studio crashed or unloaded the model).
                        throw new IOException(CutOffMessage, ex);
                    }
                    if (line == null)
                        throw new IOException(CutOffMessage);
                    foreach (ChatStreamDelta delta in parser.PushLine(line))
                    {
                        text.Append(delta.Content);
                        onDelta?.Invoke(delta);
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                }
                return text.ToString();
            }
        }
    }
}
