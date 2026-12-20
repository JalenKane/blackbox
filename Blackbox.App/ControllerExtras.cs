using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Blackbox.App.Studio;
using Blackbox.Core;
using Blackbox.Core.Controllers;

namespace Blackbox.App;

/// <summary>Controller shortcuts, profiles kept in the account and profiles sent between friends.</summary>
public partial class MainWindow
{
    private readonly ShortcutWatcher _watcher = new();
    private Calls? _calls;
    private readonly DispatcherTimer _padKeys = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private readonly DispatcherTimer _upload = new() { Interval = TimeSpan.FromSeconds(15) };

    private string ProfilesFile => System.IO.Path.Combine(AppPaths.Data, "controller.json");

    private void StartControllerExtras()
    {
        ApplyShortcuts();
        _padKeys.Tick += (_, _) =>
        {
            if (!_settings.PadShortcutsOn || _controllers.Engine.Devices.Count == 0) return;
            foreach (var action in _watcher.Update(_controllers.Engine.Devices[0].Read().Buttons, _settings.PadShortcutHold, _settings.PadShortcutButtons)) Run(action);
        };
        _padKeys.Start();

        if (!Account.SignedIn) return;
        _friends!.ProfileToSend = () => (_controllers.Session.Active ?? _controllers.Store.Default) is var p ? (p.Name, System.Text.Json.JsonSerializer.Serialize(p, ProfileStore.Json)) : default;
        _friends.ProfileReceived = Receive;
        _friends.Join = Join;
        _calls = new Calls(_friends);
        _friends.Call = name => _ = _calls.Call(name);
        _upload.Tick += async (_, _) => { _upload.Stop(); await Upload(); };
        _controllers.Store.Changed += () => { if (_settings.ProfileBackup && _settings.ProfilesSynced) { _upload.Stop(); _upload.Start(); } };
        _ = FirstSync();
    }

    private void ApplyShortcuts()
    {
        _controllers.Engine.ShortcutHold = _settings.PadShortcutsOn ? _settings.PadShortcutHold : Pad.None;
        _controllers.Engine.ShortcutButtons = PadShortcuts.Used(_settings.PadShortcutButtons) & ~_settings.PadShortcutHold;
    }

    private void Run(string action)
    {
        switch (action)
        {
            case "clip": _ = _captures.SaveClip(); break;
            case "shot": _captures.Screenshot(); break;
            case "record": if (_captures.Recording) _captures.Stop(); else _ = _captures.Start(manual: true); break;
            case "deadzone":
                _settings.DeadzoneOn = !_settings.DeadzoneOn;
                _settings.Save();
                _deadzone.Apply();
                break;
            case "overlays":
                OverlayState.Hidden = !OverlayState.Hidden;
                _music.ApplyHidden();
                _crosshair.Apply();
                _deadzone.Apply();
                break;
            case "profile":
                var all = _controllers.Store.Config.Profiles;
                var at = all.FindIndex(p => p.Id == _controllers.Session.Active?.Id);
                var next = all[(at + 1) % all.Count];
                Pick(next.Id);
                Toast.Show("Controller profile", next.Name);
                break;
        }
    }

    // ------------------------------------------------------------ profiles in the account

    /// <summary>Once per PC: offers what the account holds before anything here is allowed to replace it.</summary>
    private async Task FirstSync()
    {
        if (!_settings.ProfileBackup) return;
        if (_settings.ProfilesSynced) { await Upload(); return; }
        try
        {
            var saved = await Account.LoadProfiles();
            if (saved != null && Dialog.Ask("Bring back your controller profiles?",
                    "Your account has controller profiles saved from before. Use them on this PC? This replaces the ones here.", "Use saved ones", "Keep this PC's"))
            {
                Restore(saved);
                return;
            }
            _settings.ProfilesSynced = true;
            _settings.Save();
            await Upload();
        }
        catch (Exception e) { Log.Warn("Profile backup: " + e.Message); }
    }

    private async Task<bool> Upload()
    {
        try
        {
            if (!File.Exists(ProfilesFile)) _controllers.Store.Save();
            await Account.SaveProfiles(File.ReadAllText(ProfilesFile));
            return true;
        }
        catch (Exception e) { Log.Warn("Profile backup: " + e.Message); return false; }
    }

    private void Restore(string saved)
    {
        // only something that reads as profiles may replace the file
        var config = System.Text.Json.JsonSerializer.Deserialize<ControllerConfig>(saved, ProfileStore.Json);
        if (config == null || config.Profiles.Count == 0) throw new InvalidDataException("The saved profiles could not be read.");
        _settings.ProfilesSynced = true;
        _settings.Save();
        if (File.Exists(ProfilesFile)) File.Copy(ProfilesFile, ProfilesFile + ".before-restore", true);
        File.WriteAllText(ProfilesFile, saved);
        Restart();
    }

