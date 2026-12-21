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
            try { (Application.Current.MainWindow as MainWindow)?.EndRemote(); await Account.UnlinkPhones(); Clear(); await List(); }
            catch (Exception e) when (e is AccountProblem or System.Net.Http.HttpRequestException or TaskCanceledException) { linked.Text = "Could not unlink. Check your internet."; }
        }, false, 36);

        var panel = Ui.Stack(
            Ui.Card(Ui.Stack(Ui.Heading("Link your phone"),
                Ui.Label("Chat, call your friends and start games from your phone. Press the button, then point your phone's camera at the code.", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 12)),
                Ui.Row(show), code, countdown,
                Ui.Label("On iPhone, open the site, add it to your home screen, and type the code there.", 11, Ui.Dim))),
            Ui.Card(Ui.Stack(Ui.Heading("Your phones"), linked,
                Ui.Check("Let my phone start games on this PC", settings.PhoneLaunch, v => { settings.PhoneLaunch = v; settings.Save(); }),
                Ui.Row(unlink))),
            RemoteCard());
        panel.Unloaded += (_, _) => Clear(); // leaving the tab forgets the code
        panel.Loaded += (_, _) => _ = List();
        return panel;
    }

    private static UIElement RemoteCard()
    {
        var access = RemoteAccess.Load();
        var state = Ui.Label("", 12, Ui.Dim, margin: new Thickness(0, 6, 0, 10));
        var folders = new StackPanel();
        var pin = new PasswordBox { MaxLength = 12, Width = 200, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 10, 0),
            Background = Ui.Brush("#161228"), Foreground = System.Windows.Media.Brushes.White, BorderBrush = Ui.Brush("#3A3260"), CaretBrush = System.Windows.Media.Brushes.White };

        void Say() => state.Text = access.Pin.Length == 0 ? "Choose a PIN of 6 to 12 digits, then turn it on."
            : access.Enabled ? "On. Your linked phone can connect with the PIN." : "Off. Nothing can connect.";

        System.Windows.Controls.Primitives.ToggleButton? on = null;
        var box = Ui.Check("Allow remote access to this PC", access.Enabled, v =>
        {
            access.Enabled = v && access.Pin.Length > 0;
            access.Save();
            // without a PIN the switch goes straight back off
            if (v && !access.Enabled && on != null) on.IsChecked = false;
            if (!access.Enabled) (Application.Current.MainWindow as MainWindow)?.EndRemote();
            Say();
        });
        on = box;
        var set = Ui.Button("Set PIN", () =>
        {
            if (!RemoteAccess.GoodPin(pin.Password)) { state.Text = "The PIN needs 6 to 12 digits."; return; }
            access.SetPin(pin.Password);
            access.Save();
            pin.Clear();
            (Application.Current.MainWindow as MainWindow)?.EndRemote();
            state.Text = "PIN saved. Turn on the switch above to allow connections.";
        }, true, 36);

        void Folders()
        {
            folders.Children.Clear();
            foreach (var folder in access.Folders.ToList())
            {
                var remove = Ui.Button("Remove", () => { access.Folders.Remove(folder); access.Save(); Folders(); }, false, 28);
                remove.Margin = new Thickness(10, 0, 0, 0);
                var name = Ui.Label(folder, 12);
                name.VerticalAlignment = VerticalAlignment.Center;
                folders.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6), Children = { name, remove } });
            }
            if (access.Folders.Count == 0) folders.Children.Add(Ui.Label("None. Your phone sees no files.", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 6)));
        }
        var add = Ui.Button("Share a folder...", () =>
        {
            var pick = new Microsoft.Win32.OpenFolderDialog { Title = "Folder your phone may look in" };
            if (pick.ShowDialog() != true || access.Folders.Contains(pick.FolderName, StringComparer.OrdinalIgnoreCase)) return;
            access.Folders.Add(pick.FolderName);
            access.Save();
            Folders();
        }, false, 36);

        // what another device on the home network needs in order to switch this PC on
        var cards = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Ethernet && n.GetPhysicalAddress().GetAddressBytes().Length == 6
                && !n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) && !n.Description.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase))
            .Select(n => n.Name + ": " + string.Join(":", n.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")))).ToList();

        Say();
        Folders();
        return Ui.Stack(
            Ui.Card(Ui.Stack(Ui.Heading("Remote access"),
                Ui.Label("From your phone: see this screen, use the mouse and keyboard, check stats, get files, and lock, sleep, restart or shut down. A notice stays on screen while a phone is connected.", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 10)),
                box, state, new StackPanel { Orientation = Orientation.Horizontal, Children = { pin, set } })),
            Ui.Card(Ui.Stack(Ui.Heading("Folders your phone may open"), folders, Ui.Row(add))),
            Ui.Card(Ui.Stack(Ui.Heading("Turning this PC on from away"),
                Ui.Label("STXCORE can't run while the PC is off, so your router or another device that stays on has to wake it.\n"
                    + "1. In the BIOS, turn on Wake-on-LAN (often under Power).\n2. Use a network cable.\n"
                    + "3. In your router's app, find Wake-on-LAN and add this address:\n"
                    + (cards.Count > 0 ? string.Join("\n", cards) : "No cabled network adapter found on this PC."), 12, Ui.Dim))));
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
