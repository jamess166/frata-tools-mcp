using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge.Handlers;

/// <summary>Temporary view state only (isolate/reset); no model data is changed.</summary>
public static class ViewHandlers
{
    /// <summary>revit.isolateElements { ids: number[] } - temporary isolate in the active view.</summary>
    public static object Isolate(UIApplication app, JObject args)
    {
        var uiDoc = HandlerSupport.RequireUiDoc(app);
        var ids   = HandlerSupport.ReadIds(args);
        if (ids.Count == 0)
            throw new ArgumentException("'ids' must contain at least one element id.");

        var view = uiDoc.ActiveView;
        using var tx = new Transaction(uiDoc.Document, "MCP - Isolate elements");
        tx.Start();
        if (view.IsTemporaryHideIsolateActive())
            view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
        view.IsolateElementsTemporary(ids);
        tx.Commit();

        return new { isolated = ids.Count, view = view.Name };
    }

    /// <summary>revit.resetIsolation - ends any temporary hide/isolate in the active view.</summary>
    public static object ResetIsolation(UIApplication app, JObject args)
    {
        var uiDoc = HandlerSupport.RequireUiDoc(app);
        var view  = uiDoc.ActiveView;

        using var tx = new Transaction(uiDoc.Document, "MCP - Reset isolation");
        tx.Start();
        var wasActive = view.IsTemporaryHideIsolateActive();
        if (wasActive)
            view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
        tx.Commit();

        return new { reset = wasActive, view = view.Name };
    }
}
