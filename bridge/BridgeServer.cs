using System.IO;
using System.Net;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FrataToolsMcpBridge;

/// <summary>Loopback-only HTTP endpoint: POST /rpc {"command": "...", "args": {...}} -> {"ok": bool, "result"|"error"}.</summary>
public sealed class BridgeServer
{
    private readonly HttpListener _listener = new();
    private readonly CommandRouter _router;

    public BridgeServer(int port, CommandRouter router)
    {
        _router = router;
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
    }

    public void Start()
    {
        _listener.Start();
        _ = Task.Run(AcceptLoop);
    }

    public void Stop()
    {
        if (_listener.IsListening) _listener.Stop();
        _listener.Close();
    }

    private async Task AcceptLoop()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { return; }
            _ = Task.Run(() => Handle(ctx));
        }
    }

    private async Task Handle(HttpListenerContext ctx)
    {
        object payload;
        try
        {
            if (ctx.Request.HttpMethod != "POST" || ctx.Request.Url.AbsolutePath != "/rpc")
                throw new InvalidOperationException("Use POST /rpc");

            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            var request = JObject.Parse(await reader.ReadToEndAsync());
            var command = (string)request["command"] ?? throw new ArgumentException("Missing 'command'");
            var args = request["args"] as JObject ?? new JObject();

            payload = new { ok = true, result = await _router.ExecuteAsync(command, args) };
        }
        catch (Exception ex)
        {
            payload = new { ok = false, error = ex.Message };
        }

        var bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(payload));
        ctx.Response.ContentType = "application/json";
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length);
        ctx.Response.Close();
    }
}
