# frata-tools-mcp

Claude <-> Revit via MCP. Works with Revit 2022-2027.

```
Claude --stdio--> server/ (TypeScript MCP) --HTTP 127.0.0.1:478xx--> the Mcp module of Frata Tools (C#, inside Revit) --ExternalEvent--> Revit API / Frata add-ins
```

## What you can do with it
Ask Claude, in plain language, to work on the Revit project you have open, for example:
- "Which categories have elements in this model?" / "Select all the footings with mark F-1."
- "Fill the Fire Rating parameter of all walls according to their type." (preview first, then apply)
- "Check that the names of my views and families follow our naming standard."
- "Set the rebar cover on all elements from the rule of their category."
- "Create the bottom mesh in these footings: 5/8" every 20 cm in X and Y."

Every tool that changes the model runs as a **preview (`dryRun`) by default**. Claude shows you what would change and only applies it after you confirm.

## Requirements
- Windows with Autodesk Revit 2022 to 2027.
- Claude Desktop **or** Claude Code.
- No programming knowledge needed. You do not need to install Node.js for Claude Desktop (it ships its own).

## Installation
There are two parts. Install both: the **add-in** (inside Revit) and the **connector** (inside Claude).

### Step 1. Install Frata Tools (it includes the bridge)
1. Close Revit.
2. Install or update **Frata Tools** with its installer. The MCP bridge is part of it (module `Mcp`), so there is no separate add-in to copy.
3. Open Revit. If Revit asks whether to load the add-in, choose **Always Load**.

The bridge only listens on your own computer (`127.0.0.1`), so nothing is exposed to the network.

