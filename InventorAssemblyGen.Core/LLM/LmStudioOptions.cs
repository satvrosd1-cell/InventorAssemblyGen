using System;

namespace InventorAssemblyGen.Core.LLM
{
    public sealed record LmStudioOptions(string BaseUrl, string Model, TimeSpan Timeout)
    {
        public LmStudioOptions(string baseUrl, string model)
            : this(baseUrl, model, System.Threading.Timeout.InfiniteTimeSpan)
        {
        }
    }
}
