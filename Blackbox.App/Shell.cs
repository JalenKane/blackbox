using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Blackbox.App.Studio;
using Forms = System.Windows.Forms;

namespace Blackbox.App;

/// <summary>Notification-area icon used while the window is closed.</summary>
public sealed class Tray : IDisposable
{
    private readonly Forms.NotifyIcon _icon;

    public Tray(Action open, Action exit, Func<IEnumerable<(string Name, bool Active, Action Pick)>> profiles)
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Opening += (_, e) =>
        {
            menu.Items.Clear();
            menu.Items.Add("Open BLACKBOX", null, (_, _) => open());
            var sub = new Forms.ToolStripMenuItem("Controller profile");
            foreach (var (name, active, pick) in profiles())
                sub.DropDownItems.Add(new Forms.ToolStripMenuItem(name, null, (_, _) => pick()) { Checked = active });
            menu.Items.Add(sub);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Exit", null, (_, _) => exit());
            e.Cancel = false;
        };
        _icon = new Forms.NotifyIcon { Icon = DrawIcon(), Text = "BLACKBOX", Visible = true, ContextMenuStrip = menu };
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) open(); };
    }

    public void Tip(string message) => _icon.ShowBalloonTip(3000, "BLACKBOX", message, Forms.ToolTipIcon.None);

    private static System.Drawing.Icon DrawIcon()
    {
        using var bitmap = new System.Drawing.Bitmap(32, 32);
        using (var g = System.Drawing.Graphics.FromImage(bitmap))
        {
            using var back = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(124, 116, 255));
            using var inner = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(10, 12, 18));
            g.FillRectangle(back, 2, 2, 28, 28);
            g.FillRectangle(inner, 10, 10, 12, 12);
        }
        return System.Drawing.Icon.FromHandle(bitmap.GetHicon());
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}

/// <summary>
/// Click-through performance readout. It is an ordinary window, not injected into the game,
/// so it shows over windowed and borderless games but not exclusive fullscreen.
/// </summary>
public sealed class Overlay : Window
{
    private readonly TextBlock _text = new() { Foreground = Brushes.White, FontSize = 13, FontFamily = new FontFamily("Consolas") };

    public Overlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Content = new Border { Background = Ui.Brush("#C0090B11"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 6, 10, 6), Child = _text };
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x20 | 0x80 | 0x08000000); // click-through, tool window, no focus
        };
    }

    private Blackbox.Core.OverlayPosition _position;

    public void Set(string text, Blackbox.Core.OverlayPosition position)
    {
        _text.Text = text;
        _position = position;
        UpdateLayout();
        Move();
    }

    // The primary screen, including the taskbar area, since games cover it.
    private void Move() => (Left, Top) = Blackbox.Core.OverlayLayout.Place(
        _position, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight, ActualWidth, ActualHeight);

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        Move();
    }

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);
}
