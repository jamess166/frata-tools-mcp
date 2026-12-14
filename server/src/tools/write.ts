import type { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { condition } from "./schemas.js";
import { run } from "./helpers.js";

const dryRun = z
  .boolean()
  .default(true)
  .describe("Default true: previews the result and changes nothing. Pass false ONLY after showing the preview to the user and getting their go-ahead.");

/** Model-modifying tools. Every one previews by default; a write is a single named Revit transaction (one Ctrl+Z). */
export function registerWriteTools(server: McpServer) {
  server.registerTool(
    "revit_set_parameters",
    {
      title: "Set parameters",
      description:
        "MODIFIES the model (when dryRun=false). Sets parameter values on elements, by display name. " +
        "Resolves instance parameters first, then type parameters (a type parameter changes every instance of that type). " +
        "Values are text, coerced to the parameter's storage type; numbers use the parameter's display units. " +
        "Always call once with dryRun=true first and review before/requested/status.",
      inputSchema: {
        ids: z.array(z.number().int()).min(1).describe("Revit element ids"),
        assignments: z.array(z.object({ name: z.string(), value: z.string() })).min(1),
        dryRun,
        limit: z.number().int().min(1).max(2000).optional().describe("Max result rows (default 200)"),
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("revit.setParameters", args),
  );

  server.registerTool(
    "revit_fill_parameters",
    {
      title: "Fill parameters",
      description:
        "MODIFIES the model (when dryRun=false). Runs ParameterFiller-style rules: for elements of each rule's categories that satisfy its " +
        "conditionGroups, write its assignments. The plan reports matches per rule, notices, validation issues and overlapping rules; " +
        "nothing is written while any rule is invalid or two rules would overwrite each other. Always preview with dryRun=true first.",
      inputSchema: {
        name: z.string().optional(),
        rules: z
          .array(
            z.object({
              name: z.string(),
              isEnabled: z.boolean().default(true),
              categories: z.array(z.string()).min(1).describe("BuiltInCategory names, e.g. [\"OST_Walls\"]"),
              conditionGroups: z
                .array(z.object({ combinator: z.enum(["And", "Or"]).default("And"), conditions: z.array(condition).min(1) }))
                .optional(),
              assignments: z.array(z.object({ parameterName: z.string(), value: z.string() })).min(1),
            }),
          )
          .min(1),
        dryRun,
        limit: z.number().int().min(1).max(2000).optional().describe("Max failure rows (default 200)"),
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("revit.fillParameters", args),
  );
}
