// Inventor calls for add_pipe_run (planning: PipePlanners.cs). Tube & Pipe Content Center parts carry
// their connections as PIPING_CONNECTION attribute sets: per connection (GROUP_NAME "Connection1", ...)
// a work point (MEMBER_NAME PATH_POINT) where the part meets the next one, a work axis (PATH_AXIS)
// along the run, and optionally a work point whose MAX_ENGAGE_CONN_NAMES names the connection: the
// socket bottom a pipe end pushes in to. Main thread only.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Inv = Inventor;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal sealed partial class InventorModelBackend
    {
        private const string PipingSet = "PIPING_CONNECTION";

        /// <summary>The connections of a Tube &amp; Pipe part file, in part coordinates (cm), outward unit directions.</summary>
        private JsonObject PipingConnections(JsonObject x)
        {
            string file = (string)x["file"]!;
            Inv._Document? doc = null;
            foreach (Inv._Document d in _app.Documents)
                if (string.Equals(d.FullFileName, file, StringComparison.OrdinalIgnoreCase))
                    doc = d;
            doc ??= (Inv._Document)_app.Documents.Open(file, false);
            if (doc is not Inv.PartDocument part)
                throw new ToolException($"'{file}' is not a part.");
            Inv.PartComponentDefinition cd = part.ComponentDefinition;

            static string? Attr(Inv.AttributeSets sets, string name)
            {
                if (!sets.NameIsUsed[PipingSet])
                    return null;
                Inv.AttributeSet set = sets[PipingSet];
                return set.NameIsUsed[name] ? Convert.ToString(set[name].Value) : null;
            }

            var points = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
            var engage = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
            foreach (Inv.WorkPoint wp in cd.WorkPoints)
            {
                string? group = Attr(wp.AttributeSets, "GROUP_NAME");
                string? member = Attr(wp.AttributeSets, "MEMBER_NAME");
                double[] at = { wp.Point.X, wp.Point.Y, wp.Point.Z };
                if (!string.IsNullOrEmpty(group) && member == "PATH_POINT")
                    points[group] = at;
                string? engages = Attr(wp.AttributeSets, "MAX_ENGAGE_CONN_NAMES");
                if (!string.IsNullOrEmpty(engages))
                    foreach (string g in engages.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                        engage[g.Trim()] = at;
            }

            Inv.Box box = cd.RangeBox;
            double[] centre =
            {
                (box.MinPoint.X + box.MaxPoint.X) / 2, (box.MinPoint.Y + box.MaxPoint.Y) / 2, (box.MinPoint.Z + box.MaxPoint.Z) / 2
            };
            var list = new JsonArray();
            foreach (Inv.WorkAxis wa in cd.WorkAxes)
            {
                string? group = Attr(wa.AttributeSets, "GROUP_NAME");
                if (string.IsNullOrEmpty(group) || Attr(wa.AttributeSets, "MEMBER_NAME") != "PATH_AXIS")
                    continue;
                Inv.Line line = wa.Line;
                double[] dir = Unit(new[] { line.Direction.X, line.Direction.Y, line.Direction.Z });
                double[] at = points.TryGetValue(group, out double[]? p) ? p : new[] { line.RootPoint.X, line.RootPoint.Y, line.RootPoint.Z };
                // Outward: away from the middle of the part (the socket of a cap points away from its body too).
                double[] fromMiddle = Sub(at, centre);
                if (Dot(fromMiddle, dir) < 0)
                    dir = Neg(dir);
                if (Norm(fromMiddle) < 1e-6 && engage.TryGetValue(group, out double[]? inner))
                    dir = Unit(Sub(at, inner));
                var c = new JsonObject
                {
                    ["name"] = group,
                    ["point"] = new JsonArray(at[0], at[1], at[2]),
                    ["dir"] = new JsonArray(dir[0], dir[1], dir[2])
                };
                if (engage.TryGetValue(group, out double[]? e))
                    c["engage"] = new JsonArray(e[0], e[1], e[2]);
                list.Add(c);
            }
            var sorted = new JsonArray(list.OrderBy(n => (string)n!["name"]!, StringComparer.OrdinalIgnoreCase).Select(n => n!.DeepClone()).ToArray());
            return new JsonObject { ["file"] = file, ["connections"] = sorted };
        }
    }
}
