using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace InventorAssemblyGen.Core.Assistant
{
    public sealed record ErrorText(string Sentence, string Hint);

    /// <summary>Turns an exception into one sentence and a hint the user can act on.</summary>
    public static class AssistantErrorText
    {
        public static ErrorText From(Exception ex, string providerName, string endpoint)
        {
            switch (ex)
            {
                case InvalidOperationException op when op.InnerException is HttpRequestException:
                    return new ErrorText(
                        $"{providerName} isn't reachable at {endpoint}.",
                        $"Start {providerName}'s local server, or check the URL in settings.");
                case HttpRequestException http when http.StatusCode == HttpStatusCode.Unauthorized ||
                                                    http.StatusCode == HttpStatusCode.Forbidden:
                    return new ErrorText("The API key was rejected.", "Open settings and enter a valid key.");
                case HttpRequestException http when http.StatusCode == HttpStatusCode.BadRequest &&
                    (http.Message.Contains("raise_exception", StringComparison.Ordinal) ||
                     http.Message.Contains("Engine protocol", StringComparison.Ordinal)):
                    return new ErrorText("The model rejected the conversation format.", "Try another model, or start a new conversation.");
                case HttpRequestException http when http.StatusCode == HttpStatusCode.BadRequest:
                    string serverMessage = ServerMessage(http.Message);
                    return new ErrorText(
                        string.IsNullOrWhiteSpace(serverMessage)
                            ? $"{providerName} rejected the request."
                            : $"{providerName} rejected the request: {serverMessage.TrimEnd('.')}.",
                        "See Details for the full error.");
                case TimeoutException:
                    return new ErrorText("The AI did not answer in time.", "Try again, or choose a smaller model.");
                case InvalidDataException:
                case System.Text.Json.JsonException:
                    return new ErrorText("The AI's plan could not be read.", "Add missing details in the chat and press Design it again.");
                case DirectoryNotFoundException:
                    return new ErrorText(ex.Message, "Choose another folder with Change.");
                case IOException io when io.Message.Contains("already exists", StringComparison.Ordinal):
                    return new ErrorText("A file with that name already exists; nothing was overwritten.", "Build again; a new folder will be used.");
                case IOException io when io.Message == "The reply was cut off before it finished.":
                    return new ErrorText(io.Message, "Try again.");
                case COMException com:
                    return new ErrorText("Inventor reported an error: " + com.Message, "See Details for the full error.");
                default:
                    return new ErrorText("Something went wrong: " + ex.Message, "See Details for the full error.");
            }
        }

        /// <summary>Reads <c>error.message</c> (or a string <c>error</c>) from the JSON body embedded in an HTTP error message.</summary>
        private static string ServerMessage(string exceptionMessage)
        {
            int start = exceptionMessage?.IndexOf('{') ?? -1;
            if (start < 0)
                return null;
            try
            {
                using JsonDocument document = JsonDocument.Parse(exceptionMessage.Substring(start));
                if (!document.RootElement.TryGetProperty("error", out JsonElement error))
                    return null;
                if (error.ValueKind == JsonValueKind.String)
                    return error.GetString();
                if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out JsonElement message) &&
                    message.ValueKind == JsonValueKind.String)
                    return message.GetString();
            }
            catch (JsonException)
            {
            }
            return null;
        }
    }
}
