using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;
using Xunit;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeRendererGroundTests
{
    // Nothing moves, so after the first frames only a changed rule draws a shadow map again.
    [NativeRendererCandidateTheory]
    [InlineData("never", "both")]
    [InlineData("always", "both")]
    [InlineData("changing", "key light")]
    [InlineData("changing", "lamp")]
    public void TerrainCastsOnlyWhileTheSceneLetsIt(string setting, string lights)
    {
        const int frames = 9, warm = 2;
        bool Casts(int frame) => setting == "always" || (setting == "changing" && frame is >= 3 and < 6);
        bool keyed = lights != "lamp", lamp = lights != "key light";
        var settings = Shadows(256);
        if (!keyed) settings.Mode = ShadowMode.Off;
        var shots = new List<byte[]>();
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        int observed = 0;
        PairedRendererParity.Run(device, $"terrain_{setting}_{lights.Replace(' ', '_')}", 192, 128, scene =>
        {
            var draw = Blocks(scene, lamp);
            return frame =>
            {
                scene.TerrainCastsShadows = Casts(frame);
                draw();
            };
        }, output, compareGolden: false, frames: frames, compareEveryFrame: true, compareCascadeUploads: keyed, shadows: settings,
            captureComparison: shots.Add, compareBeforePixels: (managed, native, trace) =>
            {
                int frame = observed++;
                // The floor and the tile ground cast in every frame.
                Assert.Equal(!keyed ? 0 : Casts(frame) ? 3 : 2, native.ShadowCasterCandidateCount);
                PairedPointShadowUploads.Compare(managed, native, trace, compareAtlas: lamp && frame > 0);
                if (frame < warm) return;
                bool changed = Casts(frame) != Casts(frame - 1);
                var drawn = native.LastShadowPassDiagnostics;
                Assert.Equal((keyed && changed, keyed && changed), (drawn.Rendered, drawn.CasterDataChanged));
                Assert.Equal(lamp ? 1 : 0, native.PointShadowedLights);
                Assert.Equal(lamp && changed ? 1 : 0, drawn.PointStaticRebuilds);
            });
        Assert.Equal(frames, observed);
        for (int frame = warm + 1; frame < frames; frame++)
            Assert.Equal(Casts(frame) == Casts(warm), shots[frame].AsSpan().SequenceEqual(shots[warm]));
        CheckValidation(device);
    }

    static Action Blocks(Scene3D scene, bool lamp)
    {
        var post = scene.Post;
        post.UseSmoothPreset();
        post.RenderScale = RenderScale.MatchViewport;
        post.Background = BackgroundMode.Solid;
        post.Quality.AntiAliasing = AntiAliasing.Off;
        post.LightDirection = new Vector3(-.5f, -.8f, -.35f);
        scene.Camera.Frame(new Vector3(0f, .5f, 0f), new Vector3(6f, 1.5f, 5f));
        var floor = scene.LoadMesh(MeshPrimitives.Tile(16f, .1f));
        var terrain = scene.LoadMesh(Block(1f), SplatSamples.LoadSet(scene));
        var tiles = scene.LoadMesh(Block(.8f), TileGroundSamples.LoadPlainSet(scene, Color.White, .2f));
        return () =>
        {
            if (lamp) scene.AddLight(new Vector3(.3f, 2.6f, 1.4f), new Color(1f, .8f, .5f), 8f, 2f, LightShadow.Static(1));
            scene.Draw(terrain, Matrix4x4.CreateTranslation(-1f, .5f, .2f));
            scene.Draw(floor, Matrix4x4.CreateTranslation(0f, -.05f, 0f), new Color(.5f, .5f, .45f));
            scene.Draw(tiles, Matrix4x4.CreateTranslation(1.3f, .4f, -.4f));
        };
    }

    // The first layer alone, as splat weights and as tile corners.
    static GltfMesh Block(float side)
    {
        var box = MeshPrimitives.Box(side);
        return new GltfMesh([.. box.Vertices.Select(vertex => new ModelVertex(vertex.Position, vertex.Normal, Vector4.UnitX,
            Vector2.Zero, Vector4.UnitZ))], box.Indices32);
    }
}
