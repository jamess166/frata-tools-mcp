import type { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { run } from "./helpers.js";

const profile = z.string().optional().describe("Rebar cover profile name; default = \"Default\"");

const face = z.enum(["All", "Top", "Bottom", "Other", "Exterior", "Interior"]);
const coverFace = z.object({
  name: z.string().describe("Name of the rebar cover type in the project, e.g. \"CC-40\""),
  distanceMm: z.number().positive().optional().describe("Cover distance in mm: lets the tool create the cover type when it is missing (createMissing)"),
});

const change = z.discriminatedUnion("op", [
  z.object({
    op: z.literal("setRule"),
    category: z.string().describe("Host BuiltInCategory, e.g. OST_StructuralColumns, OST_Floors, OST_Walls, OST_StructuralFraming, OST_StructuralFoundation"),
    faces: z.record(face, coverFace).describe("Replaces the whole rule. \"All\" = every face the element has; Top/Bottom/Other/Exterior/Interior override it."),
  }),
  z.object({ op: z.literal("setFace"), category: z.string(), face, name: z.string(), distanceMm: z.number().positive().optional() }),
  z.object({ op: z.literal("removeFace"), category: z.string(), face }),
  z.object({ op: z.literal("removeRule"), category: z.string() }),
]);

/**
 * Rebar cover by category: rules (category -> cover type per face) kept in the user's profile, applied to host elements.
 * Flow: get_config -> (propose and save rules with the user) -> set_rebar_cover (dry run first).
 */
export function registerCoverTools(server: McpServer) {
  server.registerTool(
    "frata_cover_get_config",
    {
      title: "Cover get config",
      description:
        "Rebar cover rules, step 1: reads the user's rules (which rebar cover type each host category gets, per face), the rebar cover types that exist in the project (name + distance), " +
        "and how many elements of each host category the model has. Use it to propose rules when none exist. Read-only.",
      inputSchema: { profile },
      annotations: { readOnlyHint: true },
    },
    (args) => run("frata.cover.getConfig", args),
  );

  server.registerTool(
    "frata_cover_update_config",
    {
      title: "Cover update config",
      description:
        "Rebar cover rules, step 2: EDITS the user's rules file (not the Revit model): which cover type each host category gets. Example: columns -> \"CC-40\" on all faces; " +
        "floors -> \"CC-25\" on all faces but \"CC-40\" on the bottom; walls -> exterior \"CC-40\", interior \"CC-25\". The cover types and distances come from the USER; propose from " +
        "frata_cover_get_config and ask, never invent a cover. Applied to a copy and validated; dryRun defaults to true: show the user the changes and warnings first, " +
        "and pass dryRun=false only after they approve. A real save backs up the previous file. Use saveAs to keep the current profile untouched.",
      inputSchema: {
        profile,
        saveAs: z.string().optional().describe("Save as a NEW profile with this name"),
        changes: z.array(change).min(1),
        dryRun: z.boolean().default(true).describe("Default true: validates and previews, writes nothing. Pass false ONLY after the user approved."),
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("frata.cover.updateConfig", args),
  );

  server.registerTool(
    "frata_set_rebar_cover",
    {
      title: "Set rebar cover",
      description:
        "Rebar cover rules, step 3: MODIFIES the model (when dryRun=false). Sets the Rebar Cover parameters of host elements from the rule of THEIR OWN category, so \"set the cover on all elements\" " +
        "works without per-category instructions. By default it covers every element of every category that has a rule; narrow it with 'categories' or 'ids'. " +
        "If there are no rules yet it changes nothing and says so: ask the user and save rules first. The result lists categoriesWithoutRule (hosts that exist in the model but have no rule) " +
        "and missingCoverTypes: tell the user about both and ask. createMissing=true creates missing cover types (only those whose rule has distanceMm) - only when the user agrees. " +
        "onlyEmpty=true keeps covers that are already set. dryRun defaults to true and previews each from -> to; show the user perCategory and pass dryRun=false only after they approve. One undo step.",
      inputSchema: {
        profile,
        categories: z.array(z.string()).optional().describe("Only these categories (default: all categories that have a rule)"),
        ids: z.array(z.number().int()).optional().describe("Only these elements"),
        onlyEmpty: z.boolean().optional().describe("Do not overwrite covers that are already set"),
        createMissing: z.boolean().optional().describe("Create missing cover types that have a distanceMm in their rule"),
        dryRun: z.boolean().default(true).describe("Default true: previews, writes nothing. Pass false ONLY after the user approved."),
        limit: z.number().int().min(1).max(2000).optional().describe("Max result rows (default 200)"),
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("frata.cover.apply", args),
  );
}
