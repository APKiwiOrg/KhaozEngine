using System;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Terrain;

internal abstract class TerrainStoreHandle() : SafeHandle(IntPtr.Zero, ownsHandle: true)
{
    public override bool IsInvalid => handle == IntPtr.Zero;

    internal ulong Token => unchecked((ulong)(nuint)handle);

    internal BorrowedToken Borrow() => new(this);

    internal ref struct BorrowedToken
    {
        private readonly TerrainStoreHandle _owner;
        private bool _added;

        internal BorrowedToken(TerrainStoreHandle owner)
        {
            _owner = owner;
            owner.DangerousAddRef(ref _added);
        }

        internal readonly ulong Token => _owner.Token;

        public void Dispose()
        {
            if (_added)
            {
                _added = false;
                _owner.DangerousRelease();
            }
        }
    }
}

internal sealed class TerrainVersionHandle : TerrainStoreHandle
{
    internal unsafe void Capture(ulong document)
    {
        khaoz_worldstore_lease_info info;
        TerrainNativeView.Check(khaoz_worldstore_lease_current(document, &info));
        SetHandle(unchecked((nint)info.lease));
    }

    internal bool TryBorrow(out BorrowedToken lease)
    {
        try
        {
            lease = Borrow();
            return true;
        }
        catch (ObjectDisposedException)
        {
            lease = default;
            return false;
        }
    }

    protected override bool ReleaseHandle() => khaoz_worldstore_release_lease(Token) == 0;
}
