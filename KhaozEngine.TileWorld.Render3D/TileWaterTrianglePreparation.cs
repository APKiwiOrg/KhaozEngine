using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Determinism;
using KhaozEngine.Render3D;
using KhaozEngine.TileWorld.Render3D;

namespace KhaozEngine.TileWorld;

/// <summary>One certified field for one reference level. Origin XZ is its absolute minimum and Y is the exact
/// datum 0, so rest depth is <c>-y</c>. Level is the water surface Y the field serves, the key planes bind by and
/// refusals report. Domain is the tile-space extent of its certificates. ConversionErrorBoundMetres is the
/// certified source conversion charge the build spent beside the field's reconstruction bound.</summary>
internal sealed record TileWaterTriangleBuild(WaterOpticsTriangleField Field, Vector3 Origin, TileRect Domain,
    float Level, double ConversionErrorBoundMetres);

/// <summary>Document inputs that witness validation reads. Never captured by a worker. The registry owns the
/// availability epochs of every region a consumed strict read inspected.</summary>
internal readonly record struct TileWaterSourceContext(TileWorldDocument Document, TileWorldCatalogs Catalogs,
    TileGroundMesherOptions Options, TileWaterDependencyRegistry? Registry);

/// <summary>Every reference level of one region-plane prepared against one candidate source table. A refusal
/// carries every source key of its certified domain, so any of those sources publishing retries it. Availability
/// stamps every region the consumed strict reads inspected, so an arrival or departure invalidates the field
/// even when no corner height changed.</summary>
internal sealed class TileWaterTriangleOutcome
{
    internal static readonly TileWaterTriangleOutcome Empty = new([], [], [], [], null, null);

    /// <summary>A consumed range of one source snapshot. Staging only, it is never retained after the swap.</summary>
    internal readonly record struct Support(TileGroundSurfaceSnapshot Snapshot, int Range);

    readonly Support[] _support;

    internal TileWaterTriangleOutcome(TileWaterTriangleBuild[] fields, TileGroundSurfaceId[] sources,
        (RegionCoord Region, int Plane)[] sourceKeys, Support[] support, TileWaterOpticsFailure? failure,
        TileWaterSourceStamp? availability)
    {
        Availability = availability;
        Fields = fields;
        Sources = sources;
        SourceKeys = sourceKeys;
        _support = support;
        Failure = failure;
    }

    internal TileWaterTriangleBuild[] Fields { get; }
    internal TileGroundSurfaceId[] Sources { get; }
    internal (RegionCoord Region, int Plane)[] SourceKeys { get; }
    internal ReadOnlySpan<Support> Supporting => _support;
    internal TileWaterOpticsFailure? Failure { get; }
    internal TileWaterSourceStamp? Availability { get; }

    internal TileWaterTriangleOutcome Refused(TileWaterOpticsFailure failure) =>
        new([], [], SourceKeys, [], failure, Availability);
}

/// <summary>Builds immutable triangle fields from actual completed mesh snapshots. Source positions are converted
/// through each snapshot's exact uploaded transform in binary64. Rest depth is stored against the exact datum 0 as
/// <c>q = -y</c>, so binary32 heights that are collinear in the drawn mesh stay collinear in the field. Conversion,
/// render-origin and reconstruction error share the single budget <c>min(0.0001 m, TileSize / 1024)</c>.</summary>
internal static partial class TileWaterTrianglePreparation
{
    // Every bin axis doubles per attempt, from one bin per field tile up to the 1024 axis limit.
    internal const int MaxPackingAttempts = 11;
    const double Binary64Slack = 1d / (1L << 50);
    // Binding origins at or beyond 2^23 m are refused. WorldFrame anchors reach at most 32768 * 128 m = 2^22 m, so
    // a whole-metre origin minus any anchor stays an integer below 2^24 m, exact in binary32.
    internal const double MaxOriginMetres = 8388608d;

    // YSlack is zero when the transform's Y row is the identity, as TileGroundMesher.WorldMatrix is.
    internal readonly record struct Vertex(double X, double Y, double Z, double Slack, double YSlack);

    internal static TileWaterOpticsFailureKind Kind(WaterOpticsSurfaceFailure reason) => reason switch
    {
        WaterOpticsSurfaceFailure.IncompleteCoverage => TileWaterOpticsFailureKind.IncompleteSurfaceCoverage,
        WaterOpticsSurfaceFailure.AmbiguousSurface => TileWaterOpticsFailureKind.AmbiguousSurface,
        WaterOpticsSurfaceFailure.CapacityExceeded => TileWaterOpticsFailureKind.SurfaceCapacityExceeded,
        WaterOpticsSurfaceFailure.UncertifiedDisplacement => TileWaterOpticsFailureKind.UncertifiedDisplacement,
        _ => TileWaterOpticsFailureKind.UnrepresentableSurface,
    };

    internal static TileWaterTriangleOutcome Prepare(TileWaterPreparation water, RegionCoord region, int plane,
        Func<RegionCoord, TileGroundSurfaceSnapshot?> sources, in TileWaterSourceContext context) =>
        Capture(water, region, plane, sources, context).Certify();

