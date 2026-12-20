using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows;
using Microsoft.Win32;
using Blackbox.App;
using Blackbox.Core;

namespace Blackbox.Setup;

/// <summary>Per-user installer and uninstaller. Needs no administrator rights.</summary>
public static class Program
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BLACKBOX";
    private static string DefaultDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "BLACKBOX");

    private static IEnumerable<string> Shortcuts() =>
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "STXCORE.lnk"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "STXCORE.lnk")
    ];

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            // "--extract <folder>" unpacks only: no shortcuts, registry or prompts.
            if (args is ["--extract", var folder]) { Extract(folder); return 0; }
            if (args is ["--uninstall"]) { Uninstall(); return 0; }
            // "--preview <png>" draws the first-install dialog, for checking the design.
            if (args is ["--preview", var png])
            {
                Dialog.Capture(Dialog.Build("Install STXCORE?", "It installs for your account only and needs no administrator rights.", "Install", "Cancel", false), png);
                return 0;
            }
            Install();
            return 0;
        }
        catch (Exception e)
        {
            Dialog.Info(e.Message, "Setup could not finish");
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
        // An update asks nothing: the choices made at first install stay as they are.
        var updating = File.Exists(Path.Combine(DefaultDir, "BLACKBOX.exe"));
        if (!updating && !Dialog.Ask("Install STXCORE?", "It installs for your account only and needs no administrator rights.", "Install", "Cancel")) return;

        // The app closes itself just after starting an update, so give it time.
        for (var i = 0; i < 40 && Running(); i++) Thread.Sleep(500);
        while (Running())
            if (!Dialog.Ask("STXCORE is still open", "Right-click its tray icon and choose Exit, then continue.", "Continue", "Cancel")) return;

        Extract(DefaultDir);
        var app = Path.Combine(DefaultDir, "BLACKBOX.exe");
        var setup = Path.Combine(DefaultDir, "Uninstall STXCORE.exe");
        File.Copy(Environment.ProcessPath!, setup, true);
        RemoveOldNames();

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
            key.SetValue("DisplayName", "STXCORE");
            key.SetValue("DisplayVersion", Assembly.GetExecutingAssembly().GetName().Version!.ToString(3));
            key.SetValue("DisplayIcon", app);
            key.SetValue("InstallLocation", DefaultDir);
            key.SetValue("UninstallString", $"\"{setup}\" --uninstall");
            key.SetValue("NoModify", 1);
        }
        using (var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
        {
            var startup = updating ? run.GetValue("BLACKBOX") != null
                : Dialog.Ask("Start with Windows?", "STXCORE can start quietly in the background when you sign in. You can change this later under System.", "Yes, start it", "No");
            if (startup) run.SetValue("BLACKBOX", $"\"{app}\" --background");
            else run.DeleteValue("BLACKBOX", false);
        }
        // Only on a first install; the Captures page offers it later too.
        if (!updating && !SpeechSetup.Installed
            && Dialog.Ask("Add voice commands?", "To say \"core clip that\", Windows needs its English speech recognition. Windows will download it and ask for permission.", "Add it", "Not now")
            && !SpeechSetup.Install().GetAwaiter().GetResult())
            Dialog.Info("You can try again from the Captures page.", "Speech recognition was not added");
        Process.Start(new ProcessStartInfo(app) { UseShellExecute = true });
        // If it did not stay open (an old copy still shutting down held the single-instance lock), start it once more.
        Thread.Sleep(4000);
        if (!Running()) Process.Start(new ProcessStartInfo(app) { UseShellExecute = true });
    }

    /// <summary>Shortcuts and the uninstaller from before the app was renamed.</summary>
    private static void RemoveOldNames()
    {
        foreach (var link in Shortcuts()) File.Delete(Path.Combine(Path.GetDirectoryName(link)!, "BLACKBOX.lnk"));
        File.Delete(Path.Combine(DefaultDir, "Uninstall BLACKBOX.exe"));
    }

    private static void Uninstall()
    {
        if (!Dialog.Ask("Remove STXCORE?", "Your profiles and play history are kept.", "Remove", "Cancel", careful: true)) return;
        if (Running()) { Dialog.Info("Right-click the tray icon and choose Exit, then uninstall again.", "STXCORE is still open"); return; }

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
