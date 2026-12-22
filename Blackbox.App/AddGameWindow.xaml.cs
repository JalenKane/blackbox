using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Blackbox.Core;

namespace Blackbox.App;

public sealed class ProgramRow(string name, string exe) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Name { get; } = name;
    public string Exe { get; } = exe;
    private bool _checked;
    private ImageSource? _icon;
    public bool Checked { get => _checked; set { _checked = value; PropertyChanged?.Invoke(this, new(nameof(Checked))); } }
    public ImageSource? Icon { get => _icon; set { _icon = value; PropertyChanged?.Invoke(this, new(nameof(Icon))); } }
}

/// <summary>Pick games from the programs on this PC.</summary>
public partial class AddGameWindow : Window
{
    private readonly List<ProgramRow> _rows = [];
    private readonly HashSet<string> _already;
    private bool _descending;

    /// <summary>What the person chose; empty if cancelled.</summary>
    public List<InstalledProgram> Chosen { get; } = [];

    public AddGameWindow(IEnumerable<string> alreadyAdded, string? heading = null, string? subheading = null)
    {
        InitializeComponent();
        if (heading != null) Title = Heading.Text = heading;
        if (subheading != null) Subheading.Text = subheading;
        Studio.Ui.DarkTitle(this);
        _already = alreadyAdded.ToHashSet(StringComparer.OrdinalIgnoreCase);
        Loaded += async (_, _) => await Fill();
    }

    public Task Filled { get; private set; } = Task.CompletedTask;

    private Task Fill() => Filled = FillCore();

    private async Task FillCore()
    {
        List<InstalledProgram> programs;
        try { programs = await Task.Run(InstalledPrograms.List); }
        catch (Exception e) { Log.Warn("Could not list programs: " + e.Message); programs = []; }
        _rows.AddRange(programs.Where(p => !_already.Contains(p.Exe)).Select(p => new ProgramRow(p.Name, p.Exe)));
        Show();
        // Icons come in a few at a time so the list is usable straight away.
        foreach (var row in _rows.ToList())
        {
            row.Icon = Card.ExeIcon(row.Exe);
            await Dispatcher.Yield(DispatcherPriority.Background);
        }
    }

    private new void Show()
    {
        var term = Search.Text.Trim();
        var shown = _rows.Where(r => term.Length == 0 || r.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase)
                                     || r.Exe.Contains(term, StringComparison.OrdinalIgnoreCase));
        List.ItemsSource = (_descending ? shown.OrderByDescending(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            : shown.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)).ToList();
        Status.Text = List.Items.Count > 0 ? "" : "Nothing found. Use Browse to pick a file.";
        Count();
    }

    private void Count()
    {
        var n = _rows.Count(r => r.Checked);
        AddButton.IsEnabled = n > 0;
        AddButton.Content = n > 1 ? $"Add {n} Programs" : "Add Selected Programs";
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        Hint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Show();
    }

    private void Sort_Click(object sender, MouseButtonEventArgs e)
    {
        _descending = !_descending;
        NameHeader.Text = _descending ? "PROGRAM ▼" : "PROGRAM ▲";
        Show();
    }

    private void Toggle(object? item)
    {
        if (item is not ProgramRow row) return;
        row.Checked = !row.Checked;
        Count();
    }

    private void Row_Click(object sender, MouseButtonEventArgs e) => Toggle((sender as ListBoxItem)?.DataContext);

    private void List_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space) return;
        Toggle(List.SelectedItem);
        e.Handled = true;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Filter = "Programs and shortcuts|*.exe;*.lnk", DereferenceLinks = true, Multiselect = true };
        if (picker.ShowDialog(this) != true) return;
        foreach (var file in picker.FileNames.Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
        {
            var row = _rows.FirstOrDefault(r => r.Exe.Equals(file, StringComparison.OrdinalIgnoreCase));
            if (row == null) _rows.Add(row = new ProgramRow(Path.GetFileNameWithoutExtension(file), file) { Icon = Card.ExeIcon(file) });
            row.Checked = true;
        }
        Search.Text = "";
        Show();
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        Chosen.AddRange(_rows.Where(r => r.Checked).Select(r => new InstalledProgram(r.Name, r.Exe)));
        DialogResult = true;
    }
}
