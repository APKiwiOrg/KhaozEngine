using System;
using System.Numerics;
using KhaozEngine.Native;

namespace KhaozEngine.Render3D.Internal.Animation;

internal interface IPoseTrig
{
    static abstract float Acos(float value);
    static abstract float Sin(float value);
}

internal readonly struct RuntimeTrig : IPoseTrig
{
    public static float Acos(float value) => MathF.Acos(value);
    public static float Sin(float value) => MathF.Sin(value);
}

internal readonly struct PortableTrig : IPoseTrig
{
    public static float Acos(float value) => PortableMath.Acos(value);
    public static float Sin(float value) => PortableMath.Sin(value);
}

internal static class PoseMath
{
    internal static Quaternion Slerp(Quaternion a, Quaternion b, float t, AnimationEngine engine) =>
        engine == AnimationEngine.Managed ? Quaternion.Slerp(a, b, t) : Slerp<PortableTrig>(a, b, t);

    // The operation order of Quaternion.Slerp in the .NET 10 runtime, so only acos and sin can differ from it.
    internal static Quaternion Slerp<TTrig>(Quaternion a, Quaternion b, float t) where TTrig : struct, IPoseTrig
    {
        float cosOmega = Quaternion.Dot(a, b);
        float sign = 1.0f;
        if (cosOmega < 0.0f)
        {
            cosOmega = -cosOmega;
            sign = -1.0f;
        }

        float s1, s2;
        if (cosOmega > (1.0f - 1e-6f))
        {
            s1 = 1.0f - t;
            s2 = t * sign;
        }
        else
        {
            float omega = TTrig.Acos(cosOmega);
            float invSinOmega = 1 / TTrig.Sin(omega);
            s1 = TTrig.Sin((1.0f - t) * omega) * invSinOmega;
            s2 = TTrig.Sin(t * omega) * invSinOmega * sign;
        }

        return (a * s1) + (b * s2);
    }
}
