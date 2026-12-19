using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Blackbox.Core.Streaming;

/// <summary>
/// Serves the overlay to the streaming program and receives webhooks. It listens on this PC only, pushes changes
/// as server-sent events, and needs the secret in the address for anything that changes something.
/// </summary>
public sealed class OverlayServer : IDisposable
{
    private readonly StreamEngine _engine;
    private readonly ConcurrentDictionary<Guid, Channel<string>> _watchers = new();
    private HttpListener? _listener;
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>Lets the editor inside STXCORE save positions; new every time.</summary>
    public string EditToken { get; } = Ids.Secret();
    public bool Running => _listener?.IsListening == true;
    public string Problem { get; private set; } = "";
    public int Watchers => _watchers.Count;
    public int Port { get; private set; }
    public string OverlayUrl => $"http://127.0.0.1:{(Running ? Port : _engine.Data.Port)}/overlay";
    /// <summary>The same overlay from the STXCORE website, for programs that refuse a local address.</summary>
    public const string SiteOrigin = "https://stxcore-app.github.io";
    public string SecureUrl => $"{SiteOrigin}/overlay/?port={(Running ? Port : _engine.Data.Port)}";
    public string WebhookUrl => $"http://localhost:{(Running ? Port : _engine.Data.Port)}/hook/{_engine.Data.Connections.WebhookToken}";

    public OverlayServer(StreamEngine engine)
    {
        _engine = engine;
        engine.Changed += () => Send("state", State());
        engine.Completed += id => Send("done", JsonSerializer.Serialize(id));
    }

    public bool Start()
    {
        Stop();
        var port = _engine.Data.Port;
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Prefixes.Add($"http://127.0.0.1:{port}/"); // some programs refuse an address without dots
        try { listener.Start(); }
        catch (HttpListenerException e)
        {
            Problem = $"Port {port} is in use or blocked. Choose another port.";
            Log.Warn("Overlay server: " + e.Message);
            return false;
        }
        (_listener, Port, Problem) = (listener, port, "");
        _ = Accept(listener);
        return true;
    }

    public void Stop()
    {
        foreach (var watcher in _watchers.Values) watcher.Writer.TryComplete();
        _watchers.Clear();
        try { _listener?.Close(); }
        catch (ObjectDisposedException) { }
        _listener = null;
    }

    public void Dispose() => Stop();

    public string State()
    {
        return _engine.Under(() =>
        {
            var profile = _engine.Profile;
            var layout = _engine.Layout;
            return JsonSerializer.Serialize(new
            {
                counters = profile.Counters.ToList(),
                style = profile.Style,
                layout,
                media = layout.File.Length > 0 ? $"/bg?v={(uint)layout.File.GetHashCode()}" : "",
                video = Path.GetExtension(layout.File).ToLowerInvariant() is ".mp4" or ".webm"
            }, Web);
        });
    }

    private void Send(string name, string data)
    {
        foreach (var watcher in _watchers.Values) watcher.Writer.TryWrite($"event: {name}\ndata: {data}\n\n");
    }

