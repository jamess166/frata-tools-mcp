using Autodesk.Revit.DB;
using FrataLibrary.Revit.General;

namespace FrataToolsMcpBridge.Naming;

public sealed record SheetRef(string Number, string Name);

/// <summary>
/// Which sheets show a view, and the view's "Title on Sheet" parameter. A viewport titles itself with "Title on Sheet" when it
/// has a value and with the view's name otherwise, so renaming a view changes the sheet text only when "Title on Sheet" is empty.
/// </summary>
public static class SheetPlacements
{
    private const BuiltInParameter TitleOnSheetParameter = BuiltInParameter.VIEW_DESCRIPTION;

    /// <summary>View id -> the sheets that carry a viewport of it (a legend can be on several).</summary>
    public static Dictionary<long, List<SheetRef>> Build(Document doc)
    {
        var map = new Dictionary<long, List<SheetRef>>();

        foreach (var viewport in new FilteredElementCollector(doc).OfClass(typeof(Viewport)).Cast<Viewport>())
        {
            if (doc.GetElement(viewport.SheetId) is not ViewSheet sheet) continue;

            var viewId = viewport.ViewId.GetIdValue();
            if (!map.TryGetValue(viewId, out var sheets))
                map[viewId] = sheets = [];

            sheets.Add(new SheetRef(sheet.SheetNumber, sheet.Name));
        }

        return map;
    }

    public static string TitleOnSheet(View view) =>
        view.get_Parameter(TitleOnSheetParameter)?.AsString() ?? string.Empty;

    public static bool CanWriteTitle(View view)
    {
        var parameter = view.get_Parameter(TitleOnSheetParameter);
        return parameter is not null && !parameter.IsReadOnly;
    }

    /// <summary>Must run inside a transaction.</summary>
    public static bool TrySetTitle(View view, string value)
    {
        var parameter = view.get_Parameter(TitleOnSheetParameter);
        return parameter is { IsReadOnly: false } && parameter.Set(value ?? string.Empty);
    }
}
