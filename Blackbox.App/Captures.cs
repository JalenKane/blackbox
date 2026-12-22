using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

/// <summary>Clips and screenshots: the replay recorder, the shortcuts and where files go.</summary>
public sealed class CaptureService : IDisposable
{
    private readonly AppSettings _settings;
    private readonly Recorder _recorder = new();
    private readonly VoiceClip _voice = new();
    private string? _game;
    private bool _manual, _busy;

    public event Action? Changed;
    public bool Recording => _recorder.Recording;
    public string Problem => _recorder.Problem;

    public CaptureService(AppSettings settings)
    {
        _settings = settings;
        _voice.Heard += () => System.Windows.Application.Current.Dispatcher.BeginInvoke(async () => await SaveClip());
        Changed += Listen;
    }

    public string VoiceProblem => _voice.Problem;

    /// <summary>The microphone is open only while recording and only if the person turned the command on.</summary>
    public void Listen()
    {
        if (_settings.VoiceClip && Recording) _voice.Start();
        else _voice.Stop();
    }

    public string Folder => !string.IsNullOrWhiteSpace(_settings.CaptureFolder) ? _settings.CaptureFolder : DefaultFolder();

    private static string DefaultFolder()
    {
        var root = Directory.Exists(@"D:\") && new DriveInfo("D").IsReady ? @"D:\" : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        var earlier = Path.Combine(root, "BLACKBOX Captures"); // saved before the rename
        return Directory.Exists(earlier) ? earlier : Path.Combine(root, "STXCORE Captures");
    }

    private ClipOptions Options => new(_settings.ClipSeconds, _settings.ClipFps, _settings.ClipResolution, _settings.ClipQuality, _settings.ClipAudio, _settings.ClipMic, _settings.ClipScreen);

    public async void SetGame(string? title)
    {
        if (title == _game) return;
        _game = title;
        if (_settings.ClipAutoRecord && title != null && !Recording) await Start(manual: false);
        else if (title == null && !_manual && Recording) Stop();
    }

    public async Task Start(bool manual)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            _manual = manual;
            if (DiskSpace.Free(Folder) is < DiskSpace.Low) Toast.Show("Low disk space", "Less than 10 GB is left for clips.");
            if (!await _recorder.Start(Options, Folder) && manual) Dialog.Info(_recorder.Problem, "Recording did not start");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log.Warn("Recording: " + e.Message);
            if (manual) Dialog.Info(e.Message, "Recording did not start");
        }
        finally
        {
            _busy = false;
            Changed?.Invoke();
        }
    }

    public void Stop()
    {
        _manual = false;
        _recorder.Stop();
        Changed?.Invoke();
    }

    /// <summary>Settings changed while recording: start again with the new ones.</summary>
    public async Task Restart()
    {
        if (!Recording) return;
        var manual = _manual;
        _recorder.Stop();
        await Start(manual);
    }

    private static string Safe(string name) => string.Concat(name.Split(Path.GetInvalidFileNameChars())).Trim();

    public async Task SaveClip()
    {
        if (!Recording) { Studio.Toast.Show("Not recording", "Start recording under Captures, or turn on automatic recording."); return; }
        try
        {
            var name = Safe(_game ?? "Desktop");
            await _recorder.Save(Path.Combine(Folder, "Clips"), name);
            Studio.Toast.Show("Clip saved", $"The last {Length(_settings.ClipSeconds)} of {name}");
            if (_settings.ClipChime) PlayChime();
            Changed?.Invoke();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            Studio.Toast.Show("Clip not saved", e.Message);
        }
    }

    private static readonly byte[] ChimeSound = Chime.Wave();

    private static void PlayChime()
    {
        try { new System.Media.SoundPlayer(new MemoryStream(ChimeSound)).Play(); }
        catch (Exception e) { Log.Warn("Chime: " + e.Message); }
    }

    public void Screenshot()
    {
        try
        {
            var all = System.Windows.Forms.Screen.AllScreens;
            var bounds = (all.FirstOrDefault(s => s.DeviceName == _settings.ClipScreen) ?? System.Windows.Forms.Screen.PrimaryScreen!).Bounds;
            using var picture = new System.Drawing.Bitmap(bounds.Width, bounds.Height);
            using (var g = System.Drawing.Graphics.FromImage(picture)) g.CopyFromScreen(bounds.Location, System.Drawing.Point.Empty, bounds.Size);
            var folder = Directory.CreateDirectory(Path.Combine(Folder, "Screenshots")).FullName;
            var file = Path.Combine(folder, $"{Safe(_game ?? "Desktop")} {DateTime.Now:yyyy-MM-dd HH-mm-ss-fff}.png");
            picture.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            Studio.Toast.Show("Screenshot saved", Path.GetFileName(file));
            Changed?.Invoke();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException)
        {
            Studio.Toast.Show("Screenshot failed", e.Message);
        }
    }

    public static string Length(int seconds) => seconds < 60 ? $"{seconds} seconds" : seconds == 60 ? "minute" : $"{seconds / 60} minutes";

    public void Dispose()
    {
        _voice.Dispose();
        _recorder.Dispose();
    }
}

