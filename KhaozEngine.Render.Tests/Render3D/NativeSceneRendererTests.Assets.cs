using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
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
        using var device = new CppVulkanProvider().CreateHeadless().Device;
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
        var renderer = scene.NativeRendererTokenForTests;
        Assert.IsNotAssignableFrom<IDisposable>(renderer);
        Assert.NotEqual(0ul, renderer);
        var box = MeshPrimitives.Box();
        byte[] pixels = [255, 255, 255, 255];

        Assert.Equal(0ul, managed.NativeRendererTokenForTests);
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
        Assert.NotEqual(0ul, scene.NativeTextureToken(atlas));
        Assert.NotEqual(0ul, scene.NativeResource(scene.LoadMesh(box, atlas)).Token);
        var surface = scene.LoadMesh(box, new Scene3D.SurfaceMaps(default, normal: albedo));
        Assert.NotEqual(0ul, scene.NativeResource(surface).Token);
        Assert.NotEqual(0ul,
            scene.NativeResource(scene.LoadMesh(box, new Scene3D.SurfaceMaps(default, roughness: atlas))).Token);
        var maps = new GltfMaterialMaps(new DecodedImage(pixels, 1, 1), null, null);
        Assert.NotEqual(0ul, scene.NativeResource(scene.LoadMesh(box, maps)).Token);
        var prop = scene.LoadProp([new(box, maps), new(MeshPrimitives.Tile(), default)]);
        Assert.All(prop.Parts, part => Assert.NotEqual(0ul, scene.NativeResource(part).Token));
        scene.UnloadProp(prop);
        Assert.All(prop.Parts, part => Assert.Equal(NativeResourceGap.StaleMesh, scene.NativeResource(part).Gap));
        byte[] splatPixels = [.. pixels, .. pixels, .. pixels, .. pixels];
        var splat = scene.LoadSplatMaterial(2, 2, Enumerable.Repeat(
            new SplatLayerImage { AlbedoRgba = splatPixels, NormalRgba = splatPixels }, SplatMaterialConfig.LayerCount).ToList());
        var chunk = scene.LoadMesh(box, splat);
        Assert.NotEqual(0ul, scene.NativeResource(chunk).Token);
        scene.UnloadSplatMaterial(splat);
        Assert.NotEqual(0ul, scene.NativeResource(chunk).Token);
        Assert.NotEqual(0ul, scene.NativeResource(scene.LoadMesh(box, splat)).Token);
        var skin = SkinnedMeshBuilder.BuildTube(.5f, 4f, 6, 6, 4, Axis.Z);
        Assert.NotEqual(0ul, scene.NativeResource(scene.LoadSkinnedMesh(skin)).Token);
        var tile = scene.LoadTileGroundMaterial(1, 1, [new TileGroundLayerImage { AlbedoRgba = pixels }]);
        var ground = scene.LoadMesh(box, tile);
        Assert.NotEqual(0ul, scene.NativeResource(ground).Token);
        scene.UnloadTileGroundMaterial(tile);
        Assert.NotEqual(0ul, scene.NativeResource(ground).Token);
        Assert.NotEqual(0ul, scene.NativeResource(scene.LoadMesh(box, tile)).Token);

        Assert.NotEqual(0ul, scene.NativeResource(LoadStagedGround(scene, pixels)).Token);

        FoliageBatch[] plants = [.. Enumerable.Range(0, 2).Select(_ => scene.CreateFoliageBatch([new FoliageInstance(untextured, Matrix4x4.Identity, .5f)]))];
        ulong[] plantTokens;
        scene.Post.Quality.MaterialAnisotropy = 1;
        scene.Begin();
        Assert.Equal(meshToken, scene.NativeResource(textured).Token);
        AssertRefusedUnloadKeepsKeys(scene, renderer, device.Backend, textured, meshToken, albedo, textureToken, box);

        using (var submission = new GpuFrameSubmission(device))
        {
            scene.Post.Starfield = false;
            submission.Begin();
            scene.BeginFrame(submission);
            scene.Draw(textured, Matrix4x4.Identity);
            foreach (var batch in plants) Assert.Equal(1, scene.DrawFoliage(batch, Vector3.Zero, new FoliageRenderSettings()));
            scene.PrepareFrame(Width, Height);
            plantTokens = [.. plants.Select(batch => batch.NativeToken)];
            plants[1].Dispose();
            // The key of the drawn mesh moves to another one after the frame was prepared, so nothing draws under it.
            Assert.Equal(0, KhaozNative.khaoz_assets_mesh_unpublish(renderer, meshToken, null));
            ulong successor = CreatePacketKeyProbe(renderer, device.Backend, textured, box);
            using (GpuRecording.Open(device, commands, nameof(AssertAssetMirroring)))
            {
                Assert.True(scene.TryRecordNativeFrame(commands, Width, Height, target, out var frame));
                Assert.Equal(3u, frame.RecordResults.recorded_draw_count);
            }
            Assert.Equal(0, KhaozNative.khaoz_assets_release(renderer, successor, null));

            plants[0].Dispose();
            foreach (ulong token in plantTokens) Assert.Equal(0, KhaozNative.khaoz_assets_foliage_batch_unpublish(renderer, token, null));
            Assert.True(scene.UnloadSharedTexture("asset-test"));
            Assert.Equal(NativeResourceGap.Texture, scene.NativeResource(textured).Gap);
            Assert.Equal(NativeResourceGap.Texture, scene.NativeResource(surface).Gap);
            scene.UnloadMesh(surface);
            Assert.True(scene.UnloadSharedMesh("asset-test"));
            Assert.Equal(NativeResourceGap.StaleMesh, scene.NativeResource(textured).Gap);
            Assert.Equal(0, KhaozNative.khaoz_assets_mesh_unpublish(renderer, meshToken, null));
            submission.Submit(commands);
            Assert.NotEqual(0ul, CreatePacketKeyProbe(renderer, device.Backend, textured, box));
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

        AssertStaleRelease(renderer, device.Backend, meshToken, NativeRendererAssetKind.Mesh);
        AssertStaleRelease(renderer, device.Backend, textureToken, NativeRendererAssetKind.Texture);
        foreach (ulong token in plantTokens) AssertStaleRelease(renderer, device.Backend, token, NativeRendererAssetKind.FoliageBatch);
    }

    static void AssertRefusedUnloadKeepsKeys(Scene3D scene, ulong renderer, GpuBackendKind backend,
        MeshHandle mesh, ulong meshToken, Scene3D.TextureHandle texture, ulong textureToken, GltfMesh box)
    {
        AssertRefusal(() => scene.UnloadSharedMesh("asset-test"));
        AssertRefusal(() => scene.UnloadSharedTexture("asset-test"));
        Assert.Equal(meshToken, scene.NativeResource(mesh).Token);
        Assert.Equal(mesh, scene.GetOrLoadMesh("asset-test", () => throw new InvalidOperationException()));
        Assert.Equal(textureToken, scene.NativeTextureToken(texture));
        Assert.Equal(texture, scene.GetOrLoadTexture("asset-test", () => throw new InvalidOperationException()));

        void AssertRefusal(Func<bool> unload)
        {
            Exception? failure = null;
            var thread = new Thread(() => failure = Record.Exception(() => { unload(); }));
            thread.Start();
            thread.Join();

            var refusal = Assert.IsType<NativeRendererException>(failure);
            Assert.Equal(NativeRendererRefusal.WrongThread, refusal.Reason);
            Assert.Equal(renderer, refusal.RendererToken);
        }

        var duplicate = Assert.Throws<NativeRendererException>(() => CreatePacketKeyProbe(renderer, backend, mesh, box));
        Assert.Equal(NativeRendererRefusal.AssetDuplicateCallerKey, duplicate.Reason);
        Assert.Equal(PacketKey(mesh), duplicate.Actual);
    }

    static ulong PacketKey(MeshHandle mesh) => ((ulong)(uint)mesh.Generation << 32) | (uint)mesh.Index;

    static unsafe ulong CreatePacketKeyProbe(ulong renderer, GpuBackendKind backend, MeshHandle mesh, GltfMesh box)
    {
        var normals = OutlineNormalBuilder.Build(box.Vertices, box.Indices32);
        var indices16 = box.Indices;
        ulong material = CreateMaterialProbe(renderer, 0);
        fixed (ModelVertex* vertices = box.Vertices)
        fixed (Vector3* outline = normals)
        fixed (ushort* indices = indices16)
        {
            var desc = new khaoz_assets_mesh_desc
            {
                size = (uint)sizeof(khaoz_assets_mesh_desc),
                version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                material = material,
                caller_key = PacketKey(mesh),
                vertices = vertices,
                vertex_count = (uint)box.Vertices.Length,
                vertex_stride = (uint)sizeof(ModelVertex),
                vertex_bytes = (uint)(box.Vertices.Length * sizeof(ModelVertex)),
                outline_normals = outline,
                outline_stride = (uint)sizeof(Vector3),
                outline_bytes = (uint)(normals.Length * sizeof(Vector3)),
                indices = indices,
                index_count = (uint)indices16.Length,
                index_bytes = (uint)(indices16.Length * sizeof(ushort)),
                index_format = (uint)GpuIndexFormat.UInt16,
            };
            ulong probe;
            khaoz_render_refusal refusal;
            int status = KhaozNative.khaoz_assets_mesh_create(renderer, &desc, &probe, &refusal);
            if (status != 0)
            {
                Assert.Equal(0, KhaozNative.khaoz_assets_release(renderer, material, null));
                new NativeRenderFailure(status, refusal, backend).ThrowIfFailed();
            }
            return probe;
        }
    }

    static MeshHandle LoadStagedGround(Scene3D scene, byte[] texel)
    {
        var data = new SceneUploadData(MeshPrimitives.Tile(), null, null, default,
            new SceneGroundMaterialData(1, 1, [new TileGroundLayerImage { AlbedoRgba = texel }]));
        using var upload = scene.PrepareResourceUpload(data, new NativeUploadReservation(scene.MeasureResourceUpload(data)));
        upload.Advance(long.MaxValue);
        scene.CompleteResourceUploads();
        return scene.ResourceMesh(upload.Publish());
    }

    static unsafe void AssertStaleRelease(ulong renderer, GpuBackendKind backend, ulong asset, NativeRendererAssetKind kind)
    {
        khaoz_render_refusal details;
        int status = KhaozNative.khaoz_assets_release(renderer, asset, &details);
        Assert.Equal((int)khaoz_status_code.KHAOZ_ERROR_STALE_HANDLE, status);
        var refusal = new NativeRenderFailure(status, details, backend).ToException();
        Assert.Equal(NativeRendererRefusal.AssetTokenStale, refusal.Reason);
        Assert.Equal(renderer, refusal.RendererToken);
        Assert.Equal(kind, refusal.AssetKind);
        Assert.Equal(0ul, refusal.Expected);
        Assert.Equal(asset, refusal.Actual);
    }

    static unsafe void AssertTextureLive(ulong renderer, ulong texture)
    {
        ulong probe = CreateMaterialProbe(renderer, texture);
        Assert.Equal(0, KhaozNative.khaoz_assets_release(renderer, probe, null));
    }

    static unsafe ulong CreateMaterialProbe(ulong renderer, ulong texture)
    {
        var desc = new khaoz_assets_material_desc
        {
            size = (uint)sizeof(khaoz_assets_material_desc),
            version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
            albedo = texture,
        };
        ulong probe;
        Assert.Equal(0, KhaozNative.khaoz_assets_material_create(renderer, &desc, &probe, null));
        return probe;
    }
}
