using System.IO;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_write_reason;

namespace KhaozEngine.TileWorld;

internal static unsafe class TileNativePrefabSave
{
    internal static void Save(TilePrefab prefab, string source, string destination)
    {
        var outcome = TileWorldSaveOutcome.Refused;
        string directory = Path.GetDirectoryName(destination) ?? destination;
        try
        {
            TilePrefabFile.CheckWriteLimits(prefab, source);
            var reply = Publish(prefab, destination, out int status);
            outcome = (TileWorldSaveOutcome)reply.outcome;
            TileNativeRefusal.ThrowIfPrefabSaveFailed(status, reply.refusal, source);
        }
        catch (TileWriteRefusedException error) when (error.Reason == (uint)KHAOZ_TILES_WRITE_PREFAB_PLANES_MISSING)
        {
            throw MissingPlanes(prefab, source, directory, error);
        }
        catch (TileNativeOperationException error)
        {
            var reason = error.Status == KHAOZ_ERROR_INVALID_ARGUMENT
                ? TileWorldRefusal.PrefabJsonMalformed : TileWorldRefusal.WorldSaveIoFailed;
            throw new TileWorldException(reason,
                $"{TileRefusalDetails.Location(source)}: cannot save the prefab. {TileRefusalDetails.Reason(error)}", error)
            { SourceName = source, WorldDirectory = directory, SaveOutcome = outcome };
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

    private static khaoz_tiles_save_reply Publish(TilePrefab prefab, string destination, out int status)
    {
        TileFileHandle.RequireExports();
        byte[] rows = TileFileWriter.EncodePrefab(prefab);
        khaoz_tiles_save_reply reply = default;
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
        return reply;
    }

    private static TileWorldException MissingPlanes(TilePrefab prefab, string source, string directory, TileWriteRefusedException error)
    {
        var reason = prefab.Width < 1 || prefab.Height < 1 ? TileWorldRefusal.PrefabSizeNonPositive :
            prefab.PlaneCount < 1 ? TileWorldRefusal.PrefabPlaneCountNonPositive : TileWorldRefusal.PrefabPlaneCountMismatch;
        return new TileWorldException(reason, $"{TileRefusalDetails.Location(source)}: the prefab has no planes list.", error)
        {
            SourceName = source, WorldDirectory = directory, SaveOutcome = TileWorldSaveOutcome.Refused, PrefabName = prefab.Name,
            Width = reason == TileWorldRefusal.PrefabSizeNonPositive ? prefab.Width : null,
            Height = reason == TileWorldRefusal.PrefabSizeNonPositive ? prefab.Height : null,
            PlaneCount = reason == TileWorldRefusal.PrefabPlaneCountNonPositive ? prefab.PlaneCount : null,
            ExpectedPlaneCount = reason == TileWorldRefusal.PrefabPlaneCountMismatch ? prefab.PlaneCount : null,
            ActualPlaneCount = reason == TileWorldRefusal.PrefabPlaneCountMismatch ? 0 : null,
        };
    }
}
