using System.IO;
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
                });
            };
            core.Navigate(address);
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
