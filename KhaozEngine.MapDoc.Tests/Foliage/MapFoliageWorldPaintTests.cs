using System.Collections.Generic;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapFoliageWorldPaintTests
{
    [Fact]
    public void OneSourceCompileServesTwoTargetsWithSeparateCoverage()
    {
        var fixture = Prepare();
        var exact = Apply(fixture, new(new()), exact: true);
        var shared = Apply(fixture, new(new()), exact: false);

        Assert.Equal((2, 4L), (exact.Compiles, exact.Faces));
        Assert.Equal((1, exact.Faces), (shared.Compiles, shared.Faces));
        Assert.Equal(fixture.First.Faces.Count, exact.First.Count);
        Assert.Equal(fixture.Second.Faces.Count, exact.Second.Count);
        Assert.All(exact.First, coverage => Assert.Equal((ushort)2, coverage.Underlay));
        Assert.All(exact.Second, coverage => Assert.Equal((ushort)1, coverage.Underlay));
        Assert.Equal(exact.First, shared.First);
        Assert.Equal(exact.Second, shared.Second);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheSecondSourceUseChargesItsOwnFaces(bool exact)
    {
        var fixture = Prepare();
        var admission = new MapSceneAdmission(new(MaxPreparedFaces: 2));
        using var active = admission.Enter();
        using var observing = new MapFoliageEvaluationWork { EveryPaintPatchForTests = exact }.ObserveForTests();
        using var cache = MapPaintSourceCache.Begin();

        Assert.Equal((ushort)2, Paint(fixture.First, fixture, cache).Paint[0].Underlay);
        var refusal = Assert.Throws<MapSceneCapacityException>(() => Paint(fixture.Second, fixture, cache));
        Assert.Equal((nameof(MapSceneLimits.MaxPreparedFaces), 4m, 2L),
            (refusal.LimitName, refusal.Requested, refusal.Allowance));
        Assert.Equal(2, admission.PreparedFaces);
    }

    [Fact]
    public void AFullPreparationUsesTheExactPaintCompile()
    {
        var fixture = Prepare();
        var baseline = new MapSceneAdmission(new());
        var exact = Apply(fixture, baseline, exact: true);
        var tight = new MapSceneAdmission(new(MaxPreparedBytes: baseline.PeakBytes));

        var fallback = Apply(fixture, tight, exact: false);
        Assert.Equal((exact.Compiles, exact.Faces), (fallback.Compiles, fallback.Faces));
        Assert.Equal(exact.First, fallback.First);
        Assert.Equal(exact.Second, fallback.Second);
    }

    static (int Compiles, long Faces, IReadOnlyList<MapPaintCoverage> First, IReadOnlyList<MapPaintCoverage> Second) Apply(
        PaintFixture fixture, MapSceneAdmission admission, bool exact)
    {
        using var active = admission.Enter();
        var work = new MapFoliageEvaluationWork { EveryPaintPatchForTests = exact };
        using var observing = work.ObserveForTests();
        using var cache = MapPaintSourceCache.Begin();
        var first = Paint(fixture.First, fixture, cache);
        var second = Paint(fixture.Second, fixture, cache);
        return (work.PaintCompiles, admission.PreparedFaces, first.Paint, second.Paint);
    }

    static MapCompiledPatch Paint(MapCompiledPatch target, PaintFixture fixture, MapPaintSourceCache? cache)
    {
        using var preparation = MapSceneAdmission.Current?.BeginPreparation();
        return MapFoliageMaterials.ApplyWorldPaint(fixture.View, target, fixture.Sources, cache);
    }

    static PaintFixture Prepare()
    {
        var (floor, firstPatch) = CompilerFixtures.OneCell(0, 0, 0, 0, CompilerFixtures.Full);
        var secondPatch = firstPatch.Clone();
        secondPatch.Key = secondPatch.Key with { SlotX = 1 };
        var first = MapSurfaceCompiler.Compile(floor, firstPatch);
        var second = MapSurfaceCompiler.Compile(floor, secondPatch);
        var source = floor with { Id = "paint", Role = MapSurfaceRole.PaintOverride, PaintTargetSurfaceId = floor.Id };
        var sourcePatch = firstPatch.Clone();
        sourcePatch.Key = sourcePatch.Key with { SurfaceId = source.Id };
        sourcePatch.Cells[0] = sourcePatch.Cells[0] with { Underlay = 2 };
        var set = new MapSurfaceSet();
        set.Refs.AddRange([floor, source]);
        set.Patches.Add(firstPatch.Key, firstPatch);
        set.Patches.Add(secondPatch.Key, secondPatch);
        set.Patches.Add(sourcePatch.Key, sourcePatch);
        var view = MapScopedSurfaces.CompleteView(set);
        return new(first, second, view, MapFoliageMaterials.WorldPaint(view, floor.Id));
    }

    sealed record PaintFixture(MapCompiledPatch First, MapCompiledPatch Second, MapScopedSurfaces View,
        MapSurfaceRef[] Sources);
}
