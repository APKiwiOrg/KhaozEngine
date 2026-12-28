using System;
using System.Threading;

namespace KhaozEngine.TileWorld;

/// <summary>One adopted lease that stays open after it is retired until the last borrow of it ends.</summary>
internal sealed class TileSharedLease(TileStoreHandle lease)
{
    private readonly TileBorrowSlot _readers = new();

    internal void Retire() => lease.Dispose();

    /// <summary>Fails only when the lease was retired and no borrow holds it open any more.</summary>
    internal bool TryBorrow(out TileBorrow borrow)
    {
        var slot = _readers.Acquire(out long stamp);
        bool retained = false;
        try
        {
            lease.DangerousAddRef(ref retained);
            borrow = new(lease, slot, stamp);
            return true;
        }
        catch (ObjectDisposedException)
        {
            borrow = default;
            return false;
        }
        finally
        {
            if (!retained) slot.TryRelease(stamp);
        }
    }
}

/// <summary>One acquisition of a shared lease. Its copies end together, whichever is released first.</summary>
internal readonly struct TileBorrow(TileStoreHandle lease, TileBorrowSlot slot, long stamp)
{
    private readonly TileStoreHandle? _lease = lease;
    private readonly TileBorrowSlot? _slot = slot;

    internal bool Active => _slot?.Active(stamp) == true;

    /// <summary>The raw lease token, valid only while the borrow is active.</summary>
    internal ulong Token => unchecked((ulong)(nuint)_lease!.DangerousGetHandle());

    internal void Release()
    {
        if (_slot?.TryRelease(stamp) == true) _lease!.DangerousRelease();
    }
}

internal sealed class TileBorrowSlot
{
    private long _stamp;
    private TileBorrowSlot? _next;

    // Odd stamps are live. A stale struct copy must never release a slot that has since been reused.
    internal TileBorrowSlot Acquire(out long stamp)
    {
        var slot = this;
        while (true)
        {
            long free = Volatile.Read(ref slot._stamp);
            if ((free & 1) == 0 && free < long.MaxValue - 1 &&
                Interlocked.CompareExchange(ref slot._stamp, free + 1, free) == free)
            {
                stamp = free + 1;
                return slot;
            }
            slot = Volatile.Read(ref slot._next) ?? slot.AddNext();
        }
    }

    private TileBorrowSlot AddNext()
    {
        var next = new TileBorrowSlot();
        return Interlocked.CompareExchange(ref _next, next, null) ?? next;
    }

    internal bool Active(long stamp) => Volatile.Read(ref _stamp) == stamp;
    internal bool TryRelease(long stamp) => Interlocked.CompareExchange(ref _stamp, stamp + 1, stamp) == stamp;
}
