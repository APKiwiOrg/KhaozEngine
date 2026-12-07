using System;
using System.IO;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.MapDoc;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [NativeFact]
    public void VulkanSceneMirrorsSupportedAssetsAndKeepsGapLoads()
    {
        using var device = KhaozEngineVulkan.CreateCandidate().CreateHeadless().Device;
        AssertAssetMirroring(device);
    }

    [MetalCandidateFact]
    public void MetalSceneMirrorsSupportedAssetsAndKeepsGapLoads()
    {
        using var device = new CppMetalProvider().CreateHeadless().Device;
        AssertAssetMirroring(device);
    }

    static unsafe void AssertAssetMirroring(IGpuDevice device)
    {
        using var texture = MakeTarget(device);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var commands = device.Factory.CreateCommandList();
        using var managed = new Scene3D(device, target.Outputs, renderer: RendererKind.Managed);
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        var box = MeshPrimitives.Box();
        byte[] pixels = [255, 255, 255, 255];

        Assert.Equal(NativeResourceGap.ManagedRenderer, managed.NativeResource(managed.LoadMesh(box)).Gap);
        Assert.Equal(0ul, managed.NativeTextureToken(managed.LoadTexture(pixels, 1, 1)));

        var untextured = scene.LoadMesh(box);
        var albedo = scene.GetOrLoadTexture("asset-test", () => scene.LoadTexture(pixels, 1, 1, TextureMipPolicy.None));
        var textured = scene.GetOrLoadMesh("asset-test", () => scene.LoadMesh(box, albedo));
        ulong textureToken = scene.NativeTextureToken(albedo);
        Assert.NotEqual(0ul, textureToken);
        Assert.NotEqual(0ul, scene.NativeResource(untextured).Token);
        ulong meshToken = scene.NativeResource(textured).Token;
        Assert.NotEqual(0ul, meshToken);
        Assert.NotEqual(meshToken, scene.NativeResource(untextured).Token);

        string png = Path.Combine(AppContext.BaseDirectory, "Fixtures", "image-decode", "rgba8-interlace0.png");
        Assert.NotEqual(0ul, scene.NativeTextureToken(scene.LoadTexture(png)));

        var atlas = scene.LoadTexture(pixels, 1, 1, TextureMipPolicy.AtlasGrid(1, 1));
        Assert.Equal(NativeResourceGap.Texture, scene.NativeResource(scene.LoadMesh(box, atlas)).Gap);
        Assert.Equal(NativeResourceGap.SurfaceMaps,
            scene.NativeResource(scene.LoadMesh(box, new Scene3D.SurfaceMaps(albedo))).Gap);
        var maps = new GltfMaterialMaps(new DecodedImage(pixels, 1, 1), null, null);
        Assert.Equal(NativeResourceGap.GltfMaterialMaps, scene.NativeResource(scene.LoadMesh(box, maps)).Gap);
        var prop = Assert.Single(scene.LoadPropMeshes([new(box, maps)]));
        Assert.Equal(NativeResourceGap.Prop, scene.NativeResource(prop).Gap);
        byte[] splatPixels = [.. pixels, .. pixels, .. pixels, .. pixels];
        var splat = scene.LoadSplatMaterial(2, 2, Enumerable.Repeat(
            new SplatLayerImage { AlbedoRgba = splatPixels, NormalRgba = splatPixels }, SplatMaterialConfig.LayerCount).ToList());
        Assert.Equal(NativeResourceGap.Splat, scene.NativeResource(scene.LoadMesh(box, splat)).Gap);
        var skin = SkinnedMeshBuilder.BuildTube(.5f, 4f, 6, 6, 4, Axis.Z);
        Assert.Equal(NativeResourceGap.Skinned, scene.NativeResource(scene.LoadSkinnedMesh(skin)).Gap);
        var tile = scene.LoadTileGroundMaterial(1, 1, [new TileGroundLayerImage { AlbedoRgba = pixels }]);
        Assert.Equal(NativeResourceGap.TileGround, scene.NativeResource(scene.LoadMesh(box, tile)).Gap);

        var uploadData = new SceneUploadData(box, null, null, default);
        using (var upload = scene.PrepareResourceUpload(uploadData, new NativeUploadReservation(scene.MeasureResourceUpload(uploadData))))
        {
            upload.Advance(long.MaxValue);
            device.WaitForIdle();
            var published = upload.Publish();
            Assert.Equal(NativeResourceGap.ProgressiveUpload, scene.NativeResource(scene.ResourceMesh(published)).Gap);
            scene.ReleaseResource(published);
        }

        scene.Post.Quality.MaterialAnisotropy = 1;
        scene.Begin();
        Assert.Equal(meshToken, scene.NativeResource(textured).Token);
        scene.PrepareFrame(Width, Height);
        ulong renderer;
        using (GpuRecording.Open(device, commands, nameof(AssertAssetMirroring)))
            renderer = Assert.Throws<NativeRendererException>(() => scene.RenderInternal(commands, Width, Height, target))
                .RendererToken;

        using (var submission = new GpuFrameSubmission(device))
        {
            submission.Begin();
            scene.BeginFrame(submission);
            using (GpuRecording.Open(device, commands, nameof(AssertAssetMirroring)))
                commands.SetFramebuffer(target);
            submission.Submit(commands);

            Assert.True(scene.UnloadSharedTexture("asset-test"));
            Assert.Equal(NativeResourceGap.Texture, scene.NativeResource(textured).Gap);
            Assert.True(scene.UnloadSharedMesh("asset-test"));
            Assert.Equal(NativeResourceGap.StaleMesh, scene.NativeResource(textured).Gap);
            var replacement = scene.LoadMesh(box);
            Assert.Equal(textured.Index, replacement.Index);
            Assert.NotEqual(textured.Generation, replacement.Generation);
            ulong replacementToken = scene.NativeResource(replacement).Token;
            Assert.NotEqual(0ul, replacementToken);
            Assert.NotEqual(meshToken, replacementToken);

            submission.Begin();
            scene.BeginFrame(submission);
            AssertTextureLive(renderer, textureToken);
            using (GpuRecording.Open(device, commands, nameof(AssertAssetMirroring)))
                commands.SetFramebuffer(target);
            submission.Submit(commands);
        }

        khaoz_render_refusal refusal;
        int status = KhaozNative.khaoz_assets_release(renderer, meshToken, &refusal);
        Assert.Equal((int)khaoz_status_code.KHAOZ_ERROR_STALE_HANDLE, status);
        Assert.Equal(meshToken, refusal.actual);
        status = KhaozNative.khaoz_assets_release(renderer, textureToken, &refusal);
        Assert.Equal((int)khaoz_status_code.KHAOZ_ERROR_STALE_HANDLE, status);
        Assert.Equal(textureToken, refusal.actual);
    }

    static unsafe void AssertTextureLive(ulong renderer, ulong texture)
    {
        var desc = new khaoz_assets_material_desc
        {
            size = (uint)sizeof(khaoz_assets_material_desc),
            version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
            albedo = texture,
        };
        ulong probe;
        Assert.Equal(0, KhaozNative.khaoz_assets_material_create(renderer, &desc, &probe, null));
        Assert.Equal(0, KhaozNative.khaoz_assets_release(renderer, probe, null));
    }
}
