using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace InventorAssemblyGen.Core.LLM
{
    public enum ChatRole { System, User, Assistant }

    public sealed record ChatMessage(ChatRole Role, string Content);

    /// <summary>
    /// Provider-neutral chat contract. Each implementation owns its endpoint, authentication,
    /// and wire format; the design planner never sees provider-specific details.
    /// </summary>
    public interface IChatProvider
    {
        string DisplayName { get; }

        /// <summary>True when prompts are sent to a service outside this machine.</summary>
        bool IsRemote { get; }

        Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken cancellationToken = default);

        Task<string> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default);
    }

    internal static class ChatWire
    {
        public static string ToWire(ChatRole role)
        {
            switch (role)
            {
                case ChatRole.System: return "system";
                case ChatRole.User: return "user";
                case ChatRole.Assistant: return "assistant";
                default: throw new ArgumentOutOfRangeException(nameof(role));
            }
        }

        public static void ValidateMessages(IReadOnlyList<ChatMessage> messages)
        {
            if (messages == null || messages.Count == 0)
                throw new ArgumentException("At least one chat message is required.", nameof(messages));
            if (messages.Any(m => m == null || string.IsNullOrWhiteSpace(m.Content)))
                throw new ArgumentException("Chat messages must have content.", nameof(messages));
            if (!messages.Any(m => m.Role == ChatRole.User))
                throw new ArgumentException("The conversation must contain a user message.", nameof(messages));
        }

        /// <summary>
        /// Normalizes conversation turns to strictly alternate between user and assistant roles
        /// (after any leading system messages), as required by local LLM prompt templates (Jinja).
        /// </summary>
        public static IReadOnlyList<ChatMessage> NormalizeAlternating(IReadOnlyList<ChatMessage> messages)
        {
            ValidateMessages(messages);
            var normalized = new List<ChatMessage>();
            ChatRole? lastRole = null;

            foreach (var m in messages)
            {
                if (m.Role == ChatRole.System)
                {
                    normalized.Add(m);
                    continue;
                }

                if (lastRole == m.Role)
                {
                    // Insert a neutral bridging turn to satisfy alternating role requirement
                    if (m.Role == ChatRole.User)
                    {
                        normalized.Add(new ChatMessage(ChatRole.Assistant, "Understood. Please provide the next details."));
                    }
                    else
                    {
                        normalized.Add(new ChatMessage(ChatRole.User, "Please proceed."));
                    }
                }

                normalized.Add(m);
                lastRole = m.Role;
            }

            return normalized;
        }
    }
}
