using System;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Terrain;

internal sealed class TerrainDocumentHandle : SafeHandle
{
    private TerrainDocumentHandle() : base(IntPtr.Zero, ownsHandle: true) { }

    public override bool IsInvalid => handle == IntPtr.Zero;

    internal ulong Token => unchecked((ulong)(nuint)handle);

    internal static unsafe TerrainDocumentHandle Create()
    {
        var owner = new TerrainDocumentHandle();
        try
        {
            var desc = new khaoz_worldstore_document_desc
            {
                byte_size = (uint)sizeof(khaoz_worldstore_document_desc),
                abi_version = KHAOZ_NATIVE_ABI_VERSION,
            };
            ulong token;
            TerrainNativeView.Check(khaoz_worldstore_create_document(&desc, &token));
            owner.SetHandle(unchecked((nint)token));
            return owner;
        }
        catch
        {
            owner.Dispose();
            throw;
        }
    }

    internal BorrowedToken Borrow() => new(this);

    protected override bool ReleaseHandle() => khaoz_worldstore_destroy_document(Token) == 0;

    internal ref struct BorrowedToken
    {
        private readonly TerrainDocumentHandle _owner;
        private bool _added;

        internal BorrowedToken(TerrainDocumentHandle owner)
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
