using System.Diagnostics;
using System.IO.Compression;
using System.IO.Pipes;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace Blackbox.Core;

public enum ClipResolution { Screen, P1080, P1440, P2160 }
public enum ClipQuality { Standard, High, Maximum }

public sealed record ClipOptions(int Seconds, int Fps, ClipResolution Resolution, ClipQuality Quality, bool Audio, bool Mic = false, string Screen = "");

/// <summary>A screen on this PC, in real pixels whatever the display scaling is.</summary>
public sealed record ScreenInfo(string Device, IntPtr Handle, int Index, bool Primary, int X, int Y, int Width, int Height, int Hz)
{
    public bool Portrait => Height > Width;

    public static List<ScreenInfo> All()
    {
        var found = new List<ScreenInfo>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, IntPtr _, IntPtr _) =>
        {
            var info = new MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref info)) return true;
            var dc = CreateDC(null, info.Device, null, IntPtr.Zero);
            var (w, h, hz) = (GetDeviceCaps(dc, 118), GetDeviceCaps(dc, 117), GetDeviceCaps(dc, 116));
            DeleteDC(dc);
            found.Add(new(info.Device, monitor, found.Count, (info.Flags & 1) != 0, info.Left, info.Top, w, h, hz > 1 ? Recorder.Rounded(hz) : 0));
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>The chosen screen, or the main one if none was chosen or it has been unplugged.</summary>
    public static ScreenInfo? Find(string device)
    {
        var all = All();
        return all.FirstOrDefault(s => s.Device == device) ?? all.FirstOrDefault(s => s.Primary) ?? all.FirstOrDefault();
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public int Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom;
        public uint Flags;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    private delegate bool Found(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, Found found, IntPtr data);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [System.Runtime.InteropServices.DllImport("gdi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "CreateDCW")] private static extern IntPtr CreateDC(string? driver, string device, string? output, IntPtr mode);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern int GetDeviceCaps(IntPtr dc, int index);
}

/// <summary>The FFmpeg program used for recording. Fetched only when the person asks.</summary>
public static class Ffmpeg
{
    private const string Asset = "ffmpeg-n8.1-latest-win64-lgpl-8.1.zip";
    public static string Exe => Path.Combine(AppPaths.Data, "ffmpeg", "ffmpeg.exe");
    public static bool Installed => File.Exists(Exe);

    /// <summary>The builds moved from BtbN's own account to the FFmpeg-Builds organisation; either address is theirs.</summary>
    public static bool IsOfficialUrl(string url) =>
        url.StartsWith("https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/", StringComparison.Ordinal)
        || url.StartsWith("https://github.com/BtbN/FFmpeg-Builds/releases/download/", StringComparison.Ordinal);

    /// <summary>Downloads the LGPL build from BtbN's GitHub releases and checks it against GitHub's checksum.</summary>
    public static Task Install(IProgress<string>? progress = null)
    {
        // the automatic download and the button share one run, so they never write the same file at once
        lock (Gate) return _running is { IsCompleted: false } ? _running : _running = Fetch(progress);
    }

    private static readonly object Gate = new();
    private static Task? _running;

    private static async Task Fetch(IProgress<string>? progress)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("STXCORE-App");
        using var release = JsonDocument.Parse(await http.GetStringAsync("https://api.github.com/repos/FFmpeg-Builds/FFmpeg-Builds/releases/latest"));
        var asset = release.RootElement.GetProperty("assets").EnumerateArray().FirstOrDefault(a => a.GetProperty("name").GetString() == Asset);
        if (asset.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("The recorder download is not available right now.");
        var url = asset.GetProperty("browser_download_url").GetString()!;
        var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
        if (digest?.StartsWith("sha256:") != true || !IsOfficialUrl(url))
            throw new InvalidOperationException("The recorder download could not be verified, so it was not installed.");

        var temp = Path.Combine(Directory.CreateTempSubdirectory("blackbox-ffmpeg-").FullName, Asset);
        progress?.Report("Downloading recorder (163 MB)…");
        await using (var from = await http.GetStreamAsync(url))
        await using (var to = File.Create(temp)) await from.CopyToAsync(to);
        progress?.Report("Checking and unpacking…");
        await using (var check = File.OpenRead(temp))
            if (!Convert.ToHexString(await SHA256.HashDataAsync(check)).Equals(digest[7..], StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The download did not match its checksum.");
        Directory.CreateDirectory(Path.GetDirectoryName(Exe)!);
        using (var zip = ZipFile.OpenRead(temp))
            zip.Entries.First(e => e.FullName.EndsWith("/bin/ffmpeg.exe")).ExtractToFile(Exe, true);
        File.Delete(temp);
    }
}

/// <summary>
/// Keeps the last few minutes of the screen in short pieces on disk and joins them into a clip on request.
/// Uses Windows' desktop capture and the graphics card's encoder; nothing is injected into games.
/// </summary>
public sealed class Recorder : IDisposable
{
    private const int PieceSeconds = 2;
    private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(2.5);
    private readonly string _ffmpeg;
    private Process? _process;
    private LoopbackAudio? _audio, _mic;
    /// <summary>Where the microphone comes from.</summary>
    public Func<LoopbackAudio?> OpenMic { get; set; } = LoopbackAudio.TryOpenMicrophone;
    private string _buffer = "";
    private ClipOptions? _options;
    private ScreenInfo? _screen;
    private readonly Queue<string> _errors = new();

    public Recorder(string? ffmpeg = null) => _ffmpeg = ffmpeg ?? Ffmpeg.Exe;

    public bool Recording => _process is { HasExited: false };
    public string Problem { get; private set; } = "";

    public static (int W, int H)? Size(ClipResolution r) => r switch
    {
        ClipResolution.P1080 => (1920, 1080), ClipResolution.P1440 => (2560, 1440), ClipResolution.P2160 => (3840, 2160), _ => null
    };

    public static int Megabits(ClipOptions o)
    {
        var basis = o.Resolution switch { ClipResolution.P2160 => 60, ClipResolution.P1440 => 36, _ => 24 };
        var rate = o.Fps >= 120 ? 1.6 : o.Fps >= 60 ? 1.0 : 0.7;
        var quality = o.Quality switch { ClipQuality.Maximum => 1.8, ClipQuality.High => 1.3, _ => 1.0 };
        return (int)Math.Round(basis * rate * quality);
    }

    /// <summary>Approximate size of one saved clip, from the same bit rate the recorder asks for.</summary>
    public static int EstimateMegabytes(ClipOptions o) =>
        (int)Math.Round((Megabits(o) * 1_000_000.0 + (o.Audio || o.Mic ? 192_000 : 0)) * o.Seconds / 8 / 1_048_576);

    /// <summary>Never larger than the screen: enlarging adds no detail, only work that makes the clip stutter.</summary>
    public static ClipOptions Fit(ClipOptions o, int screenHeight) =>
        Size(o.Resolution) is var (_, h) && screenHeight > 0 && h >= screenHeight ? o with { Resolution = ClipResolution.Screen } : o;

    public static int ScreenHeight()
    {
        var screen = GetDC(IntPtr.Zero);
        try { return GetDeviceCaps(screen, 117); } // the real height, whatever the display scaling is
        finally { ReleaseDC(IntPtr.Zero, screen); }
    }

    /// <param name="windows">Windows Graphics Capture, which keeps up while a game has the graphics card busy.
    /// The other way, desktop duplication, is the fallback for PCs where that will not start.</param>
    public static List<string> Arguments(ClipOptions o, string encoder, string buffer, string? audioPipe, (int Rate, int Channels) audio,
        string? micPipe = null, (int Rate, int Channels) mic = default, bool windows = true, ScreenInfo? screen = null)
    {
        // the graphics card's own encoders take captured frames where they are; Windows' encoder needs them in main memory
        var onCard = encoder.EndsWith("nvenc") || encoder.EndsWith("amf");
        var size = Size(o.Resolution);
        if (screen is { Portrait: true } && size is var (wide, tall)) size = (tall, wide);
        string source;
        if (windows)
        {
            var which = screen is { Primary: false } ? $"hmonitor={(ulong)screen.Handle}" : "monitor_idx=0";
            source = $"gfxcapture={which}:max_framerate={o.Fps}";
            if (size is var (w, h)) source += $":width={w}:height={h}:resize_mode=scale_aspect";
            source += $",fps={o.Fps}";
            if (!onCard) source += ",hwdownload,format=bgra,format=nv12";
        }
        else
        {
            source = $"ddagrab=framerate={o.Fps}";
            if (screen is { Primary: false }) source += $":output_idx={screen.Index}";
            if (size is var (w, h)) source += $",hwdownload,format=bgra,scale={w}:{h}:flags=bilinear,format=nv12";
            else if (!onCard) source += ",hwdownload,format=bgra,format=nv12";
        }

        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-thread_queue_size", "512", "-f", "lavfi", "-i", source };
        var sounds = new[] { (Pipe: audioPipe, Format: audio), (Pipe: micPipe, Format: mic) }.Where(x => x.Pipe != null).ToList();
        foreach (var (pipeName, format) in sounds)
            args.AddRange(["-thread_queue_size", "1024", "-probesize", "32", "-analyzeduration", "0", "-f", "f32le", "-ar", format.Rate.ToString(), "-ac", format.Channels.ToString(), "-i", pipeName!]);
        // two sounds are mixed into one track, each at its own level
        if (sounds.Count == 2) args.AddRange(["-filter_complex", "[1:a]aresample=48000[game];[2:a]aresample=48000[voice];[game][voice]amix=inputs=2:duration=longest:normalize=0[sound]", "-map", "0:v", "-map", "[sound]"]);
        args.AddRange(["-c:v", encoder]);
        if (encoder.EndsWith("nvenc")) args.AddRange(["-preset", "p5", "-rc", "vbr", "-spatial-aq", "1", "-delay", "0", "-rc-lookahead", "0"]);
        else if (encoder.EndsWith("amf")) args.AddRange(["-quality", "quality"]);
        if (encoder.StartsWith("h264") && (encoder.EndsWith("nvenc") || encoder.EndsWith("amf"))) args.AddRange(["-profile:v", "high"]);
        var bits = $"{Megabits(o)}M";
        args.AddRange(["-b:v", bits, "-maxrate", $"{Megabits(o) * 3 / 2}M", "-bufsize", $"{Megabits(o) * 2}M", "-force_key_frames", $"expr:gte(t,n_forced*{PieceSeconds})"]);
        if (sounds.Count > 0) args.AddRange(["-c:a", "aac", "-b:a", "192k", "-ac", "2"]);
        args.AddRange(["-flush_packets", "1", "-muxdelay", "0", "-muxpreload", "0", "-max_interleave_delta", "300000", "-f", "segment", "-segment_format_options", "flush_packets=1", "-segment_time", PieceSeconds.ToString(), "-segment_format", "mpegts", "-reset_timestamps", "1",
            "-segment_wrap", (o.Seconds / PieceSeconds + 4).ToString(), Path.Combine(buffer, "piece%04d.ts")]);
        return args;
    }

    /// <summary>Windows reports whole numbers, one short of the usual rate for screens such as 74.99 Hz.</summary>
    public static int Rounded(int hz) => hz is 29 or 59 or 74 or 99 or 119 or 143 or 164 or 179 or 239 ? hz + 1 : hz;

    /// <summary>How often the main screen refreshes, or 0 when Windows does not say.</summary>
    public static int ScreenHz()
    {
        var screen = GetDC(IntPtr.Zero);
        try { var hz = GetDeviceCaps(screen, 116); return hz > 1 ? Rounded(hz) : 0; }
        finally { ReleaseDC(IntPtr.Zero, screen); }
    }

    /// <summary>Recording faster than the screen refreshes adds only repeats, unevenly spaced, which looks like stutter.</summary>
    public static int Rate(int chosen, int screenHz) => screenHz >= 50 ? Math.Min(chosen, screenHz) : chosen;

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern int GetDeviceCaps(IntPtr dc, int index);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern int D3DKMTSetProcessSchedulingPriorityClass(IntPtr process, int priority);

    /// <summary>A game can take all of the processor and graphics card, leaving the recorder waiting and the clip
    /// stuttering, so it is put ahead in both queues (as recording programs do).</summary>
    private static void PutFirstOnGraphics(Process process)
    {
        try
        {
            var status = D3DKMTSetProcessSchedulingPriorityClass(process.Handle, 4); // 4: high
            if (status != 0) Log.Warn($"Recorder: Windows did not raise its graphics priority (0x{status:X8}).");
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or EntryPointNotFoundException)
        {
            Log.Warn("Recorder priority: " + e.Message);
        }
    }

    public async Task<bool> Start(ClipOptions options, string folder)
    {
        Stop();
        var screen = ScreenInfo.Find(options.Screen);
        var hz = screen?.Hz ?? 0;
        options = Fit(options with { Fps = Rate(options.Fps, hz) }, screen == null ? 0 : Math.Min(screen.Width, screen.Height));
        _screen = screen;
        Log.Info($"Recorder: {options.Fps} frames a second, screen {hz} Hz");
        if (!File.Exists(_ffmpeg)) { Problem = "The recorder is not installed yet."; return false; }
        _options = options;
        _buffer = Path.Combine(folder, ".buffer");
        Directory.CreateDirectory(_buffer);
        foreach (var old in Directory.GetFiles(_buffer, "piece*.ts")) File.Delete(old);

        var first = options.Resolution == ClipResolution.P2160 ? "hevc_nvenc" : "h264_nvenc";
        // NVIDIA, then AMD, then Windows' own encoder, which every PC has.
        foreach (var windows in new[] { true, false })
            foreach (var encoder in new[] { first, "h264_amf", "h264_mf" })
            {
                if (!await Launch(options, encoder, windows)) continue;
                Problem = "";
                Log.Info($"Recorder: {(windows ? "window capture" : "desktop duplication")}, {encoder}, {options.Resolution}");
                return true;
            }
        Problem = "Recording could not start: " + string.Join(" ", _errors.TakeLast(2));
        Log.Warn(Problem);
        return false;
    }

    private async Task<bool> Launch(ClipOptions options, string encoder, bool windows)
    {
        _errors.Clear();
        _audio?.Dispose();
        _mic?.Dispose();
        _audio = options.Audio ? LoopbackAudio.TryOpen() : null;
        _mic = options.Mic ? OpenMic() : null;
        var (server, pipe, format) = Pipe(_audio);
        var (micServer, micPipe, micFormat) = Pipe(_mic);

        var psi = new ProcessStartInfo(_ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true };
        foreach (var a in Arguments(options, encoder, _buffer, pipe, format, micPipe, micFormat, windows, _screen)) psi.ArgumentList.Add(a);
        var process = Process.Start(psi)!;
        try { process.PriorityClass = ProcessPriorityClass.High; }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { Log.Warn("Recorder priority: " + e.Message); }
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (_errors) _errors.Enqueue(e.Data); };
        process.BeginErrorReadLine();
        _process = process;
        if (server != null) _ = _audio!.Feed(server);
        if (micServer != null) _ = _mic!.Feed(micServer);

        for (var i = 0; i < 30 && !process.HasExited; i++)
        {
            await Task.Delay(200);
            if (!Directory.EnumerateFiles(_buffer, "piece*.ts").Any(f => new FileInfo(f).Length > 0)) continue;
            PutFirstOnGraphics(process); // only works once it is using the graphics card
            return true;
        }
        if (!process.HasExited) return true;
        Stop();
        return false;
    }

    private static (NamedPipeServerStream? Server, string? Path, (int, int) Format) Pipe(LoopbackAudio? source)
    {
        if (source == null) return (null, null, (48000, 2));
        var name = "blackbox-audio-" + Guid.NewGuid().ToString("N");
        var server = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 1 << 20);
        return (server, @"\\.\pipe\" + name, (source.Rate, source.Channels));
    }

    /// <returns>Path of the saved clip.</returns>
    public async Task<string> Save(string folder, string name)
    {
        if (!Recording || _options == null) throw new InvalidOperationException("Recording is not running.");
        // what is on disk runs a little behind what is on screen, so give the moment that was asked for time to arrive
        await Task.Delay(SaveDelay);
        if (!Recording) throw new InvalidOperationException("Recording stopped before the clip was saved.");
        var keep = _options.Seconds / PieceSeconds + 2;
        var pieces = new DirectoryInfo(_buffer).GetFiles("piece*.ts").Where(f => f.Length > 0).OrderBy(f => f.LastWriteTimeUtc).ToList();
        pieces = pieces.Skip(Math.Max(0, pieces.Count - keep)).ToList();
        if (pieces.Count == 0) throw new InvalidOperationException("Nothing has been recorded yet.");

        // Copy first: the recorder keeps writing and will reuse the oldest file names.
        var work = Directory.CreateDirectory(Path.Combine(_buffer, "save-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var list = Path.Combine(work, "list.txt");
            var lines = new List<string>();
            foreach (var (piece, i) in pieces.Select((p, i) => (p, i)))
            {
                var copy = Path.Combine(work, $"{i:D4}.ts");
                await using (var from = new FileStream(piece.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                await using (var to = File.Create(copy)) await from.CopyToAsync(to);
                lines.Add($"file '{i:D4}.ts'");
            }
            await File.WriteAllLinesAsync(list, lines);
            Directory.CreateDirectory(folder);
            var output = Path.Combine(folder, $"{name} {DateTime.Now:yyyy-MM-dd HH-mm-ss}.mp4");
            var psi = new ProcessStartInfo(_ffmpeg) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-y", "-f", "concat", "-safe", "0", "-i", list, "-c", "copy", "-movflags", "+faststart", output })
                psi.ArgumentList.Add(a);
            using var join = Process.Start(psi)!;
            await join.WaitForExitAsync();
            if (join.ExitCode != 0 || !File.Exists(output)) throw new IOException("The clip could not be put together.");
            return output;
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { }
        }
    }

    public void Stop()
    {
        if (_process is { } p)
        {
            try
            {
                if (!p.HasExited) { p.StandardInput.Write('q'); p.StandardInput.Flush(); }
                if (!p.WaitForExit(3000)) p.Kill();
            }
            catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            p.Dispose();
            _process = null;
        }
        _audio?.Dispose();
        _mic?.Dispose();
        _audio = _mic = null;
    }

    /// <summary>A crash can leave the recorder running; only copies of our own program are stopped.</summary>
    public static void StopOrphans()
    {
        foreach (var p in Process.GetProcessesByName("ffmpeg"))
            using (p)
            {
                try { if (string.Equals(p.MainModule?.FileName, Ffmpeg.Exe, StringComparison.OrdinalIgnoreCase)) p.Kill(); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            }
    }

    public void Dispose() => Stop();
}
