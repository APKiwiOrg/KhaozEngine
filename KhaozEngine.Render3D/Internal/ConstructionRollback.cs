using System;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Internal;

internal sealed class ConstructionRollback(GpuRetireQueue retired)
{
    bool _deferred;

    internal static Action<IDisposable>? ReleaseThrough(GpuRetireQueue? retired) =>
        retired is null ? null : new ConstructionRollback(retired).Release;

    void Release(IDisposable resource)
    {
        if (!_deferred && ResourceConstruction.TryRelease(resource.Dispose)) return;
        _deferred = true;
        retired.Retire(resource);
    }
}
