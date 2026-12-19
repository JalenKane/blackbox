using System.Diagnostics;
using Microsoft.Win32;

namespace Blackbox.Core;

/// <summary>Valve KeyValues parser (libraryfolders.vdf, appmanifest_*.acf).</summary>
public sealed class Vdf
{
    public Dictionary<string, object> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string? Str(string key) => Values.TryGetValue(key, out var v) ? v as string : null;
    public long Long(string key) => long.TryParse(Str(key), out var n) ? n : 0;
    public Vdf? Child(string key) => Values.TryGetValue(key, out var v) ? v as Vdf : null;

    public static Vdf Parse(string text)
    {
        var i = 0;
        return ReadBody(text, ref i);
    }

    private static Vdf ReadBody(string s, ref int i)
    {
        var node = new Vdf();
        while (true)
        {
            var key = Token(s, ref i, out var brace);
            if (key == null || brace == '}') return node;
            var value = Token(s, ref i, out var b2);
            if (b2 == '{') node.Values[key] = ReadBody(s, ref i);
            else if (value != null) node.Values[key] = value;
            else return node;
        }
    }

    private static string? Token(string s, ref int i, out char brace)
    {
        brace = '\0';
        while (i < s.Length)
        {
            var c = s[i];
            if (c == '{' || c == '}') { brace = c; i++; return c.ToString(); }
            if (c == '"')
            {
                var sb = new System.Text.StringBuilder();
                for (i++; i < s.Length && s[i] != '"'; i++)
                {
                    if (s[i] == '\\' && i + 1 < s.Length) i++;
                    sb.Append(s[i]);
                }
                i++;
                return sb.ToString();
            }
            i++;
        }
        return null;
    }
}

public sealed record UninstallEntry(string Key, string Name, string? Publisher, string? Location, string? Version,
    string? UninstallString, string? Icon, string? EpicAppId);

public static class Win
{
    public static string? Reg(RegistryHive hive, string path, string name)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var key = root.OpenSubKey(path);
                if (key?.GetValue(name) is { } v) return v.ToString();
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
        return null;
    }

    public static IEnumerable<(string Name, Func<string, string?> Get)> SubKeys(RegistryHive hive, string path)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var key = root.OpenSubKey(path);
            if (key == null) continue;
            foreach (var name in key.GetSubKeyNames())
            {
                if (!seen.Add(name)) continue;
                using var sub = key.OpenSubKey(name);
                if (sub != null) yield return (name, v => sub.GetValue(v)?.ToString());
            }
        }
    }

    public static List<UninstallEntry> Uninstall()
    {
        var list = new List<UninstallEntry>();
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            foreach (var (name, get) in SubKeys(hive, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"))
                if (get("DisplayName") is { Length: > 0 } display)
                    list.Add(new(name, display, get("Publisher"), get("InstallLocation")?.Trim('"'), get("DisplayVersion"),
                        get("UninstallString"), get("DisplayIcon"), get("EpicAppId")));
        return list;
    }

    /// <summary>Executable registered for a URI scheme, if it exists on disk.</summary>
    public static string? ProtocolExe(string scheme)
    {
        var cmd = Reg(RegistryHive.ClassesRoot, $@"{scheme}\shell\open\command", "");
        if (string.IsNullOrWhiteSpace(cmd)) return null;
        var exe = cmd.StartsWith('"') ? cmd.Split('"')[1] : cmd.Split(" %")[0].Trim();
        return File.Exists(exe) ? exe : null;
    }

    public static string? ReadShared(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(fs);
            return r.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static bool HasContent(string? dir)
    {
        try { return !string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public static bool IsRunning(params string[] names)
    {
        foreach (var n in names)
        {
            var procs = Process.GetProcessesByName(n);
            var any = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            if (any) return true;
        }
        return false;
    }

    public static void Open(string target, params string[] args)
    {
        var psi = new ProcessStartInfo(target) { UseShellExecute = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (File.Exists(target)) psi.WorkingDirectory = Path.GetDirectoryName(target)!;
        Process.Start(psi)?.Dispose();
    }
}
