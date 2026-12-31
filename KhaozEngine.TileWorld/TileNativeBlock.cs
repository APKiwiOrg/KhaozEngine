using System;
using System.IO;
using System.Runtime.ConstrainedExecution;
using System.Runtime.InteropServices;
using System.Threading;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.TileWorld;

internal enum TileBlockKind { Bytes = 1, Shorts = 2, Objects = 3, Markers = 4 }

/// <summary>One native share of a layer or packed rows, at one address until the share ends.</summary>
internal sealed unsafe class TileNativeBlock
{
    private static int _refusedReleases;
    [ThreadStatic]
    private static int _failOnCreation;
    private readonly TileNativeShare _share;
    // 64 bits, because each holder that never returns the block adds one for good.
    private long _borrowers = 1;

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
        _share = new(this, ReleaseToken);
        ulong token = 0;
        void* data = null;
        int status;
        fixed (char* text = texts)
            status = RefuseCreation() ? (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY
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

    private TileNativeBlock(ulong token, nint address, TileBlockKind kind, int slots, int textUnits)
    {
        _share = new(this, ReleaseToken);
        Token = token;
        Data = (void*)address;
        Slots = slots;
        TextUnits = textUnits;
        Kind = kind;
        Shared = true;
    }

    /// <summary>Owns the incoming share immediately, including when creating its wrapper fails.</summary>
    internal static TileNativeBlock Adopt(ulong token, nint address, TileBlockKind kind, int slots, int textUnits)
    {
        TileNativeBlock? block = null;
        try
        {
            if (RefuseCreation()) throw new OutOfMemoryException();
            long bytes = (long)slots * SlotSize(kind) + (long)textUnits * sizeof(char);
            if (token == 0 || slots < 0 || textUnits < 0 || (bytes != 0 && address == 0))
                throw new InvalidDataException("Invalid shared tile block.");
            block = new TileNativeBlock(token, address, kind, slots, textUnits);
            block._share.Own(token, bytes);
            return block;
        }
        catch
        {
            if (block is null) ReleaseToken(token);
            else block.ReleaseUnpublishedShare();
            throw;
        }
    }

    internal void ReleaseUnpublishedShare() => _share.Release();

    /// <summary>For one more holder. One that never returns the block leaves its end to the garbage collector.</summary>
    internal TileNativeBlock Borrow()
    {
        Interlocked.Increment(ref _borrowers);
        return this;
    }

    /// <summary>Gives up one hold, which begins with the creation or with <see cref="Borrow"/>. The last one ends the share at once.</summary>
    internal void Return()
    {
        if (Interlocked.Decrement(ref _borrowers) == 0) _share.End();
    }

    internal bool HasEnded => _share.Token == 0;

    internal static void ReleaseToken(ulong token)
    {
        if (token == 0) return;
        try
        {
            if (khaoz_tiles_block_release(token) != (int)khaoz_status_code.KHAOZ_OK) Interlocked.Increment(ref _refusedReleases);
        }
        catch (Exception)
        {
            // An exception from the finalizer would end the process.
            Interlocked.Increment(ref _refusedReleases);
        }
    }

    private static bool RefuseCreation() => _failOnCreation > 0 && --_failOnCreation == 0;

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
}

/// <summary>Holds a native share until its last holder gives it back, or until its managed owner can no longer be reached.</summary>
internal sealed class TileNativeShare : CriticalFinalizerObject
{
    // Another object's finalizer can hand the owner back to living code before critical finalizers run.
    private GCHandle _owner;
    private readonly Action<ulong> _release;
    private long _bytes;

    internal ulong Token { get; private set; }

    internal TileNativeShare(object owner, Action<ulong> release)
    {
        _release = release;
        _owner = GCHandle.Alloc(owner, GCHandleType.WeakTrackResurrection);
    }

    internal void Own(ulong token, long bytes)
    {
        Token = token;
        if (bytes == 0) return;
        _bytes = bytes;
        TileNativePressure.Process.Hold(bytes);
    }

    internal void Release()
    {
        ulong token = Token;
        Token = 0;
        if (token != 0) _release(token);
        if (_bytes == 0) return;
        TileNativePressure.Process.Drop(_bytes);
        _bytes = 0;
    }

    internal void End()
    {
        Release();
        if (_owner.IsAllocated) _owner.Free();
        GC.SuppressFinalize(this);
    }

    ~TileNativeShare()
    {
        try
        {
            if (_owner.IsAllocated)
            {
                if (_owner.Target is not null)
                {
                    GC.ReRegisterForFinalize(this);
                    return;
                }
                _owner.Free();
            }
            Release();
        }
        catch (Exception) { }
    }
}
