// Ported from InventorAssemblyGen.Mcp2\EditTools.cs. Each handler only validates and builds a
// WritePlan; it changes nothing. WriteGate decides what happens next: dryRun returns the plan,
// otherwise the user approves or denies it in Inventor, and the approved change runs in one
// transaction with an audit record. The model-controlled 'approve' argument of Mcp2 is gone.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Inv = Inventor;
using static InventorAssemblyGen.AddIn.Bridge.InvHelp;

namespace InventorAssemblyGen.AddIn.Bridge
{
    /// <summary>A validated, not yet applied change. Built on the main thread by a write tool.</summary>
    internal sealed class WritePlan
    {
        public WritePlan(Inv._Document document, string summary, JsonObject preview, bool inTransaction, Func<JsonObject> apply)
        {
            Document = document ?? throw new ArgumentNullException(nameof(document));
            Summary = summary;
            Preview = preview;
            InTransaction = inTransaction;
            Apply = apply;
        }

        /// <summary>
        /// Plan of a create tool (Tools\CreateTools.cs): no single existing document. The gate shows
        /// <paramref name="target"/>, opens no transaction of its own (the plan manages its own transaction and
        /// rollback) and reports <paramref name="undoNote"/>.
        /// </summary>
        public WritePlan(string target, string summary, JsonObject preview, string undoNote, Func<JsonObject> apply)
        {
            Document = null;
            Target = target;
            Summary = summary;
            Preview = preview;
            InTransaction = false;
            UndoNote = undoNote;
            Apply = apply;
        }

        /// <summary>Null for create-tool plans; then <see cref="Target"/> names what is changed.</summary>
        public Inv._Document? Document { get; }

        public string? Target { get; }

        /// <summary>Replaces the gate's undo text when set.</summary>
        public string? UndoNote { get; }

        /// <summary>One sentence for the approval dialog, e.g. "Set parameter d0 from 20 mm to 25 mm".</summary>
        public string Summary { get; }

        /// <summary>Before/after details; returned by dryRun and shown in the dialog.</summary>
        public JsonObject Preview { get; }

        /// <summary>false only for save_document: saving is not undoable.</summary>
        public bool InTransaction { get; }

        /// <summary>Applies the change. Runs only after approval, inside the transaction when InTransaction.</summary>
        public Func<JsonObject> Apply { get; }
    }

    internal static class WriteTools
    {
        public static IReadOnlyDictionary<string, Func<Inv.Application, JsonObject, WritePlan>> Planners { get; } =
            new Dictionary<string, Func<Inv.Application, JsonObject, WritePlan>>(StringComparer.Ordinal)
            {
                ["set_parameter"] = SetParameter,
                ["suppress_occurrence"] = (app, a) => SetSuppressed(app, a, suppress: true),
                ["unsuppress_occurrence"] = (app, a) => SetSuppressed(app, a, suppress: false),
                ["set_occurrence_visibility"] = SetVisibility,
                ["replace_occurrence_definition"] = ReplaceDefinition,
                ["add_constraint"] = AddConstraint,
                ["save_document"] = SaveDocument,
            };

        private static WritePlan SetParameter(Inv.Application app, JsonObject a)
        {
            Inv._Document doc = ResolveDocument(app, Args.Str(a, "document"));
            string name = Args.RequiredStr(a, "name");
            string expression = Args.RequiredStr(a, "expression");

            Inv.Parameter param = FindParameter(doc, name);
            string type = Safe(() => param.Type.ToString(), string.Empty);
            if (type.Contains("Reference", StringComparison.Ordinal))
                throw new ToolException($"'{name}' is a reference (driven) parameter and cannot be set.");
            string? current = Safe(() => param.Expression, (string?)null);

            return new WritePlan(doc,
                $"Set parameter '{name}' from '{current}' to '{expression}' and update the document.",
                new JsonObject
                {
                    ["parameter"] = name,
                    ["type"] = type,
                    ["currentExpression"] = current,
                    ["currentValue"] = Num(() => (double)param.Value),
                    ["units"] = Safe(() => (string?)((dynamic)param).Units, (string?)null),
                    ["newExpression"] = expression
                },
                inTransaction: true,
                apply: () =>
                {
                    try
                    {
                        param.Expression = expression;
                    }
                    catch (Exception ex) when (ex is COMException || ex is ArgumentException)
                    {
                        throw new ToolException($"Inventor rejected the expression '{expression}' for '{name}': {ex.Message}", BridgeErrorCodes.InventorError);
                    }
                    doc.Update();
                    return new JsonObject
                    {
                        ["parameter"] = name,
                        ["expression"] = Safe(() => param.Expression, (string?)null),
                        ["value"] = Num(() => (double)param.Value),
                        ["dirty"] = Safe(() => (bool?)doc.Dirty, null)
                    };
                });
        }

