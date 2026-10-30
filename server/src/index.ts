import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { StdioServerTransport } from "@modelcontextprotocol/sdk/server/stdio.js";
import { registerCatalogTools } from "./tools/catalog.js";
import { registerCoverTools } from "./tools/cover.js";
import { registerFootingTools } from "./tools/footing.js";
import { registerFrataTools } from "./tools/frata.js";
import { registerGenericTools } from "./tools/generic.js";
import { registerNamingConfigTools } from "./tools/namingConfig.js";
import { registerNamingTools } from "./tools/naming.js";
import { registerWriteTools } from "./tools/write.js";

const server = new McpServer({ name: "mcp-revit", version: "0.2.0" });

registerGenericTools(server);
registerNamingTools(server);
registerNamingConfigTools(server);
registerWriteTools(server);
registerFrataTools(server);
registerCatalogTools(server);
registerCoverTools(server);
registerFootingTools(server);

await server.connect(new StdioServerTransport());
console.error("mcp-revit server running on stdio");
