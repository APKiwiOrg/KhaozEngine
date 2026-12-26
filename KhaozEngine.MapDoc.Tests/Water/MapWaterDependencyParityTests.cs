using System;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Tests.MapDoc.Scene;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Water;

public sealed class MapWaterDependencyParityTests
{
    [Theory]
    [MemberData(nameof(MapWaterReferenceTests.Cases), MemberType = typeof(MapWaterReferenceTests))]
    public void ReferenceAnswersMatchWithAndWithoutAvailableWorkspace(string name)
    {
        using var exactCase = MapWaterReferenceCases.All[name]();
        var limits = exactCase.Preparing ?? new();
        var measured = new MapSceneAdmission(limits);
        using var exact = exactCase.Compile(reuseDependencies: false, measured);
        using var actualCase = MapWaterReferenceCases.All[name]();
        using var actual = actualCase.Compile();
        using var tightCase = MapWaterReferenceCases.All[name]();
        var tight = new MapSceneAdmission(limits with { MaxPreparedBytes = measured.PeakBytes });
        using var pressured = tightCase.Compile(admission: tight);

        if (name == "patch-scopes-over")
        {
            // Both paths refuse at the same count, the exact one in an earlier cell.
            Assert.Equal(nameof(MapSceneLimits.MaxPatchScopes), exact.Capacity?.LimitName);
            Assert.Equal((exact.Status, exact.Capacity), (actual.Status, actual.Capacity));
            Assert.Equal((exact.Status, exact.Capacity), (pressured.Status, pressured.Capacity));
            return;
        }
        if (name == "patch-scopes-spared-by-sharing")
        {
            Assert.Equal(nameof(MapSceneLimits.MaxPatchScopes), exact.Capacity?.LimitName);
            using var controlCase = MapWaterReferenceCases.All[name]();
            using var control = controlCase.Compile(false, new(limits with { MaxPatchScopes = limits.MaxPatchScopes + 1 }));
            Equal(control, actual);
            Equal(pressured.Capacity?.LimitName == nameof(MapSceneLimits.MaxPatchScopes) ? exact : control, pressured);
            return;
        }

        Equal(exact, actual);
        Equal(exact, pressured);
    }

