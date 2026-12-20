using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

/// <summary>
/// Who is in the call, on top of the screen: each person's picture and name with nothing behind them, and a ring while they talk.
/// Clicks go through it, and it never takes the keyboard from a game.
/// </summary>
public sealed class CallOverlay
{
    private sealed record Person(string N, bool T, string P);

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private readonly Dictionary<string, ImageSource> _pictures = [];
    private readonly StackPanel _rows = new() { Margin = new Thickness(10) };
    private Window? _window;

    /// <param name="people">What the call page sends: [{n: name, t: talking, p: picture as base64}].</param>
    public void Show(string people)
    {
        List<Person> list;
        try { list = JsonSerializer.Deserialize<List<Person>>(people, Json) ?? []; }
        catch (JsonException) { return; }
        if (list.Count == 0 || OverlayState.Hidden) { Close(); return; }

        _rows.Children.Clear();
        foreach (var person in list) _rows.Children.Add(Row(person));
        if (_window != null) return;

        _window = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
            ShowActivated = false, Topmost = true, IsHitTestVisible = false, SizeToContent = SizeToContent.WidthAndHeight,
            Left = 8, Top = 8, Content = _rows,
        };
        _window.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(_window).Handle;
            SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x20 | 0x80 | 0x08000000); // click-through, tool window, no focus
        };
        _window.Show();
    }

    private UIElement Row(Person person)
    {
        const double size = 36;
        var face = new Grid { Width = size + 8, Height = size + 8 };
        face.Children.Add(Avatar.Circle(person.N, Picture(person), size, Brushes.Transparent));
        if (person.T) face.Children.Add(new Ellipse { Width = size + 6, Height = size + 6, Stroke = Ui.Good, StrokeThickness = 3 });
        var name = Ui.Label(person.N, 14, Brushes.White, bold: true, margin: new Thickness(6, 0, 0, 0));
        name.VerticalAlignment = VerticalAlignment.Center;
        // nothing is drawn behind, so a dark edge keeps the name readable over a bright game
        name.Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 4, ShadowDepth = 1, Opacity = 1 };
        return new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4), Children = { face, name } };
    }

    private ImageSource? Picture(Person person)
    {
        if (string.IsNullOrEmpty(person.P)) return null;
        if (_pictures.TryGetValue(person.P, out var have)) return have;
        try { return _pictures[person.P] = Avatar.Read(Convert.FromBase64String(person.P)); }
        catch (Exception e) when (e is FormatException or NotSupportedException or IOException) { return null; }
    }

    public void Close()
    {
        if (_window == null) return;
        _window.Content = null;
        _window.Close();
        _window = null;
        _pictures.Clear();
    }

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);
}
