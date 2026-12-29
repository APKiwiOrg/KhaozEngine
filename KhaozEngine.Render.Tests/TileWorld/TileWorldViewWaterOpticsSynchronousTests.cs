using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using KhaozEngine.Render3D;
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
    [InlineData("load")]
    [InlineData("draw")]
    [InlineData("interior")]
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
            void EnterAgain()
            {
                scene.BeforeOpticalLoad = null;
                TileGroundSurfaceSnapshot? before = view.AcceptedGroundSurface(Origin, 0);
                int fields = scene.TriangleFields.Count, regions = view.LoadedRegionCount;
                refusal = Record.Exception(() => Enter(operation, view, residency));
                Assert.Same(before, view.AcceptedGroundSurface(Origin, 0));
                Assert.Equal((fields, regions), (scene.TriangleFields.Count, view.LoadedRegionCount));
            }

            scene.BeforeOpticalLoad = EnterAgain;
            view.Draw(Focus);
            Assert.IsType<InvalidOperationException>(refusal);
            Assert.NotNull(view.AcceptedGroundSurface(Origin, 0));
            Assert.Single(scene.TriangleFields);

            refusal = null;
            scene.OpticalPadding = 1f;
            scene.BeforeOpticalLoad = EnterAgain;
            view.Flush();
            Assert.IsType<InvalidOperationException>(refusal);
            Assert.Single(scene.TriangleFields);
        }).WaitAsync(TimeSpan.FromSeconds(30));
    }

    static void Enter(string operation, TileWorldView view, TileRegionResidency residency)
    {
        switch (operation)
        {
            case "capture": view.SettleForCapture(Origin); break;
            case "flush": view.Flush(); break;
            case "load": view.LoadRegion(East); break;
            case "draw": view.Draw(Focus); break;
            case "interior": view.SettleInteriorCutForCapture(Focus); break;
            default: residency.PrimeAround(TileRenderTestData.CentreOf(Origin)); break;
        }
    }

    [Theory]
    [Trait("Issue", "2423")]
    [InlineData("capture")]
    [InlineData("flush")]
    [InlineData("prime")]
    [InlineData("load")]
    [InlineData("draw")]
    [InlineData("interior")]
    public void AGroundUploadOfASceneDepthViewRejectsTheSameCalls(string operation)
    {
        using var tmp = new TempDir();
        TileWorldSource source = TileWorldSource.Open(TileRenderTestData.SaveGrid(tmp, 2, 1));
        source.EnsureLoaded(Origin);
        source.EnsureLoaded(East);
        var scene = new RecordingTileWorldScene();
        using var view = View(scene, source.Document, new TileWorldViewOptions());
        var residency = new TileRegionResidency(source, view, TileResidencyConfig.Default);
        Exception? refusal = null;
        scene.BeforeMeshLoad = () =>
        {
            scene.BeforeMeshLoad = null;
            refusal = Record.Exception(() => Enter(operation, view, residency));
        };
        view.LoadRegion(Origin);
        Assert.IsType<InvalidOperationException>(refusal);
        Assert.Equal((1, TileRegionResidencyState.Gameplay), (view.LoadedRegionCount, view.ResidencyOf(Origin)));
    }

    [Theory]
    [Trait("Issue", "2423")]
    [InlineData(false)]
    [InlineData(true)]
    public void SettleStopsWhenUploadsKeepChangingItsSources(bool profile)
    {
        TileWorldDocument doc = Interior();
        var scene = new RecordingTileWorldScene();
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, doc, dispatcher: dispatcher);
        int liveBefore = scene.AliveMeshCount, uploads = 0;
        if (profile) view.LoadRegion(Origin, TileRegionResidencyState.Gameplay);
        else
        {
            view.LoadRegion(Origin);
            view.MarkDirty(Origin, 0);
        }
        scene.BeforeOpticalLoad = () =>
        {
            if (++uploads > 32) throw new TimeoutException();
            doc.SetCornerHeightCm(11, 11, 0, (short)(-100 - uploads));
            view.MarkDirty(Origin, 0);
        };
        Assert.Throws<InvalidOperationException>(() => view.SettleForCapture(Origin));
        Assert.True(uploads > 1);

        scene.BeforeOpticalLoad = null;
        view.SettleForCapture(Origin);
        WaterPlane plane = Assert.Single(Water(view, scene));
        Assert.Equal((100 + uploads) / 100d + plane.SurfaceY, FieldDepth(scene, plane, 11f, -11f), 4);
        view.UnloadRegion(Origin);
        Assert.Empty(scene.TriangleFields);
        Assert.Equal(liveBefore, scene.AliveMeshCount);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void ALoadStaysCompleteWhenTheWaitingChangeItFinishesThrows()
    {
        TileWorldDocument doc = DocWithTwoPlaneNeighbour();
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, doc, dispatcher: dispatcher);
        int liveBefore = scene.AliveMeshCount;
        view.LoadRegion(East);
        BeginPromotion(view, dispatcher, Origin);
        scene.ThrowOnOpticalLoad = scene.TriangleLoads.Count + 1;

        Assert.Throws<InvalidOperationException>(() => view.LoadRegion(East));
        Assert.Equal(TileRegionResidencyState.Gameplay, view.ResidencyOf(East));
        Assert.NotNull(view.AcceptedGroundSurface(East, 0));
        Assert.NotNull(view.AcceptedGroundSurface(East, 1));
        Assert.Equal(liveBefore + 2, scene.AliveMeshCount);

        scene.ThrowOnOpticalLoad = 0;
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        frames.Draw();
        Assert.Null(view.AcceptedGroundSurface(Origin, 0));
        Assert.NotEmpty(frames.Settle());
        Assert.Contains(view.AcceptedGroundSurface(East, 0)!.Id, view.WaterSourcesOf(Origin, 0));
        view.UnloadRegion(Origin);
        view.UnloadRegion(East);
        Assert.Empty(scene.TriangleFields);
        Assert.Equal(liveBefore, scene.AliveMeshCount);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void ALoadWhoseReleaseThrowsStaysOnTheScreenAndReleasesTheRest()
    {
        // Two ponds at the edge of the world whose fields the arrival of East replaces, and a second level of Origin.
        TileWorldDocument doc = Doc(Origin, South);
        Fill(doc, TileRenderTestData.Grass, 40, 4, 64, 84);
        Fill(doc, TileRenderTestData.Water, 62, 12, 64, 15);
        Fill(doc, TileRenderTestData.Water, 62, 65, 64, 67);
        Fill(doc, TileRenderTestData.Water, 50, 30, 52, 32);
        for (int z = 28; z <= 34; z++)
            for (int x = 48; x <= 54; x++) doc.SetCornerHeightCm(x, z, 0, 250);
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        TileWorldViewOptions options = Authored();
        options.PropLayers = [TileWorldRoofPropLayerTests.Roofs()];
        using var view = View(scene, doc, options, dispatcher);
        int empty = scene.AliveMeshCount;
        view.LoadRegion(Origin);
        view.LoadRegion(South);
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        int planes = frames.Settle().Length, meshes = scene.AliveMeshCount;
        WaterOpticsHandle[] old = scene.TriangleFields.Keys.ToArray();
        Assert.Equal(3, old.Length);
        scene.OpticalUnloads.Clear();

        doc.GetOrCreateRegion(East);
        Fill(doc, TileRenderTestData.Grass, 64, 4, 80, 64);
        doc.AddObject("roof_flat", 90, 30, 0, 0);
        scene.ThrowOnOpticalUnload = 1;
        frames.Call(() => Assert.Throws<InvalidOperationException>(() => view.LoadRegion(East)));

        Assert.Equal(old.ToHashSet(), scene.OpticalUnloads.ToHashSet());
        Assert.Equal((old.Length, old.Length), (scene.OpticalUnloads.Count, scene.TriangleFields.Count));
        Assert.Equal(meshes + 1, scene.AliveMeshCount);
        Assert.NotNull(view.AcceptedGroundSurface(East, 0));
        Assert.Contains(view.WaterSourcesOf(Origin, 0), source => source.Region == East);
        Assert.Equal(planes, frames.Draw().Length);
        Assert.Equal(planes, frames.Settle().Length);
        Assert.Contains(scene.ClusterBuildRequests, request => request.Placements.Count == 1);

        foreach (RegionCoord region in new[] { Origin, South, East }) view.UnloadRegion(region);
        Assert.Empty(scene.TriangleFields);
        Assert.Equal(empty, scene.AliveMeshCount);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void AWaitingChangeWhoseReleaseThrowsHasLanded()
    {
        TileWorldDocument doc = InteriorBesideEast();
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, doc, dispatcher: dispatcher);
        view.LoadRegion(East);
        view.LoadRegion(Origin, TileRegionResidencyState.Decor);
        view.SettleForCapture(Origin);
        BeginPromotion(view, dispatcher, Origin);
        doc.SetCornerHeightCm(65, 12, 0, 40);
        view.MarkDirty(East, 0);
        // The flush replaces the field over the edited East first and over the full Origin after it.
        scene.ThrowOnOpticalUnload = scene.OpticalUnloads.Count + 2;
        Assert.Throws<InvalidOperationException>(view.Flush);

        Assert.Equal(TileGroundLod.Full, view.AcceptedGroundSurface(Origin, 0)?.Lod);
        int loads = scene.MeshLoads.Count;
        // What the call took back from the worker still runs there, without an effect.
        dispatcher.RunAll();
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        Assert.Single(frames.Settle());
        Assert.Equal((loads, 0), (scene.MeshLoads.Count, frames.Proofs));
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void AnUnloadThatThrowsLeavesNoWaterOverItsGround()
    {
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, Border(), dispatcher: dispatcher);
        view.LoadRegion(East);
        MeshHandle east = scene.MeshLoads[^1];
        view.LoadRegion(Origin);
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        Assert.Single(frames.Draw());
        scene.UnloadMesh(east);
        Assert.Throws<InvalidOperationException>(() => view.UnloadRegion(East));
        Assert.Empty(frames.Draw());
        Assert.Empty(scene.TriangleFields);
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

    [Theory]
    [Trait("Issue", "2423")]
    [InlineData(false)]
    [InlineData(true)]
    public void ASettlingCallBuildsOnlyTheNewestOfTwoMarks(bool prime)
    {
        TileWorldDocument doc = InteriorBesideEast();
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, doc, dispatcher: dispatcher);
        view.LoadRegion(Origin, TileRegionResidencyState.Gameplay);
        view.LoadRegion(East, TileRegionResidencyState.Gameplay);
        view.SettleForCapture(Origin);
        view.MarkDirty(Origin, 0);
        view.Draw(Focus);
        doc.SetCornerHeightCm(60, 12, 0, -200);
        view.MarkDirty(Origin, 0);
        int meshes = scene.MeshLoads.Count;
        if (prime)
        {
            var beyond = new RegionCoord(-1, 0);
            doc.GetOrCreateRegion(beyond);
            view.LoadRegion(beyond, TileRegionResidencyState.Gameplay);
            view.FlushProfilePrime(Origin, new HashSet<RegionCoord> { beyond }, new HashSet<RegionCoord>());
        }
        else view.SettleForCapture(Origin);

        Assert.Equal(meshes + 1, scene.MeshLoads.Count);
        WaterPlane plane = Assert.Single(Water(view, scene));
        Assert.Equal(2f + plane.SurfaceY, FieldDepth(scene, plane, 60f, -12f), 4);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void AFlushFinishesAChainOfOverlappingWaitingChanges()
    {
        TileWorldDocument doc = InteriorBesideEast();
        doc.GetOrCreateRegion(South);
        doc.GetOrCreateRegion(Diagonal);
        Fill(doc, TileRenderTestData.Grass, 54, 57, 74, 77);
        Fill(doc, TileRenderTestData.Water, 59, 65, 63, 69);
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, doc, dispatcher: dispatcher);
        view.LoadRegion(East);
        view.LoadRegion(Diagonal);
        BeginPromotion(view, dispatcher, Origin);
        view.LoadRegion(South, TileRegionResidencyState.Gameplay);
        while (dispatcher.PendingCount > 1) dispatcher.RunAt(dispatcher.PendingCount - 1);
        view.Draw(Focus);
        Assert.Null(view.AcceptedGroundSurface(Origin, 0));
        Assert.Null(view.AcceptedGroundSurface(South, 0));

        doc.SetCornerHeightCm(68, 70, 0, 1);
        view.MarkDirty(Diagonal, 0);
        view.Flush();

        var older = Assert.IsType<TileGroundSurfaceSnapshot>(view.AcceptedGroundSurface(Origin, 0));
        Assert.NotNull(view.AcceptedGroundSurface(South, 0));
        Assert.Contains(older.Id, view.WaterSourcesOf(South, 0));
        Assert.Equal(2, scene.TriangleFields.Count);
        Assert.Empty(view.WaterOpticsFailures);
    }
}
