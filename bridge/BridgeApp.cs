using Autodesk.Revit.UI;

namespace FrataToolsMcpBridge;

public class BridgeApp : IExternalApplication
{
    /// <summary>Revit 2026 => 47826, 2025 => 47825, ... so several Revit versions can run side by side.</summary>
    public const int BasePort = 47800;

    public static int Port { get; private set; }

    private BridgeServer _server;

    public Result OnStartup(UIControlledApplication application)
    {
        Port = BasePort + int.Parse(application.ControlledApplication.VersionNumber) % 100;

        // The ExternalEvent must be created on Revit's UI thread, i.e. here.
        var dispatcher = new RevitDispatcher();
        _server = new BridgeServer(Port, new CommandRouter(dispatcher));
        _server.Start();
        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication application)
    {
        _server?.Stop();
        return Result.Succeeded;
    }
}
