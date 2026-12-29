using System;
using System.Numerics;

namespace KhaozEngine.Render3D.Internal;

internal interface IWaterOpticsErrorNumber<T> : IComparable<T>, IAdditionOperators<T, T, T>,
    ISubtractionOperators<T, T, T>, IMultiplyOperators<T, T, T>, IDivisionOperators<T, T, T>
    where T : IWaterOpticsErrorNumber<T>
{
    static abstract T From(float value);
    static abstract T Abs(T value);
    static abstract T Max(T a, T b);
    static abstract T Convert(WaterOpticsExact value);
    float UpperSingle();
}
