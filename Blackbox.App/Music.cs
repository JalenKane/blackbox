using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Blackbox.App.Studio;
using Blackbox.Core;
using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace Blackbox.App;

/// <summary>A thin vertical volume bar that grows when pointed at. Click or drag to set it; the wheel nudges it.</summary>
public sealed class VolumeBar : Border
{
    private const double SmallHeight = 32, LargeHeight = 112;
    private readonly Border _track = new() { Background = Ui.Brush("#2A3146"), HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Border _fill = new() { Background = Ui.Brush("#8B7CFF"), VerticalAlignment = VerticalAlignment.Bottom };
    private readonly TextBlock _percent = new() { FontSize = 10, Foreground = Ui.Brush("#C9D0E3"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) };
    private double _level;
    private bool _open;

    /// <summary>Raised only for the person's own changes.</summary>
    public event Action<float>? Changed;

    public VolumeBar()
    {
        Background = Brushes.Transparent; // the whole area is clickable, not just the thin line
        CornerRadius = new CornerRadius(10);
        Cursor = Cursors.Hand;
        _track.Child = _fill;
        var layout = new DockPanel();
        DockPanel.SetDock(_percent, Dock.Top);
        layout.Children.Add(_percent);
        layout.Children.Add(_track);
        Child = layout;
        Expand(false, animate: false);
        _track.SizeChanged += (_, _) => Draw();
        MouseEnter += (_, _) => Expand(true);
        MouseLeave += (_, _) => { if (!IsMouseCaptured) Expand(false); };
        MouseLeftButtonDown += (_, e) => { Expand(true); CaptureMouse(); Pick(e.GetPosition(_track).Y); e.Handled = true; };
        MouseMove += (_, e) => { if (IsMouseCaptured) Pick(e.GetPosition(_track).Y); };
        MouseLeftButtonUp += (_, _) => { ReleaseMouseCapture(); if (!IsMouseOver) Expand(false); };
        MouseWheel += (_, e) => { Apply(_level + Math.Sign(e.Delta) * 0.05); e.Handled = true; };
    }

    public void Set(double level, bool appOnly)
    {
        ToolTip = appOnly ? "Music volume (your game is not affected)" : "Windows volume";
        if (IsMouseCaptured) return; // never fight a drag
        _level = Math.Clamp(level, 0, 1);
        Draw();
    }

    public void Expand(bool open, bool animate = true)
    {
        _open = open;
        Margin = new Thickness(0, 0, open ? 37 : 46, 0); // stays centred just right of Skip
        Background = open ? Ui.Brush("#FA1B2132") : Brushes.Transparent;
        Padding = open ? new Thickness(0, 6, 0, 8) : new Thickness(0);
        _percent.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        _track.Width = _fill.Width = open ? 9 : 4;
        _track.CornerRadius = _fill.CornerRadius = new CornerRadius(open ? 4.5 : 2);
        var (w, h) = (open ? 32.0 : 14.0, open ? LargeHeight : SmallHeight);
        if (animate)
        {
            BeginAnimation(WidthProperty, new System.Windows.Media.Animation.DoubleAnimation(w, TimeSpan.FromMilliseconds(130)));
            BeginAnimation(HeightProperty, new System.Windows.Media.Animation.DoubleAnimation(h, TimeSpan.FromMilliseconds(130)));
        }
        else (Width, Height) = (w, h);
        Draw();
    }

    private void Pick(double y)
    {
        if (_track.ActualHeight > 0) Apply(1 - y / _track.ActualHeight);
    }

    private void Apply(double level)
    {
        _level = Math.Clamp(level, 0, 1);
        Draw();
        Changed?.Invoke((float)_level);
    }

    private void Draw()
    {
        _percent.Text = $"{_level:P0}".Replace(" ", "");
        _fill.Height = Math.Max(0, _level * (_open && _track.ActualHeight <= SmallHeight ? LargeHeight - 34 : _track.ActualHeight));
    }
}

/// <summary>The line being sung, with the next one faded underneath. Each new line glides into place.</summary>
public sealed class LyricsView : Border
{
    private readonly TextBlock _now = new()
    {
        FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap,
        TextTrimming = TextTrimming.CharacterEllipsis, LineHeight = 15, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, MaxHeight = 45
    };
    private readonly TextBlock _next = new() { FontSize = 11, Foreground = Ui.Brush("#6F789A"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0) };
    private readonly System.Windows.Media.TranslateTransform _slide = new();
    private IReadOnlyList<LyricLine> _lyrics = [];
    private int _current = -2;

