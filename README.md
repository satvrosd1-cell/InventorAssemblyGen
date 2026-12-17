# Inventor Assembly Generator

Inventor Assembly Generator is a Windows add-in for Autodesk Inventor 2027. It turns a text description into a simple assembly plan using a model served locally by LM Studio, then creates Inventor part and assembly documents in a folder you choose.

It also includes an **MCP connector**, so Claude (Claude Desktop, Claude Code) and other MCP clients can read and change models in a running Inventor session: sketches, features, sheet metal, drawings, fasteners, weldments (real fillet welds), frames, shafts, springs, gears, cams, belts and engineering calculators.

This repository produces a **locally installable Autodesk add-in bundle**. It is not published or approved for listing in the Autodesk Marketplace.

## One-click install (recommended)

Requirements: Windows 10/11 and Autodesk Inventor 2027. Nothing else (the MCP server is self-contained; no .NET install needed). Claude Desktop is optional.

1. Open the [Releases](../../releases/latest) page and download **`InventorConnector-Setup.zip`**.
2. Unzip it, close Inventor, and double-click **`Install Inventor Connector.bat`**.
3. Start Inventor 2027 (an **Assembly Generator** tab appears) and restart Claude Desktop.

It installs for your Windows user only (no administrator rights): the Inventor add-in, the MCP server in `%LOCALAPPDATA%\InventorAssemblyGen\Cli`, and the `inventor` entry in Claude Desktop's config (the old file is backed up). **Auto-approve is off**: Inventor asks before every AI change. Every change is logged in `%LOCALAPPDATA%\InventorAssemblyGen\audit\` and is one Undo step. For Claude Code run `claude mcp add inventor -- "%LOCALAPPDATA%\InventorAssemblyGen\Cli\InventorAssemblyGen.Cli.exe" mcp-server`.

## License

Copyright (c) 2026 Stavros D. **All rights reserved.** You may download the released installer and use the software; copying, modifying or redistributing the code needs written permission. See [LICENSE](LICENSE). Third-party components: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Autodesk and Inventor are registered trademarks or trademarks of Autodesk, Inc. Claude is a trademark of Anthropic, PBC. This project is not affiliated with, endorsed by or sponsored by Autodesk or Anthropic. It needs your own licensed copy of Autodesk Inventor 2027.

## Install from source

Requirements:

- Autodesk Inventor 2027
- .NET 10 Desktop Runtime (the .NET SDK is needed only if building from source)
- LM Studio with its local OpenAI-compatible API enabled, for AI plan generation

1. Close Inventor if it is open.
2. Double-click `install-addin.bat` from this folder. The installer builds the add-in and installs it to your Windows user profile; administrator access is not normally required.
3. Start or restart Inventor.
4. Start Inventor. The add-in loads automatically at startup (no Add-In Manager step) and adds an **Assembly Generator** ribbon tab to the Part and Assembly environments. Click **Open Assistant** on that tab whenever you want the window; it does not open automatically at startup.
5. Close the installer terminal when it finishes. The add-in runs inside Inventor; it does not need the terminal or a PowerShell process to stay open.

For a prebuilt package, extract `dist\InventorAssemblyGen.AutodeskProfile.zip` anywhere, run `Install-InventorAssemblyGen.ps1` from the extracted folder, then restart Inventor; the add-in loads automatically. The package installer copies the files into your user Autodesk profile and updates the registration to the installed assembly path.

### One-click install with the AI connector

`scripts\build-connector-folder.ps1 -OutputRoot "$env:USERPROFILE\Desktop\Inventor AI"` (after `scripts\build-dist.ps1`) creates three folders:

- **Inventor Connector**: double-click `Install Inventor Connector.bat` with Inventor closed. It installs the add-in, a self-contained MCP server (no .NET install needed) in `%LOCALAPPDATA%\InventorAssemblyGen\Cli`, adds `inventor` to Claude Desktop's config (backing up the old file), writes an LM Studio `mcp.json` snippet, and turns **auto-approve on**.
- **Claude extension**: `Inventor-Connector.mcpb`, the MCP server as a Claude Desktop extension for other PCs (one click in Claude Desktop; the add-in must be installed separately).
- **Autodesk App Store**: the store zip (auto-approve off), the 120x120 icon and the help page. See its README for what is still needed before submitting.

**Auto-approve.** `%LOCALAPPDATA%\InventorAssemblyGen\connector-settings.json` with `{ "autoApprove": true }` makes AI write tools apply changes without the approval dialog and answers Inventor's own prompts with their defaults while a change or script runs. Changes are still audited and are one Undo step. Delete the file (or run `Turn auto-approve OFF.bat`) to be asked again. It is off when the file is missing, which is the case for the store package and `install-addin.ps1`.

The installer can also be run from PowerShell:

```powershell
.\install-addin.ps1
```

The installed files are under:

```text
%APPDATA%\Autodesk\ApplicationPlugins\InventorAssemblyGen.bundle
%APPDATA%\Autodesk\Inventor 2027\Addins
```

## Use

