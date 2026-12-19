using System.Text;

namespace Blackbox.Core;

/// <summary>A short, quiet two-note chime, generated here so there is no sound file to ship.</summary>
public static class Chime
{
    private const int Rate = 44100;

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
