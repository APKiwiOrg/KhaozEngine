using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Terrain;

internal sealed class TerrainDocumentHandle : TerrainStoreHandle
{
    private TerrainDocumentHandle() { }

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

    protected override bool ReleaseHandle() => khaoz_worldstore_destroy_document(Token) == 0;
}
