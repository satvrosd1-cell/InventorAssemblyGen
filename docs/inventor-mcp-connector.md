# Inventor MCP connector

An MCP server that lets Claude (Claude Code, Claude Desktop, LM Studio) drive a running Autodesk Inventor 2027.
`InventorAssemblyGen.Cli` speaks MCP over stdio and forwards each call over the named pipe `InventorAssemblyGen.Mcp`
to the add-in, which executes it inside the Inventor process. There is no out-of-process COM fallback.

## Install

One click: run `scripts\build-dist.ps1`, then `scripts\build-connector-folder.ps1 -OutputRoot <folder>`, and double-click
`Inventor Connector\Install Inventor Connector.bat` (see the README). `dist\InventorAssemblyGen.AutodeskProfile.zip` now also
contains the MCP server, published self-contained for win-x64 (`Cli\InventorAssemblyGen.Cli.exe`, no .NET install needed);
its `Install-InventorAssemblyGen.ps1` installs it to `%LOCALAPPDATA%\InventorAssemblyGen\Cli`, registers it in Claude Desktop
(`-SkipMcpConfig` to skip) and, with `-AutoApprove`, turns auto-approve on. The `.mcpb` in `Claude extension\` installs the same
server as a Claude Desktop extension. ChatGPT cannot use this local stdio server; it needs a hosted HTTPS MCP server.

Every tool in `tools/list` carries `annotations` with a `title`, `readOnlyHint` and `destructiveHint` (Claude uses them for
permissions: destructive tools ask in Claude unless you allow them there).

Alternatively, build from source with `install-addin.ps1` as below.

1. Build and install the add-in (the Release build copies `InventorAssemblyGen.ScriptCompiler.dll` and `Microsoft.CodeAnalysis*.dll`, needed by the script runner, into the bundle; they are loaded into a private load context so they never clash with the Roslyn copy Inventor itself loads):
   ```powershell
   .\install-addin.ps1
   ```
   This installs to `%APPDATA%\Autodesk\ApplicationPlugins\InventorAssemblyGen.bundle` and registers the add-in under `Inventor 2027\Addins`.
   (`-DestinationRoot <folder>` installs elsewhere, e.g. for a dry run.)
2. Build the CLI: `dotnet build InventorAssemblyGen.Cli -c Debug`.
3. Start Inventor 2027 and check **Manage > Add-Ins** shows "Inventor Assembly Generator" loaded.

## Connect

The server command is `dotnet <repo>\InventorAssemblyGen.Cli\bin\Debug\net10.0-windows\InventorAssemblyGen.Cli.dll mcp-server`.

- **Claude Code**: `.mcp.json` at the repo root (server name `inventor`) is picked up automatically; approve it on first use.
- **Claude Desktop**: merge `docs/claude_desktop_config.example.json` into `%APPDATA%\Claude\claude_desktop_config.json`, then restart Claude Desktop.
- **LM Studio**: paste `docs/lmstudio.mcp.json` into the `mcp.json` editor (Program tab).

MCP clients read the tool list once at start-up: restart the client (or its MCP server) after installing or updating
the connector to pick up new tools such as `inventor_macro` and `inventor_knowledge`.

If Inventor is not running or the add-in is not loaded, every tool returns:
`Inventor add-in not running — start Inventor 2027 with the InventorAssemblyGen add-in loaded.`

Each tool call opens its own pipe connection, and the add-in serves one call at a time. While another MCP client
(e.g. a second Claude session) has a call in flight, calls return code `busy`
("Another MCP client is using Inventor right now; try again."). If the add-in sends no response within 630 s the call
returns code `timeout` ("No response from the Inventor add-in."). The pipe is restricted to the current Windows user.

## Tools

New:

- `inventor_read` - `queryType`: `status`, `document` (`open`/`recent`/`search`), `apiDocumentation` (regex search of the interop; signatures only), `screenshot` (PNG, 32-4096 px, `keepView`), `activeCommand`.
- `inventor_update` - `featureType`: `undo` or `redo` on the active document. Undo is refused ("Nothing to undo in the active document.") unless the most recent transaction belongs to the active document and is not its creation/open; redo likewise only redoes the active document's most recently undone transaction.
- `inventor_execute` - `featureType`: `script` (run C#), or `document` (`open`, `close`, `save`).
- `inventor_macro` - `operation`: `list`, `get`, `save`, `delete` (stored script macros, see [Macros](#macros)) or `run` (executes one as a script). Everything but `run` is served by the CLI from files and works with Inventor closed.
- `inventor_knowledge` - `operation`: `list`, `search`, `read` over the user's reference documents (see [Knowledge folders](#knowledge-folders)). Read-only, served by the CLI, works with Inventor closed.

Existing (unchanged names and schemas, now run in-process):

- `detect_inventor_capabilities` - Detect active Inventor session/version/add-ins/analysis capabilities.
- `inspect_assembly` - Read-only assembly inspection: hierarchy, materials, mass properties, constraints, interference.
- `get_mass_properties` - Read-only extraction of assembly mass properties.
- `check_interference` - Read-only interference findings from active assembly.
- `run_supported_stress_analysis` - Attempt native stress analysis automation path and return supported status/results.
- `redesign_and_reanalyze` - Apply parameter changes to a controlled copy, regenerate, inspect, and reanalyze.
- `inventor_get_status` - Get current Inventor session status including active document and version.
- `inventor_open_document` - Open an existing Inventor document by path.
- `inventor_close_document` - Close the currently active Inventor document.
- `inventor_save_document` - Save the currently active Inventor document.
- `inventor_list_recent_documents` - List recently opened Inventor documents.
- `cad_create_sketch` - Create a new sketch on a specified work plane of the active part.
- `cad_add_extrusion` - Add an extrusion feature to the active part from a named sketch.
- `cad_add_revolve` - Add a revolve feature to the active part from a named sketch.
- `cad_add_hole` - Add a hole feature to the active part from a named sketch.
- `assembly_create_component` - Create a new component in the active assembly.
- `assembly_place_component` - Place a component into the active assembly at specified position.

### Bridge tools

The 45 tools the earlier `InventorAssemblyGen.Bridge` pipe served (through the separate `InventorAssemblyGen.Mcp` stdio server) are now served by this connector, from the same add-in and pipe as the tools above, together with 7 sheet metal tools, `create_drawing`, `insert_fastener` and `add_bolted_connection` added since: 55 Bridge tools, 77 in all with the connector's own 22. The ported tools keep their names, descriptions and input schemas (catalog: `InventorAssemblyGen.Core/Mcp/Bridge/`; handlers: `InventorAssemblyGen.AddIn/Bridge/`). They carry MCP `annotations` (`readOnlyHint`, `destructiveHint`, `openWorldHint: false`); the connector's own tools have none.

- Read: `list_open_documents`, `get_document_info`, `list_occurrences`, `get_occurrence_tree`, `find_occurrences_by_name`, `list_parameters`, `list_features`, `bridge_get_mass_properties`, `find_interferences`, `list_sketches`, `list_work_planes`, `get_sketch_geometry`, `get_iproperties`, `list_constraints`, `list_library_generators`, `list_content_center`.
- Write (approval in Inventor): `set_parameter`, `suppress_occurrence`, `unsuppress_occurrence`, `set_occurrence_visibility`, `replace_occurrence_definition`, `add_constraint`, `save_document`, `create_document`, `open_document`, `save_document_as`, `close_document`, `create_sketch`, `add_sketch_entities`, `add_sketch_constraints`, `add_sketch_dimensions`, `extrude`, `revolve`, `hole`, `fillet`, `chamfer`, `create_work_plane`, `set_user_parameters`, `set_iproperties`, `add_occurrence`, `place_content_center_part`, `batch_apply`, `undo_last_bridge_operation`.
- Sheet metal (write, approval in Inventor): `sheet_metal_convert` (optional `thickness_cm`, at most 5), `sheet_metal_face` (closed sketch), `sheet_metal_contour_flange` (open sketch path, `distance_cm`, `direction`), `sheet_metal_flange` (`edges` selector, `height_cm`, `angle_deg` 0 to 180, default 90), `sheet_metal_cut` (closed sketch, cut through the sheet both ways), `sheet_metal_corner_round` (`edges`, `radius_cm`) and `sheet_metal_flat_pattern` (creates or updates it and returns length, width and bend count). All except convert refuse a part that is not sheet metal. They are batchable.
- Fasteners (write, approval in Inventor): `insert_fastener` places a Content Center fastener (hex_bolt ISO 4017, socket_screw ISO 4762, nut ISO 4032, washer ISO 7089, dowel_pin ISO 2338 m6, clevis_pin ISO 2341 A, grooved_pin ISO 8742, bearing ISO 15) and seats it on a hole edge with an insert constraint; the fastener's own seating edge (under the head, the bore, or a pin end) is found automatically. `add_bolted_connection` adds bolt, washers and nut through two hole edges and picks the shortest standard bolt length that covers the grip, washers, nut and two pitches. Part files go to `<assembly folder>\Fasteners\` and are reused per size.
- Drawings (approval in Inventor): `create_drawing` makes a new .idw/.dwg from the metric ISO template: base view, projected views and a shaded iso view on a 2 x 2 grid that follows the standard's projection angle, a standard scale that fits the sheet, a structured parts list at the top right and balloons for assemblies, optional retrieved model dimensions, an optional flat pattern sheet for sheet metal parts, and an optional PDF (`pdf_path`). It runs in the file phase of a batch.
- Export (approval in Inventor): `export_model`, `export_drawing`. `export_model` with `format: "dxf"` writes a sheet metal part's flat pattern (outer profile, inner profiles and bend lines on separate layers).

Name collisions: only `get_mass_properties` exists in both. The connector's argument-less `get_mass_properties` keeps its name and schema; the Bridge tool is served as `bridge_get_mass_properties` (same schema, description notes the rename). Any other Bridge name is checked after the connector's own tools, so a connector tool always wins.

Approval and safety (unchanged from the Bridge):

- Write and export tools accept `dryRun: true`, which returns the plan and changes nothing.
- Auto-approve: with `{ "autoApprove": true }` in `%LOCALAPPDATA%\InventorAssemblyGen\connector-settings.json` (read on every call) there is no dialog: the change is audited as `auto_approved` and applied with `SilentOperation` on, so Inventor's own prompts take their default answer; `inventor_execute` scripts also run with `SilentOperation` on. Off when the file is missing or holds anything but `true`.
- Otherwise the add-in shows a modal "Approve change to Inventor model?" dialog owned by Inventor's main window. Deny is the default; it auto-denies after 120 s (`approval_timeout`); Deny gives `approval_denied`. Approved changes run in one named transaction (`Claude MCP: <tool>`), aborted on any error.
- Every dry run, request, approval, denial and outcome is appended to `%LOCALAPPDATA%\InventorAssemblyGen\audit\<yyyy-MM-dd>.jsonl`; if the audit log cannot be written the change is refused. Paths for create/save-as/export are limited by `%LOCALAPPDATA%\InventorAssemblyGen\allowlist.json` (create policy). Without that file, writes are allowed under `Documents\Inventor AI` (created on first use) and reads under `Documents`, for the current Windows user. The file replaces these defaults: `{"write": ["C:\\..."], "read": ["C:\\..."]}`.
- Read-only documents (`document_read_only`), a running Inventor command, Inventor not ready, or an open modal dialog (`busy`) refuse the call before anything changes.
- Waits: Bridge write/export tools 600 s (the approval dialog is closed as cancelled 10 s before that, or as soon as the calling client disconnects from the pipe, and an approval that arrives after the caller gave up is not applied); Bridge read tools 60 s. Only one request runs at a time, so a second call while the dialog is open returns `busy`. If a write/export tool still times out after the change was approved, the change may still be applying: check the model and the audit log before retrying.
- Error codes: Bridge errors map onto the connector's codes (`invalid_args`, `unknown_tool`, `busy`, `addin_unavailable`, `internal_error`) plus `inventor_error`, `document_not_found`, `document_read_only`, `path_not_allowed`, `approval_denied`, `approval_timeout`.

Deploy the Cli and the add-in together. The Cli lists the tool catalog compiled into it and the add-in serves the one compiled into the add-in; there is no handshake that compares the two, so after a change to either catalog an old Cli can list tools the add-in rejects as `unknown_tool` (or miss new ones), and an old add-in can serve tools with outdated schemas. Rebuild and redeploy both, then restart Inventor and the MCP client.

Not ported: the separate Bridge pipe server (`AssemblyBridgeServer`), the `InventorAssemblyGen.Mcp` stdio server, `InventorAssemblyGen.Mcp2` and the Bridge panel UI.

## Scripts

`inventor_execute` with `featureType: "script"` compiles C# with Roslyn and runs it inside Inventor. The source must declare
`public static class Script { public static object Run(Inventor.Application app) }`. Implicit usings: `System`,
`System.Collections.Generic`, `System.Linq`, `System.Globalization`, `Inventor`. Console output and the return value come back as the result.
Options in `object`: `readOnly` (default false), `timeoutSeconds` (default 120, max 600),
`args` and `compileOnly` (below). Do not catch exceptions inside
scripts; let them surface. Inventor API lengths are in centimetres.

```csharp
public static class Script
{
    public static object Run(Inventor.Application app)
    {
        var doc = (PartDocument)app.ActiveDocument;
        var def = doc.ComponentDefinition;
        var tg = app.TransientGeometry;