    public event Action? Changed;

    public LyricsView()
    {
        Margin = new Thickness(12, 0, 0, 0);
        Height = 64;
        Visibility = Visibility.Collapsed;
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, RenderTransform = _slide };
        stack.Children.Add(_now);
        stack.Children.Add(_next);
        Child = stack;
    }

    public bool Has => _lyrics.Count > 0;

    public void SetLyrics(IReadOnlyList<LyricLine> lyrics)
    {
        _lyrics = lyrics;
        _current = -2;
        _now.Text = _next.Text = "";
        Visibility = lyrics.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Changed?.Invoke();
    }

    public void At(TimeSpan position, bool animate = true)
    {
        var index = Lyrics.IndexAt(_lyrics, position);
        if (index == _current || _lyrics.Count == 0) return;
        _current = index;
        string Line(int i) => i < 0 || i >= _lyrics.Count ? "" : _lyrics[i].Text.Length == 0 ? "♪" : _lyrics[i].Text;
        _now.Text = index < 0 ? "♪" : Line(index);
        _next.Text = Line(index + 1);
        if (!animate) return;
        _slide.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(280))
        { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
        BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(280)));
    }
}
/// <summary>The card itself: cover, song, time and the three controls.</summary>
public sealed class MusicCard : Border
{
    private readonly Image _cover = new() { Stretch = Stretch.UniformToFill };
    private readonly TextBlock _title = Line(14, "#FFFFFF", FontWeights.SemiBold), _artist = Line(12, "#9AA3BA", FontWeights.Normal),
        _elapsed = Line(10, "#9AA3BA", FontWeights.Normal), _left = Line(10, "#9AA3BA", FontWeights.Normal);
    private readonly ProgressBar _bar = new() { Height = 4, Maximum = 1, BorderThickness = new Thickness(0), Background = Ui.Brush("#2A3146"), Foreground = Ui.Brush("#8B7CFF") };
    private readonly Button _play;

