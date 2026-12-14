import type { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { listRevitInstances } from "../bridge.js";
import { asText, run } from "./helpers.js";
import { condition } from "./schemas.js";

const ids = z.array(z.number().int()).min(1).describe("Revit element ids");
const include = z.array(z.string()).optional().describe("Parameter display names to return for each element");
const limit = z.number().int().min(1).max(2000).optional().describe("Max elements returned (default 200)");

export function registerGenericTools(server: McpServer) {
  server.registerTool(
    "revit_ping",
    {
      title: "Ping Revit", description: "Connection check. Lists every Revit version (2022-2027) that has the bridge loaded, with its open document, and pings the one in use." },
    async () => {
      const instances = await listRevitInstances();
      if (instances.length === 0) return run("ping"); // produces the helpful 'not found' error
      const active = await run("ping");
      return asText({ running: instances, active: JSON.parse((active.content[0] as { text: string }).text) });
    },
  );

  server.registerTool(
    "revit_get_selection",
    {
      title: "Get selection",
      description: "Elements currently selected in Revit (id, category, family, type, level). Read-only.",
      inputSchema: { include, limit },
      annotations: { readOnlyHint: true },
    },
    (args) => run("revit.getSelection", args),
  );

  server.registerTool(
    "revit_list_categories",
    {
      title: "List categories",
      description: "Model categories that have at least one element in the active document (BuiltInCategory name + display name). Read-only.",
      annotations: { readOnlyHint: true },
    },
    () => run("revit.listCategories"),
  );

  server.registerTool(
    "revit_list_parameters",
    {
      title: "List parameters",
      description: "Parameters available on elements of a category (name, BuiltInParameter, storage type, read-only flag, sample value). Instance parameters of a sample element. Read-only.",
      inputSchema: { category: z.string().describe("BuiltInCategory name, e.g. OST_Walls") },
      annotations: { readOnlyHint: true },
    },
    (args) => run("revit.listParameters", args),
  );

  server.registerTool(
    "revit_find_elements",
    {
      title: "Find elements",
      description:
        "Find elements by category and parameter conditions (same rule engine as the ParameterFiller add-in). " +
        "conditionGroups are ANDed together; inside a group, conditions are combined with combinator And/Or. " +
        "Omit conditionGroups to get every element of the categories. Returns ids plus a 'notices' list explaining empty results. Read-only.",
      inputSchema: {
        categories: z.array(z.string()).min(1).describe("BuiltInCategory names, e.g. [\"OST_Walls\"]"),
        conditionGroups: z
          .array(z.object({ combinator: z.enum(["And", "Or"]).default("And"), conditions: z.array(condition).min(1) }))
          .optional(),
        include,
        limit,
      },
      annotations: { readOnlyHint: true },
    },
    (args) => run("revit.findElements", args),
  );

  server.registerTool(
    "revit_get_parameters",
    {
      title: "Get parameters",
      description: "Parameter values (as shown in Revit) for given elements. Pass names for specific parameters, or omit to get all instance parameters. Read-only.",
      inputSchema: { ids, names: z.array(z.string()).optional(), limit },
      annotations: { readOnlyHint: true },
    },
    (args) => run("revit.getParameters", args),
  );

  server.registerTool(
    "revit_select_elements",
    {
      title: "Select elements",
      description: "Replace the Revit selection with these elements, optionally zooming to them. Does not change the model.",
      inputSchema: { ids, zoom: z.boolean().optional() },
    },
    (args) => run("revit.selectElements", args),
  );

  server.registerTool(
    "revit_isolate_elements",
    {
      title: "Isolate elements",
      description: "Temporarily isolate these elements in the active view (reversible with revit_reset_isolation). Does not change the model.",
      inputSchema: { ids },
    },
    (args) => run("revit.isolateElements", args),
  );

  server.registerTool(
    "revit_reset_isolation",
    {
      title: "Reset isolation", description: "End the temporary hide/isolate mode in the active view." },
    () => run("revit.resetIsolation"),
  );
}
