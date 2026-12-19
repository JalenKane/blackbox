namespace Blackbox.Core;

/// <summary>A key that moves the music volume to a chosen level.</summary>
public sealed class VolumePreset
{
    public int Percent { get; set; } = 50;
    public uint Modifiers { get; set; }
    public uint Key { get; set; }
}

public static class VolumeRamp
{
    /// <summary>One tick closer to the target. <paramref name="seconds"/> is the time from silent to full; 0 jumps.</summary>
    public static float Next(float current, float target, double seconds, double tickSeconds)
    {
        if (seconds <= 0) return target;
        var step = (float)(tickSeconds / seconds);
        return Math.Abs(target - current) <= step ? target : current + Math.Sign(target - current) * step;
    }
}

/// <summary>Every key STXCORE uses, so two things are never given the same one.</summary>
public static class UsedKeys
{
    /// <summary>Keys that live outside the app settings, such as the stream counters'.</summary>
    public static Func<IEnumerable<(object Owner, uint Modifiers, uint Key)>>? Extra { get; set; }

    public static bool Taken(AppSettings s, uint modifiers, uint key, object? mine = null)
    {
        if (key == 0) return false;
        var used = new List<(object Owner, uint Modifiers, uint Key)>
        {
            ("hide", s.HideModifiers, s.HideKey), ("clip", s.ClipModifiers, s.ClipKey), ("shot", s.ShotModifiers, s.ShotKey), ("stop", s.StopModifiers, s.StopKey),
            ("louder", s.VolumeUpModifiers, s.VolumeUpKey), ("quieter", s.VolumeDownModifiers, s.VolumeDownKey),
            ("play", s.PlayModifiers, s.PlayKey), ("next", s.NextModifiers, s.NextKey), ("previous", s.PreviousModifiers, s.PreviousKey)
        };
        used.AddRange(s.VolumePresets.Select(p => ((object)p, p.Modifiers, p.Key)));
        used.AddRange(s.Sounds.Select(p => ((object)p, p.Modifiers, p.Key)));
        used.AddRange(Extra?.Invoke() ?? []);
        return used.Any(u => !Equals(u.Owner, mine) && u.Modifiers == modifiers && u.Key == key);
    }
}