    /// <summary>The second validation before a swap. Availability decisions must still hold, and every consumed
    /// range must still belong to the table's current snapshot and match live source data.</summary>
    internal static bool SourcesCurrent(TileWaterTriangleOutcome outcome,
        Func<RegionCoord, TileGroundSurfaceSnapshot?> sources, in TileWaterSourceContext context) =>
        SourcesCurrent(outcome.Availability, outcome.Supporting, sources, context);

    static bool SourcesCurrent(TileWaterSourceStamp? availability, ReadOnlySpan<TileWaterTriangleOutcome.Support> support,
        Func<RegionCoord, TileGroundSurfaceSnapshot?> sources, in TileWaterSourceContext context,
        TileGroundSurfaceSnapshot? validatedCandidate = null)
    {
        if (availability?.IsCurrent(context.Document, context.Registry) == false) return false;
        using var fp = DeterministicFpScope.Enter();
        Span<uint> validation = stackalloc uint[TileGroundSurfaceAudit.StackValidationWords];
        scoped Span<uint> visited = default;
        TileGroundSurfaceSnapshot? previous = null;
        foreach (TileWaterTriangleOutcome.Support consumed in support)
        {
            TileGroundSurfaceSnapshot snapshot = consumed.Snapshot;
            if (ReferenceEquals(snapshot, validatedCandidate)) continue;
            if (!ReferenceEquals(snapshot, previous))
            {
                if (!ReferenceEquals(sources(snapshot.Id.Region), snapshot)) return false;
                previous = snapshot;
                int words = snapshot.SourceWitness.ValidationWordCount;
                visited = words <= validation.Length ? validation[..words] : new uint[words];
                visited.Clear();
            }
            if (!snapshot.SourceWitness.IsRangeCurrent(consumed.Range, context.Document, context.Catalogs,
                context.Options, visited)) return false;
        }
        return true;
    }

    static TileWaterSourceStamp? Stamp(HashSet<TileWaterOpticsDependency> inspected, in TileWaterSourceContext context) =>
        context.Registry is null ? null : new TileWaterSourceStamp(context.Document, inspected, context.Registry);

    static T[] Distinct<T>(List<T> values)
    {
        var seen = new HashSet<T>();
        var result = new List<T>(values.Count);
        foreach (T value in values)
            if (seen.Add(value)) result.Add(value);
        return result.ToArray();
    }

    /// <summary>The exclusive index end of a range's whole triangles. A partial triangle is a producer defect and
    /// is refused, never trimmed.</summary>
    internal static int TriangleEnd(TileGroundSurfaceRange range) => range.IndexCount % 3 == 0
        ? range.FirstIndex + range.IndexCount
        : throw new InvalidOperationException(
            $"Surface range at index {range.FirstIndex} holds {range.IndexCount} indices, not whole triangles.");

    static float Down(double value)
    {
        float f = (float)value;
        return f > value ? FloatUlp.Down(f) : f;
    }

    static float Up(double value)
    {
        float f = (float)value;
        return f < value ? FloatUlp.Up(f) : f;
    }

    // The projected cross product as six binary32 products, each exact in binary64. A sum clear of its rounding
    // bound has an exact sign. Otherwise the products are summed exactly over their integer significands.
    internal static bool HasProjectedArea(Vector3 a, Vector3 b, Vector3 c)
    {
        Span<double> terms = stackalloc double[6]
        {
            (double)b.X * c.Z, (double)b.Z * a.X, (double)a.Z * c.X,
            -((double)b.X * a.Z), -((double)a.X * c.Z), -((double)b.Z * c.X),
        };
        double sum = 0, magnitude = 0;
        foreach (double term in terms)
        {
            sum += term;
            magnitude += Math.Abs(term);
        }
        if (Math.Abs(sum) > Binary64Slack * magnitude) return true;
        Span<(long Significand, int Exponent)> products = stackalloc (long, int)[6]
        {
            Product(b.X, c.Z, 1), Product(b.Z, a.X, 1), Product(a.Z, c.X, 1),
            Product(b.X, a.Z, -1), Product(a.X, c.Z, -1), Product(b.Z, c.X, -1),
        };
        int lowest = int.MaxValue;
        foreach ((long significand, int exponent) in products)
            if (significand != 0) lowest = Math.Min(lowest, exponent);
        if (lowest == int.MaxValue) return false;
        BigInteger exact = BigInteger.Zero;
        foreach ((long significand, int exponent) in products)
            if (significand != 0) exact += new BigInteger(significand) << (exponent - lowest);
        return !exact.IsZero;
    }

    static (long Significand, int Exponent) Product(float left, float right, int sign)
    {
        (long a, int ea) = Decompose(left);
        (long b, int eb) = Decompose(right);
        return (sign * a * b, ea + eb);
    }

    static (long Significand, int Exponent) Decompose(float value)
    {
        int bits = BitConverter.SingleToInt32Bits(value);
        int field = (bits >> 23) & 0xff;
        long significand = bits & 0x7fffff;
        int exponent = -149;
        if (field != 0)
        {
            significand |= 0x800000;
            exponent = field - 150;
        }
        return (bits < 0 ? -significand : significand, exponent);
    }
}
