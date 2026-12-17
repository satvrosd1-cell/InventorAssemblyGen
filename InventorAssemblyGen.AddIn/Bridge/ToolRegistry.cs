#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Inv = Inventor;

namespace InventorAssemblyGen.AddIn.Bridge
{
    /// <summary>A bridge tool handler. Runs on Inventor's main thread and returns the reply.</summary>
    internal delegate BridgeReply BridgeToolHandler(Inv.Application application, JsonObject arguments, CallContext context);

    /// <summary>Maps every catalog entry to its handler: reads directly, writes through the WriteGate.</summary>
    internal static class ToolRegistry
    {
        public static Dictionary<string, BridgeToolHandler> Build(WriteGate gate)
        {
            if (gate is null)
                throw new ArgumentNullException(nameof(gate));

            var handlers = new Dictionary<string, BridgeToolHandler>(StringComparer.Ordinal);

            foreach (KeyValuePair<string, Func<Inv.Application, JsonObject, JsonNode>> read in ReadTools.Handlers.Concat(ReadTools2.Handlers).Concat(ContentLibraryTools.Handlers))
            {
                Func<Inv.Application, JsonObject, JsonNode> run = read.Value;
                handlers.Add(read.Key, (app, args, ctx) => Guard(() => BridgeReply.Success(run(app, args))));
            }

            foreach (KeyValuePair<string, Func<Inv.Application, JsonObject, WritePlan>> write in WriteTools.Planners.Concat(CreateTools.Planners).Concat(ContentLibraryTools.Planners))
            {
                string name = write.Key;
                Func<Inv.Application, JsonObject, WritePlan> planner = write.Value;
                handlers.Add(name, (app, args, ctx) => Guard(() => gate.Run(app, name, args, ctx, planner)));
            }

            return handlers;
        }

        /// <summary>
        /// Expected failures (ToolException) become their own error code. COM and other exceptions
        /// propagate to MainThreadDispatcher, which maps them to inventor_error / internal_error.
        /// </summary>
        private static BridgeReply Guard(Func<BridgeReply> body)
        {
            try
            {
                return body();
            }
            catch (ToolException ex)
            {
                return BridgeReply.Fail(ex.Code, ex.Message);
            }
        }
    }
}
