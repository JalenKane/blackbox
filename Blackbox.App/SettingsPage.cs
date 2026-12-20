using System.Windows;
using System.Windows.Controls;
using Blackbox.App.Studio;
using Blackbox.Core;
using Windows.Devices.Enumeration;

namespace Blackbox.App;

/// <summary>
/// Every setting in one place. The overlay, capture, display and friends tabs borrow the real pages, so each
/// setting exists only once and can never show two different answers.
/// </summary>
public sealed class SettingsPage : DockPanel
{
    private readonly AppSettings _settings;
    private readonly Dictionary<string, Func<UIElement>> _tabs = [];
    private readonly ContentControl _picker = new() { Focusable = false, Margin = new Thickness(26, 14, 8, 0) };
    private readonly ContentControl _slot = new() { Focusable = false };
    private Action? _giveBack;

    public SettingsPage(AppSettings settings, UIElement general, Func<UIElement> controller, Action controllerClosed,
        params (string Name, ContentControl Home)[] borrowed)
    {
        _settings = settings;
        _tabs["General"] = () => general;
        _tabs["Audio"] = Audio;
        _tabs["Controller"] = () => { _giveBack = controllerClosed; return controller(); };
        foreach (var (name, home) in borrowed)
            _tabs[name] = () =>
            {
                var page = (UIElement)home.Content;
                home.Content = null;
                _giveBack = () => home.Content = page;
                return page;
            };
        SetDock(_picker, Dock.Top);
        Children.Add(_picker);
        Children.Add(_slot);
        Show("General");
    }

    /// <summary>Puts a borrowed page back where it lives. Call before going anywhere else.</summary>
    public void Release()
    {
        _slot.Content = null;
        _giveBack?.Invoke();
        _giveBack = null;
    }

    public void Show(string tab)
    {
        Release();
        _picker.Content = Ui.Segments(_tabs.Keys, tab, Show);
        _slot.Content = _tabs[tab]();
    }

    private UIElement Audio()
    {
        var input = new ContentControl { Focusable = false };
        var output = new ContentControl { Focusable = false };
        _ = Fill(input, DeviceClass.AudioCapture, _settings.CallMic, v => _settings.CallMic = v);
        _ = Fill(output, DeviceClass.AudioRender, _settings.CallSpeaker, v => _settings.CallSpeaker = v);
        UIElement Level(string name, int value, int most, Action<int> set) =>
            Ui.Slider(name, value, 0, most, v => { set((int)Math.Round(v)); _settings.Save(); }, "0'%'", 1);

        var panel = Ui.Stack(Ui.Label("Audio", 22, bold: true),
            Ui.Card(Ui.Stack(Ui.Heading("Devices for calls"), Ui.Label("Input (microphone)", 12), input, Ui.Label("Output (speakers or headset)", 12), output)),
            Ui.Card(Ui.Stack(Ui.Heading("Your voice"),
                Level("Voice isolation", _settings.CallIsolation, 100, v => _settings.CallIsolation = v),
                Ui.Label("How hard background noise is turned down between your words. 0% switches it off.", 11, Ui.Dim),
                Level("Mic sensitivity", _settings.CallSensitivity, 100, v => _settings.CallSensitivity = v),
                Ui.Label("Raise it if quiet words get cut off.", 11, Ui.Dim))),
            Ui.Card(Ui.Stack(Ui.Heading("Other people"),
                Level("Voice volume", _settings.CallVolume, 200, v => _settings.CallVolume = v),
                Ui.Check("Send my PC's sound when I share my screen", _settings.CallShareSound, v => { _settings.CallShareSound = v; _settings.Save(); }),
                Ui.Label("With more than one screen, this may share your first screen instead of your main one.", 11, Ui.Dim),
                Ui.Check("Show who's in the call on top of the screen", _settings.CallOverlay, v => { _settings.CallOverlay = v; _settings.Save(); }))),
            Ui.Label("These apply to your next call. In a call you can change them, deafen and mute in the call window.", 11, Ui.Dim),
            Ui.Label("Friends", 22, bold: true, margin: new Thickness(0, 18, 0, 8)),
            Ui.Card(Ui.Stack(
                Ui.Check("Let my friends see what I'm playing", _settings.ShareGame, v => { _settings.ShareGame = v; _settings.Save(); }),
                Ui.Check("Pop up when a friend starts a game", _settings.FriendAlerts, v => { _settings.FriendAlerts = v; _settings.Save(); }))));
        return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(26, 18, 8, 12), Content = panel };
    }

    private async Task Fill(ContentControl spot, DeviceClass kind, string chosen, Action<string> set)
    {
        var names = new List<string>();
        try { names.AddRange((await DeviceInformation.FindAllAsync(kind)).Where(d => d.IsEnabled).Select(d => d.Name).Distinct()); }
        catch (Exception e) { Log.Warn("Audio devices: " + e.Message); }
        // a headset that is unplugged right now stays chosen
        if (chosen.Length > 0 && !names.Contains(chosen)) names.Add(chosen);
        var box = Ui.Combo(names.Select(n => (n, n)).Prepend(("Windows default", "")), chosen, v => { set(v); _settings.Save(); });
        box.MinWidth = 340;
        box.HorizontalAlignment = HorizontalAlignment.Left;
        spot.Content = box;
    }
}
