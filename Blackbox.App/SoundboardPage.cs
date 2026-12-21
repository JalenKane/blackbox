using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

/// <summary>Plays the board's sounds and listens for their keys, also while a game has the keyboard.</summary>
public sealed class SoundService : IDisposable
{
    private const int StopId = 900, FirstId = 901;
    private readonly AppSettings _settings;
    private readonly List<MediaPlayer> _playing = [];
    private IntPtr _window;
    private int _registered;

    public SoundService(AppSettings settings) => _settings = settings;

    public void Attach(Window owner)
    {
        _window = new WindowInteropHelper(owner).EnsureHandle();
        HwndSource.FromHwnd(_window)!.AddHook((IntPtr _, int message, IntPtr id, IntPtr _, ref bool handled) =>
        {
            if (message != 0x0312) return IntPtr.Zero;
            var number = id.ToInt32();
            if (number == StopId) StopAll();
            else if (number >= FirstId && number - FirstId < _settings.Sounds.Count) Play(_settings.Sounds[number - FirstId].File);
            else return IntPtr.Zero;
            handled = true;
            return IntPtr.Zero;
        });
        if (!SetStopKey(_settings.StopModifiers, _settings.StopKey)) Log.Warn("The stop-sounds shortcut is already used by another program.");
        Register();
    }

    /// <summary>Takes the new shortcut; if another program owns it, the previous one stays.</summary>
    public bool SetStopKey(uint modifiers, uint key)
    {
        if (_window == IntPtr.Zero) return true;
        UnregisterHotKey(_window, StopId);
        if (RegisterHotKey(_window, StopId, modifiers | 0x4000, key)) return true;
        RegisterHotKey(_window, StopId, _settings.StopModifiers | 0x4000, _settings.StopKey);
        return false;
    }

    /// <summary>Call after the board or a key changes.</summary>
    /// <returns>Names whose key another program already owns.</returns>
    public List<string> Register()
    {
        var refused = new List<string>();
        if (_window == IntPtr.Zero) return refused;
        for (var i = 0; i < _registered; i++) UnregisterHotKey(_window, FirstId + i);
        _registered = _settings.Sounds.Count;
        for (var i = 0; i < _registered; i++)
        {
            var sound = _settings.Sounds[i];
            if (sound.Key != 0 && !RegisterHotKey(_window, FirstId + i, sound.Modifiers | 0x4000, sound.Key)) refused.Add(sound.Name);
        }
        return refused;
    }

    public void Play(string file)
    {
        if (!File.Exists(file)) return;
        var player = new MediaPlayer { Volume = _settings.SoundVolume };
        player.MediaEnded += (_, _) => { player.Close(); _playing.Remove(player); };
        player.MediaFailed += (_, e) => { Log.Warn("Sound: " + e.ErrorException.Message); _playing.Remove(player); };
        _playing.Add(player);
        player.Open(new Uri(file));
        player.Play();
    }

    public void StopAll()
    {
        foreach (var player in _playing.ToList()) player.Close();
        _playing.Clear();
    }

    public void Dispose()
    {
        StopAll();
        if (_window == IntPtr.Zero) return;
        UnregisterHotKey(_window, StopId);
        for (var i = 0; i < _registered; i++) UnregisterHotKey(_window, FirstId + i);
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
}

public sealed class SoundboardPage : ScrollViewer
{
    private readonly AppSettings _settings;
    private readonly SoundService _sounds;
    private readonly StackPanel _board = new(), _found = new();
    private readonly TextBlock _note = Ui.Label("", 12, Ui.Accent);
    private readonly TextBox _search = new() { Height = 36, Width = 340, Padding = new Thickness(12, 0, 12, 0), VerticalContentAlignment = VerticalAlignment.Center };
    private int _asked;

    public SoundboardPage(AppSettings settings, SoundService sounds)
    {
        (_settings, _sounds) = (settings, sounds);
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Margin = new Thickness(26, 18, 8, 12);
        _search.KeyDown += (_, e) => { if (e.Key == Key.Enter) _ = Search(); };

        Content = Ui.Stack(Ui.Title("Soundboard", "Give a sound a key and press it any time, also in a game."),
            Ui.Card(Ui.Stack(Ui.Heading("Your sounds"), _board,
                Ui.Row(Ui.Button("Add a file from this PC", AddFile), Ui.Button("Stop all", sounds.StopAll)),
                Ui.Slider("Sound volume", settings.SoundVolume, 0, 1, v => { settings.SoundVolume = v; settings.Save(); }),
                _note,
                Hotkeys.Editor("Stop all sounds", "Press this at any time to silence the board.",
                    () => (settings.StopModifiers, settings.StopKey), (3, 0x23),
                    (m, k) => Shortcut.Problem(m, k) ?? (UsedKeys.Taken(settings, m, k, "stop") ? "Something else in STXCORE already uses that key." : null),
                    (m, k) =>
                    {
                        if (!sounds.SetStopKey(m, k)) return false;
                        (settings.StopModifiers, settings.StopKey) = (m, k);
                        settings.Save();
                        return true;
                    }),
                Ui.Label("Sounds play through your speakers. For friends in voice chat to hear them you need a virtual microphone program, which STXCORE doesn't install.", 11, Ui.Dim))),
            Ui.Card(Ui.Stack(Ui.Heading("Find sounds on MyInstants"),
                Ui.Row(Ui.Hinted(_search, "Search sounds…"), Ui.Button("Search", () => _ = Search(), true, 36)),
                Ui.Label("People upload these, so check you're happy to use one. Only the sounds you add are downloaded.", 11, Ui.Dim),
                _found)));
        Render();
        IsVisibleChanged += (_, _) => { if (IsVisible && _found.Children.Count == 0) _ = Search(); };
    }

