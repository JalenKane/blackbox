using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

public partial class MainWindow
{
    private string _published = "";

    /// <summary>Tells the phone site which games it can offer, whenever that changes.</summary>
    private async Task PublishForPhone(List<Game> games)
    {
        if (_preview || !Account.SignedIn) return;
        var list = games.Where(g => g.Install == InstallState.Installed).OrderBy(g => g.Title).Select(g => new PhoneGame(g.Key, g.Title)).ToList();
        var now = Account.Name + "|" + string.Join("|", list.Select(g => g.Key));
        if (now == _published) return;
        _published = now;
        try { await Account.PublishGames(list); }
        catch (Exception e) { Log.Warn("Phone games: " + e.Message); _published = ""; }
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
