using System;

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
