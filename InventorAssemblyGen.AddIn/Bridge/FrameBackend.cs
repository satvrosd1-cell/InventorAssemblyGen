// Inventor calls of frame_end_cut (planning: FramePlanners.cs). A frame member is a Structural Shapes
// part with its profile centred on the part's XY origin and its length (parameter B_L) along +Z.
// 'mitre' lengthens both members past the joint and trims each at the bisecting plane; 'trim' cuts
// one member flush against the near face of the other. Cuts are fixed work planes + TrimSolid in the
// member's own part, so every occurrence of that part file gets the cut. Main thread only.
#nullable enable
using System;
using System.Globalization;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Inv = Inventor;
using static InventorAssemblyGen.AddIn.Bridge.InvHelp;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal sealed partial class InventorModelBackend
    {
        private sealed class FrameMember
        {
            public Inv.ComponentOccurrence Occ = null!;
            public Inv.PartDocument Doc = null!;
            public double[] O = null!, X = null!, Y = null!, Z = null!;
            public double L, Hx, Hy;
            public string Name = "";
        }

        private FrameMember Member(Inv.AssemblyDocument asm, string name)
        {
            Inv.ComponentOccurrence occ = FindTopLevelOccurrence(asm, name);
            if (occ.DefinitionDocumentType != Inv.DocumentTypeEnum.kPartDocumentObject)
                throw new ToolException($"'{name}' is not a part occurrence.");
            var doc = (Inv.PartDocument)((Inv.PartComponentDefinition)occ.Definition).Document;
            Inv.Parameter? length = Safe(() => (Inv.Parameter?)doc.ComponentDefinition.Parameters["B_L"], null);
            if (length is null)
                throw new ToolException($"'{name}' is not a frame member (its part has no B_L length parameter; make members with add_frame_member).");
            Inv.Matrix m = occ.Transformation;
            double[] Col(int c) => new[] { m.get_Cell(1, c), m.get_Cell(2, c), m.get_Cell(3, c) };
            Inv.Box box = doc.ComponentDefinition.RangeBox;
            return new FrameMember
            {
                Occ = occ, Doc = doc, Name = name,
                X = Col(1), Y = Col(2), Z = Col(3), O = Col(4),
                L = (double)length.Value,
                Hx = Math.Max(Math.Abs(box.MinPoint.X), Math.Abs(box.MaxPoint.X)),
                Hy = Math.Max(Math.Abs(box.MinPoint.Y), Math.Abs(box.MaxPoint.Y))
            };
        }

        private JsonObject FrameCut(object assembly, JsonObject x)
        {
            var asm = (Inv.AssemblyDocument)assembly;
            FrameMember a = Member(asm, (string)x["occurrence"]!);
            FrameMember b = Member(asm, (string)x["other_occurrence"]!);
            string mode = (string)x["mode"]!;

            // The joint: the point between the two axes where they come closest.
            double[] w = Sub(a.O, b.O);
            double ab = Dot(a.Z, b.Z), den = 1 - ab * ab;
            if (den < 1e-6)
                throw new ToolException($"'{a.Name}' and '{b.Name}' are parallel; there is no joint to cut.");
            double ta = (ab * Dot(b.Z, w) - Dot(a.Z, w)) / den;
            double tb = (Dot(b.Z, w) - ab * Dot(a.Z, w)) / den;
            double[] pa = Add(a.O, Scale(a.Z, ta)), pb = Add(b.O, Scale(b.Z, tb));
            double gap = Norm(Sub(pa, pb));
            double reach = Math.Max(Math.Max(a.Hx, a.Hy), Math.Max(b.Hx, b.Hy));
            if (gap > reach)
                throw new ToolException($"The axes of '{a.Name}' and '{b.Name}' pass {gap * 10:0.#} mm apart; they don't meet at a joint.");
            double[] p = Scale(Add(pa, pb), 0.5);
            bool aAtStart = ta < a.L / 2, bAtStart = tb < b.L / 2;
            double[] ua = aAtStart ? a.Z : Neg(a.Z);   // from the joint into each member
            double[] ub = bAtStart ? b.Z : Neg(b.Z);

            var result = new JsonObject { ["joint_cm"] = new JsonArray(p[0], p[1], p[2]), ["mode"] = mode };
            if (mode == "mitre")
            {
                double phi = Math.Acos(Math.Clamp(Dot(ua, ub), -1, 1));
                if (phi < 10 * Math.PI / 180 || phi > 170 * Math.PI / 180)
                    throw new ToolException($"'{a.Name}' and '{b.Name}' meet at {phi * 180 / Math.PI:0.#} degrees; a mitre needs 10 to 170.");
                double[] n = Unit(Sub(ua, ub));
                foreach ((FrameMember m, bool atStart, double t, double[] keep) in new[] { (a, aAtStart, ta, n), (b, bAtStart, tb, Neg(n)) })
                {
                    double need = Math.Sqrt(m.Hx * m.Hx + m.Hy * m.Hy) / Math.Tan(phi / 2) + 0.1;
                    result[m.Name] = new JsonObject
                    {
                        ["extended_mm"] = Math.Round(Extend(m, atStart, atStart ? need - t : t + need - m.L) * 10, 2),
                        ["cut"] = TrimMember(m, p, keep)
                    };
                }
                result["angle_deg"] = Math.Round(phi * 180 / Math.PI, 2);
            }
            else
            {
                double[] m = Sub(ua, Scale(b.Z, Dot(ua, b.Z)));
                if (Norm(m) < 0.2)
                    throw new ToolException($"'{a.Name}' runs almost along '{b.Name}'; trim needs a member that meets the other one's side.");
                m = Unit(m);
                double h = Math.Abs(Dot(m, b.X)) * b.Hx + Math.Abs(Dot(m, b.Y)) * b.Hy;
                double[] q = Add(p, Scale(m, h));
                result[a.Name] = new JsonObject
                {
                    ["extended_mm"] = Math.Round(Extend(a, aAtStart, aAtStart ? -ta : ta - a.L) * 10, 2),
                    ["cut"] = TrimMember(a, q, m)
                };
            }
            result["saveNext"] = "Save the changed member parts with save_document, then the assembly.";
            return result;
        }

        /// <summary>Lengthens a member by 'ext' cm at its start (moving it back) or its end. Returns the extension made.</summary>
        private static double Extend(FrameMember m, bool atStart, double ext)
        {
            if (ext <= 0.001)
                return 0;
            if (atStart)
            {
                // The part grows at its far end and the occurrence moves back by 'ext', so earlier cuts
                // (fixed planes in part coordinates) must move forward by 'ext' to stay where they are.
                foreach (Inv.WorkPlane wp in m.Doc.ComponentDefinition.WorkPlanes)
                {
                    if (!wp.Name.StartsWith("Frame cut ", StringComparison.Ordinal))
                        continue;
                    wp.GetPosition(out Inv.Point origin, out Inv.UnitVector xAxis, out Inv.UnitVector yAxis);
                    origin.Z += ext;
                    wp.SetFixed(origin, xAxis, yAxis);
                }
            }
            Inv.Parameter length = (Inv.Parameter)m.Doc.ComponentDefinition.Parameters["B_L"];
            length.Expression = ((m.L + ext) * 10).ToString("0.###", CultureInfo.InvariantCulture) + " mm";
            m.Doc.Update();
            m.L += ext;
            if (atStart)
            {
                Inv.Matrix t = m.Occ.Transformation;
                for (int r = 0; r < 3; r++)
                    t.set_Cell(r + 1, 4, t.get_Cell(r + 1, 4) - m.Z[r] * ext);
                m.Occ.Transformation = t;
                m.O = Sub(m.O, Scale(m.Z, ext));
            }
            return ext;
        }

        /// <summary>Cuts the member's body at the plane through 'point' (assembly cm), keeping the side 'keep' points to.</summary>
        private string TrimMember(FrameMember m, double[] point, double[] keep)
        {
            Inv.TransientGeometry tg = _app.TransientGeometry;
            Inv.Matrix inverse = m.Occ.Transformation;
            inverse.Invert();
            Inv.Point local = tg.CreatePoint(point[0], point[1], point[2]);
            local.TransformBy(inverse);
            Inv.Vector dir = tg.CreateVector(keep[0], keep[1], keep[2]);
            dir.TransformBy(inverse);
            double[] k = Unit(new[] { dir.X, dir.Y, dir.Z });
            double[] seed = Math.Abs(k[0]) < 0.9 ? new double[] { 1, 0, 0 } : new double[] { 0, 1, 0 };
            double[] xAxis = Unit(Sub(seed, Scale(k, Dot(seed, k))));
            double[] yAxis = Cross(k, xAxis);

            Inv.PartComponentDefinition pd = m.Doc.ComponentDefinition;
            Inv.WorkPlane plane = pd.WorkPlanes.AddFixed(local, Uv(xAxis), Uv(yAxis), false);
            plane.Visible = false;
            Safe(() => { plane.Name = "Frame cut " + pd.WorkPlanes.Count; return true; }, false);
            if (pd.SurfaceBodies.Count == 0)
                throw new ToolException($"'{m.Name}' has no solid body to cut.");
            // Which side TrimSolid's flag removes depends on how Inventor orients the plane's normal, so
            // don't trust it: cut, then check that what is left lies on the 'keep' side (the centroid of
            // a body inside a half-space is inside it). If not, undo the cut and remove the other side.
            Inv.SurfaceBody body = pd.SurfaceBodies[1];
            foreach (bool removePositive in new[] { false, true })
            {
                Inv.SplitFeature feature = pd.Features.SplitFeatures.TrimSolid(plane, body, removePositive);
                string health = HealthName(Safe(() => (object?)feature.HealthStatus, null)) ?? "unknown";
                if (health == "kUpToDateHealth" && KeptSide(pd, local, k) > 0)
                    return Safe(() => feature.Name, "cut");
                feature.Delete(false, false, false);
                body = pd.SurfaceBodies[1];
            }
            throw new ToolException($"Inventor could not cut '{m.Name}': neither side of the cut plane leaves the member's body.", BridgeErrorCodes.InventorError);
        }

        /// <summary>Signed distance of the part's centre of mass from the cut plane along k (0 or less: wrong side or nothing left).</summary>
        private static double KeptSide(Inv.PartComponentDefinition pd, Inv.Point onPlane, double[] k)
        {
            if (pd.SurfaceBodies.Count == 0 || pd.SurfaceBodies[1].FaceShells.Count == 0)
                return 0;
            Inv.MassProperties mp = pd.MassProperties;
            if (mp.Volume < 1e-9)
                return 0;
            Inv.Point c = mp.CenterOfMass;
            return (c.X - onPlane.X) * k[0] + (c.Y - onPlane.Y) * k[1] + (c.Z - onPlane.Z) * k[2];
        }
    }
}
