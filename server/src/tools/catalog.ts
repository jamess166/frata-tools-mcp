import type { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { run } from "./helpers.js";

const profile = z.string().optional().describe("Local ParameterCatalog profile name; default = the one ParameterCatalog used last");

const change = z.discriminatedUnion("op", [
  z.object({
    op: z.literal("addEntry"),
    parameter: z.string().describe("Project or shared parameter name as it exists in this project"),
    values: z.array(z.string()).optional().describe("Allowed values to start with"),
  }),
  z.object({ op: z.literal("removeEntry"), parameter: z.string() }),
  z.object({ op: z.literal("addAllowedValues"), parameter: z.string(), values: z.array(z.string()).min(1) }),
  z.object({ op: z.literal("removeAllowedValues"), parameter: z.string(), values: z.array(z.string()).min(1) }),
  z.object({ op: z.literal("setAllowedValues"), parameter: z.string(), values: z.array(z.string()).min(1).describe("Replaces the whole list") }),
]);

/**
 * frata-tools-revit / Manage / ParameterCatalog. A catalog says which values a parameter may hold (e.g. PR-Bloque: "Tribuna Occidente").
 * Flow: get -> validate -> (fix wrong values with revit_set_parameters, using the ids and suggestions) -> validate again.
 */
export function registerCatalogTools(server: McpServer) {
  server.registerTool(
    "frata_catalog_get",
    {
      title: "Catalog get",
      description:
        "Frata ParameterCatalog: reads the user's catalogs. Each entry is a parameter with the ONLY values it may hold, and whether that parameter exists in the open project. " +
        "Start here before validating or editing. Read-only.",
      inputSchema: { profile },
      annotations: { readOnlyHint: true },
    },
    (args) => run("frata.catalog.get", args),
  );

  server.registerTool(
    "frata_catalog_validate",
    {
      title: "Catalog validate",
      description:
        "Frata ParameterCatalog: finds elements whose parameter value is NOT one of the catalog's allowed values. Groups them by wrong value with the element ids, " +
        "a suggested correction when one is clearly close (same text ignoring case/spaces/accents, or a small typo; never a guess between equally close options), " +
        "and separate counts of empty values. By default checks every category the parameter is bound to; narrow with 'categories' or 'ids'. " +
        "To fix: show the user the wrong values and suggestions, get their OK, then use revit_set_parameters (dryRun first) with the reported ids. Read-only.",
      inputSchema: {
        profile,
        parameters: z.array(z.string()).optional().describe("Only these catalog entries (default: all)"),
        categories: z.array(z.string()).optional().describe("BuiltInCategory names to check instead of the parameter's bound categories"),
        ids: z.array(z.number().int()).optional().describe("Check only these elements"),
        includeEmpty: z.boolean().optional().describe("Also list the ids of elements where the parameter is empty (always counted)"),
        limit: z.number().int().min(1).max(2000).optional().describe("Max distinct wrong values per entry (default 200)"),
      },
      annotations: { readOnlyHint: true },
    },
    (args) => run("frata.catalog.validate", args),
  );

  server.registerTool(
    "frata_catalog_update",
    {
      title: "Catalog update",
      description:
        "EDITS the user's ParameterCatalog profile file (not the Revit model): add a parameter to the catalog, add/remove/replace its allowed values. " +
        "Applied to a copy and validated (empty values, values differing only by case/spacing, parameter missing from the project); nothing is saved on an error. " +
        "dryRun defaults to true: show the user the 'changes' and 'warnings' and get their OK before passing dryRun=false. A real save backs up the previous file first. " +
        "Only local profiles are edited; use saveAs to create a new profile instead. Removing an allowed value makes elements that still hold it non-conforming.",
      inputSchema: {
        profile,
        saveAs: z.string().optional().describe("Save as a NEW profile with this name, leaving the original untouched"),
        changes: z.array(change).min(1),
        dryRun: z.boolean().default(true).describe("Default true: validates and previews, writes nothing. Pass false ONLY after the user approved."),
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("frata.catalog.update", args),
  );
}
