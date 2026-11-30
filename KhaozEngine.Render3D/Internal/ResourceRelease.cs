using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Internal;

internal struct ResourceRelease
{
    ExceptionDispatchInfo? _firstFailure;

    internal bool TryRun(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception failure)
        {
            _firstFailure ??= ExceptionDispatchInfo.Capture(failure);
            return false;
        }
    }

    internal bool TryFree(IDisposable? resource, GpuRetireQueue? retired = null)
    {
        try
        {
            ResourceRetirement.Free(resource, retired);
            return true;
        }
        catch (Exception failure)
        {
            _firstFailure ??= ExceptionDispatchInfo.Capture(failure);
            return false;
        }
    }

    internal void Free<T>(ref T? resource, GpuRetireQueue? retired = null) where T : class, IDisposable
    {
        if (TryFree(resource, retired)) resource = null;
    }

    internal void FreeOrKeep(IDisposable? resource, GpuRetireQueue? retired, ref List<IDisposable>? failed)
    {
        if (!TryFree(resource, retired)) (failed ??= []).Add(resource!);
    }

    internal void Retry(List<IDisposable>? failed)
    {
        if (failed is null) return;
        for (int i = failed.Count - 1; i >= 0; i--)
            if (TryFree(failed[i])) failed.RemoveAt(i);
    }

    internal void FreeEntries<TKey, TValue>(Dictionary<TKey, TValue> entries, Func<TValue, IDisposable> resource,
        GpuRetireQueue? retired = null) where TKey : notnull
    {
        // Dictionary.Remove leaves active enumerators valid on .NET Core 3.0 and later.
        foreach (var (key, value) in entries)
            if (TryFree(resource(value), retired)) entries.Remove(key);
    }

    internal void FreeEach(params ReadOnlySpan<IDisposable?> resources)
    {
        foreach (var resource in resources) TryFree(resource);
    }

    internal void ThrowIfFailed() => _firstFailure?.Throw();

    internal static void DisposeAll(params ReadOnlySpan<IDisposable?> resources)
    {
        var release = new ResourceRelease();
        release.FreeEach(resources);
        release.ThrowIfFailed();
    }
}
