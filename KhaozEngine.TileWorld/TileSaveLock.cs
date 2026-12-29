using System;
using System.IO;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_tiles_finish_mode;
using static KhaozEngine.Native.Interop.khaoz_tiles_save_outcome;

namespace KhaozEngine.TileWorld;

internal sealed unsafe class TileSaveLock : IDisposable
{
    private readonly TileFileHandle _handle = new();

    private TileSaveLock(string directory, bool create, khaoz_tiles_folder_id? identityOverride)
    {
        Directory = directory;
        AbsoluteDirectory = Path.GetFullPath(directory);
        TileFileHandle.RequireExports();
        try
        {
            fixed (char* path = AbsoluteDirectory)
            {
                var input = TileFileHandle.PathView(path, AbsoluteDirectory.Length);
                ulong token;
                khaoz_tiles_folder_id folder;
                uint exclusive;
                khaoz_tiles_refusal refusal;
                int status = khaoz_tiles_lock_world(&input, create ? 1u : 0u, &token, &folder, &exclusive, &refusal);
                _handle.Own(token);
                string source = Path.Combine(directory, ".tileworld-save.lock");
                TileNativeRefusal.ThrowIfFileFailed(status, refusal, source);
                Folder = new(identityOverride ?? folder);
                Exclusive = exclusive != 0;
            }
        }
        catch
        {
            _handle.Dispose();
            throw;
        }
    }

    internal string Directory { get; }
    internal string AbsoluteDirectory { get; }
    internal bool Exclusive { get; }
    internal TileFolderId Folder { get; }

    internal static TileSaveLock Acquire(string directory, bool create, khaoz_tiles_folder_id? identityOverride = null) =>
        new(directory, create, identityOverride);

    internal static TileSaveLock AcquireForSave(string directory, bool create)
    {
        try { return Acquire(directory, create); }
        catch (TileWorldException error)
        {
            throw error.WithSaveResult(error.Message, directory, TileWorldSaveOutcome.Refused);
        }
    }

    internal TResult Borrow<TResult>(Func<ulong, TResult> use) => _handle.Borrow(use);

    internal TileWorldFinishSaveResult Finish(bool verify) => _handle.Borrow(token =>
    {
        var mode = verify ? KHAOZ_TILES_FINISH_VERIFY : KHAOZ_TILES_FINISH_REPAIR;
        khaoz_tiles_save_reply reply;
        int status = khaoz_tiles_finish_save(token, (uint)mode, &reply);
        TileNativeRefusal.ThrowIfSaveFailed(status, reply.refusal, this);
        if (reply.outcome != (uint)KHAOZ_TILES_SAVE_SAVED)
            throw new InvalidDataException("Native tiles returned an unsupported save recovery result.");
        return new TileWorldFinishSaveResult(checked((int)reply.promoted), checked((int)reply.removed),
            checked((int)reply.leftover));
    });

    public void Dispose() => _handle.Dispose();
}
