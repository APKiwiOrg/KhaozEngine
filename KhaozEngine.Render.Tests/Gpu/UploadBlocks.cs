using System;
using System.Linq;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu;

internal static class UploadBlocks
{
    // Fault tests count buffers from a known pool: four free 256 KiB blocks and nothing larger. The device releases
    // a free block after 256 completed submissions, so empty lists empty the pool first.
    internal static void Reset(IGpuDevice device)
    {
        device.WaitForIdle();
        using (var empty = device.Factory.CreateCommandList())
            for (int submission = 0; submission < 256; submission++)
            {
                empty.Begin();
                empty.End();
                device.Submit(empty);
                // A test loader may hold each submission until something waits, and a queue takes only so many.
                if (submission % 16 == 15) device.WaitForIdle();
            }

        using (var target = device.Factory.CreateBuffer(new(sizeof(int), GpuBufferUsage.VertexBuffer)))
        {
            var lists = Enumerable.Range(0, 4).Select(_ => device.Factory.CreateCommandList()).ToArray();
            foreach (var list in lists)
            {
                list.Begin();
                list.UpdateBuffer(target, 0, (ReadOnlySpan<int>)[0]);
                list.End();
            }
            foreach (var list in lists) device.Submit(list);
            device.WaitForIdle();
            foreach (var list in lists) list.Dispose();
        }
        device.WaitForIdle();
    }
}
