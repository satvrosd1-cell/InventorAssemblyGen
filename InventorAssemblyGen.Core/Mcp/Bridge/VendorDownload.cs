// Turns a CAD file downloaded in the Parts Browser panel (McMaster-Carr, TraceParts, a manufacturer
// site) into a first guess of what publish_to_content_center needs. Pure string work, unit tested;
// the person checks and edits the guess in the publish dialog before anything is written.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace InventorAssemblyGen.Core.Mcp.Bridge
{
    public sealed record VendorPartGuess(string PartNumber, string Description, string Manufacturer, string Family);

    public static class VendorDownload
    {
        /// <summary>Start pages of the panel: name and URL.</summary>
        public static readonly IReadOnlyList<(string Name, string Url)> Sites = new[]
        {
            ("McMaster-Carr", "https://www.mcmaster.com/"),
            ("TraceParts", "https://www.traceparts.com/en"),
        };

        /// <summary>File types the panel takes over: CAD files Inventor imports, and zips holding them.</summary>
        public static readonly IReadOnlyList<string> CadExtensions = new[] { ".stp", ".step", ".ipt" };

        // McMaster-Carr part numbers: digits, one capital letter, digits (91290A115, 5234K61, 9452K11).
        private static readonly Regex McMasterNumber = new Regex(@"^\d{3,6}[A-Z]\d{1,5}$", RegexOptions.Compiled);
        // McMaster download names: "91290A115_Alloy Steel Socket Head Screw.STEP".
        private static readonly Regex NumberThenText = new Regex(@"^(\d{3,6}[A-Z]\d{1,5})[_\s-]+(.+)$", RegexOptions.Compiled);

        public static bool IsCad(string path) =>
            CadExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

        public static bool IsCadOrZip(string path) =>
            IsCad(path) || string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase);

        /// <summary>Vendor name for a page URL, or "" when unknown.</summary>
        public static string Vendor(string? pageUrl)
        {
            if (!Uri.TryCreate(pageUrl ?? string.Empty, UriKind.Absolute, out Uri? uri))
                return string.Empty;
            string host = uri.Host.ToLowerInvariant();
            if (host == "mcmaster.com" || host.EndsWith(".mcmaster.com", StringComparison.Ordinal))
                return "McMaster-Carr";
            if (host.Contains("traceparts", StringComparison.Ordinal))
                return "TraceParts";
            return string.Empty;
        }

        /// <summary>First guess of part number, description and family name from the file name, page URL and page title.</summary>
        public static VendorPartGuess Guess(string fileName, string? pageUrl, string? pageTitle)
        {
            string vendor = Vendor(pageUrl);
            string manufacturer = vendor == "TraceParts" ? string.Empty : vendor;
            string stem = Path.GetFileNameWithoutExtension(fileName ?? string.Empty).Trim();
            string partNumber = string.Empty;
            string description = string.Empty;

            Match m = NumberThenText.Match(stem);
            if (m.Success)
            {
                partNumber = m.Groups[1].Value;
                description = Clean(m.Groups[2].Value.Replace('_', ' '));
                if (manufacturer.Length == 0)
                    manufacturer = "McMaster-Carr";
            }
            if (partNumber.Length == 0 && vendor == "McMaster-Carr" && Uri.TryCreate(pageUrl, UriKind.Absolute, out Uri? uri))
                partNumber = uri.Segments.Select(s => s.Trim('/')).LastOrDefault(s => McMasterNumber.IsMatch(s)) ?? string.Empty;
            if (partNumber.Length == 0 && McMasterNumber.IsMatch(stem))
                partNumber = stem;
            if (partNumber.Length == 0)
                partNumber = Clean(stem);
            if (description.Length == 0)
                description = TitleText(pageTitle, partNumber);

            partNumber = Cut(partNumber, 120);
            manufacturer = Cut(manufacturer, 120);
            string family = Cut(manufacturer.Length > 0 ? manufacturer + " " + partNumber : partNumber, 120);
            return new VendorPartGuess(partNumber, Cut(description, 400), manufacturer, family);
        }

        /// <summary>Page title without the site name ("Alloy Steel Socket Head Screw | McMaster-Carr").</summary>
        private static string TitleText(string? title, string partNumber)
        {
            if (string.IsNullOrWhiteSpace(title))
                return string.Empty;
            string t = title!;
            foreach (string sep in new[] { " | ", " - ", " – " })
            {
                int i = t.LastIndexOf(sep, StringComparison.Ordinal);
                if (i > 0 && Regex.IsMatch(t.Substring(i + sep.Length), "McMaster|TraceParts", RegexOptions.IgnoreCase))
                    t = t.Substring(0, i);
            }
            t = Clean(t);
            if (string.Equals(t, partNumber, StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(t, "^(McMaster-Carr|TraceParts)$", RegexOptions.IgnoreCase))
                return string.Empty;
            return t;
        }

        private static string Clean(string s) => Regex.Replace(s, @"\s+", " ").Trim();

        private static string Cut(string s, int max) => s.Length <= max ? s : s.Substring(0, max).TrimEnd();

        /// <summary>A free file name in <paramref name="folder"/>: "name.ext", else "name (2).ext", ...</summary>
        public static string FreePath(string folder, string fileName)
        {
            string name = string.Concat((Path.GetFileName(fileName) ?? "download").Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
            if (name.Length == 0)
                name = "download";
            string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
            string path = Path.Combine(folder, name);
            for (int i = 2; File.Exists(path); i++)
                path = Path.Combine(folder, $"{stem} ({i}){ext}");
            return path;
        }
    }
}
