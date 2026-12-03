using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Test-only metadata beside the production path export. Samples the whole geometric footprint before
/// depth rejection: all nine current texels, the fast path's full 4x4 history block, or the slow path's nine clamped
/// bilinear footprints. Equal R8 values compare exactly after UNorm conversion. D is evaluated on uniform pairs.
/// The signs of red, green and blue carry uniform, different and D-released flags through half storage as -x-1.
/// Decode restores the original path and all 32 change bits before the common path reader sees them.</summary>
internal static class TemporalVisibilityFootprintExport
{
    internal static void ReportAndDecode(float[] colour, ITestOutputHelper output)
    {
        long checkedPixels = 0, uniform = 0, different = 0, dReleased = 0, equalReleased = 0;
        for (int p = 0; p < colour.Length / 4; p++)
        {
            bool both = Decode(colour, p * 4), differs = Decode(colour, p * 4 + 1), released = Decode(colour, p * 4 + 2);
            uint path = TemporalVisibilityProductionPaths.PathAt(colour, p);
            if ((path & (TemporalVisibilityProductionPaths.Fast | TemporalVisibilityProductionPaths.Slow)) == 0) continue;
            checkedPixels++;
            if (!both) continue;
            uniform++;
            if (differs) different++;
            if (released) { dReleased++; if (!differs) equalReleased++; }
        }
        string S(long n, long denominator) => TemporalVisibilityPathShareReadback.Share(n, denominator);
        output.WriteLine($"  whole R8 footprint among {checkedPixels} checked pixels: both uniform {uniform} "
            + $"({S(uniform, checkedPixels)}), same value {uniform - different} ({S(uniform - different, checkedPixels)}), "
            + $"different values {different} ({S(different, checkedPixels)})");
        output.WriteLine($"    D releases among uniform pairs {dReleased}/{uniform} ({S(dReleased, uniform)}), "
            + $"equal pairs {equalReleased}/{uniform - different} ({S(equalReleased, uniform - different)})");
    }

    static bool Decode(float[] colour, int at)
    {
        if (colour[at] >= 0) return false;
        colour[at] = -colour[at] - 1;
        return true;
    }
}
