using KhaozEngine.Native;

namespace KhaozEngine.MapDoc;

internal static class MapYawMath
{
    internal static (float Sin, float Cos) SinCos(float radians) =>
        (PortableMath.Sin(radians), PortableMath.Cos(radians));

    internal static (double Sin, double Cos) SinCos(double radians) =>
        (PortableMath.Sin(radians), PortableMath.Cos(radians));

    internal static double Sin(double radians) => PortableMath.Sin(radians);
    internal static double Cos(double radians) => PortableMath.Cos(radians);
}
