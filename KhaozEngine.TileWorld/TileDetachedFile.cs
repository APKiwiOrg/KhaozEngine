using System;
using System.IO;
using System.Text.Json;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_tiles_file_data_kind;

namespace KhaozEngine.TileWorld;

internal static unsafe class TileDetachedFile
{
    internal delegate int Open(khaoz_tiles_file_path* path, ulong* token, khaoz_tiles_refusal* refusal);

    internal static byte[] Read(string path, Open open, khaoz_tiles_file_data_kind kind)
    {
        string absolutePath = Path.GetFullPath(path);
        using var file = new TileFileHandle();
        try
        {
            fixed (char* chars = absolutePath)
            {
                var input = new khaoz_tiles_file_path
                {
                    byte_size = (uint)sizeof(khaoz_tiles_file_path),
                    abi_version = KHAOZ_NATIVE_ABI_VERSION,
                    path = TileManifestCapture.TextView(chars, absolutePath.Length),
                };
                ulong token;
                khaoz_tiles_refusal refusal;
                int status = open(&input, &token, &refusal);
                file.Own(token);
                TileNativeRefusal.ThrowIfDetachedFileFailed(status, refusal, path, absolutePath, kind);
            }
            return file.Read(kind);
        }
        catch (EntryPointNotFoundException)
        {
            throw new NativeLibraryUnavailableException(NativeLibraryGate.Probe() with { Status = NativeProbeStatus.MissingExport });
        }
    }

    internal static JsonException? Diagnose(string path, khaoz_tiles_file_data_kind kind)
    {
        const int MiB = 1024 * 1024;
        bool prefab = kind == KHAOZ_TILES_FILE_PREFAB_ROWS;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!stream.CanSeek) return null;
            long length = stream.Length;
            if (length > (prefab ? 128 * MiB : 64 * MiB)) return null;
            byte[] bytes = GC.AllocateUninitializedArray<byte>((int)length);
            stream.ReadExactly(bytes);
            return stream.Length == length ? TileFileJsonDiagnostic.SyntaxError(bytes, decodeText: !prefab) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or OutOfMemoryException)
        {
            return null;
        }
    }
}
