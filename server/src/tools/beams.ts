import type { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { run } from "./helpers.js";

const selector = {
  ids: z.array(z.number().int()).optional().describe("Ids of the beams of ONE straight run; without ids the Revit selection is used"),
  beamKind: z.enum(["roof", "foundation"]).optional().describe("default roof"),
  includeBeamSupports: z.boolean().optional().describe("Crossing beams split spans; default true"),
  includeWallSupports: z.boolean().optional().describe("default false"),
  flipDrawing: z.boolean().optional().describe("The drawing shows the run from the other side"),
};

const bar = {
  barType: z.string().optional().describe("Size as written on the drawing, e.g. 3/4\""),
  diameterMm: z.number().positive().optional(),
};

const row = z.object({ ...bar, count: z.number().int().min(1) });

const distribution = {
  mode: z.enum(["uniform", "endCenter"]).default("uniform"),
  uniformSpacingMm: z.number().positive().optional(),
  centerSpacingMm: z.number().positive().optional(),
  endZones: z
    .array(z.object({ count: z.number().int().min(1), spacingMm: z.number().positive() }))
    .optional()
    .describe("count is the number of STIRRUPS: '1@50, 12@100, rest@200' = firstOffsetMm 50, [{count: 13, spacingMm: 100}], centerSpacingMm 200"),
};

const hook = z.string().optional().describe("Hook type name, or 'none'. Never assume it: ask when the drawing does not show it");

/** Beam rebar from a drawing, with the BeamRebar add-in's own planner and executor. */
export function registerBeamTools(server: McpServer) {
  server.registerTool(
    "frata_beam_rebar_options",
    {
      title: "Beam rebar options",
      description:
        "Beam rebar, step 1: for the beams of one run (modeled one per span or not) lists joints (columns/crossing beams) and spans with their lengths and sections, " +
        "in drawing order left to right, plus bar, hook and cover types and the rebar already there. Compare these lengths with the drawing and tell the user any mismatch. Read-only.",
      inputSchema: selector,
      annotations: { readOnlyHint: true },
    },
    (args) => run("frata.beam.options", args),
  );

  server.registerTool(
    "frata_create_beam_rebar",
    {
      title: "Create beam rebar",
      description:
        "Beam rebar, step 2: MODIFIES the model (when dryRun=false). Reinforces a run of beams from your reading of a drawing (image or PDF the user sent). " +
        "Before calling, show the user your reading as a table and mark every value you could not read clearly; never guess. " +
        "Splices, the four main bar ends and the stirrup hook must come from the drawing or the user: omit them to get a decisionRequired. " +
        "Extra bars: leftMm/rightMm are measured from the column faces. A joint entry extends from that column into the spans on each side; " +
        "a span entry (bottom only) is the distance from each column face to the bar end. Check the planned lengths in the preview against the drawing. " +
        "Stirrups inside columns go in stirrups.joints. Inner stirrups and crossties are not supported yet: say so. " +
        "dryRun defaults to true; pass false only after the user approves. One undo step.",
      inputSchema: {
        ...selector,
        coverType: z.string().optional(),
        mainBars: z.object({
          top: z.array(row).max(3).optional().describe("Continuous top rows, outermost first"),
          bottom: z.array(row).max(3).optional(),
          skin: row.optional().describe("Side face bars; count is per SIDE (2 bars drawn at mid height = 1)"),
        }),
        extraBars: z
          .array(
            z.object({
              ...bar,
              count: z.number().int().min(1),
              face: z.enum(["top", "bottom"]),
              joint: z.number().int().min(0).optional(),
              span: z.number().int().min(0).optional(),
              leftMm: z.number().min(0).optional(),
              rightMm: z.number().min(0).optional(),
            }),
          )
          .optional(),
        stirrups: z.object({
          ...bar,
          firstOffsetMm: z.number().min(0).optional().describe("default 50"),
          default: z.object(distribution).optional(),
          spans: z.array(z.object({ span: z.number().int().min(0), ...distribution })).optional(),
          joints: z.array(z.object({ joint: z.number().int().min(0), spacingMm: z.number().positive() })).optional(),
        }),
        leftTopHook: hook,
        rightTopHook: hook,
        leftBottomHook: hook,
        rightBottomHook: hook,
        stirrupHook: hook,
        splices: z
          .object({ enabled: z.boolean(), maxBarLengthM: z.number().positive().optional(), concreteStrength: z.number().int().positive().optional() })
          .optional(),
        lapStirrupSpacingMm: z.number().min(0).optional().describe("Tighter stirrups over laps; default off"),
        existingRebar: z.enum(["add"]).optional(),
        dryRun: z.boolean().default(true),
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("frata.beam.create", args),
  );
}
