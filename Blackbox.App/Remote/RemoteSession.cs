using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Blackbox.App.Studio;
using Blackbox.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Blackbox.App;

/// <summary>What a session needs to know about the running app.</summary>
internal sealed record RemoteHost(Func<HardwareSample> Sample, Func<double?> Fps, Func<string?> Game, Func<Blackbox.Core.Controllers.IVirtualPad?> Pad);

/// <summary>
/// One phone connected straight to this PC. A small notice stays on top of the screen for as long as it lasts, and holds
/// the engine that carries the connection (WebRTC, encrypted end to end). The page inside it only passes messages:
/// every decision is made here, and nothing is answered before the PIN.
/// </summary>
internal sealed partial class RemoteSession : IDisposable
{
    private const string Site = "stxcore.remote";
    private const long MostBytes = 300L * 1024 * 1024;

    [DllImport("user32.dll")] private static extern bool LockWorkStation();

    private readonly RemoteAccess _access;
    private readonly RemoteHost _host;
    private readonly DispatcherTimer _stats = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _patience = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly TaskCompletionSource<string> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TextBlock _words = Ui.Label("A phone is connecting...", 12);
    private Window? _window;
    private WebView2? _web;
    private SharingBanner? _banner;
    private CancellationTokenSource? _download;
    private bool _open, _ended;

    public event Action? Ended;

    public RemoteSession(RemoteAccess access, RemoteHost host)
    {
        (_access, _host) = (access, host);
        _stats.Tick += (_, _) => SendStats();
        // nobody typed the PIN: don't sit there waiting
        _patience.Tick += (_, _) => { if (!_open) Dispose(); };
    }