public sealed class CapturesPage : ScrollViewer
{
    /// <summary>Shown only on a PC that lacks Windows' English speech recognition.</summary>
    private static UIElement SpeechOffer(CaptureService captures, AppSettings settings)
    {
        if (SpeechSetup.Installed) return new StackPanel();
        var note = Ui.Label("This PC doesn't have Windows' English speech recognition, so the voice command can't work yet.", 11, Ui.Warn);
        var busy = false;
        Button add = null!;
        add = Ui.Button("Add speech recognition", async () =>
        {
            if (busy) return;
            busy = true;
            note.Text = "Windows is downloading it. This can take a few minutes.";
            if (await SpeechSetup.Install())
            {
                note.Text = "Added. The voice command is ready.";
                add.Visibility = Visibility.Collapsed;
                captures.Listen();
            }
            else note.Text = "It was not added. You can try again.";
            busy = false;
        }, true);
        return Ui.Stack(note, Ui.Row(add));
    }

    public CapturesPage(CaptureService captures, AppSettings settings, Func<uint, uint, bool> setClipKey, Func<uint, uint, bool> setShotKey)
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Margin = new Thickness(26, 18, 8, 12);

        var state = Ui.Label("", 12, Ui.Dim);
        var gallery = new WrapPanel();
        var setup = new ContentControl();
        Button record = null!;
        record = Ui.Button("Start recording", async () =>
        {
            if (captures.Recording) { captures.Stop(); return; }
            record.IsEnabled = false;
            await captures.Start(manual: true);
            record.IsEnabled = true;
        }, true);

        var size = Ui.Label("", 14, Ui.Accent, true);
        var shortcuts = Ui.Label("", 12, Ui.Accent);
        var voiceNote = Ui.Label("", 11, Ui.Dim);
        var screenNote = Ui.Label("", 11, Ui.Dim);

        void Status()
        {
            var options = new ClipOptions(settings.ClipSeconds, settings.ClipFps, settings.ClipResolution, settings.ClipQuality, settings.ClipAudio);
            if (ScreenInfo.Find(settings.ClipScreen) is { } screen)
                screenNote.Text = $"That screen is {screen.Width}×{screen.Height}. Choosing more than it shows records at the screen's size, since enlarging adds no detail. "
                    + (screen.Hz >= 50 ? $"It refreshes {screen.Hz} times a second, so clips are recorded at {screen.Hz} FPS at most." : "");
            size.Text = $"About {Recorder.EstimateMegabytes(options):N0} MB per {CaptureService.Length(settings.ClipSeconds)} clip";
            var clipKey = Hotkeys.Name(settings.ClipModifiers, settings.ClipKey);
            shortcuts.Text = $"{clipKey} saves a clip. {Hotkeys.Name(settings.ShotModifiers, settings.ShotKey)} takes a screenshot.";
            voiceNote.Text = captures.VoiceProblem.Length > 0 ? captures.VoiceProblem
                : "Say “core clip that” while recording. Uses your microphone and Windows' offline speech recognition; nothing is sent anywhere.";
            record.Content = captures.Recording ? "■  Stop recording" : "●  Start recording";
            record.IsEnabled = Ffmpeg.Installed;
            state.Text = captures.Recording ? $"Recording. {clipKey} saves the last {CaptureService.Length(settings.ClipSeconds)}." : "Not recording.";
            state.Foreground = captures.Recording ? Ui.Good : Ui.Dim;
        }

        void Setup()
        {
            if (Ffmpeg.Installed) { setup.Content = null; return; }
            var note = Ui.Label("Clips need FFmpeg, a free video recorder. STXCORE downloads it (163 MB) from BtbN's builds on GitHub and checks it before use. Screenshots work without it.", 11, Ui.Dim);
            Button get = null!;
            get = Ui.Button("Set up recording", async () =>
            {
                get.IsEnabled = false;
                try
                {
                    await Ffmpeg.Install(new Progress<string>(s => note.Text = s));
                    Setup();
                    Status();
                }
                catch (Exception e)
                {
                    Log.Warn("Recorder setup: " + e.Message);
                    note.Text = e.Message;
                    get.IsEnabled = true;
                }
            }, true);
            setup.Content = Ui.Card(Ui.Stack(Ui.Label("Set up clip recording", 14, bold: true), note, Ui.Row(get)));
        }

