import type { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { run } from "./helpers.js";

const groupMode = z.enum(["category", "viewFilter", "parameter", "rebarHost"]);
const barSpec = z.object({
  barType: z.string().optional().describe("Bar size as written on the drawing"),
  diameterMm: z.number().positive().optional(),
  spacingMm: z.number().positive(),
});

/** ObjectGroups, ParamLab, ParameterFiller, WallRebar and the add-in finder. */
export function registerAddinTools(server: McpServer) {
  server.registerTool(
    "frata_find_addin",
    {
      title: "Find the right add-in",
      description:
        "Which Frata Tools add-in fits what the user wants to do. Searches the installed add-ins (ribbon names, descriptions and intent phrases in 8 languages) " +
        "and returns the best matches with example phrases and the MCP tools that do the same job from the chat. Without query lists every add-in. " +
        "Recommend one and say why; if it has mcpTools offer to do it here, otherwise offer frata_open_addin. Read-only.",
      inputSchema: {
        query: z.string().optional().describe("The task in the user's words, e.g. 'armar muros' or 'export sheets to pdf'"),
        language: z.string().optional().describe("Language of the example phrases (es, en, de, fr, it, pt, ru, zh); default es"),
        max: z.number().int().min(1).optional().describe("default 5"),
      },
      annotations: { readOnlyHint: true },
    },
    (args) => run("frata.addins.find", args),
  );

  server.registerTool(
    "frata_open_addin",
    {
      title: "Open add-in",
      description: "Opens a Frata add-in in Revit (its window appears). key comes from frata_find_addin.",
      inputSchema: { key: z.string() },
      annotations: { readOnlyHint: false, destructiveHint: false },
    },
    (args) => run("frata.addins.open", args),
  );

  server.registerTool(
    "frata_groups_list",
    {
      title: "List object groups",
      description:
        "ObjectGroups: groups the elements of the ACTIVE VIEW by category, view filter, any parameter's value or rebar host, with the count of each group " +
        "(includeIds for the element ids). Parameter mode without 'parameter' returns the parameter names to choose from. Read-only.",
      inputSchema: {
        mode: groupMode,
        parameter: z.string().optional().describe("Mode parameter: the parameter whose values name the groups"),
        hostLabelParameter: z.string().optional().describe("Mode rebarHost: parameter that names each host (default label otherwise)"),
        includeLinks: z.boolean().optional().describe("default true"),
        includeIds: z.boolean().optional().describe("default false"),
        groups: z.array(z.string()).optional().describe("Only these group names"),
        limit: z.number().int().min(1).optional(),
      },
      annotations: { readOnlyHint: true },
    },
    (args) => run("frata.groups.list", args),
  );

  server.registerTool(
    "frata_groups_apply",
    {
      title: "Act on object groups",
      description:
        "ObjectGroups: acts on whole groups of the active view (same grouping as frata_groups_list): select, isolate or hide (temporary view modes), " +
        "color {r,g,b} or clearColor (graphic overrides in the view, one undo step), or reset (ends temporary hide/isolate). '(none)' is the group of elements without a value.",
      inputSchema: {
        mode: groupMode.optional().describe("Required except for action reset"),
        parameter: z.string().optional(),
        hostLabelParameter: z.string().optional(),
        includeLinks: z.boolean().optional(),
        groups: z.array(z.string()).optional(),
        action: z.enum(["select", "isolate", "hide", "color", "clearColor", "reset"]),
        color: z.object({ r: z.number().int().min(0).max(255), g: z.number().int().min(0).max(255), b: z.number().int().min(0).max(255) }).optional(),
      },
      annotations: { readOnlyHint: false, destructiveHint: false },
    },
    (args) => run("frata.groups.apply", args),
  );

  server.registerTool(
    "frata_paramlab_list",
    {
      title: "ParamLab list",
      description: "ParamLab: the project and shared parameters bound in the model, with data type, group, instance/type and categories. Filter by names, search text or category. Read-only.",
      inputSchema: {
        names: z.array(z.string()).optional(),
        search: z.string().optional(),
        category: z.string().optional().describe("Only parameters bound to this category"),
        limit: z.number().int().min(1).optional(),
      },
      annotations: { readOnlyHint: true },
    },
    (args) => run("frata.paramlab.list", args),
  );

  server.registerTool(
    "frata_paramlab_options",
    {
      title: "ParamLab options",
      description: "ParamLab: parameter groups, data types and bindable categories (labels in Revit's language) for frata_paramlab_apply. Read-only.",
      inputSchema: { search: z.string().optional() },
      annotations: { readOnlyHint: true },
    },
    (args) => run("frata.paramlab.options", args),
  );

  server.registerTool(
    "frata_paramlab_apply",
    {
      title: "ParamLab apply",
      description:
        "ParamLab: MODIFIES the model (when dryRun=false). 'changes' edits existing bindings: group, instance/type, categories (replace) or addCategories/removeCategories. " +
        "'create' adds new parameters (shared, backed by ParamLab's private file unless sharedFile+sharedGuid point at the user's definition). " +
        "The dry run reports elementsLosingValues (instance parameter taken off categories or switched instance/type): warn the user. dryRun defaults to true.",
      inputSchema: {
        changes: z.array(z.object({
          name: z.string(),
          group: z.string().optional(),
          instance: z.boolean().optional(),
          categories: z.array(z.string()).optional(),
          addCategories: z.array(z.string()).optional(),
          removeCategories: z.array(z.string()).optional(),
        })).optional(),
        create: z.array(z.object({
          name: z.string(),
          dataType: z.string().optional().describe("default Text"),
          group: z.string(),
          instance: z.boolean().optional().describe("default true"),
          categories: z.array(z.string()),
          sharedFile: z.string().optional(),
          sharedGuid: z.string().optional(),
        })).optional(),
        dryRun: z.boolean().default(true),
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("frata.paramlab.apply", args),
  );

  server.registerTool(
    "frata_paramlab_delete",
    {
      title: "ParamLab delete",
      description:
        "ParamLab: DELETES parameters (when dryRun=false) with every value stored in elements, their view filter rules and schedule fields. " +
        "The dry run lists how many filters and schedules use each one: show it and ask before passing false.",
      inputSchema: { names: z.array(z.string()), dryRun: z.boolean().default(true) },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("frata.paramlab.delete", args),
  );

  const rule = z.object({
    name: z.string().optional(),
    isEnabled: z.boolean().optional(),
    categories: z.array(z.string()).describe("Category names ('Walls') or BuiltInCategory names ('OST_Walls')"),
    conditionGroups: z.array(z.object({
      combinator: z.enum(["And", "Or"]).optional(),
      conditions: z.array(z.object({
        parameter: z.object({ name: z.string().optional(), builtIn: z.string().optional() }),
        operator: z.enum(["Equals", "NotEquals", "Contains", "NotContains", "BeginsWith", "EndsWith", "Greater", "GreaterOrEqual", "Less", "LessOrEqual", "HasValue", "HasNoValue"]),
        value: z.string().optional(),
      })),
    })).optional().describe("Groups are OR-ed together; conditions inside a group use its combinator. Empty = every element of the categories"),
    assignments: z.array(z.object({ parameterName: z.string(), value: z.string() })),
  });

  server.registerTool(
    "frata_filler_profiles",
    {
      title: "ParameterFiller profiles",
      description: "ParameterFiller: saved rule profiles; with 'profile' its rules in full. Also the categories rules can target and the condition operators. Read-only.",
      inputSchema: { profile: z.string().optional() },
      annotations: { readOnlyHint: true },
    },
    (args) => run("frata.filler.profiles", args),
  );

  server.registerTool(
    "frata_filler_run",
    {
      title: "ParameterFiller run",
      description:
        "ParameterFiller: MODIFIES the model (when dryRun=false). Fills parameters by rules: 'in these categories, where these conditions hold, set these parameters to these values'. " +
        "Use a saved profile or inline rules (saveAs stores them as a profile). The dry run shows elements per rule, incomplete rules and overlaps (two rules writing the same parameter of the same element), " +
        "which block the run until fixed. dryRun defaults to true. One undo step.",
      inputSchema: {
        profile: z.string().optional(),
        rules: z.array(rule).optional(),
        saveAs: z.string().optional(),
        dryRun: z.boolean().default(true),
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("frata.filler.run", args),
  );

  server.registerTool(
    "frata_filler_audit",
    {
      title: "ParameterFiller audit",
      description: "ParameterFiller: checks the model against a profile or inline rules and lists elements whose values differ from what the rules expect, plus duplicated rules. Read-only.",
      inputSchema: { profile: z.string().optional(), rules: z.array(rule).optional(), limit: z.number().int().min(1).optional() },
      annotations: { readOnlyHint: true },
    },
    (args) => run("frata.filler.audit", args),
  );

  server.registerTool(
    "frata_wall_rebar_options",
    {
      title: "Wall rebar options",
      description:
        "WallRebar, step 1: reads a run of straight structural walls (ids or the selection; several storeys stack): walls per storey with length/thickness/height, " +
        "skipped walls and why, supports found at the ends, below and above, walls that already have rebar, and the project's bar, hook and cover types. Read-only.",
      inputSchema: { ids: z.array(z.number().int()).optional() },
      annotations: { readOnlyHint: true },
    },
    (args) => run("frata.wall.options", args),
  );

  server.registerTool(
    "frata_create_wall_rebar",
    {
      title: "Create wall rebar",
      description:
        "WallRebar, step 2: MODIFIES the model (when dryRun=false). Vertical and horizontal bars on both faces of the wall run, from the reading of a detail " +
        "(e.g. 'Ø1/2\" @ 0.20 vertical, Ø3/8\" @ 0.25 horizontal, both faces'); interior overrides the inner face when it differs. Anchorages into the detected supports and " +
        "splices follow the shared detailing config. Asks (decisionRequired) for bar ends (hook name or 'none'), splices (stock length, f'c), bar types that do not match, " +
        "and walls that already have rebar. State your reading to the user, show the dry run warnings, and pass dryRun=false only after approval. One undo step.",
      inputSchema: {
        ids: z.array(z.number().int()).optional(),
        vertical: barSpec,
        horizontal: barSpec,
        interior: z.object({ vertical: barSpec.optional(), horizontal: barSpec.optional() }).optional(),
        verticalBottomHook: z.string().optional(),
        verticalTopHook: z.string().optional(),
        horizontalStartHook: z.string().optional(),
        horizontalEndHook: z.string().optional(),
        layerOrder: z.enum(["horizontalExterior", "verticalExterior"]).optional().describe("Which bars are outermost; default horizontalExterior"),
        lateralCoverType: z.string().optional(),
        topCoverType: z.string().optional(),
        bottomCoverType: z.string().optional(),
        updateElementCover: z.boolean().optional().describe("Write the cover types to the walls"),
        detectSupports: z.boolean().optional().describe("default true: anchor into columns/walls/footing/slab found"),
        bottomExtensionMm: z.number().min(0).optional(),
        topExtensionMm: z.number().min(0).optional(),
        splices: z.object({
          enabled: z.boolean(),
          maxBarLengthM: z.number().positive().optional(),
          concreteStrength: z.number().int().positive().optional(),
          alternateVertical: z.boolean().optional().describe("default true: A/B splices staggered"),
        }).optional(),
        existingRebar: z.enum(["add"]).optional(),
        dryRun: z.boolean().default(true),
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("frata.wall.create", args),
  );
}
