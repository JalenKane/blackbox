using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Blackbox.Core;

namespace Blackbox.App;

/// <summary>
/// The app's small sounds, made here so there are no sound files to ship. MediaPlayer mixes them,
/// so a click never cuts off a ringtone or a message chime.
/// </summary>
internal static class UiSounds
{
    private const int Rate = 44100;
    private static readonly Dictionary<string, MediaPlayer> Players = [];
    private static int _played;

    public static Func<bool> Enabled = () => true;

    /// <summary>Each note: pitch in Hz, when it starts in seconds, how quickly it dies away.</summary>
    private static readonly Dictionary<string, (double Length, double Level, (double Pitch, double At, double Fade)[] Notes)> Sounds = new()
    {
        ["tap"] = (0.07, 2200, [(620, 0, 70)]),
        ["on"] = (0.14, 2600, [(587, 0, 45), (880, 0.05, 45)]),
        ["off"] = (0.14, 2600, [(880, 0, 45), (587, 0.05, 45)]),
        ["send"] = (0.18, 2600, [(660, 0, 30), (990, 0.045, 30)]),
        ["answer"] = (0.55, 4200, [(523.25, 0, 9), (659.25, 0.09, 9), (783.99, 0.18, 7)]),
        ["hangup"] = (0.5, 4200, [(659.25, 0, 10), (440, 0.13, 8)]),
    };

    /// <summary>Every button, switch and tick box in the app clicks, without each one having to ask.</summary>
    public static void Watch()
    {
        EventManager.RegisterClassHandler(typeof(ButtonBase), ButtonBase.ClickEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is RepeatButton) return; // slider tracks and scroll bars
            var name = sender is CheckBox box ? box.IsChecked == true ? "on" : "off" : "tap";
            var before = _played;
            // after the button's own work: if that made a sound of its own (answer, send), don't click over it
            Application.Current.Dispatcher.BeginInvoke(() => { if (_played == before) Play(name); }, DispatcherPriority.Background);
        }));
    }

    public static void Play(string name)
    {
        _played++;
        if (!Enabled()) return;
        try
        {
            if (!Players.TryGetValue(name, out var player))
            {
                var folder = Path.Combine(AppPaths.Data, "sounds");
                Directory.CreateDirectory(folder);
                var file = Path.Combine(folder, name + ".wav");
                File.WriteAllBytes(file, Make(name));
                player = new MediaPlayer();
                player.Open(new Uri(file));
                Players[name] = player;
            }
            player.Stop();
            player.Play();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { Log.Warn("Sound: " + e.Message); }
    }

    private static byte[] Make(string name)
    {
        var (length, level, notes) = Sounds[name];
        var count = (int)(length * Rate);
        using var memory = new MemoryStream();
        using var w = new BinaryWriter(memory, Encoding.ASCII);
        w.Write("RIFF"u8); w.Write(36 + count * 2); w.Write("WAVEfmt "u8);
        w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(count * 2);
        for (var i = 0; i < count; i++)
        {
            double sum = 0;
            foreach (var (pitch, at, fade) in notes)
            {
                var t = (double)i / Rate - at;
                // a short swell in and fade out keep it free of clicks and harshness
                if (t >= 0) sum += Math.Sin(2 * Math.PI * pitch * t) * Math.Min(1, t / 0.006) * Math.Exp(-t * fade);
            }
            w.Write((short)(sum * level * Math.Min(1, (count - i) / (Rate * 0.02))));
        }
        w.Flush();
        return memory.ToArray();
    }
}