    // ------------------------------------------------------------ joining a friend

    /// <summary>Starts the game they are in, or shows where to get it. The invite itself is made inside the game.</summary>
    private void Join(string title)
    {
        var wanted = Game.Normalize(title);
        var mine = _games.FirstOrDefault(g => Game.Normalize(g.Title) == wanted);
        if (mine is { Install: not InstallState.NotInstalled })
        {
            if (_runningKeys.Contains(mine.Key)) Toast.Show("Friends", mine.Title + " is already open. Invite each other in the game.");
            else
            {
                Act(mine, GameAction.Play);
                Toast.Show("Friends", "Opening " + mine.Title + ". Invite each other in the game.");
            }
            return;
        }
        ShowFromTray();
        if (mine != null) { OpenFromStore(mine); return; }
        if (ExtraGames.All().Any(e => e.Platform == Platform.Epic && Game.Normalize(e.Title) == wanted))
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://store.epicgames.com/browse?q=" + Uri.EscapeDataString(title)) { UseShellExecute = true }); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Log.Warn("Opening the store: " + e.Message); }
            return;
        }
        ShowPage("Store");
        _store.Search(title);
    }

    // ------------------------------------------------------------ a profile from a friend

    private void Receive(string json)
    {
        var file = System.IO.Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, json);
            var profile = _controllers.Store.Import(file);
            _controllers.Save();
            _studio.Render();
            BuildQuickSwitch();
            Toast.Show("Profile added", profile.Name + " is in your controller profiles.");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Dialog.Info(e.Message, "Profile not added");
        }
        finally { File.Delete(file); }
    }

    // ------------------------------------------------------------ their settings, on Controller → Settings

    private UIElement ControllerExtraSettings()
    {
        var buttons = new[] { ("Off", Pad.None), ("Triangle", Pad.North), ("Circle", Pad.East), ("Cross", Pad.South), ("Square", Pad.West),
            ("D-pad up", Pad.Up), ("D-pad down", Pad.Down), ("D-pad left", Pad.Left), ("D-pad right", Pad.Right),
            ("L1", Pad.LB), ("R1", Pad.RB), ("Options", Pad.Start), ("Touchpad click", Pad.Touchpad) };
        void Changed() { _settings.Save(); ApplyShortcuts(); }

        var shortcuts = Ui.Stack(Ui.Heading("Controller shortcuts"),
            Ui.Label("Hold one button and press another. While you hold it, the game doesn't get the second press.", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 8)),
            Ui.Check("Use controller shortcuts", _settings.PadShortcutsOn, v => { _settings.PadShortcutsOn = v; Changed(); }),
            Ui.Setting("Hold", Ui.Combo(new[] { ("PS button", Pad.Guide), ("Create / Share", Pad.Back), ("Touchpad click", Pad.Touchpad), ("Mute button", Pad.Mute) },
                _settings.PadShortcutHold, v => { _settings.PadShortcutHold = v; Changed(); })));
        foreach (var (id, name, _) in PadShortcuts.Actions)
            shortcuts.Children.Add(Ui.Setting(name, Ui.Combo(buttons, PadShortcuts.Button(_settings.PadShortcutButtons, id),
                v => { _settings.PadShortcutButtons[id] = v; Changed(); })));

        var note = Ui.Label("", 12, Ui.Accent);
        var backup = Ui.Stack(Ui.Heading("Profiles in your account"),
            Ui.Label("Keeps a copy of your controller profiles with your STXCORE account, so a new or reset PC can have them back.", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 8)),
            Ui.Check("Back up my profiles automatically", _settings.ProfileBackup, v => { _settings.ProfileBackup = v; _settings.Save(); if (v) _ = FirstSync(); }),
            Ui.Row(
                Ui.Button("Back up now", async () =>
                {
                    note.Text = "Saving…";
                    var saved = await Upload();
                    if (saved) { _settings.ProfilesSynced = true; _settings.Save(); }
                    note.Text = saved ? "Saved to your account." : "Could not save. Check your internet.";
                }, true),
                Ui.Button("Bring back saved profiles", async () =>
                {
                    try
                    {
                        if (await Account.LoadProfiles() is not { } saved) { note.Text = "Nothing is saved yet."; return; }
                        if (Dialog.Ask("Replace the profiles on this PC?", "The saved ones take their place and STXCORE restarts.", "Replace", "Cancel", careful: true)) Restore(saved);
                    }
                    catch (Exception e) { Log.Warn("Profile backup: " + e.Message); note.Text = "Could not get them. Check your internet."; }
                })),
            note);

        return Account.SignedIn ? Ui.Stack(Ui.Card(shortcuts), Ui.Card(backup)) : Ui.Stack(Ui.Card(shortcuts));
    }
}
