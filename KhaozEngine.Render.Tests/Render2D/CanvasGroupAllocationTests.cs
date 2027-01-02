using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render2D;

public sealed class CanvasGroupAllocationTests
{
    [NativeFact]
    public void RepeatedFramesWithDifferentSizedGroupsReuseTheirBuffers()
    {
        using var device = new FakeGpuDevice();
        using var target = new FakeFramebuffer(new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm), 128, 128);
        using var canvas = new SpriteBatchCanvas(device);
        var projection = Matrix4x4.CreateOrthographicOffCenter(0, 128, 128, 0, -1, 1);
        var space = CanvasPassSpace.FromProjection(projection, null, 128, 128);

        RecordFrame();
        RecordFrame();
        long before = GC.GetAllocatedBytesForCurrentThread();
        RecordFrame();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);

        void RecordFrame()
        {
            for (int group = 0; group < 40; group++)
            {
                var rows = canvas.Open(target, space, group, group, null, out _);
                for (int row = 0; row <= group * 4; row++)
                    rows.Box(new Vector4(0, 0, 128, 128), Vector4.One);
            }

            canvas.Close();
            canvas.Reset();
        }
    }
}