        // Sketch a 4 x 3 cm rectangle on the XY plane (WorkPlanes item 3).
        var sketch = def.Sketches.Add(def.WorkPlanes[3], false);
        sketch.SketchLines.AddAsTwoPointRectangle(tg.CreatePoint2d(0, 0), tg.CreatePoint2d(4, 3));

        // Extrude it 2 cm.
        var profile = sketch.Profiles.AddForSolid(false);
        var extrude = def.Features.ExtrudeFeatures.CreateExtrudeDefinition(
            profile, PartFeatureOperationEnum.kNewBodyOperation);
        extrude.SetDistanceExtent(2, PartFeatureExtentDirectionEnum.kPositiveExtentDirection);
        def.Features.ExtrudeFeatures.Add(extrude);

        return "Extrude features: " + def.Features.ExtrudeFeatures.Count;
    }
}
```

`object.args` is an object whose values are all strings. When present, the script must declare the two-argument form
`public static object Run(Inventor.Application app, IReadOnlyDictionary<string,string> args)`; if it only has the
one-argument form the call fails with `invalid_args` ("Script does not accept args"). Without `args`, the one-argument
form is used if present, otherwise the two-argument form receives an empty dictionary. Values are always strings: parse
numbers with `CultureInfo.InvariantCulture` (`double.Parse(args["w"], CultureInfo.InvariantCulture)`), never with the
current culture, so `4.5` works on a machine that uses `,` as decimal separator.

`object.compileOnly: true` compiles the script and returns `{"compiled": true, "signatures": [...]}` listing the `Run`
forms it declares (`Run(Application)` and/or `Run(Application, IReadOnlyDictionary<string,string>)`) without running it.
It does not touch the active document or transactions and is allowed while an Inventor command is active. A compile
failure returns `compile_error`. `inventor_macro` `save` uses it to verify scripts.

## Macros

`inventor_macro` keeps reusable scripts on this computer, so a procedure proved once can be re-run with different sizes
instead of regenerating code. Each macro is one file, `%APPDATA%\InventorAssemblyGen\macros\<name>.json`. Names are
lowercase letters, digits and `-` (1-64 characters, starting with a letter or digit). Files are written atomically
(temp file, then replace) and `createdUtc` survives an overwrite.

```json
{
  "name": "box-wdh",
  "description": "Rectangular block on XY, sizes in cm",
  "script": "public static class Script { ... }",
  "parameters": [
    { "name": "w", "type": "number", "default": "4", "description": "Width (cm)" },
    { "name": "h", "type": "number", "default": "3" },
    { "name": "d", "type": "number", "default": "2" }
  ],
  "tags": ["part", "primitive"],
  "readOnly": false,
  "verified": true,
  "createdUtc": "2026-10-30T12:00:00Z",
  "updatedUtc": "2026-10-30T12:00:00Z",
  "lastRun": { "utc": "2026-10-30T12:05:00Z", "ok": true, "error": null }
}
```

| operation | Arguments | Result |
|---|---|---|
| `list` | `tag?` | `{macros: [{name, description, parameters, tags, readOnly, verified, lastRun}], invalid: [{file, reason}]}` (no scripts). Files that cannot be parsed are listed under `invalid`, not dropped. |
| `get` | `name` | The full macro including `script`. Unknown name: `invalid_args`; corrupt file: `unsupported`. |
| `save` | `name`, `description`, `script`, `parameters?`, `tags?`, `readOnly?`, `overwrite?` | `{macro, verified, warning}` (macro without script). |
| `delete` | `name`, `userConfirmedDelete` | `{deleted, movedTo}`. |
| `run` | `name`, `args?`, `timeoutSeconds?` (1-600) | The `inventor_execute` result, plus a text block `{macro, args}` with the normalised arguments. Records `lastRun`. |

**Parameters.** `name` is 1-32 characters (letters, digits, `_`, not starting with a digit) and unique; `type` is
`string`, `number`, `integer` or `boolean`; `default` is an optional string (a parameter without one is required) that
must itself be valid for the type. On `run`, `args` must be a JSON object: unknown keys, missing required parameters and
invalid values are all reported together as `invalid_args`. A `number` or `integer` may be a JSON number or a string, a
`boolean` is `true`/`false` or the string `"true"`/`"false"`, a `string` must be a JSON string. Strings are parsed with
the invariant culture (`.` as decimal separator). The script always receives strings (numbers in round-trip format,
booleans as `true`/`false`) and must parse them with `CultureInfo.InvariantCulture`.

**Save.** The script is compile-checked through the add-in (`compileOnly`); a compile error returns `compile_error` and
nothing is written. If parameters are declared, the script must declare the two-argument `Run`. With the add-in not
running, the macro is still saved, uncompiled, with `verified: false` and a `warning`. Only `addin_unavailable` saves unverified: if the add-in answers `busy` or `timeout` to the compile check, the save fails and nothing is written. `run` executes the stored script
as exactly one `inventor_execute` call, so everything under [Safety](#safety) applies (one undo step named
`Claude script`, `readOnly` rollback, timeouts, `command_active`). `lastRun` records the outcome; failing to record it
adds a warning but never changes the run result.

**Confirmations.** Saving over an existing macro without `overwrite: true` returns `confirmation_required`; so does
deleting without `userConfirmedDelete: true`. Set these only after the user explicitly agreed. Delete never erases: the
file moves to `macros\.trash\<name>.<utc-ticks>.json`, and moving it back (renamed to `<name>.json`) restores it.

Example: the box script above as a macro with three parameters. `save` arguments:

```json
{
  "operation": "save",
  "name": "box-wdh",
  "description": "Rectangular block on XY; w, h, d in cm",
  "parameters": [
    { "name": "w", "type": "number", "default": "4" },
    { "name": "h", "type": "number", "default": "3" },
    { "name": "d", "type": "number", "default": "2" }
  ],
  "tags": ["part", "primitive"],
  "script": "<the C# below>"
}
```

```csharp
public static class Script
{
    public static object Run(Inventor.Application app, IReadOnlyDictionary<string, string> args)
    {
        double w = double.Parse(args["w"], CultureInfo.InvariantCulture);
        double h = double.Parse(args["h"], CultureInfo.InvariantCulture);
        double d = double.Parse(args["d"], CultureInfo.InvariantCulture);

