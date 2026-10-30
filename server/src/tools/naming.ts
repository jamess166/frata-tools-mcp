import type { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { run } from "./helpers.js";

const scope = z
  .enum(["types", "families", "views"])
  .default("types")
  .describe(
    "types = element types (e.g. door types); families = loadable families; views = plans, sections, elevations, details, drafting views, legends and 3D views " +
      "(not sheets, schedules or templates). Type names are unique per family, family names per document, view names per view type.",
  );
const categories = z
  .array(z.string())
  .optional()
  .describe("BuiltInCategory names, e.g. [\"OST_Doors\"]. Required for scope 'types'; optional for 'families'; ignored for 'views'.");
const viewTypes = z
  .array(z.string())
  .optional()
  .describe("Only for scope 'views': ViewType names such as FloorPlan, CeilingPlan, Section, Elevation, Detail, DraftingView, Legend, ThreeD. Omit for all.");
const profile = z.string().optional().describe("BimSyntax profile name. Default: the profile BimSyntax last used, else 'Default'.");
const limit = z.number().int().min(1).max(2000).optional().describe("Max rows (default 200)");
const offset = z.number().int().min(0).optional().describe("Skip this many rows, to page through a large model");

const sheetTitleChoice = z
  .enum(["keepCurrentName", "followNewName"])
  .describe(
    "For a view placed on a sheet: keepCurrentName = copy its current name into 'Title on Sheet' first so the sheet keeps the old text, then rename; " +
      "followNewName = just rename, the sheet will show the new name.",
  );

const namingItems = z
  .array(
    z.object({
      id: z.number().int().describe("Element id of the type or family"),
      fields: z.record(z.string(), z.string()).optional().describe("Field label -> value, e.g. {\"Discipline\":\"ARQ\",\"Description\":\"Puerta madera 900x2100\"}"),
      name: z.string().optional().describe("A complete name instead of fields"),
      sheetTitle: sheetTitleChoice.optional().describe("Views only: override sheetTitleMode for this view"),
    }),
  )
  .min(1);

/**
 * Naming workflow: getRules -> listParameters -> ASK the user which parameters to use -> getContext -> propose names -> validate -> apply (dryRun first).
 * The model proposes names from the parameters the user chose; the BimSyntax rules decide whether they are valid. Only apply renames.
 */
export function registerNamingTools(server: McpServer) {
  server.registerTool(
    "revit_naming_get_rules",
    {
      description:
        "STEP 1 of naming. Returns the user's BimSyntax naming rule: ordered fields (Catalog fields with their allowed codes + descriptions, " +
        "Free fields with allowed/forbidden characters and max length), separator, global regex pattern, and an example. " +
        "Read it before proposing any name; the field values come from the user's rule and from the parameters THEY choose, never from your own assumptions. Read-only.",
      inputSchema: { profile, scope },
      annotations: { readOnlyHint: true },
    },
    (args) => run("revit.naming.getRules", args),
  );

  server.registerTool(
    "revit_naming_list_parameters",
    {
      description:
        "STEP 2 of naming: DISCOVER which parameters the elements really have, so the user can say which ones drive the names. " +
        "Includes type parameters (e.g. a door type's Width/Height). Returns measurement parameters first (length, area, volume, angle), flags the ones BimSyntax usually " +
        "suggests for the category, and shows how many elements have each filled in plus sample values. " +
        "NEVER pick the parameters yourself: present the measurements found (for example 'I found Width and Height on these door types - use them?') " +
        "and the other relevant ones, wait for the user's answer, and only then call revit_naming_get_context with exactly those names. Read-only.",
      inputSchema: { scope, categories, viewTypes, limit },
      annotations: { readOnlyHint: true },
    },
    (args) => run("revit.naming.listParameters", args),
  );

  server.registerTool(
    "revit_naming_get_context",
    {
      description:
        "STEP 3 of naming. For types, families or views: id, current name, family, how many instances use it, and the values of EXACTLY the parameters in 'include' " +
        "(the ones the user chose after revit_naming_list_parameters). Returns each value as Revit displays it ('parameters') and, for lengths/areas/volumes/angles, " +
        "a plain number in mm / m2 / m3 / deg ('measures') to build names from. Nothing is added automatically. Pages with limit/offset. Read-only.",
      inputSchema: {
        scope, categories, viewTypes, offset, limit,
        include: z
          .array(z.string())
          .optional()
          .describe("Parameters chosen by the user: display names (e.g. \"Width\") or BuiltInParameter names (e.g. \"DOOR_WIDTH\")"),
      },
      annotations: { readOnlyHint: true },
    },
    (args) => run("revit.naming.getContext", args),
  );

  server.registerTool(
    "revit_naming_audit",
    {
      description:
        "Checks the CURRENT names against the BimSyntax rule and reports what is inconsistent: invalid catalog codes, missing required fields, " +
        "disallowed characters, wrong structure, global-pattern mismatch. Returns counts, the most common problems and the non-compliant elements. Read-only.",
      inputSchema: {
        scope, categories, viewTypes, profile, offset, limit,
        onlyNonCompliant: z.boolean().default(true).describe("List only names with problems (default true)"),
      },
      annotations: { readOnlyHint: true },
    },
    (args) => run("revit.naming.audit", args),
  );

  server.registerTool(
    "revit_naming_validate",
    {
      description:
        "STEP 3 of naming. Validates PROPOSED names before anything is renamed. Give each item either 'fields' ({FieldLabel: value}; the name is composed " +
        "like BimSyntax, missing fields use their default) or a finished 'name'. Checks every field value (catalog code, characters, length, value containing the " +
        "separator), Revit-illegal characters, the global pattern, names that already exist in the same family/document, and duplicates inside the batch. " +
        "Returns Ok/Warning/Error plus issues per item. Read-only; this tool never renames.",
      inputSchema: {
        scope, profile, items: namingItems,
      },
      annotations: { readOnlyHint: true },
    },
    (args) => run("revit.naming.validate", args),
  );

  server.registerTool(
    "revit_naming_apply",
    {
      description:
        "STEP 4 of naming. MODIFIES the model (when dryRun=false): renames types, families or views. Takes the same items as revit_naming_validate and re-validates them itself; " +
        "only items that come out Ok AND change the name are renamed, everything else is skipped and reported with its reasons. One undo step, max 500 per call. " +
        "Workflow: validate first, then call this with dryRun=true and show the user the from -> to list, and only pass dryRun=false after the user approves. " +
        "VIEWS ON SHEETS: if a rename would change the text shown on a sheet (the view is on a sheet and its 'Title on Sheet' is empty), the call returns decisionRequired=true " +
        "and writes nothing. You MUST then ask the user whether the sheet should keep the current name (keepCurrentName: the current name is copied into 'Title on Sheet', then the view " +
        "is renamed with the standard) or follow the new name (followNewName), and call again with sheetTitleMode (all views) and/or sheetTitle per item. Never choose for the user.",
      inputSchema: {
        scope, profile, items: namingItems,
        sheetTitleMode: sheetTitleChoice.optional().describe("Views only: the user's answer for every view placed on a sheet (per-item sheetTitle overrides it)"),
        dryRun: z
          .boolean()
          .default(true)
          .describe("Default true: lists the renames and changes nothing. Pass false ONLY after the user approved the from -> to list."),
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("revit.naming.apply", args),
  );
}
