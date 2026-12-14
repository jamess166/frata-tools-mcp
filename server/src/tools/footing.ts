import type { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { run } from "./helpers.js";

const direction = z.object({
  barType: z
    .string()
    .optional()
    .describe(
      "The bar size AS WRITTEN ON THE DRAWING, e.g. 'Ø1\"', '3/4\"', '#8', '25M'. You do not need the project's exact type name: the tool matches the project's bar type by name and, " +
        "failing that, by diameter (1\" = 25.4 mm), so 'Ø1\"' finds a type called 'AC-1\"'. If several project types share the diameter it asks.",
    ),
  diameterMm: z.number().positive().optional().describe("The diameter in mm, when the drawing's text is not readable as a size (needed if barType is omitted)"),
  spacingMm: z.number().positive().describe("Spacing between bars in MILLIMETRES (0.175 m = 175)"),
  hookType: z.string().optional().describe("Rebar hook type name; omit for straight bar ends"),
});

const mesh = z
  .object({
    runsAlongX: direction.optional().describe("Grid: bars that RUN along plan X (drawn as horizontal lines), distributed along Y"),
    runsAlongY: direction.optional().describe("Grid: bars that RUN along plan Y (drawn as vertical lines), distributed along X"),
    arcs: direction.optional().describe("Radial (arched footings): bars bent as arcs concentric with the curved sides"),
    radial: direction.optional().describe("Radial (arched footings): straight bars along the radius"),
  })
  .describe("One mesh layer: runsAlongX + runsAlongY for grid footings, arcs + radial for radial ones; give both pairs for a mixed selection");

/**
 * Footing reinforcement from a drawing. The model reads the plan (bar sizes and spacings, bottom/top, directions) into this spec;
 * the add-in's creation engine places the bars. Cover is checked first and the user decides what to do about differences.
 */
export function registerFootingTools(server: McpServer) {
  server.registerTool(
    "frata_footing_rebar_options",
    {
      title: "Footing rebar options",
      description:
        "Footing rebar, step 1: finds the footings that match a code and lists what exists in the project. 'match' is compared (case-insensitive, exact) with each footing's Mark, Type Mark, " +
        "type name and family name, and the result says which field matched ('matchedBy') so you can tell the user; limit it with matchBy. Also returns each footing's size in its own axes, rotation, " +
        "existing rebar count and level, the project's rebar bar types (with diameters in mm), hook types, cover types, and the cover rule saved for footings. Read-only.",
      inputSchema: {
        match: z.string().optional().describe("Footing code, e.g. \"Z-2\""),
        matchBy: z.array(z.enum(["mark", "typeMark", "typeName", "familyName"])).optional(),
        ids: z.array(z.number().int()).optional().describe("Footing element ids instead of match"),
      },
      annotations: { readOnlyHint: true },
    },
    (args) => run("frata.footing.options", args),
  );

  server.registerTool(
    "frata_create_footing_rebar",
    {
      title: "Create footing rebar",
      description:
        "Footing rebar, step 2: MODIFIES the model (when dryRun=false). Creates the bottom (and optionally top) rebar mesh of isolated footings using the FootingRebar add-in's own engine. " +
        "READ THE DRAWING into the spec: for each mesh give both directions, bars RUNNING along plan X and bars RUNNING along plan Y, each with bar type and spacing in mm. " +
        "Example: a plan showing a vertical bar labelled Ø1\"@.175(INF.) and a horizontal bar labelled Ø1\"@.15(INF.) means bottom.runsAlongY = {Ø1\", 175} and bottom.runsAlongX = {Ø1\", 150}; " +
        "'(INF.)' / inferior = bottom, '(SUP.)' = top. The label text sits along its bar. " +
        "STATE your reading of the drawing to the user and have them confirm it. Things the drawing does NOT say, which you must ASK and never assume: outerLayer (which direction is the outer layer, " +
        "closest to the face: lower for the bottom mesh), and the footings to use. Select footings with match (Mark / Type Mark / type name / family name) or ids; use frata_footing_rebar_options first. " +
        "COVER: the tool compares each footing's cover with the target cover (coverType, else the cover rule saved for footings) and, if they differ or none is set, returns decisionRequired " +
        "without writing anything. Ask the user, then call again with coverPolicy: updateToMatch (set the footing's cover to the target, then build), keepElement (keep the footing's cover) " +
        "or pickedOnly (bars use the target cover, footing untouched). BAR TYPES are matched for you: pass the size as the drawing writes it and the tool finds the project type by diameter " +
        "(the 'barTypes' result shows what each was matched to and how); only if none or several share that diameter does it return decisionRequired with the candidates. Hook types are matched by name. " +
        "Footings that already hold rebar are skipped unless existingRebar='add'. Angled footings (not parallel to the plan axes) are skipped unless frame='footing'. " +
        "LAYOUT: auto (default) builds arched footings radial (needs arcs + radial and radialOuterLayer) and the rest as a grid; edge and guide bars are added automatically. " +
        "dryRun defaults to true and reports per footing the number of rebar sets and bars it would create; show it and pass dryRun=false only after the user approves. One undo step.",
      inputSchema: {
        match: z.string().optional().describe("Footing code, e.g. \"Z-2\" (compared with Mark, Type Mark, type name, family name)"),
        matchBy: z.array(z.enum(["mark", "typeMark", "typeName", "familyName"])).optional(),
        ids: z.array(z.number().int()).optional(),
        bottom: mesh,
        top: mesh.optional().describe("Only if the drawing shows top reinforcement ((SUP.))"),
        outerLayer: z.enum(["runsAlongX", "runsAlongY"]).optional().describe("Direction in the outer layer. ASK the user; the drawing does not say."),
        layout: z.enum(["auto", "grid", "radial"]).optional().describe("default auto"),
        radialOuterLayer: z.enum(["arcs", "radial"]).optional().describe("Outer layer of radial footings. ASK the user."),
        topOuterLayer: z.enum(["runsAlongX", "runsAlongY", "arcs", "radial"]).optional().describe("Outer layer of the top mesh; default the same as the bottom"),
        creationMode: z.enum(["standard", "freeForm"]).optional().describe("standard (default): shape-driven bars; freeForm: one rebar per direction"),
        sideCoverType: z.string().optional().describe("Rebar cover type for the side faces"),
        frame: z.enum(["plan", "footing"]).optional().describe("plan (default): X/Y are plan directions. footing: X/Y are each footing's own axes (needed for angled footings)."),
        coverType: z.string().optional().describe("Target rebar cover type for all faces; otherwise the saved cover rule for footings is used"),
        coverPolicy: z.enum(["updateToMatch", "keepElement", "pickedOnly"]).optional().describe("The user's answer to the cover question"),
        existingRebar: z.enum(["skip", "add"]).optional().describe("Footings that already have rebar: skip (default) or add more"),
        layerParameter: z
          .object({
            name: z.string().describe("Text parameter on the rebar that marks the layer"),
            bottomValue: z.string().optional().describe("default INF"),
            topValue: z.string().optional().describe("default SUP"),
          })
          .optional()
          .describe("Tag the created rebars with the layer, as the add-in does"),
        dryRun: z.boolean().default(true).describe("Default true: builds and rolls back, reporting what would be created. Pass false ONLY after the user approved."),
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("frata.footing.create", args),
  );
}
