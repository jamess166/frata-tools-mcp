using Autodesk.Revit.UI;
using McpRevitBridge.Handlers;
using Newtonsoft.Json.Linq;

namespace McpRevitBridge;

/// <summary>Maps command names to handlers. Register one entry per exposed command.</summary>
public sealed class CommandRouter
{
    private readonly RevitDispatcher _dispatcher;
    private readonly Dictionary<string, Func<UIApplication, JObject, object>> _handlers = new()
    {
        ["ping"]                 = PingHandler.Handle,

        // Generic, read-only
        ["revit.getSelection"]   = SelectionHandlers.Get,
        ["revit.listCategories"] = ModelQueryHandlers.ListCategories,
        ["revit.listParameters"] = ModelQueryHandlers.ListParameters,
        ["revit.findElements"]   = ModelQueryHandlers.FindElements,
        ["revit.getParameters"]  = ModelQueryHandlers.GetParameters,

        // Naming (BimSyntax rules), read-only
        ["revit.naming.getRules"]   = NamingHandlers.GetRules,
        ["revit.naming.listParameters"] = NamingHandlers.ListParameters,
        ["revit.naming.getContext"] = NamingHandlers.GetContext,
        ["revit.naming.validate"]   = NamingHandlers.Validate,
        ["revit.naming.audit"]      = NamingHandlers.Audit,

        // BimSyntax configuration (naming rules, catalogs); edits a profile file, not the model
        ["revit.naming.getConfig"]    = NamingConfigHandlers.GetConfig,
        ["revit.naming.updateConfig"] = NamingConfigHandlers.UpdateConfig,

        // frata-tools-revit add-ins, model-modifying (dryRun defaults to true)
        ["frata.transferParameters"] = TransferParametersHandler.Transfer,
        ["frata.footing.options"]    = FootingRebarHandler.Options,
        ["frata.footing.create"]     = FootingRebarHandler.Create,
        ["frata.cover.getConfig"]    = RebarCoverHandler.GetConfig,
        ["frata.cover.updateConfig"] = RebarCoverHandler.UpdateConfig,
        ["frata.cover.apply"]        = RebarCoverHandler.Apply,
        ["frata.grids.list"]         = GridAssignerHandler.List,
        ["frata.assignGrids"]        = GridAssignerHandler.Assign,
        ["frata.writeIds"]           = IdWriterHandler.Write,
        ["frata.levels.list"]        = LevelMapperHandler.ListLevels,
        ["frata.mapLevels"]          = LevelMapperHandler.Map,
        ["frata.match.sourceParameters"] = MatchParametersHandler.SourceParameters,
        ["frata.match.apply"]        = MatchParametersHandler.Apply,
        ["frata.catalog.get"]        = CatalogHandlers.Get,
        ["frata.catalog.validate"]   = CatalogHandlers.Validate,
        ["frata.catalog.update"]     = CatalogHandlers.Update,

        // Naming, model-modifying (dryRun defaults to true)
        ["revit.naming.apply"]      = NamingHandlers.Apply,

        // View state only
        ["revit.selectElements"] = SelectionHandlers.Select,
        ["revit.isolateElements"] = ViewHandlers.Isolate,
        ["revit.resetIsolation"] = ViewHandlers.ResetIsolation,

        // Model-modifying (both default to dryRun=true)
        ["revit.setParameters"]  = WriteHandlers.SetParameters,
        ["revit.fillParameters"] = WriteHandlers.FillParameters,

#if REVIT2026
        // Frata add-ins
        ["frata.measureWall"]    = MeasureWallHandler.Handle,
#endif
    };

    public CommandRouter(RevitDispatcher dispatcher) => _dispatcher = dispatcher;

    public Task<object> ExecuteAsync(string command, JObject args)
    {
        if (!_handlers.TryGetValue(command, out var handler))
            throw new ArgumentException($"Unknown command '{command}'. Known: {string.Join(", ", _handlers.Keys)}");

        return _dispatcher.RunAsync(app => handler(app, args));
    }
}
