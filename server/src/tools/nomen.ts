import type { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { run } from "./helpers.js";

const profile = z
  .string()
  .optional()
  .describe("Nomen profile used to decide which hatch names already comply. Default: the profile Nomen last used, else 'Default'.");
const limit = z.number().int().min(1).max(2000).optional().describe("Max rows (default 200)");
const dryRun = z
  .boolean()
  .default(true)
  .describe("Default true: previews and changes nothing. Pass false ONLY after the user approved the preview.");

/** Tools for the Nomen add-in features that go beyond naming: duplicate hatches, duplicate text types, DWG files and unused view filters. */
export function registerNomenTools(server: McpServer) {
  server.registerTool(
    "frata_hatch_find_duplicates",
    {
      title: "Hatch find duplicates",
      description:
        "Nomen / Hatch. Finds filled region types (the 'Hatch' tab) that look the same: same foreground and background fill pattern, pattern colors, " +
        "line weight and masking. Returns each group with the type that would be KEPT by default (a name that already complies with the Nomen rule, else the most used, " +
        "else the lowest id), the duplicates, how many regions use each, and a one-line 'look' (pattern and color). The user may prefer another type of the group " +
        "to stay: frata_hatch_merge accepts the id of any type of the group as the one to keep. Read-only.",
      inputSchema: { profile, limit },
      annotations: { readOnlyHint: true },
    },
    (args) => run("frata.hatch.findDuplicates", args),
  );

  server.registerTool(
    "frata_hatch_merge",
    {
      title: "Hatch merge",
      description:
        "Nomen / Hatch: MODIFIES the model (when dryRun=false). Merges duplicate filled region types: every region of a duplicate is moved to the kept type and the " +
        "duplicate types are deleted, in one undo step. A group is rolled back and reported as failed if a region cannot be moved or if deleting a type would delete " +
        "anything else. 'keeperIds' are the ids of the types to KEEP, one per group to merge: the 'keeper.id' proposed by frata_hatch_find_duplicates or the id of any of its " +
        "'duplicates' when the user wants that one to stay; omit to merge every group with its proposed keeper. dryRun defaults to true: show the user " +
        "the groups and region counts, and pass dryRun=false only after they approve.",
      inputSchema: {
        keeperIds: z
          .array(z.number().int())
          .optional()
          .describe("Ids of the hatch types to keep, one per group to merge (the proposed keeper or any duplicate of the group); default all groups"),
        profile,
        dryRun,
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("frata.hatch.merge", args),
  );

  server.registerTool(
    "frata_text_find_duplicates",
    {
      title: "Text find duplicates",
      description:
        "Nomen / Text types. Finds text note types that look the same: same font, size, bold, italic, underline, width factor, color, opaque or transparent " +
        "background, border, line weight, tab size and leader arrow. Returns each group with the type that would be KEPT by default (a name that already complies " +
        "with the Nomen rule for text types, else the most used, else the lowest id), the duplicates, how many text notes use each, and the 'look' (font, size in mm, " +
        "color, opaque...). The user may prefer another type of the group to stay: frata_text_merge accepts the id of any type of the group as the one to keep. Read-only.",
      inputSchema: { profile, limit },
      annotations: { readOnlyHint: true },
    },
    (args) => run("frata.text.findDuplicates", args),
  );

  server.registerTool(
    "frata_text_merge",
    {
      title: "Text merge",
      description:
        "Nomen / Text types: MODIFIES the model (when dryRun=false). Merges duplicate text note types: every text note of a duplicate is moved to the kept type, the " +
        "default text type moves to the kept type if it was a duplicate, and the duplicates are deleted, in one undo step. A group is rolled back and reported as failed if a " +
        "note cannot be moved or if deleting a type would delete anything else. 'keeperIds' are the ids of the types to KEEP, one per group to merge: the 'keeper.id' proposed " +
        "by frata_text_find_duplicates or the id of any of its 'duplicates'; omit to merge every group with its proposed keeper. dryRun defaults to true: show the user the " +
        "groups and note counts, and pass dryRun=false only after they approve.",
      inputSchema: {
        keeperIds: z
          .array(z.number().int())
          .optional()
          .describe("Ids of the text types to keep, one per group to merge (the proposed keeper or any duplicate of the group); default all groups"),
        profile,
        dryRun,
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("frata.text.merge", args),
  );

  server.registerTool(
    "frata_dwg_list",
    {
      title: "DWG list",
      description:
        "Nomen / DWG files. Lists every DWG or other CAD import and link placed in the model, one row per placement: id, file, kind (import or link), the view it is " +
        "specific to, layer count, how many placements the file has, path and link status (links), pinned and workset, and 'onSheet' (true when the DWG is placed on a " +
        "sheet or in a view that a sheet shows; a DWG that belongs to the model and not to a view counts as true). Pass unusedOnly=true to list only the DWG that are not on " +
        "any sheet nor in a view placed on a sheet, then give those ids to frata_dwg_delete to remove the unused ones. Read-only.",
      inputSchema: {
        kind: z.enum(["import", "link"]).optional().describe("Only imports or only links; default both"),
        unusedOnly: z.boolean().optional().describe("Only the DWG that are on no sheet and in no view placed on a sheet (the unused ones); default false"),
        limit,
        offset: z.number().int().min(0).optional().describe("Skip this many rows, to page through a large model"),
      },
      annotations: { readOnlyHint: true },
    },
    (args) => run("frata.dwg.list", args),
  );

  server.registerTool(
    "frata_dwg_delete",
    {
      title: "DWG delete",
      description:
        "Nomen / DWG files: MODIFIES the model (when dryRun=false). Deletes the placements whose ids come from frata_dwg_list. When every placement of a file is " +
        "listed, the file's type is deleted instead, so no unused CAD type is left behind. Hatch types that a DWG import created are NOT removed: use " +
        "frata_hatch_merge for duplicates. Up to 500 ids per call, one undo step. dryRun defaults to true: show the user what would be deleted " +
        "('targets') and pass dryRun=false only after they approve.",
      inputSchema: {
        ids: z.array(z.number().int()).min(1).describe("Placement ids from frata_dwg_list"),
        dryRun,
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("frata.dwg.delete", args),
  );

  server.registerTool(
    "frata_filters_list_unused",
    {
      title: "Filters list unused",
      description:
        "Nomen / View filters. Lists the view filters (rule-based and selection) that are applied to no view and no view template, with id, name, kind and, for " +
        "rule-based filters, their categories. Read-only.",
      inputSchema: {
        limit,
        offset: z.number().int().min(0).optional().describe("Skip this many rows, to page through a large model"),
      },
      annotations: { readOnlyHint: true },
    },
    (args) => run("frata.filters.listUnused", args),
  );

  server.registerTool(
    "frata_filters_delete_unused",
    {
      title: "Filters delete unused",
      description:
        "Nomen / View filters: MODIFIES the model (when dryRun=false). Deletes view filters that no view or view template uses. 'ids' come from frata_filters_list_unused; " +
        "omit to delete every unused filter. A filter that a view uses meanwhile is never deleted: it is reported in 'notUnusedOrUnknownIds'. Up to 500 per call. " +
        "dryRun defaults to true: show the user the 'targets' and pass dryRun=false only after they approve.",
      inputSchema: {
        ids: z.array(z.number().int()).optional().describe("Filter ids from frata_filters_list_unused; default every unused filter"),
        dryRun,
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("frata.filters.deleteUnused", args),
  );
}
