using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Blackbox.App.Studio;
using Blackbox.Core;
using QRCoder;

namespace Blackbox.App;

/// <summary>The Phone tab in Settings: a one-time QR code for this account, and what is linked.</summary>
internal static class PhonePanel
{
    public static UIElement Build(AppSettings settings)
    {
        var code = new ContentControl { Focusable = false };
        var linked = new TextBlock { Foreground = Ui.Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        var left = 0;
        var countdown = Ui.Label("", 12, Ui.Dim);

        async Task List()
        {
            try
            {
                var phones = await Account.Phones();
                linked.Text = phones.Count == 0 ? "No phone is linked." : "Linked: " + string.Join(", ",
                    phones.Select(p => $"{p.Label} ({DateTimeOffset.FromUnixTimeSeconds(p.Created).LocalDateTime:MMM d})"));
            }
            catch (Exception e) when (e is AccountProblem or System.Net.Http.HttpRequestException or TaskCanceledException) { linked.Text = "Could not reach the service."; }
        }

        void Clear()
        {
            clock.Stop();
            code.Content = null;
            countdown.Text = "";
        }

        clock.Tick += (_, _) =>
        {
            if (--left <= 0) { Clear(); countdown.Text = "That code ran out. Make a new one."; return; }
            countdown.Text = $"Works once, for {left} more seconds. Don't show it to anyone.";
            if (left % 5 == 0) _ = List();
        };

        var show = Ui.Button("Show QR code", async () =>
        {
            try
            {
                var made = await Account.NewPhoneCode();
                var letters = Ui.Label(made.Code, 26, bold: true, margin: new Thickness(0, 10, 0, 4));
                letters.FontFamily = new FontFamily("Consolas");
                code.Content = Ui.Stack(Picture(Account.PhoneLink(made.Code)), letters);
                left = made.Seconds;
                countdown.Text = $"Works once, for {left} more seconds. Don't show it to anyone.";
                clock.Start();
            }
            catch (Exception e) when (e is AccountProblem or System.Net.Http.HttpRequestException or TaskCanceledException)
            {
                countdown.Text = e is AccountProblem ? e.Message : "Could not reach the service.";
            }
        }, true, 36);
        var unlink = Ui.Button("Unlink all phones", async () =>
        {
            if (!Dialog.Ask("Unlink your phones?", "They are signed out straight away. You can link them again with a new code.", "Unlink", "Cancel")) return;
            try { await Account.UnlinkPhones(); Clear(); await List(); }
            catch (Exception e) when (e is AccountProblem or System.Net.Http.HttpRequestException or TaskCanceledException) { linked.Text = "Could not unlink. Check your internet."; }
        }, false, 36);

        var panel = Ui.Stack(
            Ui.Card(Ui.Stack(Ui.Heading("Link your phone"),
                Ui.Label("Chat, call your friends and start games from your phone. Press the button, then point your phone's camera at the code.", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 12)),
                Ui.Row(show), code, countdown,
                Ui.Label("On iPhone, open the site, add it to your home screen, and type the code there.", 11, Ui.Dim))),
            Ui.Card(Ui.Stack(Ui.Heading("Your phones"), linked,
                Ui.Check("Let my phone start games on this PC", settings.PhoneLaunch, v => { settings.PhoneLaunch = v; settings.Save(); }),
                Ui.Row(unlink))));
        panel.Unloaded += (_, _) => Clear(); // leaving the tab forgets the code
        panel.Loaded += (_, _) => _ = List();
        return panel;
    }

    private static FrameworkElement Picture(string text)
    {
        using var generator = new QRCodeGenerator();
        var squares = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M).ModuleMatrix;
        var shape = new GeometryGroup();
        for (var y = 0; y < squares.Count; y++)
            for (var x = 0; x < squares.Count; x++)
                if (squares[y][x]) shape.Children.Add(new RectangleGeometry(new Rect(x, y, 1.02, 1.02)));
        shape.Freeze();
        // the matrix brings its own quiet border; dark on white so every camera reads it
        var drawing = new Canvas { Width = squares.Count, Height = squares.Count, Background = Brushes.White, Children = { new Path { Data = shape, Fill = Brushes.Black } } };
        return new Border
        {
            Background = Brushes.White, CornerRadius = new CornerRadius(14), Padding = new Thickness(8), Margin = new Thickness(0, 12, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, Child = new Viewbox { Width = 230, Height = 230, Child = drawing },
        };
    }
}
