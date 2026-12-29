using System;
using System.Runtime.InteropServices;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D.WaterOpticsBigIntegerReference;
using Xunit;
using Xunit.Abstractions;
using Interval = KhaozEngine.Render3D.Internal.WaterOpticsErrorInterval;

namespace KhaozEngine.Tests.Render3D;

public sealed class WaterOpticsTriangleParityTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("cut-grid", null)]
    [InlineData("equal-edge", null)]
    [InlineData("last-bit-edge", null)]
    [InlineData("reversed-last-bit-edge", null)]
    [InlineData("over-budget-edge", WaterOpticsSurfaceFailure.AmbiguousSurface)]
    [InlineData("just-over-budget-strips", WaterOpticsSurfaceFailure.AmbiguousSurface)]
    [InlineData("just-under-budget-strips", null)]
    [InlineData("point-contact", null)]
    [InlineData("overlap-equal-planes", null)]
    [InlineData("overlap-distinct-planes", WaterOpticsSurfaceFailure.AmbiguousSurface)]
    [InlineData("overlap-before-gap", WaterOpticsSurfaceFailure.AmbiguousSurface)]
    [InlineData("one-ulp-gap", WaterOpticsSurfaceFailure.IncompleteCoverage)]
    [InlineData("gap-before-sampler-error", WaterOpticsSurfaceFailure.IncompleteCoverage)]
    [InlineData("thin", null)]
    [InlineData("subnormal-edge-jump", null)]
    [InlineData("subnormal", null)]
    [InlineData("subnormal-and-largest", null)]
    [InlineData("largest-sloped", WaterOpticsSurfaceFailure.UnrepresentableSurface)]
    [InlineData("subnormal-constant", WaterOpticsSurfaceFailure.UnrepresentableSurface)]
    [InlineData("numerator-overflow", WaterOpticsSurfaceFailure.UnrepresentableSurface)]
    [InlineData("division-overflow", WaterOpticsSurfaceFailure.UnrepresentableSurface)]
    [InlineData("sum-overflow", WaterOpticsSurfaceFailure.UnrepresentableSurface)]
    [InlineData("sampler-ceiling", WaterOpticsSurfaceFailure.UnrepresentableSurface)]
    [InlineData("inside-fast-denominator", null)]
    [InlineData("outside-fast-denominator", null)]
    [InlineData("inside-fast-numerator", null)]
    [InlineData("outside-fast-numerator", null)]
    [Trait("Issue", "2423")]
    public void CertificationMatchesBigIntegerOracle(string name, WaterOpticsSurfaceFailure? reason)
    {
        var input = WaterOpticsTriangleParityCases.Case(name);
        ReferenceIndex.Packed expected = default;
        Exception? referenceRefusal = Record.Exception(() =>
        {
            expected = ReferenceIndex.Build(input.Size, input.Columns, input.Rows, input.Triangles, input.Rectangles);
        });
        if (reason is WaterOpticsSurfaceFailure failure)
        {
            var expectedRefusal = Assert.IsType<WaterOpticsSurfaceException>(referenceRefusal);
            Assert.Equal(failure, expectedRefusal.Reason);
            var refusal = Assert.Throws<WaterOpticsSurfaceException>(() => Build(input));
            Assert.Equal(expectedRefusal.ParamName, refusal.ParamName);
            Assert.Equal(expectedRefusal.Reason, refusal.Reason);
            if (failure == WaterOpticsSurfaceFailure.IncompleteCoverage)
            {
                Assert.NotNull(expectedRefusal.CoverageBin);
                Assert.Equal(expectedRefusal.CoverageBin, refusal.CoverageBin);
            }
            return;
        }

        Assert.Null(referenceRefusal);
        WaterOpticsTriangleField field = Build(input);
        Assert.Equal(expected.Width, field.TextureWidth);
        Assert.Equal(expected.Height, field.TextureHeight);
        Assert.Equal(expected.Lines, field.EdgeLineCount);
        Assert.Equal(expected.References, field.CandidateReferenceCount);
        Assert.Equal(expected.MaximumOccupancy, field.MaximumBinOccupancy);
        Assert.Equal(BitConverter.SingleToInt32Bits(expected.ReconstructionErrorBound),
            BitConverter.SingleToInt32Bits(field.ReconstructionErrorBoundMetres));
        ReadOnlySpan<int> expectedBits = MemoryMarshal.Cast<float, int>(expected.Scalars);
        ReadOnlySpan<int> actualBits = MemoryMarshal.Cast<float, int>(field.AtlasScalars);
        Assert.Equal(expectedBits.ToArray(), actualBits.ToArray());
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void ErrorIntervalEnclosesExactArithmetic()
    {
        const long limit = 1L << 53;
        Interval positive = Interval.FromRatio(limit, 1);
        Interval negative = Interval.FromRatio(-limit, 1);
        Interval negativeQuarter = Interval.From(-.25f);

        // The exact results lie between adjacent binary64 integers.
        Interval sum = positive + negativeQuarter;
        AssertContains(sum, limit - 1);
        AssertContains(sum, limit);
        Interval difference = negative - negativeQuarter;
        AssertContains(difference, -limit);
        AssertContains(difference, -limit + 1);

        const long half = limit / 2;
        Interval product = Interval.FromRatio(-half + 1, 1) * Interval.From(2);
        AssertContains(product, -limit + 2);
        AssertContains(product / Interval.From(-2), half - 1);
        AssertContains(Interval.Abs(product), limit - 2);
        AssertContains(Interval.Max(product, negativeQuarter - negativeQuarter), 0);
    }

    [Fact]
    [Trait("Category", "Diagnostic")]
    public void LargeSlopedGridConstructionThreadCpu()
    {
        var input = WaterOpticsTriangleParityCases.Grid(51, 51, cutTiles: false);
        var warmup = WaterOpticsTriangleParityCases.Grid(5, 4, cutTiles: true);
        _ = Build(warmup);
        _ = ReferenceIndex.Build(warmup.Size, warmup.Columns, warmup.Rows, warmup.Triangles, warmup.Rectangles);

        long? start = ThreadCpuClock.Read();
        _ = ReferenceIndex.Build(input.Size, input.Columns, input.Rows, input.Triangles, input.Rectangles);
        long? reference = ThreadCpuClock.Read() - start;
        start = ThreadCpuClock.Read();
        WaterOpticsTriangleField field = Build(input);
        long? elapsed = ThreadCpuClock.Read() - start;
        output.WriteLine($"{field.TriangleCount} triangles in {field.BinColumns} x {field.BinRows} bins. "
            + (reference is long baseline && elapsed is long ns
                ? $"{baseline / 1e6:F3} ms reference, {ns / 1e6:F3} ms current thread CPU."
                : "Thread CPU clock unavailable."));
    }

    private static WaterOpticsTriangleField Build(WaterOpticsTriangleParityCases.Input input) =>
        new(input.Size, input.Columns, input.Rows, input.Triangles, input.Rectangles);

    private static void AssertContains(Interval interval, long exact)
    {
        Interval point = Interval.FromRatio(exact, 1);
        int comparison = 0;
        Exception? undecided = Record.Exception(() =>
        {
            comparison = interval.CompareTo(point);
        });
        if (undecided is null)
            Assert.Equal(0, comparison);
        else
            Assert.IsType<Interval.UndecidedException>(undecided);
    }
}