        var space = Ui.Label("", 11, Ui.Dim);
        void Gallery()
        {
            var used = new[] { "Clips", "Screenshots" }.Select(f => Path.Combine(captures.Folder, f)).Where(Directory.Exists)
                .SelectMany(f => new DirectoryInfo(f).GetFiles()).Sum(f => f.Length);
            var free = DiskSpace.Free(captures.Folder);
            space.Text = DiskSpace.Describe(used, free);
            space.Foreground = free < DiskSpace.Low ? Ui.Warn : Ui.Dim;
            gallery.Children.Clear();
            ClipPreviews.Keep(new[] { "Clips", "Screenshots" }.Select(f => Path.Combine(captures.Folder, f)).Where(Directory.Exists).SelectMany(f => Directory.GetFiles(f, "*.mp4")));
            var files = new[] { "Clips", "Screenshots" }.Select(f => Path.Combine(captures.Folder, f)).Where(Directory.Exists)
                .SelectMany(f => new DirectoryInfo(f).GetFiles()).Where(f => f.Extension is ".mp4" or ".png")
                .OrderByDescending(f => f.LastWriteTime).Take(48).ToList();
            if (files.Count == 0) gallery.Children.Add(Ui.Label("Nothing captured yet.", color: Ui.Dim));
            foreach (var file in files) gallery.Children.Add(Tile(file, Gallery));
        }

        void Apply() { settings.Save(); _ = captures.Restart(); Status(); }

        ComboBox Pick<T>((string, T)[] items, T value, Action<T> set) => Ui.Combo(items, value, v => { set(v); Apply(); });

        var screens = ScreenInfo.All();
        var main = screens.FirstOrDefault(s => s.Primary);
        string Where(ScreenInfo s) => main == null || s.Primary ? "main" : s.X < main.X ? "left" : s.X >= main.X + main.Width ? "right" : s.Y < main.Y ? "above" : "below";
        var choices = screens.OrderByDescending(s => s.Primary).Select((s, n) => ($"Screen {n + 1} ({Where(s)}), {s.Width}×{s.Height}", s.Primary ? "" : s.Device)).ToArray();
        var chosen = choices.Any(c => c.Item2 == settings.ClipScreen) ? settings.ClipScreen : "";

        var options = Ui.Stack(Ui.Heading("Clip settings"),
            screens.Count > 1 ? Ui.Setting("Screen to record", Pick(choices, chosen, v => settings.ClipScreen = v)) : new StackPanel(),
            Ui.Setting("Clip length", Pick([("15 seconds", 15), ("30 seconds", 30), ("1 minute", 60), ("2 minutes", 120), ("5 minutes", 300)], settings.ClipSeconds, v => settings.ClipSeconds = v)),
            Ui.Setting("Resolution", Pick([("Match my screen", ClipResolution.Screen), ("1080p", ClipResolution.P1080), ("1440p", ClipResolution.P1440), ("4K (2160p)", ClipResolution.P2160)], settings.ClipResolution, v => settings.ClipResolution = v)),
            Ui.Setting("Frame rate", Pick([("30 FPS", 30), ("60 FPS", 60), ("120 FPS", 120)], settings.ClipFps, v => settings.ClipFps = v)),
            Ui.Setting("Quality", Pick([("Standard", ClipQuality.Standard), ("High", ClipQuality.High), ("Maximum", ClipQuality.Maximum)], settings.ClipQuality, v => settings.ClipQuality = v)),
            size,
            screenNote,
            Ui.Check("Record game and PC sound", settings.ClipAudio, v => { settings.ClipAudio = v; Apply(); }),
            Ui.Check("Record my microphone too", settings.ClipMic, v => { settings.ClipMic = v; Apply(); }),
            Ui.Check("Record automatically while a game is running", settings.ClipAutoRecord, v => { settings.ClipAutoRecord = v; settings.Save(); }));

        var folder = Ui.Label(captures.Folder, 11, Ui.Dim);
        var where = Ui.Stack(Ui.Heading("Save to"), folder, space, Ui.Row(
            Ui.Button("Change folder…", () =>
            {
                var picker = new Microsoft.Win32.OpenFolderDialog();
                if (picker.ShowDialog() != true) return;
                settings.CaptureFolder = picker.FolderName;
                folder.Text = captures.Folder;
                Apply();
                Gallery();
            }),
            Ui.Button("Open folder", () =>
            {
                Directory.CreateDirectory(captures.Folder);
                Process.Start(new ProcessStartInfo(captures.Folder) { UseShellExecute = true })?.Dispose();
            })));

