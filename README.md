# mcp-revit

Claude <-> Revit via MCP.

```
Claude --stdio--> server/ (TypeScript MCP) --HTTP 127.0.0.1:47800--> bridge/ (C# Revit add-in) --ExternalEvent--> Revit API / Frata add-ins
```

## Tools
| MCP tool | Bridge command | Frata add-in |
|---|---|---|
| `revit_ping` | `ping` | - |
| `frata_measure_wall` | `frata.measureWall` | frata-tools-internal / MeasureWall |

## Build
- Server: `cd server && npm install && npm run build`
- Bridge: `cd bridge && dotnet build McpRevitBridge.csproj -c "Debug R26"` (post-build copies to `%APPDATA%\Autodesk\Revit\Addins\2026`)

## Use
1. Start Revit 2026 (the bridge starts with it), open a project.
2. Open Claude Code in this folder and approve the `revit` server from `.mcp.json`.
3. Ask Claude to call `revit_ping`, then `frata_measure_wall`.

## Adding another add-in
1. Add a `ProjectReference` to its csproj in `bridge/McpRevitBridge.csproj`.
2. Add `bridge/Handlers/<Name>Handler.cs` and register it in `CommandRouter`.
3. Add a `server.registerTool(...)` in `server/src/index.ts`.
