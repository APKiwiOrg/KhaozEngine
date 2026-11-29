using System;
using System.Collections.Generic;
using KhaozEngine.Diagnostics;

namespace KhaozEngine.Render3D.Internal;

internal sealed class ResourceConstruction(Action? drain = null) : IDisposable
{
    readonly List<IDisposable> _owned = [];

    internal T Own<T>(T resource) where T : IDisposable
    {
        _owned.Add(resource);
        return resource;
    }

    internal void Commit() => _owned.Clear();

    public void Dispose()
    {
        if (_owned.Count == 0) return;

        // Vulkan records texture setup and device uploads before submission.
        if (drain is not null) TryRelease(drain);
        for (int i = _owned.Count - 1; i >= 0; i--)
            TryRelease(_owned[i].Dispose);
        _owned.Clear();
    }

    internal static void TryRelease(Action release)
    {
        try { release(); }
        catch (Exception failure)
        {
            Log.For<ResourceConstruction>().Error("Could not release an uncommitted renderer resource.", failure);
        }
    }
}
