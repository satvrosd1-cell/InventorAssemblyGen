using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InventorAssemblyGen.Core.Mcp
{
    public sealed class McpContent
    {
        [JsonPropertyName("type")] public string Type { get; set; }
        [JsonPropertyName("text")] public string Text { get; set; }
        [JsonPropertyName("data")] public string Data { get; set; }
        [JsonPropertyName("mimeType")] public string MimeType { get; set; }

        public static McpContent FromText(string text)
            => new McpContent { Type = "text", Text = text ?? string.Empty };

        public static McpContent FromImage(byte[] png)
            => new McpContent { Type = "image", Data = Convert.ToBase64String(png ?? Array.Empty<byte>()), MimeType = "image/png" };
    }

    public sealed class McpToolResult
    {
        [JsonPropertyName("content")] public List<McpContent> Content { get; set; } = new List<McpContent>();
        [JsonPropertyName("isError")] public bool IsError { get; set; }

        public static McpToolResult Text(string text)
            => new McpToolResult { Content = { McpContent.FromText(text) } };

        public static McpToolResult Json(object value)
            => Text(JsonSerializer.Serialize(value, McpJson.Options));

        public static McpToolResult Error(string code, string message)
            => new McpToolResult { IsError = true, Content = { McpContent.FromText("[" + code + "] " + message) } };
    }

    internal static class McpJson
    {
        public static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
    }
}