        var doc = (PartDocument)app.ActiveDocument;
        var def = doc.ComponentDefinition;
        var tg = app.TransientGeometry;

        // Sketch a w x h cm rectangle on the XY plane (WorkPlanes item 3).
        var sketch = def.Sketches.Add(def.WorkPlanes[3], false);
        sketch.SketchLines.AddAsTwoPointRectangle(tg.CreatePoint2d(0, 0), tg.CreatePoint2d(w, h));

        // Extrude it d cm.
        var profile = sketch.Profiles.AddForSolid(false);
        var extrude = def.Features.ExtrudeFeatures.CreateExtrudeDefinition(
            profile, PartFeatureOperationEnum.kNewBodyOperation);
        extrude.SetDistanceExtent(d, PartFeatureExtentDirectionEnum.kPositiveExtentDirection);
        def.Features.ExtrudeFeatures.Add(extrude);

        return "Extrude features: " + def.Features.ExtrudeFeatures.Count;
    }
}
```

Run it with `{"operation": "run", "name": "box-wdh", "args": {"w": 6, "h": 2.5, "d": 1}}`; omitted arguments take their defaults.

## Knowledge folders

`inventor_knowledge` gives Claude read-only access to the user's reference documents (design standards, company rules).
The folders are listed in `%APPDATA%\InventorAssemblyGen\knowledge.json`, which only the user edits; no tool writes it.
Without the file every operation returns `unsupported` with the expected path and an example.

```json
{ "folders": ["C:\\Standards", "D:\\Company\\Design Rules"] }
```

| operation | Arguments | Result |
|---|---|---|
| `list` | none | `{folders: [{path, exists, files, byType, ignored}], unreadable: [{path, reason}]}`. `ignored` counts files with other extensions. |
| `search` | `query`, `limit?` (1-100, default 20), `folder?` | `{hits: [{path, location, snippet}]}`. |
| `read` | `path`, `offset?` (default 0), `maxChars?` (default 20,000, max 100,000) | `{path, offset, length, totalLength, nextOffset, text}`; `nextOffset` is `null` at the end, otherwise pass it as `offset` to continue. |

- **Formats:** `.md`, `.txt`, `.csv` (UTF-8, with or without BOM) and text-based `.pdf`. Other files are ignored. PDF text is extracted with [PdfPig](https://github.com/UglyToad/PdfPig) 0.1.16 (Apache-2.0); `read` joins pages with `\n\f[page N]\n` markers.
- **Limits:** files over 20 MB are not indexed (`too_large` under `unreadable`; `read` returns `unsupported`). Scanned PDFs have no extractable text and OCR is not supported: they appear as `no_text` under `unreadable` and `read` returns `unsupported`. Encrypted or corrupt files appear as `unreadable` with the parser's message.
- **Search:** case- and accent-insensitive (`Διάσταση` finds `ΔΙΑΣΤΑΣΗ`, final sigma included; letters with no accent decomposition such as `Ø` stay distinct from `O`); queries are literal text, never patterns. Every whitespace-separated word of `query` must occur in the same chunk (one PDF page, or a 40-line block of a text file). `location` is `page N` or `lines A-B`; the snippet is about 300 characters around the first match. Hits are ordered by number of term occurrences, then path. `folder` must equal one of the configured roots exactly (case-insensitive, trailing separator ignored), otherwise `invalid_args`.
- **Containment:** `read` accepts only paths inside a configured folder. The path is made absolute and every symlink, junction or other reparse point on the way is resolved; the final target must still lie under a configured root, otherwise `invalid_args` ("Path is outside the configured knowledge folders"). Enumeration (`list`, `search`) never follows directory reparse points that have a link target (junctions, symlinked folders, mount points): each one is counted under that folder's `ignored`. Any directory reparse point that has no link target is walked like an ordinary folder (no cloud-provider check is made; OneDrive Files On-Demand marks every folder, the root included, this way), to a maximum depth of 64; deeper folders are listed under `unreadable` as `too_deep`. File reparse points (file symlinks, OneDrive/Cloud Files placeholders) are resolved with the same containment check: a contained, readable one is indexed like any file; one whose target lies outside the configured folders is listed under `unreadable` with reason `reparse_point: target outside the configured knowledge folders` (other failures: `reparse_point: <message>`). Online-only OneDrive files (attributes `RecallOnDataAccess`/`RecallOnOpen`) are counted in `files`/`byType` but never opened, because opening would download them: they are listed under `unreadable` with reason `online_only: not downloaded; set the folder to "Always keep on this device" in OneDrive to index it`, `search` skips them and `read` returns `unsupported`. A folder or entry that cannot be accessed (including a configured root) is listed under `unreadable` with reason `inaccessible: <message>`. Nothing is dropped silently. `knowledge.json` folder entries must be absolute paths; a relative or drive-relative entry (`Standards`, `C:`) is rejected with `unsupported`.
- **Cache:** extracted text is kept in memory per CLI process and refreshed when a file's last-write time or size changes. Transient I/O errors (a locked file) are reported but not cached.

## Safety

- A script that changes the active document runs in one transaction named `Claude script`: success is a single undo step, an exception aborts and leaves the active document unchanged.
- The transaction, rollback and undo step cover **only the active document**. Changes to other open documents, new documents and files written to disk are not rolled back. Scripts must not call `Save`, `SaveAs` or `Close` or create-and-save documents; use `featureType: "document"` instead. The result reports `otherDocumentsChanged` (with a `warning` when true).
- `readOnly: true` always rolls back after the run; the result reports `dirtyChanged`, which compares the dirty flag with `dirtyBefore` (if the document was already modified, further changes cannot be detected). With no active document nothing can be rolled back and the result warns about it.
- No active document: the script runs without a transaction (`"transaction": "none (no active document)"`), so it is not an undo step.
- `ScreenUpdating`, `SilentOperation` and `UserInteractionDisabled` are restored after every script.
- Script console output and return value are each capped at 100,000 characters (`…[truncated N chars]`).
- A non-read-only script, undo and redo are refused with `command_active` while an Inventor command is running; finish or cancel it first.
- Closing a dirty document needs `userConfirmedSaveAndClose` or `userConfirmedCloseWithoutSave`; save only when the user asks. The legacy `inventor_save_document` / `inventor_close_document` tools have no confirmation step; prefer `inventor_execute` `featureType: "document"`.
- Saving (`save`, save-and-close and `inventor_save_document`) is checked against the disk. It is refused while the document, or anything it references, has never had a file, because Inventor's Save would return without error and write nothing. Afterwards a modified document must have a new file timestamp and no writable reference may still be modified, or the call returns `internal_error`. On success, `written` says whether the document had changes to write.
- Waits inside the add-in: scripts get `timeoutSeconds` + 5 s; `inventor_execute` document operations 120 s; `redesign_and_reanalyze`, `run_supported_stress_analysis`, `inspect_assembly`, `check_interference`, `get_mass_properties` and `inventor_open_document` 600 s; everything else 60 s.
- A call that outlives its timeout after it started returns code `timeout` with "Timed out after Ns; the script may still be running inside Inventor and cannot be safely aborted." The work keeps running, and further calls return code `busy` ("Inventor is still running a previous request.") until it ends. A call that times out before Inventor's UI thread picked it up is cancelled and never runs.
- Workspace document search skips `OldVersions` folders.

## Differences from the Fusion connector

- Read-only is enforced by rollback (transaction abort), not by blocking edits up front.
- `activeCommand` returns only the command name.
- Timed-out scripts may keep running inside Inventor.
- API docs contain signatures only, no descriptions.
- Scripts are C#, not Python.

## Verification

Live run on 2026-10-30 against Autodesk Inventor 2027.1 (build of commit 9ec4626), driving the real
`InventorAssemblyGen.Cli mcp-server` bridge over stdio, one process per call, on an unsaved scratch part.

| # | Check | Result |
|---|---|---|
| 1 | `inventor_read status` | PASS — `2027.1`, active `Part1`, type `part` |
| 2 | Script builds a 4×3×1 cm box; iso screenshot | PASS — `Extrusion1`, transaction `committed`; screenshot shows the box |
| 3 | Script cuts a Ø1.2 cm hole; one `undo` reverts it; `redo` restores it | PASS — features 2 → 1 → 2 |
| 4 | `readOnly` script that adds a feature | PASS — transaction `aborted`, feature count unchanged |
| 5 | Compile error / runtime exception | PASS — `[compile_error] 3:10: …undefinedThing…`; `[script_error] InvalidCastException … (script line 4)` with captured output `before boom Ø20 °` |
| 6 | `apiDocumentation` for `^WorkPlanes$` | PASS — 20 member signatures |
| 7 | `document close` on a dirty part without flags | PASS — `[confirmation_required]`, nothing closed |
| 8 | Existing tools `inspect_assembly`, `inventor_get_status` through the pipe | PASS |
| 9 | Bridge with no add-in running | PASS — `[addin_unavailable] Inventor add-in not running — …` |
| — | `undo` on a brand-new document | PASS — refused: "Nothing to undo in the active document." |
| — | `activeCommand` while idle | PASS — `AppSelectNorthwestArrowCmd`, `isDefaultCommand: true` |

Defects the live run found and fixed before this table: Inventor's own `Microsoft.CodeAnalysis` 4.13 (loaded for iLogic)
is API-incompatible with NuGet Roslyn, so the script compiler now runs in an isolated load context; Inventor reports its idle
select tool as the active command; undo could undo the document's own creation. Observed Inventor behaviour: any script,
even `readOnly`, clears the redo list.


### Phase 2A (macros, knowledge folders, hardening)

Live run on 2026-10-30/31 against Autodesk Inventor 2027.1 (Education), Windows 11 with an el-GR locale (decimal comma),
add-in and Cli built from commit 1a0b7f7. The real `InventorAssemblyGen.Cli mcp-server` bridge was driven over stdio, one process per call,
on unsaved scratch parts only. Test macros were deleted to `macros\.trash` afterwards.

| # | Check | Result |
|---|---|---|
| 1 | Save `box-wdh` (two-argument `Run`, parameters `w`, `h`, `d` with default `d=1`) | PASS: `verified: true`; `Ø`/`°` in the description round-trip |
| 2 | Run `{w:4,h:3,d:1}` then `{w:2,h:2,d:5}`; one `undo` | PASS: bodies `[4x3x1] [2x2x5]`, after undo `[4x3x1]` only |
| 3 | Run with `{w:"abc"}` | PASS: `[invalid_args] Invalid args: w: 'abc' is not a finite number (use '.' as decimal separator).`; body count unchanged |
| 4 | Save a script with a compile error | PASS: `[compile_error] … 1:90: The name 'undefinedThing' does not exist…`; no file written |
| 5 | Save `box-wdh` again without `overwrite` | PASS: `[confirmation_required] A macro named box-wdh exists; ask the user before overwriting.` |
| 6 | Inventor closed: `list`, knowledge `search`, `save`, `run` | PASS: list and search work; save returns `verified: false` with the warning; run returns `addin_unavailable`, recorded in `lastRun` |
| 7 | Knowledge folder with a Greek `.md`, a text PDF and an image-only PDF | PASS: `torque 25 Nm` hit on `page 2`; image-only PDF listed as `no_text`, `read` → `unsupported`; `..\` path outside → `invalid_args` |
| 8 | Delete without, then with, `userConfirmedDelete` | PASS: `confirmation_required`, then moved to `macros\.trash\race-test.<ticks>.json` |
| 9 | Install the rebuilt `dist\InventorAssemblyGen.AutodeskProfile.zip` with its installer; repeat step 2 | PASS: `<Assembly>` rewritten to the installed absolute path; add-in loaded from the installed bundle; two bodies, undo removed only the second |
| — | el-GR locale: run with `{w:4.5, h:"2.25"}`; `{w:"4,5"}` | PASS: body `4.5x2.25` cm; `"4,5"` rejected with `invalid_args` |
| — | Phase 1 one-argument script unchanged (implicit `System.Globalization`) | PASS: compiled and ran; output `Ø20 °` |
| — | `save` (compileOnly) while `PartDMFilletCmd` is active | PASS: returned in < 1 s, `verified: true`; a non-readOnly macro run was refused with `command_active` |
| — | Two Cli processes in parallel: 8 overwriting saves of one macro + 4 lists | PASS: 12/12 succeeded, file parses, no `.tmp` left |

Findings from this run:

- **Fixed: OneDrive folders were not searched.** Under OneDrive (Files On-Demand) every folder, the OneDrive root included, has
  the `ReparsePoint` attribute, and files are online-only placeholders (`RecallOnDataAccess | Offline | ReparsePoint`).
  Enumeration treated every directory reparse point as a link, so a knowledge root under OneDrive counted all subfolders as
  `ignored`. Fixed in 5c493d5. Re-checked live on 2026-10-31 against a real OneDrive folder with 1639 files, 1628 of them
  online-only:
  - 305 supported files were found across the subfolders.
  - The 299 online-only ones are listed as `online_only`, and `read` on one returns the explicit "not downloaded" error.
  - Attributes were unchanged on all 1639 files before and after, so nothing was downloaded.
- **Fixed: search was accent-sensitive.** `Διάσταση` did not find `ΔΙΑΣΤΑΣΗ`, and `κανονες` did not find `Κανόνες`. Fixed in
  ae4c46a. Search now folds accents and case, keeping `Ø` distinct from `O`. Re-checked live: `Διάσταση`, `κανονες σχεδιασης`,
  `ΚΑΝΟΝΕΣ` and `διασταση αξονος` all hit.
- **Fixed 2026-11-26: the add-in loaded late.** It used `LoadBehavior 1`, so Inventor activated it only when the first document opened and every tool reported `addin_unavailable` until then. It now uses `LoadBehavior 0` and loads at Inventor startup (verified on Inventor 2027.2: pipe up about 5 s after start, no document open).
- Calling `CommandManager.StopActiveCommand()` from a `readOnly` script ends the command, but Inventor then refuses to abort
  the script's transaction (`E_FAIL`). The tool reports this as `unsupported` with "ask the user to check Inventor's undo
  list". The document stayed consistent and no extra undo step was left.
- File-symlink containment was not exercised: creating symlinks needs Developer Mode or admin rights, which this machine
  doesn't grant.
