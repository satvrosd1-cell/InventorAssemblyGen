using System;
using System.Collections.Generic;
using System.Linq;

namespace InventorAssemblyGen.Core.Assistant
{
    /// <summary>Chooses which models the assistant offers: chat models only, in server order.</summary>
    public static class ModelCatalog
    {
        public static IReadOnlyList<string> Filter(IEnumerable<string> ids)
        {
            return (ids ?? Enumerable.Empty<string>())
                .Where(id => !string.IsNullOrWhiteSpace(id) && id.IndexOf("embed", StringComparison.OrdinalIgnoreCase) < 0)
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }

        public static string ChooseSelected(IReadOnlyList<string> models, string preferred)
        {
            if (models == null || models.Count == 0)
                return null;
            return models.FirstOrDefault(m => string.Equals(m, preferred, StringComparison.Ordinal)) ?? models[0];
        }
    }
}
