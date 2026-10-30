using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge.Handlers;

public static class SelectionHandlers
{
    /// <summary>revit.getSelection { limit?, include?: string[] } - the elements currently selected in Revit.</summary>
    public static object Get(UIApplication app, JObject args)
    {
        var uiDoc    = HandlerSupport.RequireUiDoc(app);
        var elements = HandlerSupport.ResolveElements(uiDoc.Document, uiDoc.Selection.GetElementIds());

        return HandlerSupport.DescribeMany(
            uiDoc.Document, elements, HandlerSupport.ReadLimit(args), HandlerSupport.ReadStrings(args, "include"));
    }

    /// <summary>revit.selectElements { ids: number[], zoom?: bool } - replaces the Revit selection.</summary>
    public static object Select(UIApplication app, JObject args)
    {
        var uiDoc = HandlerSupport.RequireUiDoc(app);
        var ids   = HandlerSupport.ReadIds(args);
        if (ids.Count == 0)
            throw new ArgumentException("'ids' must contain at least one element id.");

        uiDoc.Selection.SetElementIds(ids);
        if ((bool?)args["zoom"] == true)
            uiDoc.ShowElements(ids);

        return new { selected = ids.Count };
    }
}
