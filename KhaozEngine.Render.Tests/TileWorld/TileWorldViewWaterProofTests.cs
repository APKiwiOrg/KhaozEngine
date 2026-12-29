using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using KhaozEngine.Render3D;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Render3D;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed partial class TileWorldViewWaterOpticsTriangleTests
{
    static readonly RegionCoord Diagonal = new(1, 1);

    static WaterLook Swell(float metres) => new()
    {
        SwellAmplitude = .1f,
        SwellSteepness = 1f,
        SwellWavelength = metres * 2f * MathF.PI,
    };

    // One lake over the border of Origin and East. Waves of two metres reach the beds of South and Diagonal too.
    static TileWorldDocument Lake()
    {
        TileWorldDocument doc = Doc(Origin, East, South, Diagonal);
        Fill(doc, TileRenderTestData.Grass, 52, 48, 76, 76);
        Fill(doc, TileRenderTestData.Water, 60, 57, 68, 63);
        return doc;
    }

    // One pond in the middle of nowhere in each region.
    static TileWorldDocument Ponds(params RegionCoord[] regions)
    {
        TileWorldDocument doc = Doc(regions);
        foreach (RegionCoord region in regions)
        {
            Fill(doc, TileRenderTestData.Grass, region.OriginX + 4, region.OriginZ + 4, region.OriginX + 24, region.OriginZ + 24);
            Fill(doc, TileRenderTestData.Water, region.OriginX + 10, region.OriginZ + 10, region.OriginX + 13, region.OriginZ + 13);
        }
        return doc;
    }

    static void Edit(TileWorldView view, TileWorldDocument doc, int x, int z, short centimetres)
    {
        doc.SetCornerHeightCm(x, z, 0, centimetres);
        view.MarkDirty(new TileRect(x - 1, z - 1, 2, 2), 0);
    }

    static void AssertLakeMatchesTheGround(TileWorldView view, RecordingTileWorldScene scene, WaterPlane[] planes)
    {
        Assert.Empty(view.WaterOpticsFailures);
        Assert.Equal(2, scene.TriangleFields.Count);
        foreach ((float x, float z) in new[] { (62.3f, -60.4f), (66.3f, -60.4f) })
        {
            WaterPlane plane = Assert.Single(planes, p => MathF.Abs(x - p.CenterX) < p.HalfExtentX && MathF.Abs(z - p.CenterZ) < p.HalfExtentZ);
            Assert.Equal(OracleDepth(view, plane, x, z, Origin, East, South, Diagonal), FieldDepth(scene, plane, x, z), 4);
        }
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void OnlyAnotherThreadCanProveWhileAFrameRuns()
    {
        var gate = new TileWaterProof.Gate();
        TileWaterProof earlier = gate.Permit();
        gate.EnterDraw();
        Assert.Throws<InvalidOperationException>(gate.Permit);
        Assert.Throws<InvalidOperationException>(earlier.Begin);
        Exception? refusal = null;
        var worker = new Thread(() => refusal = Record.Exception(gate.Permit().Begin));
        worker.Start();
        worker.Join();
        Assert.Null(refusal);
        gate.LeaveDraw();
        earlier.Begin();
    }

    [Theory]
    [Trait("Issue", "2423")]
    [InlineData(false)]
    [InlineData(true)]
    public void NoChangeOfARegionProvesABedInDraw(bool profile)
    {
        TileWorldDocument doc = Lake();
        var scene = new RecordingTileWorldScene { Water = new WaterSettings { SwellAmplitude = 0f } };
        var dispatcher = new ManualTileBuildDispatcher();
        TileWorldViewOptions options = Authored();
        using var view = View(scene, doc, options, dispatcher);
        var frames = new WaterFrames(view, scene, dispatcher, Focus);

        void Load(RegionCoord region)
        {
            if (profile) view.LoadRegion(region, TileRegionResidencyState.Gameplay);
            else frames.Call(() => view.LoadRegion(region));
        }

        Action[] changes =
        [
            () => view.LoadRegion(South, TileRegionResidencyState.Decor),
            () => Load(Origin),
            () => Load(East),
            () => Edit(view, doc, 62, 60, -80),
            () => options.WaterLook = Swell(.5f),
            () => Edit(view, doc, 66, 60, -120),
            () => view.LoadRegion(Diagonal, TileRegionResidencyState.Decor),
            () => options.WaterLook = Swell(2f),
            () => view.LoadRegion(South, TileRegionResidencyState.Gameplay),
            () => view.LoadRegion(Diagonal, TileRegionResidencyState.Gameplay),
            () => Edit(view, doc, 62, 64, -40),
            () => view.UnloadRegion(East),
            () => options.WaterLook = Swell(1f),
            () => Load(East),
            () => view.LoadRegion(South, TileRegionResidencyState.Decor),
            () => Edit(view, doc, 65, 61, -90),
            () => options.WaterLook = Swell(2.5f),
        ];
        foreach (Action change in changes)
        {
            change();
            frames.Draw();
            frames.Draw();
            frames.Work();
            frames.Draw();
        }

        WaterPlane[] planes = frames.Settle();
        Assert.True(frames.Proofs > 0);
        Assert.Same(options.WaterLook, planes[0].Look);
        AssertLakeMatchesTheGround(view, scene, planes);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void AWaitingArrivalLandsWhileItsNeighbourIsEditedBeforeEveryDraw()
    {
        TileWorldDocument doc = InteriorBesideEast();
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, doc, dispatcher: dispatcher);
        view.LoadRegion(East);
        BeginPromotion(view, dispatcher, Origin);
        Assert.Null(view.AcceptedGroundSurface(Origin, 0));
        var frames = new WaterFrames(view, scene, dispatcher, Focus);

        short height = 0;
        for (int frame = 0; frame < 12; frame++)
        {
            // The corner lies inside the bed that the arrival reads from its neighbour.
            doc.SetCornerHeightCm(65, 12, 0, height += 10);
            view.MarkDirty(East, 0);
            frames.Draw();
            frames.Work();
        }
        Assert.Equal(TileGroundLod.Full, view.AcceptedGroundSurface(Origin, 0)?.Lod);
        Assert.NotEmpty(frames.Draw());

        WaterPlane plane = Assert.Single(frames.Settle());
        TileGroundSurfaceSnapshot east = view.AcceptedGroundSurface(East, 0)!;
        Assert.Equal(height / 100d, TileWaterBedOracle.Height([east], 65d, -12d), 4);
        Assert.Contains(east.Id, view.WaterSourcesOf(Origin, 0));
        Assert.Equal(OracleDepth(view, plane, 64.9f, -12.1f, Origin, East), FieldDepth(scene, plane, 64.9f, -12.1f), 4);
        Assert.Empty(view.WaterOpticsFailures);
    }

    [Theory]
    [Trait("Issue", "2423")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AStrokeShowsInSteps(bool profile, bool flushes)
    {
        TileWorldDocument doc = Interior();
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, doc, dispatcher: dispatcher);
        if (profile) view.LoadRegion(Origin, TileRegionResidencyState.Gameplay);
        else view.LoadRegion(Origin);
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        frames.Settle();
        var shown = new HashSet<TileGroundSurfaceId>();
        for (int frame = 1; frame <= 24; frame++)
        {
            doc.SetCornerHeightCm(11, 11, 0, (short)(-100 - 5 * frame));
            view.MarkDirty(Origin, 0);
            if (flushes) frames.Call(view.Flush);
            Assert.NotEmpty(frames.Draw());
            shown.Add(view.AcceptedGroundSurface(Origin, 0)!.Id);
            // The worker takes longer than a frame.
            if (frame % 3 == 0) frames.Work();
        }
        Assert.True(shown.Count > 2);

        WaterPlane plane = Assert.Single(frames.Settle());
        Assert.Equal(2.2f + plane.SurfaceY, FieldDepth(scene, plane, 11f, -11f), 4);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void AFlushFinishesAnEditThatDrawHandedOver()
    {
        TileWorldDocument doc = Interior();
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, doc, dispatcher: dispatcher);
        view.LoadRegion(Origin);
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        doc.SetCornerHeightCm(11, 11, 0, -200);
        view.MarkDirty(Origin, 0);
        frames.Draw();
        frames.Call(view.Flush);

        WaterPlane plane = Assert.Single(frames.Draw());
        Assert.Equal(2f + plane.SurfaceY, FieldDepth(scene, plane, 11f, -11f), 4);
        WaterOpticsHandle field = plane.Optics.Field;
        Assert.Equal(field, Assert.Single(frames.Settle()).Optics.Field);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void AFlushWithASmallBudgetLeavesOtherRegionsTheirPlace()
    {
        var far = new RegionCoord(5, 0);
        TileWorldDocument doc = Ponds(Origin, far);
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        TileWorldViewOptions options = Authored();
        options.MaxRebuildsPerFlush = 1;
        using var view = View(scene, doc, options, dispatcher);
        view.LoadRegion(Origin);
        view.LoadRegion(far);
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        TileGroundSurfaceSnapshot before = view.AcceptedGroundSurface(far, 0)!;
        doc.SetCornerHeightCm(far.OriginX + 11, 11, 0, -200);
        view.MarkDirty(far, 0);
        frames.Draw();
        for (int frame = 1; frame <= 8; frame++)
        {
            doc.SetCornerHeightCm(11, 11, 0, (short)(-100 - frame));
            view.MarkDirty(Origin, 0);
            frames.Call(view.Flush);
            frames.Draw();
            frames.Work();
        }
        Assert.NotSame(before, view.AcceptedGroundSurface(far, 0));

        WaterPlane plane = Assert.Single(frames.Settle(), p => p.CenterX < 64f);
        Assert.Equal(1.08f + plane.SurfaceY, FieldDepth(scene, plane, 11f, -11f), 4);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void AFlushRebuildsTheOldestAndLeavesTheRestOnTheWorker()
    {
        RegionCoord first = new(2, 0), second = new(5, 0);
        TileWorldDocument doc = Ponds(second, first);
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        TileWorldViewOptions options = Authored();
        options.MaxRebuildsPerFlush = 1;
        using var view = View(scene, doc, options, dispatcher);
        view.LoadRegion(second);
        view.LoadRegion(first);
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        RegionCoord[] edited = [first, second];
        TileGroundSurfaceSnapshot?[] before = edited.Select(region => view.AcceptedGroundSurface(region, 0)).ToArray();
        foreach (RegionCoord region in edited)
        {
            view.MarkDirty(region, 0);
            frames.Draw();
        }
        frames.Call(view.Flush);
        Assert.NotSame(before[0], view.AcceptedGroundSurface(first, 0));
        Assert.Same(before[1], view.AcceptedGroundSurface(second, 0));
        Assert.Equal((0, 1), (view.PendingRebuilds, view.TrackedProfileBuilds));
        frames.Settle();
        Assert.NotSame(before[1], view.AcceptedGroundSurface(second, 0));
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void AnEditAcrossTheBorderDuringAProofStillReachesTheNeighbour()
    {
        TileWorldDocument doc = Border();
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, doc, dispatcher: dispatcher);
        view.LoadRegion(East);
        view.LoadRegion(Origin);
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        Edit(view, doc, 66, 13, 50);
        frames.Draw();
        // The corner belongs to Origin. Only the normals along the border of East read it.
        Edit(view, doc, 63, 20, 80);
        frames.Settle();

        var expected = new RecordingTileWorldScene { OpticalPadding = 2f };
        using var fresh = View(expected, doc);
        fresh.LoadRegion(East);
        fresh.Draw(Focus);
        Assert.Equal(Normals(expected), Normals(scene));

        Vector3[] Normals(RecordingTileWorldScene drawn) => drawn.GroundMeshes[Assert.Single(drawn.Drawn,
            draw => draw.World == TileGroundMesher.WorldMatrix(doc, East)).Handle.Index].Vertices.Select(v => v.Normal).ToArray();
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void AMarkBeforeAnArrivalLandsAddsNoSecondUpload()
    {
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, Interior(), dispatcher: dispatcher);
        view.LoadRegion(Origin, TileRegionResidencyState.Gameplay);
        view.MarkDirty(Origin, 0);
        Assert.Single(new WaterFrames(view, scene, dispatcher, Focus).Settle());
        Assert.Single(scene.MeshLoads);
        Assert.Single(scene.TriangleLoads);
    }

    [Theory]
    [Trait("Issue", "2423")]
    [InlineData("flush")]
    [InlineData("load")]
    [InlineData("prime")]
    public void AnExplicitCallFinishesEveryWaitingChangeItOverlaps(string operation)
    {
        TileWorldDocument doc = InteriorBesideEast();
        var beyond = new RegionCoord(2, 0);
        doc.GetOrCreateRegion(beyond);
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, doc, dispatcher: dispatcher);
        if (operation == "prime")
        {
            view.LoadRegion(East, TileRegionResidencyState.Gameplay);
            view.SettleForCapture(Origin);
        }
        else view.LoadRegion(East);
        BeginPromotion(view, dispatcher, Origin);
        Assert.Null(view.AcceptedGroundSurface(Origin, 0));

        doc.SetCornerHeightCm(65, 12, 0, 40);
        view.MarkDirty(East, 0);
        switch (operation)
        {
            case "flush": view.Flush(); break;
            case "load": view.LoadRegion(East); break;
            default:
                // The prime settles East as the border of its arrival. The waiting Origin is not one of its regions.
                view.LoadRegion(beyond, TileRegionResidencyState.Gameplay);
                view.FlushProfilePrime(East, new HashSet<RegionCoord> { beyond }, new HashSet<RegionCoord>());
                break;
        }

        Assert.Equal(TileGroundLod.Full, view.AcceptedGroundSurface(Origin, 0)?.Lod);
        TileGroundSurfaceSnapshot east = view.AcceptedGroundSurface(East, 0)!;
        Assert.Equal(.4d, TileWaterBedOracle.Height([east], 65d, -12d), 4);
        Assert.Contains(east.Id, view.WaterSourcesOf(Origin, 0));
        Assert.Single(scene.TriangleFields);
        Assert.Empty(view.WaterOpticsFailures);
    }

    [Theory]
    [Trait("Issue", "2423")]
    [InlineData("dry")]
    [InlineData("changed")]
    [InlineData("refused")]
    public void AProofOverAnOlderDocumentKeepsAPictureUntilTheNextOneLands(string change)
    {
        TileWorldDocument doc = Interior();
        var scene = new RecordingTileWorldScene { OpticalPadding = 2f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, doc, dispatcher: dispatcher);
        view.LoadRegion(Origin, TileRegionResidencyState.Decor);
        view.SettleForCapture(Origin);
        TileGroundSurfaceSnapshot coarse = view.AcceptedGroundSurface(Origin, 0)!;
        BeginPromotion(view, dispatcher, Origin);
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        switch (change)
        {
            case "dry": Fill(doc, TileRenderTestData.Grass, 10, 10, 13, 13); break;
            case "changed": doc.SetCornerHeightCm(11, 11, 0, -200); break;
            default: doc.SetUnderlay(9, 11, 0, 0); break;
        }
        view.MarkDirty(Origin, 0);

        frames.Draw();
        Assert.Same(coarse, view.AcceptedGroundSurface(Origin, 0));
        Assert.Single(scene.TriangleFields);
        WaterPlane[] planes = frames.Settle();
        TileGroundSurfaceSnapshot full = view.AcceptedGroundSurface(Origin, 0)!;
        Assert.Equal(TileGroundLod.Full, full.Lod);
        if (change == "refused")
        {
            Assert.Equal(TileWaterOpticsFailureKind.IncompleteSurfaceCoverage, Assert.Single(view.WaterOpticsFailures).Kind);
            Assert.Empty(planes);
            return;
        }
        Assert.Empty(view.WaterOpticsFailures);
        if (change == "dry") Assert.Empty(planes);
        else Assert.Equal(OracleDepth(view, Assert.Single(planes), 11f, -11f, Origin), FieldDepth(scene, planes[0], 11f, -11f), 4);
    }
}
