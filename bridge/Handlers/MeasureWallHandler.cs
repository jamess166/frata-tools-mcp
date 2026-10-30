using Addins.MeasureWall.Core;
using Addins.MeasureWall.Model;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace McpRevitBridge.Handlers;

/// <summary>frata.measureWall { wallIds?: number[] } - runs MeasureWall on the given walls, or on the current selection.</summary>
public static class MeasureWallHandler
{
    public static object Handle(UIApplication app, JObject args)
    {
        var uiDoc = app.ActiveUIDocument ?? throw new InvalidOperationException("No active Revit document.");
        var doc = uiDoc.Document;

        var ids = HandlerSupport.ReadIds(args, "wallIds");
        var elementIds = ids.Count > 0 ? ids : uiDoc.Selection.GetElementIds().ToList();

        var walls = elementIds.Select(doc.GetElement).OfType<Wall>().ToList();
        if (walls.Count == 0)
            throw new InvalidOperationException("No walls: pass wallIds or select walls in Revit.");

        var run = MeasureWallTools.Execute(doc, walls);
        if (run.Aborted)
            throw new InvalidOperationException(run.AbortReason);

        return new
        {
            succeeded = run.WallResults.Count(r => r.Status == WallMeasureStatus.Success),
            walls = run.WallResults.Select(r => new
            {
                id = r.WallId, name = r.WallLabel, status = r.Status.ToString(),
                netAreaSquareMeters = r.NetAreaSquareMeters, detail = r.Detail,
            }),
        };
    }
}