    private async Task Accept(HttpListener listener)
    {
        while (listener.IsListening)
        {
            try { _ = Handle(await listener.GetContextAsync()); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
        }
    }

    private async Task Handle(HttpListenerContext context)
    {
        var (request, response) = (context.Request, context.Response);
        try
        {
            var path = request.Url!.AbsolutePath;
            response.Headers["Cache-Control"] = "no-store";
            response.Headers["X-Content-Type-Options"] = "nosniff";
            // Only our own website may read the overlay from a browser; other sites get no permission.
            if (path is "/events" or "/state" or "/bg" && request.Headers["Origin"] == SiteOrigin)
            {
                response.Headers["Access-Control-Allow-Origin"] = SiteOrigin;
                response.Headers["Access-Control-Allow-Private-Network"] = "true";
                if (request.HttpMethod == "OPTIONS") { response.StatusCode = 204; return; }
            }
            if (path is "/overlay" or "/") await Reply(response, 200, "text/html; charset=utf-8", Page());
            else if (path == "/state") await Reply(response, 200, "application/json", State());
            else if (path == "/events") await Watch(response);
            else if (path == "/bg") await Media(response);
            else if (path == "/layout" && request.HttpMethod == "POST") await SaveLayout(request, response);
            else if (path.StartsWith("/hook/")) await Hook(request, response, path["/hook/".Length..]);
            else await Reply(response, 404, "text/plain", "Not found");
        }
        catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException or InvalidOperationException) { }
        catch (Exception e) { Log.Warn("Overlay server: " + e.Message); }
        finally
        {
            try { response.Close(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { }
        }
    }

    private static string? _page;
    private static string Page()
    {
        if (_page != null) return _page;
        var assembly = typeof(OverlayServer).Assembly;
        using var stream = assembly.GetManifestResourceStream("overlay.html")!;
        return _page = new StreamReader(stream).ReadToEnd();
    }

    private static async Task Reply(HttpListenerResponse response, int status, string type, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        (response.StatusCode, response.ContentType, response.ContentLength64) = (status, type, bytes.Length);
        await response.OutputStream.WriteAsync(bytes);
    }

    private async Task Watch(HttpListenerResponse response)
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(32) { FullMode = BoundedChannelFullMode.DropOldest });
        _watchers[id] = channel;
        try
        {
            response.ContentType = "text/event-stream";
            response.SendChunked = true;
            var message = $"event: state\ndata: {State()}\n\n";
            while (true)
            {
                var bytes = Encoding.UTF8.GetBytes(message);
                await response.OutputStream.WriteAsync(bytes);
                await response.OutputStream.FlushAsync();
                using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                try { message = await channel.Reader.ReadAsync(wait.Token); }
                catch (OperationCanceledException) { message = ": alive\n\n"; }
                catch (ChannelClosedException) { return; }
            }
        }
        finally { _watchers.TryRemove(id, out _); }
    }

    private async Task Media(HttpListenerResponse response)
    {
        // only ever the one file chosen for the active layout
        var file = _engine.Layout.File;
        var type = Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp",
            ".mp4" => "video/mp4", ".webm" => "video/webm", _ => ""
        };
        if (type.Length == 0 || !File.Exists(file)) { await Reply(response, 404, "text/plain", "No background"); return; }
        await using var stream = File.OpenRead(file);
        (response.ContentType, response.ContentLength64) = (type, stream.Length);
        await stream.CopyToAsync(response.OutputStream);
    }

    private static async Task<string?> Body(HttpListenerRequest request)
    {
        const int most = 64 * 1024;
        var buffer = new byte[most + 1];
        var total = 0;
        int read;
        while (total < buffer.Length && (read = await request.InputStream.ReadAsync(buffer.AsMemory(total))) > 0) total += read;
        return total > most ? null : Encoding.UTF8.GetString(buffer, 0, total);
    }

    private async Task SaveLayout(HttpListenerRequest request, HttpListenerResponse response)
    {
        if (request.Headers["X-Edit"] != EditToken) { await Reply(response, 403, "text/plain", "Not allowed"); return; }
        if (await Body(request) is not { } body) { await Reply(response, 413, "text/plain", "Too large"); return; }
        try
        {
            var moved = JsonSerializer.Deserialize<Dictionary<string, Position>>(body, Web) ?? [];
            _engine.Edit(_ =>
            {
                var layout = _engine.Layout;
                foreach (var (id, p) in moved.Take(200))
                    layout.Positions[id] = new Position { X = Math.Clamp(p.X, 0, layout.Width), Y = Math.Clamp(p.Y, 0, layout.Height), Scale = Math.Clamp(p.Scale, 0.3, 4) };
                layout.Direction = "free";
            });
            await Reply(response, 200, "text/plain", "Saved");
        }
        catch (JsonException) { await Reply(response, 400, "text/plain", "Bad data"); }
    }

    private async Task Hook(HttpListenerRequest request, HttpListenerResponse response, string token)
    {
        var settings = _engine.Data.Connections;
        if (!settings.Webhook || token != settings.WebhookToken) { await Reply(response, 404, "text/plain", "Not found"); return; }
        if (!request.HttpMethod.Equals(settings.WebhookMethod, StringComparison.OrdinalIgnoreCase)) { await Reply(response, 405, "text/plain", "Wrong method"); return; }
        if (settings.HeaderName.Length > 0 && request.Headers[settings.HeaderName] != settings.HeaderValue)
        {
            _engine.Problem("A webhook call was refused: wrong or missing authentication header.");
            await Reply(response, 401, "text/plain", "Unauthorised");
            return;
        }
        string? body;
        if (request.HttpMethod == "GET")
            body = JsonSerializer.Serialize(request.QueryString.AllKeys.Where(k => k != null).ToDictionary(k => k!, k => request.QueryString[k] ?? ""));
        else body = await Body(request);
        if (body == null) { await Reply(response, 413, "text/plain", "Too large"); return; }
        var map = request.HttpMethod == "GET" ? new Mapping { TypePath = "", Gift = settings.WebhookMapping.Gift, Sender = settings.WebhookMapping.Sender, Count = settings.WebhookMapping.Count, Id = settings.WebhookMapping.Id } : settings.WebhookMapping;
        var (ok, message) = _engine.Incoming("Webhook", body, map);
        if (!ok) _engine.Problem("Webhook: " + message);
        await Reply(response, ok ? 200 : 400, "text/plain", message);
    }
}

