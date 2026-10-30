# Third-party notices

The Revit add-in zips (`FrataToolsMcpBridge-Revit<year>.zip`) include the third-party components below. Each is used under its own license. Versions are those of the Revit 2026 build; the Nice3point packages follow the Revit year of each build.

| Component | Version (2026 build) | License | Copyright / source |
|---|---|---|---|
| CommunityToolkit.Mvvm | 8.4.2 | MIT | .NET Foundation and Contributors, https://github.com/CommunityToolkit/dotnet |
| Newtonsoft.Json | 13.0.4 | MIT | James Newton-King, https://www.newtonsoft.com/json |
| Nice3point.Revit.Extensions | 2026.1.6 | MIT | (c) 2021 Nice3point, https://github.com/Nice3point/RevitExtensions |
| Nice3point.Revit.Toolkit | 2026.1.3 | MIT | (c) 2022 Nice3point, https://github.com/Nice3point/RevitToolkit |
| Serilog | 4.0.0 | Apache-2.0 | Serilog Contributors, https://serilog.net/ |
| Serilog.Sinks.Console | 6.1.1 | Apache-2.0 | Serilog Contributors, https://github.com/serilog/serilog-sinks-console |
| Serilog.Sinks.Debug | 3.0.0 | Apache-2.0 | Serilog Contributors, https://github.com/serilog/serilog-sinks-debug |
| Serilog.Sinks.Autodesk.Revit | 2.0.1 | MIT | (c) 2024 Biseuv Olzhas (dosymep), https://github.com/dosymep/Serilog.Sinks.Autodesk.Revit |
| System.Management | 8.0.0 | MIT | .NET Foundation and Contributors, https://dot.net/ |

Full license texts: https://licenses.nuget.org/MIT and https://licenses.nuget.org/Apache-2.0

The MCP server (`server/`, the Claude Code plugin and the `.mcpb`) includes `@modelcontextprotocol/sdk`, `zod` and their npm dependencies (91 packages): 81 MIT, 7 ISC, 2 BSD-3-Clause (`fast-uri`, `qs`) and 1 BSD-2-Clause (`json-schema-typed`). Their license texts ship inside `node_modules` in the `.mcpb`; the single-file plugin bundle contains their code without the separate license files, so see each package's page on https://www.npmjs.com/ for the full text.

`FrataLibrary.dll` and `FrataLibrary.UI.dll` are proprietary Frata components covered by `bridge/LICENSE.txt`, not by this file.

Autodesk and Revit are trademarks of Autodesk, Inc. This project is not affiliated with or endorsed by Autodesk.
