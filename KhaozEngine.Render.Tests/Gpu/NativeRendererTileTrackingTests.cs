using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Terrain;
using KhaozEngine.Tests.Render3D;
using KhaozEngine.Tests.TileWorld;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererTileTrackingTests
{
    [NativeRendererCandidateTheory]
    [InlineData(80, 56)]
    public void ALoadedAndEditedWorldDrawsWithoutStartingTileTracking(int width, int height)
    {
        using var folder = new TempDir();
        var authored = TileRenderTestData.RiverWorld();
        const int densitySize = TileRegion.Size + 1;
        authored.SetFoliageLayer(new TileFoliageLayer("meadow", 0, 0f, -TileRegion.Size, 1f, densitySize, densitySize,
            Enumerable.Repeat((byte)255, densitySize * densitySize).ToArray(), 19, 2f, .8f, 1.1f, -.04f,
            [new TileFoliageArchetype("bush", 1f)], [TileRenderTestData.Grass], true, true, 1f, .5f));
        TileWorldFile.Save(authored, folder.Path);
        var world = TileWorldFile.Load(folder.Path);
        Assert.Null(world.TileTracking);

        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        using var color = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            (uint)width, (uint)height, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = device.Factory.CreateFramebuffer(null, color);
        using var commands = device.Factory.CreateCommandList();
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        var focus = new Vector3(30f, 0f, -24f);
        scene.Camera.Frame(focus, focus + new Vector3(8f, 13f, 9f));
        scene.Post.RenderScale = RenderScale.MatchViewport;
        scene.Post.Background = BackgroundMode.Solid;
        scene.Post.Quality.Shadows.Mode = ShadowMode.Off;

        var options = new TileWorldViewOptions
        {
            GroundCover = new GroundCoverRenderOptions
            {
                UseGpuBatches = true,
                FadeMode = GroundCoverFadeMode.HeightScale,
            },
        };
        using var view = new TileWorldView(new Scene3DTileWorldScene(scene), world, TileRenderTestData.Catalogs,
            new GreyboxMeshResolver(world.TileSize, world.PlaneHeight), options);
        view.LoadRegion(TileRenderTestData.Region);
        view.Flush(int.MaxValue);
        byte[] before = Capture();
        Assert.Null(world.TileTracking);

        const int rim = TileRenderTestData.RiverMinX;
        world.SetCornerHeightCm(rim, 24, 0, 200);
        view.MarkDirty(new TileRect(rim, 24, 1, 1), 0);
        view.Flush(int.MaxValue);
        Assert.NotEqual(before, Capture());

        Assert.Equal(RendererKind.Native, scene.LastFrameRenderer);
        Assert.True(scene.LastFoliageStats.SubmittedPatches > 0);
        Assert.True(scene.LastFrameStats.Triangles > 0);
        var packet = scene.LastNativeFramePacket;
        var block = NativeFrameSettingsTests.Block(packet, khaoz_render_block_kind.KHAOZ_RENDER_BLOCK_REQUIRED_FEATURES);
        var features = MemoryMarshal.Read<khaoz_render_required_features>(packet.Slice((int)block.offset, (int)block.size)).bits;
        foreach (var feature in new[] { NativeRendererFeature.TileGround, NativeRendererFeature.Water, NativeRendererFeature.Foliage })
            Assert.True((features & (1ul << ((int)feature - 1))) != 0, feature.ToString());
        Assert.Null(world.TileTracking);
        CheckValidation(device);

        byte[] Capture()
        {
            scene.Begin();
            view.Draw(focus);
            scene.PrepareFrame(width, height);
            using (GpuRecording.Open(device, commands, nameof(ALoadedAndEditedWorldDrawsWithoutStartingTileTracking)))
                scene.RenderInternal(commands, width, height, target);
            device.Submit(commands);
            return GpuReadback.ToRgba(device, color, width, height);
        }
    }
}