        shortcuts.Margin = new Thickness(2, -8, 0, 12);
        Content = Ui.Stack(Ui.Title("Captures"),
            shortcuts,
            setup,
            Ui.Card(Ui.Stack(Ui.Row(record, Ui.Button("Screenshot", captures.Screenshot)), state)),
            Ui.Card(options),
            Ui.Card(Ui.Stack(
                Hotkeys.Editor("Clip shortcut", "Saves the last part of your recording, also while you are in a game.",
                    () => (settings.ClipModifiers, settings.ClipKey), (3, 'C'),
                    (m, k) => Shortcut.Problem(m, k) ?? (UsedKeys.Taken(settings, m, k, "clip") ? "Something else in STXCORE already uses that key." : null),
                    (m, k) =>
                    {
                        if (!setClipKey(m, k)) return false;
                        (settings.ClipModifiers, settings.ClipKey) = (m, k);
                        settings.Save();
                        return true;
                    }, Status),
                Ui.Check("Play a soft chime when a clip is saved", settings.ClipChime, v => { settings.ClipChime = v; settings.Save(); }),
                Hotkeys.Editor("Screenshot shortcut", "Takes a picture of your screen, also while you are in a game.",
                    () => (settings.ShotModifiers, settings.ShotKey), (3, 'S'),
                    (m, k) => Shortcut.Problem(m, k) ?? (UsedKeys.Taken(settings, m, k, "shot") ? "Something else in STXCORE already uses that key." : null),
                    (m, k) =>
                    {
                        if (!setShotKey(m, k)) return false;
                        (settings.ShotModifiers, settings.ShotKey) = (m, k);
                        settings.Save();
                        return true;
                    }, Status),
                Ui.Heading("Voice command"),
                Ui.Check("Clip when I say “core clip that”", settings.VoiceClip, v => { settings.VoiceClip = v; settings.Save(); captures.Listen(); Status(); }),
                voiceNote,
                SpeechOffer(captures, settings))),
            Ui.Card(where), Ui.Card(Ui.Stack(Ui.Heading("Recent captures"), gallery)));

        captures.Changed += () => Dispatcher.Invoke(() => { Status(); if (IsVisible) Gallery(); });
        IsVisibleChanged += (_, _) => { if (IsVisible) { Setup(); Status(); Gallery(); } };
        Setup();
        Status();
    }

    private static async void FillPreview(FileInfo file, Grid view, TextBlock details)
    {
        var (picture, length) = await ClipPreviews.Get(file);
        if (picture != null) view.Children.Insert(0, new Image { Source = picture, Stretch = Stretch.UniformToFill });
        if (length.Length > 0) details.Text = $"Clip · {length} · {file.Length / 1048576.0:0.0} MB";
    }

    private static UIElement Tile(FileInfo file, Action removed)
    {
        var clip = file.Extension == ".mp4";
        ImageSource? picture = null;
        if (!clip)
        {
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 220;
                image.UriSource = new Uri(file.FullName);
                image.EndInit();
                picture = image;
            }
            catch (Exception e) when (e is IOException or NotSupportedException) { }
        }
        var view = new Grid { Width = 210, Height = 118, Background = Ui.Brush("#0B0D13") };
        if (picture != null) view.Children.Add(new Image { Source = picture, Stretch = Stretch.UniformToFill });
        else view.Children.Add(new TextBlock { Text = "▶", FontSize = 34, Foreground = Ui.Accent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });

        var details = Ui.Label($"{(clip ? "Clip" : "Screenshot")} · {file.Length / 1048576.0:0.0} MB", 10, Ui.Dim);
        if (clip) FillPreview(file, view, details);
        var button = new Button
        {
            Style = (Style)Application.Current.Resources["Ghost"], Height = double.NaN, Margin = new Thickness(0, 0, 10, 6), ToolTip = "Open",
            Content = Ui.Stack(view, Ui.Label(Path.GetFileNameWithoutExtension(file.Name), 10),
                details)
        };
        button.MaxWidth = 250;
        button.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(file.FullName) { UseShellExecute = true })?.Dispose(); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or FileNotFoundException) { Dialog.Info(e.Message); }
        };
        var delete = Ui.Button("Delete", () =>
        {
            var what = clip ? "clip" : "screenshot";
            if (!Dialog.Ask($"Delete this {what}?", $"{file.Name}\n\nIt is removed from this PC for good. It does not go to the Recycle Bin and can't be brought back.", "Delete for good", "Cancel", careful: true)) return;
            try { File.Delete(file.FullName); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Warn("Deleting a capture: " + e.Message);
                Dialog.Info("It could not be deleted. Close any video player or app that has it open, then try again.", "Not deleted");
            }
            removed();
        });
        delete.HorizontalAlignment = HorizontalAlignment.Center;
        delete.Margin = new Thickness(0, 0, 10, 14);
        return Ui.Stack(button, delete);
    }
}
