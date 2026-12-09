using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Reflection;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

internal static class InstalledSupportPoseTests
{
    internal static Vector3 Point(FeaturePoint p) { Assert.True(p.IsExact); return new((float)p.X.Value, (float)p.Y.Value, (float)p.Z.Value); }
    internal static void Encloses(GeometryInterval bounds, R exact)
    {
        Assert.True(bounds.IsResolved);
        Assert.True(R.From(bounds.Lower) <= exact && exact <= R.From(bounds.Upper), $"[{bounds.Lower:R}, {bounds.Upper:R}] misses {exact}");
    }
    internal static void Encloses(GeometryVector bounds, V exact) { Encloses(bounds.X, exact.X); Encloses(bounds.Y, exact.Y); Encloses(bounds.Z, exact.Z); }

    // Signed zeros accompany the existing independent rational rounding graph. No host float multiply/add
    // computes an expected coefficient. Exact cancellation is positive zero except the IEEE all-negative sum.
    readonly record struct SingleValue(R Value, bool Negative)
    {
        internal static SingleValue From(float f) => new(R.From(f), BitConverter.SingleToInt32Bits(f) < 0);
        internal int Bits => Value == R.Zero ? Negative ? int.MinValue : 0 : BitConverter.SingleToInt32Bits(Value.AsSingle());
        static SingleValue Round(R value, bool negativeZero) => new(Single(value), value < R.Zero || (value == R.Zero && negativeZero));
        public static SingleValue operator +(SingleValue a, SingleValue b) => Round(a.Value + b.Value, a.Negative && b.Negative);
        public static SingleValue operator -(SingleValue a, SingleValue b) => a + new SingleValue(-b.Value, !b.Negative);
        public static SingleValue operator *(SingleValue a, SingleValue b) => Round(a.Value * b.Value, a.Negative != b.Negative);
    }
    internal static int[] CoefficientBits(Quaternion q)
    {
        SingleValue x = SingleValue.From(q.X), y = SingleValue.From(q.Y), z = SingleValue.From(q.Z), w = SingleValue.From(q.W);
        SingleValue x2 = x + x, y2 = y + y, z2 = z + z, one = SingleValue.From(1);
        SingleValue xx = x2 * x, yy = y2 * y, zz = z2 * z, xy = x2 * y, xz = x2 * z, xw = x2 * w,
            yz = y2 * z, yw = y2 * w, zw = z2 * w;
        return [(one - yy - zz).Bits, (xy + zw).Bits, (xz - yw).Bits, (xy - zw).Bits, (one - xx - zz).Bits,
            (yz + xw).Bits, (xz + yw).Bits, (yz - xw).Bits, (one - xx - yy).Bits];
    }

    // Serialize every public value field/property, including both floating zero signs. Reference metadata is
    // authenticated against this query's actual world and lease before it is encoded as a stable identity token.
    internal static string Raw(object value, IPhysicsWorld world, IPhysicsQueryLease lease)
    {
        if (value is float f) return BitConverter.SingleToInt32Bits(f).ToString("X8");
        if (value is double d) return BitConverter.DoubleToInt64Bits(d).ToString("X16");
        if (value is IPhysicsWorld w) { Assert.Same(world, w); return "world"; }
        if (value is IPhysicsQueryLease l) { Assert.Same(lease, l); return "lease"; }
        Type type = value.GetType();
        if (type.IsEnum || type.IsPrimitive) return Convert.ToString(value, CultureInfo.InvariantCulture)!;
        var fields = type.GetFields(BindingFlags.Public | BindingFlags.Instance).OrderBy(p => p.Name)
            .Select(p => p.Name + "=" + Raw(p.GetValue(value)!, world, lease));
        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0).OrderBy(p => p.Name)
            .Select(p => p.Name + "=" + (p.GetValue(value) is { } item ? Raw(item, world, lease) : "null"));
        return "{" + string.Join(",", fields.Concat(properties)) + "}";
    }
}
