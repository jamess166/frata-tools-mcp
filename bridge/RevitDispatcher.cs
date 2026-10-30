using System.Collections.Concurrent;
using Autodesk.Revit.UI;

namespace FrataToolsMcpBridge;

/// <summary>Runs delegates on Revit's main thread (the only thread allowed to touch the API) via an ExternalEvent.</summary>
public sealed class RevitDispatcher : IExternalEventHandler
{
    private readonly ConcurrentQueue<(Func<UIApplication, object> Work, TaskCompletionSource<object> Done)> _queue = new();
    private readonly ExternalEvent _event;

    public RevitDispatcher() => _event = ExternalEvent.Create(this);

    public Task<object> RunAsync(Func<UIApplication, object> work)
    {
        var done = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Enqueue((work, done));
        _event.Raise();
        return done.Task;
    }

    public void Execute(UIApplication app)
    {
        while (_queue.TryDequeue(out var item))
        {
            try { item.Done.SetResult(item.Work(app)); }
            catch (Exception ex) { item.Done.SetException(ex); }
        }
    }

    public string GetName() => "FrataToolsMcpBridge.Dispatcher";
}
