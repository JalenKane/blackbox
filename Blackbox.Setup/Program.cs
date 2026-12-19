using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows;
using Microsoft.Win32;

namespace Blackbox.Setup;

/// <summary>Per-user installer and uninstaller. Needs no administrator rights.</summary>
public static class Program
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BLACKBOX";
    private static string DefaultDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "BLACKBOX");

    private static IEnumerable<string> Shortcuts() =>
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "BLACKBOX.lnk"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "BLACKBOX.lnk")
    ];

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            // "--extract <folder>" unpacks only: no shortcuts, registry or prompts.
            if (args is ["--extract", var folder]) { Extract(folder); return 0; }
            if (args is ["--uninstall"]) { Uninstall(); return 0; }
            Install();
            return 0;
        }
        catch (Exception e)
        {
            MessageBox.Show("Setup could not finish: " + e.Message, "BLACKBOX Setup");
            return 1;
        }
    }

    private static bool Running() => Process.GetProcessesByName("BLACKBOX").Length > 0;

    private static void Extract(string dir)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip")!;
        using var zip = new ZipArchive(stream);
        Directory.CreateDirectory(dir);
        zip.ExtractToDirectory(dir, true);
    }

    private static void Install()
    {
        if (MessageBox.Show($"Install BLACKBOX for your account?\n\n{DefaultDir}", "BLACKBOX Setup", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        while (Running())
            if (MessageBox.Show("Close BLACKBOX first (right-click its tray icon → Exit), then press OK.", "BLACKBOX Setup", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;

        Extract(DefaultDir);
        var app = Path.Combine(DefaultDir, "BLACKBOX.exe");
        var setup = Path.Combine(DefaultDir, "Uninstall BLACKBOX.exe");
        File.Copy(Environment.ProcessPath!, setup, true);

        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        foreach (var link in Shortcuts())
        {
            var shortcut = shell.CreateShortcut(link);
            shortcut.TargetPath = app;
            shortcut.WorkingDirectory = DefaultDir;
            shortcut.Save();
        }
        using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", "BLACKBOX");
            key.SetValue("DisplayVersion", Assembly.GetExecutingAssembly().GetName().Version!.ToString(3));
            key.SetValue("DisplayIcon", app);
            key.SetValue("InstallLocation", DefaultDir);
            key.SetValue("UninstallString", $"\"{setup}\" --uninstall");
            key.SetValue("NoModify", 1);
        }
        var startup = MessageBox.Show("Start BLACKBOX in the background when Windows starts?", "BLACKBOX Setup", MessageBoxButton.YesNo) == MessageBoxResult.Yes;
        using (var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
        {
            if (startup) run.SetValue("BLACKBOX", $"\"{app}\" --background");
            else run.DeleteValue("BLACKBOX", false);
        }
        Process.Start(new ProcessStartInfo(app) { UseShellExecute = true });
    }

    private static void Uninstall()
    {
        if (MessageBox.Show("Remove BLACKBOX? Your profiles and play history are kept.", "BLACKBOX Setup", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        if (Running()) { MessageBox.Show("Close BLACKBOX first (right-click its tray icon → Exit).", "BLACKBOX Setup"); return; }

        var dir = DefaultDir;
        var app = Path.Combine(dir, "BLACKBOX.exe");
        if (File.Exists(app)) Process.Start(app, "--restore-devices").WaitForExit(15000);
        foreach (var link in Shortcuts()) File.Delete(link);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        using (var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true)) run?.DeleteValue("BLACKBOX", false);
        // This exe lives in the folder, so remove it after we exit. Only ever the fixed install folder.
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping -n 3 127.0.0.1 >nul & rmdir /s /q \"{dir}\"") { CreateNoWindow = true, UseShellExecute = false });
    }
}
