namespace MiPdf.Graphics;

/// <summary>Numeric helpers for values read from files.</summary>
internal static class Numeric
{
    /// <summary>
    /// Clamps a value to a range read from a file, whose bounds may be the wrong way round or not finite
    /// (<see cref="Math.Clamp(double, double, double)"/> throws for a lower bound above the upper one).
    /// </summary>
    public static double Clamp(double value, double a, double b)
    {
        if (double.IsNaN(a) || double.IsNaN(b)) return value;
        return a <= b ? Math.Clamp(value, a, b) : Math.Clamp(value, b, a);
    }

    /// <summary>True if the pairs of a list of bounds (min, max, min, max, ...) are finite and in order.</summary>
    public static bool AreOrderedPairs(ReadOnlySpan<double> bounds)
    {
        for (int i = 0; i + 1 < bounds.Length; i += 2)
            if (!double.IsFinite(bounds[i]) || !double.IsFinite(bounds[i + 1]) || bounds[i] > bounds[i + 1]) return false;
        return true;
    }
}
