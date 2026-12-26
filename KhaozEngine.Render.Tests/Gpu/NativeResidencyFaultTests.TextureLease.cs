using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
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
}
