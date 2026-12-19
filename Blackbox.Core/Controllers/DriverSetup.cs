using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Blackbox.Core.Controllers;

/// <summary>
/// Installs a driver only when the user asks: fetches the latest release from the author's official
/// GitHub repository, checks its digital signature, then runs it so Windows shows its admin prompt.
/// </summary>
public static class DriverSetup
{
    public const string ViGEmRepo = "nefarius/ViGEmBus";
    public const string HidHideRepo = "nefarius/HidHide";

    public static async Task<string> Install(string repo)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("BLACKBOX-App");
        using var release = JsonDocument.Parse(await http.GetStringAsync($"https://api.github.com/repos/{repo}/releases/latest"));
        var asset = release.RootElement.GetProperty("assets").EnumerateArray()
            .Select(a => (Name: a.GetProperty("name").GetString()!, Url: a.GetProperty("browser_download_url").GetString()!))
            .FirstOrDefault(a => a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        if (asset.Url == null || !asset.Url.StartsWith($"https://github.com/{repo}/releases/download/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("No official installer was found in the latest release.");

        var dir = Directory.CreateTempSubdirectory("blackbox-driver-").FullName;
        var file = Path.Combine(dir, Path.GetFileName(asset.Name));
        await File.WriteAllBytesAsync(file, await http.GetByteArrayAsync(asset.Url));

        // Keep the file locked between the check and the launch.
        using var hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!IsSignedByNefarius(file)) throw new InvalidOperationException("The installer's signature could not be verified, so it was not run.");
        using var process = Process.Start(new ProcessStartInfo(file) { UseShellExecute = true, Verb = "runas" });
        if (process != null) await process.WaitForExitAsync();
        return "Installer finished. If the driver is still not detected, restart Windows.";
    }

    public static bool IsSignedByNefarius(string file)
    {
        try
        {
#pragma warning disable SYSLIB0057 // reads the Authenticode signer; trust is verified separately below
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(file));
#pragma warning restore SYSLIB0057
            return cert.Subject.Contains("Nefarius", StringComparison.OrdinalIgnoreCase) && Trusted(file);
        }
        catch (System.Security.Cryptography.CryptographicException) { return false; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfoT { public int Size; public string Path; public IntPtr File; public IntPtr Subject; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public int Size; public IntPtr Policy, Sip; public int Ui, Revocation, Union; public IntPtr File;
        public int StateAction; public IntPtr State, Url; public int Flags, Context; public IntPtr Signature;
    }

    [DllImport("wintrust.dll")] private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);

    private static bool Trusted(string path)
    {
        var info = new FileInfoT { Size = Marshal.SizeOf<FileInfoT>(), Path = path };
        var pointer = Marshal.AllocHGlobal(info.Size);
        try
        {
            Marshal.StructureToPtr(info, pointer, false);
            var data = new TrustData { Size = Marshal.SizeOf<TrustData>(), Ui = 2, Union = 1, File = pointer };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            return WinVerifyTrust(new IntPtr(-1), ref action, ref data) == 0;
        }
        finally
        {
            Marshal.DestroyStructure<FileInfoT>(pointer);
            Marshal.FreeHGlobal(pointer);
        }
    }
}
