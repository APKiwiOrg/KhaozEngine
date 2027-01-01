using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.TileWorld;

/// <summary>An admitted native view that retires after its last question ends.</summary>
internal sealed unsafe class TileQueryView : SafeHandle
{
    private const int Retired = int.MinValue;
    private int _readers;

    private TileQueryView() : base(IntPtr.Zero, ownsHandle: true) { }

    public override bool IsInvalid => handle == IntPtr.Zero;
    internal void* Pointer => (void*)handle;

    internal static TileQueryView Open(ulong lease, in khaoz_tiles_read_context context)
    {
        var result = new TileQueryView();
        var readContext = context;
        khaoz_tiles_refusal refusal;
        void* view;
        int status = khaoz_tiles_hold_query_view(lease, &readContext, &view, &refusal);
        result.SetHandle((nint)view);
        try
        {
            TileNativeRefusal.ThrowIfFailed(status, refusal);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryRetain()
    {
        int readers = Volatile.Read(ref _readers);
        while (readers >= 0 && readers < int.MaxValue)
        {
            int observed = Interlocked.CompareExchange(ref _readers, readers + 1, readers);
            if (observed == readers) return true;
            readers = observed;
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Return()
    {
        if (Interlocked.Decrement(ref _readers) == Retired)
            Dispose();
    }

    internal void Retire()
    {
        if (Interlocked.Or(ref _readers, Retired) == 0)
            Dispose();
    }

    protected override bool ReleaseHandle() => khaoz_tiles_release_query_view(Pointer) == 0;
}
