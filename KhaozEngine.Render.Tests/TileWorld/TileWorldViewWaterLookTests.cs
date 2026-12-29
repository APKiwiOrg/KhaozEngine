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
