using System.Security.Cryptography;
using System.Text.Json;

namespace Blackbox.Core;

/// <summary>
/// Who may reach this PC from the phone. Kept in its own file on this PC only: never synced, backed up or restored,
/// so remote access can't switch itself on anywhere. The PC checks the PIN itself; the server never sees it.
/// </summary>
public sealed class RemoteAccess
{
    public const int Tries = 5;

    public bool Enabled { get; set; }
    public string Salt { get; set; } = "";
    public string Pin { get; set; } = "";
    public int Wrong { get; set; }
    public DateTime LockedUntil { get; set; }
    public List<string> Folders { get; set; } = [];

    private string _file = "";

    public static RemoteAccess Load(string? file = null)
    {
        file ??= Path.Combine(AppPaths.Data, "remote.json");
        RemoteAccess? read = null;
        try { if (File.Exists(file)) read = JsonSerializer.Deserialize<RemoteAccess>(File.ReadAllText(file)); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { Log.Warn("Remote settings: " + e.Message); }
        read ??= new RemoteAccess();
        read._file = file;
        return read;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, JsonSerializer.Serialize(this));
    }

    public static bool GoodPin(string pin) => pin.Length is >= 6 and <= 12 && pin.All(char.IsAsciiDigit);

    public void SetPin(string pin)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        Salt = Convert.ToBase64String(salt);
        Pin = Hash(pin, salt);
        Wrong = 0;
        LockedUntil = default;
    }

    private static string Hash(string pin, byte[] salt) =>
        Convert.ToBase64String(Rfc2898DeriveBytes.Pbkdf2(pin, salt, 200_000, HashAlgorithmName.SHA256, 32));

    /// <summary>Five wrong tries in a row lock it for 15 minutes, restarting the app included.</summary>
    public bool Check(string pin, DateTime now)
    {
        if (!Enabled || Pin.Length == 0 || now < LockedUntil) return false;
        var right = CryptographicOperations.FixedTimeEquals(
            Convert.FromBase64String(Pin), Convert.FromBase64String(Hash(pin, Convert.FromBase64String(Salt))));
        if (right) Wrong = 0;
        else if (++Wrong >= Tries) { Wrong = 0; LockedUntil = now.AddMinutes(15); }
        Save();
        return right;
    }

    /// <returns>The full path, only if it is one of the shared folders or inside one, without stepping out through a link.</returns>
    public string? Allowed(string path)
    {
        try
        {
            if (path.Length == 0 || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\")) return null;
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            foreach (var folder in Folders)
            {
                var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
                if (full.Equals(root, StringComparison.OrdinalIgnoreCase)) return full;
                var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
                if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                for (var step = full; step != null && step.Length > root.Length; step = Path.GetDirectoryName(step))
                    if ((File.Exists(step) || Directory.Exists(step)) && File.GetAttributes(step).HasFlag(FileAttributes.ReparsePoint)
                        && new FileInfo(step).LinkTarget != null) return null;
                return full;
            }
            return null;
        }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException) { return null; }
    }
}
