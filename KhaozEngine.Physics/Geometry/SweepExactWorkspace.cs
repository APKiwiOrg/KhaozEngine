using System;
using System.Runtime.CompilerServices;

namespace KhaozEngine.Physics.Geometry;

/// <summary>Retained expression operands with checked fixed-width dyadic integers. No heap fallback.
/// A failed operation poisons the current expression, even if a later cancellation could remove it.</summary>
internal sealed class SweepExactWorkspace
{
    internal const int MaximumNumbers = 2048;
    readonly Number[] _numbers;
    int _count;
    internal SweepExactWorkspace(int capacity = MaximumNumbers) => _numbers = new Number[capacity];
    internal bool IsResolved { get; private set; } = true;
    internal int Checkpoint => _count;

    internal void Reset() { _count = 0; IsResolved = true; }
    internal void Restore(int checkpoint) { _count = checkpoint; }
    internal void Refuse() => IsResolved = false;

    [InlineArray(128)]
    internal struct Words { uint _first; }
    // Only the first Length words of Digits hold the value. The rest keeps whatever was there before.
    internal struct Integer
    {
        internal Words Digits;
        internal int Sign, Exponent, Length;
    }
    struct Number
    {
        internal GeometryInterval Bounds;
        internal bool Exact;
        internal Integer Integer;
    }

    internal int Constant(double value)
    {
        if (!double.IsFinite(value)) { Refuse(); return 0; }
        ulong bits = unchecked((ulong)BitConverter.DoubleToInt64Bits(value));
        int encoded = (int)(bits >> 52) & 2047;
        ulong mantissa = bits & 0x000fffffffffffffUL;
        if (encoded != 0) mantissa |= 1UL << 52;
        if (!HasRoom()) return 0;
        ref Integer integer = ref _numbers[_count].Integer;
        integer.Sign = mantissa == 0 ? 0 : (bits >> 63) == 0 ? 1 : -1;
        integer.Exponent = encoded == 0 ? -1074 : encoded - 1075;
        integer.Digits[0] = (uint)mantissa;
        integer.Digits[1] = (uint)(mantissa >> 32);
        integer.Length = integer.Digits[1] != 0 ? 2 : mantissa != 0 ? 1 : 0;
        if (!BoundedGeometryArithmetic.TryNormalizeSweepInteger(ref integer)) { Refuse(); return 0; }
        return Publish(GeometryInterval.Exact(value), true);
    }

    internal int Source(FeatureNumber value) => value.IsExact ? Constant(value.Value) : Enclosed(value.Bounds);
    internal int Enclosed(GeometryInterval bounds)
    {
        if (!HasRoom()) return 0;
        ref Integer integer = ref _numbers[_count].Integer;
        integer.Sign = integer.Exponent = integer.Length = 0;
        return Publish(bounds, false);
    }
    internal GeometryInterval Bounds(int value) => IsResolved ? _numbers[value].Bounds : default;
    internal bool IsExact(int value) => IsResolved && _numbers[value].Exact;
    internal GeometrySign Sign(int value)
    {
        if (!IsResolved) return GeometrySign.Unresolved;
        ref readonly Number number = ref _numbers[value];
        if (number.Exact) return number.Integer.Sign < 0 ? GeometrySign.Negative :
            number.Integer.Sign > 0 ? GeometrySign.Positive : GeometrySign.Zero;
        return number.Bounds.Lower > 0 ? GeometrySign.Positive : number.Bounds.Upper < 0
            ? GeometrySign.Negative : GeometrySign.Unresolved;
    }

    internal int Negate(int value)
    {
        if (!IsResolved || !IsLive(value) || !HasRoom()) return 0;
        ref readonly Number number = ref _numbers[value];
        ref Integer integer = ref _numbers[_count].Integer;
        BoundedGeometryArithmetic.CopySweepInteger(in number.Integer, ref integer);
        integer.Sign = -integer.Sign;
        return Publish(GeometryInterval.Enclose(-number.Bounds.Upper, -number.Bounds.Lower), number.Exact);
    }
    internal int Subtract(int a, int b)
    {
        // Negate would build in the slot of a dropped a and make it live again.
        if (!IsResolved || !IsLive(a) || !IsLive(b)) return 0;
        return a == b ? Constant(0) : Add(a, Negate(b));
    }
    internal int Add(int a, int b) => Binary(a, b, false);
    internal int Multiply(int a, int b) => Binary(a, b, true);
    internal int Square(int value) => Multiply(value, value);

    int Binary(int a, int b, bool product)
    {
        if (!IsResolved || !IsLive(a) || !IsLive(b)) return 0;
        ref readonly Number left = ref _numbers[a];
        ref readonly Number right = ref _numbers[b];
        if (product && (left.Exact && left.Integer.Sign == 0 || right.Exact && right.Integer.Sign == 0))
            return Constant(0);
        GeometryInterval bounds = product ? left.Bounds.Multiply(right.Bounds) : left.Bounds.Add(right.Bounds);
        bool exact = left.Exact && right.Exact;
        if (!HasRoom()) return 0;
        ref Integer integer = ref _numbers[_count].Integer;
        if (!exact) integer.Sign = integer.Exponent = integer.Length = 0;
        else if (!(product
            ? BoundedGeometryArithmetic.TryMultiplySweepInteger(in left.Integer, in right.Integer, out integer)
            : BoundedGeometryArithmetic.TryAddSweepInteger(in left.Integer, in right.Integer, out integer)))
        { Refuse(); return 0; }
        else if (integer.Sign == 0) bounds = GeometryInterval.Exact(0);
        // Exact arithmetic may decide a sign after interval overflow, but never manufactures a
        // finite enclosure. Such arithmetic remains outside this numerical route.
        return Publish(bounds, exact);
    }

    // Results are built in slot _count. An operand dropped by Restore or by Reset could be that slot, so it refuses.
    bool IsLive(int value)
    {
        if ((uint)value < (uint)_count) return true;
        Refuse();
        return false;
    }

    bool HasRoom()
    {
        if (IsResolved && _count < _numbers.Length) return true;
        Refuse();
        return false;
    }

    int Publish(GeometryInterval bounds, bool exact)
    {
        if (!bounds.IsResolved) { Refuse(); return 0; }
        ref Number number = ref _numbers[_count];
        number.Bounds = bounds;
        number.Exact = exact;
        return _count++;
    }
}
