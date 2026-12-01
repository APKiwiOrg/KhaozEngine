using System;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Internal;

internal sealed class ConstructionRollback(GpuRetireQueue retired)
{
    bool _deferred;

    internal static ResourceRollback? ReleaseThrough(GpuRetireQueue? retired) =>
        retired is null ? null : new ConstructionRollback(retired).Release;

    void Release(IDisposable resource, bool canReleaseInline)
    {
        if (canReleaseInline && !_deferred && ResourceConstruction.TryRelease(resource.Dispose)) return;
        _deferred = true;
        retired.Retire(resource);
    }
}
