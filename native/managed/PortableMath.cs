using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Native;

internal static class PortableMath
{
    internal static float Exp(float value) => khaoz_worldmath_expf(value);
    internal static float Sin(float value) => khaoz_worldmath_sinf(value);
    internal static float Cos(float value) => khaoz_worldmath_cosf(value);
    internal static float Acos(float value) => khaoz_worldmath_acosf(value);
    internal static float Pow(float value, float exponent) => khaoz_worldmath_powf(value, exponent);
    internal static float Log2(float value) => khaoz_worldmath_log2f(value);

    internal static double Exp(double value) => khaoz_worldmath_exp(value);
    internal static double Sin(double value) => khaoz_worldmath_sin(value);
    internal static double Cos(double value) => khaoz_worldmath_cos(value);
    internal static double Acos(double value) => khaoz_worldmath_acos(value);
    internal static double Pow(double value, double exponent) => khaoz_worldmath_pow(value, exponent);
    internal static double Log2(double value) => khaoz_worldmath_log2(value);
}
