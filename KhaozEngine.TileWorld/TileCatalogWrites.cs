using System.Threading;

namespace KhaozEngine.TileWorld;

/// <summary>Counts writes to catalog entries across the process.</summary>
internal static class TileCatalogWrites
{
    private static long _count;

    internal static long Count => Volatile.Read(ref _count);

    internal static void Add() => Interlocked.Increment(ref _count);

    internal static void Set<T>(ref T field, T value) => Set(ref field, value, ref _count);

    /// <summary>Stores a value before raising the count of its writes.</summary>
    internal static void Set<T>(ref T field, T value, ref long count)
    {
        // A reader takes the count first and compares then, so a write that it misses must leave a higher count behind.
        field = value;
        Interlocked.Increment(ref count);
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
