using System;
using System.IO;
using System.Linq;
using KhaozEngine.Render3D;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed partial class TileWorldViewWaterOpticsTriangleTests
{
    [Theory]
    [Trait("Issue", "2423")]
    [InlineData(false)]
    [InlineData(true)]
    public void ASelectedWetArrivalSettlesAfterItsOwnStreamAnnouncement(bool capture)
    {
        using var tmp = new TempDir();
        string directory = Path.Combine(tmp.Path, "wet");
        TileWorldFile.Save(Interior(), directory);
        using var fixture = ProfileFixture.Open(directory, new TileRegionResidencyProfile(0, 1, 2), Authored());
        TileCoord observer = TileRenderTestData.CentreOf(Origin);
        if (capture)
        {
            fixture.Residency.Update(observer);
            fixture.View.SettleForCapture(Origin);
        }
        else fixture.Residency.PrimeAround(observer);

        Assert.NotEmpty(fixture.Scene.MeshLoads);
        Assert.Equal(TileGroundLod.Full, fixture.View.AcceptedGroundSurface(Origin, 0)?.Lod);
        Assert.Single(fixture.Scene.TriangleFields);
        Assert.Empty(fixture.View.WaterOpticsFailures);
    }

    [Theory]
    [Trait("Issue", "2423")]
    [InlineData("own")]
    [InlineData("registered")]
    [InlineData("new reach")]
    public void DrawDefersWiderPaddingProofWhileAnAcceptedCoarseRegionIsPromoting(string path)
    {
        var scene = new RecordingTileWorldScene { OpticalPadding = .25f };
        var dispatcher = new ManualTileBuildDispatcher();
        bool dependent = path != "own";
        using var view = View(scene, path switch { "registered" => Border(), "new reach" => InteriorBesideEast(), _ => Interior() },
            dispatcher: dispatcher);
        RegionCoord promoted = dependent ? East : Origin;
        view.LoadRegion(promoted, TileRegionResidencyState.Decor);
        view.SettleForCapture(Origin);
        if (dependent) view.LoadRegion(Origin);
        TileGroundSurfaceSnapshot coarse = Assert.IsType<TileGroundSurfaceSnapshot>(view.AcceptedGroundSurface(promoted, 0));
        Assert.Single(scene.TriangleFields);
        BeginPromotion(view, dispatcher, promoted);

        if (path == "new reach") Assert.DoesNotContain(coarse.Id, view.WaterSourcesOf(Origin, 0));
        scene.OpticalPadding = 2f;
        bool worker = false, proved = false;
        view.OnWaterProof = () =>
        {
            Assert.True(worker);
            proved = true;
        };
        view.Draw(Focus);

        Assert.False(proved);
        Assert.Same(coarse, view.AcceptedGroundSurface(promoted, 0));
        Assert.Empty(scene.TriangleFields);
        for (int turn = 0; turn < 5; turn++)
        {
            worker = true;
            dispatcher.RunAll();
            worker = false;
            view.Draw(Focus);
        }
        Assert.True(proved);
        var full = Assert.IsType<TileGroundSurfaceSnapshot>(view.AcceptedGroundSurface(promoted, 0));
        Assert.Equal(TileGroundLod.Full, full.Lod);
        Assert.Contains(full.Id, view.WaterSourcesOf(Origin, 0));
        Assert.Single(scene.TriangleFields);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void ThreeOverlappingPromotionsSettleBehindTheOldestGroup()
    {
        var diagonal = new RegionCoord(1, 1);
        TileWorldDocument doc = Doc(Origin, East, South, diagonal);
        Fill(doc, TileRenderTestData.Grass, 54, 54, 74, 74);
        Fill(doc, TileRenderTestData.Water, 60, 60, 64, 64);
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        var witness = new ProfileBuildWitness();
        using var view = View(scene, doc, dispatcher: dispatcher, witness: witness);
        RegionCoord[] neighbours = [East, South, diagonal];
        foreach (RegionCoord region in neighbours) view.LoadRegion(region, TileRegionResidencyState.Decor);
        view.SettleForCapture(Origin);
        view.LoadRegion(Origin);
        Assert.Single(scene.TriangleFields);
        foreach (RegionCoord region in neighbours) view.LoadRegion(region, TileRegionResidencyState.Gameplay);
        dispatcher.RunAll();
        view.Draw(Focus);
        view.Draw(Focus);
        witness.Clear();
        dispatcher.RunReverse();

        Assert.Contains(witness.Builds, item => item.Key.Kind == TileWorldBuildKind.WaterCertification && item.Key.Region == East);
        Assert.DoesNotContain(witness.Builds, item => item.Key.Kind == TileWorldBuildKind.WaterCertification && item.Key.Region != East);
        view.Draw(Focus);
        Assert.Equal(TileGroundLod.Full, view.AcceptedGroundSurface(East, 0)?.Lod);
        for (int turn = 0; turn < 2 * neighbours.Length && view.TrackedProfileBuilds > 0; turn++)
        {
            dispatcher.RunAll();
            view.Draw(Focus);
        }

        Assert.Equal(0, view.TrackedProfileBuilds);
        Assert.All(neighbours, region =>
        {
            TileGroundSurfaceSnapshot surface = Assert.IsType<TileGroundSurfaceSnapshot>(view.AcceptedGroundSurface(region, 0));
            Assert.Equal(TileGroundLod.Full, surface.Lod);
            Assert.Contains(surface.Id, view.WaterSourcesOf(Origin, 0));
        });
        Assert.Single(scene.TriangleFields);
        Assert.Empty(view.WaterOpticsFailures);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void RepeatedProfileReplacementsWaitForAnOlderFirstPublication()
    {
        TileWorldDocument doc = InteriorBesideEast();
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, doc, dispatcher: dispatcher);
        view.LoadRegion(East, TileRegionResidencyState.Gameplay);
        view.SettleForCapture(Origin);
        var previous = Assert.IsType<TileGroundSurfaceSnapshot>(view.AcceptedGroundSurface(East, 0));
        BeginPromotion(view, dispatcher, Origin);
        Assert.Null(view.AcceptedGroundSurface(Origin, 0));

        for (int change = 1; change <= 3; change++)
        {
            doc.SetCornerHeightCm(68, 10, 0, (short)(10 * change));
            view.MarkDirty(East, 0);
            view.Flush();
            while (dispatcher.PendingCount > 1) dispatcher.RunAt(dispatcher.PendingCount - 1);
            view.Draw(Focus);
            Assert.Same(previous, view.AcceptedGroundSurface(East, 0));
        }

        dispatcher.RunAll();
        view.Draw(Focus);
        Assert.Equal(TileGroundLod.Full, view.AcceptedGroundSurface(Origin, 0)?.Lod);
        Assert.Contains(previous.Id, view.WaterSourcesOf(Origin, 0));
        Assert.Single(scene.TriangleFields);

        Settle(view, dispatcher);
        var current = Assert.IsType<TileGroundSurfaceSnapshot>(view.AcceptedGroundSurface(East, 0));
        Assert.NotSame(previous, current);
        Assert.Contains(current.Id, view.WaterSourcesOf(Origin, 0));
        Assert.Empty(view.WaterOpticsFailures);
    }

    [Theory]
    [Trait("Issue", "2423")]
    [InlineData(false)]
    [InlineData(true)]
    public void ThirdSynchronousNeighbourReplacementWaitsOnlyInDraw(bool inDraw)
    {
        TileWorldDocument doc = InteriorBesideEast();
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, doc, dispatcher: dispatcher);
        view.LoadRegion(East);
        BeginPromotion(view, dispatcher, Origin);
        Assert.Null(view.AcceptedGroundSurface(Origin, 0));

        bool proved = false;
        view.OnWaterProof = () => proved = true;
        for (int change = 1; change <= 3; change++)
        {
            TileGroundSurfaceSnapshot? previous = view.AcceptedGroundSurface(East, 0);
            doc.SetCornerHeightCm(68, 10, 0, (short)(10 * change));
            view.MarkDirty(East, 0);
            if (inDraw)
            {
                view.Draw(Focus);
                Assert.False(proved);
                if (change == 3) Assert.Same(previous, view.AcceptedGroundSurface(East, 0));
            }
            else view.Flush();
            if (inDraw || change < 3) Assert.Null(view.AcceptedGroundSurface(Origin, 0));
        }
        if (inDraw) Settle(view, dispatcher);

        Assert.Equal(TileGroundLod.Full, view.AcceptedGroundSurface(Origin, 0)?.Lod);
        Assert.Contains(view.AcceptedGroundSurface(East, 0)!.Id, view.WaterSourcesOf(Origin, 0));
        Assert.Single(scene.TriangleFields);
        Assert.Empty(view.WaterOpticsFailures);
    }

    static TileWorldDocument InteriorBesideEast()
    {
        TileWorldDocument doc = Doc(Origin, East);
        Fill(doc, TileRenderTestData.Grass, 54, 8, 74, 18);
        Fill(doc, TileRenderTestData.Water, 59, 11, 63, 14);
        return doc;
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void PromotionReadsTheSameBedWitnessesInSmallAndLargeWorlds()
    {
        var small = PromotionReads(distantRegions: 0);
        var large = PromotionReads(distantRegions: 64);
        Assert.True(small.Capture > 0 && small.Comparison > 0);
        Assert.Equal(small, large);
    }

    static (int Capture, int Comparison, int ManifestReads, int ManifestCopies) PromotionReads(int distantRegions)
    {
        TileWorldDocument doc = Border();
        for (int region = 0; region < distantRegions; region++)
        {
            var far = new RegionCoord(10 + region, 10);
            doc.GetOrCreateRegion(far);
            doc.SetUnderlay(far.OriginX, far.OriginZ, 0, TileRenderTestData.Grass);
        }
        using var tmp = new TempDir();
        string directory = tmp.Sub("crossing");
        TileWorldFile.Save(doc, directory);
        TileWorldSource source = TileWorldSource.Open(directory);
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, source.Document, dispatcher: dispatcher);
        var residency = new TileRegionResidency(source, view, new TileResidencyConfig(1, 2, int.MaxValue),
            new TileRegionResidencyProfile(0, 1, 2));
        residency.PrimeAround(TileRenderTestData.CentreOf(Origin));
        view.SettleForCapture(Origin);
        Assert.Equal(distantRegions, source.Document.UnloadedRegionHashes.Count);
        int capture = 0, comparison = 0, manifestReads = 0, manifestCopies = 0;
        view.GroundManifestRead = (reads, copies) => { manifestReads += reads; manifestCopies += copies; };
        view.WaterPhaseMeasured = (phase, _, reads) =>
        {
            if (phase == TileWaterPublicationPhase.Capture) capture += reads;
            if (phase == TileWaterPublicationPhase.Comparison) comparison += reads;
        };
        residency.Update(TileRenderTestData.CentreOf(East));
        for (int turn = 0; turn < 10 && view.TrackedProfileBuilds > 0; turn++)
        {
            dispatcher.RunAll();
            view.Draw(Focus);
        }
        Assert.Equal(TileGroundLod.Full, view.AcceptedGroundSurface(East, 0)?.Lod);
        Assert.Equal(0, view.TrackedProfileBuilds);
        Assert.True(manifestReads > 0);
        return (capture, comparison, manifestReads, manifestCopies);
    }
}
