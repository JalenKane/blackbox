using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Blackbox.Core;

namespace Blackbox.App;

public sealed class Card : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public Game Game { get; private set; }
    public ImageSource? Art { get; private set; }
    public ImageSource? Logo { get; }
    private string? _artSource;

    public string PlayedText { get; private set; } = " ";
    public void SetPlayed(string text)
    {
        if (PlayedText == text) return;
        PlayedText = text;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PlayedText)));
    }

    public Card(Game game, ImageSource? logo)
    {
        Game = game;
        Logo = logo;
        LoadArt();
    }

    public void Update(Game game)
    {
        Game = game;
        if (game.Artwork != _artSource) LoadArt();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    private List<LaunchOption>? _options;
    private (InstallState, string?) _optionsFor;
    public List<LaunchOption> Options
    {
        get
        {
            if (_options == null || _optionsFor != (Game.Install, Game.InstallDir))
                (_options, _optionsFor) = (LaunchOptions.For(Game), (Game.Install, Game.InstallDir));
            return _options;
        }
    }
    public Visibility OptionsVisible => Show(Options.Count > 0);

    private bool _favorite;
    public bool Favorite
    {
        get => _favorite;
        set
        {
            if (_favorite == value) return;
            _favorite = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }
    public string Star => _favorite ? "★" : "☆";
    public Brush StarBrush => Brush(_favorite ? "#FFC947" : "#FFFFFF");

    private bool _running;
    // Covers fill the card; wide logos are shown whole with some breathing room.
    private bool Wide => Art is { } a && a.Width > a.Height;
    public Stretch ArtStretch => Wide ? Stretch.Uniform : Stretch.UniformToFill;
    public Visibility LogoVisible => Show(Wide);
    public Visibility CoverVisible => Show(Art != null && !Wide);

    // only what someone needs to act on; "installed" and "check required" on every card was noise
    private bool Noteworthy => Busy || Game.Install != InstallState.Installed || Game.Update == UpdateState.UpdateAvailable;
    public Visibility StatusVisible => Show(Noteworthy);
    public Visibility PlayedVisible => Show(!Noteworthy);
    public string StatusText => Game.Install == InstallState.Installing ? "Installing" + Percent
        : Game.Install != InstallState.Installed ? "Not installed" : Game.Update == UpdateState.Updating ? "Updating" + Percent : "Update available";
    public Brush StatusBrush => Game.Install != InstallState.Installed ? InstallBrush : UpdateBrush;
    public Visibility NameVisible => Show(Art == null);

    public bool Running
    {
        get => _running;
        set
        {
            if (_running == value) return;
            _running = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }

    private void LoadArt()
    {
        _artSource = Game.Artwork;
        if (ArtCache.Local(Game) is { } local) Show(local);
        else _ = Download(Game);
    }

    /// <summary>Continues on the UI thread, so it is safe to raise PropertyChanged.</summary>
    private async Task Download(Game game)
    {
        if (await ArtCache.Fetch(game) is { } file)
        {
            Show(file);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }

    private void Show(string file)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(file);
            image.DecodePixelWidth = 300;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            Art = image;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UriFormatException or UnauthorizedAccessException) { }
    }

    public string Title => Game.Title;
    public string PlatformName => Game.PlatformName(Game.Platform);
    public string Monogram => Game.Platform switch
    {
        Platform.Steam => "ST", Platform.Epic => "EG", Platform.Ubisoft => "UB", Platform.EA => "EA",
        Platform.Riot => "RI", Platform.Xbox => "XB", Platform.BattleNet => "BN", Platform.Custom => "PC", _ => "GG"
    };
    public Brush Tint => Brush(Game.Platform switch
    {
        Platform.Steam => "#1B3A5C", Platform.Epic => "#3A3A42", Platform.Ubisoft => "#2343A0", Platform.EA => "#8A2A33",
        Platform.Riot => "#8E2430", Platform.Xbox => "#1E5C2A", Platform.BattleNet => "#12557A", _ => "#54267A"
    });

    public string InstallText => Game.Install switch
    {
        InstallState.Installed => "INSTALLED",
        InstallState.Installing => "INSTALLING" + Percent,
        _ => "NOT INSTALLED"
    };
    public string UpdateText => Game.Update switch
    {
        UpdateState.UpdateAvailable => "UPDATE AVAILABLE",
        UpdateState.Updating => "UPDATING" + Percent,
        UpdateState.UpToDate => "UP TO DATE",
        UpdateState.CheckRequired => "CHECK REQUIRED",
        _ => ""
    };
    public Brush InstallBrush => Brush(Game.Install switch
    {
        InstallState.Installed => "#3DDC97", InstallState.Installing => "#6C8CFF", _ => "#7C8498"
    });
    public Brush UpdateBrush => Brush(Game.Update switch
    {
        UpdateState.UpdateAvailable => "#FFB547", UpdateState.Updating => "#6C8CFF",
        UpdateState.UpToDate => "#3DDC97", _ => "#9AA3B8"
    });
    public Visibility UpdateVisible => Show(Game.Update != UpdateState.None);
    public bool Busy => Game.Install == InstallState.Installing || Game.Update == UpdateState.Updating;

    private string Percent => Game.Progress is { } p ? $" {p:P0}" : "";
    public double Progress => (Game.Progress ?? 0) * 100;
    public Visibility ProgressVisible => Show(Busy && Game.Progress.HasValue);

    public string PrimaryText => _running ? "● RUNNING" : Game.Install switch
    {
        InstallState.NotInstalled => "INSTALL",
        InstallState.Installing => "VIEW DOWNLOAD",
        _ => Game.Update switch
        {
            UpdateState.UpdateAvailable => "UPDATE",
            UpdateState.Updating => "VIEW UPDATE",
            _ => "PLAY"
        }
    };
    public GameAction Primary => Game.Install != InstallState.Installed ? GameAction.Install
        : Game.Update is UpdateState.UpdateAvailable or UpdateState.Updating ? GameAction.Update : GameAction.Play;

    public string SecondaryText => Game.Install == InstallState.NotInstalled ? "STORE PAGE" : "CHECK FOR UPDATES";
    public Visibility SecondaryVisible =>
        Show(Game.Update == UpdateState.CheckRequired || (Game.Install == InstallState.NotInstalled && Game.Platform == Platform.Steam));

    public Visibility ControllerVisible => Show(Game.Install == InstallState.Installed);
    public string VersionText => Game.Install == InstallState.NotInstalled ? ""
        : Game.Version is { } v ? (v.StartsWith("Build") ? v : $"Version {v}") : "Version not published";
    public string CheckedText => Game.LastChecked is { } t ? $"Checked {t:t}" : "Not checked yet";
    public string Note => Game.Note + (Game.InstallDir is { } d ? $"\n{d}" : "");

    private static Visibility Show(bool b) => b ? Visibility.Visible : Visibility.Collapsed;
    private static SolidColorBrush Brush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    /// <summary>The launcher's own icon from the installed program, so no logos are bundled.</summary>
    public static ImageSource? ExeIcon(string? exe)
    {
        if (exe == null || !File.Exists(exe)) return null;
        var info = new ShFileInfo();
        if (SHGetFileInfo(exe, 0, ref info, (uint)Marshal.SizeOf<ShFileInfo>(), 0x100) == IntPtr.Zero || info.Icon == IntPtr.Zero) return null;
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally { DestroyIcon(info.Icon); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref ShFileInfo info, uint size, uint flags);
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
}