        private static WritePlan SetSuppressed(Inv.Application app, JsonObject a, bool suppress)
        {
            Inv._Document doc = ResolveDocument(app, Args.Str(a, "document"));
            Inv.AssemblyDocument asm = RequireAssembly(doc);
            string name = Args.RequiredStr(a, "occurrence");
            Inv.ComponentOccurrence occ = FindTopLevelOccurrence(asm, name);
            bool current = occ.Suppressed;

            return new WritePlan(doc,
                (suppress ? "Suppress" : "Unsuppress") + $" occurrence '{name}'" + (current == suppress ? " (already in that state: no change)." : "."),
                new JsonObject
                {
                    ["occurrence"] = name,
                    ["definitionFile"] = DefinitionFile(occ),
                    ["currentlySuppressed"] = current,
                    ["willSuppress"] = suppress,
                    ["noChange"] = current == suppress
                },
                inTransaction: true,
                apply: () =>
                {
                    if (occ.Suppressed != suppress)
                    {
                        if (suppress)
                            occ.Suppress();
                        else
                            occ.Unsuppress();
                    }
                    return new JsonObject { ["occurrence"] = name, ["suppressed"] = occ.Suppressed };
                });
        }

        private static WritePlan SetVisibility(Inv.Application app, JsonObject a)
        {
            Inv._Document doc = ResolveDocument(app, Args.Str(a, "document"));
            Inv.AssemblyDocument asm = RequireAssembly(doc);
            string name = Args.RequiredStr(a, "occurrence");
            bool visible = Args.RequiredBool(a, "visible");
            Inv.ComponentOccurrence occ = FindTopLevelOccurrence(asm, name);
            if (occ.Suppressed)
                throw new ToolException($"'{name}' is suppressed; unsuppress it before changing visibility.");
            bool current = occ.Visible;

            return new WritePlan(doc,
                (visible ? "Show" : "Hide") + $" occurrence '{name}'" + (current == visible ? " (already in that state: no change)." : "."),
                new JsonObject
                {
                    ["occurrence"] = name,
                    ["currentlyVisible"] = current,
                    ["willBeVisible"] = visible,
                    ["noChange"] = current == visible
                },
                inTransaction: true,
                apply: () =>
                {
                    if (occ.Visible != visible)
                        occ.Visible = visible;
                    return new JsonObject { ["occurrence"] = name, ["visible"] = occ.Visible };
                });
        }

        private static WritePlan ReplaceDefinition(Inv.Application app, JsonObject a)
        {
            Inv._Document doc = ResolveDocument(app, Args.Str(a, "document"));
            Inv.AssemblyDocument asm = RequireAssembly(doc);
            string name = Args.RequiredStr(a, "occurrence");
            string newFile = Safety.RequireLocalFile(Args.RequiredStr(a, "new_file"), "new_file", ".ipt", ".iam");
            Inv.ComponentOccurrence occ = FindTopLevelOccurrence(asm, name);
            string? currentFile = DefinitionFile(occ);

            string newExt = Path.GetExtension(newFile).ToLowerInvariant();
            string curExt = Path.GetExtension(currentFile ?? string.Empty).ToLowerInvariant();
            if (curExt.Length > 0 && curExt != newExt)
                throw new ToolException($"The occurrence references a {curExt} file; the replacement is {newExt}. Use the same kind.");
            if (string.Equals(currentFile, newFile, StringComparison.OrdinalIgnoreCase))
                throw new ToolException("The occurrence already references that file.");

            return new WritePlan(doc,
                $"Replace the file of occurrence '{name}' (this occurrence only) with '{newFile}'.",
                new JsonObject
                {
                    ["occurrence"] = name,
                    ["currentFile"] = currentFile,
                    ["newFile"] = newFile,
                    ["replaceAll"] = false,
                    ["warning"] = "Constraints to geometry that does not exist in the new file will become sick or be lost."
                },
                inTransaction: true,
                apply: () =>
                {
                    occ.Replace(newFile, false);
                    // Inventor may rename the occurrence after a replace, so report from the same object, not by name.
                    return new JsonObject
                    {
                        ["previousName"] = name,
                        ["occurrence"] = Safe(() => occ.Name, (string?)null),
                        ["definitionFile"] = DefinitionFile(occ)
                    };
                });
        }