1. Start LM Studio, load a model, and enable its local server. The default API URL is `http://localhost:1234/v1`.
2. Enter the LM Studio API URL and choose a currently loaded model from **LM Studio model**. **Refresh Models** discovers loaded models from LM Studio; the model ID is displayed but is not editable. The initial model list is loaded when the assistant opens.
3. Enter the assembly request in **Assembly request**. You can open **AI discussion** and select **Send to AI** to refine it with follow-up questions; **Generate Assembly** is enabled whenever the request or discussion contains a user request.
4. You can also click **Generate Assembly** directly from a non-empty assembly description without starting a discussion. Choose an output folder; the AI prepares a plan from the current description and any discussion history, then asks for approval before creating Inventor files. Choose **No** to return to the discussion and refine it, or **Yes** to create the files.
5. LM Studio generation has no time limit; use **Cancel** if you want to stop waiting. The activity pane shows operational progress and model output. Inventor CAD document creation itself is synchronous and cannot be cancelled from the assistant.
6. The sidebar lists the active/configured Inventor projects and recent project folders. Drag the divider beside the sidebar to resize it. Use the **Inventor files** dropdown to browse the selected project's root or subfolders, or choose **Recently opened** to see up to 30 documents opened in Inventor. Double-click a file to open it.
7. Right-click a recent project to remove it from the recent list without deleting its folder. Right-click an Inventor file inside the selected project to permanently delete it after confirmation; files outside the project and files open in Inventor are protected.

The assistant follows the Windows **Apps use light/dark mode** setting when it opens or becomes active. Its controls, selected items, and dropdown menus use matching dark/light colors. Text boxes support standard keyboard editing shortcuts and a right-click Cut/Copy/Paste/Select All menu. This is a Windows theme fallback; Inventor's public add-in API does not expose a separate color-theme preference.
Activity is also appended to `%LOCALAPPDATA%\InventorAssemblyGen\activity.log`; the recent Inventor document list is stored in `recent-documents.json` in the same folder. The visible activity pane is cleared for each new generation; the log file and recent-document list are retained between sessions.

AI requests are sent only to the configured endpoint; the default is local LM Studio. If it is unavailable or returns invalid output, the assistant reports an error and does not silently switch to heuristic parsing.

## Supported geometry

The current generator builds basic `Box`, `Cylinder`, and `Custom` part definitions. It is a starter assembly-generation tool, not a general-purpose CAD modeler: free-form geometry, detailed holes/threads, material assignment, and precise placement constraints are not guaranteed by natural-language requests. Review generated geometry in Inventor before using it in production.

The project pane discovers existing `.iam` and `.ipt` documents without moving or copying them. Importing a folder does not reconstruct the full editable design intent or create an AI plan for manually authored Inventor files.

## AI command-line tools (Claude Code, Codex, Gemini CLI)

In the connection chip at the top right of the assistant, the provider list also offers **Claude Code CLI**, **Codex CLI** and **Gemini CLI**. These use the sign-in you already have in that tool, so no API key is needed. The add-in finds them on PATH, in `%USERPROFILE%\.local\bin`, in `%APPDATA%\npm`, and (Codex) inside the ChatGPT extension for VS Code. Each reply runs the tool once in its non-interactive mode with its own file and shell tools turned off (`claude -p --tools ""`, `codex exec --sandbox read-only`, `gemini --approval-mode plan`); the conversation is sent on standard input. Replies are not streamed and take a few seconds longer. Sign in once in a terminal first (`claude`, `codex login`, `gemini`).

**Connect Claude / Codex / Gemini CLI to Inventor** (same panel) adds the connector as the MCP server `inventor` (user scope) to every installed CLI, so they can drive Inventor from any terminal while Inventor runs. Only the `inventor` entry is added or replaced; other servers are left alone.
## Design Machine (advanced engine)

The **Design Machine (advanced)** button uses a structured machine-design plan with native Inventor extrude and revolve features, and places the parts in an assembly. Pick the provider in the window: LM Studio (local), OpenAI, or Anthropic. Cloud API keys are stored encrypted with Windows DPAPI for your user only, and you are asked before anything is sent to a cloud service. Results are concept layouts (holes, fillets, threads, sheet metal and mates are not implemented yet). Choose an empty output folder; existing files are never overwritten. This engine has not yet been verified against a live Inventor session.

## Build

Open `InventorAssemblyGen.slnx` with the .NET 10 SDK on a machine with the Inventor 2027 API installed, or run:

```powershell
dotnet build .\InventorAssemblyGen.AddIn\InventorAssemblyGen.AddIn.csproj -c Release
```

The bundle verifier and its dependency-free tests can be run with:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\test-addin-bundle.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\test-addin-installer.ps1
```

The Core regression harness can be run with:

```powershell
dotnet run --project .\InventorAssemblyGen.Core.Tests\InventorAssemblyGen.Core.Tests.csproj
```

## Troubleshooting

- **LM Studio connection error:** confirm the local server is running, check the URL, then use **Refresh Models** and select one of the models LM Studio reports as loaded.
- **AI returns text that is not a plan:** continue in **AI discussion** with the missing or corrected details and try **Generate Assembly** again. The plan parser tolerates surrounding response text and extracts the JSON object before validating it.
- **AI returns a component-style plan:** the generator converts `AssemblyName`/`Components` responses with millimetre Box/Cylinder dimensions into its plan format. Component origin coordinates and geometric constraints are not applied by the current Inventor generator; a warning is written to Activity, and components use the default placement. Ask for a plan without placement constraints if that is not acceptable.
- **Add-in does not appear:** close all Inventor windows, rerun the installer, and restart Inventor, then check **Tools > Add-Ins** shows it loaded. The registration file must use Inventor's `Standard` add-in format and is installed under the current user's Autodesk Inventor 2027 Addins folder.
- **Generation fails or geometry is unexpected:** read the assistant's error/activity log, simplify the description to supported box/cylinder geometry, and inspect the generated plan and files in Inventor.
- **Uninstall:** close Inventor, remove `InventorAssemblyGen.bundle` from `%APPDATA%\Autodesk\ApplicationPlugins`, and remove `InventorAssemblyGen.addin` from `%APPDATA%\Autodesk\Inventor 2027\Addins`.
