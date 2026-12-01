using System;
using System.Collections.Generic;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Internal;

internal delegate void ResourceRollback(IDisposable resource, bool canReleaseInline);

internal sealed class ResourceConstruction(Action? drain = null, ResourceRollback? releaseOnRollback = null) : IDisposable
{
    readonly List<IDisposable> _owned = [];
    GpuRetireQueue? _privateRetirement;

    internal ResourceRollback? RollbackRelease => releaseOnRollback;

    internal T Own<T>(T resource) where T : IDisposable
    {
        _owned.Add(resource);
        return resource;
    }

    internal GpuRetireQueue OwnPrivateQueue(GpuRetireQueue retired) => _privateRetirement = retired;

    internal void Commit()
    {
        // Direct3D 11 defers native pipeline creation until the handle is first used.
        foreach (var resource in _owned)
            if (resource is IGpuPipeline pipeline) pipeline.EnsureDeviceReady();
        _owned.Clear();
        _privateRetirement = null;
    }

    public void Dispose()
    {
        // Vulkan records texture setup and device uploads before submission.
        bool hasResources = _owned.Count > 0 || _privateRetirement is { PendingCount: > 0 };
        bool canReleaseInline = !hasResources || drain is null || TryRelease(drain);
        for (int i = _owned.Count - 1; i >= 0; i--)
        {
            var resource = _owned[i];
            if (TryRelease(releaseOnRollback is { } release ? () => release(resource, canReleaseInline) : resource.Dispose))
                _owned.RemoveAt(i);
        }
        if (_privateRetirement is { } retired && TryRelease(retired.DisposeAfterConstructionFailure))
            _privateRetirement = null;
    }

    internal static void RestoreShaderSelection(ref IGpuShaderSet? selected, IGpuShaderSet? retained,
        List<IDisposable> detached)
    {
        var candidate = selected;
        selected = retained;
        if (candidate is not null && !ReferenceEquals(candidate, retained))
            detached.Add(candidate);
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
