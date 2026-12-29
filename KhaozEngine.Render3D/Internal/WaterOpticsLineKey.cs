using R = KhaozEngine.Render3D.Internal.WaterOpticsExact;

namespace KhaozEngine.Render3D.Internal;

/// <summary>A projected supporting line keyed by slope and intercept, or by X for a vertical line.</summary>
internal readonly record struct WaterOpticsLineKey(bool Vertical, R Slope, R Intercept)
{
    internal static WaterOpticsLineKey Through(WaterOpticsExactPoint a, WaterOpticsExactPoint b)
    {
        R dx = b.X - a.X;
        if (dx.Sign == 0) return new(true, 0, a.X);
        R slope = (b.Z - a.Z) / dx;
        return new(false, slope, a.Z - slope * a.X);
    }
}
