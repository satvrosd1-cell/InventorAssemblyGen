<img src="assets/icon-120.png" alt="" width="80" align="right">

# Inventor Assembly Generator

**Let Claude and other AI assistants build and edit 3D CAD models in Autodesk Inventor 2027.**

This is an Inventor add-in with a built-in **MCP server**. Describe what you want in plain language, and the assistant works in your running Inventor session, using real, editable Inventor features. Inventor asks for your approval before every AI change, and each change is one Undo step.

[**Download the installer**](../../releases/latest) · [Full guide](docs/guide.md) · [MCP tools](docs/inventor-mcp-connector.md)

## What you can ask for

- "Make a 120 x 80 x 10 mm plate with an 8 mm hole in each corner."
- "Add M8 bolts, washers and nuts through these holes."
- "Which parts in this assembly collide, and what does it weigh?"
- "Create a drawing of this part."

## What it can do

| Area | Examples |
| --- | --- |
| Parts | Sketches, extrude, revolve, holes, fillets, chamfers, parameters |
| Assemblies | Place parts, add constraints, interference checks, mass properties |
| Sheet metal | Faces, flanges, cuts, flat patterns |
| Machine parts | Shafts, springs, gears, cams, belts, keys, O-rings |
| Structures | Frames, pipe runs, weldments with real fillet welds, weld reports |
| Fasteners | Content Center bolts, nuts, washers, pins and complete bolted connections |
| Output | Drawings, model and drawing export, engineering calculators |

The add-in also has its own window, the **Assembly Generator** tab. It turns a text description into a simple assembly using a local model in LM Studio.

## Install

You need Windows 10/11 and your own licensed copy of Autodesk Inventor 2027. Claude Desktop is optional. You don't need .NET or administrator rights.

1. Download **`InventorConnector-Setup.zip`** from the [latest release](../../releases/latest).
2. Unzip it, close Inventor, and double-click **`Install Inventor Connector.bat`**.
3. Start Inventor 2027 and restart Claude Desktop. An **Assembly Generator** tab appears in Inventor.

**Claude Code:** run this once in PowerShell:

```powershell
claude mcp add inventor -- "$env:LOCALAPPDATA\InventorAssemblyGen\Cli\InventorAssemblyGen.Cli.exe" mcp-server
```

The installer adds the add-in, the MCP server and an `inventor` entry in Claude Desktop's settings (the old file is backed up). To remove it, see [Uninstall](docs/guide.md#troubleshooting).

## You stay in control

- **Approval:** Inventor asks before every AI change. Auto-approve is off unless you turn it on.
- **Undo:** each change is one Undo step.
- **Log:** every change is recorded in `%LOCALAPPDATA%\InventorAssemblyGen\audit\`.
- **Local connection:** the MCP server talks to Inventor through a pipe that only your Windows user can open. What the assistant reads from your model goes to the AI service you use.

Always check generated geometry before using it for real work.

## Documentation

- [Full guide](docs/guide.md): using the assistant window, LM Studio, command-line AI tools, building from source, troubleshooting
- [MCP connector](docs/inventor-mcp-connector.md): every tool, connection setup, macros

Found a problem? Open an [issue](../../issues).

## License

Copyright (c) 2026 Stavros D. **All rights reserved.** You may download the released installer and use the software; copying, modifying or redistributing the code needs written permission. See [LICENSE](LICENSE). Third-party components: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Autodesk and Inventor are registered trademarks or trademarks of Autodesk, Inc. Claude is a trademark of Anthropic, PBC. This project is not affiliated with, endorsed by or sponsored by Autodesk or Anthropic, and is not published or approved for listing in the Autodesk Marketplace.
