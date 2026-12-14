import type { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { run } from "./helpers.js";

const fieldProps = {
  label: z.string().describe("Field name shown in Nomen, e.g. Discipline"),
  fieldType: z.enum(["Catalog", "Free"]).describe("Catalog = value must be a code of a catalog; Free = free text with character/length rules"),
  isRequired: z.boolean(),
  defaultValue: z.string().describe("Pre-filled value; for Catalog fields it should be an active code"),
  catalogGroup: z.string().describe("Catalog group name (Catalog fields)"),
  allowedCharacters: z.string().describe("Free fields: extra characters allowed besides letters/digits (a space counts only if listed)"),
  forbiddenCharacters: z.string().describe("Free fields: characters never allowed"),
  maxLength: z.number().int().min(0).nullable().describe("Free fields: maximum length, null = no limit"),
  separatorBefore: z.string().describe("Separator placed before this field; empty = the profile separator"),
  dependsOn: z.string().describe("Catalog fields: label of another field of the same rule whose value decides which codes of this catalog apply (empty = independent). Each catalog entry then has 'appliesWhen' (codes of that field)"),
};

const fullField = z.object(fieldProps).partial({
  fieldType: true, isRequired: true, defaultValue: true, catalogGroup: true,
  allowedCharacters: true, forbiddenCharacters: true, maxLength: true, separatorBefore: true, dependsOn: true,
});

const appliesWhen = z.array(z.string()).optional().describe("Codes of the parent field (see a field's dependsOn) this code applies for; empty/omitted = always. The same code can be added again with other conditions");

const scope = z.string().optional().describe("'general' (default) or a scope key such as views, types, families, plans, view_templates, tables, materials");

const change = z.discriminatedUnion("op", [
  z.object({ op: z.literal("setSeparator"), value: z.string().min(1) }),
  z.object({ op: z.literal("setGlobalNamePattern"), value: z.string().describe("Regex every name must match; empty clears it") }),

  z.object({ op: z.literal("addCatalogGroup"), group: z.string(), items: z.array(z.object({ code: z.string(), description: z.string().optional(), isActive: z.boolean().optional(), appliesWhen })).optional() }),
  z.object({ op: z.literal("removeCatalogGroup"), group: z.string() }),
  z.object({ op: z.literal("addCatalogItem"), group: z.string(), code: z.string(), description: z.string().optional(), isActive: z.boolean().optional(), appliesWhen }),
  z.object({ op: z.literal("updateCatalogItem"), group: z.string(), code: z.string(), description: z.string().optional(), isActive: z.boolean().optional(), appliesWhen }),
  z.object({ op: z.literal("removeCatalogItem"), group: z.string(), code: z.string() }),

  z.object({ op: z.literal("addField"), scope, field: fullField, afterLabel: z.string().optional().describe("Insert after this field; default = at the end") }),
  z.object({ op: z.literal("updateField"), scope, label: z.string(), set: fullField.partial().describe("Only the properties to change") }),
  z.object({ op: z.literal("removeField"), scope, label: z.string() }),

  z.object({ op: z.literal("createScopeOverride"), scope: z.string().describe("Start a rule of its own for this scope as a copy of the general rule") }),
  z.object({ op: z.literal("setScopeFields"), scope: z.string(), fields: z.array(fullField).min(1).describe("Replace the whole rule of this scope") }),
  z.object({ op: z.literal("removeScopeOverride"), scope: z.string() }),
]);

/** Reading and editing the user's Nomen configuration (catalogs, fields, separator, pattern, per-scope rules). */
export function registerNamingConfigTools(server: McpServer) {
  server.registerTool(
    "revit_naming_get_config",
    {
      title: "Naming get config",
      description:
        "Reads the user's Nomen configuration: separator, global pattern, the fields of the general rule and of each scope-specific rule, " +
        "and ALL catalogs (code, description, active) including which fields use each one. Use it before proposing any config change. Read-only.",
      inputSchema: { profile: z.string().optional().describe("Local Nomen profile name; default = the one Nomen used last") },
      annotations: { readOnlyHint: true },
    },
    (args) => run("revit.naming.getConfig", args),
  );

  server.registerTool(
    "revit_naming_update_config",
    {
      title: "Naming update config",
      description:
        "EDITS the Nomen configuration file (not the Revit model): add/rename/deactivate catalog codes (e.g. a new specialty), add catalogs, " +
        "change fields, separator, global pattern, or give a scope such as 'views' its own naming rule. All changes are applied to a copy and validated " +
        "(codes containing the separator, duplicates, missing catalogs, invalid regex, ...); nothing is saved if there is an error. " +
        "dryRun defaults to true: show the user the 'changes' and 'warnings' and get their OK before passing dryRun=false. " +
        "A real save backs up the previous file first. Only local profiles are edited; use saveAs to create a new profile instead of changing the current one. " +
        "Prefer deactivating a code (updateCatalogItem isActive=false) over removing it: names already using a removed code become invalid.",
      inputSchema: {
        profile: z.string().optional().describe("Local profile to change; default = the one Nomen used last"),
        saveAs: z.string().optional().describe("Save the result as a NEW profile with this name, leaving the original untouched"),
        changes: z.array(change).min(1),
        dryRun: z.boolean().default(true).describe("Default true: validates and previews, writes nothing. Pass false ONLY after the user approved the changes."),
      },
      annotations: { readOnlyHint: false, destructiveHint: true },
    },
    (args) => run("revit.naming.updateConfig", args),
  );
}
