using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Blackbox.Core;

namespace Blackbox.App;

/// <summary>A small picture and the length of each clip, made once with the recorder's own FFmpeg.</summary>
public static class ClipPreviews
{
    private static readonly SemaphoreSlim OneAtATime = new(2);

    private static string Folder => Path.Combine(AppPaths.Data, "previews");
    private static string Base(string clip) => Path.Combine(Folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(clip.ToLowerInvariant())))[..24]);

    public static async Task<(ImageSource? Picture, string Length)> Get(FileInfo clip)
    {
        var name = Base(clip.FullName);
        var (picture, length) = (name + ".jpg", name + ".txt");
        await OneAtATime.WaitAsync();
        try
        {
            if (!clip.Exists) return (null, "");
            if (Ffmpeg.Installed && (!File.Exists(picture) || File.GetLastWriteTimeUtc(picture) < clip.LastWriteTimeUtc))
            {
                Directory.CreateDirectory(Folder);
                // one second in; a clip shorter than that gets its first frame
                var said = await Grab(clip.FullName, picture, "1");
                if (!File.Exists(picture)) said = await Grab(clip.FullName, picture, "0");
                if (Regex.Match(said, @"Duration: (\d+):(\d\d):(\d\d)") is { Success: true } m)
                {
                    var time = new TimeSpan(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
                    File.WriteAllText(length, time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss"));
                }
            }
            return (File.Exists(picture) ? Read(picture) : null, File.Exists(length) ? File.ReadAllText(length) : "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or NotSupportedException or OperationCanceledException)
        {
            Log.Warn("Clip preview: " + e.Message);
            return (null, "");
        }
        finally { OneAtATime.Release(); }
    }

    private static async Task<string> Grab(string clip, string picture, string at)
    {
        var start = new ProcessStartInfo(Ffmpeg.Exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in new[] { "-hide_banner", "-y", "-ss", at, "-i", clip, "-frames:v", "1", "-vf", "scale=420:-2", "-q:v", "4", picture }) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            var said = await process.StandardError.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token);
            return said;
        }
        finally { if (!process.HasExited) process.Kill(); }
    }

    private static ImageSource Read(string file)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(File.ReadAllBytes(file));
        image.EndInit();
        image.Freeze();
        return image;
    }

    /// <summary>Removes the previews of clips that are no longer there, so a deleted clip leaves no picture behind.</summary>
    public static void Keep(IEnumerable<string> clips)
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            var wanted = clips.Select(c => Path.GetFileName(Base(c))).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.GetFiles(Folder))
                if (!wanted.Contains(Path.GetFileNameWithoutExtension(file))) File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("Old previews: " + e.Message); }
    }
}
