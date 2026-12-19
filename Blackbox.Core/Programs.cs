using System.Reflection;

namespace Blackbox.Core;

public sealed record InstalledProgram(string Name, string Exe);

/// <summary>Programs that have a Start menu or desktop shortcut: what a person would recognise as installed.</summary>
public static class InstalledPrograms
{
    public static List<InstalledProgram> List()
    {
        var found = new Dictionary<string, InstalledProgram>(StringComparer.OrdinalIgnoreCase);
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null) return [];
        var shell = Activator.CreateInstance(shellType)!;
        foreach (var folder in new[]
                 {
                     Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.Programs,
                     Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory
                 })
        {
            var root = Environment.GetFolderPath(folder);
            if (!Directory.Exists(root)) continue;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            foreach (var link in Directory.EnumerateFiles(root, "*.lnk", options))
            {
                try
                {
                    var shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, [link])!;
                    var target = (string?)shortcut.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, shortcut, null);
                    var name = Path.GetFileNameWithoutExtension(link);
                    if (target != null && IsCandidate(name, target) && File.Exists(target)) found.TryAdd(target, new(name, target));
                }
                catch (Exception e) when (e is TargetInvocationException or System.Runtime.InteropServices.COMException) { } // a broken shortcut
            }
        }
        return found.Values.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Leaves out uninstallers, help links, Windows' own tools and STXCORE itself.</summary>
    public static bool IsCandidate(string name, string exe)
    {
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
        var text = (name + " " + Path.GetFileNameWithoutExtension(exe)).ToLowerInvariant();
        if (new[] { "uninstall", "unins0", "readme", "documentation", "release notes", "website", "blackbox", "stxcore" }.Any(text.Contains)) return false;
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return windows.Length == 0 || !exe.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase);
    }
}

public static class FolderSize
{
    /// <summary>Unreal games are sometimes known only by the folder of their program; measure the whole game.</summary>
    public static string GameRoot(string installDir)
    {
        var dir = installDir.TrimEnd('\\');
        const string binaries = @"\Binaries\Win64";
        if (!dir.EndsWith(binaries, StringComparison.OrdinalIgnoreCase)) return dir;
        dir = dir[..^binaries.Length];
        // e.g. ...\Fortnite\FortniteGame: the engine sits beside it, one level up
        var parent = Path.GetDirectoryName(dir);
        return parent != null && dir.EndsWith("Game", StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(parent) != null ? parent : dir;
    }

    /// <summary>Total bytes under a folder; anything unreadable is skipped. Links are not followed.</summary>
    public static long Of(string folder)
    {
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            return new DirectoryInfo(folder).EnumerateFiles("*", options).Sum(f => f.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }
}
