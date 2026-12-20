using System.Text;

namespace Blackbox.Core;

/// <summary>A short, quiet two-note chime, generated here so there is no sound file to ship.</summary>
public static class Chime
{
    private const int Rate = 44100;

    /// <summary>An incoming call: two rising three-note phrases, then a breath. Played on a loop.</summary>
    public static byte[] Ringtone()
    {
        var samples = new short[Rate * 3];
        foreach (var phrase in new[] { 0.0, 0.75 })
            foreach (var (frequency, after) in new[] { (659.3, 0.0), (830.6, 0.14), (987.8, 0.28) })
                for (var i = (int)((phrase + after) * Rate); i < (int)((phrase + after + 0.4) * Rate); i++)
                {
                    var t = (double)i / Rate - phrase - after;
                    var envelope = Math.Min(1, t / 0.012) * Math.Exp(-t * 7) * Math.Min(1, (0.4 - t) / 0.03);
                    samples[i] += (short)Math.Clamp(Math.Sin(2 * Math.PI * frequency * t) * envelope * 6000, -6000, 6000);
                }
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
