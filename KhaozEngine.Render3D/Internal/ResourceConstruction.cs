using System;
using System.Collections.Generic;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Internal;

internal sealed class ResourceConstruction(Action? drain = null) : IDisposable
{
    readonly List<IDisposable> _owned = [];

    internal T Own<T>(T resource) where T : IDisposable
    {
        _owned.Add(resource);
        return resource;
    }

    internal void Commit()
    {
        // Direct3D 11 defers native pipeline creation until the handle is first used.
        foreach (var resource in _owned)
            if (resource is IGpuPipeline pipeline) pipeline.EnsureDeviceReady();
        _owned.Clear();
    }

    public void Dispose()
    {
        if (_owned.Count == 0) return;

        // Vulkan records texture setup and device uploads before submission.
        if (drain is not null) TryRelease(drain);
        ReleaseOwned(_owned);
    }

    internal static void ReleaseOwned(List<IDisposable> owned)
    {
        for (int i = owned.Count - 1; i >= 0; i--)
            if (TryRelease(owned[i].Dispose)) owned.RemoveAt(i);
    }

    internal static bool TryRelease(Action release)
    {
        try
        {
            release();
            return true;
        }
        catch (Exception failure)
        {
            try
            {
                Log.For<ResourceConstruction>().Error("Could not release a renderer resource.", failure);
            }
            catch
            {
                // A caller-supplied clock can throw while reporting cleanup.
            }
            return false;
        }
    }
}
