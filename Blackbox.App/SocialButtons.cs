using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

public partial class MainWindow
{
    private const string TikTok = "https://www.tiktok.com/@stxtic.live";

    private const string TikTokNote = "M12.525.02c1.31-.02 2.61-.01 3.91-.02.08 1.53.63 3.09 1.75 4.17 1.12 1.11 2.7 1.62 4.24 1.79v4.03c-1.44-.05-2.89-.35-4.2-.97-.57-.26-1.1-.59-1.62-.93-.01 2.92.01 5.84-.02 8.75-.08 1.4-.54 2.79-1.35 3.94-1.31 1.92-3.58 3.17-5.91 3.21-1.43.08-2.86-.31-4.08-1.03-2.02-1.19-3.44-3.37-3.65-5.71-.02-.5-.03-1-.01-1.49.18-1.9 1.12-3.72 2.58-4.96 1.66-1.44 3.98-2.13 6.15-1.72.02 1.48-.04 2.96-.04 4.44-.99-.32-2.15-.23-3.02.37-.63.41-1.11 1.04-1.36 1.75-.21.51-.15 1.07-.14 1.61.24 1.64 1.82 3.02 3.5 2.87 1.12-.01 2.19-.66 2.77-1.61.19-.33.4-.67.41-1.06.1-1.79.06-3.57.07-5.36.01-4.03-.01-8.05.02-12.07z";

    private const string Discord = "https://discord.gg/ZEUbpUcFga";

    private const string DiscordFace = "M20.317 4.3698a19.7913 19.7913 0 00-4.8851-1.5152.0741.0741 0 00-.0785.0371c-.211.3753-.4447.8648-.6083 1.2495-1.8447-.2762-3.68-.2762-5.4868 0-.1636-.3933-.4058-.8742-.6177-1.2495a.077.077 0 00-.0785-.037 19.7363 19.7363 0 00-4.8852 1.515.0699.0699 0 00-.0321.0277C.5334 9.0458-.319 13.5799.0992 18.0578a.0824.0824 0 00.0312.0561c2.0528 1.5076 4.0413 2.4228 5.9929 3.0294a.0777.0777 0 00.0842-.0276c.4616-.6304.8731-1.2952 1.226-1.9942a.076.076 0 00-.0416-.1057c-.6528-.2476-1.2743-.5495-1.8722-.8923a.077.077 0 01-.0076-.1277c.1258-.0943.2517-.1923.3718-.2914a.0743.0743 0 01.0776-.0105c3.9278 1.7933 8.18 1.7933 12.0614 0a.0739.0739 0 01.0785.0095c.1202.099.246.1981.3728.2924a.077.077 0 01-.0066.1276 12.2986 12.2986 0 01-1.873.8914.0766.0766 0 00-.0407.1067c.3604.698.7719 1.3628 1.225 1.9932a.076.076 0 00.0842.0286c1.961-.6067 3.9495-1.5219 6.0023-3.0294a.077.077 0 00.0313-.0552c.5004-5.177-.8382-9.6739-3.5485-13.6604a.061.061 0 00-.0312-.0286zM8.02 15.3312c-1.1825 0-2.1569-1.0857-2.1569-2.419 0-1.3332.9555-2.4189 2.157-2.4189 1.2108 0 2.1757 1.0952 2.1568 2.419 0 1.3332-.9555 2.4189-2.1569 2.4189zm7.9748 0c-1.1825 0-2.1569-1.0857-2.1569-2.419 0-1.3332.9554-2.4189 2.1569-2.4189 1.2108 0 2.1757 1.0952 2.1568 2.419 0 1.3332-.946 2.4189-2.1568 2.4189Z";

    /// <summary>Round buttons in the top right corner for the owner's TikTok page and Discord server.</summary>
    private void AddSocialButtons()
    {
        var shape = Geometry.Parse(TikTokNote);
        var logo = new Canvas { Width = 24, Height = 24 };
        // the logo's own look: blue and red copies a little to each side of the white one
        foreach (var (colour, x, y) in new[] { ("#25F4EE", -1.0, -0.6), ("#FE2C55", 1.0, 0.8), ("#FFFFFF", 0.0, 0.0) })
        {
            var note = new Path { Data = shape, Fill = Ui.Brush(colour) };
            Canvas.SetLeft(note, x);
            Canvas.SetTop(note, y);
            logo.Children.Add(note);
        }

        Corner(logo, TikTok, "Follow @stxtic.live on TikTok", "Open TikTok page", 20);
        var face = new Canvas { Width = 24, Height = 24 };
        face.Children.Add(new Path { Data = Geometry.Parse(DiscordFace), Fill = Ui.Brush("#8A94FF") });
        Corner(face, Discord, "Join the Discord server", "Open Discord server", 66);

        var star = new Canvas { Width = 24, Height = 24 };
        star.Children.Add(new Path { Data = Geometry.Parse("M12 2l3.1 6.6 7.1.9-5.2 4.9 1.4 7.1L12 17.9 5.6 21.5 7 14.4 1.8 9.5l7.1-.9z"), Fill = Ui.Brush("#FFC947") });
        Corner(star, OpenReviews, "Reviews: read them and leave yours", "Open reviews", 112);
    }

    /// <summary>The website's reviews page, already signed in so a review can be left.</summary>
    private async void OpenReviews()
    {
        var address = Account.Server + "/reviews";
        try { if (Account.SignedIn) address = await Account.ReviewsLink(); }
        catch (Exception e) when (e is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { Log.Warn("Reviews: " + e.Message); }
        Browse(address, "Reviews");
    }

    private static void Browse(string address, string name)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Log.Warn(name + ": " + e.Message); }
    }

    private void Corner(Canvas logo, string address, string tip, string name, double fromRight) =>
        Corner(logo, () => Browse(address, name), tip, name, fromRight);

    /// <param name="fromRight">How far the button sits from the right edge.</param>
    private void Corner(Canvas logo, Action open, string tip, string name, double fromRight)
    {
        var button = Ui.Button("", open);
        button.Content = new Viewbox { Width = 19, Height = 19, Margin = new Thickness(-16, 0, -16, 0), Child = logo };
        button.Width = button.Height = button.MinWidth = 38;
        button.Padding = new Thickness(0);
        button.Margin = new Thickness(0, 20, fromRight, 0);
        button.HorizontalAlignment = HorizontalAlignment.Right;
        button.VerticalAlignment = VerticalAlignment.Top;
        button.ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetName(button, name);
        Grid.SetColumn(button, 1);
        Panel.SetZIndex(button, 10); // under the tour and the update screen
        Root.Children.Add(button);
    }
}
