using System.Net.WebSockets;
using System.Text;

namespace Blackbox.Core;

/// <summary>
/// The open line to the service: it says when something has changed, so the app need not keep asking.
/// It reconnects by itself, more slowly each time while the service can't be reached.
/// </summary>
public sealed class Live : IDisposable
{
    private readonly Uri _address;
    private readonly Func<string?> _token;
    private readonly CancellationTokenSource _stop = new();

    /// <summary>"changed", "message" or "ring".</summary>
    public event Action<string>? Said;
    public event Action? ConnectedChanged;
    public bool Connected { get; private set; }

    public Live(Uri address, Func<string?> token) => (_address, _token) = (address, token);

    public static Uri AddressOf(string server) => new(server.Replace("https://", "wss://").Replace("http://", "ws://") + "/live");

    public void Start() => _ = Task.Run(Run);

    private async Task Run()
    {
        var wait = TimeSpan.FromSeconds(5);
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                if (_token() is { } token)
                {
                    using var socket = new ClientWebSocket();
                    socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    limit.CancelAfter(TimeSpan.FromSeconds(20));
                    await socket.ConnectAsync(_address, limit.Token);
                    Set(true);
                    wait = TimeSpan.FromSeconds(5);
                    await Listen(socket);
                }
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or System.Net.Http.HttpRequestException or IOException)
            {
                if (_stop.IsCancellationRequested) break;
                Log.Warn("Live connection: " + e.Message);
            }
            Set(false);
            try { await Task.Delay(wait, _stop.Token); }
            catch (OperationCanceledException) { break; }
            wait = TimeSpan.FromSeconds(Math.Min(wait.TotalSeconds * 2, 300));
        }
    }

    private async Task Listen(ClientWebSocket socket)
    {
        using var over = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var pings = Ping(socket, over.Token);
        var buffer = new byte[256];
        var heard = new StringBuilder();
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                // an answer to every ping, so silence this long means the line is dead
                using var silence = CancellationTokenSource.CreateLinkedTokenSource(over.Token);
                silence.CancelAfter(TimeSpan.FromMinutes(5));
                var got = await socket.ReceiveAsync(buffer.AsMemory(), silence.Token);
                if (got.MessageType == WebSocketMessageType.Close) return;
                heard.Append(Encoding.UTF8.GetString(buffer, 0, got.Count));
                if (!got.EndOfMessage) continue;
                var word = heard.ToString();
                heard.Clear();
                if (word != "pong") Said?.Invoke(word);
            }
        }
        finally
        {
            over.Cancel();
            await pings;
        }
    }

    private static async Task Ping(ClientWebSocket socket, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMinutes(2), stop);
                await socket.SendAsync("ping"u8.ToArray(), WebSocketMessageType.Text, true, stop);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
    }

    private void Set(bool connected)
    {
        if (Connected == connected) return;
        Connected = connected;
        ConnectedChanged?.Invoke();
    }

    public void Dispose() => _stop.Cancel();
}
