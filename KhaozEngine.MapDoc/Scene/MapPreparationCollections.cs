using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace KhaozEngine.MapDoc.Scene;

/// <summary>Admits collection copies and replacement arrays while their previous backing storage is still live.</summary>
internal static class MapPreparationCollections
{
    internal static HashSet<T> CopySet<T>(HashSet<T> source, MapPreparationReservation workspace,
        out long bytes, long entryBytes)
    {
        long envelope = checked(source.EnsureCapacity(0) * entryBytes);
        workspace.Reserve(envelope);
        HashSet<T> result;
        try { result = new(source, source.Comparer); }
        catch { workspace.Release(envelope); throw; }
        bytes = checked(result.EnsureCapacity(0) * entryBytes);
        workspace.Release(envelope - bytes);
        return result;
    }

    internal static void Set<T>(HashSet<T> entries, MapPreparationReservation workspace,
        ref long bytes, long entryBytes)
    {
        int capacity = entries.EnsureCapacity(0);
        if (entries.Count == capacity) Grow(capacity, entries.EnsureCapacity, workspace, ref bytes, entryBytes);
    }

    internal static void Dictionary<TKey, TValue>(Dictionary<TKey, TValue> entries, MapPreparationReservation workspace,
        ref long bytes, long entryBytes = 0) where TKey : notnull
    {
        int capacity = entries.EnsureCapacity(0);
        if (entries.Count == capacity) Grow(capacity, entries.EnsureCapacity, workspace, ref bytes, entryBytes == 0 ? EntryBytes<TKey, TValue>() : entryBytes);
    }

    internal static void Ordered<TKey, TValue>(OrderedDictionary<TKey, TValue> entries, MapPreparationReservation workspace,
        ref long bytes) where TKey : notnull
    {
        int capacity = entries.EnsureCapacity(0);
        if (entries.Count == capacity) Grow(capacity, entries.EnsureCapacity, workspace, ref bytes, EntryBytes<TKey, TValue>());
    }

    static long EntryBytes<TKey, TValue>() => Unsafe.SizeOf<TKey>() + Unsafe.SizeOf<TValue>() + 24L;

    static void Grow(int capacity, Func<int, int> ensure, MapPreparationReservation workspace, ref long bytes, long entryBytes)
    {
        int requested = checked(Math.Max(3, capacity * 2));
        // Prime rounding stays within twice the requested capacity.
        long envelope = checked(2L * requested * entryBytes);
        workspace.Reserve(envelope);
        int next;
        try { next = ensure(requested); }
        catch { workspace.Release(envelope); throw; }
        long retained = checked(next * entryBytes);
        workspace.Release(checked(envelope + bytes - retained)); bytes = retained;
    }
}
