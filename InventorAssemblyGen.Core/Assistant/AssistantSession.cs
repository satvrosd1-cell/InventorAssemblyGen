using System;
using System.Collections.Generic;
using System.Linq;
using InventorAssemblyGen.Core.LLM;

namespace InventorAssemblyGen.Core.Assistant
{
    public enum AssistantState { Idle, Streaming, Planning, PlanReady, Building }

    /// <summary>
    /// The assistant window's conversation and what the user may do next. The window asks it which
    /// commands are enabled and reports every outcome back, so the rules live in one tested place.
    /// </summary>
    public sealed class AssistantSession
    {
        public const string SystemPrompt =
            "You are a design assistant inside Autodesk Inventor. Help the user pin down what to build. Ask short " +
            "follow-up questions only when key dimensions, quantities, shapes, materials, or how the parts fit " +
            "together are unclear, and use millimetres. You cannot create files yourself. As soon as the design is " +
            "clear enough, summarise it in a few lines and tell the user to press the \"Design it\" button: it turns " +
            "this conversation into a plan they review before anything is built in Inventor. Keep replies short.";

        private readonly List<ChatMessage> _conversation = new List<ChatMessage>
        {
            new ChatMessage(ChatRole.System, SystemPrompt)
        };

        public AssistantState State { get; private set; } = AssistantState.Idle;

        public bool IsStopping { get; private set; }

        public bool BuildIsStoppable { get; private set; }

        public IReadOnlyList<ChatMessage> Conversation => _conversation;

        /// <summary>An <c>AssemblyPlan</c> or <c>MachineDesignPlan</c> waiting to be built, or null.</summary>
        public object CurrentPlan { get; private set; }

        private bool IsResting => State == AssistantState.Idle || State == AssistantState.PlanReady;

        private bool HasUserMessage => _conversation.Any(m => m.Role == ChatRole.User);

        public bool CanSend(string draft) => IsResting && !IsStopping && !string.IsNullOrWhiteSpace(draft);

        public bool CanPlan(string draft) => IsResting && !IsStopping && (HasUserMessage || !string.IsNullOrWhiteSpace(draft));

        public bool CanBuild(bool saveFolderAvailable) => State == AssistantState.PlanReady && !IsStopping && saveFolderAvailable;

        public bool CanStop =>
            !IsStopping &&
            (State == AssistantState.Streaming || State == AssistantState.Planning ||
             (State == AssistantState.Building && BuildIsStoppable));

        public void BeginSend(string text)
        {
            Require(CanSend(text), "send a message");
            _conversation.Add(new ChatMessage(ChatRole.User, text.Trim()));
            State = AssistantState.Streaming;
        }

        public void CompleteReply(string text)
        {
            Require(State == AssistantState.Streaming, "complete a reply");
            if (!string.IsNullOrWhiteSpace(text))
                _conversation.Add(new ChatMessage(ChatRole.Assistant, text));
            Rest();
        }

        public void BeginPlan(string draftOrNull)
        {
            Require(CanPlan(draftOrNull), "plan");
            if (!string.IsNullOrWhiteSpace(draftOrNull))
                _conversation.Add(new ChatMessage(ChatRole.User, draftOrNull.Trim()));
            State = AssistantState.Planning;
        }

        public const string PlanAgainRequest = "Create the design plan now from the requirements above.";

        /// <summary>
        /// The conversation to send to a planner. Models answer the last turn, so when the conversation ends with
        /// the assistant (for example a previous plan summary), a short user request is appended for the planner only.
        /// </summary>
        public IReadOnlyList<ChatMessage> ConversationForPlanning()
        {
            var messages = _conversation.ToList();
            if (messages[messages.Count - 1].Role != ChatRole.User)
                messages.Add(new ChatMessage(ChatRole.User, PlanAgainRequest));
            return messages;
        }

        public void CompletePlan(object plan, string summary)
        {
            Require(State == AssistantState.Planning && plan != null, "complete a plan");
            CurrentPlan = plan;
            if (!string.IsNullOrWhiteSpace(summary))
                _conversation.Add(new ChatMessage(ChatRole.Assistant, summary));
            State = AssistantState.PlanReady;
        }

        public void BeginBuild(bool stoppable)
        {
            Require(CanBuild(true), "build");
            BuildIsStoppable = stoppable;
            State = AssistantState.Building;
        }

        public void CompleteBuild()
        {
            Require(State == AssistantState.Building, "complete a build");
            CurrentPlan = null;
            Rest();
        }

        public void RequestStop()
        {
            if (CanStop)
                IsStopping = true;
        }

        /// <summary>The running operation failed; return to the last resting state, keeping any plan.</summary>
        public void Fail() => Rest();

        /// <summary>The running operation was stopped; nothing partial is added to the conversation.</summary>
        public void Cancelled() => Rest();

        private void Rest()
        {
            IsStopping = false;
            BuildIsStoppable = false;
            State = CurrentPlan == null ? AssistantState.Idle : AssistantState.PlanReady;
        }

        private void Require(bool allowed, string action)
        {
            if (!allowed)
                throw new InvalidOperationException($"Cannot {action} while the assistant is {State}{(IsStopping ? " (stopping)" : string.Empty)}.");
        }
    }
}
