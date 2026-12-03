using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Tests.Gpu;

internal static class GpuFixtureRollback
{
    internal static void Release(GpuDeviceContext gpu, List<IDisposable> resources)
    {
        ResourceConstruction.TryRelease(gpu.GpuDevice.WaitForIdle);
        for (int i = resources.Count - 1; i >= 0; i--)
            ResourceConstruction.TryRelease(resources[i].Dispose);
        ResourceConstruction.TryRelease(gpu.Dispose);
    }
}
