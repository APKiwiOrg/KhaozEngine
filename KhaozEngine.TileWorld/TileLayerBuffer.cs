using System;
using System.Runtime.ConstrainedExecution;
using System.Runtime.InteropServices;
using System.Threading;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.TileWorld;

/// <summary>One native share of a layer's values, at one address for as long as this object lives.</summary>
internal sealed unsafe class TileLayerBuffer
{
    private static int _refusedReleases;
    [ThreadStatic]
    private static bool _failNextCreation;
    private readonly int _elementSize;
    private readonly NativeShare _share;

    internal ulong Token => _share.Token;
    internal void* Data { get; }
    internal int Length { get; }
    /// <summary>True from the first time this buffer was handed out. Nobody writes it any more.</summary>
    internal bool Shared { get; private set; }

    /// <summary>Copies the values, or starts with zeros when there are none.</summary>
    internal TileLayerBuffer(int elementSize, int length, void* values)
    {
        // First, so nothing can fail between the creation and its owner.
        _share = new(this);
        ulong token = 0;
        void* data = null;
        int status = _failNextCreation ? (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY
            : khaoz_tiles_layer_create((uint)elementSize, (uint)length, values, &token, &data);
        _failNextCreation = false;
        if (status == (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY) throw new OutOfMemoryException();
        TileNativeRefusal.ThrowIfFailed(status, default);
        _share.Own(token, (long)elementSize * length);
        _elementSize = elementSize;
        Data = data;
        Length = length;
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

    /// <summary>Ends the native share of a buffer when no code can reach that buffer any more.</summary>
    private sealed class NativeShare : CriticalFinalizerObject
    {
        // The finalizer of another object can hand a layer back to living code. This handle is empty only when the buffer is
        // really gone, so a share whose buffer is still there waits for the next collection.
        private GCHandle _buffer;
        private long _charge;

        internal ulong Token { get; private set; }

        internal NativeShare(TileLayerBuffer buffer) => _buffer = GCHandle.Alloc(buffer, GCHandleType.WeakTrackResurrection);

        internal void Own(ulong token, long bytes)
        {
            Token = token;
            if (bytes == 0) return;
            GC.AddMemoryPressure(bytes);
            _charge = bytes;
        }

        ~NativeShare()
        {
            if (_buffer.IsAllocated)
            {
                if (_buffer.Target is not null)
                {
                    GC.ReRegisterForFinalize(this);
                    return;
                }
                _buffer.Free();
            }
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
    }
}