    public event Action? Previous, PlayPause, Next;
    public event Action<float>? VolumeChanged;
    private readonly VolumeBar _volume = new();
    public LyricsView Lyrics { get; } = new();
    public event Action<string>? Search;
    public event Action? SearchClicked, SearchDone;
    private readonly TextBox _search = new()
    {
        Height = 30, FontSize = 12, Padding = new Thickness(8, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center,
        Background = Ui.Brush("#1C2234"), Foreground = Ui.Brush("#FFFFFF"), CaretBrush = Ui.Brush("#FFFFFF"), BorderBrush = Ui.Brush("#2C354C"),
        ToolTip = "Type a song and press Enter. Esc cancels."
    };

    private readonly Grid _searchRow = new() { Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };

    private void ToggleSearch()
    {
        if (_searchRow.Visibility == Visibility.Visible)
        {
            CloseSearch();
            SearchDone?.Invoke();
            return;
        }
        _searchRow.Visibility = Visibility.Visible;
        SearchClicked?.Invoke();
    }

    public event Action<Song>? Picked;
    private readonly StackPanel _results = new() { Margin = new Thickness(0, 4, 0, 0) };

    public void CloseSearch()
    {
        _search.Clear();
        _results.Children.Clear();
        _searchRow.Visibility = Visibility.Collapsed;
    }

    /// <summary>A line of text under the box: progress or what went wrong.</summary>
    public void ShowNote(string text)
    {
        _results.Children.Clear();
        var note = Line(11, "#9AA3BA", FontWeights.Normal);
        note.Text = text;
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(4, 2, 4, 0);
        _results.Children.Add(note);
    }

    public void ShowResults(IReadOnlyList<Song> songs)
    {
        if (songs.Count == 0) { ShowNote("No songs found."); return; }
        _searchRow.Visibility = Visibility.Visible;
        _results.Children.Clear();
        foreach (var song in songs)
        {
            var name = Line(12, "#FFFFFF", FontWeights.SemiBold);
            name.Text = song.Title;
            var by = Line(10, "#9AA3BA", FontWeights.Normal);
            by.Text = song.Artist;
            var words = new StackPanel();
            words.Children.Add(name);
            words.Children.Add(by);
            var row = new Border
            {
                Child = words, Padding = new Thickness(8, 4, 8, 4), CornerRadius = new CornerRadius(8),
                Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand
            };
            row.MouseEnter += (_, _) => row.Background = Ui.Brush("#232B42");
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            row.MouseLeftButtonUp += (_, _) => Picked?.Invoke(song);
            _results.Children.Add(row);
        }
    }

    private UIElement SearchBox()
    {
        var hint = Line(12, "#6C7590", FontWeights.Normal);
        hint.Text = "Search for a song…";
        hint.IsHitTestVisible = false;
        hint.Margin = new Thickness(11, 0, 0, 0);
        hint.VerticalAlignment = VerticalAlignment.Center;
        _search.TextChanged += (_, _) => hint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _search.PreviewMouseLeftButtonDown += (_, _) => SearchClicked?.Invoke();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key is not (System.Windows.Input.Key.Enter or System.Windows.Input.Key.Escape)) return;
            e.Handled = true;
            var query = _search.Text;
            if (e.Key == System.Windows.Input.Key.Escape) CloseSearch();
            SearchDone?.Invoke(); // the keyboard goes back to the game; results are picked with the mouse
            if (e.Key == System.Windows.Input.Key.Enter && !string.IsNullOrWhiteSpace(query)) Search?.Invoke(query);
        };
        _searchRow.Children.Add(_search);
        _searchRow.Children.Add(hint);
        return _searchRow;
    }

    public void FocusSearch()
    {
        _search.Focus();
        System.Windows.Input.Keyboard.Focus(_search);
    }

    public MusicCard()
    {
        Background = Ui.Brush("#F0121622");
        BorderBrush = Ui.Brush("#2C354C");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(16);
        Padding = new Thickness(12);
        System.Windows.Documents.TextElement.SetFontFamily(this, new FontFamily("Segoe UI Variable Display, Segoe UI"));

        var art = new Border { Width = 62, Height = 62, CornerRadius = new CornerRadius(10), Background = Ui.Brush("#1C2234") };
        var note = new TextBlock { Text = "♪", FontSize = 26, Foreground = Ui.Brush("#6E7BFF"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var holder = new Grid { Width = 62, Height = 62, Clip = new RectangleGeometry(new Rect(0, 0, 62, 62), 10, 10) };
        holder.Children.Add(note);
        holder.Children.Add(_cover);
        art.Child = holder;

        _play = Control("⏸", () => PlayPause?.Invoke(), "Play or pause", true);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        var lens = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 7,1.5 A 5.5,5.5 0 1 1 6.99,1.5 Z M 11,11 L 16,16"),
            Stroke = Ui.Brush("#C9D0E3"), StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Width = 18, Height = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        var glass = new Border
        {
            Child = lens, Width = 32, Height = 32, Margin = new Thickness(-40, 0, 8, 0), Background = Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "Search for a song"
        };
        glass.MouseLeftButtonUp += (_, _) => ToggleSearch();
        // song search is kept for the owner's account
        if (!Account.IsAdmin) glass.Visibility = Visibility.Collapsed;
        buttons.Children.Add(glass);
        buttons.Children.Add(Control("⏮", () => Previous?.Invoke(), "Previous", false));
        buttons.Children.Add(_play);
        buttons.Children.Add(Control("⏭", () => Next?.Invoke(), "Next", false));

        var words = new StackPanel { Margin = new Thickness(12, 4, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(_title);
        words.Children.Add(_artist);
        var top = new DockPanel();
        DockPanel.SetDock(art, Dock.Left);
        top.Children.Add(art);
        top.Children.Add(words);

        _left.HorizontalAlignment = HorizontalAlignment.Right;
        var times = new Grid { Margin = new Thickness(0, 3, 0, 0) };
        times.Children.Add(_elapsed);
        times.Children.Add(_left);

        var body = new StackPanel();
        body.Children.Add(top);
        _bar.Margin = new Thickness(0, 10, 0, 0);
        body.Children.Add(_bar);
        body.Children.Add(times);
        body.Children.Add(buttons);

        // The bar sits beside Skip, aligned to the bottom, so it grows upwards over the card without moving anything.
        _volume.HorizontalAlignment = HorizontalAlignment.Right;
        _volume.VerticalAlignment = VerticalAlignment.Bottom;
        _volume.Changed += level => VolumeChanged?.Invoke(level);
        var layers = new Grid();
        layers.Children.Add(body);
        layers.Children.Add(_volume);
        layers.Width = 314; // the card never grows
        top.Children.Add(Lyrics); // last child of the dock panel: fills what the title leaves
        words.MaxWidth = 240;
        Lyrics.Changed += () => words.MaxWidth = Lyrics.Has ? 104 : 240; // a long title gives up room to the lyrics
        DockPanel.SetDock(words, Dock.Left);
        var whole = new StackPanel { Width = 314 };
        whole.Children.Add(layers);
        whole.Children.Add(SearchBox()); // below the layers, so the volume bar stays beside Skip
        whole.Children.Add(_results);
        Child = whole;
    }

    public void ShowVolume(float level, bool appOnly) => _volume.Set(level, appOnly);

    public void ExpandVolume(bool open = true) => _volume.Expand(open, animate: false);

    public void Show(string title, string artist, TimeSpan position, TimeSpan duration, bool playing)
    {
        _title.Text = title;
        _artist.Text = artist;
        _play.Content = playing ? "⏸" : "▶";
        var known = duration > TimeSpan.Zero; // some web players do not report a length
        _bar.Value = known ? Math.Clamp(position / duration, 0, 1) : 0;
        _elapsed.Text = known ? MusicTime.Format(position) : "";
        _left.Text = known ? "-" + MusicTime.Format(duration - position) : "";
    }

    public void SetCover(ImageSource? image) => _cover.Source = image;

    private static TextBlock Line(double size, string color, FontWeight weight) => new()
    {
        FontSize = size, Foreground = Ui.Brush(color), FontWeight = weight, TextTrimming = TextTrimming.CharacterEllipsis
    };

    private static Button Control(string glyph, Action click, string tip, bool primary)
    {
        var b = new Button
        {
            Content = glyph, Width = 52, Height = 32, Margin = new Thickness(4, 0, 4, 0), ToolTip = tip, Focusable = false,
            Style = (Style)Application.Current.Resources[primary ? "Primary" : "Ghost"], FontFamily = new FontFamily("Segoe UI Symbol")
        };
        b.Height = 32;
        b.Click += (_, _) => click();
        return b;
    }
}

/// <summary>
/// Follows whatever Windows says is playing (Spotify, Apple Music, a browser) and shows the card on top.
/// The window never takes focus from the game.
/// </summary>
public sealed class MusicOverlay : IDisposable
{
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly MusicCard _card = new();
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private Window? _window;
    private string _song = "", _app = "";
    private bool _busy, _playing;
    private readonly DispatcherTimer _lyricTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private TimeSpan _position;
    private DateTime _positionAt;
    private string _lyricsFor = "";

    public MusicOverlay(AppSettings settings)
    {
        _settings = settings;
        _timer.Tick += async (_, _) => await Refresh();
        _card.VolumeChanged += level => { _ramp?.Stop(); Volume.Set(_app, level); };
        _card.SearchClicked += () => Typing(true);
        _card.SearchDone += () => Typing(false);
        Spotify = new Spotify(() => _settings.SpotifyClientId);
        _card.Search += query => _ = Ask(async number =>
        {
            _card.ShowNote("Searching…");
            var songs = await Spotify.Search(query);
            if (number == _asked) _card.ShowResults(songs); // a newer search wins
        });
        _card.Picked += song => _ = Ask(async number =>
        {
            _card.ShowNote($"Playing {song.Title}…");
            await Spotify.Play(song);
            if (number == _asked) _card.CloseSearch();
        });
        // Lines change between the half-second refreshes, so keep time in smaller steps.
        _lyricTimer.Tick += (_, _) => _card.Lyrics.At(_playing ? _position + (DateTime.UtcNow - _positionAt) : _position);
        _card.Previous += () => _ = Send(s => s.TrySkipPreviousAsync().AsTask());
        _card.PlayPause += () => _ = Send(s => s.TryTogglePlayPauseAsync().AsTask());
        _card.Next += () => _ = Send(s => s.TrySkipNextAsync().AsTask());
    }

    private DispatcherTimer? _fade;

    /// <summary>One step of the volume shortcut: the music player's own volume when there is one, otherwise Windows'.</summary>
    public async Task Nudge(float step)
    {
        try
        {
            _ramp?.Stop();
            if (_app.Length == 0 && await Current() is { } session) _app = session.SourceAppUserModelId ?? "";
            if (Volume.Get(_app) is not var (level, appOnly)) return;
            var next = Math.Clamp(level + step, 0f, 1f);
            Volume.Set(_app, next);
            ShowLevel(next, appOnly);
        }
        catch (Exception e) { Log.Warn("Volume shortcut: " + e.Message); }
    }

    private void Fold(object? sender, EventArgs e)
    {
        _fade!.Stop();
        _card.ExpandVolume(false);
    }

    public void TogglePlay() => _ = Send(s => s.TryTogglePlayPauseAsync().AsTask());
    public void SkipNext() => _ = Send(s => s.TrySkipNextAsync().AsTask());
    public void SkipPrevious() => _ = Send(s => s.TrySkipPreviousAsync().AsTask());

    private DispatcherTimer? _ramp;

    /// <summary>Moves the volume to a level gradually, at the speed chosen in settings.</summary>
    public async void RampTo(float target)
    {
        try
        {
            _ramp?.Stop();
            if (_app.Length == 0 && await Current() is { } session) _app = session.SourceAppUserModelId ?? "";
            if (Volume.Get(_app) is not var (level, appOnly)) return;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            void Step()
            {
                level = VolumeRamp.Next(level, target, _settings.VolumeRampSeconds, clock.Elapsed.TotalSeconds);
                clock.Restart();
                Volume.Set(_app, level);
                ShowLevel(level, appOnly);
                if (level == target) _ramp?.Stop();
            }
            _ramp = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
            _ramp.Tick += (_, _) => Step();
            _ramp.Start();
            Step();
        }
        catch (Exception e) { Log.Warn("Volume ramp: " + e.Message); }
    }

    /// <summary>Opens the volume bar for a moment so the change can be seen.</summary>
    private void ShowLevel(float level, bool appOnly)
    {
        _card.ShowVolume(level, appOnly);
        _card.ExpandVolume(true);
        _fade ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        _fade.Stop();
        _fade.Tick -= Fold;
        _fade.Tick += Fold;
        _fade.Start();
    }

    public Spotify Spotify { get; }
    private int _asked;

    private async Task Ask(Func<int, Task> work)
    {
        var number = ++_asked;
        try { await work(number); }
        catch (Exception e)
        {
            Log.Warn("Spotify: " + e.Message);
            if (number == _asked) _card.ShowNote(e is SpotifyProblem ? e.Message : "Could not reach Spotify.");
        }
    }

    /// <summary>Diagnostic: can Windows' media controls be read here? Song names are not written.</summary>
    public static string Probe()
    {
        var manager = GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().GetAwaiter().GetResult();
        var session = manager.GetCurrentSession();
        if (session == null) return "players: 0";
        var media = session.TryGetMediaPropertiesAsync().AsTask().GetAwaiter().GetResult();
        var volume = Volume.Get(session.SourceAppUserModelId ?? "");
        var lines = Blackbox.Core.Lyrics.Fetch(media?.Title ?? "", media?.Artist ?? "", session.GetTimelineProperties().EndTime).GetAwaiter().GetResult();
        return $"synced lyric lines: {lines?.Count.ToString() ?? "service unreachable"}; players: {manager.GetSessions().Count}; current has a title: {!string.IsNullOrWhiteSpace(media?.Title)}; volume: "
               + (volume is var (l, own) ? $"{l:P0} ({(own ? "player only" : "Windows")}); " : "unavailable; ")
               + $"length: {session.GetTimelineProperties().EndTime.TotalSeconds:0}s";
    }

    /// <summary>Call at start and whenever the setting changes.</summary>
    public void Apply()
    {
        if (_settings.MusicOverlay) { _timer.Start(); _ = Refresh(); }
        else { _timer.Stop(); Close(); }
    }

    private async Task<Session?> Current()
    {
        _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        return _manager.GetCurrentSession();
    }

    private async Task Send(Func<Session, Task> command)
    {
        try
        {
            if (await Current() is { } session) await command(session);
            await Refresh();
        }
        catch (Exception e) { Log.Warn("Music control failed: " + e.Message); }
    }

    private async Task Refresh()
    {
        if (_busy || !_settings.MusicOverlay) return;
        _busy = true;
        try
        {
            var session = await Current();
            if (session == null) { Close(); return; }
            var media = await session.TryGetMediaPropertiesAsync();
            if (string.IsNullOrWhiteSpace(media?.Title)) { Close(); return; }
            var playing = session.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var timeline = session.GetTimelineProperties();
            var duration = timeline.EndTime - timeline.StartTime;
            var position = timeline.Position - timeline.StartTime;
            // Players report the position only now and then, so count on from the last report.
            if (playing && timeline.LastUpdatedTime.Year > 2000) position += DateTimeOffset.Now - timeline.LastUpdatedTime;
            if (position > duration) position = duration;

            var song = media.Title + "|" + media.Artist;
            if (song != _song)
            {
                _song = song;
                _card.SetCover(await Cover(media));
            }
            _card.Show(media.Title, media.Artist, position, duration, playing);
            _app = session.SourceAppUserModelId ?? "";
            if (Volume.Get(_app) is var (level, appOnly)) _card.ShowVolume(level, appOnly);
            (_position, _positionAt, _playing) = (position, DateTime.UtcNow, playing);
            if (!_settings.MusicLyrics)
            {
                if (_lyricsFor.Length > 0) { _lyricsFor = ""; _card.Lyrics.SetLyrics([]); _lyricTimer.Stop(); }
            }
            else if (_lyricsFor != song)
            {
                _lyricsFor = song;
                _card.Lyrics.SetLyrics([]);
                _ = LoadLyrics(song, media.Title, media.Artist, duration);
            }
            if (_settings.MusicOverlay) Open();
        }
        catch (Exception e)
        {
            Log.Warn("Could not read what is playing: " + e.Message);
            _manager = null;
            Close();
        }
        finally { _busy = false; }
    }

    private async Task LoadLyrics(string song, string title, string artist, TimeSpan length)
    {
        var lyrics = await Blackbox.Core.Lyrics.Fetch(title, artist, length);
        if (_lyricsFor != song) return; // skipped while loading
        if (lyrics == null) { await Task.Delay(TimeSpan.FromSeconds(20)); if (_lyricsFor == song) _lyricsFor = ""; return; }
        _card.Lyrics.SetLyrics(lyrics);
        if (lyrics.Count > 0) _lyricTimer.Start(); else _lyricTimer.Stop();
    }

    private static async Task<ImageSource?> Cover(GlobalSystemMediaTransportControlsSessionMediaProperties media)
    {
        if (media.Thumbnail == null) return null;
        try
        {
            using var stream = await media.Thumbnail.OpenReadAsync();
            using var memory = new MemoryStream();
            await stream.AsStreamForRead().CopyToAsync(memory);
            memory.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelHeight = 124;
            image.StreamSource = memory;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or COMException) { return null; }
    }

    private void Open()
    {
        if (_window == null)
        {
            _window = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
                ShowActivated = false, Topmost = true, SizeToContent = SizeToContent.WidthAndHeight, Content = _card
            };
            _window.SourceInitialized += (_, _) =>
            {
                var handle = new WindowInteropHelper(_window).Handle;
                SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x80 | 0x08000000); // clickable, never focused
                // Clicking away from the box leaves the card unfocusable again.
                _window.Deactivated += (_, _) => SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x08000000);
            };
            _window.SizeChanged += (_, _) => Move();
            _window.Show();
        }
        ApplyHidden();
        Move();
    }

    private IntPtr _before;

    /// <summary>The card takes the keyboard only while the search box is in use, then hands it back.</summary>
    private void Typing(bool on)
    {
        if (_window == null) return;
        var handle = new WindowInteropHelper(_window).Handle;
        var style = GetWindowLong(handle, -20);
        if (on)
        {
            var front = GetForegroundWindow();
            if (front != handle) _before = front;
            SetWindowLong(handle, -20, style & ~0x08000000);
            _window.Activate();
            _window.Dispatcher.BeginInvoke(_card.FocusSearch);
        }
        else
        {
            SetWindowLong(handle, -20, style | 0x08000000);
            if (_before != IntPtr.Zero && GetForegroundWindow() == handle) SetForegroundWindow(_before);
        }
    }

    /// <summary>Hidden rather than closed, so the playback shortcuts keep working.</summary>
    public void ApplyHidden()
    {
        if (_window != null) _window.Visibility = OverlayState.Hidden ? Visibility.Hidden : Visibility.Visible;
    }

    private void Move()
    {
        if (_window == null) return;
        (_window.Left, _window.Top) = OverlayLayout.Place(_settings.MusicPosition,
            SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight, _window.ActualWidth, _window.ActualHeight);
    }

    private void Close()
    {
        _lyricTimer.Stop();
        _lyricsFor = "";
        if (_window == null) return;
        _window.Content = null; // the card is reused
        _window.Close();
        _window = null;
    }

    public void Dispose()
    {
        _timer.Stop();
        Close();
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);
}