/// <summary>Stays connected to a local event feed (TikFinity or another) and reconnects when it drops.</summary>
public sealed class SocketConnector : IDisposable
{
    private CancellationTokenSource? _stop;
    public string Status { get; private set; } = "Off";
    public event Action? Changed;

    public void Start(string url, Action<string> received)
    {
        Stop();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme is not ("ws" or "wss")) { Set("The address must start with ws:// or wss://"); return; }
        _stop = new CancellationTokenSource();
        _ = Run(address, received, _stop.Token);
    }

    public void Stop()
    {
        _stop?.Cancel();
        _stop = null;
        Set("Off");
    }

    private void Set(string status)
    {
        if (Status == status) return;
        Status = status;
        Changed?.Invoke();
    }

    private async Task Run(Uri address, Action<string> received, CancellationToken stop)
    {
        var buffer = new byte[16 * 1024];
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var socket = new System.Net.WebSockets.ClientWebSocket();
                Set("Connecting…");
                await socket.ConnectAsync(address, stop);
                Set("Connected");
                var message = new MemoryStream();
                while (socket.State == System.Net.WebSockets.WebSocketState.Open)
                {
                    var result = await socket.ReceiveAsync(buffer.AsMemory(), stop);
                    if (result.MessageType == System.Net.WebSockets.WebSocketMessageType.Close) break;
                    if (message.Length <= 1024 * 1024) message.Write(buffer, 0, result.Count);
                    if (!result.EndOfMessage) continue;
                    if (message.Length <= 1024 * 1024)
                    {
                        try { received(Encoding.UTF8.GetString(message.ToArray())); }
                        catch (Exception e) when (e is JsonException or InvalidOperationException) { Log.Warn("Unreadable event: " + e.Message); }
                    }
                    message.SetLength(0);
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e is System.Net.WebSockets.WebSocketException or HttpRequestException or IOException) { }
            if (stop.IsCancellationRequested) return;
            Set("Not reachable, trying again");
            try { await Task.Delay(TimeSpan.FromSeconds(5), stop); }
            catch (OperationCanceledException) { return; }
        }
    }

    public void Dispose() => Stop();
}
