import type { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { run } from "./helpers.js";

const scope = z
  .enum([
    "types", "families", "views",
    "filled_regions", "hatch", "line_types", "line_styles", "text_types", "arrows", "dimensions",
    "materials", "filters", "view_templates", "tables", "plans", "dwg",
  ])
  .default("types")
  .describe(
    "types = element types, including system types such as walls, floors and roofs (e.g. door types); families = loadable families; views = plans, sections, elevations, " +
      "details, drafting views, legends and 3D views. The other Nomen tabs can be renamed too: filled_regions (Hatch types), hatch (Fill Patterns), line_types, line_styles, " +
      "text_types, arrows, dimensions (dimension types), materials, filters (view filters), view_templates, tables (schedules), plans (sheets) and dwg " +
      "(the name of each CAD import or link: give the id of any of its placements from frata_dwg_list, the result reports the id of the file's type; a DWG has one name). " +
      "Type names are unique per family, family names per document, view names per view type, and the names of the other tabs among their own kind.",
  );
const readScope = z
  .enum([
    "types", "families", "views",
    "filled_regions", "hatch", "line_types", "line_styles", "text_types", "arrows", "dimensions",
    "materials", "filters", "view_templates", "tables", "plans", "dwg",
  ])
  .default("types")
  .describe(
    "Same as the scope of the other naming tools, plus the other Nomen tabs, for reading only: filled_regions (Hatch), hatch (Fill Patterns), " +
      "line_types, line_styles, text_types, arrows, dimensions, materials, filters, view_templates, tables (schedules), plans (sheets) and dwg (CAD imports and links). " +
      "For those, revit_naming_get_context returns 'facts' (patterns, colors, line weights...) instead of parameters, which is what to use to propose their names. " +
      "Validate and apply support them too, dwg included (the name of the reference, not the file on disk).",
  );
const categories = z
  .array(z.string())
  .optional()
  .describe("BuiltInCategory names, e.g. [\"OST_Doors\"]. Required for scope 'types'; optional for 'families'; ignored for 'views'.");
const viewTypes = z
  .array(z.string())
  .optional()
  .describe("Only for scope 'views': ViewType names such as FloorPlan, CeilingPlan, Section, Elevation, Detail, DraftingView, Legend, ThreeD. Omit for all.");
const profile = z.string().optional().describe("Nomen profile name. Default: the profile Nomen last used, else 'Default'.");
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
 * The model proposes names from the parameters the user chose; the Nomen rules decide whether they are valid. Only apply renames.
 */
export function registerNamingTools(server: McpServer) {
  server.registerTool(
    "revit_naming_get_rules",
    {
      title: "Naming get rules",
      description:
        "STEP 1 of naming. Returns the user's Nomen naming rule: ordered fields (Catalog fields with their allowed codes + descriptions, " +
        "Free fields with allowed/forbidden characters and max length), separator, global regex pattern, and an example. " +
        "Read it before proposing any name; the field values come from the user's rule and from the parameters THEY choose, never from your own assumptions. Read-only.",
      inputSchema: { profile, scope: readScope },
      annotations: { readOnlyHint: true },
    },
    (args) => run("revit.naming.getRules", args),
  );

  server.registerTool(
    "revit_naming_list_parameters",
    {
      title: "Naming list parameters",
      description:
        "STEP 2 of naming: DISCOVER which parameters the elements really have, so the user can say which ones drive the names. " +
        "Includes type parameters (e.g. a door type's Width/Height). Returns measurement parameters first (length, area, volume, angle), flags the ones Nomen usually " +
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
      title: "Naming get context",
      description:
        "STEP 3 of naming. For types, families or views: id, current name, family, how many instances use it, and the values of EXACTLY the parameters in 'include' " +
        "(the ones the user chose after revit_naming_list_parameters). Returns each value as Revit displays it ('parameters') and, for lengths/areas/volumes/angles, " +
        "a plain number in mm / m2 / m3 / deg ('measures') to build names from. Nothing is added automatically. " +
        "For the other scopes (see 'scope') it returns 'facts' instead: ordered key/value descriptions such as the look, fill patterns, colors, " +
        "line weight and masking of a hatch, plus a one-line 'summary'; 'include' is ignored there. Pages with limit/offset. Read-only.",
      inputSchema: {
        scope: readScope, categories, viewTypes, offset, limit,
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
      title: "Naming audit",
      description:
        "Checks the CURRENT names against the Nomen rule and reports what is inconsistent: invalid catalog codes, missing required fields, " +
        "disallowed characters, wrong structure, global-pattern mismatch. Returns counts, the most common problems and the non-compliant elements. Read-only.",
      inputSchema: {
        scope: readScope, categories, viewTypes, profile, offset, limit,
        onlyNonCompliant: z.boolean().default(true).describe("List only names with problems (default true)"),
      },
      annotations: { readOnlyHint: true },
    },
    (args) => run("revit.naming.audit", args),
  );

  server.registerTool(
    "revit_naming_validate",
    {
      title: "Naming validate",
      description:
        "STEP 3 of naming. Validates PROPOSED names before anything is renamed. Give each item either 'fields' ({FieldLabel: value}; the name is composed " +
        "like Nomen, missing fields use their default) or a finished 'name'. Checks every field value (catalog code, characters, length, value containing the " +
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
      title: "Naming apply",
      description:
        "STEP 4 of naming. MODIFIES the model (when dryRun=false): renames types, families, views or the elements of the other Nomen tabs (hatch types, fill patterns, line patterns and styles, text types, arrows, dimension types, materials, view filters, view templates, schedules, sheets, DWG references). Takes the same items as revit_naming_validate and re-validates them itself; " +
        "only items that come out Ok AND change the name are renamed, everything else is skipped and reported with its reasons. One undo step, max 500 per call. " +
        "SYSTEM TYPES (walls, floors, roofs...) are renamed here too, with scope 'types'. When the user wants names that break the profile's rules (for example a required " +
        "field left empty, because their real names do not follow the rule), pass allowNonCompliant=true: those items are then renamed and listed with compliant=false " +
        "and their issues; what Revit itself rejects (empty name, illegal characters, a name already in use) is never overridden. Do NOT edit the profile to make names pass " +
        "and do not use allowNonCompliant unless the user asked for it or approved the from -> to list that shows the issues. " +
        "Workflow: validate first, then call this with dryRun=true and show the user the from -> to list, and only pass dryRun=false after the user approves. " +
        "VIEWS ON SHEETS: if a rename would change the text shown on a sheet (the view is on a sheet and its 'Title on Sheet' is empty), the call returns decisionRequired=true " +
        "and writes nothing. You MUST then ask the user whether the sheet should keep the current name (keepCurrentName: the current name is copied into 'Title on Sheet', then the view " +
        "is renamed with the standard) or follow the new name (followNewName), and call again with sheetTitleMode (all views) and/or sheetTitle per item. Never choose for the user.",
      inputSchema: {
        scope, profile, items: namingItems,
        allowNonCompliant: z
          .boolean()
          .default(false)
          .describe("Default false. true: also rename items that only break the profile's rules (they are reported with compliant=false and their issues). Revit's own limits are never overridden."),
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