    [Fact]
    [Trait("Issue", "1659")]
    public void ReturningAcrossAPatchBorderReusesVerifiedQueriesAndResolvesTheChangedInput()
    {
        using var exactCase = MapWaterReferenceCases.RepeatedBorder();
        using var exact = exactCase.Compile(reuseDependencies: false);
        using var actualCase = MapWaterReferenceCases.RepeatedBorder();
        var admission = new MapSceneAdmission(new());
        var diagnostics = admission.ObserveAcquisition();
        int resolutions = 0;
        diagnostics.Boundary = b => { if (b is { Stage: MapAcquisitionStage.ResolverGeometry, Entering: true }) resolutions++; };
        using var actual = actualCase.Compile(admission: admission);

        Assert.Equal(MapSceneStatus.CompleteForScope, exact.Status);
        Equal(exact, actual);
        Assert.Equal(2, MapWaterDependencyReuseTests.NativeReads(diagnostics));
        Assert.Equal(4, resolutions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Issue", "1659")]
    public void RequiredPreparationCanReclaimAnInUseWaterStore(bool tiled)
    {
        using var fixture = MapWaterDependencyReuseTests.FullSquare();
        var scene = NativeSceneFixtures.Open(fixture, tiled).Acquire(NativeSceneFixtures.WaterWindow()).Scene!;
        var baseline = new MapSceneAdmission(new());
        using var exact = Compile(scene, baseline, reuse: false);
        var fitted = new MapSceneAdmission(new(MaxPreparedBytes: baseline.PeakBytes));
        using var justFits = Compile(scene, fitted, reuse: true);

        Assert.Equal(MapSceneStatus.CompleteForScope, exact.Status);
        MapWaterDependencyReuseTests.Equal(exact, justFits);
        Assert.InRange(fitted.PeakBytes, 1, baseline.PeakBytes);

        const int pressureCell = 3;
        int dependencies = 0;
        bool reclaimed = false;
        (bool Valid, int Files)? afterEviction = null;
        long queriesBeforePressure = 0;
        var pressure = new MapSceneAdmission(new(), stage =>
        {
            var admission = MapSceneAdmission.Current!;
            if (stage != "payload" || dependencies != pressureCell || reclaimed ||
                admission.PayloadReadStamps is not { FileCountForTests: > 0 } capture) return;
            Reclaim(admission);
            afterEviction = (capture.Valid, capture.FileCountForTests);
        });
        var diagnostics = pressure.ObserveAcquisition();
        diagnostics.Boundary = boundary =>
        {
            if (boundary is { Stage: MapAcquisitionStage.Dependency, Entering: true } && ++dependencies == pressureCell)
            {
                queriesBeforePressure = MapWaterDependencyReuseTests.NativeReads(diagnostics);
                if (tiled)
                {
                    var patch = Assert.Single(scene.SurfaceView.Witness.Present).Key;
                    string path = SurfaceStorageFixtures.PayloadPath(fixture.StorageDirectories[0], patch);
                    File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddDays(-1));
                }
            }
            if (!tiled && dependencies == pressureCell && !reclaimed &&
                boundary is { Stage: MapAcquisitionStage.View, Entering: true }) Reclaim(pressure);
        };
        using var pressured = Compile(scene, pressure, reuse: true);

        MapWaterDependencyReuseTests.Equal(exact, pressured);
        Assert.True(reclaimed);
        Assert.Equal(1, queriesBeforePressure);
        Assert.Equal(dependencies - (tiled ? 1 : 2), MapWaterDependencyReuseTests.NativeReads(diagnostics));
        if (tiled) Assert.Equal((false, 0), afterEviction);
        Assert.Null(pressure.PayloadReadStamps);
        Assert.Equal(0, pressure.WorkspaceBytes);

        void Reclaim(MapSceneAdmission admission)
        {
            using var competingPreparation = admission.Workspace();
            competingPreparation.Reserve(admission.RemainingPreparedBytes);
            reclaimed = true;
        }

        static MapScopedWaterResult Compile(MapScopedScene scene, MapSceneAdmission admission, bool reuse)
        {
            using var entered = admission.Enter();
            return MapWaterScopedCompiler.Compile(scene, .5f, null, reuse);
        }
    }

    [Fact]
    [Trait("Issue", "1659")]
    public void AnExistingOptionalWorkspaceKeepsWaterOnTheExactPath()
    {
        using var fixture = MapWaterDependencyReuseTests.FullSquare();
        var scene = NativeSceneFixtures.Open(fixture, false).Acquire(NativeSceneFixtures.WaterWindow()).Scene!;
        var admission = new MapSceneAdmission(new());
        var diagnostics = admission.ObserveAcquisition();
        bool discarded = false;
        using var existing = admission.OptionalWorkspace(() => discarded = true)!;
        Assert.True(existing.TryReserve(128));
        using var entered = admission.Enter();
        using var water = MapWaterScopedCompiler.Compile(scene, .5f);

        Assert.Equal(MapSceneStatus.CompleteForScope, water.Status);
        Assert.True(water.Cells.Count > 1);
        Assert.Equal(water.Cells.Count, MapWaterDependencyReuseTests.NativeReads(diagnostics));
        Assert.False(discarded);
    }

    static void Equal(WaterAnswer exact, WaterAnswer actual)
    {
        Assert.Equal(exact.Status, actual.Status);
        Assert.Equal(exact.Capacity, actual.Capacity);
        Assert.Equal(exact.Findings.AsEnumerable(), actual.Findings);
        MapWaterDependencyReuseTests.EqualWitness(exact.Requested, actual.Requested);
        if (exact.Water is { } water)
            MapWaterDependencyReuseTests.Equal(water, Assert.IsType<MapScopedWaterResult>(actual.Water));
        else Assert.Null(actual.Water);
    }
}
