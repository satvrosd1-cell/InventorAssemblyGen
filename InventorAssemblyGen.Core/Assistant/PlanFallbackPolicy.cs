namespace InventorAssemblyGen.Core.Assistant
{
    public enum PlanFailureKind { Unparseable, Invalid, Transport, Cancelled }

    /// <summary>
    /// The simple box/cylinder planner only talks to LM Studio, so it could only ever be a fallback there, and only
    /// when the detailed plan itself was unusable (not when the server failed).
    /// </summary>
    public static class PlanFallbackPolicy
    {
        /// <summary>
        /// Whether the simple planner's builder (AssemblyGenerator) can build its plans. It was false while saving the
        /// top assembly failed with E_INVALIDARG on Inventor 2027.1; set it to false again if that builder breaks.
        /// </summary>
        public const bool SimpleBuilderAvailable = true;

        public static bool ShouldFallBack(string providerId, PlanFailureKind kind)
        {
            return SimpleBuilderAvailable &&
                   providerId == "lmstudio" &&
                   (kind == PlanFailureKind.Unparseable || kind == PlanFailureKind.Invalid);
        }
    }
}
