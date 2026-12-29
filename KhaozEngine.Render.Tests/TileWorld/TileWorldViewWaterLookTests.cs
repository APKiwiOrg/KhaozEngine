using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Terrain;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Render3D;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed partial class TileWorldViewWaterOpticsTriangleTests
{
    static TileWorldView LoadedLake(RecordingTileWorldScene scene, ITileWorldScene drawn, TileWorldViewOptions options,
        ManualTileBuildDispatcher dispatcher)
    {
        scene.Water = new WaterSettings { SwellAmplitude = 0f };
        TileWorldView view = View(drawn, Lake(), options, dispatcher);
        foreach (RegionCoord region in new[] { South, Diagonal, Origin, East }) view.LoadRegion(region);
        return view;
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void AWiderLookReplacesTheOldOneOfTheWholeViewInOneFrame()
    {
        var scene = new RecordingTileWorldScene();
        var dispatcher = new ManualTileBuildDispatcher();
        TileWorldViewOptions options = Authored();
        options.WaterLook = Swell(.5f);
        using var view = LoadedLake(scene, scene, options, dispatcher);
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        int planes = frames.Draw().Length, loads = scene.TriangleLoads.Count;
        float? old = options.WaterLook.SwellWavelength;

        // The same object with other values, as a game that tunes its look has it.
        options.WaterLook.SwellWavelength = Swell(2f).SwellWavelength;
        options.WaterLook.Opacity = .4f;
        bool mixedProofs = false;
        WaterPlane[] drawn = frames.Draw();
        for (int frame = 0; frame < 12 && drawn[0].Look!.SwellWavelength == old; frame++)
        {
            Assert.Equal(planes, drawn.Length);
            Assert.NotEqual(.4f, drawn[0].Look!.Opacity);
            mixedProofs |= scene.TriangleLoads.Count == loads + 1;
            frames.Work();
            drawn = frames.Draw();
        }
        Assert.True(mixedProofs);
        Assert.Equal(planes, drawn.Length);
        Assert.Same(options.WaterLook, drawn[0].Look);
        AssertLakeMatchesTheGround(view, scene, drawn);

        options.WaterLook = Swell(2f);
        options.WaterLook.Opacity = .7f;
        Assert.Same(options.WaterLook, frames.Draw()[0].Look);
        Assert.Equal(loads + 2, scene.TriangleLoads.Count);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void WaterFollowsALookThatWidensInEveryFrame()
    {
        const int Late = 8;
        var scene = new RecordingTileWorldScene();
        var dispatcher = new ManualTileBuildDispatcher();
        TileWorldViewOptions options = Authored();
        options.WaterLook = Swell(.1f);
        using var view = LoadedLake(scene, scene, options, dispatcher);
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        int planes = frames.Draw().Length;

        for (int frame = 2; frame <= 30; frame++)
        {
            options.WaterLook = Swell(frame * .1f);
            WaterPlane[] drawn = frames.Draw();
            Assert.Equal(planes, drawn.Length);
            Assert.True(drawn[0].Look!.SwellWavelength >= Swell((frame - Late) * .1f).SwellWavelength,
                $"frame {frame} drew waves of {drawn[0].Look!.SwellWavelength}");
            frames.Work();
        }

        // A look that the drawn fields cover is taken at once, whatever is on its way.
        options.WaterLook = Swell(.2f);
        Assert.Same(options.WaterLook, frames.Draw()[0].Look);
        options.WaterLook = Swell(3f);
        Assert.Same(options.WaterLook, frames.Settle()[0].Look);
    }

    [Theory]
    [Trait("Issue", "2423")]
    [InlineData(false)]
    [InlineData(true)]
    public void WaterStaysAndNeedsNoProofWhileTheSwellCalmsAndPicksUpAgain(bool gusts)
    {
        var scene = new RecordingTileWorldScene();
        var dispatcher = new ManualTileBuildDispatcher();
        TileWorldViewOptions options = Authored();
        options.WaterLook = Swell(2f);
        using var view = LoadedLake(scene, scene, options, dispatcher);
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        int planes = frames.Settle().Length, proofs = frames.Proofs;
        for (int frame = 0; frame < (gusts ? 60 : 12); frame++)
        {
            options.WaterLook = Swell(gusts ? 1.2f + .7f * MathF.Cos(frame * MathF.PI / 10f) : frame == 0 ? .5f : 1f);
            WaterPlane[] drawn = frames.Draw();
            Assert.Equal(planes, drawn.Length);
            Assert.Same(options.WaterLook, drawn[0].Look);
            frames.Work();
        }
        Assert.Equal(proofs, frames.Proofs);
        Assert.Empty(view.WaterOpticsFailures);
    }

    [Theory]
    [Trait("Issue", "2423")]
    [InlineData(false)]
    [InlineData(true)]
    public void ARefusalForWavesThatNobodyAsksForAnyMoreLeavesTheWater(bool picksUpAgain)
    {
        var scene = new RecordingTileWorldScene();
        var dispatcher = new ManualTileBuildDispatcher();
        TileWorldViewOptions options = Authored();
        options.WaterLook = Swell(.5f);
        using var view = LoadedLake(scene, scene, options, dispatcher);
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        int planes = frames.Settle().Length;

        options.WaterLook = Swell(2f);
        frames.Draw();
        scene.RefuseSurfaceOnOpticalLoad = scene.TriangleLoads.Count + 1;
        int uploads = 0;
        scene.BeforeOpticalLoad = () =>
        {
            if (++uploads == 2) scene.RefuseSurfaceOnOpticalLoad = 0;
        };
        options.WaterLook = Swell(.25f);
        Assert.Equal(planes, frames.Draw().Length);
        if (picksUpAgain) options.WaterLook = Swell(1f);
        for (int frame = 0; frame < 12; frame++)
        {
            frames.Work();
            Assert.Equal(planes, frames.Draw().Length);
        }
        Assert.NotEqual(0, uploads);
        Assert.Same(options.WaterLook, frames.Settle()[0].Look);
        Assert.Empty(view.WaterOpticsFailures);
    }

    // A pond whose bed reaches as far as waves of half a metre and no further.
    static TileWorldDocument ShelteredPond()
    {
        TileWorldDocument doc = Doc(Origin);
        Fill(doc, TileRenderTestData.Grass, 9, 9, 14, 14);
        Fill(doc, TileRenderTestData.Water, 10, 10, 13, 13);
        return doc;
    }

    [Theory]
    [Trait("Issue", "2423")]
    [InlineData(false)]
    [InlineData(true)]
    public void NewGroundRefusedForWiderWavesIsAskedAgainAfterTheCalm(bool profile)
    {
        TileWorldDocument doc = ShelteredPond();
        var scene = new RecordingTileWorldScene { Water = new WaterSettings { SwellAmplitude = 0f } };
        var dispatcher = new ManualTileBuildDispatcher();
        TileWorldViewOptions options = Authored();
        options.WaterLook = Swell(.5f);
        using var view = View(scene, doc, options, dispatcher);
        if (profile) view.LoadRegion(Origin, TileRegionResidencyState.Gameplay);
        else view.LoadRegion(Origin);
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        Assert.Single(frames.Settle());
        TileGroundSurfaceSnapshot before = view.AcceptedGroundSurface(Origin, 0)!;

        options.WaterLook = Swell(2f);
        doc.SetCornerHeightCm(11, 11, 0, -200);
        view.MarkDirty(Origin, 0);
        int uploads = scene.MeshLoads.Count;
        for (int frame = 0; frame < 8; frame++)
        {
            // The ground is captured for two metres in the second frame and refused in the third.
            if (frame == 2) options.WaterLook = Swell(.5f);
            Assert.Single(frames.Draw());
            frames.Work();
        }
        WaterPlane plane = Assert.Single(frames.Settle());
        Assert.NotSame(before, view.AcceptedGroundSurface(Origin, 0));
        Assert.Equal(2f + plane.SurfaceY, FieldDepth(scene, plane, 11f, -11f), 4);
        Assert.Equal(uploads + 1, scene.MeshLoads.Count);
        Assert.Empty(view.WaterOpticsFailures);
    }

    [Theory]
    [Trait("Issue", "2423")]
    [InlineData(0)]
    [InlineData(1)]
    public void ChangingWeatherCannotHoldNewGroundBackForEver(int phase)
    {
        TileWorldDocument doc = ShelteredPond();
        var scene = new RecordingTileWorldScene { Water = new WaterSettings { SwellAmplitude = 0f } };
        var dispatcher = new ManualTileBuildDispatcher();
        TileWorldViewOptions options = Authored();
        options.WaterLook = Swell(.5f);
        using var view = View(scene, doc, options, dispatcher);
        view.LoadRegion(Origin);
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        var shown = new HashSet<TileGroundSurfaceId>();
        for (int frame = 0; frame < 24; frame++)
        {
            // In one of the phases every capture meets the wide waves and every result the narrow ones.
            options.WaterLook = Swell((frame + phase) % 2 == 0 ? 2f : .5f);
            doc.SetCornerHeightCm(11, 11, 0, (short)(-100 - 5 * frame));
            view.MarkDirty(Origin, 0);
            frames.Draw();
            shown.Add(view.AcceptedGroundSurface(Origin, 0)!.Id);
            frames.Work();
        }
        Assert.True(shown.Count > 2);

        options.WaterLook = Swell(.5f);
        WaterPlane plane = Assert.Single(frames.Settle());
        Assert.Equal(2.15f + plane.SurfaceY, FieldDepth(scene, plane, 11f, -11f), 4);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void AnEditLandsWhileManyFieldsWaitForAWiderLook()
    {
        RegionCoord[] regions = Enumerable.Range(0, 12).Select(i => new RegionCoord(2 * i, 0)).ToArray();
        TileWorldDocument doc = Ponds(regions);
        var scene = new RecordingTileWorldScene { Water = new WaterSettings { SwellAmplitude = 0f } };
        var dispatcher = new ManualTileBuildDispatcher();
        TileWorldViewOptions options = Authored();
        using var view = View(scene, doc, options, dispatcher);
        foreach (RegionCoord region in regions) view.LoadRegion(region);
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        options.WaterLook = Swell(2f);
        frames.Draw();

        RegionCoord edited = regions[^1];
        TileGroundSurfaceSnapshot before = view.AcceptedGroundSurface(edited, 0)!;
        doc.SetCornerHeightCm(edited.OriginX + 11, 11, 0, -200);
        view.MarkDirty(edited, 0);
        for (int frame = 0; frame < 10; frame++)
        {
            frames.Draw();
            frames.Work();
        }
        Assert.NotSame(before, view.AcceptedGroundSurface(edited, 0));

        WaterPlane[] drawn = frames.Settle(80);
        Assert.Equal(regions.Length, drawn.Length);
        Assert.Same(options.WaterLook, drawn[0].Look);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void WaterThatACalmerLookAllowsComesBackBesideWaterThatStaysRefused()
    {
        RegionCoord[] regions = [new(0, 0), new(2, 0), new(4, 0)];
        TileWorldDocument doc = Doc(regions);
        foreach (RegionCoord region in regions) Fill(doc, TileRenderTestData.Water, region.OriginX + 10, 10, region.OriginX + 13, 13);
        // The bed of the last pond reaches as far as waves of half a metre and no further.
        Fill(doc, TileRenderTestData.Grass, 265, 9, 270, 14);
        Fill(doc, TileRenderTestData.Water, 266, 10, 269, 13);
        var scene = new RecordingTileWorldScene { Water = new WaterSettings { SwellAmplitude = 0f } };
        var dispatcher = new ManualTileBuildDispatcher();
        TileWorldViewOptions options = Authored();
        options.WaterLook = Swell(2f);
        using var view = View(scene, doc, options, dispatcher);
        foreach (RegionCoord region in regions) view.LoadRegion(region);
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        Assert.Empty(frames.Settle());

        for (int frame = 0; frame < 12; frame++)
        {
            options.WaterLook = Swell(.5f + .02f * (frame % 4));
            frames.Draw();
            frames.Work();
        }
        Assert.True(Assert.Single(frames.Draw()).CenterX > 256f);
        Assert.Equal(2, view.WaterOpticsFailures.Count);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void ArrivalsAndEditsDuringAWiderLookLandWithIt()
    {
        TileWorldDocument doc = Lake();
        // A pond of South that is drawn before the lake arrives.
        Fill(doc, TileRenderTestData.Water, 56, 68, 58, 70);
        var scene = new RecordingTileWorldScene { Water = new WaterSettings { SwellAmplitude = 0f } };
        var dispatcher = new ManualTileBuildDispatcher();
        TileWorldViewOptions options = Authored();
        using var view = View(scene, doc, options, dispatcher);
        foreach (RegionCoord region in new[] { South, Diagonal }) view.LoadRegion(region);
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        Assert.Single(frames.Draw());

        options.WaterLook = Swell(2f);
        Assert.NotSame(options.WaterLook, Assert.Single(frames.Draw()).Look);
        view.LoadRegion(Origin, TileRegionResidencyState.Gameplay);
        view.LoadRegion(East, TileRegionResidencyState.Gameplay);
        Edit(view, doc, 57, 69, -80);
        WaterPlane[] drawn = frames.Settle();
        Assert.Equal((3, 3), (drawn.Length, scene.TriangleFields.Count));
        Assert.All(drawn, plane => Assert.Same(options.WaterLook, plane.Look));
        Assert.Empty(view.WaterOpticsFailures);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void ARefusedWiderProofDoesNotHoldTheLookBack()
    {
        var scene = new RecordingTileWorldScene();
        var dispatcher = new ManualTileBuildDispatcher();
        TileWorldViewOptions options = Authored();
        using var view = LoadedLake(scene, scene, options, dispatcher);
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        frames.Draw();

        scene.RefuseSurfaceOnOpticalLoad = scene.TriangleLoads.Count + 1;
        int uploads = 0;
        scene.BeforeOpticalLoad = () =>
        {
            if (++uploads == 2) scene.RefuseSurfaceOnOpticalLoad = 0;
        };
        options.WaterLook = Swell(2f);
        WaterPlane[] drawn = frames.Settle();
        Assert.Same(options.WaterLook, drawn[0].Look);
        Assert.Single(scene.TriangleFields);
        Assert.Equal(TileWaterOpticsFailureKind.UnrepresentableSurface, Assert.Single(view.WaterOpticsFailures).Kind);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void AnExplicitCallMovesTheLookBeforeItReturns()
    {
        var scene = new RecordingTileWorldScene();
        var dispatcher = new ManualTileBuildDispatcher();
        TileWorldViewOptions options = Authored();
        using var view = LoadedLake(scene, scene, options, dispatcher);
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        options.WaterLook = Swell(1f);
        frames.Draw();
        options.WaterLook = Swell(2f);
        frames.Call(view.Flush);

        WaterPlane[] drawn = frames.Draw();
        Assert.Same(options.WaterLook, drawn[0].Look);
        AssertLakeMatchesTheGround(view, scene, drawn);
        Assert.Equal(0, view.TrackedProfileBuilds);
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void TheShippedSceneStatesALookThatLaterSettingsDoNotReach()
    {
        using var scene = new Scene3D(new FakeGpuDevice(), new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm));
        ITileWorldWaterTriangleOpticsScene adapter = new Scene3DTileWorldScene(scene);
        scene.Post.Water.SwellWavelength = 10f;
        var live = new WaterLook { Opacity = .4f };
        var stated = new WaterLook();
        Assert.True(adapter.TryResolveWaterLook(live, stated));
        float padding = scene.GetWaterOpticsPadding(live);

        scene.Post.Water.SwellWavelength = 40f;
        live.Opacity = 1f;
        Assert.NotEqual(padding, scene.GetWaterOpticsPadding(live));
        Assert.Equal((padding, .4f), (scene.GetWaterOpticsPadding(stated), stated.Opacity));
        Assert.True(adapter.TryResolveWaterLook(null, stated));
        Assert.Equal((40f, scene.Post.Water.Opacity), (stated.SwellWavelength, stated.Opacity));
    }

    [Fact]
    [Trait("Issue", "2423")]
    public void ASceneThatCannotStateItsLookHidesWaterUntilItsWiderProofLands()
    {
        var scene = new RecordingTileWorldScene();
        var dispatcher = new ManualTileBuildDispatcher();
        TileWorldViewOptions options = Authored();
        using var view = LoadedLake(scene, new UnstatedLookScene(scene), options, dispatcher);
        var frames = new WaterFrames(view, scene, dispatcher, Focus);
        int planes = frames.Draw().Length;
        Assert.NotEqual(0, planes);

        options.WaterLook = Swell(2f);
        Assert.Empty(frames.Draw());
        WaterPlane[] drawn = frames.Settle();
        Assert.Equal(planes, drawn.Length);
        Assert.Same(options.WaterLook, drawn[0].Look);
        AssertLakeMatchesTheGround(view, scene, drawn);
    }

    // Implements what a scene had to before a view could ask for the effective look.
    sealed class UnstatedLookScene(RecordingTileWorldScene scene) : ITileWorldScene, ITileWorldWaterTriangleOpticsScene
    {
        public MeshHandle LoadMesh(GltfMesh mesh) => scene.LoadMesh(mesh);
        public void UnloadMesh(MeshHandle handle) => scene.UnloadMesh(handle);
        public void DrawMesh(MeshHandle handle, Matrix4x4 world) => scene.DrawMesh(handle, world);
        public IReadOnlyList<MeshHandle> LoadPropMeshes(IReadOnlyList<GltfMeshPart> parts) => scene.LoadPropMeshes(parts);
        public void UnloadPropMeshes(IReadOnlyList<MeshHandle> handles) => scene.UnloadPropMeshes(handles);
        public int DrawProps(IReadOnlyList<PropPlacement> placements,
            IReadOnlyDictionary<string, IReadOnlyList<MeshHandle>> parts, Vector3 focus, float drawRadius) => 0;
        public void DrawWater(in WaterPlane plane) => scene.DrawWater(plane);
        public WaterOpticsHandle LoadWaterOpticsTriangles(WaterOpticsTriangleField field) => scene.LoadWaterOpticsTriangles(field);
        public void UnloadWaterOpticsField(WaterOpticsHandle handle) => scene.UnloadWaterOpticsField(handle);
        public bool TryGetWaterOpticsPadding(WaterLook? look, out float padding, out WaterOpticsSurfaceFailure reason) =>
            scene.TryGetWaterOpticsPadding(look, out padding, out reason);
    }
}
