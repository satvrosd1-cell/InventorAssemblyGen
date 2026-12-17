// How the Bridge tools (ported from the merge copy's InventorAssemblyGen.Bridge pipe) appear in the
// connector's tools/list, and how their error codes map onto PipeErrorCodes.
// No Inventor types here: the Cli builds tools/list from this without loading the add-in.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace InventorAssemblyGen.Core.Mcp.Bridge
{
    public static class BridgeMcpTools
    {
        /// <summary>Prefix for a Bridge tool whose name an existing connector tool already uses.</summary>
        public const string CollisionPrefix = "bridge_";

        /// <summary>
        /// Bridge tool names that an existing connector tool already has. The connector tool keeps the name
        /// (its schema must not change); the Bridge tool is served as <see cref="CollisionPrefix"/> + name.
        /// </summary>
        public static readonly IReadOnlySet<string> ConnectorCollisions =
            new HashSet<string>(StringComparer.Ordinal) { "get_mass_properties" };

        /// <summary>Name the Bridge tool has in the connector's tools/list.</summary>
        public static string ExposedName(string bridgeName)
            => ConnectorCollisions.Contains(bridgeName) ? CollisionPrefix + bridgeName : bridgeName;

        /// <summary>
        /// The Bridge catalog name behind a connector tool name, or null when <paramref name="exposedName"/>
        /// is not a Bridge tool in the connector (e.g. the connector's own get_mass_properties).
        /// </summary>
        public static string BridgeName(string exposedName)
        {
            if (string.IsNullOrEmpty(exposedName)) return null;
            if (ConnectorCollisions.Contains(exposedName)) return null;
            if (exposedName.StartsWith(CollisionPrefix, StringComparison.Ordinal))
            {
                string original = exposedName.Substring(CollisionPrefix.Length);
                return ConnectorCollisions.Contains(original) && BridgeToolCatalog.Find(original) != null ? original : null;
            }
            return BridgeToolCatalog.Find(exposedName) != null ? exposedName : null;
        }

        /// <summary>True when the Bridge tool is a write or export tool (user approval in Inventor).</summary>
        public static bool IsWriteTool(string exposedName)
        {
            BridgeToolDefinition d = BridgeToolCatalog.Find(BridgeName(exposedName));
            return d != null && d.Kind != BridgeToolKind.Read;
        }

        /// <summary>The Bridge tools as connector tool definitions, in Bridge catalog order.</summary>
        public static List<McpToolDefinition> Definitions()
        {
            var list = new List<McpToolDefinition>();
            foreach (BridgeToolDefinition d in BridgeToolCatalog.All)
            {
                string name = ExposedName(d.Name);
                string description = name == d.Name
                    ? d.Description
                    : d.Description + " (Bridge tool '" + d.Name + "', renamed because the connector already has a '" + d.Name +
                      "' tool with a different, argument-less schema.)";
                JsonElement schema;
                using (JsonDocument doc = JsonDocument.Parse(d.InputSchema))
                    schema = doc.RootElement.Clone();
                list.Add(new McpToolDefinition
                {
                    Name = name,
                    Description = description,
                    InputSchema = schema,
                    IsBridge = true,
                    Annotations = new McpToolAnnotations
                    {
                        Title = TitleFromName(name),
                        ReadOnlyHint = d.ReadOnly,
                        DestructiveHint = !d.ReadOnly,
                        OpenWorldHint = false
                    }
                });
            }
            return list;
        }

        /// <summary>"list_open_documents" -> "List open documents" (the MCP annotations title).</summary>
        internal static string TitleFromName(string name)
        {
            string spaced = name.Replace('_', ' ');
            return spaced.Length == 0 ? spaced : char.ToUpperInvariant(spaced[0]) + spaced.Substring(1);
        }

        /// <summary>Maps a Bridge error code onto the connector's PipeErrorCodes.</summary>
        public static string MapErrorCode(string bridgeCode)
        {
            switch (bridgeCode)
            {
                case BridgeErrorCodes.InvalidArguments: return PipeErrorCodes.InvalidArgs;
                case BridgeErrorCodes.UnknownTool: return PipeErrorCodes.UnknownTool;
                case BridgeErrorCodes.InventorBusy:
                case BridgeErrorCodes.ApprovalPending: return PipeErrorCodes.Busy;
                case BridgeErrorCodes.InventorError: return PipeErrorCodes.InventorError;
                case BridgeErrorCodes.DocumentNotFound: return PipeErrorCodes.DocumentNotFound;
                case BridgeErrorCodes.DocumentReadOnly: return PipeErrorCodes.DocumentReadOnly;
                case BridgeErrorCodes.PathNotAllowed: return PipeErrorCodes.PathNotAllowed;
                case BridgeErrorCodes.ApprovalDenied: return PipeErrorCodes.ApprovalDenied;
                case BridgeErrorCodes.ApprovalTimeout: return PipeErrorCodes.ApprovalTimeout;
                case BridgeErrorCodes.BridgeUnavailable:
                case BridgeErrorCodes.BridgeShuttingDown: return PipeErrorCodes.AddInUnavailable;
                default: return PipeErrorCodes.InternalError;
            }
        }
    }
}
