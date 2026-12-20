using System.Text;

namespace Blackbox.Core;

/// <summary>A short, quiet two-note chime, generated here so there is no sound file to ship.</summary>
public static class Chime
{
    private const int Rate = 44100;

    /// <summary>An incoming call: a slow, airy harp chord that rises and hangs in the air. Played on a loop.</summary>
    public static byte[] Ringtone()
    {
        var samples = new short[Rate * 5];
        var mix = new double[samples.Length];
        // D major with an added ninth, one note after another, each ringing on into the next
        foreach (var (frequency, start) in new[] { (293.66, 0.0), (440.0, 0.22), (587.33, 0.44), (739.99, 0.66), (880.0, 0.88), (1318.51, 1.25) })
            for (var i = (int)(start * Rate); i < mix.Length; i++)
            {
                var t = (double)i / Rate - start;
                // a soft swell in, a long glow out, silent again before the loop comes round
                var envelope = (1 - Math.Exp(-t / 0.09)) * Math.Exp(-t * 1.15) * Math.Min(1, (mix.Length - i) / (Rate * 0.8));
                var shimmer = 1 + 0.12 * Math.Sin(2 * Math.PI * 4.2 * t);
                // two voices a hair apart give it the choir-like width; the octave above adds air
                mix[i] += envelope * shimmer * (Math.Sin(2 * Math.PI * frequency * t) + Math.Sin(2 * Math.PI * frequency * 1.003 * t)
                    + 0.18 * Math.Sin(2 * Math.PI * frequency * 2 * t));
            }
        var loudest = mix.Max(Math.Abs);
        for (var i = 0; i < mix.Length; i++) samples[i] = (short)(mix[i] / loudest * 6500);
        return File(samples);
    }

    /// <summary>A new message: a soft, bright bell that rises and fades away, like a small choir note. Short enough not to get in the way.</summary>
    public static byte[] Ding()
    {
        var samples = new short[(int)(Rate * 3.2)];
        var mix = new double[samples.Length];
        // G5, then D6, then G6: slow, soft and low, each one glowing on into the next like a held choir note
        foreach (var (frequency, start, level) in new[] { (783.99, 0.0, 1.0), (1174.66, 0.3, 0.85), (1567.98, 0.62, 0.6) })
            for (var i = (int)(start * Rate); i < mix.Length; i++)
            {
                var t = (double)i / Rate - start;
                var envelope = (1 - Math.Exp(-t / 0.06)) * Math.Exp(-t * 1.3) * Math.Min(1, (mix.Length - i) / (Rate * 0.6));
                var shimmer = 1 + 0.08 * Math.Sin(2 * Math.PI * 3.5 * t);
                mix[i] += level * envelope * shimmer * (Math.Sin(2 * Math.PI * frequency * t) + 0.9 * Math.Sin(2 * Math.PI * frequency * 1.003 * t)
                    + 0.12 * Math.Sin(2 * Math.PI * frequency * 2 * t));
            }
        var loudest = mix.Max(Math.Abs);
        for (var i = 0; i < mix.Length; i++) samples[i] = (short)(mix[i] / loudest * 3000);
        return File(samples);
    }

    public static byte[] Wave()
    {
        var samples = new short[Rate * 6 / 10];
        foreach (var (frequency, start) in new[] { (880.0, 0.0), (1318.5, 0.11) })
            for (var i = (int)(start * Rate); i < samples.Length; i++)
            {
                var t = (double)i / Rate - start;
                // A quick fade in and a long fade out keep it free of clicks.
                var envelope = Math.Min(1, t / 0.012) * Math.Exp(-t * 9) * Math.Min(1, (samples.Length - i) / (Rate * 0.05));
                samples[i] += (short)(Math.Sin(2 * Math.PI * frequency * t) * envelope * 4200);
            }

        return File(samples);
    }

    private static byte[] File(short[] samples)
    {
        using var memory = new MemoryStream();
        using var w = new BinaryWriter(memory, Encoding.ASCII);
        var bytes = samples.Length * 2;
        w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVEfmt "u8);
        w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(bytes);
        foreach (var sample in samples) w.Write(sample);
        w.Flush();
        return memory.ToArray();
    }
}
