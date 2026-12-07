using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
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
        var renderer = Assert.IsType<NativeRendererHandle>(scene.NativeRendererForTests);
        var box = MeshPrimitives.Box();
        byte[] pixels = [255, 255, 255, 255];

        Assert.Null(managed.NativeRendererForTests);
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
        AssertRefusedUnloadKeepsKeys(scene, renderer, textured, meshToken, box);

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
            Assert.NotEqual(0ul, CreatePacketKeyProbe(renderer, textured, box));
            var replacement = scene.LoadMesh(box);
            Assert.Equal(textured.Index, replacement.Index);
            Assert.NotEqual(textured.Generation, replacement.Generation);
            ulong replacementToken = scene.NativeResource(replacement).Token;
            Assert.NotEqual(0ul, replacementToken);
            Assert.NotEqual(meshToken, replacementToken);

            submission.Begin();
            scene.BeginFrame(submission);
            AssertTextureLive(renderer.Token, textureToken);
            using (GpuRecording.Open(device, commands, nameof(AssertAssetMirroring)))
                commands.SetFramebuffer(target);
            submission.Submit(commands);
        }

        AssertStaleRelease(renderer, meshToken, NativeRendererAssetKind.Mesh);
        AssertStaleRelease(renderer, textureToken, NativeRendererAssetKind.Texture);
    }

    static void AssertRefusedUnloadKeepsKeys(Scene3D scene, NativeRendererHandle renderer, MeshHandle mesh,
        ulong meshToken, GltfMesh box)
    {
        Exception? failure = null;
        var thread = new Thread(() => failure = Record.Exception(() => scene.UnloadSharedMesh("asset-test")));
        thread.Start();
        thread.Join();

        var refusal = Assert.IsType<NativeRendererException>(failure);
        Assert.Equal(NativeRendererRefusal.WrongThread, refusal.Reason);
        Assert.Equal(renderer.Token, refusal.RendererToken);
        Assert.Equal(meshToken, scene.NativeResource(mesh).Token);
        Assert.Equal(mesh, scene.GetOrLoadMesh("asset-test", () => throw new InvalidOperationException()));

        var duplicate = Assert.Throws<NativeRendererException>(() => CreatePacketKeyProbe(renderer, mesh, box));
        Assert.Equal(NativeRendererRefusal.AssetDuplicateCallerKey, duplicate.Reason);
        Assert.Equal(PacketKey(mesh), duplicate.Actual);
    }

    static ulong PacketKey(MeshHandle mesh) => ((ulong)(uint)mesh.Generation << 32) | (uint)mesh.Index;

    static ulong CreatePacketKeyProbe(NativeRendererHandle renderer, MeshHandle mesh, GltfMesh box)
    {
        ulong material = renderer.CreateMaterial(0, 0);
        try
        {
            var normals = OutlineNormalBuilder.Build(box.Vertices, box.Indices32);
            return renderer.CreateMesh(PacketKey(mesh), material, box.Vertices, normals, box.IndexFormat,
                MemoryMarshal.AsBytes(box.Indices.AsSpan()));
        }
        catch
        {
            renderer.ReleaseAsset(material);
            throw;
        }
    }

    static void AssertStaleRelease(NativeRendererHandle renderer, ulong asset, NativeRendererAssetKind kind)
    {
        var refusal = Assert.Throws<NativeRendererException>(() => renderer.ReleaseAsset(asset));
        Assert.Equal(NativeRendererRefusal.AssetTokenStale, refusal.Reason);
        Assert.Equal(renderer.Token, refusal.RendererToken);
        Assert.Equal(kind, refusal.AssetKind);
        Assert.Equal(0ul, refusal.Expected);
        Assert.Equal(asset, refusal.Actual);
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
