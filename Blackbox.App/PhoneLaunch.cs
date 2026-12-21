using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

public partial class MainWindow
{
    private string _published = "";
    private int _coverTries;

    /// <summary>Tells the phone site which games it can offer, whenever that changes.</summary>
    private async Task PublishForPhone(List<Game> games)
    {
        if (_preview || !Account.SignedIn) return;
        var installed = games.Where(g => g.Install == InstallState.Installed).OrderBy(g => g.Title).ToList();
        var list = installed.Select(g => new PhoneGame(g.Key, g.Title)).ToList();
        var now = Account.Name + "|" + string.Join("|", installed.Select(g => g.Key + g.Artwork));
        if (now == _published) return;
        _published = now;
        try
        {
            var sent = await Account.PublishGames(list);
            var missing = false;
            foreach (var game in installed)
            {
                if (await Cover(game) is not { } jpeg) { missing = true; continue; }
                var version = Convert.ToHexString(SHA256.HashData(jpeg))[..12];
                if (sent.GetValueOrDefault(game.Key) != version) await Account.SendCover(game.Key, version, jpeg);
            }
            // a cover still downloading gets another go at a later scan
            if (missing && _coverTries++ < 3) _published = "";
        }
        catch (Exception e) { Log.Warn("Phone games: " + e.Message); _published = ""; }
    }

    /// <summary>The game's cover, or for an added game its program icon, shrunk for a phone.</summary>
    private static async Task<byte[]?> Cover(Game game)
    {
        try
        {
            BitmapSource? picture = null;
            if (await ArtCache.Fetch(game) is { } file)
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.UriSource = new Uri(file);
                image.DecodePixelWidth = 300;
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.EndInit();
                picture = image;
            }
            else if (game.Platform == Platform.Custom) picture = Card.ExeIcon(game.LaunchData) as BitmapSource;
            if (picture == null) return null;

            // JPEG has no see-through parts, so logos are laid on the app's dark background first
            var scale = Math.Min(1.0, 450.0 / picture.PixelHeight);
            var size = new Rect(0, 0, Math.Max(1, Math.Round(picture.PixelWidth * scale)), Math.Max(1, Math.Round(picture.PixelHeight * scale)));
            var visual = new DrawingVisual();
            using (var draw = visual.RenderOpen())
            {
                draw.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x17, 0x13, 0x2C)), null, size);
                draw.DrawImage(picture, size);
            }
            var flat = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
            flat.Render(visual);
            var encoder = new JpegBitmapEncoder { QualityLevel = 78 };
            encoder.Frames.Add(BitmapFrame.Create(flat));
            using var bytes = new MemoryStream();
            encoder.Save(bytes);
            return bytes.Length <= 58_000 ? bytes.ToArray() : null;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UriFormatException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>A game was tapped on the linked phone.</summary>
    private async Task StartFromPhone()
    {
        try
        {
            var key = await Account.PendingLaunch();
            if (key.Length == 0 || !_settings.PhoneLaunch) return;
            // only a game this PC already lists as installed
            if (_games.FirstOrDefault(g => g.Key == key && g.Install == InstallState.Installed) is not { } game) return;
            if (_runningKeys.Contains(game.Key)) return;
            Act(game, GameAction.Play);
            Toast.Show("Started from your phone", game.Title);
        }
        catch (Exception e) { Log.Warn("Phone start: " + e.Message); }
    }
}
