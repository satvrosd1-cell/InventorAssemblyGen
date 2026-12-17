using System.IO;

namespace InventorAssemblyGen.Core.Mcp
{
    /// <summary>MCP stdio framing: one UTF-8 JSON message per line.</summary>
    public static class McpStdioTransport
    {
        /// <summary>Returns the next non-blank line, or null at end of stream.</summary>
        public static string ReadMessage(TextReader reader)
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.Trim().Length > 0)
                    return line;
            }
            return null;
        }

        /// <summary>Writes the JSON message followed by a single newline and flushes.</summary>
        public static void WriteMessage(TextWriter writer, string json)
        {
            writer.Write(json);
            writer.Write('\n');
            writer.Flush();
        }
    }
}