        private static WritePlan AddConstraint(Inv.Application app, JsonObject a)
        {
            Inv._Document doc = ResolveDocument(app, Args.Str(a, "document"));
            Inv.AssemblyDocument asm = RequireAssembly(doc);
            string type = Args.RequiredStr(a, "type").ToLowerInvariant();
            if (type is not ("mate" or "flush" or "angle" or "insert"))
                throw new ToolException("'type' must be 'mate', 'flush', 'angle' or 'insert'.");
            string occOne = Args.RequiredStr(a, "occurrence_one");
            string planeOne = Args.Str(a, "plane_one") ?? "";
            string? occTwo = Args.Str(a, "occurrence_two");
            string planeTwo = Args.Str(a, "plane_two") ?? "";
            string kindOne = (Args.Str(a, "kind_one") ?? (type == "insert" ? "circular_edge" : "plane")).ToLowerInvariant();
            string kindTwo = (Args.Str(a, "kind_two") ?? (type == "insert" ? "circular_edge" : "plane")).ToLowerInvariant();
            string offset = Args.Str(a, "offset") ?? "0 mm";
            string angle = Args.Str(a, "angle") ?? "0 deg";
            bool axesOpposed = Args.Bool(a, "axes_opposed", false);
            if (kindOne != "circular_edge" && planeOne.Trim().Length == 0)
                throw new ToolException("'plane_one' is required unless kind_one is 'circular_edge'.");
            if (kindTwo != "circular_edge" && planeTwo.Trim().Length == 0)
                throw new ToolException("'plane_two' is required unless kind_two is 'circular_edge'.");

            foreach (string k in new[] { kindOne, kindTwo })
            {
                if (k is not ("plane" or "axis" or "point" or "circular_edge"))
                    throw new ToolException("'kind_one'/'kind_two' must be plane, axis, point or circular_edge.");
            }
            if (type == "insert" && (kindOne != "circular_edge" || kindTwo != "circular_edge"))
                throw new ToolException("'insert' needs two circular edges (kind 'circular_edge' with edge boxes).");
            if (type == "angle" && (kindOne is "point" or "circular_edge" || kindTwo is "point" or "circular_edge"))
                throw new ToolException("'angle' works between planes or axes.");
            if (type != "insert" && (kindOne == "circular_edge" || kindTwo == "circular_edge"))
                throw new ToolException("circular edges are used with 'insert' only.");
            if (occTwo is not null && string.Equals(occOne, occTwo, StringComparison.OrdinalIgnoreCase))
                throw new ToolException("occurrence_one and occurrence_two must be different occurrences.");
            if (occTwo is null && kindTwo == "circular_edge")
                throw new ToolException("A circular edge must belong to an occurrence ('occurrence_two').");

            // Resolving the entities is read-only (proxies are transient), so it also validates the plan.
            (object entityOne, string labelOne) = ResolveEntity(app, asm, occOne, planeOne, kindOne, Box(a, "edge_box_one", kindOne));
            (object entityTwo, string labelTwo) = ResolveEntity(app, asm, occTwo, planeTwo, kindTwo, Box(a, "edge_box_two", kindTwo));
            string amount = type == "angle" ? $"angle {angle}" : $"offset {offset}" + (type == "insert" ? (axesOpposed ? ", axes opposed" : ", axes aligned") : string.Empty);

            return new WritePlan(doc,
                $"Add a {type} constraint between {labelOne} and {labelTwo}, {amount}.",
                new JsonObject
                {
                    ["type"] = type,
                    ["entityOne"] = labelOne,
                    ["entityTwo"] = labelTwo,
                    ["offset"] = type == "angle" ? null : offset,
                    ["angle"] = type == "angle" ? angle : null,
                    ["axesOpposed"] = type == "insert" ? axesOpposed : null
                },
                inTransaction: true,
                apply: () =>
                {
                    dynamic constraints = asm.ComponentDefinition.Constraints;
                    object created;
                    try
                    {
                        // Late-bound so Inventor fills the optional InferredType/BiasPoint arguments.
                        created = type switch
                        {
                            "mate" => constraints.AddMateConstraint(entityOne, entityTwo, offset),
                            "flush" => constraints.AddFlushConstraint(entityOne, entityTwo, offset),
                            "angle" => constraints.AddAngleConstraint(entityOne, entityTwo, angle),
                            _ => constraints.AddInsertConstraint(entityOne, entityTwo, axesOpposed, offset)
                        };
                    }
                    catch (Exception ex) when (ex is COMException || ex is ArgumentException || ex is Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
                    {
                        throw new ToolException(
                            $"Inventor could not create the {type} constraint between {labelOne} and {labelTwo}: {ex.Message}. " +
                            "Common causes: both occurrences grounded, the planes are already fully constrained against each other, " +
                            "or the offset expression is invalid.", BridgeErrorCodes.InventorError);
                    }

                    var constraint = created as Inv.AssemblyConstraint;
                    string? health = Safe(() => constraint?.HealthStatus.ToString(), (string?)null);
                    string? constraintName = Safe(() => constraint?.Name, (string?)null) ?? Safe(() => (string?)((dynamic)created).Name, null);
                    if (health is not null && health != "kUpToDateHealth")
                    {
                        // Thrown inside the transaction, so the gate aborts it and no sick constraint remains.
                        throw new ToolException(
                            $"The {type} constraint was created but its health is {health} (it conflicts with existing constraints " +
                            "or cannot be solved).", BridgeErrorCodes.InventorError);
                    }

                    return new JsonObject { ["constraint"] = constraintName, ["type"] = type, ["health"] = health };
                });
        }

        private static WritePlan SaveDocument(Inv.Application app, JsonObject a)
        {
            Inv._Document doc = ResolveDocument(app, Args.RequiredStr(a, "document"));
            string? path = Safe(() => doc.FullFileName, (string?)null);
            if (string.IsNullOrEmpty(path))
                throw new ToolException("The document has never been saved. Use Save As in Inventor to give it a file name first.");

            return new WritePlan(doc,
                $"Save '{path}' to disk (this document only, not its dependents). Saving cannot be undone.",
                new JsonObject
                {
                    ["file"] = path,
                    ["dirty"] = Safe(() => (bool?)doc.Dirty, null),
                    ["saveDependents"] = false,
                    ["dirtyDependentsNotSaved"] = DirtyDependents(doc, 20)
                },
                inTransaction: false,
                apply: () =>
                {
                    doc.Save2(false); // SaveDependents = false: only this document
                    return new JsonObject { ["file"] = path, ["dirtyAfterSave"] = Safe(() => (bool?)doc.Dirty, null) };
                });
        }

        // ---------- helpers ----------

        private static Inv.Parameter FindParameter(Inv._Document doc, string name)
        {
            Inv.Parameters parameters = GetParameters(doc);
            try
            {
                return parameters[name];
            }
            catch (Exception ex) when (ex is COMException || ex is ArgumentException)
            {
                throw new ToolException($"No parameter named '{name}' in '{Safe(() => doc.DisplayName, "document")}'. Use list_parameters.");
            }
        }

        private static double[]? Box(JsonObject a, string name, string kind)
        {
            if (kind != "circular_edge")
            {
                if (a[name] is not null)
                    throw new ToolException($"'{name}' applies only to kind 'circular_edge'.");
                return null;
            }
            if (a[name] is not JsonArray arr || arr.Count != 6)
                throw new ToolException($"'{name}' must be [xmin,ymin,zmin,xmax,ymax,zmax] (cm).");
            double[] box = arr.Select(n => n is JsonValue v && v.TryGetValue(out double d) && double.IsFinite(d) ? d
                : throw new ToolException($"'{name}' must contain numbers.")).ToArray();
            if (box[0] > box[3] || box[1] > box[4] || box[2] > box[5])
                throw new ToolException($"'{name}' needs min <= max.");
            return box;
        }

        /// <summary>
        /// A work plane/axis/point or a circular edge of a top-level occurrence (as a proxy in the
        /// assembly), or a work feature of the assembly itself when <paramref name="occurrenceName"/> is null.
        /// </summary>
        internal static (object Entity, string Label) ResolveEntity(Inv.Application app, Inv.AssemblyDocument asm, string? occurrenceName, string name, string kind, double[]? box)
        {
            object key = int.TryParse(name, out int index) ? index : name;

            if (occurrenceName is null)
            {
                object own = GetWorkFeature(asm.ComponentDefinition, kind, key, "the assembly");
                return (own, $"assembly {kind} '{Safe(() => (string?)((dynamic)own).Name, name)}'");
            }

            Inv.ComponentOccurrence occ = FindTopLevelOccurrence(asm, occurrenceName);
            if (occ.Suppressed)
                throw new ToolException($"'{occurrenceName}' is suppressed.");
            object definition = occ.DefinitionDocumentType switch
            {
                Inv.DocumentTypeEnum.kPartDocumentObject => occ.Definition,
                Inv.DocumentTypeEnum.kAssemblyDocumentObject => occ.Definition,
                _ => throw new ToolException($"'{occurrenceName}' is not a part or assembly occurrence.")
            };

            object native;
            string label;
            if (kind == "circular_edge")
            {
                if (occ.DefinitionDocumentType != Inv.DocumentTypeEnum.kPartDocumentObject)
                    throw new ToolException($"Circular edges are taken from part occurrences; '{occurrenceName}' is an assembly.");
                Inv.EdgeCollection edges = EdgeSelection.Select(app, (Inv.PartComponentDefinition)definition,
                    new JsonObject { ["box_cm"] = new JsonArray(box!.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray()) }, circularOnly: true);
                if (edges.Count == 0)
                    throw new ToolException($"No circular edge of '{occurrenceName}' lies in the box [{string.Join(", ", box!)}] (cm, part coordinates).");
                native = edges[1];
                label = $"{occurrenceName} circular edge in box [{string.Join(", ", box!)}]" + (edges.Count > 1 ? $" (first of {edges.Count})" : string.Empty);
            }
            else
            {
                native = GetWorkFeature(definition, kind, key, $"'{occurrenceName}'");
                label = $"{occurrenceName} {kind} '{Safe(() => (string?)((dynamic)native).Name, name)}'";
            }
            occ.CreateGeometryProxy(native, out object proxy);
            return (proxy, label);
        }

        private static object GetWorkFeature(object componentDefinition, string kind, object key, string owner)
        {
            dynamic cd = componentDefinition;
            dynamic collection = kind switch
            {
                "axis" => cd.WorkAxes,
                "point" => cd.WorkPoints,
                _ => cd.WorkPlanes
            };
            try
            {
                return collection[key];
            }
            catch (Exception ex) when (ex is COMException || ex is ArgumentException || ex is Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                var names = new List<string>();
                int count = Safe(() => (int)collection.Count, 0);
                for (int i = 1; i <= Math.Min(count, 20); i++)
                    names.Add(Safe(() => (string)collection[i].Name, "?"));
                throw new ToolException($"No work {kind} '{key}' in {owner}. Available: {string.Join(", ", names)}.");
            }
        }

        private static JsonArray DirtyDependents(Inv._Document doc, int max)
        {
            var list = new JsonArray();
            int scanned = 0;
            foreach (Inv._Document d in doc.AllReferencedDocuments)
            {
                if (++scanned > 5000 || list.Count >= max)
                    break;
                if (Safe(() => d.Dirty, false))
                    list.Add(Safe(() => d.FullFileName, "?"));
            }
            return list;
        }
    }
}
