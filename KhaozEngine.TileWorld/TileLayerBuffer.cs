using System;
using System.Runtime.ConstrainedExecution;
using System.Threading;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.TileWorld;

/// <summary>One native share of a layer's values, at one address for as long as this object lives.</summary>
// A critical finalizer runs after the ordinary ones of the same collection, so theirs can still read a tile.
internal sealed unsafe class TileLayerBuffer : CriticalFinalizerObject
{
    private static int _refusedReleases;
    [ThreadStatic]
    private static bool _failNextCreation;
    private readonly int _elementSize;
    private readonly long _charge;

    internal ulong Token { get; }
    internal void* Data { get; }
    internal int Length { get; }
    /// <summary>True from the first time this buffer was handed out. Nobody writes it any more.</summary>
    internal bool Shared { get; private set; }

    /// <summary>Copies the values, or starts with zeros when there are none.</summary>
    internal TileLayerBuffer(int elementSize, int length, void* values)
    {
        ulong token = 0;
        void* data = null;
        int status = _failNextCreation ? (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY
            : khaoz_tiles_layer_create((uint)elementSize, (uint)length, values, &token, &data);
        _failNextCreation = false;
        if (status == (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY) throw new OutOfMemoryException();
        TileNativeRefusal.ThrowIfFailed(status, default);
        _elementSize = elementSize;
        Token = token;
        Data = data;
        Length = length;
        long bytes = (long)elementSize * length;
        if (bytes == 0) return;
        GC.AddMemoryPressure(bytes);
        _charge = bytes;
    }

    ~TileLayerBuffer()
    {
        // A creation that failed left no share.
        if (Token == 0) return;
        try
        {
            if (khaoz_tiles_layer_release(Token) != (int)khaoz_status_code.KHAOZ_OK) Interlocked.Increment(ref _refusedReleases);
        }
        catch (Exception)
        {
            // An exception here would end the process.
            Interlocked.Increment(ref _refusedReleases);
        }
        if (_charge != 0) GC.RemoveMemoryPressure(_charge);
    }

    /// <summary>Call it on the thread that writes the layer, before anyone else gets this buffer.</summary>
    internal TileLayerBuffer MarkShared()
    {
        Shared = true;
        return this;
    }

    /// <summary>The same values in a buffer that nobody shares.</summary>
    internal TileLayerBuffer Copy()
    {
        var copy = new TileLayerBuffer(_elementSize, Length, Data);
        GC.KeepAlive(this);
        return copy;
    }

    /// <summary>The next creation on this thread ends as if native code had no memory left.</summary>
    internal static void FailNextCreationForTests(bool fail = true) => _failNextCreation = fail;

    /// <summary>How many finalizers could not end their share. Anything but zero is a fault of this class.</summary>
    internal static int RefusedReleasesForTests => Volatile.Read(ref _refusedReleases);

    /// <summary>The native layers of the whole process.</summary>
    internal static (ulong Buffers, ulong Bytes, ulong Holders) UsageForTests()
    {
        khaoz_tiles_layer_counts counts;
        TileNativeRefusal.ThrowIfFailed(khaoz_tiles_layer_usage(&counts), default);
        return (counts.buffers, counts.bytes, counts.holders);
    }
}
