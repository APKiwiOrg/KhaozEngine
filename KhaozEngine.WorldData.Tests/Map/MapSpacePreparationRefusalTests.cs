using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapSpacePreparationRefusalTests
{
    [Fact]
    public void PreparationPublishesTheSameRefusalAsNative()
    {
        (int Seed, string Fault)[] cases = [
            (0, "incomplete"), (1, "present-opening"), (2, "missing-space"), (3, "missing-storey"),
            (6, "wrong-parent"), (9, "prism-precision"), (12, "pair-capacity"), (6, "null-instance"),
            (1, "ceiling-unnamed-opening"), (1, "chain-vertical"), (2, "chain-twice"), (2, "crowded-then-bad"), (2, "bad-then-crowded"),
            (1, "opening-wrong-kind"), (1, "opening-missing"), (1, "opening-unreferenced"),
            (2, "chain-mid"), (2, "chain-other-surface"), (2, "chain-twice-mid"), (2, "far-unloaded"),
            (1, "ceiling-unknown-surface"), (1, "ceiling-other-surface"), (1, "ceiling-other-empty"), (1, "ceiling-other-paint"),
            (2, "face-limit"), (2, "face-limit-plus-one"), (2, "face-limit-then-bad"), (2, "face-limit-plus-one-then-bad"),
            (2, "pose-cell-limit"), (2, "pose-cell-below"),
            (6, "pose-prism-edge-order"), (6, "prism-height-local"), (6, "pose-prism-height"),
        ];
        var rows = new List<string> { "case\tseed\tstatus\tnative-status\tdetail" };
        // The real preparation names its source in the identity of each footprint. No asset is read.
        using var documents = MapDocumentSource.FromDocument(new MapDocument());
        var captured = MapSceneSource.Capture(documents,
            MapAssetClosure.Load([], new MapDirectoryAssetSource(AppContext.BaseDirectory))).Source!;
        foreach (var (seed, fault) in cases)
        {
            var fixture = MapPreparedSpaceFixture.Make(seed, fault);
            var view = fixture.View;
            if (fault == "crowded-then-bad")
            {
                var floor = view.Surfaces.Single(surface => surface.Id == "floor");
                var key = view.Witness.Present.Last(read => read.Key.SurfaceId == floor.Id).Key;
                Assert.True(view.TryAcquiredPatch(key, out var patch, out _));
                Assert.Equal(258, MapSurfaceCompiler.CountFaces(floor, Assert.IsType<MapSurfacePatch>(patch), 0));
            }
            if (fault == "far-unloaded")
                view = MapScopedSurfaces.Acquire(new MapSpacePatchStateSource(view, MapPatchStatus.Unloaded, far: true), view.Scope, []);
            var empty = new MapSurfaceSet();
            var source = MapDocumentSurfaceSource.Capture(new MapDocument());
            var context = view.EffectiveContext ?? new MapEffectiveContext(empty, new Dictionary<string, MapEffectiveTransform>(), new string('0', 64));
            var product = new MapEffectiveResolutionProduct(context, source, [], [], null, new MapBuildingIntent(1, [], [], [], []),
                new Dictionary<string, MapExactPoint>(), new Dictionary<string, IReadOnlyList<MapExactPoint>>(),
                [], [], [], view.Scope.Limits);
            var scope = new MapSceneScope(view.Scope, new(0, 0, 0, 0, 0, 0), MapSceneChannels.All);
            var witness = new MapSceneWitness("", "", "", [], [], [], [], fault != "incomplete", false);
            var scene = new MapScopedScene(captured, scope, witness, product, view, null);
            string status, nativeStatus, refusal = "-";
            try
            {
                var result = MapRoofEvaluationBuffer.Prepare(scene, new MapSceneAdmission(new MapSceneLimits()));
                nativeStatus = status = result.Status.ToString();
                if (fault == "pair-capacity")
                {
                    Assert.Equal(MapSceneStatus.CompleteForScope, result.Status);
                    var buffer = Assert.IsType<MapRoofEvaluationBuffer>(result.Buffer);
                    var centre = fixture.Centres[0];
                    float x = centre.X.ToSingle(), z = centre.Z.ToSingle();
                    var frame = view.Scope.Frame;
                    buffer.Evaluate(new(frame, new(x - frame.X * WorldFrame.Grid, 1.5f, z - frame.Z * WorldFrame.Grid)), MapRoofMode.Auto);
                    Assert.Equal(MapMembershipStatus.CapacityExceeded, buffer.Status);
                    var finding = Assert.IsType<MapDocumentFinding>(buffer.Finding);
                    Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, finding.Reason);
                    refusal = FormattableString.Invariant($"observed|{buffer.Status}|{finding.Budget}|{finding.ActualCount}|{finding.Limit}");
                }
                else if (fault is "ceiling-other-surface" or "ceiling-other-empty")
                {
                    var buffer = Assert.IsType<MapRoofEvaluationBuffer>(result.Buffer);
                    refusal = ObserveCentre(1);
                    if (fault == "ceiling-other-surface") refusal += "|" + ObserveCentre(3);

                    string ObserveCentre(int edgeIndex)
                    {
                        var edge = fixture.PortalPoints[edgeIndex];
                        float x = edge.X.ToSingle(), z = edge.Z.ToSingle() - .5f;
                        var frame = WorldFrame.Nearest(x, z);
                        buffer.Evaluate(new(frame, new(x - frame.X * WorldFrame.Grid, 1.5f, z - frame.Z * WorldFrame.Grid)), MapRoofMode.Auto);
                        return FormattableString.Invariant($"observed|{(int)buffer.Status}|{buffer.SpaceId ?? "-"}");
                    }
                }
                else if (fault is "face-limit" or "pose-cell-limit" or "prism-height-local") Assert.NotNull(result.Buffer);
                else Assert.Null(result.Buffer);
            }
            catch (MapDocumentException error)
            {
                status = "Thrown";
                nativeStatus = error.Reason == MapDocumentRefusal.GeometryNotRepresentable ? "NotRepresentable" : "Invalid";
                refusal = Refusal(error);
            }
            rows.Add(FormattableString.Invariant($"{fault}\t{seed}\t{status}\t{nativeStatus}\t{refusal}"));
        }
        const string name = "space-prepared-refusals.tsv";
        string? update = Environment.GetEnvironmentVariable("KE_MAP_SPACES_UPDATE");
        if (update is not null)
            File.WriteAllText(Path.Combine(update, name), string.Join('\n', rows) + "\n");
        else
            Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", name)), rows);
    }

    internal static string Refusal(MapDocumentException error) => MapSpaceRefusalFieldTests.Row(error);
}
