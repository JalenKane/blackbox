using System.Text.Json;
using System.Text.Json.Serialization;

namespace Blackbox.Core.Controllers;

public enum CurveType { Linear, Aggressive, Relaxed, Custom }
public enum DeadzoneShape { Circle, Square, Cross, SnapCross, Hybrid, Hexagon, Squircle }
public enum VirtualType { Auto, Xbox, PlayStation }
public enum BindKind { Pad, Key, Mouse }
public enum GyroMode { Off, Always, WhileHeld, Toggle }

/// <summary>One output of a physical button: a virtual pad button, a virtual key code or a mouse button (0 left, 1 right, 2 middle).</summary>
public sealed record Binding(BindKind Kind, int Code);

public sealed class StickSettings
{
    public double Inner { get; set; } = 0.08;
    public double Outer { get; set; } = 0.02;
    public double Sensitivity { get; set; } = 1;
    public double AntiDeadzone { get; set; }
    public CurveType Curve { get; set; } = CurveType.Linear;
    public double CustomExponent { get; set; } = 1.3;
    public DeadzoneShape Shape { get; set; } = DeadzoneShape.Circle;
}

public sealed class TriggerSettings
{
    public double Deadzone { get; set; } = 0.02;
    public double Sensitivity { get; set; } = 1;
}

public sealed class GyroSettings
{
    public GyroMode Mode { get; set; } = GyroMode.Off;
    public Pad Activator { get; set; } = Pad.LT;
    public double Sensitivity { get; set; } = 1;
    public bool InvertX { get; set; }
    public bool InvertY { get; set; }
}

public sealed class Tuning
{
    public StickSettings LeftStick { get; set; } = new();
    public StickSettings RightStick { get; set; } = new();
    public TriggerSettings LeftTrigger { get; set; } = new();
    public TriggerSettings RightTrigger { get; set; } = new();
}

public sealed class Profile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New profile";
    public Tuning Tuning { get; set; } = new();
    public bool SwapSticks { get; set; }
    /// <summary>The controller's light while this profile is on, as #RRGGBB; empty leaves it alone.</summary>
    public string LightBar { get; set; } = "";
    /// <summary>How strong the game's vibration is, 0 (off) to 1.</summary>
    public double Vibration { get; set; } = 1;
    /// <summary>Only remapped buttons are stored. An empty list disables the button.</summary>
    public Dictionary<Pad, List<Binding>> Map { get; set; } = [];
    public GyroSettings Gyro { get; set; } = new();
    /// <summary>Hold-to-repeat buttons and their repeat interval in milliseconds.</summary>
    public Dictionary<Pad, int> Turbo { get; set; } = [];
    public List<Macro> Macros { get; set; } = [];
}

public sealed class Preset
{
    public string Name { get; set; } = "";
    public Tuning Tuning { get; set; } = new();

    private static Preset Make(string name, double inner, double outer, CurveType curve, double sens, double trigger)
    {
        StickSettings Stick() => new() { Inner = inner, Outer = outer, Curve = curve, Sensitivity = sens };
        TriggerSettings Trig() => new() { Deadzone = trigger };
        return new() { Name = name, Tuning = new() { LeftStick = Stick(), RightStick = Stick(), LeftTrigger = Trig(), RightTrigger = Trig() } };
    }

    public static readonly Preset[] BuiltIn =
    [
        Make("Default", 0.08, 0.02, CurveType.Linear, 1, 0.02),
        Make("Competitive", 0.05, 0.05, CurveType.Linear, 1.1, 0),
        Make("FPS", 0.06, 0.03, CurveType.Relaxed, 1, 0),
        Make("Racing", 0.10, 0.02, CurveType.Relaxed, 1, 0.04),
        Make("Casual", 0.14, 0.05, CurveType.Linear, 1, 0.08),
        Make("Precision", 0.05, 0.01, CurveType.Relaxed, 0.9, 0.02)
    ];
}

public sealed class ControllerConfig
{
    public List<Profile> Profiles { get; set; } = [];
    public string DefaultProfileId { get; set; } = "";
    /// <summary>Game key (platform:id) to profile id.</summary>
    public Dictionary<string, string> Assignments { get; set; } = [];
    public List<Preset> UserPresets { get; set; } = [];
    public bool AutoSwitch { get; set; } = true;
    public bool Notifications { get; set; } = true;
    public bool HidePhysical { get; set; } = true;
    /// <summary>Keep the virtual controller plugged in while STXCORE is open. Some games only see pads present at launch.</summary>
    public bool KeepConnected { get; set; } = true;
    /// <summary>Which controller games see. Auto matches the physical one.</summary>
    public VirtualType VirtualType { get; set; } = VirtualType.Auto;
}

public sealed class ProfileStore
{
    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly string _file;
    public ControllerConfig Config { get; private set; } = new();
    public string? LoadWarning { get; private set; }
    public event Action? Changed;

