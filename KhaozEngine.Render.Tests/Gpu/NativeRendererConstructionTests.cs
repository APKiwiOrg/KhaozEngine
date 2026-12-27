using System;
using System.IO;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.MapDoc;
using Xunit;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererConstructionTests
{
    [NativeRendererCandidateTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void NativeConstructionCreatesOnlyHostResources(bool preview)
    {
        using var gpu = OpenCandidate();
        using var device = new SceneGpuCreationRecorder(gpu.GpuDevice);
        if (preview)
        {
            string? previous = Environment.GetEnvironmentVariable("KE_RENDERER");
            Environment.SetEnvironmentVariable("KE_RENDERER", "native");
            try
            {
                using var panel = new Render3DPreview(device, 24, 16);
                Assert.NotEqual(0ul, panel.Scene.NativeRendererTokenForTests);
                string[] hostResources = ["Command list", "Texture R8G8B8A8UNorm 24x16 1 mips 1 layers", "Framebuffer"];
                Assert.Equivalent(hostResources, device.TakeCreations(), strict: true);
            }
            finally { Environment.SetEnvironmentVariable("KE_RENDERER", previous); }
            return;
        }

        var target = new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm);
        using var scene = new Scene3D(device, target, renderer: RendererKind.Native);
        Assert.NotEqual(0ul, scene.NativeRendererTokenForTests);
        Assert.Empty(device.TakeCreations());

        CheckValidation(gpu.GpuDevice);
    }

    [NativeRendererCandidateTheory]
    [InlineData("texture", "Scene3D.LoadTexture")]
    [InlineData("splat", "Scene3D.LoadSplatMaterial")]
    [InlineData("tile", "Scene3D.LoadTileGroundMaterial")]
    public void AColdMippedLoadRefusesBeforeCreatingAnythingAndCanRetry(string kind, string attempted)
    {
        using var gpu = OpenCandidate();
        using var device = new SceneGpuCreationRecorder(gpu.GpuDevice);
        using var commands = device.Factory.CreateCommandList();
        using var scene = new Scene3D(device, new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm),
            renderer: RendererKind.Native);
        Assert.Equal(["Command list"], device.TakeCreations());
        const string host = "host frame";
        using (GpuRecording.Open(device, commands, host))
        {
            var refusal = Assert.Throws<GpuNestedRecordingException>(Load);
            Assert.Equal((GpuNestedRecordingRefusal.RecordingAlreadyOpen, host, attempted),
                (refusal.Reason, refusal.Owner, refusal.Attempted));
            Assert.Empty(device.TakeCreations());
            var single = scene.LoadTexture([255, 255, 255, 255], 1, 1);
            Assert.NotEqual(0ul, scene.NativeTextureToken(single));
            Assert.True(scene.LoadTileGroundMaterial(1, 1, [new() { AlbedoRgba = [255, 255, 255, 255] }]).IsValid);
        }
        Load();
        Assert.Empty(device.TakeCreations());
        CheckValidation(gpu.GpuDevice);

        void Load()
        {
            if (kind == "splat") Assert.True(SplatSamples.LoadSet(scene).IsValid);
            else if (kind == "tile") Assert.True(TileGroundSamples.LoadReliefSet(scene).IsValid);
            else Assert.True(scene.LoadTexture(new byte[16], 2, 2).IsValid);
        }
    }

    [NativeRendererCandidateTheory]
    [InlineData(48)]
    public void NativeSceneLoadsDrawsAndUnloadsWithOnlyRetirementObjects(int extent)
    {
        using var gpu = OpenCandidate();
        using var device = new SceneGpuCreationRecorder(gpu.GpuDevice);
        using var color = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            (uint)extent, (uint)extent, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = device.Factory.CreateFramebuffer(null, color);
        using var commands = device.Factory.CreateCommandList();
        device.TakeCreations();

        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        var image = scene.LoadTexture(new byte[16], 2, 2);
        string png = Path.Combine(AppContext.BaseDirectory, "Fixtures", "image-decode", "rgba8-interlace0.png");
        var decoded = scene.LoadTexture(png);
        var maps = scene.LoadSurfaceMaps(UploadStage.Maps);
        var raw = MeshPrimitives.Box();
        MeshHandle[] rigid = [scene.LoadMesh(raw), scene.LoadMesh(raw, decoded), scene.LoadMesh(raw, maps),
            scene.LoadMesh(raw, UploadStage.Maps)];
        var prop = scene.LoadProp(PropStage.Parts());
        var parts = scene.LoadPropMeshes(PropStage.Parts());
        var tube = SkinnedMeshBuilder.BuildTube(.3f, 1.7f, 8, 8, 4, Axis.Y);
        SkinnedMeshHandle[] skins = [scene.LoadSkinnedMesh(tube), scene.LoadSkinnedMesh(tube, image),
            scene.LoadSkinnedMesh(tube, maps), scene.LoadSkinnedMesh(tube, UploadStage.Maps)];
        var view = scene.CreateSkinnedMeshView(skins[1], tube.Indices32.AsSpan(0, 6));
        var displaced = scene.CreateSkinnedMeshView(skins[1], tube.Indices32.AsSpan(0, 6),
            tube.Vertices.Select(vertex => vertex.Position * 1.1f).ToArray());

        var splat = SplatSamples.LoadSet(scene);
        var tile = TileGroundSamples.LoadReliefSet(scene);
        var splatMesh = scene.LoadMesh(SplatSamples.Chunk(.5f), splat);
        var tileMesh = scene.LoadMesh(TileGroundSamples.HexPatch(), tile);
        var domain = WaterSurfaceDomain.Encode(BoundedWaterMeshes.Star(6));
        var water = scene.LoadWaterMesh(BoundedWaterMeshes.Flat(3f, 6, 0f), domain);
        var otherWater = scene.LoadMesh(BoundedWaterMeshes.Flat(3f, 6, 0f));
        scene.LoadWaterDomain(otherWater, domain);
        using var plants = scene.CreateFoliageBatch([new(rigid[0], Matrix4x4.Identity, .1f)]);
        var data = UploadStage.ModelData;
        var reservation = new NativeUploadReservation(scene.MeasureResourceUpload(data));
        using var upload = scene.PrepareResourceUpload(data, reservation);
        upload.Advance(long.MaxValue);
        device.WaitForIdle();
        var resource = upload.Publish();

        scene.Post.UseSmoothPreset();
        scene.Post.RenderScale = RenderScale.MatchViewport;
        scene.Camera.Frame(Vector3.Zero, new Vector3(3, 2, 2));
        scene.FrustumCulling = false;
        scene.Begin();
        foreach (var mesh in rigid.Concat(parts).Concat([tileMesh, splatMesh, scene.ResourceMesh(resource)]))
            scene.Draw(mesh, Matrix4x4.Identity);
        scene.Draw(prop, Matrix4x4.Identity);
        foreach (var mesh in skins.Concat([view, displaced]))
            scene.DrawSkinned(mesh, tube.RestPose, Matrix4x4.Identity, Color.White);
        scene.DrawWater(new WaterSurfaceMesh(water, default, Matrix4x4.Identity, new WaterLook()));
        scene.DrawWater(new WaterSurfaceMesh(otherWater, default, Matrix4x4.CreateTranslation(0, .1f, 0), new WaterLook()));
        Assert.NotEqual(0, scene.DrawFoliage(plants, Vector3.Zero, new FoliageRenderSettings { DrawRadius = 30f }));
        scene.PrepareFrame(extent, extent);
        using (GpuRecording.Open(device, commands, nameof(NativeSceneLoadsDrawsAndUnloadsWithOnlyRetirementObjects)))
            scene.RenderInternal(commands, extent, extent, target);
        device.Submit(commands);
        Assert.Equal(RendererKind.Native, scene.LastFrameRenderer);
        Assert.Empty(device.TakeCreations());

        plants.Dispose();
        scene.ReleaseResource(resource);
        scene.UnloadSkinnedMesh(view);
        scene.UnloadSkinnedMesh(displaced);
        foreach (var skin in skins) scene.UnloadSkinnedMesh(skin);
        foreach (var mesh in rigid.Concat(parts).Concat([tileMesh, splatMesh, water, otherWater])) scene.UnloadMesh(mesh);
        scene.UnloadProp(prop);
        scene.UnloadSplatMaterial(splat);
        scene.UnloadTileGroundMaterial(tile);
        scene.UnloadSurfaceMaps(maps);
        scene.UnloadTexture(image);
        scene.UnloadTexture(decoded);
        Assert.Empty(device.TakeCreations());
        scene.Begin();
        Assert.Equivalent(new[] { "Fence", "Command list" }, device.TakeCreations(), strict: true);
        scene.Dispose();
        Assert.Empty(device.TakeCreations());
        Assert.Equal(1, reservation.ReleaseCount);
        CheckValidation(gpu.GpuDevice);
    }
}
