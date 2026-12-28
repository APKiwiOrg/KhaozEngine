using KhaozEngine.Native;

namespace KhaozEngine.MapDoc;

internal static class MapYawMath
{
    // A map without turned objects stays readable when the native library is missing or outdated.
    internal static (float Sin, float Cos) SinCos(float radians) =>
        radians == 0 ? (radians, 1) : (PortableMath.Sin(radians), PortableMath.Cos(radians));

    internal static (double Sin, double Cos) SinCos(double radians) =>
        radians == 0 ? (radians, 1) : (PortableMath.Sin(radians), PortableMath.Cos(radians));

    internal static double Sin(double radians) => PortableMath.Sin(radians);
    internal static double Cos(double radians) => PortableMath.Cos(radians);
}
