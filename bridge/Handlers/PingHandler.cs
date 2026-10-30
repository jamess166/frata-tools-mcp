using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge.Handlers;

public static class PingHandler
{
    public static object Handle(UIApplication app, JObject args) => new
    {
        revitVersion = app.Application.VersionNumber,
        revitBuild   = app.Application.VersionBuild,
        port         = BridgeApp.Port,
        document     = app.ActiveUIDocument?.Document.Title,
        activeView   = app.ActiveUIDocument?.ActiveView?.Name,
    };
}
