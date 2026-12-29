using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using KhaozEngine.Render3D;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Render3D;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed partial class TileWorldViewWaterOpticsTriangleTests
{
    static readonly RegionCoord South = new(0, 1);

    [Fact]
    [Trait("Issue", "2423")]
    public void PromotionDrawKeepsTheOldPictureUntilTheWorkerCertifiesTheWholeGroup()
    {
        TileWorldDocument doc = Border();
        Fill(doc, TileRenderTestData.Water, 69, 10, 71, 12);
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        var witness = new ProfileBuildWitness();
        using var view = View(scene, doc, dispatcher: dispatcher, witness: witness);
        view.LoadRegion(East, TileRegionResidencyState.Decor);
        Settle(view, dispatcher);
        view.LoadRegion(Origin);
        var previousFields = scene.TriangleFields.Keys.ToHashSet();
        Assert.Equal(2, previousFields.Count);
        var previousMeshes = scene.MeshLoads.ToHashSet();

        witness.Clear();
        BeginPromotion(view, dispatcher, East);
        scene.ClearFrame();
        view.Draw(Focus);
        Assert.True(previousFields.SetEquals(scene.TriangleFields.Keys));
        Assert.True(previousMeshes.SetEquals(scene.Drawn.Select(draw => draw.Handle)));
        Assert.DoesNotContain(witness.Builds, item => item.Key.Kind == TileWorldBuildKind.WaterCertification);

        int frameThread = Environment.CurrentManagedThreadId;
        var worker = new Thread(dispatcher.RunAll);
        worker.Start();
        worker.Join();
        Assert.Contains(witness.Builds, item =>
            item.Key.Kind == TileWorldBuildKind.WaterCertification && item.Thread != frameThread);
        Assert.True(previousFields.SetEquals(scene.TriangleFields.Keys));
        scene.ClearFrame();
        view.Draw(Focus);
        Assert.Equal(2, scene.TriangleFields.Count);
        Assert.All(previousFields, field => Assert.DoesNotContain(field, scene.TriangleFields.Keys));
        TileGroundSurfaceSnapshot full = view.AcceptedGroundSurface(East, 0)!;
        Assert.Equal(TileGroundLod.Full, full.Lod);
        Assert.Contains(full.Id, view.WaterSourcesOf(Origin, 0));
        Assert.Contains(full.Id, view.WaterSourcesOf(East, 0));
        Assert.Single(scene.Drawn, draw => !previousMeshes.Contains(draw.Handle));
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void DemotionCertifiesDependentWaterBeforeSwappingTheCoarseBed()
    {
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, Border(), dispatcher: dispatcher);
        view.LoadRegion(East);
        view.LoadRegion(Origin);
        TileGroundSurfaceSnapshot full = Assert.IsType<TileGroundSurfaceSnapshot>(view.AcceptedGroundSurface(East, 0));
        WaterOpticsHandle previous = Assert.Single(scene.TriangleFields).Key;

        view.LoadRegion(East, TileRegionResidencyState.Decor);
        dispatcher.RunAll();
        view.Draw(Focus);
        Assert.Same(full, view.AcceptedGroundSurface(East, 0));
        Assert.Equal(previous, Assert.Single(scene.TriangleFields).Key);

        dispatcher.RunAll();
        view.Draw(Focus);
        TileGroundSurfaceSnapshot coarse = Assert.IsType<TileGroundSurfaceSnapshot>(view.AcceptedGroundSurface(East, 0));
        Assert.Equal(TileGroundLod.Coarse4, coarse.Lod);
        Assert.Contains(coarse.Id, view.WaterSourcesOf(Origin, 0));
        Assert.DoesNotContain(full.Id, view.WaterSourcesOf(Origin, 0));
        Assert.NotEqual(previous, Assert.Single(scene.TriangleFields).Key);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void SimultaneousPromotionsRecertifyASharedDependentAgainstTheFirstAcceptedNeighbour()
    {
        TileWorldDocument doc = Border();
        doc.GetOrCreateRegion(South);
        Fill(doc, TileRenderTestData.Grass, 4, 48, 24, 80);
        Fill(doc, TileRenderTestData.Water, 12, 62, 15, 64);
        doc.SetCornerHeightCm(65, 13, 0, 100);
        doc.SetCornerHeightCm(13, 65, 0, -100);
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, doc, dispatcher: dispatcher);
        view.LoadRegion(East, TileRegionResidencyState.Decor);
        view.LoadRegion(South, TileRegionResidencyState.Decor);
        Settle(view, dispatcher);
        view.LoadRegion(Origin);
        TileGroundSurfaceSnapshot coarseSouth = view.AcceptedGroundSurface(South, 0)!;
        Assert.Equal(TileGroundLod.Coarse4, coarseSouth.Lod);
        Assert.Contains(coarseSouth.Id, view.WaterSourcesOf(Origin, 0));

        view.LoadRegion(South, TileRegionResidencyState.Gameplay);
        BeginPromotion(view, dispatcher, East);
        dispatcher.RunReverse();
        view.Draw(Focus);
        TileGroundSurfaceSnapshot fullEast = view.AcceptedGroundSurface(East, 0)!;
        Assert.Equal(TileGroundLod.Full, fullEast.Lod);
        Assert.Same(coarseSouth, view.AcceptedGroundSurface(South, 0));
        Assert.Contains(fullEast.Id, view.WaterSourcesOf(Origin, 0));
        Assert.Contains(coarseSouth.Id, view.WaterSourcesOf(Origin, 0));

        view.Draw(Focus);
        dispatcher.RunAll();
        view.Draw(Focus);
        TileGroundSurfaceSnapshot fullSouth = view.AcceptedGroundSurface(South, 0)!;
        Assert.Equal(TileGroundLod.Full, fullSouth.Lod);
        Assert.Same(fullEast, view.AcceptedGroundSurface(East, 0));
        Assert.Contains(fullEast.Id, view.WaterSourcesOf(Origin, 0));
        Assert.Contains(fullSouth.Id, view.WaterSourcesOf(Origin, 0));
        Assert.DoesNotContain(coarseSouth.Id, view.WaterSourcesOf(Origin, 0));
        Assert.Empty(view.WaterOpticsFailures);

        var syncScene = new RecordingTileWorldScene { OpticalPadding = scene.OpticalPadding };
        using var synchronous = View(syncScene, doc);
        synchronous.LoadRegion(East);
        synchronous.LoadRegion(South);
        synchronous.LoadRegion(Origin);
        AssertPackedFieldEqual(Assert.Single(syncScene.TriangleFields).Value, Assert.Single(scene.TriangleFields).Value);
    }

    [Theory]
    [Trait("Issue", "2423")]
    [InlineData("demote")]
    [InlineData("unload")]
    [InlineData("rebuild")]
    [InlineData("dispose")]
    public void SupersededCertificationCannotPublish(string change)
    {
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        TileWorldDocument doc = Border();
        using var view = View(scene, doc, dispatcher: dispatcher);
        view.LoadRegion(East, TileRegionResidencyState.Decor);
        Settle(view, dispatcher);
        view.LoadRegion(Origin);
        TileGroundSurfaceSnapshot previous = view.AcceptedGroundSurface(East, 0)!;
        var previousMeshes = scene.MeshLoads.ToHashSet();
        var previousFields = scene.TriangleFields.Keys.ToHashSet();
        Assert.NotEmpty(previousFields);
        BeginPromotion(view, dispatcher, East);
        Assert.Same(previous, view.AcceptedGroundSurface(East, 0));
        switch (change)
        {
            case "demote": view.LoadRegion(East, TileRegionResidencyState.Decor); break;
            case "unload": view.UnloadRegion(East); break;
            case "rebuild":
                view.MarkDirty(East, 0);
                view.Flush();
                break;
            case "dispose":
                view.Dispose();
                Assert.Empty(scene.TriangleFields);
                Assert.Equal(0, scene.AliveMeshCount);
                Assert.True(previousMeshes.SetEquals(scene.MeshLoads));
                Assert.All(scene.TriangleLoads, field => Assert.Contains(field, previousFields));
                return;
        }

        dispatcher.RunAt(0);
        scene.ClearFrame();
        view.Draw(Focus);
        var eastTransform = TileGroundMesher.WorldMatrix(doc, East);
        if (change == "unload")
        {
            Assert.Null(view.AcceptedGroundSurface(East, 0));
            Assert.DoesNotContain(scene.Drawn, draw => draw.World == eastTransform);
        }
        else
        {
            Assert.Same(previous, view.AcceptedGroundSurface(East, 0));
            Assert.Contains(Assert.Single(scene.Drawn, draw => draw.World == eastTransform).Handle, previousMeshes);
        }
        view.Dispose();
        Assert.Empty(scene.TriangleFields);
        Assert.Equal(0, scene.AliveMeshCount);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void LosingAnAcceptedSourceWhileUploadingRejectsTheStagedField()
    {
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, Border(), dispatcher: dispatcher);
        view.LoadRegion(East);
        view.LoadRegion(Origin, TileRegionResidencyState.Decor);
        Settle(view, dispatcher);
        TileGroundSurfaceSnapshot previous = view.AcceptedGroundSurface(Origin, 0)!;
        Assert.Single(scene.TriangleFields);

        int liveBeforeUnload = scene.AliveMeshCount;
        BeginPromotion(view, dispatcher, Origin);
        dispatcher.RunAll();
        scene.BeforeOpticalLoad = () =>
        {
            scene.BeforeOpticalLoad = null;
            view.UnloadRegion(East);
        };
        view.Draw(Focus);
        Assert.Same(previous, view.AcceptedGroundSurface(Origin, 0));
        Assert.Empty(scene.TriangleFields);
        Assert.Equal(liveBeforeUnload - 1, scene.AliveMeshCount);
        Settle(view, dispatcher);

        Assert.Equal(TileGroundLod.Full, view.AcceptedGroundSurface(Origin, 0)!.Lod);
        Assert.Equal(East, Assert.Single(view.WaterOpticsFailures).MissingRegion);
        Assert.Empty(scene.TriangleFields);
    }

    [Theory]
    [Trait("Issue", "2423")]
    [InlineData(false)]
    [InlineData(true)]
    public void ALookChangedDuringAProofNeverShowsAFieldThatDoesNotCoverIt(bool uncertified)
    {
        var scene = new RecordingTileWorldScene { Water = new WaterSettings { SwellAmplitude = 0f } };
        var dispatcher = new ManualTileBuildDispatcher();
        var options = Authored();
        using var view = View(scene, Interior(), options, dispatcher);
        BeginPromotion(view, dispatcher, Origin);
        Assert.Null(view.AcceptedGroundSurface(Origin, 0));
        var frames = new WaterFrames(view, scene, dispatcher, Focus);

        options.WaterLook = uncertified ? new WaterLook { WaveSource = WaterWaveSource.FftOcean } : Swell(1f);
        WaterPlane[] drawn = frames.Draw();
        for (int turn = 0; turn < 4; turn++)
        {
            // The scene refuses a plane whose field is too narrow for its look.
            if (uncertified) Assert.Empty(drawn);
            frames.Work();
            drawn = frames.Draw();
        }

        frames.Settle();
        Assert.Equal(TileGroundLod.Full, view.AcceptedGroundSurface(Origin, 0)!.Lod);
        if (uncertified)
        {
            Assert.Empty(scene.TriangleFields);
            Assert.Equal(TileWaterOpticsFailureKind.UncertifiedDisplacement, Assert.Single(view.WaterOpticsFailures).Kind);
        }
        else
        {
            WaterPlane plane = Assert.Single(Water(view, scene));
            WaterOpticsTriangleField field = Assert.Single(scene.TriangleFields).Value;
            Assert.Contains(field.CertifiedRectangles.ToArray(), certificate =>
                certificate.Minimum.X + plane.Optics.Origin.X <= plane.CenterX - plane.HalfExtentX - 1f &&
                certificate.Maximum.X + plane.Optics.Origin.X >= plane.CenterX + plane.HalfExtentX + 1f);
        }
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void FailedPromotionUploadDiscardsAllNewHandles()
    {
        TileWorldDocument doc = Border();
        Fill(doc, TileRenderTestData.Water, 69, 10, 71, 12);
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, doc, dispatcher: dispatcher);
        view.LoadRegion(East, TileRegionResidencyState.Decor);
        Settle(view, dispatcher);
        view.LoadRegion(Origin);
        TileGroundSurfaceSnapshot previous = view.AcceptedGroundSurface(East, 0)!;
        var previousFields = scene.TriangleFields.Keys.ToHashSet();
        Assert.Equal(2, previousFields.Count);
        int previousMeshes = scene.AliveMeshCount;

        BeginPromotion(view, dispatcher, East);
        dispatcher.RunAll();
        scene.ThrowOnMeshLoad = scene.MeshLoads.Count + 1;
        Assert.Throws<InvalidOperationException>(() => view.Draw(Focus));
        Assert.True(previousFields.SetEquals(scene.TriangleFields.Keys));
        Assert.Equal(previousMeshes, scene.AliveMeshCount);
        Assert.Same(previous, view.AcceptedGroundSurface(East, 0));
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void FailedCertificationKeepsTheAcceptedGroundAndReportsTheWorkerError()
    {
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        var witness = new ProfileBuildWitness();
        using var view = View(scene, Border(), dispatcher: dispatcher, witness: witness);
        view.LoadRegion(East, TileRegionResidencyState.Decor);
        Settle(view, dispatcher);
        view.LoadRegion(Origin);
        TileGroundSurfaceSnapshot previous = view.AcceptedGroundSurface(East, 0)!;
        WaterOpticsHandle field = Assert.Single(scene.TriangleFields).Key;
        BeginPromotion(view, dispatcher, East);
        witness.Refuse = key => key.Kind == TileWorldBuildKind.WaterCertification;
        dispatcher.RunAll();
        Assert.Throws<InvalidOperationException>(() => view.Draw(Focus));
        Assert.Same(previous, view.AcceptedGroundSurface(East, 0));
        Assert.Equal(field, Assert.Single(scene.TriangleFields).Key);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void WorkerReportsTheSameCoverageRefusalAsSynchronousLoad()
    {
        TileWorldDocument doc = Interior();
        doc.SetUnderlay(9, 11, 0, 0);
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        var witness = new ProfileBuildWitness();
        using var view = View(scene, doc, dispatcher: dispatcher, witness: witness);
        view.LoadRegion(Origin, TileRegionResidencyState.Decor);
        Settle(view, dispatcher);
        BeginPromotion(view, dispatcher, Origin);
        dispatcher.RunAll();
        view.Draw(Focus);
        Assert.Contains(witness.Builds, item => item.Key.Kind == TileWorldBuildKind.WaterCertification);
        Assert.Equal(TileGroundLod.Full, view.AcceptedGroundSurface(Origin, 0)!.Lod);
        Assert.Empty(scene.TriangleFields);

        var syncScene = new RecordingTileWorldScene { OpticalPadding = scene.OpticalPadding };
        using var synchronous = View(syncScene, doc);
        synchronous.LoadRegion(Origin);
        TileWaterOpticsFailure expected = Assert.Single(synchronous.WaterOpticsFailures);
        Assert.Equal(TileWaterOpticsFailureKind.IncompleteSurfaceCoverage, expected.Kind);
        Assert.Equal(expected, Assert.Single(view.WaterOpticsFailures));
    }

    [Theory]
    [Trait("Issue", "2423")]
    [InlineData(false)]
    [InlineData(true)]
    public void PrimePublishesCertifiedFieldsBeforeReturning(bool capture)
    {
        var scene = new RecordingTileWorldScene();
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, Interior(), dispatcher: dispatcher);
        view.LoadRegion(Origin, TileRegionResidencyState.Gameplay);
        if (capture)
        {
            dispatcher.RunAll();
            view.Draw(Focus);
            Assert.Empty(scene.TriangleFields);
            view.SettleForCapture(Origin);
        }
        else
        {
            view.FlushProfilePrime(Origin, new[] { Origin }.ToHashSet(), new System.Collections.Generic.HashSet<RegionCoord>());
        }
        Assert.Equal(TileGroundLod.Full, view.AcceptedGroundSurface(Origin, 0)!.Lod);
        Assert.NotEmpty(view.WaterSourcesOf(Origin, 0));
        WaterPlane plane = Assert.Single(Water(view, scene));
        Assert.True(scene.TriangleFields.ContainsKey(plane.Optics.Field));
        Assert.Empty(view.WaterOpticsFailures);
    }

    static void BeginPromotion(TileWorldView view, ManualTileBuildDispatcher dispatcher, RegionCoord region)
    {
        view.LoadRegion(region, TileRegionResidencyState.Gameplay);
        dispatcher.RunAll();
        view.Draw(Focus);
    }

    static void AssertPackedFieldEqual(WaterOpticsTriangleField expected, WaterOpticsTriangleField actual)
    {
        Assert.Equal(expected.Size, actual.Size);
        Assert.Equal(expected.BinColumns, actual.BinColumns);
        Assert.Equal(expected.BinRows, actual.BinRows);
        Assert.Equal(BitConverter.SingleToInt32Bits(expected.ReconstructionErrorBoundMetres),
            BitConverter.SingleToInt32Bits(actual.ReconstructionErrorBoundMetres));
        Assert.Equal(expected.CertifiedRectangles.ToArray(), actual.CertifiedRectangles.ToArray());
        Assert.True(MemoryMarshal.AsBytes(expected.AtlasScalars).SequenceEqual(MemoryMarshal.AsBytes(actual.AtlasScalars)));
    }
}
