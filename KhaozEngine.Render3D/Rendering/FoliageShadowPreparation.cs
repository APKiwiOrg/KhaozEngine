using System;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering;

internal sealed class FoliageShadowPreparation(ResourceConstruction construction, Action publish) : IDisposable
{
    Action? _publish = publish;

    internal void Publish()
    {
        if (_publish is not { } apply) return;
        construction.Commit();
        apply();
        _publish = null;
    }

    public void Dispose()
    {
        _publish = null;
        construction.Dispose();
    }
}
