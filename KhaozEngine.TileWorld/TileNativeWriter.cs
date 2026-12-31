using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.TileWorld;

/// <summary>One native document and the token that writes it, which no read ever receives.</summary>
internal sealed unsafe class TileNativeWriter : IDisposable
{
    private readonly TileStoreHandle _document;

    internal ulong Token { get; }
    internal bool IsClosed => _document.IsClosed;

    internal TileNativeWriter()
    {
        var desc = new khaoz_worldstore_document_desc
        {
            byte_size = (uint)sizeof(khaoz_worldstore_document_desc), abi_version = KHAOZ_NATIVE_ABI_VERSION,
        };
        ulong token;
        TileNativeRefusal.ThrowIfFailed(khaoz_worldstore_create_document(&desc, &token), default);
        _document = TileStoreHandle.AdoptDocument(token);
        Token = token;
    }

    /// <summary>The context that admits a read of exactly this commit's lineage and binding.</summary>
    internal static khaoz_tiles_read_context ContextOf(in khaoz_tiles_publication_info commit) => new()
    {
        byte_size = (uint)sizeof(khaoz_tiles_read_context), abi_version = KHAOZ_NATIVE_ABI_VERSION,
        expected_lineage = commit.lineage, expected_binding = commit.binding,
    };

    public void Dispose() => _document.Dispose();
}
