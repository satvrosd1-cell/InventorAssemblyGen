# Repository Audit

## Solution and Projects
- Solution files:
  - `InventorAssemblyGen.sln`
  - `InventorAssemblyGen.slnx`
- Projects:
  - `InventorAssemblyGen.AddIn/InventorAssemblyGen.AddIn.csproj`
  - `InventorAssemblyGen.Core/InventorAssemblyGen.Core.csproj`
  - `InventorAssemblyGen.Cli/InventorAssemblyGen.Cli.csproj`
  - `InventorAssemblyGen.Launcher/InventorAssemblyGen.Launcher.csproj`
  - `InventorAssemblyGen.Core.Tests/InventorAssemblyGen.Core.Tests.csproj`

## Existing Connection Architecture
- Inventor COM connection class: `InventorAssemblyGen.Core/Services/InventorConnector.cs`
  - Attaches to running Inventor via `Marshal2.GetActiveObject("Inventor.Application")`
  - Falls back to creating instance via `Activator.CreateInstance(Type.GetTypeFromProgID("Inventor.Application"))`
- AddIn flow entry: `InventorAssemblyGen.AddIn/InventorAssemblyWindow.cs`
  - Builds provider (`LM Studio/OpenAI/Anthropic/GitHub Copilot`)
  - Sends conversation to `MachineDesignPlanner`
  - Validates plan with `DesignPlanValidator`
  - Builds CAD via `MachineDesignBuilder`

## Working Code (Confirmed)
- AddIn provider selection and cloud-consent flow
- Machine design planning pipeline (`MachineDesignPlanner`) with structured JSON plan parsing
- Inventor part/assembly generation (`MachineDesignBuilder` + `PartFeatureBuilder`)
- Parameter materialization into Inventor user parameters
- Engineering metadata extraction via Inventor mass properties to iProperties

## Dependencies
### InventorAssemblyGen.Core
- Autodesk Inventor Interop: `Autodesk.Inventor.Interop` (hint path to Inventor 2027)
- NuGet:
  - `Autodesk.Forge.DesignAutomation.Inventor.Utils` 2.0.1
  - `Newtonsoft.Json` 13.0.3
  - `System.Configuration.ConfigurationManager` 8.0.1

### InventorAssemblyGen.AddIn
- Autodesk Inventor Interop: `Autodesk.Inventor.Interop` (hint path to Inventor 2027)
- Project reference:
  - `..\InventorAssemblyGen.Core\InventorAssemblyGen.Core.csproj`
- NuGet:
  - `Newtonsoft.Json` 13.0.3

## Build/Test Commands
### Exact commands used and verified
- Build full solution:
  - `dotnet build InventorAssemblyGen.sln`

### Repository-documented commands
- Build AddIn release:
  - `dotnet build .\InventorAssemblyGen.AddIn\InventorAssemblyGen.AddIn.csproj -c Release`
- Bundle checks:
  - `powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\test-addin-bundle.ps1`
  - `powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\test-addin-installer.ps1`
- Core test harness:
  - `dotnet run --project .\InventorAssemblyGen.Core.Tests\InventorAssemblyGen.Core.Tests.csproj`

## Current Constraints / Notes
- Current build succeeds for `InventorAssemblyGen.sln`.
- Test harness project has previously shown compile issues in this workspace and may need separate repair before reliable regression execution.
