using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.MapDoc;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
public sealed class PreparedPlantRecordingGpuTests
{
    [GpuFact]
    [Trait("Issue", "2329")]
    public void SecondViewShowsThePreparedPlantAtItsAuthoredPosition()
    {
        using var gpu = GpuDeviceContext.CreateHeadless();
        using var host = new NativeUploadTestScene(gpu.GpuDevice);
        var scene = host.Scene;
        var position = PreparedPlantGpuScene.AnchorPosition;
        scene.Camera.Frame(position, new Vector3(4));
        var mesh = scene.LoadMesh(MeshPrimitives.Box(1f));
        var plant = PreparedPlantGpuScene.Publish(host, mesh);
        scene.Begin();
        host.Render();
        var empty = host.Readback();

        scene.Begin();
        PreparedPlantGpuScene.Draw(scene, plant, shadows: false);
        host.Render();
        var first = host.Readback();
        host.Render();
        var second = host.Readback();

        Assert.False(first.AsSpan().SequenceEqual(empty), "The first view must draw the prepared plant.");
        Assert.True(second.AsSpan().SequenceEqual(first), "The second recording must draw the plant at the first view's position.");
    }
}
