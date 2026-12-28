using System;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.TileWorld;

/// <summary>The renderer's own share of one complete published world. It ends with Dispose, on any thread, and a second one does nothing.</summary>
internal sealed class TileRendererLease(TileBorrow borrow, khaoz_tiles_publication_info commit) : IDisposable
{
    internal ulong Lineage => commit.lineage;
    internal ulong Generation => commit.generation;
    internal ulong Binding => commit.binding;

    internal static TileRendererLease Take(TileBorrow borrow, in khaoz_tiles_publication_info info)
    {
        try { return new(borrow, info); }
        catch
        {
            borrow.Release();
            throw;
        }
    }

    /// <summary>The raw token, which native code turns into an owning version before this lease ends.</summary>
    internal ulong Token
    {
        get
        {
            ObjectDisposedException.ThrowIf(!borrow.Active, this);
            return borrow.Token;
        }
    }

    public void Dispose() => borrow.Release();
}
