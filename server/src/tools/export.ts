import type { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { run } from "./helpers.js";

/** Sheet and view export with the Exportify add-in's profiles and export services. */
export function registerExportTools(server: McpServer) {
  server.registerTool(
    "frata_export_options",
    {
      title: "Export options",
      description:
        "Export, step 1 (frata-tools-revit / Exportify): lists the saved Exportify profiles (formats, naming templates), the model's saved output folder, " +
        "the naming tokens, and the sheets and exportable views of the model with their ids. Read-only.",
      inputSchema: { limit: z.number().int().min(1).optional().describe("Max sheets and views listed (default 200)") },
      annotations: { readOnlyHint: true },
    },
    (args) => run("frata.export.options", args),
  );

  server.registerTool(
    "frata_export",
    {
      title: "Export sheets and views",
      description:
        "Export, step 2: WRITES FILES (when dryRun=false) exporting sheets and views to PDF, DWG, NWC and/or IFC with an Exportify profile. The model is not changed. " +
        "Items: sheetNumbers, sheetIds, viewIds or viewNames; without them the sheets/views selected in Revit. NWC and IFC export 3D views only. " +
        "With several profiles and no profile/formats it returns decisionRequired: ask the user. The output folder is the one saved in the model unless outputFolder is given. " +
        "dryRun (default true) returns the folder and file names per format plus warnings (duplicate names overwrite each other): show them and pass false only after the user approves.",
      inputSchema: {
        profile: z.string().optional().describe("Exportify profile name"),
        formats: z.array(z.enum(["PDF", "DWG", "NWC", "IFC"])).optional().describe("Overrides the profile's formats"),
        sheetNumbers: z.array(z.string()).optional(),
        sheetIds: z.array(z.number().int()).optional(),
        viewIds: z.array(z.number().int()).optional(),
        viewNames: z.array(z.string()).optional(),
        outputFolder: z.string().optional().describe("Absolute folder; overrides the model's saved folder"),
        folderPerFormat: z.boolean().optional().describe("Subfolder per format (PDF, DWG...)"),
        fileNameTemplate: z.string().optional().describe("Sheets, e.g. {SheetNumber}_{SheetName}"),
        viewFileNameTemplate: z.string().optional().describe("Views, e.g. {ViewName}"),
        combinePdf: z.boolean().optional().describe("One PDF for all items"),
        dryRun: z.boolean().default(true),
      },
      annotations: { readOnlyHint: false, destructiveHint: false },
    },
    (args) => run("frata.export.run", args),
  );
}
