using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Blackbox.Core;
using Blackbox.Core.Streaming;
using Key = Blackbox.Core.Streaming.Key;

namespace Blackbox.App.Streaming;

/// <summary>
/// Everything behind the Streaming page. It lives with the app, not the window, so the overlay, gifts and
/// shortcuts keep working while STXCORE is in the tray.
/// </summary>
public sealed class StreamService : IDisposable
{
    private const int FirstId = 2000;
    public StreamEngine Engine { get; }
    public OverlayServer Server { get; }
    public SocketConnector TikFinity { get; } = new();
    public SocketConnector Socket { get; } = new();

    private readonly List<(Key Key, Action Run)> _registered = [];
    private IntPtr _window;
    private string _keys = "", _connections = "";

    /// <summary>Shortcut names another program already owns.</summary>
    public List<string> Refused { get; } = [];

    public StreamService(string? file = null)
    {
        Engine = new StreamEngine(file);
        Server = new OverlayServer(Engine);
        Engine.Changed += () => Application.Current?.Dispatcher.BeginInvoke(RegisterKeys);
        UsedKeys.Extra = () => Keys().Select(k => ((object)k.Key, k.Key.Modifiers, k.Key.Code));
    }

    public void Attach(Window owner)
    {
        _window = new WindowInteropHelper(owner).EnsureHandle();
        HwndSource.FromHwnd(_window)!.AddHook((IntPtr _, int message, IntPtr id, IntPtr _, ref bool handled) =>
        {
            if (message != 0x0312) return IntPtr.Zero;
            var index = id.ToInt32() - FirstId;
            if (index < 0 || index >= _registered.Count) return IntPtr.Zero;
            _registered[index].Run();
            handled = true;
            return IntPtr.Zero;
        });
        RegisterKeys();
        if (Engine.Data.AutoStart || Engine.Profile.Counters.Count > 0) Server.Start();
        ApplyConnections();
    }

    /// <summary>All shortcuts that are switched on, whether or not the master switch is.</summary>
    private IEnumerable<(Key Key, string Name, Action Run)> Keys()
    {
        var data = Engine.Data;
        if (data.ToggleHotkeys.Code != 0)
            yield return (data.ToggleHotkeys, "Shortcuts on/off", () => Engine.Edit(d => d.Hotkeys = !d.Hotkeys));
        foreach (var counter in Engine.Profile.Counters.ToList())
        {
            var id = counter.Id;
            foreach (var (key, name, action) in new[] { (counter.Add, "add", "add"), (counter.Subtract, "subtract", "subtract"), (counter.Reset, "reset", "reset") })
                if (key.Code != 0)
                    yield return (key, $"{counter.Name} {name}", () => Engine.Apply(id, action, Engine.Profile.Counters.FirstOrDefault(c => c.Id == id)?.Step ?? 1, "shortcut"));
        }
    }

    public void RegisterKeys()
    {
        if (_window == IntPtr.Zero) return;
        var on = Engine.Data.Hotkeys;
        var wanted = Keys().Where(k => k.Key.Enabled && (on || ReferenceEquals(k.Key, Engine.Data.ToggleHotkeys))).ToList();
        var signature = string.Join(";", wanted.Select(k => $"{k.Name}:{k.Key.Modifiers}:{k.Key.Code}"));
        if (signature == _keys) return;
        _keys = signature;
        for (var i = 0; i < _registered.Count; i++) UnregisterHotKey(_window, FirstId + i);
        _registered.Clear();
        Refused.Clear();
        foreach (var (key, name, run) in wanted)
        {
            if (!RegisterHotKey(_window, FirstId + _registered.Count, key.Modifiers | 0x4000, key.Code)) { Refused.Add(name); continue; }
            _registered.Add((key, run));
        }
    }

    public void ApplyConnections()
    {
        var c = Engine.Data.Connections;
        var signature = JsonSerializer.Serialize(c);
        if (signature == _connections) return;
        _connections = signature;
        if (c.TikFinity) TikFinity.Start(c.TikFinityUrl, json =>
        {
            if (StreamEngine.FromTikFinity(json) is { } gift) Engine.Receive(gift);
        });
        else TikFinity.Stop();
        if (c.Socket) Socket.Start(c.SocketUrl, json =>
        {
            // chatter that is not a gift or a command is expected on a feed, so it is not reported
            using var document = JsonDocument.Parse(json);
            var command = StreamEngine.Read(document.RootElement, "counter").Length > 0;
            if (command || StreamEngine.FromMapping("WebSocket", document.RootElement, c.SocketMapping) != null) Engine.Incoming("WebSocket", json, c.SocketMapping);
        });
        else Socket.Stop();
    }

    public void Dispose()
    {
        for (var i = 0; i < _registered.Count && _window != IntPtr.Zero; i++) UnregisterHotKey(_window, FirstId + i);
        TikFinity.Dispose();
        Socket.Dispose();
        Server.Dispose();
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
}