    /// <returns>This PC's half of the introduction, to hand back to the phone.</returns>
    public async Task<string> Start(string offer)
    {
        _web = new WebView2 { Width = 1, Height = 1 };
        var stop = Ui.Button("Disconnect", Dispose, false, 28);
        stop.Margin = new Thickness(12, 0, 0, 0);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 8, 8, 8) };
        _words.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(_web);
        row.Children.Add(_words);
        row.Children.Add(stop);
        _window = new Window
        {
            Title = "STXCORE remote access", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Topmost = true,
            ShowInTaskbar = false, ShowActivated = false, SizeToContent = SizeToContent.WidthAndHeight,
            Background = Ui.Brush("#241C52"), Content = row,
        };
        _window.Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            (_window.Left, _window.Top) = (area.Right - _window.ActualWidth - 16, area.Top + 16);
        };
        _window.Closed += (_, _) => Dispose();
        _window.Show();
        _patience.Start();

        var screens = System.Windows.Forms.Screen.AllScreens;
        var main = Array.IndexOf(screens, Shown) + 1;
        var arguments = (screens.Length < 2 ? "--use-fake-ui-for-media-stream" : "--auto-select-desktop-capture-source=\"Screen " + main + "\"")
            + " --disable-features=AllowWgcScreenCapturer,AllowWgcDesktopCapturer,CalculateNativeWinOcclusion"
            + " --disable-background-timer-throttling --disable-renderer-backgrounding --disable-backgrounding-occluded-windows";
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BLACKBOX", "RemoteWindow");
        var environment = await CoreWebView2Environment.CreateAsync(null, data, new CoreWebView2EnvironmentOptions(arguments));
        await _web.EnsureCoreWebView2Async(environment);
        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        // the page is handed over from memory: nothing on disk to be missing, locked or altered
        core.AddWebResourceRequestedFilter("https://" + Site + "/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) => e.Response = environment.CreateWebResourceResponse(
            new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Page)), 200, "OK", "Content-Type: text/html; charset=utf-8");
        core.NavigationStarting += (_, e) => e.Cancel = !e.Uri.StartsWith("https://" + Site + "/", StringComparison.Ordinal);
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.WebMessageReceived += (_, e) =>
        {
            var said = e.TryGetWebMessageAsString();
            if (said != null) _window?.Dispatcher.BeginInvoke(() => Heard(said));
        };
        _banner = new SharingBanner((int)core.BrowserProcessId, Site);

        var loaded = new TaskCompletionSource();
        core.NavigationCompleted += (_, _) => loaded.TrySetResult();
        core.Navigate("https://" + Site + "/index.html");
        await loaded.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await core.ExecuteScriptAsync("answer(" + JsonSerializer.Serialize(offer) + ")");
        return await _answer.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    private void Send(object message) => _web?.CoreWebView2?.PostWebMessageAsString(JsonSerializer.Serialize(message));
    private Task<string> Run(string script) => _web?.CoreWebView2 is { } core ? core.ExecuteScriptAsync(script) : Task.FromResult("0");

    private async void Heard(string said)
    {
        try
        {
            if (said.StartsWith("answer:", StringComparison.Ordinal)) { _answer.TrySetResult(said[7..]); return; }
            if (said == "closed") { Dispose(); return; }
            if (!said.StartsWith("phone:", StringComparison.Ordinal) || said.Length > 30_000) return;
            using var message = JsonDocument.Parse(said.AsMemory(6));
            var root = message.RootElement;
            var kind = Text(root, "t");

            if (!_access.Enabled) { Dispose(); return; }
            if (kind == "pin") { Pin(Text(root, "pin")); return; }
            if (!_open) return; // nothing else before the PIN

            switch (kind)
            {
                case "stats": _stats.Start(); SendStats(); break;
                case "power": Power(Text(root, "what")); break;
                case "roots": Send(new { t = "list", path = "", items = _access.Folders.Where(Directory.Exists).Select(f => new { name = f, path = f, dir = true, size = 0L }) }); break;
                case "list": List(Text(root, "path")); break;
                case "get": await Download(Text(root, "path")); break;
                case "cancel": _download?.Cancel(); break;
                case "screen": await Screen(root.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.True); break;
                case "input": Input(root); break;
                default: await More(kind, root); break;
            }
        }
        catch (Exception e)
        {
            Log.Warn("Remote: " + e.Message);
            Send(new { t = "error", text = "The PC could not do that." });
        }
    }

    private static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static double Number(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    private void Pin(string pin)
    {
        _open = _access.Check(pin, DateTime.UtcNow);
        var locked = DateTime.UtcNow < _access.LockedUntil;
        Send(new { t = "pin", ok = _open, locked });
        if (locked) { Toast.Show("Remote access locked", "Too many wrong PINs from a phone. It opens again in 15 minutes."); return; }
        if (!_open) return;
        _words.Text = "Your phone is connected to this PC";
        Toast.Show("Phone connected", "Remote access is on until you press Disconnect.");
        SendInfo();
    }

    private void SendStats()
    {
        var s = _host.Sample();
        Send(new { t = "stats", cpu = s.Cpu, ram = s.RamUsedGb, ramTotal = s.RamTotalGb, gpu = s.Gpu, temp = s.GpuTemp, vram = s.VramUsedGb, gpuName = s.GpuName, fps = _host.Fps(), game = _host.Game() });
    }

    private void Power(string what)
    {
        switch (what)
        {
            case "shutdown": Shutdown("/s", "/t", "20"); break;
            case "restart": Shutdown("/r", "/t", "20"); break;
            case "cancel": Shutdown("/a"); break;
            case "lock": LockWorkStation(); break;
            case "sleep": System.Windows.Forms.Application.SetSuspendState(System.Windows.Forms.PowerState.Suspend, false, false); break;
            default: return;
        }
        if (what is "shutdown" or "restart") Toast.Show("Your phone asked to " + (what == "restart" ? "restart" : "shut down"), "In 20 seconds. Cancel it from the phone.");
    }

    private static void Shutdown(params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe")) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in arguments) start.ArgumentList.Add(a);
        Process.Start(start);
    }

    private void List(string path)
    {
        if (_access.Allowed(path) is not { } folder || !Directory.Exists(folder)) { Send(new { t = "error", text = "That folder isn't shared." }); return; }
        var skip = new EnumerationOptions { AttributesToSkip = FileAttributes.Hidden | FileAttributes.System, IgnoreInaccessible = true };
        var items = new DirectoryInfo(folder).EnumerateFileSystemInfos("*", skip)
            .OrderByDescending(f => f is DirectoryInfo).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Take(400)
            .Select(f => new { name = f.Name, path = f.FullName, dir = f is DirectoryInfo, size = f is FileInfo file ? file.Length : 0L });
        Send(new { t = "list", path = folder, from = _access.Allowed(Path.GetDirectoryName(folder) ?? "") != null, items });
    }

    private async Task Download(string path)
    {
        _download?.Cancel();
        var stop = _download = new CancellationTokenSource();
        if (_access.Allowed(path) is not { } full || !File.Exists(full)) { Send(new { t = "error", text = "That file isn't shared." }); return; }
        await using var file = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        await SendStream(Path.GetFileName(full), file);
    }

    private async Task SendStream(string name, Stream file)
    {
        _download?.Cancel();
        var stop = _download = new CancellationTokenSource();
        if (file.Length > MostBytes) { Send(new { t = "error", text = "That file is too big for a phone download (300 MB at most)." }); return; }
        Send(new { t = "file", name, size = file.Length });
        var piece = new byte[32 * 1024];
        int read;
        while (!stop.IsCancellationRequested && !_ended && (read = await file.ReadAsync(piece)) > 0)
        {
            Send(new { t = "chunk", d = Convert.ToBase64String(piece, 0, read) });
            // don't pile it up faster than the line can carry it
            while (!_ended && !stop.IsCancellationRequested && long.TryParse(await Run("waiting()"), out var waiting) && waiting > 1_000_000) await Task.Delay(40);
        }
        if (!stop.IsCancellationRequested) Send(new { t = "eof" });
    }

    private async Task Screen(bool on)
    {
        if (_web?.CoreWebView2 is not { } core) return;
        // the engine only captures a screen for something that looks like a press
        var press = JsonSerializer.Serialize(new { expression = on ? "share()" : "unshare()", userGesture = true, awaitPromise = true, returnByValue = true });
        var result = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", press);
        if (on && !result.Contains("\"value\":true")) Send(new { t = "error", text = "The screen can't be shown right now." });
        else if (_open) _words.Text = on ? "Your phone can see this screen" : "Your phone is connected to this PC";
    }

    private void Input(JsonElement e)
    {
        var held = e.TryGetProperty("mods", out var m) && m.ValueKind == JsonValueKind.Array
            ? m.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : [];
        // injected input inside a game is what anti-cheat looks for
        if (_host.Game() is { } game) { Send(new { t = "error", text = "Control is off while " + game + " is running." }); return; }
        var kind = Text(e, "k");
        // touchpad moves are relative; a tap on the picture says where
        if (kind == "by") { RemoteInput.MoveBy(Number(e, "x"), Number(e, "y")); return; }
        if (e.TryGetProperty("x", out _) && kind is "move" or "click" or "right" or "middle" or "double" or "down") RemoteInput.Move(Number(e, "x"), Number(e, "y"), Shown.Bounds);
        if (kind == "middle") RemoteInput.Middle();
        else if (kind == "double") { RemoteInput.Click(false); RemoteInput.Click(false); }
        else if (kind == "combo") { if (Text(e, "key") == "l" && held.Contains("win")) LockWorkStation(); else RemoteInput.Combo(held, Text(e, "key")); return; }
        if (kind == "click") RemoteInput.Click(false);
        else if (kind == "right") RemoteInput.Click(true);
        else if (kind == "down") RemoteInput.Hold(true);
        else if (kind == "up") RemoteInput.Hold(false);
        else if (kind == "scroll") RemoteInput.ScrollBy((int)Math.Clamp(-Number(e, "y"), -1200, 1200));
        else if (kind == "type") RemoteInput.Type(Text(e, "text"));
    }

    public void Dispose()
    {
        if (_ended) return;
        _ended = true;
        _download?.Cancel();
        _stats.Stop();
        _patience.Stop();
        RemoteInput.Hold(false);
        EndControls();
        _banner?.Dispose();
        var window = _window;
        _window = null;
        _web?.Dispose();
        _web = null;
        try { window?.Close(); } catch (InvalidOperationException) { } // already closing
        _answer.TrySetCanceled();
        Ended?.Invoke();
    }

    private const string Page = """
        <!doctype html><meta charset="utf-8"><script>
        const app = window.chrome.webview;
        let peer, channel, video, stream;
        const gathered = () => new Promise((done) => {
          if (peer.iceGatheringState === "complete") return done();
          peer.addEventListener("icegatheringstatechange", () => peer.iceGatheringState === "complete" && done());
          setTimeout(done, 3000);
        });
        async function answer(offer) {
          peer = new RTCPeerConnection({ iceServers: [{ urls: "stun:stun.cloudflare.com:3478" }, { urls: "stun:stun.l.google.com:19302" }] });
          peer.ondatachannel = (e) => {
            channel = e.channel;
            channel.onmessage = (m) => app.postMessage("phone:" + m.data);
            channel.onclose = () => app.postMessage("closed");
          };
          peer.onconnectionstatechange = () => { if (peer.connectionState === "failed" || peer.connectionState === "closed") app.postMessage("closed"); };
          await peer.setRemoteDescription({ type: "offer", sdp: offer });
          video = peer.getTransceivers()[0];
          if (video) video.direction = "sendonly";
          await peer.setLocalDescription(await peer.createAnswer());
          await gathered();
          app.postMessage("answer:" + peer.localDescription.sdp);
        }
        async function share() {
          try {
            unshare();
            stream = await navigator.mediaDevices.getDisplayMedia({ video: { frameRate: 30, width: { max: 1920 }, height: { max: 1080 } }, audio: false });
            await video.sender.replaceTrack(stream.getVideoTracks()[0]);
            return true;
          } catch (e) { return false; }
        }
        function unshare() {
          if (stream) stream.getTracks().forEach((t) => t.stop());
          stream = null;
          if (video) video.sender.replaceTrack(null);
          return true;
        }
        const waiting = () => (channel ? channel.bufferedAmount : 0);
        app.addEventListener("message", (e) => { if (channel && channel.readyState === "open") channel.send(e.data); });
        </script>
        """;
}
