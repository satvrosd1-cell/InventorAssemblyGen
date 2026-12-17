# Root-Cause Report: Why a One-Prompt "Complete Motorcycle" Became Mostly Cylinders

## Scope and Evidence Policy
This report is based on repository code inspection and available automated tests. Runtime behavior is only marked "confirmed at runtime" if supported by logs/tests from an executed run.

- Confirmed by code: **Yes**
- Confirmed by captured failing run logs for the motorcycle request: **No (missing)**
- Confirmed by Inventor-opened output files from that failing run: **No (missing)**

## Traced Execution Paths

### Path A: "Generate Assembly" (AssemblyPlan pipeline)
1. UI gathers user prompt/conversation and selected LM Studio model.
   - `InventorAssemblyGen.AddIn/InventorAssemblyWindow.cs` `GenerateButton_Click` (lines ~501+)
2. Calls LM Studio planning:
   - `new LmStudioPlanGenerator(...).GeneratePlanAsync(...)` (lines ~540-562)
3. Receives/validates `AssemblyPlan`.
   - `InventorAssemblyGen.Core/LLM/LmStudioPlanGenerator.cs`
   - `InventorAssemblyGen.Core/Models/AssemblyPlanValidator.cs`
4. Generates CAD from validated plan:
   - `new AssemblyGenerator(_application, trace).GenerateFromPlan(...)` (lines ~587-588)
   - `InventorAssemblyGen.Core/AssemblyGenerator.cs`
5. Creates parts, then subassemblies, then top-level assembly and saves IPT/IAM files.

### Path B: "Design Machine" (MachineDesignPlan pipeline)
- Separate workflow using `MachineDesignPlanner` + `MachineDesignBuilder`.
- This path is not the one invoked by the default "Generate Assembly" button that produced the reported cylinder output.

## Ranked Confirmed Root Causes (Code-Level)

## 1) Primitive-constrained specification model in the active AssemblyPlan pipeline (highest impact)
**Evidence**
- `PartType` supports only `Box`, `Cylinder`, `Custom`.
  - `InventorAssemblyGen.Core/Models/AssemblyPlan.cs`
- LM plan instruction constrains output to this schema and dimensions for box/cylinder.
  - `InventorAssemblyGen.Core/LLM/LmStudioPlanGenerator.cs` (plan instruction)

**Impact**
Even if the user asks for a complex object, the active pipeline cannot express rich feature-level part definitions in this schema.

## 2) Geometry routing collapses semantic components to primitive generators
**Evidence**
- `PartBuilder.CreatePart` dispatches only to:
  - `BuildBoxPart`
  - `BuildCylinderPart`
  - `BuildCustomPart`
  - `InventorAssemblyGen.Core/Builders/PartBuilder.cs`
- `BuildCustomPart` routes many names (`wheel`, `fork`, `seatpost`, etc.) to cylinder; otherwise box.
  - `ShouldTreatCustomAsCylinder` in same file.

**Impact**
Different mechanical component roles can still be generated as visually similar primitives.

## 3) Assembly relationship fidelity is weak in this path (placement/constraints limitations)
**Evidence**
- Parts are inserted with identity transform unless optional per-part offset exists.
  - `InventorAssemblyGen.Core/Builders/AssemblyBuilder.cs` `PlacePart`
- Subassembly placement uses identity transform.
  - `PlaceSubAssembly` in same file.
- Constraint creation catches exceptions and logs, but does not fail generation.
  - `AddConstraint` catch block in same file.

**Impact**
Assemblies may contain overlapping/co-located parts or unconstrained layouts without failing the generation run.

## 4) Legacy parser fallback path is primitive/keyword based
**Evidence**
- `AssemblyPlanParser` maps keywords to primitive types and defaults to a box if no parts detected.
  - `InventorAssemblyGen.Core/LLM/AssemblyPlanParser.cs`

**Impact**
If this path is used, output tends toward generic primitives.

## 5) Diagnostics gap for post-mortem confirmation of specific failed runs
**Evidence**
- LM responses are traced (`LM Studio response: ...`) in `LmStudioPlanGenerator`, but persistence of run artifacts is not guaranteed.
- No captured failing motorcycle-run trace was provided with raw model response + parsed plan + generated geometry report.

**Impact**
Exact attribution for a specific past run cannot be fully runtime-confirmed without the saved trace/artifacts.

## Additional Findings
- Existing plan-quality gate rejects low-fidelity primitive-only plans for complex requests (`EnsurePlanQualityForRequest`), but current semantics are still coarse and can be improved.
- `ParseComponentStylePlan` logs that placement is not applied, while part offsets are now mapped and used for parts; constraint placement remains limited.

## What Is Confirmed vs Uncertain

### Confirmed by code
- The active assembly path is primitive-schema based.
- Geometry generation in this path is primitive-driven.
- Custom parts can be collapsed to cylinder/box.
- Constraint failures can be swallowed as log-only events.

### Not confirmed (runtime evidence missing)
- Exact raw LLM response for the failing motorcycle attempt.
- Exact saved IAM/IPT contents from that failing attempt.
- Whether constraint failures occurred during that specific run.

## Missing Diagnostics/Tests Needed for Full Runtime Confirmation
1. Persist per-run artifact bundle:
   - raw LM response text,
   - extracted plan JSON,
   - post-validation plan,
   - generation report with per-part strategy and failures.
2. Integration check that opens produced IAM and verifies:
   - occurrence count/hierarchy,
   - non-overlap/interference expectations,
   - constraint count and unresolved warnings.
3. Test that generation result is non-success when geometry/constraint critical steps fail.

## Smallest Justified Fix per Confirmed Cause
1. Primitive schema limitation:
   - Keep schema for compatibility, but enforce stronger semantic quality gate for complex requests; request replanning instead of producing primitive-only assemblies.
2. Geometry collapse in `Custom` routing:
   - Replace silent custom->primitive downgrade for complex requests with explicit error/warning and failure status.
3. Placement/constraint weakness:
   - Validate placement semantics and surface constraint failures as actionable status (not log-only).
4. Legacy fallback parser:
   - Ensure UI production path uses LM-validated plans; keep parser fallback explicit and clearly marked low-fidelity/demo.
5. Diagnostics gap:
   - Save run diagnostics artifact per generation to enable reproducible root-cause analysis.

## Regression Test Concept (object-agnostic)
Use unrelated complex requests (e.g., gearbox, robot cell, gantry subsystem) and verify:
- complex request + primitive-only plan => rejected pre-Inventor with actionable error;
- simple valid primitive request (e.g., spacer shaft) => accepted;
- multi-component role-diverse plan with valid placement => accepted;
- invalid placement or geometry failure => non-success status, not silent success.
