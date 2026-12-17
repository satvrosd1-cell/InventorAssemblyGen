using System.Collections.Generic;
using System.Text;
using UglyToad.PdfPig;

namespace InventorAssemblyGen.Core.Knowledge
{
    /// <summary>One chunk per page; Location is "page N". No OCR.</summary>
    internal sealed class PdfTextExtractor : IDocumentTextExtractor
    {
        public IReadOnlyList<(string Location, string Text)> Extract(string path)
        {
            var chunks = new List<(string, string)>();
            using var doc = PdfDocument.Open(path);
            foreach (var page in doc.GetPages())
                chunks.Add(("page " + page.Number, page.Text ?? ""));
            return chunks;
        }

        public string Join(IReadOnlyList<(string Location, string Text)> chunks)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < chunks.Count; i++)
            {
                if (i > 0) sb.Append("\n\f[").Append(chunks[i].Location).Append("]\n");
                sb.Append(chunks[i].Text);
            }
            return sb.ToString();
        }
    }
}
