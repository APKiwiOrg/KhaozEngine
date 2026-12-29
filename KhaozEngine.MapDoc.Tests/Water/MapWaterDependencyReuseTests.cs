using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Tests.MapDoc.Scene;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Water;

public sealed class MapWaterDependencyReuseTests
{
    [Theory]
    [InlineData("deleted", MapSceneStatus.Incomplete)]
    [InlineData("resized", MapSceneStatus.Corrupt)]
    [InlineData("restored", MapSceneStatus.CompleteForScope)]
    [Trait("Issue", "1659")]
    public void TiledPayloadChangesBetweenCells_TakeTheExactPath(string change, MapSceneStatus expectedStatus)
    {
        var (exact, exactReads) = WithChangedRoof(change, reuse: false);
        using var exactOwner = exact;
        var (actual, actualReads) = WithChangedRoof(change, reuse: true);
        using var actualOwner = actual;

        Assert.Equal(expectedStatus, exact.Status);
        Equal(exact, actual);
        var (control, controlReads) = WithChangedRoof("unchanged", reuse: true);
        using var controlOwner = control;
        Assert.Equal(MapSceneStatus.CompleteForScope, control.Status);
        Assert.True(actualReads > controlReads);
        Assert.InRange(actualReads, 2, exactReads);
        if (expectedStatus != MapSceneStatus.CompleteForScope) Assert.Empty(actual.Cells);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 4)]
    [InlineData(false, 8)]
    [InlineData(true, 1)]
    [InlineData(true, 4)]
    [InlineData(true, 8)]
    [Trait("Issue", "1659")]
    public void SamePatch_IsAcquiredOnce(bool tiled, int side)
    {
        using var fixture = FullSquare();
        var scene = NativeSceneFixtures.Open(fixture, tiled).Acquire(NativeSceneFixtures.WaterWindow()).Scene!;
        using var result = CompileCounted(scene, 2f / side, out long reads, out long resolutions);
        Assert.Equal(MapSceneStatus.CompleteForScope, result.Status);
        Assert.Equal(side * side, result.Cells.Count);
        Assert.Equal(scene.SurfaceView.Witness.Present.Count, reads);
        Assert.Equal(1, resolutions);
    }

    [Fact]
    public void TiledWorkspacePeakIsIndependentOfStorageDirectory()
    {
        using var fixture = FullSquare();
        string root = NativeSceneFixtures.TempDirectory();
        fixture.StorageDirectories.Add(root);

        Assert.Equal(PeakIn("map"), PeakIn("same-map-in-a-longer-directory"));

        long PeakIn(string name)
        {
            string directory = Path.Combine(root, name);
            MapDocumentFile.SaveTiled(fixture.Document, directory);
            using var source = MapDocumentSource.OpenTiled(directory);
            var captured = MapSceneSource.Capture(source, fixture.Assets);
            var ready = Assert.IsType<MapSceneSource>(captured.Source);
            var scene = Assert.IsType<MapScopedScene>(ready.Acquire(NativeSceneFixtures.WaterWindow()).Scene);
            using var sceneOwner = scene.PreparationOwnership;
            var admission = new MapSceneAdmission(new());
            using var entered = admission.Enter();
            using var peak = admission.ObservePeak();
            using var result = MapWaterScopedCompiler.Compile(scene, .5f);
            Assert.Equal(MapSceneStatus.CompleteForScope, result.Status);
            Assert.NotEmpty(result.Cells);
            return peak.WorkspaceBytes;
        }
    }

    [Fact]
    [Trait("Issue", "1659")]
    public void WrappedProducer_UsesExactAcquisitionForEveryCell()
    {
        using var fixture = NativeSceneFixtures.Create("water-notch");
        var scope = NativeSceneFixtures.WaterWindow();
        var source = NativeSceneFixtures.Open(fixture, false);
        var data = source.Data;
        var wrapped = new MapSceneSurfaceSource(data.Surfaces, data.NativeRefs.Keys.ToHashSet(StringComparer.Ordinal), data.Surfaces.Surfaces);
        var scene = new MapSceneSource(data with { Surfaces = wrapped }).Acquire(scope).Scene!;
        using var result = CompileCounted(scene, 1, out long reads, out long resolutions);
        Assert.Equal(MapSceneStatus.CompleteForScope, result.Status);
        Assert.Equal(result.Cells.Count, reads);
        Assert.Equal(result.Cells.Count, resolutions);
        Assert.True(reads > 1);
    }

    [Fact]
    [Trait("Issue", "1659")]
    public void PriorSavingsCanReachALaterUnavailableCellWithoutChangingItsWitness()
    {
        var (exact, _, scopes) = CompileWithRoofChange("view-deleted", reuse: false);
        using var exactOwner = exact;
        var (earlier, _, _) = CompileWithRoofChange("view-deleted", reuse: false, scopes - 1);
        using var earlierOwner = earlier;
        var (actual, _, _) = CompileWithRoofChange("view-deleted", reuse: true, scopes - 1);
        using var actualOwner = actual;

        Assert.Equal(nameof(MapSceneLimits.MaxPatchScopes), earlier.Capacity?.LimitName);
        Assert.Equal(MapSceneStatus.Incomplete, exact.Status);
        Assert.Contains(new MapSceneResourceKey("Patch", "hall-floor/0/0"), exact.AcquiredCellWitness.Unavailable);
        Equal(exact, actual);
    }

    internal static NativeSceneFixture FullSquare()
    {
        var fixture = NativeSceneFixtures.Create("water-notch");
        var body = fixture.Document.Water!.Bodies[0];
        fixture.Document.Water.Bodies[0] = body with { Domain = body.Domain with { Rects = [new(0, 0, 2, 2)] } };
        return fixture;
    }

    static (MapScopedWaterResult Water, long Reads) WithChangedRoof(string change, bool reuse)
    {
        var (water, reads, _) = CompileWithRoofChange(change, reuse);
        return (water, reads);
    }

    static (MapScopedWaterResult Water, long Reads, int Scopes) CompileWithRoofChange(string change, bool reuse,
        int? maxPatchScopes = null)
    {
        using var reference = MapWaterReferenceCases.All["roof-patch-lost-over-the-slot"]();
        var source = NativeSceneFixtures.Open(reference.World, tiled: true);
        var scope = NativeSceneFixtures.WaterWindow(1, 5, .75f, .25f);
        var scene = source.Acquire(scope).Scene!;
        var limits = new MapSceneLimits();
        var admission = new MapSceneAdmission(limits with { MaxPatchScopes = maxPatchScopes ?? limits.MaxPatchScopes });
        var diagnostics = admission.ObserveAcquisition();
        int cells = 0;
        diagnostics.Boundary = boundary =>
        {
            if (boundary is { Stage: MapAcquisitionStage.Dependency, Entering: true }) cells++;
            if (cells != 2) return;
            if (change == "view-deleted" && boundary is { Stage: MapAcquisitionStage.NativeInput, Entering: false })
                SurfaceStorageFixtures.DeletePayload(reference.World.StorageDirectories[0], new("hall-floor", 0, 0));
            if (boundary is not { Stage: MapAcquisitionStage.Dependency, Entering: true }) return;
            string path = SurfaceStorageFixtures.PayloadPath(reference.World.StorageDirectories[0], reference.Lost!.Value);
            if (change == "deleted") File.Delete(path);
            else if (change == "resized") File.AppendAllText(path, " ");
            else if (change == "restored")
            {
                byte[] bytes = File.ReadAllBytes(path);
                File.Delete(path);
                File.WriteAllBytes(path, bytes);
                File.SetLastWriteTimeUtc(path, new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            }
        };
        using var active = admission.Enter();
        return (MapWaterScopedCompiler.Compile(scene, 2, null, reuse), NativeReads(diagnostics), admission.PatchScopes);
    }

    static MapScopedWaterResult CompileCounted(MapScopedScene scene, float metres, out long reads, out long resolutions)
    {
        var admission = new MapSceneAdmission(new());
        var diagnostics = admission.ObserveAcquisition();
        long resolved = 0;
        long? reusedWorkspace = null;
        int dependencies = 0;
        diagnostics.Boundary = boundary =>
        {
            if (boundary is { Stage: MapAcquisitionStage.ResolverGeometry, Entering: true }) resolved++;
            if (boundary is not { Stage: MapAcquisitionStage.Dependency, Entering: true } || ++dependencies < 2) return;
            reusedWorkspace ??= boundary.WorkspaceBytes;
            Assert.Equal(reusedWorkspace.Value, boundary.WorkspaceBytes);
        };
        using var active = admission.Enter();
        var result = MapWaterScopedCompiler.Compile(scene, metres);
        reads = NativeReads(diagnostics);
        resolutions = resolved;
        return result;
    }

    internal static long NativeReads(MapAcquisitionDiagnostics diagnostics) =>
        diagnostics.Callers.GetValueOrDefault(MapAcquisitionCaller.NativeKey)?.Scopes ?? 0;

    internal static void Equal(MapScopedWaterResult exact, MapScopedWaterResult actual)
    {
        Assert.Equal(exact.Status, actual.Status);
        Assert.Equal(exact.Capacity, actual.Capacity);
        Assert.Equal(exact.Findings.AsEnumerable(), actual.Findings);
        Assert.Equal(exact.CandidateCells, actual.CandidateCells);
        Assert.Equal(exact.PairChecks, actual.PairChecks);
        EqualCells(exact.Cells, actual.Cells);
        EqualCells(exact.AcquiredCells, actual.AcquiredCells);
        EqualWitness(exact.RequestedWitness, actual.RequestedWitness);
        EqualWitness(exact.AcquiredCellWitness, actual.AcquiredCellWitness);
    }

    static void EqualCells(IReadOnlyList<MapWaterResourceCell> exact, IReadOnlyList<MapWaterResourceCell> actual) =>
        Assert.Equal(exact.Select(c => (c.Key, c.PayloadDigest)), actual.Select(c => (c.Key, c.PayloadDigest)));

    internal static void EqualWitness(MapSceneWitness exact, MapSceneWitness actual)
    {
        Assert.Equal(exact with { Required = actual.Required, Present = actual.Present, KnownEmpty = actual.KnownEmpty, Unavailable = actual.Unavailable }, actual);
        Assert.Equal(exact.Required.AsEnumerable(), actual.Required);
        Assert.Equal(exact.Present.AsEnumerable(), actual.Present);
        Assert.Equal(exact.KnownEmpty.AsEnumerable(), actual.KnownEmpty);
        Assert.Equal(exact.Unavailable.AsEnumerable(), actual.Unavailable);
    }
}