### Step 2. Install the connector in Claude
**Claude Desktop (easiest):**
1. Download `frata-tools-mcp.mcpb` from the [Releases](https://github.com/jamess166/frata-tools-mcp/releases) page.
2. Double-click it (or drag it into Claude Desktop, *Settings > Extensions*) and click **Install**.

**Claude Code:**
```
/plugin marketplace add jamess166/frata-tools-mcp
/plugin install frata-tools-mcp@frata-tools
```
Node.js 18 or newer must be installed for the Claude Code option.

### Step 3. Check that it works
1. Open a project in Revit.
2. In Claude, ask: **"Ping Revit."**
3. Claude should answer with your Revit version. If it says no Revit was found, see *Troubleshooting*.

## Troubleshooting
| Problem | What to do |
|---|---|
| "No Revit with the FrataToolsMcpBridge add-in was found" | Revit must be open with a project loaded, and Frata Tools must be installed for that Revit year. Restart Revit after installing or updating it. |
| Two copies of the add-in load / old version still running | Delete any old `McpRevitBridge.addin` / `FrataToolsMcpBridge.addin` and their folders from the Addins folder: the bridge now loads from Frata Tools. |
| Several Revit versions open and Claude uses the wrong one | Ask Claude to use a specific version, or set `REVIT_VERSION=2025` in the connector's environment. |
| Copying the add-in fails because a file is in use | Close Revit first. |

## How it works
Each Revit version listens on its own port, `47800 + (year % 100)` (2026 -> 47826), so several versions can be open at once.
The server picks the newest running Revit. Force one with `REVIT_VERSION=2025` (or `REVIT_BRIDGE_URL`) in the MCP server `env`.

## Tools
| MCP tool | Modifies model? | Built on (FrataLibrary) |
|---|---|---|
| `revit_ping` | no | lists running Revit versions |
| `revit_get_selection` | no | `ElementDataReader` |
| `revit_list_categories` | no | `GetElements.GetCategoriesWithInstances` |
| `revit_list_parameters` | no | `GetElements.GetOrderedParametersForCategory` |
| `revit_find_elements` | no | `ParameterRuleMatcher` (same rules as ParameterFiller) |
| `revit_get_parameters` | no | `ElementDataReader` |
| `revit_select_elements` | no (selection) | `Selection.SetElementIds` |
| `revit_isolate_elements` / `revit_reset_isolation` | no (temporary view mode) | `IsolateElementsTemporary` |
| `revit_naming_get_rules` | no | Nomen profile (`%APPDATA%\FrataTools\Nomen\profiles`) + its default catalogs |
| `revit_naming_list_parameters` | no | discovers the parameters the targets really have (type parameters included), measurements first, Nomen's usual suggestions flagged; the model must ask the user which to use |
| `revit_naming_get_context` | no | values of exactly the parameters the user chose (`include`), as displayed and as numbers in mm/m2/m3/deg |
| `revit_naming_audit` | no | Nomen naming checks applied to current names |
| `revit_naming_validate` | no | same checks applied to proposed names, plus duplicate/existing-name conflicts |
| `revit_naming_get_config` | no | full Nomen config: fields per scope, separator, pattern, all catalogs |
| `revit_naming_update_config` | edits the **Nomen profile file** (not the model); `dryRun` defaults to true | add/deactivate catalog codes, catalogs, fields, separator, pattern, per-scope rules (e.g. `views`). Validates, backs up to `%APPDATA%\FrataTools\Nomen\backups`, local profiles only, `saveAs` for a new profile |
| `revit_naming_apply` | **yes**, `dryRun` defaults to true | `ElementNameRenameService` / `FamilyRenameService` / `ViewRenameService`; also renames the graphic tabs (hatch types, fill patterns, line patterns and styles, text types, arrows, dimension types, materials, view filters, view templates, schedules, sheets, DWG reference names); re-validates (including fields that depend on another field: a code must apply to the discipline in the name and match the element's Revit category), renames only Ok items (or also rule-breaking ones with `allowNonCompliant`), max 500 per call. Views on sheets: asks (`decisionRequired`) whether to copy the current name into "Title on Sheet" first |
| `revit_set_parameters` | **yes**, `dryRun` defaults to true | `ParameterValueWriter` |
| `revit_fill_parameters` | **yes**, `dryRun` defaults to true | `ParameterRuleFillService` (same rules as ParameterFiller) |
| `frata_transfer_parameters` | **yes**, `dryRun` defaults to true | frata-tools-revit / TransferParameters: copy or combine parameters in bulk (core helpers linked from the add-in). `format` display/number/raw; raw = the add-in's internal-units behaviour |
| `frata_match_source_parameters` | no | frata-tools-revit / SuperMatch: the copyable parameters of a source element |
| `frata_match_parameters` | **yes**, `dryRun` defaults to true | SuperMatch: copies chosen parameters from one source onto many targets (exact copy, same definition and storage type). With no `parameters` it only lists the candidates so the user chooses |
| `frata_grids_list` | no | frata-tools-revit / GridAssigner: the project's grids and the config the add-in saved |
| `frata_assign_grids` | **yes**, `dryRun` defaults to true | GridAssigner: writes grid labels ("Eje A y B - 3 y 4") using the add-in's own algorithm (linked); format = saved project config + overrides; auto-sync not exposed |
| `frata_footing_rebar_options` | no | frata-tools-revit / FootingRebar: footings matching a code (Mark, Type Mark, type name, family), bar/hook/cover types, cover rule for footings |
| `frata_create_footing_rebar` | **yes**, `dryRun` defaults to true | FootingRebar: bottom/top mesh from a spec read off a drawing (bar type + spacing per plan direction); the add-in's engine is linked. Checks cover first and asks (updateToMatch / keepElement / pickedOnly); asks for the outer layer; skips footings that already have rebar and angled footings. Layout auto/grid/radial, Free Form, side cover, top mesh outer layer |
| `frata_beam_rebar_options` | no | frata-tools-revit / BeamRebar: joints and spans of a beam run in drawing order, bar/hook/cover types |
| `frata_create_beam_rebar` | **yes**, `dryRun` defaults to true | BeamRebar: reinforces a run from the reading of a drawing; continuous and extra bars, skin bars, stirrups per span and inside columns, optional splices |
| `frata_export_options` | no | frata-tools-revit / Exportify: saved export profiles, the model's output folder, naming tokens, sheets and exportable views |
| `frata_export` | **writes files**, `dryRun` defaults to true | Exportify: exports sheets/views to PDF, DWG, NWC (3D) and IFC (3D) with a profile; per-format folders and naming templates; the model is not changed. Embedding images into DWG through AutoCAD stays in the add-in window |
| `frata_find_addin` | no | Which Frata add-in fits a task: SearchView's engine over the live ribbon and its 8-language intent phrases, with the MCP tools that do the same job |
| `frata_open_addin` | opens a window | Starts a Frata add-in in Revit |
| `frata_groups_list` | no | frata-tools-revit / ObjectGroups: elements of the active view grouped by category, view filter, parameter value or rebar host |
| `frata_groups_apply` | view only | ObjectGroups: select, isolate, hide, color or clear color of whole groups; reset temporary hide/isolate |
| `frata_paramlab_list` | no | frata-tools-revit / ParamLab: bound project/shared parameters with type, group, instance/type and categories |
| `frata_paramlab_options` | no | ParamLab: parameter groups, data types and bindable categories |
| `frata_paramlab_apply` | **yes**, `dryRun` defaults to true | ParamLab: change group, instance/type and categories of bindings; create parameters; reports values that would be lost |
| `frata_paramlab_delete` | **yes**, `dryRun` defaults to true | ParamLab: delete parameters with their values, filter rules and schedule fields |
| `frata_filler_profiles` | no | frata-tools-revit / ParameterFiller: saved rule profiles, rule categories and operators |
| `frata_filler_run` | **yes**, `dryRun` defaults to true | ParameterFiller: fill parameters by rules (profile or inline); blocks on incomplete or overlapping rules |
| `frata_filler_audit` | no | ParameterFiller: elements whose values differ from the rules |
| `frata_wall_rebar_options` | no | frata-tools-revit / WallRebar: wall run by storey, supports, existing rebar, bar/hook/cover types |
| `frata_create_wall_rebar` | **yes**, `dryRun` defaults to true | WallRebar: vertical and horizontal bars on both faces from a detail; anchorages into supports, optional splices |
| `frata_stirrup_options` | no | frata-tools-revit / AutoStirrups: single stirrups modeled in beams/columns, stirrup sets, bar/hook/cover types |
| `frata_create_stirrups` | **yes**, `dryRun` defaults to true | AutoStirrups: distributes the modeled stirrups (one or several shapes) or new ones; uniform, ends/center or custom spacing with numeric offsets |
| `frata_cover_get_config` | no | Rebar cover by category: rules (category -> cover type per face), project cover types, host element counts |
| `frata_cover_update_config` | edits the **rules file** (`%APPDATA%\FrataTools\RebarCover`); `dryRun` defaults to true | add/change/remove rules; validated, backed up, `saveAs` |
| `frata_set_rebar_cover` | **yes**, `dryRun` defaults to true | sets the Rebar Cover parameters of host elements from the rule of their own category ("set the cover on all elements"); writes via FrataLibrary `ElementCover`; reports categories without a rule and missing cover types |
| `frata_write_ids` | **yes**, `dryRun` defaults to true | frata-tools-revit / IDWriter: writes element ids into a text/integer parameter the user picks (auto-sync not exposed) |
| `frata_hatch_find_duplicates` | no | Nomen / Hatch: groups of filled region types that look the same (patterns, colors, line weight, masking) and the one that would be kept by default |
| `frata_hatch_merge` | **yes**, `dryRun` defaults to true | Nomen / Hatch: moves every region of a duplicate to the kept type and deletes the duplicates, one undo step; `keeperIds` can name any type of a group as the one to keep |
| `frata_text_find_duplicates` | no | Nomen / Text types: groups of text note types that look the same (font, size, bold, italic, underline, width, color, opaque or transparent, border, line weight, tab, leader arrow) and the one that would be kept by default |
| `frata_text_merge` | **yes**, `dryRun` defaults to true | Nomen / Text types: moves every text note of a duplicate to the kept type and deletes the duplicates, one undo step; `keeperIds` can name any type of a group as the one to keep |
| `frata_dwg_list` | no | Nomen / DWG files: every CAD import and link placement with view, layers, path, status, pinned, workset and whether it is on a sheet; `unusedOnly` lists only those on no sheet nor in a view placed on a sheet |
| `frata_dwg_delete` | **yes**, `dryRun` defaults to true | Nomen / DWG files: deletes the listed placements (a whole file when all its placements are listed) |
| `frata_filters_list_unused` | no | Nomen / View filters: the view filters applied to no view and no view template |
| `frata_filters_delete_unused` | **yes**, `dryRun` defaults to true | Nomen / View filters: deletes the unused view filters (the listed ids, or all of them); one that a view uses is never deleted |
| `frata_levels_list` | no | project levels with elevations |
| `frata_map_levels` | **yes**, `dryRun` defaults to true | frata-tools-revit / LevelMapper: auto-detect (add-in's own detection code, linked) or assign a level; keeps position by adjusting the offset; optional level-name text parameter. Level views not covered |
| `frata_catalog_get` | no | frata-tools-revit / ParameterCatalog: the user's catalogs (parameter -> allowed values) from `%APPDATA%\FrataTools\ParameterCatalog\profiles` |
| `frata_catalog_validate` | no | elements whose value is not allowed, grouped by wrong value with ids and a suggested fix; fix with `revit_set_parameters` |
| `frata_catalog_update` | edits the **ParameterCatalog profile file**; `dryRun` defaults to true | add parameters, add/remove/replace allowed values; validates, backs up, local profiles only, `saveAs` for a new profile |

## For developers

### Packaging
- Claude Code plugin: `cd server && npm run bundle` regenerates `plugin/frata-tools-mcp/server/index.js` (single file, no `node_modules`). Commit it.
- Claude Desktop bundle: see `server/manifest.json`; pack a staging copy with production dependencies using `npx mcpb pack`.

### Register the server in your Claude config
`.\install-mcp.ps1` adds the `revit` server (`server\build\index.js`) to your Claude config. A `.bak` copy is written first.
- Claude Code (default): `.\install-mcp.ps1`
- Claude Desktop: `.\install-mcp.ps1 -Target ClaudeDesktop` (finds the config under `%LOCALAPPDATA%\Claude-Data`), or pass `-ConfigPath <file>`.
- `-Build` runs `npm install` and the build first. Restart Claude afterwards.

### Build
- Server: `cd server && npm install && npm run build`
- Bridge + Frata Tools, one version: `dotnet build ..\frata-tools-revit\frata-tools-revit\FrataTools\FrataTools.csproj -c "Debug R26"` (deploys to `%APPDATA%\Autodesk\Revit\Addins\<year>\FrataTools`). Configurations `Debug R22` ... `Debug R27`.
- The bridge source is `Modules/Mcp` in the Frata Tools Revit repo; `tests/NamingTests` compiles its Revit-free files directly.

### Adding another add-in
1. Add a `ProjectReference` in `Modules/Mcp/_Mcp.csproj` (Frata Tools Revit repo) (conditioned on the Revit versions it supports).
2. Add `Modules/Mcp/Handlers/<Name>Handler.cs` and register it in `CommandRouter` (wrap in `#if REVITxxxx` if version-limited).
3. Add `server.registerTool(...)` in `server/src/tools/frata.ts`.

## Privacy Policy
- The MCP server runs on your computer and talks only to the Frata Tools bridge inside Revit, over `127.0.0.1` (localhost). It opens no internet connection.
- Nothing is collected, stored or sent to Frata Ingenieros or to any third party by the server or the bridge: no model data, element names, file paths, usage statistics or personal data.
- What a tool returns (element ids, parameter values, names) goes only to the AI client you are using (for example Claude), under that client's own privacy policy.
- Tools that change the model or write files default to a dry run and change nothing until you approve.
- Files the tools write (exports) go only to folders you choose. Diagnostic logs of Frata Tools stay in `%AppData%\FrataTools\Logs` on your computer and are never uploaded.
- Contact: info@frataingenieros.com

## License
- The MCP server, the Claude Code plugin, the Claude Desktop bundle, the scripts and the docs are **MIT** licensed ([LICENSE](LICENSE)).
- Tools that run the engine of a Frata Tools Premium add-in (AutoStirrups, Beam Rebar, Wall Rebar, ParamLab, Parameter Filler, Grid Assigner, Map Level, Nomen) check the premium license inside the Revit bridge, the same way the add-in does; the free tools and the generic `revit_*` tools need no subscription.
- The Revit bridge (`Modules/Mcp` in Frata Tools) and the Frata libraries are **not** open source. They are free to download but require an active Frata Tools subscription to use ([FRATA-LICENSE.txt](FRATA-LICENSE.txt)).
- Third-party components: see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
