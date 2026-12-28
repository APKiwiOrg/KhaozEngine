using System;
using System.IO;
using System.Text.Json;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_tiles_file_data_kind;

namespace KhaozEngine.TileWorld;

internal static unsafe class TileDetachedFile
{
    internal delegate int Open(khaoz_tiles_file_path* path, ulong* token, khaoz_tiles_refusal* refusal);

    internal static byte[] Read(string path, Open open, khaoz_tiles_file_data_kind kind)
    {
        string absolutePath = Path.GetFullPath(path);
        TileFileHandle.RequireExports();
        using var file = new TileFileHandle();
        fixed (char* chars = absolutePath)
        {
            var input = TileFileHandle.PathView(chars, absolutePath.Length);
            ulong token;
            khaoz_tiles_refusal refusal;
            int status = open(&input, &token, &refusal);
            file.Own(token);
            TileNativeRefusal.ThrowIfDetachedFileFailed(status, refusal, path, absolutePath, kind);
        }
        return file.Read(kind);
    }

    internal static JsonException? Diagnose(string path, khaoz_tiles_file_data_kind kind, string? field)
    {
        const int MiB = 1024 * 1024;
        bool prefab = kind == KHAOZ_TILES_FILE_PREFAB_ROWS;
        JsonException? diagnostic = null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!stream.CanSeek) return null;
            long length = stream.Length;
            if (length > (prefab ? 128 * MiB : 64 * MiB)) return null;
            byte[] bytes = GC.AllocateUninitializedArray<byte>((int)length);
            stream.ReadExactly(bytes);
            if (stream.Length != length) return null;
            if (prefab)
                TilePrefabFile.ReadJsonForDiagnosis(bytes);
            else
            {
                using var reader = new StreamReader(new MemoryStream(bytes, writable: false));
                _ = TileWorldCatalogs.LoadJson(reader.ReadToEnd(), path);
            }
        }
        catch (JsonException error) when (prefab)
        {
            diagnostic = error;
        }
        catch (TileWorldException error) when (!prefab && error.Reason == TileWorldRefusal.CatalogJsonMalformed &&
            error.InnerException is JsonException json)
        {
            diagnostic = json;
        }
        catch (Exception)
        {
            return null;
        }
        return diagnostic?.Path == field ? diagnostic : null;
    }
}