    private void Save()
    {
        _settings.Save();
        var refused = _sounds.Register();
        _note.Text = refused.Count > 0 ? $"Another program already uses the key for: {string.Join(", ", refused)}." : "";
        Render();
    }

    private void Render()
    {
        _board.Children.Clear();
        if (_settings.Sounds.Count == 0) _board.Children.Add(Ui.Label("No sounds yet. Search below and press Add.", 12, Ui.Dim));
        foreach (var sound in _settings.Sounds.ToList())
            _board.Children.Add(Line(sound.Name,
                Ui.Button("▶ Play", () => _sounds.Play(sound.File), true),
                KeyButton(sound),
                Ui.Button("Remove", () => { _settings.Sounds.Remove(sound); Save(); })));
    }

    private static UIElement Line(string name, params FrameworkElement[] buttons)
    {
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        foreach (var button in buttons.Reverse())
        {
            SetDock(button);
            button.Margin = new Thickness(8, 0, 0, 0);
            button.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(button);
        }
        var label = Ui.Label(name, 13);
        label.TextWrapping = TextWrapping.NoWrap;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);
        return row;

        static void SetDock(FrameworkElement e) => DockPanel.SetDock(e, Dock.Right);
    }

    private Button KeyButton(SoundEntry sound)
    {
        string Text() => sound.Key == 0 ? "Set key" : Hotkeys.Name(sound.Modifiers, sound.Key);
        var listening = false;
        Button button = null!;
        button = Ui.Button(Text(), () =>
        {
            listening = true;
            button.Content = "Press keys… (Esc clears)";
            button.Focus();
        });
        button.MinWidth = 170;
        button.LostKeyboardFocus += (_, _) => { if (listening) { listening = false; button.Content = Text(); } };
        button.PreviewKeyDown += (_, e) =>
        {
            if (!listening) return;
            e.Handled = true;
            var pressed = e.Key == Key.System ? e.SystemKey : e.Key;
            if (pressed == Key.Escape) { listening = false; (sound.Modifiers, sound.Key) = (0, 0); Save(); return; }
            var modifiers = (uint)Keyboard.Modifiers;
            var key = (uint)KeyInterop.VirtualKeyFromKey(pressed);
            var taken = UsedKeys.Taken(_settings, modifiers, key, sound);
            var problem = Shortcut.Problem(modifiers, key) ?? (taken ? "Something else in STXCORE already uses that key." : null);
            if (problem != null) { _note.Text = problem; return; } // keep listening
            listening = false;
            (sound.Modifiers, sound.Key) = (modifiers, key);
            Save();
        };
        return button;
    }

    private void AddFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Sounds|*.mp3;*.wav;*.wma;*.m4a" };
        if (dialog.ShowDialog() != true) return;
        _settings.Sounds.Add(new SoundEntry { Name = Path.GetFileNameWithoutExtension(dialog.FileName), File = dialog.FileName });
        Save();
    }

    private async Task Search()
    {
        var number = ++_asked;
        _found.Children.Clear();
        _found.Children.Add(Ui.Label("Loading…", 12, Ui.Dim));
        try
        {
            var found = await Soundboard.Search(_search.Text);
            if (number != _asked) return;
            _found.Children.Clear();
            if (found.Count == 0) _found.Children.Add(Ui.Label("Nothing found.", 12, Ui.Dim));
            foreach (var sound in found.Take(30))
                _found.Children.Add(Line(sound.Name, Ui.Button("▶ Listen", () => _ = Get(sound, false)), Ui.Button("Add", () => _ = Get(sound, true), true)));
        }
        catch (Exception e)
        {
            Log.Warn("Sound search: " + e.Message);
            if (number != _asked) return;
            _found.Children.Clear();
            _found.Children.Add(Ui.Label("Could not reach MyInstants. Check your internet and try again.", 12, Ui.Warn));
        }
    }

    private async Task Get(OnlineSound sound, bool add)
    {
        try
        {
            var file = await Soundboard.Download(sound);
            if (!add) { _sounds.Play(file); return; }
            if (_settings.Sounds.Any(s => s.File == file)) { _note.Text = $"{sound.Name} is already on your board."; return; }
            _settings.Sounds.Add(new SoundEntry { Name = sound.Name, File = file });
            Save();
            _note.Text = $"Added {sound.Name}.";
        }
        catch (Exception e)
        {
            Log.Warn("Sound download: " + e.Message);
            _note.Text = "That sound could not be downloaded.";
        }
    }
}
