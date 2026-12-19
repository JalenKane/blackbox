using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

/// <summary>The music shortcuts: pause, next, previous and the person's own volume levels.</summary>
public sealed class MusicKeys : IDisposable
{
    private const int PlayId = 700, NextId = 701, PreviousId = 702, PresetId = 710;
    private readonly AppSettings _settings;
    private readonly MusicOverlay _music;
    private IntPtr _window;
    private int _presets;

    public MusicKeys(AppSettings settings, MusicOverlay music) => (_settings, _music) = (settings, music);

    public void Attach(Window owner)
    {
        _window = new WindowInteropHelper(owner).EnsureHandle();
        HwndSource.FromHwnd(_window)!.AddHook((IntPtr _, int message, IntPtr id, IntPtr _, ref bool handled) =>
        {
            if (message != 0x0312) return IntPtr.Zero;
            var number = id.ToInt32();
            if (number == PlayId) _music.TogglePlay();
            else if (number == NextId) _music.SkipNext();
            else if (number == PreviousId) _music.SkipPrevious();
            else if (number >= PresetId && number - PresetId < _settings.VolumePresets.Count) _music.RampTo(_settings.VolumePresets[number - PresetId].Percent / 100f);
            else return IntPtr.Zero;
            handled = true;
            return IntPtr.Zero;
        });
        Register();
    }

    /// <summary>Call after any of these keys changes.</summary>
    /// <returns>False if another program owns one of them.</returns>
    public bool Register()
    {
        if (_window == IntPtr.Zero) return true;
        foreach (var id in new[] { PlayId, NextId, PreviousId }) UnregisterHotKey(_window, id);
        for (var i = 0; i < _presets; i++) UnregisterHotKey(_window, PresetId + i);
        _presets = _settings.VolumePresets.Count;
        var all = true;
        void Take(int id, uint modifiers, uint key)
        {
            if (key != 0 && !RegisterHotKey(_window, id, modifiers | 0x4000, key)) all = false;
        }
        Take(PlayId, _settings.PlayModifiers, _settings.PlayKey);
        Take(NextId, _settings.NextModifiers, _settings.NextKey);
        Take(PreviousId, _settings.PreviousModifiers, _settings.PreviousKey);
        for (var i = 0; i < _presets; i++) Take(PresetId + i, _settings.VolumePresets[i].Modifiers, _settings.VolumePresets[i].Key);
        return all;
    }

    public void Dispose()
    {
        if (_window == IntPtr.Zero) return;
        foreach (var id in new[] { PlayId, NextId, PreviousId }) UnregisterHotKey(_window, id);
        for (var i = 0; i < _presets; i++) UnregisterHotKey(_window, PresetId + i);
    }

    /// <summary>The settings card for these keys and the ramp.</summary>
    public UIElement Editor()
    {
        var list = new StackPanel();
        var note = Ui.Label("", 11, Ui.Accent);
        void Save()
        {
            _settings.Save();
            note.Text = Register() ? "" : "Another program already uses one of those keys, so it won't work here. Pick a different one.";
        }

        Button KeyButton(Func<(uint Modifiers, uint Key)> current, Action<uint, uint> set, object owner)
        {
            string Text() => current().Key == 0 ? "Set key" : Hotkeys.Name(current().Modifiers, current().Key);
            var listening = false;
            Button button = null!;
            button = Ui.Button(Text(), () =>
            {
                listening = true;
                button.Content = "Press keys… (Esc clears)";
                button.Focus();
            });
            button.Width = 180;
            button.LostKeyboardFocus += (_, _) => { if (listening) { listening = false; button.Content = Text(); } };
            button.PreviewKeyDown += (_, e) =>
            {
                if (!listening) return;
                e.Handled = true;
                var pressed = e.Key == Key.System ? e.SystemKey : e.Key;
                uint modifiers = 0, key = 0;
                if (pressed != Key.Escape)
                {
                    (modifiers, key) = ((uint)Keyboard.Modifiers, (uint)KeyInterop.VirtualKeyFromKey(pressed));
                    var problem = Shortcut.Problem(modifiers, key, "S") ?? (UsedKeys.Taken(_settings, modifiers, key, owner) ? "Something else in STXCORE already uses that key." : null);
                    if (problem != null) { note.Text = problem; return; } // keep listening
                }
                listening = false;
                set(modifiers, key);
                button.Content = Text();
                Save();
            };
            return button;
        }

        UIElement Row(string name, Button key)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            DockPanel.SetDock(key, Dock.Right);
            key.Margin = new Thickness(0);
            row.Children.Add(key);
            var label = Ui.Label(name);
            label.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(label);
            return row;
        }

        void Presets()
        {
            list.Children.Clear();
            foreach (var preset in _settings.VolumePresets.ToList())
            {
                var key = KeyButton(() => (preset.Modifiers, preset.Key), (m, k) => (preset.Modifiers, preset.Key) = (m, k), preset);
                var remove = Ui.Button("Remove", () => { _settings.VolumePresets.Remove(preset); Save(); Presets(); });
                var right = Ui.Row(key, remove);
                right.VerticalAlignment = VerticalAlignment.Bottom;
                var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
                DockPanel.SetDock(right, Dock.Right);
                row.Children.Add(right);
                var slider = (FrameworkElement)Ui.Slider("Set volume to", preset.Percent, 1, 100, v => { preset.Percent = (int)Math.Round(v); _settings.Save(); }, "0'%'", 1);
                slider.Margin = new Thickness(0, 0, 16, 0);
                row.Children.Add(slider);
                list.Children.Add(row);
            }
        }
        Presets();

        return Ui.Stack(Ui.Heading("Music keys"),
            Row("Play or pause", KeyButton(() => (_settings.PlayModifiers, _settings.PlayKey), (m, k) => (_settings.PlayModifiers, _settings.PlayKey) = (m, k), "play")),
            Row("Next song", KeyButton(() => (_settings.NextModifiers, _settings.NextKey), (m, k) => (_settings.NextModifiers, _settings.NextKey) = (m, k), "next")),
            Row("Previous song", KeyButton(() => (_settings.PreviousModifiers, _settings.PreviousKey), (m, k) => (_settings.PreviousModifiers, _settings.PreviousKey) = (m, k), "previous")),
            Ui.Heading("Volume keys"),
            Ui.Label("Each key moves the volume to the level you choose.", 11, Ui.Dim),
            list,
            Ui.Row(Ui.Button("+ Add volume key", () => { _settings.VolumePresets.Add(new VolumePreset()); Save(); Presets(); }, true)),
            Ui.Slider("Ramp time from 0% to 100% (0 jumps straight there)", _settings.VolumeRampSeconds, 0, 10, v => { _settings.VolumeRampSeconds = v; _settings.Save(); }, "0.0' s'", 0.5),
            note);
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
}
