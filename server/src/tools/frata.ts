import type { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { run } from "./helpers.js";

const mapping = z.object({
  destination: z.string().describe("Parameter to write: display name or BuiltInParameter name"),
  source: z.string().optional().describe("Copy this parameter's value into the destination (use this OR combine)"),
  combine: z
    .array(
      z.object({
        name: z.string().optional().describe("Parameter to read. Omit for literal text made only of prefix/suffix."),
        prefix: z.string().optional(),
        suffix: z.string().optional(),
      }),
    )
    .min(1)
    .optional()
    .describe("Build a text from several parts, in order, each wrapped in its prefix/suffix. Example: [{name:\"Width\",suffix:\"x\"},{name:\"Height\"}] -> \"900x2100\"."),
  updateScheduleColumns: z
    .boolean()
    .optional()
    .describe("Copy mappings only: also swap the source column for the destination in every schedule that shows the source"),
});

/** Tools that wrap Frata add-ins. Add one registerTool per add-in. */
export function registerFrataTools(server: McpServer) {
  // frata-tools-revit / Manage / TransferParameters
  server.registerTool(
    "frata_transfer_parameters",
    {
      description:
        "Frata TransferParameters: MODIFIES the model (when dryRun=false). For many elements at once, copies a parameter into another, or combines several " +
        "parameters (with prefixes/suffixes) into one text. Targets: 'ids', or 'categories' (all instances, or types with elementKind='types'), or the current Revit selection. " +
        "The user must say WHICH parameters to read and write; if unsure, discover them first with revit_list_parameters / revit_naming_list_parameters and ask. " +
        "format: 'display' (default) writes values as Revit shows them (\"900 mm\"), 'number' writes plain numbers in mm/m2/m3/deg, 'raw' is the add-in's behaviour " +
        "(Revit internal units, e.g. feet). dryRun defaults to true and previews every value without changing anything; show the user the rows and skippedBecause, " +
        "and pass dryRun=false only after they approve. One undo step. A type parameter is written once per type.",
      inputSchema: {
        mappings: z.array(mapping).min(1),
        ids: z.array(z.number().int()).optional().describe("Element ids (instances or types)"),
        categories: z.array(z.string()).optional().describe("BuiltInCategory names, e.g. [\"OST_Doors\"]"),
        elementKind: z.enum(["instances", "types"]).optional().describe("With categories: default instances"),
        format: z.enum(["display", "number", "raw"]).optional(),
        dryRun: z.boolean().default(true).describe("Default true: previews, writes nothing. Pass false ONLY after the user approved the preview."),
        limit: z.number().int().min(1).max(2000).optional().describe("Max result rows (default 200)"),
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("frata.transferParameters", args),
  );

  // frata-tools-revit / Manage / SuperMatch (MatchParameters)
  server.registerTool(
    "frata_match_source_parameters",
    {
      description:
        "Frata SuperMatch, step 1: lists the parameters of a source element that can be copied onto other elements (name, group, storage type, current value). " +
        "Read-only. Show them to the user so they can choose which to copy.",
      inputSchema: { source: z.number().int().describe("Element id to copy values from") },
      annotations: { readOnlyHint: true },
    },
    (args) => run("frata.match.sourceParameters", args),
  );

  server.registerTool(
    "frata_match_parameters",
    {
      description:
        "Frata SuperMatch, step 2: MODIFIES the model (when dryRun=false). Copies the values of the chosen parameters from a source element onto many target elements " +
        "(each target's own parameter with the same definition; exact copy with no unit conversion; read-only parameters and storage-type mismatches are skipped and reported). " +
        "Targets: 'ids', or 'categories' (all instances, or types with elementKind='types'), or the current Revit selection; the source is never a target. " +
        "The user must choose the parameters: pass 'parameters', or allParameters=true only if they ask for everything. If you pass neither, nothing happens and the candidates " +
        "are returned so you can ask. dryRun defaults to true and previews each before -> after; show the user the rows and skippedBecause, and pass dryRun=false only after they approve. One undo step.",
      inputSchema: {
        source: z.number().int().describe("Element id to copy values from"),
        parameters: z.array(z.string()).optional().describe("Parameter display names or BuiltInParameter names to copy"),
        allParameters: z.boolean().optional().describe("Copy every copyable parameter that has a value (SuperMatch behaviour). Only when the user asks for it."),
        ids: z.array(z.number().int()).optional().describe("Target element ids"),
        categories: z.array(z.string()).optional().describe("Target BuiltInCategory names, e.g. [\"OST_Walls\"]"),
        elementKind: z.enum(["instances", "types"]).optional().describe("With categories: default instances"),
        dryRun: z.boolean().default(true).describe("Default true: previews, writes nothing. Pass false ONLY after the user approved the preview."),
        limit: z.number().int().min(1).max(2000).optional().describe("Max result rows (default 200)"),
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("frata.match.apply", args),
  );

  // frata-tools-revit / Manage / GridAssigner
  server.registerTool(
    "frata_grids_list",
    {
      description:
        "Frata GridAssigner: lists the project's grids as the add-in sees them (name, direction, curved, segments) and the GridAssigner configuration last saved in the project " +
        "(label format and the parameter it writes to). Read-only.",
      annotations: { readOnlyHint: true },
    },
    () => run("frata.grids.list"),
  );

  server.registerTool(
    "frata_assign_grids",
    {
      description:
        "Frata GridAssigner: MODIFIES the model (when dryRun=false). Writes, into a text parameter, the grid labels each element sits on or between (e.g. \"Eje A y B - 3 y 4\"), " +
        "using the add-in's own geometry algorithm (linear elements by start/end range, curved and multi-segment grids, optional distances). " +
        "The label format starts from the configuration saved in the project (useSavedConfig, default true) and any option you pass overrides it. " +
        "Targets: 'ids', or 'categories', or the current selection. The user must choose the text parameter: without 'parameter' nothing is written and the choices are returned so you can ask. " +
        "Always start with dryRun=true (the default): show the user a few 'text' results to confirm the format, adjust the format options if needed, and pass dryRun=false only after they approve. One undo step. " +
        "The add-in's auto-sync is not exposed.",
      inputSchema: {
        parameter: z.string().optional().describe("Text project parameter that receives the label"),
        useSavedConfig: z.boolean().optional().describe("Start from the config saved in the project (default true); false = the add-in's defaults"),
        prefixMain: z.string().optional().describe("e.g. \"Eje \""),
        separatorMain: z.string().optional().describe("between grids of the first group, e.g. \" y \""),
        includePerpendicular: z.boolean().optional(),
        groupSeparator: z.string().optional().describe("between the two groups, e.g. \" - \""),
        prefixPerpendicular: z.string().optional(),
        separatorPerpendicular: z.string().optional(),
        proximityToleranceMeters: z.number().min(0).optional().describe("snap to a single grid when within this distance"),
        angleToleranceDegrees: z.number().min(0).optional().describe("a linear element counts as aligned within this angle"),
        useSimpleCenterMode: z.boolean().optional().describe("Use only the element's centre point instead of its start/end range"),
        useManualGridClassification: z.boolean().optional().describe("For radial or curved systems: classify grids by name"),
        longitudinalGridNames: z.array(z.string()).optional().describe("With manual classification: grids along which elements run"),
        includeDistance: z.boolean().optional(),
        distanceUnits: z.enum(["Meters", "Centimeters", "Millimeters", "None"]).optional(),
        distanceDecimals: z.number().int().min(0).max(6).optional(),
        distanceEnclosure: z.enum(["None", "Parentheses", "Brackets"]).optional(),
        ids: z.array(z.number().int()).optional(),
        categories: z.array(z.string()).optional().describe("BuiltInCategory names, e.g. [\"OST_StructuralColumns\"]"),
        elementKind: z.enum(["instances", "types"]).optional(),
        dryRun: z.boolean().default(true).describe("Default true: previews, writes nothing. Pass false ONLY after the user approved."),
        limit: z.number().int().min(1).max(2000).optional(),
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("frata.assignGrids", args),
  );

  // frata-tools-revit / Manage / IDWriter
  server.registerTool(
    "frata_write_ids",
    {
      description:
        "Frata IDWriter: MODIFIES the model (when dryRun=false). Writes each element's Revit id into a text or integer parameter, for many elements at once " +
        "(useful for schedules and to link Revit elements with external data). Targets: 'ids', or 'categories' (all instances, or types with elementKind='types'), " +
        "or the current Revit selection. The user must choose the parameter: without 'parameter' nothing happens and the compatible parameters are returned so you can ask. " +
        "dryRun defaults to true; show the user the summary and rows, and pass dryRun=false only after they approve. One undo step. " +
        "Note: the add-in's auto-sync option (writing ids to new elements automatically) is not exposed.",
      inputSchema: {
        parameter: z.string().optional().describe("Text or integer parameter that receives the id"),
        ids: z.array(z.number().int()).optional(),
        categories: z.array(z.string()).optional().describe("BuiltInCategory names, e.g. [\"OST_Doors\"]"),
        elementKind: z.enum(["instances", "types"]).optional(),
        dryRun: z.boolean().default(true).describe("Default true: previews, writes nothing. Pass false ONLY after the user approved."),
        limit: z.number().int().min(1).max(2000).optional(),
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("frata.writeIds", args),
  );

  // frata-tools-revit / Manage / LevelMapper
  server.registerTool(
    "frata_levels_list",
    {
      description: "Lists the project's levels, lowest first, with id, name and elevation in mm. Read-only.",
      annotations: { readOnlyHint: true },
    },
    () => run("frata.levels.list"),
  );

  server.registerTool(
    "frata_map_levels",
    {
      description:
        "Frata LevelMapper: MODIFIES the model (when dryRun=false). Gives elements the right level. mode='auto' detects each element's level from its vertical extents " +
        "(uses the add-in's own detection); mode='custom' assigns one chosen level to all. Sets the element's level parameter while keeping its position (the offset is adjusted), " +
        "and/or writes the level name into a text parameter (textParameter). Targets: 'ids', or 'categories', or the current selection. " +
        "The user must choose: for mode='auto' the detection rule (NearestBelow / NearestAbove / Nearest) - without it nothing happens and the options are returned so you can ask; " +
        "for mode='custom' the level (see frata_levels_list). Elements that cannot hold a level (read-only) are reported, not changed. " +
        "dryRun defaults to true and shows currentLevel -> level per element; show the user the perLevel counts and skippedBecause, and pass dryRun=false only after they approve. One undo step.",
      inputSchema: {
        mode: z.enum(["auto", "custom"]),
        detection: z.enum(["NearestBelow", "NearestAbove", "Nearest"]).optional().describe("auto only: the user's choice"),
        discardNearest: z.boolean().optional().describe("auto: skip a level the element only touches (within toleranceMm) and use the next one"),
        toleranceMm: z.number().min(0).optional(),
        level: z.string().optional().describe("custom only: level name or id"),
        assignLevel: z.boolean().optional().describe("Set the element's own level parameter (default true). False = only write textParameter."),
        textParameter: z.string().optional().describe("Text parameter that receives the level name"),
        ids: z.array(z.number().int()).optional(),
        categories: z.array(z.string()).optional().describe("BuiltInCategory names, e.g. [\"OST_StructuralColumns\"]"),
        elementKind: z.enum(["instances", "types"]).optional(),
        dryRun: z.boolean().default(true).describe("Default true: previews, writes nothing. Pass false ONLY after the user approved."),
        limit: z.number().int().min(1).max(2000).optional(),
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("frata.mapLevels", args),
  );

  // frata-tools-internal / MeasureWall (Revit 2026 build only for now)
  server.registerTool(
    "frata_measure_wall",
    {
      description:
        "Frata MeasureWall (Revit 2026 only): writes the net wall area (m2, minus embedded linked columns/beams from the 'EST' structural link) " +
        "to the 'PR-Metrado Partida' parameter. MODIFIES the model. Walls come from wallIds, or the current Revit selection if omitted.",
      inputSchema: {
        wallIds: z.array(z.number().int()).optional().describe("Revit element ids of walls. Omit to use the current selection."),
      },
    },
    (args) => run("frata.measureWall", args),
  );
}
