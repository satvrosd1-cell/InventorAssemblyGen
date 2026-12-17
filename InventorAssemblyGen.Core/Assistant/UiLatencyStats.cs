using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace InventorAssemblyGen.Core.Assistant
{
    /// <summary>Summarises how late UI-thread timer ticks fired, to measure blocking of the UI thread.</summary>
    public sealed class UiLatencyStats
    {
        private readonly List<TimeSpan> _samples = new List<TimeSpan>();

        public int Count => _samples.Count;

        public TimeSpan Max => _samples.Count == 0 ? TimeSpan.Zero : _samples.Max();

        /// <summary>Nearest-rank 95th percentile.</summary>
        public TimeSpan P95
        {
            get
            {
                if (_samples.Count == 0)
                    return TimeSpan.Zero;
                List<TimeSpan> sorted = _samples.OrderBy(s => s).ToList();
                int rank = (int)Math.Ceiling(0.95 * sorted.Count);
                return sorted[Math.Max(rank - 1, 0)];
            }
        }

        public void Add(TimeSpan lag) => _samples.Add(lag < TimeSpan.Zero ? TimeSpan.Zero : lag);

        public void Reset() => _samples.Clear();

        public string Describe()
        {
            CultureInfo culture = CultureInfo.CurrentCulture;
            return string.Format(
                culture,
                "UI lag over {0} samples: max {1:0} ms, p95 {2:0} ms",
                Count,
                Max.TotalMilliseconds,
                P95.TotalMilliseconds);
        }
    }
}
