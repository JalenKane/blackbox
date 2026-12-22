using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

/// <summary>The apps chosen to open whenever a game starts, however that game was started.</summary>
public partial class MainWindow
{
    private void OpenCompanions(string gameKey)
    {
        var apps = _settings.EveryGameApps.Concat(_settings.GameApps.GetValueOrDefault(gameKey) ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var path in apps)
        {
            try
            {
                if (!File.Exists(path)) { Log.Warn("Open with game: missing " + path); continue; }
                if (IsOpen(path)) continue;
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path)! })?.Dispose();
            }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException) { Log.Warn("Open with game: " + e.Message); }
        }
    }

    /// <summary>By process name, so an app that is already open is not started a second time.</summary>
    private static bool IsOpen(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && Type.GetTypeFromProgID("WScript.Shell") is { } shell)
        {
            try
            {
                dynamic link = ((dynamic)Activator.CreateInstance(shell)!).CreateShortcut(path);
                var target = Path.GetFileNameWithoutExtension((string)link.TargetPath);
                // updaters such as Discord's start the app under its own name, which is the shortcut's
                if (target.Length > 0 && !target.Equals("Update", StringComparison.OrdinalIgnoreCase)) name = target;
            }
            catch (Exception e) { Log.Warn("Reading shortcut: " + e.Message); }
        }
        var found = Process.GetProcessesByName(name);
        foreach (var process in found) process.Dispose();
        return found.Length > 0;
    }

    private UIElement CompanionCard(Game game)
    {
        var body = Studio.Ui.Stack();
        void Build()
        {
            body.Children.Clear();
            body.Children.Add(Studio.Ui.Heading("Also open these apps"));
            body.Children.Add(Studio.Ui.Label("They start when the game does. Apps already open are left alone.", 11, Studio.Ui.Dim));
            Section("With " + game.Title, _settings.GameApps.GetValueOrDefault(game.Key) ?? [],
                list => { if (list.Count == 0) _settings.GameApps.Remove(game.Key); else _settings.GameApps[game.Key] = list; });
            Section("With every game", _settings.EveryGameApps, list => _settings.EveryGameApps = list);
        }
        void Section(string title, List<string> apps, Action<List<string>> keep)
        {
            void Change(List<string> list) { keep(list); _settings.Save(); Build(); }
            body.Children.Add(Studio.Ui.Label(title, 12, bold: true, margin: new Thickness(0, 10, 0, 4)));
            foreach (var path in apps)
                body.Children.Add(Studio.Ui.Setting(Path.GetFileNameWithoutExtension(path),
                    Studio.Ui.Button("Remove", () => Change(apps.Where(a => a != path).ToList()))));
            body.Children.Add(Studio.Ui.Row(Studio.Ui.Button("+ Add app", () =>
            {
                var picker = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Choose apps to open",
                    Filter = "Apps and shortcuts|*.exe;*.lnk;*.url",
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                    DereferenceLinks = false, // a shortcut carries the arguments its app needs
                    Multiselect = true,
                };
                if (picker.ShowDialog() == true) Change(apps.Union(picker.FileNames, StringComparer.OrdinalIgnoreCase).ToList());
            })));
        }
        Build();
        return Studio.Ui.Card(body);
    }
}
