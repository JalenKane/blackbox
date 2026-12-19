using System.Text.Json;

namespace Blackbox.Core;

public sealed class CustomGame
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public string Exe { get; set; } = "";
    public string? Cover { get; set; }
}

/// <summary>Games the user added themselves, started straight from their program file.</summary>
public sealed class CustomProvider : Provider
{
    private readonly string _file;
    private readonly object _gate = new();

    public CustomProvider(string? file = null) => _file = file ?? Path.Combine(AppPaths.Data, "custom-games.json");

    public override Platform Platform => Platform.Custom;
    public override Launcher Find() => new(Platform, null, true, []);

    public List<CustomGame> Entries()
    {
        lock (_gate)
        {
            try { return File.Exists(_file) ? JsonSerializer.Deserialize<List<CustomGame>>(File.ReadAllText(_file)) ?? [] : []; }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                Log.Warn("Added games could not be read: " + e.Message);
                return [];
            }
        }
    }

    private void Write(List<CustomGame> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_file))!);
        File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(_file + ".tmp", _file, true);
    }

    public CustomGame Add(string title, string exe)
    {
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(exe))
            throw new InvalidDataException("Choose a program file (.exe) that exists on this PC.");
        lock (_gate)
        {
            var entries = Entries();
            var entry = entries.FirstOrDefault(e => e.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase));
            if (entry == null) entries.Add(entry = new CustomGame { Exe = exe });
            entry.Title = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(exe) : title.Trim();
            Write(entries);
            return entry;
        }
    }

    /// <summary>Takes it out of BLACKBOX only; nothing on disk is deleted.</summary>
    public void Remove(string id)
    {
        lock (_gate) Write(Entries().Where(e => e.Id != id).ToList());
    }

    public void SetCover(string id, string image)
    {
        lock (_gate)
        {
            var entries = Entries();
            if (entries.FirstOrDefault(e => e.Id == id) is not { } entry) return;
            var folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_file))!, "art");
            Directory.CreateDirectory(folder);
            // A new name each time, so the old picture is not served from the image cache.
            var copy = Path.Combine(folder, $"custom-{id}-{DateTime.UtcNow.Ticks}{Path.GetExtension(image)}");
            File.Copy(image, copy);
            entry.Cover = copy;
            Write(entries);
        }
    }

    public override IEnumerable<Game> Scan(List<UninstallEntry> uninstall) =>
        Entries().Where(e => File.Exists(e.Exe)).Select(e => new Game
        {
            Platform = Platform.Custom, Id = e.Id, Title = e.Title, InstallDir = Path.GetDirectoryName(e.Exe), LaunchData = e.Exe,
            Artwork = e.Cover != null && File.Exists(e.Cover) ? e.Cover : null, Install = InstallState.Installed,
            Note = "Added by you. BLACKBOX does not track updates for it."
        });

    protected override ActionResult Open(Game game, GameAction action, Launcher launcher)
    {
        if (game.LaunchData == null || !File.Exists(game.LaunchData)) return new(false, $"{game.Title}'s program file is no longer there.");
        Win.Open(game.LaunchData);
        return Opened($"Started {game.Title}.");
    }
}
