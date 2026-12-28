using System.IO;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_tiles_refusal_family;

namespace KhaozEngine.TileWorld;

internal static unsafe class TileNativePrefabSave
{
    internal static void Save(TilePrefab prefab, string source, string destination)
    {
        TileFileHandle.RequireExports();
        byte[] rows = TileFileWriter.EncodePrefab(prefab);
        khaoz_tiles_save_reply reply = default;
        int status;
        fixed (char* path = destination)
        fixed (byte* data = rows)
        {
            var file = TileFileHandle.PathView(path, destination.Length);
            var input = new khaoz_tiles_byte_view
            {
                byte_size = (uint)sizeof(khaoz_tiles_byte_view), abi_version = KHAOZ_NATIVE_ABI_VERSION,
                bytes = data, count = (uint)rows.Length,
            };
            status = khaoz_tiles_save_prefab(&file, &input, &reply);
        }
        var outcome = (TileWorldSaveOutcome)reply.outcome;
        string directory = Path.GetDirectoryName(destination) ?? destination;
        try
        {
            if (reply.refusal.family == (byte)KHAOZ_TILES_FAMILY_WRITE)
                TileFileWriter.ThrowIfRefused(status, reply.refusal);
            TileNativeRefusal.ThrowIfFileFailed(status, reply.refusal, source);
        }
        catch (TileWorldException error)
        {
            throw error.WithSaveResult(error.Message, directory, outcome);
        }
        if (outcome == TileWorldSaveOutcome.Saved) return;
        throw new TileWorldException(TileWorldRefusal.WorldSaveIoFailed,
            $"{TileRefusalDetails.Location(source)}: the prefab save ended with {outcome}.")
        { SourceName = source, WorldDirectory = directory, SaveOutcome = outcome };
    }
}
