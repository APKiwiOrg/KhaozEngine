using System;
using System.Runtime.ConstrainedExecution;
using System.Runtime.InteropServices;
using System.Threading;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.TileWorld;

internal enum TileBlockKind { Bytes = 1, Shorts = 2, Objects = 3, Markers = 4 }

/// <summary>One native share of a layer or packed rows, at one address for as long as this object lives.</summary>
internal sealed unsafe class TileNativeBlock
{
    private static int _refusedReleases;
    [ThreadStatic]
    private static int _failOnCreation;
    private readonly NativeShare _share;

    internal readonly ulong Token;
    internal readonly void* Data;
    internal readonly int Slots;
    internal readonly int TextUnits;
    internal readonly TileBlockKind Kind;
    /// <summary>True from the first time this buffer was handed out. Nobody writes it any more.</summary>
    internal bool Shared { get; private set; }

    /// <summary>Copies the values, or starts with zeros when there are none.</summary>
    internal TileNativeBlock(TileBlockKind kind, int count, void* values) : this(kind, count, values, default) { }

    /// <summary>Copies rows and their UTF-16 text into one immutable native block.</summary>
    internal TileNativeBlock(TileBlockKind kind, int count, void* values, ReadOnlySpan<char> texts)
    {
        long bytes = (long)count * SlotSize(kind) + (long)texts.Length * sizeof(char);
        if (bytes > uint.MaxValue && kind is TileBlockKind.Objects or TileBlockKind.Markers)
            throw new TileRowSizeException();
        // First, so nothing can fail between the creation and its owner.
        _share = new(this);
        ulong token = 0;
        void* data = null;
        int status;
        fixed (char* text = texts)
            status = _failOnCreation > 0 && --_failOnCreation == 0 ? (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY
                : khaoz_tiles_block_create((uint)kind, (uint)count, values, (ushort*)text, (uint)texts.Length, &token, &data);
        if (status == (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY) throw new OutOfMemoryException();
        TileNativeRefusal.ThrowIfFailed(status, default);
        _share.Own(token, bytes);
        Token = token;
        Data = data;
        Slots = count;
        TextUnits = texts.Length;
        Kind = kind;
    }

    internal static int SlotSize(TileBlockKind kind) => kind switch
    {
        TileBlockKind.Bytes => sizeof(byte),
        TileBlockKind.Shorts => sizeof(short),
        TileBlockKind.Objects => sizeof(khaoz_tiles_object_slot),
        TileBlockKind.Markers => sizeof(khaoz_tiles_marker_slot),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Call it on the thread that writes the layer, before anyone else gets this buffer.</summary>
    internal TileNativeBlock MarkShared()
    {
        Shared = true;
        return this;
    }

    /// <summary>The same values in a buffer that nobody shares.</summary>
    internal TileNativeBlock Copy()
    {
        var texts = TextUnits == 0 ? default : new ReadOnlySpan<char>((byte*)Data + (long)Slots * SlotSize(Kind), TextUnits);
        var copy = new TileNativeBlock(Kind, Slots, Data, texts);
        GC.KeepAlive(this);
        return copy;
    }

    /// <summary>The next creation on this thread ends as if native code had no memory left.</summary>
    internal static void FailNextCreationForTests(bool fail = true) => _failOnCreation = fail ? 1 : 0;

    /// <summary>Refuses the indicated creation on this thread after earlier creations succeed.</summary>
    internal static void FailCreationAfterForTests(int preceding) => _failOnCreation = checked(preceding + 1);

    /// <summary>How many finalizers could not end their share. Anything but zero is a fault of this class.</summary>
    internal static int RefusedReleasesForTests => Volatile.Read(ref _refusedReleases);

    /// <summary>The native tile blocks of the whole process.</summary>
    internal static (ulong Buffers, ulong Bytes, ulong Holders) UsageForTests()
    {
        khaoz_tiles_layer_counts counts;
        TileNativeRefusal.ThrowIfFailed(khaoz_tiles_block_usage(&counts), default);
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

        internal NativeShare(TileNativeBlock buffer) => _buffer = GCHandle.Alloc(buffer, GCHandleType.WeakTrackResurrection);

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
                if (khaoz_tiles_block_release(Token) != (int)khaoz_status_code.KHAOZ_OK) Interlocked.Increment(ref _refusedReleases);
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
