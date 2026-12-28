using System;
using System.Numerics;
using System.Threading;
using KhaozEngine.Attachments.Render3D;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Attachments;
using KhaozEngine.Tests.MapDoc;
using KhaozEngine.Tests.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeResidencyFaultTests
{
    [NativeRendererFaultTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void BillboardSetLeavesWithTheSharedAlbedoReservation(bool cancelFirst)
    {
        using var faulty = new FaultyDevice();
        using (var uploads = new Uploads(faulty, RendererKind.Native))
        using (var commands = faulty.Device.Factory.CreateCommandList())
        using (var fence = faulty.Device.Factory.CreateFence())
        {
            var scene = uploads.Scene;
            scene.Camera.Frame(Vector3.Zero, new Vector3(4f, 3f, 4f));
            var floor = scene.LoadMesh(MeshPrimitives.Tile(12f, .1f));
            uploads.Submit(commands, fence, DrawFloor);
            uploads.Settle();
            var idle = faulty.Live();

            var maps = new GltfMaterialMaps(UploadStage.Maps.Albedo, null, null);
            using var upload = uploads.Begin(new SceneUploadData(UploadStage.ModelMesh, maps, null, default));
            var shared = scene.LoadSurfaceMaps(maps);
            Assert.Equal(1, scene.ResidentMaterialTextureCount);
            using var drawn = faulty.Device.Factory.CreateFence();
            uploads.Submit(commands, drawn, () =>
            {
                DrawFloor();
                scene.DrawBillboard(shared.Albedo, Vector3.Zero, 1f, Color.White);
            });
            Assert.Equal(idle.Sets + 1, faulty.Live().Sets);

            if (cancelFirst) upload.Dispose();
            else scene.UnloadSurfaceMaps(shared);
            uploads.Settle();
            Assert.Equal(0, uploads.Reservation.ReleaseCount);
            if (cancelFirst) scene.UnloadSurfaceMaps(shared);
            else upload.Dispose();
            uploads.Settle();
            Assert.Equal((1, 1), (uploads.Reservation.ReleaseCount, uploads.Reservation.DisposeCount));
            var settled = faulty.Live();
            Assert.Equal((idle.Images, idle.Sets), (settled.Images, settled.Sets));

            void DrawFloor() => scene.Draw(floor, Matrix4x4.CreateTranslation(0f, -1f, 0f), Color.White);
        }
        NativeShadowAssetAbiTests.CheckValidation(faulty.Device);
    }

    [NativeRendererFaultTheory]
    [InlineData("advance", false)]
    [InlineData("dispose", false)]
    [InlineData("dispose", true)]
    [InlineData("prepare", false)]
    [InlineData("prepare", true)]
    [InlineData("describe", false)]
    [InlineData("release", false)]
    [InlineData("release", true)]
    public void RefusedUploadCallLeavesItsOwnerToRepeatIt(string call, bool closeScene)
    {
        using var faulty = new FaultyDevice();
        using var uploads = new Uploads(faulty, RendererKind.Native);
        var scene = uploads.Scene;
        faulty.ResetUploadBlocks();
        var idle = faulty.Live();
        var data = UploadStage.ModelData;
        var description = new SceneUploadDescription(UploadStage.ModelMesh, UploadStage.Maps, null, default);
        var reservation = new NativeUploadReservation(call == "describe"
            ? scene.MeasureResourceUpload(description) : scene.MeasureResourceUpload(data));
        bool preparing = call is "prepare" or "describe";
        SceneResourceUpload? upload = preparing ? null : scene.PrepareResourceUpload(data, reservation);
        SceneResourceHandle published = default;
        if (call == "release")
        {
            while (upload!.Advance(Step) > 0) { }
            faulty.Device.WaitForIdle();
            published = upload.Publish();
        }
        var staged = faulty.Live();
        long charged = reservation.ReservedBytes;
        if (preparing) Assert.Equal((0L, idle), (charged, staged));
        else Assert.True(staged.Images > idle.Images);

        RefusedOffTheOwnerThread(scene, () =>
        {
            if (call == "advance") upload!.Advance(long.MaxValue);
            else if (call == "dispose") upload!.Dispose();
            else if (call == "release") scene.ReleaseResource(published);
            else upload = call == "describe"
                ? scene.PrepareResourceUpload(description, reservation) : scene.PrepareResourceUpload(data, reservation);
        });
        Assert.Equal((0, 0, charged), (reservation.ReleaseCount, reservation.DisposeCount, reservation.ReservedBytes));
        Assert.Equal(staged, faulty.Live());

        if (preparing)
        {
            upload = call == "describe"
                ? scene.PrepareResourceUpload(description, reservation) : scene.PrepareResourceUpload(data, reservation);
            while (upload.Advance(Step) > 0) { }
            faulty.Device.WaitForIdle();
            published = upload.Publish();
        }
        if (closeScene) scene.Dispose();
        else
        {
            if (published.Value != 0) scene.ReleaseResource(published);
            else upload!.Dispose();
            uploads.Settle();
            faulty.ResetUploadBlocks();
            Assert.Equal(idle, faulty.Live());
        }
        upload!.Dispose();
        Assert.Equal((1, 1), (reservation.ReleaseCount, reservation.DisposeCount));
        NativeShadowAssetAbiTests.CheckValidation(faulty.Device);
    }

    // A resident map needs no native call to be referenced, so the refusal has to come before the first one.
    [NativeRendererFaultTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void SurfaceMapsRefusedOffTheOwnerThreadTakeNoReference(bool oneMapIsNew)
    {
        using var faulty = new FaultyDevice();
        using var uploads = new Uploads(faulty, RendererKind.Native);
        var scene = uploads.Scene;
        var resident = scene.LoadSurfaceMaps(new GltfMaterialMaps(UploadStage.Maps.Albedo, null, null));
        uploads.Settle();
        var live = faulty.Live();

        var asked = new GltfMaterialMaps(UploadStage.Maps.Albedo, oneMapIsNew ? UploadStage.Maps.Normal : null, null);
        RefusedOffTheOwnerThread(scene, () => scene.LoadSurfaceMaps(asked));
        Assert.Equal(1, scene.ResidentMaterialTextureCount);
        Assert.Equal(live, faulty.Live());

        scene.UnloadSurfaceMaps(resident);
        Assert.Equal(0, scene.ResidentMaterialTextureCount);
        NativeShadowAssetAbiTests.CheckValidation(faulty.Device);
    }

    // Each holder forgets or marks what it unloads, so the refusal has to come before that.
    [NativeRendererFaultTheory]
    [InlineData("shared")]
    [InlineData("limb")]
    [InlineData("lease")]
    [InlineData("skinned lease")]
    [InlineData("cache")]
    public void RefusedUnloadLeavesItsHolderToRepeatIt(string holder)
    {
        using var faulty = new FaultyDevice();
        using var uploads = new Uploads(faulty, RendererKind.Native);
        var scene = uploads.Scene;
        // The first round makes what stays for the life of the scene.
        Hold()();
        uploads.Settle();
        var idle = Held();

        Action unload = Hold();
        uploads.Settle();
        var loaded = Held();
        Assert.NotEqual(idle, loaded);

        RefusedOffTheOwnerThread(scene, unload);
        Assert.Equal(loaded, Held());

        unload();
        uploads.Settle();
        Assert.Equal(idle, Held());
        NativeShadowAssetAbiTests.CheckValidation(faulty.Device);

        ((uint, uint, uint, uint), int, int, int, int) Held() => (faulty.Live(), scene.LiveMeshCount,
            scene.LiveSkinnedMeshCount, scene.ResidentMaterialTextureCount, scene.SharedAssetCount);

        Action Hold()
        {
            switch (holder)
            {
                case "shared":
                    scene.GetOrLoadSkinnedMesh("tube", () => scene.LoadSkinnedMesh(SkinnedMeshBuilder.BuildTube(.25f, 1.4f, 8, 4, 2, Axis.Y)));
                    return () => Assert.True(scene.UnloadSharedSkinnedMesh("tube"));
                case "limb":
                    return new SkinnedLimb(scene, .25f, 1.4f, 4, 8, 2, ChainConfig.Writhe, Axis.Y).Dispose;
                case "lease":
                    var rigid = GltfLoader.LoadPartsWithMaterials(AttachmentTestSource.Glb(textured: true), holder);
                    return new Scene3DAttachmentScene(scene).UploadAttachment(rigid).Dispose;
                case "skinned lease":
                    var skinned = GltfLoader.LoadSkinnedPartsWithMaterials(new SkinnedAttachmentGlbFixture().Build(), holder);
                    return new Scene3DAttachmentScene(scene).UploadSkinnedAttachment(skinned).Dispose;
                default:
                    var source = new AttachmentTestSource();
                    var cache = new AttachmentSetCache(scene, source);
                    cache.Get("set.json", source.Set("set.json", source.Mesh("part.glb", AttachmentTestSource.Glb(textured: true))));
                    return cache.Dispose;
            }
        }
    }

    [NativeRendererFaultTheory]
    [InlineData("texture")]
    [InlineData("ground")]
    public void ALostDeviceRefusesATextureAndAGroundLoadAlike(string load)
    {
        const byte loseNextSubmit = 0;
        using var faulty = new FaultyDevice();
        using var uploads = new Uploads(faulty, RendererKind.Native);
        using var commands = faulty.Device.Factory.CreateCommandList();
        var scene = uploads.Scene;
        byte[] texel = [255, 255, 255, 255];
        scene.LoadTexture(texel, 1, 1);
        scene.LoadMesh(TileGroundSamples.HexPatch(), TileGroundSamples.LoadReliefSet(scene));

        using (GpuRecording.Open(faulty.Device, commands, nameof(ALostDeviceRefusesATextureAndAGroundLoadAlike))) { }
        faulty.Control(loseNextSubmit);
        faulty.Device.Submit(commands);
        Assert.True(faulty.Device.Diagnostics.IsDeviceLost);

        var refusal = Assert.Throws<NativeRendererException>(() =>
        {
            if (load == "texture") scene.LoadTexture(texel, 1, 1);
            else TileGroundSamples.LoadReliefSet(scene);
        });
        Assert.Equal(NativeRendererRefusal.DeviceUnavailable, refusal.Reason);
        scene.Dispose();
    }

    static void RefusedOffTheOwnerThread(Scene3D scene, Action call)
    {
        Exception? failure = null;
        var worker = new Thread(() => failure = Record.Exception(call));
        worker.Start();
        worker.Join();
        var refusal = Assert.IsType<NativeRendererException>(failure);
        Assert.Equal(NativeRendererRefusal.WrongThread, refusal.Reason);
        Assert.Equal(scene.NativeRendererTokenForTests, refusal.RendererToken);
    }
}
