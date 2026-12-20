using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

public partial class MainWindow
{
    private readonly SessionWatch _sessionWatch = new();
    private DispatcherTimer? _sessionTimer;
    private List<(string Key, string Title)> _nowRunning = [];
    private bool _notesBusy;

    /// <summary>Applies the running game's own settings and notices games that have closed.</summary>
    private void GameChanged(List<(string Key, string Title)> running)
    {
        _nowRunning = running;
        var setting = running.Select(r => _settings.GameSettings.GetValueOrDefault(r.Key)).FirstOrDefault(s => s != null);
        _crosshair.Override = setting == null || setting.Crosshair == GameSetting.KeepCrosshair ? null : setting.Crosshair;
        _crosshair.Apply();
        _display.UseForGame(Display.Presets.Where(p => p.Name == setting?.Display).Select(p => p.Colors).FirstOrDefault());
        CheckSessions();
        if (_sessionTimer != null) return;
        _sessionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _sessionTimer.Tick += (_, _) => CheckSessions();
        _sessionTimer.Start();
    }

    private void CheckSessions()
    {
        foreach (var ended in _sessionWatch.Update(_nowRunning, DateTime.Now))
        {
            // very short runs are launches that failed or were closed straight away
            if (!_settings.GameSummary || ended.Played < TimeSpan.FromMinutes(1) || _updateScreen != null) continue;
            var clips = Path.Combine(_captures.Folder, "Clips");
            var saved = Directory.Exists(clips)
                ? new DirectoryInfo(clips).GetFiles("*.mp4").Where(f => f.CreationTime >= ended.Started).OrderByDescending(f => f.CreationTime).ToList()
                : [];
            var message = $"You played for {StatsStore.Format((long)ended.Played.TotalSeconds)}.\n\n" +
                          (saved.Count == 0 ? "No clips saved this time."
                              : $"{saved.Count} clip{(saved.Count == 1 ? "" : "s")} saved:\n" + string.Join("\n", saved.Take(5).Select(f => Path.GetFileNameWithoutExtension(f.Name))));
            Dispatcher.BeginInvoke(() =>
            {
                if (saved.Count == 0) { Dialog.Info(message, ended.Title); return; }
                if (!Dialog.Ask(ended.Title, message, "Open clips", "Close")) return;
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(clips) { UseShellExecute = true }); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Log.Warn("Opening clips: " + e.Message); }
            });
        }
    }

    /// <summary>After an update, says once what changed. If it can't be fetched it is tried again next time.</summary>
    private async Task ShowWhatsNew()
    {
        var current = Updater.Current.ToString(3);
        if (_preview || _notesBusy || _settings.SeenVersion == current || !IsVisible || _updateScreen != null || _tour != null) return;
        _notesBusy = true;
        try
        {
            var notes = await ReleaseNotes.Fetch(_settings.UpdateRepo, _settings.SeenVersion);
            _settings.SeenVersion = current;
            _settings.Save();
            if (notes.Count > 0 && _updateScreen == null)
                Dialog.Info(string.Join("\n\n", notes.Select(n => (notes.Count > 1 ? $"Version {n.Version.ToString(3)}\n" : "") + n.Notes)), $"What's new in {current}");
        }
        catch (Exception e) { Log.Warn("Release notes: " + e.Message); }
        _notesBusy = false;
    }

    /// <summary>The per-game choices on a game's Details page.</summary>
    private UIElement GameSettingsCard(Game game)
    {
        var current = _settings.GameSettings.GetValueOrDefault(game.Key) ?? new GameSetting();
        void Save()
        {
            if (current.Display.Length == 0 && current.Crosshair == GameSetting.KeepCrosshair) _settings.GameSettings.Remove(game.Key);
            else _settings.GameSettings[game.Key] = current;
            _settings.Save();
            GameChanged(_nowRunning);
        }
        var colours = Display.Presets.Select(p => (p.Name, p.Name)).Prepend(("Leave as I have it", "")).ToArray();
        var crosshairs = _settings.Crosshairs.Select((c, i) => ($"Crosshair {i + 1} ({c.Shape})", i))
            .Prepend(("No crosshair", GameSetting.NoCrosshair)).Prepend(("Leave as I have it", GameSetting.KeepCrosshair)).ToArray();
        return Studio.Ui.Card(Studio.Ui.Stack(
            Studio.Ui.Heading("While this game is running"),
            Studio.Ui.Setting("Display colours", Studio.Ui.Combo(colours, current.Display, v => { current.Display = v; Save(); })),
            Studio.Ui.Setting("Crosshair", Studio.Ui.Combo(crosshairs, current.Crosshair, v => { current.Crosshair = v; Save(); })),
            Studio.Ui.Label("The controller profile is chosen above. Everything goes back when the game closes.", 11, Studio.Ui.Dim)));
    }
}
