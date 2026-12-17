using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace InventorAssemblyGen.Core.LLM
{
    internal static class WebResearchContextBuilder
    {
        private static readonly string[] SearchTemplates =
        {
            "{0} bicycle frame load paths tube sizing",
            "{0} bicycle static load analysis rider mass",
            "{0} machine design constraints materials stress basics"
        };

        public static async Task<string> BuildAsync(IReadOnlyList<ChatMessage> conversation, CancellationToken cancellationToken)
        {
            string userText = string.Join(" ", conversation
                .Where(message => message.Role == ChatRole.User)
                .Select(message => message.Content ?? string.Empty));
            if (string.IsNullOrWhiteSpace(userText))
                return string.Empty;

            string topic = ExtractTopic(userText);
            if (string.IsNullOrWhiteSpace(topic))
                return string.Empty;

            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            var snippets = new List<string>();

            foreach (string template in SearchTemplates)
            {
                string query = string.Format(template, topic);
                string searchUrl = "https://duckduckgo.com/html/?q=" + Uri.EscapeDataString(query);

                try
                {
                    string html = await client.GetStringAsync(searchUrl, cancellationToken).ConfigureAwait(false);
                    foreach (string url in ExtractResultUrls(html).Take(2))
                    {
                        snippets.Add(url);
                        if (snippets.Count >= 5)
                            break;
                    }
                }
                catch
                {
                    // Best-effort research only.
                }

                if (snippets.Count >= 5)
                    break;
            }

            if (snippets.Count == 0)
                return string.Empty;

            return "Web references (verify and reason, do not copy blindly):\n- " + string.Join("\n- ", snippets.Distinct());
        }

        private static string ExtractTopic(string text)
        {
            string lower = text.ToLowerInvariant();
            if (lower.Contains("bike") || lower.Contains("bicycle"))
                return "bicycle";
            if (lower.Contains("engine") || lower.Contains("vw"))
                return "automotive engine";
            return "mechanical assembly";
        }

        private static IEnumerable<string> ExtractResultUrls(string html)
        {
            if (string.IsNullOrWhiteSpace(html))
                yield break;

            foreach (Match match in Regex.Matches(html, "uddg=([^&\"]+)"))
            {
                string encoded = match.Groups[1].Value;
                if (string.IsNullOrWhiteSpace(encoded))
                    continue;

                string decoded = Uri.UnescapeDataString(encoded);
                if (decoded.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    decoded.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    yield return decoded;
                }
            }
        }
    }
}
