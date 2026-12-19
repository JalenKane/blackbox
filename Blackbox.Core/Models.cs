namespace Blackbox.Core;

public enum Platform { Steam, Epic, Ubisoft, EA, Riot, Xbox, BattleNet, Gog, Custom }

public enum InstallState { NotInstalled, Installing, Installed }

public enum UpdateState { None, CheckRequired, UpToDate, UpdateAvailable, Updating }

public enum GameAction { Play, Install, Update }

public sealed class Game
{
    public required Platform Platform { get; init; }
    public required string Id { get; init; }
    public required string Title { get; init; }
    public InstallState Install { get; set; } = InstallState.NotInstalled;
    public UpdateState Update { get; set; } = UpdateState.None;
    public string? InstallDir { get; set; }
    public string? Version { get; set; }
    /// <summary>0..1, only when the launcher publishes real byte counts.</summary>
    public double? Progress { get; set; }
    /// <summary>Local file path or https URL.</summary>
    public string? Artwork { get; set; }
    /// <summary>What BLACKBOX can and cannot know about this game.</summary>
    public string Note { get; set; } = "";
    /// <summary>Platform-specific launch data (URI, exe path or package id).</summary>
    public string? LaunchData { get; set; }
    public string? StoreData { get; set; }
    public DateTime? LastChecked { get; set; }

    public string Key => $"{Platform}:{Id}".ToLowerInvariant();
    public static string Normalize(string title) => new(title.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    public static string PlatformName(Platform p) => p switch
    {
        Platform.Epic => "Epic Games",
        Platform.Ubisoft => "Ubisoft Connect",
        Platform.EA => "EA App",
        Platform.Riot => "Riot Client",
        Platform.Xbox => "Xbox / Microsoft Store",
        Platform.BattleNet => "Battle.net",
        Platform.Gog => "GOG Galaxy",
        Platform.Custom => "My games",
        _ => "Steam"
    };
}

public sealed record Launcher(Platform Platform, string? ExePath, bool Installed, string[] ProcessNames);

public sealed record ActionResult(bool Opened, string Message);
