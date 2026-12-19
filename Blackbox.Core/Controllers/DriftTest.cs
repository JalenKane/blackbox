namespace Blackbox.Core.Controllers;

/// <summary>How far a stick sits from the middle while nobody touches it.</summary>
public sealed record DriftResult(double Worst, double Average)
{
    public string Verdict => Worst < 0.03 ? "Healthy" : Worst < 0.08 ? "A little drift" : "Noticeable drift";

    /// <summary>The smallest inner deadzone that hides it, with 2% to spare.</summary>
    public double Deadzone => Math.Min(0.6, (Math.Ceiling(Worst * 100 - 1e-4) + 2) / 100);
}

/// <summary>Collects raw stick positions for a few seconds while the controller rests.</summary>
public sealed class DriftTest
{
    /// <summary>Further out than this is a thumb, not drift.</summary>
    private const double Touched = 0.35;
    private double _leftWorst, _leftSum, _rightWorst, _rightSum;

    public int Samples { get; private set; }
    public bool Moved { get; private set; }

    public void Add(float lx, float ly, float rx, float ry)
    {
        double left = Math.Sqrt(lx * lx + ly * ly), right = Math.Sqrt(rx * rx + ry * ry);
        if (left > Touched || right > Touched) { Moved = true; return; }
        Samples++;
        (_leftWorst, _leftSum) = (Math.Max(_leftWorst, left), _leftSum + left);
        (_rightWorst, _rightSum) = (Math.Max(_rightWorst, right), _rightSum + right);
    }

    public DriftResult Left => new(_leftWorst, Samples == 0 ? 0 : _leftSum / Samples);
    public DriftResult Right => new(_rightWorst, Samples == 0 ? 0 : _rightSum / Samples);
}
