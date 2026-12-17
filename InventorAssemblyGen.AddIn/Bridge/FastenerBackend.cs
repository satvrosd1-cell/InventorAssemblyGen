// Inventor calls of insert_fastener and add_bolted_connection (planning: FastenerPlanners.cs): finds the
// seating edge of a placed fastener and inserts it into a hole edge, and reads a hole edge's circle.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Inv = Inventor;
using static InventorAssemblyGen.AddIn.Bridge.InvHelp;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal sealed partial class InventorModelBackend
    {
        private JsonObject FastenerInsert(object assembly, JsonObject x)
        {
            var asm = (Inv.AssemblyDocument)assembly;
            string name = (string)x["occurrence"]!;
            Inv.ComponentOccurrence occ = FindTopLevelOccurrence(asm, name);
            var pd = (Inv.PartComponentDefinition)occ.Definition;
            Inv.Edge seat = SeatingEdge(pd, (string)x["role"]!)
                ?? throw new ToolException($"'{name}' has no circular edge to seat it by ({(string)x["role"]!}).", BridgeErrorCodes.InventorError);
            occ.CreateGeometryProxy(seat, out object own);

            double[] box = ((JsonArray)x["box_cm"]!).Select(n => (double)n!).ToArray();
            (object target, string label) = WriteTools.ResolveEntity(_app, asm, (string)x["target_occurrence"]!, string.Empty, "circular_edge", box);
            bool opposed = (bool)x["axes_opposed"]!;
            double offset = (double)x["offset_cm"]!;

            dynamic constraints = asm.ComponentDefinition.Constraints;
            object created;
            try
            {
                created = constraints.AddInsertConstraint(own, target, opposed, offset);
            }
            catch (Exception ex) when (ex is COMException || ex is ArgumentException || ex is Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                throw new ToolException($"Inventor could not insert '{name}' into {label}: {ex.Message}", BridgeErrorCodes.InventorError);
            }
            string health = HealthName(Safe(() => (object?)((dynamic)created).HealthStatus, null)) ?? "unknown";
            if (health != "kUpToDateHealth")
                throw new ToolException($"'{name}' was inserted into {label} but the constraint's health is {health}.", BridgeErrorCodes.InventorError);
            return new JsonObject
            {
                ["constraint"] = Safe(() => (string?)((dynamic)created).Name, null),
                ["target"] = label,
                ["seatRadius_cm"] = Math.Round(((Inv.Circle)seat.Geometry).Radius, 4),
                ["health"] = health
            };
        }

        private JsonObject CircularEdgeInfo(object assembly, JsonObject x)
        {
            var asm = (Inv.AssemblyDocument)assembly;
            double[] box = ((JsonArray)x["box_cm"]!).Select(n => (double)n!).ToArray();
            (object proxy, string label) = WriteTools.ResolveEntity(_app, asm, (string)x["occurrence"]!, string.Empty, "circular_edge", box);
            dynamic circle = ((dynamic)proxy).Geometry;
            Inv.Point c = circle.Center;
            Inv.UnitVector n = circle.Normal;
            return new JsonObject
            {
                ["edge"] = label,
                ["center_cm"] = new JsonArray(c.X, c.Y, c.Z),
                ["normal"] = new JsonArray(n.X, n.Y, n.Z),
                ["radius_cm"] = (double)circle.Radius
            };
        }

        /// <summary>
        /// The circular edge a fastener sits on, in part coordinates:
        /// 'head' = the inner edge of the flat annular face under a head (where the shank starts),
        /// 'bore' = the smallest circle on a flat face (nut, washer, bearing bore),
        /// 'end' = the largest circle on a flat end face with one boundary (a pin end).
        /// </summary>
        internal static Inv.Edge? SeatingEdge(Inv.PartComponentDefinition pd, string role)
        {
            var found = new List<(Inv.Edge Edge, double Radius, Inv.Face Plane)>();
            foreach (Inv.SurfaceBody body in pd.SurfaceBodies)
            {
                foreach (Inv.Edge e in body.Edges)
                {
                    if (Safe(() => e.GeometryType != Inv.CurveTypeEnum.kCircleCurve, true))
                        continue;
                    double r = Safe(() => ((Inv.Circle)e.Geometry).Radius, 0);
                    if (r <= 0)
                        continue;
                    foreach (Inv.Face f in e.Faces)
                        if (Safe(() => f.SurfaceType == Inv.SurfaceTypeEnum.kPlaneSurface, false))
                            found.Add((e, r, f));
                }
            }
            if (found.Count == 0)
                return null;

            switch (role)
            {
                case "head":
                {
                    // An annular face (two boundaries) whose inner circle meets a cylinder of the same radius.
                    var under = found.Where(c => Safe(() => c.Plane.EdgeLoops.Count, 0) >= 2
                            && c.Radius <= found.Where(o => o.Plane == c.Plane).Max(o => o.Radius) - 1e-6
                            && NextToCylinder(c.Edge, c.Radius))
                        .OrderByDescending(c => c.Radius)
                        .ToList();
                    return under.Count > 0 ? under[0].Edge : found.OrderBy(c => c.Radius).First().Edge;
                }
                case "end":
                {
                    var ends = found.Where(c => Safe(() => c.Plane.EdgeLoops.Count, 0) == 1).OrderByDescending(c => c.Radius).ToList();
                    return ends.Count > 0 ? ends[0].Edge : found.OrderByDescending(c => c.Radius).First().Edge;
                }
                default:
                    return found.OrderBy(c => c.Radius).First().Edge;
            }
        }

        private static bool NextToCylinder(Inv.Edge e, double radius)
        {
            foreach (Inv.Face f in e.Faces)
            {
                if (Safe(() => f.SurfaceType != Inv.SurfaceTypeEnum.kCylinderSurface, true))
                    continue;
                double r = Safe(() => ((Inv.Cylinder)f.Geometry).Radius, -1);
                if (Math.Abs(r - radius) < 1e-4)
                    return true;
            }
            return false;
        }
    }
}
