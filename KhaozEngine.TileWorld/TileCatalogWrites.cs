using System;
using System.Threading;

namespace KhaozEngine.TileWorld;

/// <summary>Counts writes to catalog entries across the process.</summary>
internal static class TileCatalogWrites
{
    private static long _count;

    internal static long Count => Volatile.Read(ref _count);

    internal static void Add() => Interlocked.Increment(ref _count);

    /// <summary>Stores an entry value before announcing the change to readers.</summary>
    internal static void Set<T>(ref T field, T value, Action? beforeCountForTests = null)
    {
        field = value;
        beforeCountForTests?.Invoke();
        Add();
    }

    internal static void SetList<T>(ref TileList<T>? field, TileList<T>? value) where T : class
    {
        if (TileList<T>.Exchange(ref field, value, TileCatalogKeeper<T>.Instance)) Add();
    }
}

internal sealed class TileCatalogKeeper<T> : ITileListKeeper<T> where T : class
{
    internal static readonly TileCatalogKeeper<T> Instance = new();

    public void Changed() => TileCatalogWrites.Add();
}
