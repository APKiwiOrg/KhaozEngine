using System;
using System.Threading.Tasks;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed partial class TileWorldViewWaterOpticsTriangleTests
{
    [Theory]
    [Trait("Issue", "2423")]
    [InlineData("capture")]
    [InlineData("flush")]
    [InlineData("prime")]
    public async Task PublicationRejectsReentrantSettlementAtEntry(string operation)
    {
        await Task.Run(() =>
        {
            using var tmp = new TempDir();
            string directory = tmp.Sub("reentrant");
            TileWorldFile.Save(Interior(), directory);
            TileWorldSource source = TileWorldSource.Open(directory);
            source.EnsureLoaded(Origin);
            var scene = new RecordingTileWorldScene();
            var dispatcher = new ManualTileBuildDispatcher();
            using var view = View(scene, source.Document, dispatcher: dispatcher);
            var residency = new TileRegionResidency(source, view, new TileResidencyConfig(1, 2, int.MaxValue),
                new TileRegionResidencyProfile(0, 1, 2));
            BeginPromotion(view, dispatcher, Origin);
            dispatcher.RunAll();
            Exception? refusal = null;
            scene.BeforeOpticalLoad = () =>
            {
                scene.BeforeOpticalLoad = null;
                refusal = Record.Exception(() =>
                {
                    if (operation == "capture") view.SettleForCapture(Origin);
                    else if (operation == "flush") view.Flush();
                    else residency.PrimeAround(TileRenderTestData.CentreOf(Origin));
                });
                Assert.Null(view.AcceptedGroundSurface(Origin, 0));
                Assert.Empty(scene.TriangleFields);
            };
            view.Draw(Focus);
            Assert.IsType<InvalidOperationException>(refusal);
            Assert.NotNull(view.AcceptedGroundSurface(Origin, 0));
            Assert.Single(scene.TriangleFields);
        }).WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void SettleStopsWhenUploadsKeepChangingTheSelectedInputs()
    {
        var scene = new RecordingTileWorldScene();
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, Interior(), dispatcher: dispatcher);
        int liveBefore = scene.AliveMeshCount;
        view.LoadRegion(Origin, TileRegionResidencyState.Gameplay);
        int changed = 0;
        scene.BeforeOpticalLoad = () =>
        {
            if (++changed > 8) throw new TimeoutException();
            scene.OpticalPadding = scene.OpticalPadding == .25f ? .5f : .25f;
        };

        Assert.Throws<InvalidOperationException>(() => view.SettleForCapture(Origin));
        Assert.True(changed > 1);
        Assert.Null(view.AcceptedGroundSurface(Origin, 0));
        Assert.Empty(scene.TriangleFields);
        Assert.Equal(liveBefore, scene.AliveMeshCount);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void AllPlanesRetainOwnersAfterAnOvertakenUploadThrows()
    {
        TileWorldDocument doc = DocWithTwoPlaneNeighbour();
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, doc, dispatcher: dispatcher);
        int liveBefore = scene.AliveMeshCount;
        view.LoadRegion(East);
        BeginPromotion(view, dispatcher, Origin);
        for (short change = 1; change <= 2; change++)
        {
            doc.SetCornerHeightCm(68, 10, 0, change);
            view.MarkDirty(East, 0);
            view.Flush();
        }
        scene.ThrowOnOpticalLoad = scene.TriangleLoads.Count + 1;

        Assert.Throws<InvalidOperationException>(() => view.LoadRegion(East));
        Assert.Equal(TileRegionResidencyState.Gameplay, view.ResidencyOf(East));
        Assert.NotNull(view.AcceptedGroundSurface(East, 0));
        Assert.NotNull(view.AcceptedGroundSurface(East, 1));
        Assert.Equal(liveBefore + 2, scene.AliveMeshCount);
        view.UnloadRegion(East);
        Assert.Equal(liveBefore, scene.AliveMeshCount);
    }

    static TileWorldDocument DocWithTwoPlaneNeighbour()
    {
        var doc = new TileWorldDocument { Id = "two-planes", DisplayName = "Two planes", PlaneCount = 2 };
        doc.GetOrCreateRegion(Origin);
        doc.GetOrCreateRegion(East);
        Fill(doc, TileRenderTestData.Grass, 54, 8, 74, 18);
        Fill(doc, TileRenderTestData.Water, 59, 11, 63, 14);
        doc.SetUnderlay(70, 12, 1, TileRenderTestData.Grass);
        return doc;
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void ThirdSelectedPrimeReplacementSettlesAnOmittedGroup()
    {
        TileWorldDocument doc = InteriorBesideEast();
        RegionCoord[] arrivals = [new(2, -1), new(2, 0), new(2, 1)];
        foreach (RegionCoord arrival in arrivals) doc.GetOrCreateRegion(arrival);
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, doc, dispatcher: dispatcher);
        view.LoadRegion(East, TileRegionResidencyState.Gameplay);
        view.SettleForCapture(Origin);
        BeginPromotion(view, dispatcher, Origin);

        for (int change = 0; change < arrivals.Length; change++)
        {
            RegionCoord arrival = arrivals[change];
            view.LoadRegion(arrival, TileRegionResidencyState.Decor);
            doc.SetCornerHeightCm(68, 10, 0, (short)(10 + change));
            view.MarkDirty(East, 0);
            view.FlushProfilePrime(East, new System.Collections.Generic.HashSet<RegionCoord> { arrival },
                new System.Collections.Generic.HashSet<RegionCoord>());
            if (change < arrivals.Length - 1) Assert.Null(view.AcceptedGroundSurface(Origin, 0));
        }

        Assert.NotNull(view.AcceptedGroundSurface(Origin, 0));
        Assert.Contains(view.AcceptedGroundSurface(East, 0)!.Id, view.WaterSourcesOf(Origin, 0));
        Assert.Single(scene.TriangleFields);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void ForcedSettlementPublishesAnOlderOverlapFirst()
    {
        var diagonal = new RegionCoord(1, 1);
        TileWorldDocument doc = InteriorBesideEast();
        doc.GetOrCreateRegion(South);
        doc.GetOrCreateRegion(diagonal);
        Fill(doc, TileRenderTestData.Grass, 54, 57, 74, 77);
        Fill(doc, TileRenderTestData.Water, 59, 65, 63, 69);
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, doc, dispatcher: dispatcher);
        view.LoadRegion(East);
        view.LoadRegion(diagonal);
        BeginPromotion(view, dispatcher, Origin);
        view.LoadRegion(South, TileRegionResidencyState.Gameplay);
        while (dispatcher.PendingCount > 1) dispatcher.RunAt(dispatcher.PendingCount - 1);
        view.Draw(Focus);
        Assert.Null(view.AcceptedGroundSurface(Origin, 0));
        Assert.Null(view.AcceptedGroundSurface(South, 0));

        for (short change = 1; change <= 3; change++)
        {
            doc.SetCornerHeightCm(68, 70, 0, change);
            view.MarkDirty(diagonal, 0);
            view.Flush();
        }

        var older = Assert.IsType<TileGroundSurfaceSnapshot>(view.AcceptedGroundSurface(Origin, 0));
        Assert.NotNull(view.AcceptedGroundSurface(South, 0));
        Assert.Contains(older.Id, view.WaterSourcesOf(South, 0));
        Assert.Equal(2, scene.TriangleFields.Count);
        Assert.Empty(view.WaterOpticsFailures);
    }
}
