using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace InventorAssemblyGen.Core.LLM
{
    internal static class ProviderHttp
    {
        public static Uri ParseBaseUrl(string baseUrl, string providerName)
        {
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out Uri uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            {
                throw new ArgumentException($"The {providerName} base URL must be an absolute http or https URL.", nameof(baseUrl));
            }
            return uri;
        }

        public static bool IsLocal(Uri uri) => uri.IsLoopback;

        /// <summary>Remote services must use HTTPS and an API key; local servers need neither.</summary>
        public static void RequireKeyForRemote(Uri uri, string apiKey, string providerName)
        {
            if (IsLocal(uri))
                return;
            if (uri.Scheme != Uri.UriSchemeHttps)
                throw new InvalidOperationException($"{providerName} must use HTTPS when prompts are sent to a remote service.");
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new InvalidOperationException($"{providerName} requires an API key for this remote endpoint.");
        }

        public static async Task<string> SendAsync(
            HttpClient client,
            HttpMethod method,
            string url,
            IReadOnlyDictionary<string, string> headers,
            string jsonBody,
            string providerName,
            string secret,
            CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(method, url);
            foreach (KeyValuePair<string, string> header in headers)
                request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            if (jsonBody != null)
                request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

            HttpResponseMessage response;
            try
            {
                response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException($"Could not reach {providerName}. Check the endpoint and network connection.", ex);
            }

            using (response)
            {
                string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    throw new HttpRequestException(
                        $"{providerName} returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}): {Redact(body, secret)}",
                        null,
                        response.StatusCode);
                }
                return body;
            }
        }

        public static IReadOnlyList<string> ReadModelIds(string body, string providerName)
        {
            using JsonDocument document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException($"{providerName} returned an unexpected model list.");

            return data.EnumerateArray()
                .Select(item => item.TryGetProperty("id", out JsonElement id) ? id.GetString() : null)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .ToList();
        }

        internal static string Redact(string text, string secret)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(secret))
                return text;
            return text.Replace(secret, "[redacted]", StringComparison.Ordinal);
        }
    }
}
