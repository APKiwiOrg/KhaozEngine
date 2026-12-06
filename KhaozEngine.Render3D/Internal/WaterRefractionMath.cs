using System;
using System.Numerics;

namespace KhaozEngine.Render3D.Internal;

/// <summary>The common air-to-water refraction constant and still-surface sun travel.</summary>
internal static class WaterRefractionMath
{
    internal const float RefractiveIndex = 1.333f;

    /// <summary>CPU form of <c>waterSunTravel</c> for a normalized downward <paramref name="sun"/>.</summary>
    internal static Vector3 SunTravel(Vector3 sun)
    {
        float eta = 1f / RefractiveIndex;
        float cosine = sun.Y;
        float k = 1f - eta * eta * (1f - cosine * cosine);
        return eta * sun - (eta * cosine + MathF.Sqrt(k)) * Vector3.UnitY;
    }
}
