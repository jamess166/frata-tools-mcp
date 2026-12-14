import type { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { run } from "./helpers.js";

const zone = z.object({
  count: z.number().int().min(1).describe("Number of STIRRUPS in the zone"),
  spacingMm: z.number().positive(),
});

const selector = {
  ids: z.array(z.number().int()).optional().describe("Beam/column ids; without ids or match the Revit selection is used"),
  match: z.string().optional().describe("Mark, Type Mark, type name or family name"),
  matchBy: z.array(z.enum(["mark", "typeMark", "typeName", "familyName"])).optional(),
};

const parameter = z.object({ name: z.string().describe("Text parameter on the rebar"), value: z.string().optional() });

/** Stirrups in beams and columns, with the AutoStirrups add-in's own engine. */
export function registerStirrupTools(server: McpServer) {
  server.registerTool(
    "frata_stirrup_options",
    {
      title: "Stirrup options",
      description:
        "Stirrups, step 1: for the given beams/columns (ids, match or the selection) lists the single stirrups already modeled in each one (templates that can be distributed), " +
        "how many distributed stirrup sets it already has, and the project's bar, hook and cover types. Read-only.",
      inputSchema: selector,
      annotations: { readOnlyHint: true },
    },
    (args) => run("frata.stirrup.options", args),
  );

  server.registerTool(
    "frata_create_stirrups",
    {
      title: "Create stirrups",
      description:
        "Stirrups, step 2: MODIFIES the model (when dryRun=false). Distributes stirrups along beams and columns with the AutoStirrups engine. " +
        "SOURCE: auto (default) distributes ALL the single stirrups already modeled in each element (one or several shapes) and replaces those originals; elements without them get new stirrups from barType. " +
        "sourceElementId copies the modeled stirrups of one element onto others and keeps the originals. " +
        "SPACING: uniform (uniformSpacingMm); endCenter (endZones at both ends + centerSpacingMm); custom (zones from start to end). count is the number of STIRRUPS: " +
        "'1@50, 8@100, rest@200' = startOffsetMm 50, endZones [{count: 9, spacingMm: 100}], centerSpacingMm 200. If the end zones do not fit, uniform spacing is used and endZonesDidNotFit is true: tell the user. " +
        "State your reading to the user. Cover is checked for new stirrups and may return decisionRequired. Elements already holding stirrup sets are skipped unless existingRebar='add'. " +
        "Face limits are not supported, only numeric offsets. dryRun defaults to true; pass false only after the user approves. One undo step.",
      inputSchema: {
        ...selector,
        mode: z.enum(["uniform", "endCenter", "custom"]),
        uniformSpacingMm: z.number().positive().optional(),
        centerSpacingMm: z.number().positive().optional(),
        endZones: z.array(zone).optional(),
        zones: z.array(zone).optional(),
        startOffsetMm: z.number().min(0).optional().describe("default 50"),
        endOffsetMm: z.number().min(0).optional().describe("default 50"),
        stirrupSource: z.enum(["auto", "model", "new"]).optional(),
        sourceElementId: z.number().int().optional().describe("Copy the modeled stirrups of this element"),
        deleteTemplates: z.boolean().optional().describe("default true: replace the element's own single stirrups"),
        barType: z.string().optional().describe("For new stirrups: size as written on the drawing"),
        diameterMm: z.number().positive().optional(),
        startHookType: z.string().optional(),
        endHookType: z.string().optional(),
        coverType: z.string().optional(),
        coverPolicy: z.enum(["updateToMatch", "keepElement", "pickedOnly"]).optional(),
        existingRebar: z.enum(["skip", "add"]).optional(),
        output: z.enum(["single", "multiple"]).optional().describe("default single"),
        distributionParameter: z.object({ name: z.string() }).optional().describe("Write the distribution text to this parameter"),
        layerParameter: parameter.optional().describe("Write a layer tag (default EST)"),
        dryRun: z.boolean().default(true),
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("frata.stirrup.create", args),
  );
}
