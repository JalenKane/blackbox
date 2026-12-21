using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Blackbox.App.Studio;
using Blackbox.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Blackbox.App;

/// <summary>
/// The call screen inside STXCORE. It is the same page a browser would show, held in a WebView2 (which comes with Windows),
/// and it can be moved into a window of its own and back without dropping the call.
/// </summary>
public sealed class CallView : IDisposable
{
    // Screen share takes the main screen without asking (only our own page can be open here), without the yellow capture
    // border, and keeps sending at full speed while a game covers STXCORE.
    // The engine can share the main screen, or screen 1 with the PC's sound; with only one screen there is no choice to make.
    private string Arguments => "--autoplay-policy=no-user-gesture-required"
        + (ShareSound || System.Windows.Forms.Screen.AllScreens.Length < 2 ? " --use-fake-ui-for-media-stream" : " --auto-select-desktop-capture-source=\"Screen " + MainScreen + "\"")
        + " --disable-features=AllowWgcScreenCapturer,AllowWgcDesktopCapturer,CalculateNativeWinOcclusion"
        + " --webrtc-max-cpu-consumption-percentage=100 --disable-background-timer-throttling --disable-renderer-backgrounding --disable-backgrounding-occluded-windows";

    // the engine numbers screens from 1 in the order Windows lists them
    private static int MainScreen => Math.Max(0, Array.FindIndex(System.Windows.Forms.Screen.AllScreens, s => s.Primary)) + 1;

    /// <summary>Send the PC's sound with a shared screen, even if that means sharing screen 1 instead of the main one.</summary>
    public bool ShareSound { get; set; }

    private readonly ContentControl _home;
    private WebView2? _web;
    private Window? _popped;
    private SharingBanner? _banner;
    private readonly CallOverlay _overlay = new();

    /// <summary>Show who is in the call on top of the screen.</summary>
    public bool Overlay { get; set; } = true;

    /// <summary>A call has begun (true) or is gone (false), so the app can show or hide its Call page.</summary>
    public event Action<bool>? Shown;

    public CallView(ContentControl home) => _home = home;

    public bool Active => _web != null;

    /// <summary>Brings the popped-out window forward. False when the call is inside the app.</summary>
    public bool Front()
    {
        if (_popped == null) return false;
        _popped.WindowState = WindowState.Normal;
        _popped.Activate();
        return true;
    }

    /// <returns>False if this PC cannot show it here, so the caller should use a browser.</returns>
    public async Task<bool> Open(string address)
    {
        Close();
        var web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(11, 10, 18) };
        try
        {
            _web = web;
            _home.Content = web;
            Shown?.Invoke(true);
            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BLACKBOX", "CallWindow");
            var environment = await CoreWebView2Environment.CreateAsync(null, data, new CoreWebView2EnvironmentOptions(Arguments));
            await web.EnsureCoreWebView2Async(environment);
            var core = web.CoreWebView2;
            var ours = new Uri(Account.Server).GetLeftPart(UriPartial.Authority) + "/";
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            // only our own page is ever shown here, and only it may use the mic and camera
            core.NavigationStarting += (_, e) => e.Cancel = !e.Uri.StartsWith(ours, StringComparison.OrdinalIgnoreCase);
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.PermissionRequested += (_, e) =>
            {
                var wanted = e.PermissionKind is CoreWebView2PermissionKind.Microphone or CoreWebView2PermissionKind.Camera;
                e.State = wanted && e.Uri.StartsWith(ours, StringComparison.OrdinalIgnoreCase) ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
            };
            // the page asks by message, never window.close(): the WPF control would close the whole app window for that
            core.WebMessageReceived += (_, e) =>
            {
                var asked = e.TryGetWebMessageAsString();
                // not from inside the view's own event: moving or closing takes the view apart
                web.Dispatcher.BeginInvoke(() =>
                {
                    if (web != _web) return;
                    if (asked == "popout") Toggle();
                    else if (asked == "close") Close();
                    else if (asked != null && asked.StartsWith("overlay:", StringComparison.Ordinal) && Overlay) _overlay.Show(asked[8..]);
                });
            };
            _banner = new SharingBanner((int)core.BrowserProcessId, new Uri(ours).Host);
            core.Navigate(address);
            UiSounds.Play("answer");
            return true;
        }
        catch (Exception e)
        {
            Log.Warn("Call view: " + e.Message);
            if (web == _web) Close();
            return false;
        }
    }

    private void Toggle()
    {
        if (_web == null) return;
        if (_popped != null) { _popped.Close(); return; } // closing the window puts the call back

        var window = new Window
        {
            Title = "STXCORE call", Width = 960, Height = 640, MinWidth = 380, MinHeight = 480,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = Ui.Brush("#0B0A12"),
        };
        Ui.DarkTitle(window);
        window.Closed += (_, _) =>
        {
            if (_popped != window) return;
            _popped = null;
            window.Content = null;
            if (_web == null) return;
            _home.Content = _web;
            Tell("docked");
        };
        _popped = window;
        _home.Content = Ui.Label("The call is in its own window.", 14, Ui.Dim, margin: new Thickness(30));
        window.Content = _web;
        window.Show();
        Tell("popped");
    }

    private void Tell(string message) => _web?.CoreWebView2?.PostWebMessageAsString(message);

    private void Close()
    {
        if (_web is not { } web) return;
        _web = null;
        UiSounds.Play("hangup");
        _banner?.Dispose();
        _banner = null;
        _overlay.Close();
        var window = _popped;
        _popped = null;
        if (window != null) { window.Content = null; window.Close(); }
        _home.Content = null;
        web.Dispose();
        Shown?.Invoke(false);
    }

    /// <summary>Hangs up properly before the app exits.</summary>
    public void Dispose()
    {
        Tell("end");
        // a moment for the page to tell the other side
        if (_web != null) System.Threading.Thread.Sleep(250);
        Close();
    }
}

/// <summary>
/// While a screen is shared the engine puts up a "... is sharing your screen" bar, and has no setting to stop it.
/// The call screen already shows that you are sharing, so the bar is hidden the moment it appears.
/// Only a window of our own engine whose title names our own site is touched.
/// </summary>
internal sealed class SharingBanner : IDisposable
{
    private delegate void WinEvent(IntPtr hook, uint what, IntPtr window, int item, int child, uint thread, uint time);

    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEvent call, int process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int how);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int most);

    private readonly WinEvent _seen; // held so it is not collected while Windows can still call it
    private readonly IntPtr _shown, _named;

    /// <summary>Must be made and disposed on the UI thread, which is where Windows calls back.</summary>
    public SharingBanner(int process, string site)
    {
        _seen = (_, _, window, item, _, _, _) =>
        {
            if (item != 0 || window == IntPtr.Zero) return; // the window itself, not something inside it
            var title = new StringBuilder(256);
            GetWindowText(window, title, title.Capacity);
            // the bar reads "<our address> is sharing your screen." in the PC's language; a plain address has no spaces
            var text = title.ToString();
            if (text.Contains(' ') && text.Contains(site, StringComparison.OrdinalIgnoreCase)) ShowWindow(window, 0);
        };
        _shown = SetWinEventHook(0x8002, 0x8002, IntPtr.Zero, _seen, process, 0, 0); // shown
        _named = SetWinEventHook(0x800C, 0x800C, IntPtr.Zero, _seen, process, 0, 0); // title set
    }

    public void Dispose()
    {
        UnhookWinEvent(_shown);
        UnhookWinEvent(_named);
    }
}
