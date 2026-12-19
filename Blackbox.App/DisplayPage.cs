using System.Windows;
using System.Windows.Controls;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

/// <summary>Screen colour presets and sliders.</summary>
public sealed class DisplayPage : ScrollViewer
{
    private readonly AppSettings _settings;
    private readonly ContentControl _body = new() { Focusable = false };
    private readonly TextBlock _note = Ui.Label("", 12, Ui.Warn);

    public DisplayPage(AppSettings settings)
    {
        _settings = settings;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Margin = new Thickness(26, 18, 8, 12);
        Content = Ui.Stack(Ui.Label("Display", 22, bold: true),
            Ui.Label("Changes your main screen's colours while STXCORE is running.", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 12)),
            _note, // here, not in the part that is rebuilt: an element can only have one parent
            _body);
        Render();
    }

    /// <summary>Puts the screen in the state the settings ask for.</summary>
    private DisplayColors? _forGame;

    /// <summary>Colours a running game asks for; null goes back to the person's own.</summary>
    public void UseForGame(DisplayColors? colors)
    {
        if (ReferenceEquals(colors, _forGame)) return;
        _forGame = colors;
        Apply();
    }

    public void Apply()
    {
        _note.Text = "";
        if (_forGame != null) Display.Apply(_forGame);
        else if (!_settings.DisplayOn) Display.Restore();
        else if (!Display.Apply(_settings.Display))
            _note.Text = "Windows didn't accept all of these changes. HDR screens and some drivers block them.";
    }

    private void Changed()
    {
        _settings.Save();
        Apply();
    }

    private void Render()
    {
        var c = _settings.Display;
        var presets = Ui.Row(Display.Presets.Select(p => (UIElement)Ui.Button(p.Name, () =>
        {
            _settings.Display = p.Colors.Copy();
            _settings.DisplayPreset = p.Name;
            _settings.DisplayOn = p.Name != "Normal";
            Changed();
            Render();
        }, _settings.DisplayPreset == p.Name, 38)).ToArray());

        UIElement Slide(string name, double value, double min, double max, Action<double> set, string format, double step) =>
            Ui.Slider(name, value, min, max, v =>
            {
                set(v);
                _settings.DisplayPreset = "Custom";
                _settings.DisplayOn = true;
                Changed();
            }, format, step);

        _body.Content = Ui.Stack(
            Ui.Card(Ui.Stack(Ui.Heading("Presets"), presets,
                Ui.Check("Use these colours", _settings.DisplayOn, v => { _settings.DisplayOn = v; Changed(); }),
                Ui.Label("Movie keeps dark scenes dark and makes colours stand out. See in the dark lifts shadows. Night is warmer and dimmer.", 11, Ui.Dim))),
            Ui.Card(Ui.Stack(Ui.Heading("Fine-tune"),
                Slide("Brightness", c.Brightness, -0.2, 0.2, v => c.Brightness = v, "+0%;-0%;0%", 0.01),
                Slide("Contrast", c.Contrast, 0.7, 1.4, v => c.Contrast = v, "P0", 0.01),
                Slide("Gamma (higher is lighter)", c.Gamma, 0.5, 2, v => c.Gamma = v, "0.00", 0.01),
                Slide("Colour strength", c.Saturation, 0, 2, v => c.Saturation = v, "P0", 0.01),
                Slide("Warmth", c.Warmth, 0, 1, v => c.Warmth = v, "P0", 0.01),
                Ui.Row(Ui.Button("Back to normal colours", () =>
                {
                    _settings.Display = new DisplayColors();
                    _settings.DisplayPreset = "Normal";
                    _settings.DisplayOn = false;
                    Changed();
                    Render();
                })))));
    }
}
