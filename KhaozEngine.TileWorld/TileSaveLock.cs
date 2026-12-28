using System;
using System.IO;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_tiles_finish_mode;
using static KhaozEngine.Native.Interop.khaoz_tiles_save_outcome;

namespace KhaozEngine.TileWorld;

internal sealed unsafe class TileSaveLock : IDisposable
{
    private static readonly Lazy<(nint Lock, nint Finish)> Exports = new(LoadExports);
    private readonly TileFileHandle _handle = new();

    private TileSaveLock(string directory, bool create)
    {
        Directory = directory;
        string absolute = Path.GetFullPath(directory);
        var exports = Exports.Value;
        try
        {
            fixed (char* path = absolute)
            {
                var input = TileFileHandle.PathView(path, absolute.Length);
                ulong token;
                khaoz_tiles_folder_id folder;
                uint exclusive;
                khaoz_tiles_refusal refusal;
                var acquire = (delegate* unmanaged[Cdecl]<khaoz_tiles_file_path*, uint, ulong*, khaoz_tiles_folder_id*,
                    uint*, khaoz_tiles_refusal*, int>)exports.Lock;
                int status = acquire(&input, create ? 1u : 0u, &token, &folder, &exclusive, &refusal);
                _handle.Own(token);
                string source = Path.Combine(directory, ".tileworld-save.lock");
                TileNativeRefusal.ThrowIfFileFailed(status, refusal, source);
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
    internal bool Exclusive { get; }

    internal static TileSaveLock Acquire(string directory, bool create) => new(directory, create);

    internal TileWorldFinishSaveResult Finish(bool verify) => _handle.Borrow(token =>
    {
        var finish = (delegate* unmanaged[Cdecl]<ulong, uint, khaoz_tiles_save_reply*, int>)Exports.Value.Finish;
        var mode = verify ? KHAOZ_TILES_FINISH_VERIFY : KHAOZ_TILES_FINISH_REPAIR;
        khaoz_tiles_save_reply reply;
        int status = finish(token, (uint)mode, &reply);
        TileNativeRefusal.ThrowIfFileFailed(status, reply.refusal, TileWorldFile.ManifestPath(Directory),
            preferNativeSource: true);
        if (reply.outcome != (uint)KHAOZ_TILES_SAVE_SAVED)
            throw new InvalidDataException("Native tiles returned an unsupported save recovery result.");
        return new TileWorldFinishSaveResult(checked((int)reply.promoted), checked((int)reply.removed));
    });

    private static (nint Lock, nint Finish) LoadExports()
    {
        nint library = NativeLibraryGate.Require();
        if (NativeLibrary.TryGetExport(library, "khaoz_tiles_lock_world", out nint acquire) &&
            NativeLibrary.TryGetExport(library, "khaoz_tiles_finish_save", out nint finish))
            return (acquire, finish);
        throw new NativeLibraryUnavailableException(NativeLibraryGate.Probe() with { Status = NativeProbeStatus.MissingExport });
    }

    public void Dispose() => _handle.Dispose();
}