    public ProfileStore(string? file = null)
    {
        _file = file ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BLACKBOX", "controller.json");
        try
        {
            if (File.Exists(_file)) Config = JsonSerializer.Deserialize<ControllerConfig>(File.ReadAllText(_file), Json) ?? new();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            try { File.Copy(_file, _file + ".bad", true); } catch (IOException) { }
            LoadWarning = "Controller settings could not be read. A copy was kept and defaults were loaded.";
        }
        foreach (var p in Config.Profiles) Sanitize(p);
        if (Config.Profiles.Count == 0) Config.Profiles.Add(new Profile { Name = "Default" });
        if (Config.Profiles.All(p => p.Id != Config.DefaultProfileId)) Config.DefaultProfileId = Config.Profiles[0].Id;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_file))!);
        File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(Config, Json));
        File.Move(_file + ".tmp", _file, true);
        Changed?.Invoke();
    }

    public Profile Default => Config.Profiles.First(p => p.Id == Config.DefaultProfileId);
    public Profile? Find(string? id) => Config.Profiles.FirstOrDefault(p => p.Id == id);
    public Profile ForGame(string gameKey) => Find(Config.Assignments.GetValueOrDefault(gameKey)) ?? Default;

    public void Assign(string gameKey, string? profileId)
    {
        if (profileId == null) Config.Assignments.Remove(gameKey);
        else Config.Assignments[gameKey] = profileId;
        Save();
    }

    public Profile Add(Profile profile)
    {
        profile.Name = Unique(profile.Name);
        Config.Profiles.Add(profile);
        Save();
        return profile;
    }

    public Profile Duplicate(Profile source)
    {
        var copy = Clone(source);
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = source.Name + " copy";
        return Add(copy);
    }

    public bool Delete(Profile profile)
    {
        if (Config.Profiles.Count <= 1) return false;
        Config.Profiles.Remove(profile);
        if (Config.DefaultProfileId == profile.Id) Config.DefaultProfileId = Config.Profiles[0].Id;
        foreach (var key in Config.Assignments.Where(a => a.Value == profile.Id).Select(a => a.Key).ToList())
            Config.Assignments.Remove(key);
        Save();
        return true;
    }

    public void Export(Profile profile, string path) => File.WriteAllText(path, JsonSerializer.Serialize(profile, Json));

    public Profile Import(string path)
    {
        if (new FileInfo(path).Length > 256 * 1024) throw new InvalidDataException("That file is too large to be a profile.");
        Profile? p;
        try { p = JsonSerializer.Deserialize<Profile>(File.ReadAllText(path), Json); }
        catch (JsonException) { throw new InvalidDataException("That file is not a STXCORE controller profile."); }
        if (p == null) throw new InvalidDataException("That file is not a STXCORE controller profile.");
        Sanitize(p);
        p.Id = Guid.NewGuid().ToString("N");
        // someone else's file must not be able to type on this PC until its owner has looked and switched it on
        foreach (var m in p.Macros.Where(m => m.TypesKeys)) m.Enabled = false;
        return Add(p);
    }

    public static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Json), Json)!;

    private string Unique(string name)
    {
        var result = name;
        for (var i = 2; Config.Profiles.Any(p => p.Name == result); i++) result = $"{name} {i}";
        return result;
    }

    private static double Clamp(double v, double min, double max) => double.IsFinite(v) ? Math.Clamp(v, min, max) : min;

    /// <summary>Imported or hand-edited files must never push values outside the supported ranges.</summary>
    public static void Sanitize(Profile p)
    {
        p.Vibration = Clamp(p.Vibration, 0, 1);
        p.Name = string.IsNullOrWhiteSpace(p.Name) ? "Profile" : p.Name.Trim()[..Math.Min(p.Name.Trim().Length, 60)];
        p.Tuning ??= new();
        p.Gyro ??= new();
        p.Map ??= [];
        p.Turbo ??= [];
        Macro.Sanitize(p);
        foreach (var key in p.Turbo.Keys.ToList()) p.Turbo[key] = Math.Clamp(p.Turbo[key], TurboGate.MinMs, TurboGate.MaxMs);
        foreach (var s in new[] { p.Tuning.LeftStick ??= new(), p.Tuning.RightStick ??= new() })
        {
            if (!Enum.IsDefined(s.Shape)) s.Shape = DeadzoneShape.Circle;
            if (s.Shape == DeadzoneShape.Cross) s.Shape = DeadzoneShape.Square; // the old "Square" choice
            s.Inner = Clamp(s.Inner, 0, 0.6);
            s.Outer = Clamp(s.Outer, 0, 0.9);
            s.Sensitivity = Clamp(s.Sensitivity, 0.25, 2);
            s.AntiDeadzone = Clamp(s.AntiDeadzone, 0, 0.5);
            s.CustomExponent = Clamp(s.CustomExponent, 0.3, 3);
        }
        foreach (var t in new[] { p.Tuning.LeftTrigger ??= new(), p.Tuning.RightTrigger ??= new() })
        {
            t.Deadzone = Clamp(t.Deadzone, 0, 0.6);
            t.Sensitivity = Clamp(t.Sensitivity, 0.5, 3);
        }
        p.Gyro.Sensitivity = Clamp(p.Gyro.Sensitivity, 0.1, 5);
        foreach (var key in p.Map.Keys.ToList())
            p.Map[key] = (p.Map[key] ?? []).Where(b => b != null && b.Code >= 0 && b.Code <= (b.Kind switch
            {
                BindKind.Pad => (int)Pad.Mute,
                BindKind.Key => 254,
                _ => 2
            })).Take(4).ToList();
    }
}
