using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;

namespace Blackbox.Core;

/// <summary>
/// Frame timing without signing out: a copy of BLACKBOX runs with administrator approval, reads the frame
/// events and sends numbers back over a pipe. It accepts only process ids, and exits when BLACKBOX does.
/// </summary>
public sealed class ElevatedFrames : IDisposable
{
    private readonly NamedPipeServerStream _pipe;
    private StreamWriter? _writer;
    private volatile FrameStats? _latest;
    private volatile bool _connected;

    public bool Connected => _connected;
    public FrameStats? Latest => _latest;
    public string Problem { get; private set; } = "";

    private ElevatedFrames(string name) =>
        _pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

    /// <param name="launch">Starts the helper for a pipe name; tests run it in-process instead.</param>
    public static async Task<ElevatedFrames?> Start(Action<string>? launch = null)
    {
        var name = "BLACKBOX-fps-" + Guid.NewGuid().ToString("N");
        var client = new ElevatedFrames(name);
        try
        {
            if (launch != null) launch(name);
            else
            {
                var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
                psi.ArgumentList.Add("--fps-helper");
                psi.ArgumentList.Add(name);
                Process.Start(psi)?.Dispose();
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await client._pipe.WaitForConnectionAsync(timeout.Token);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or OperationCanceledException or IOException)
        {
            client.Dispose(); // the prompt was closed or the helper never arrived
            return null;
        }
        client._writer = new StreamWriter(client._pipe, leaveOpen: true) { AutoFlush = true };
        client._connected = true;
        _ = client.Receive();
        return client;
    }

    private async Task Receive()
    {
        try
        {
            using var reader = new StreamReader(_pipe, leaveOpen: true);
            while (await reader.ReadLineAsync() is { } line)
            {
                var message = JsonSerializer.Deserialize<Message>(line);
                _latest = message?.Frame;
                Problem = message?.Error ?? "";
            }
        }
        catch (Exception e) when (e is IOException or JsonException or ObjectDisposedException or InvalidOperationException) { }
        _connected = false;
        _latest = null;
    }

    public void Watch(IEnumerable<int> processIds)
    {
        try { if (_connected) _writer?.WriteLine(string.Join(',', processIds)); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { _connected = false; }
    }

    public void Dispose()
    {
        _connected = false;
        _pipe.Dispose();
    }

    private sealed record Message(FrameStats? Frame, string? Error);

    /// <summary>The helper's whole job. Returns when the pipe closes.</summary>
    public static async Task RunHelper(string name)
    {
        if (!name.StartsWith("BLACKBOX-fps-", StringComparison.Ordinal)) return;
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        using var monitor = new FrameMonitor();
        try
        {
            await pipe.ConnectAsync(10000);
            var error = monitor.Start() ? null : monitor.Problem;
            using var reader = new StreamReader(pipe, leaveOpen: true);
            using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            var incoming = reader.ReadLineAsync();
            while (pipe.IsConnected)
            {
                if (incoming.IsCompleted)
                {
                    if (await incoming is not { } line) break;
                    monitor.Watch(line.Split(',', StringSplitOptions.RemoveEmptyEntries)
                        .Select(x => int.TryParse(x, out var id) ? id : 0).Where(id => id > 0).Take(64));
                    incoming = reader.ReadLineAsync();
                }
                await writer.WriteLineAsync(JsonSerializer.Serialize(new Message(monitor.Read(), error)));
                await Task.WhenAny(incoming, Task.Delay(500));
            }
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { Log.Warn("Frame helper ended: " + e.Message); }
    }
}
