using System;
using System.IO;
using System.Security.Cryptography;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_tiles_file_data_kind;

namespace KhaozEngine.TileWorld;

internal sealed class TileManifestCapture : IDisposable
{
    private readonly TileFileHandle _capture = new();
    private readonly string _sourceName;
    private byte[]? _original;

    private unsafe TileManifestCapture(string directory, string absoluteDirectory)
    {
        _sourceName = TileWorldFile.ManifestPath(directory);
        try
        {
            fixed (char* path = absoluteDirectory)
            {
                var input = new khaoz_tiles_file_path
                {
                    byte_size = (uint)sizeof(khaoz_tiles_file_path),
                    abi_version = KHAOZ_NATIVE_ABI_VERSION,
                    path = TextView(path, absoluteDirectory.Length),
                };
                ulong token;
                khaoz_tiles_refusal refusal;
                int status = khaoz_tiles_capture_world(&input, &token, &refusal);
                _capture.Own(token);
                TileNativeRefusal.ThrowIfFileFailed(status, refusal, _sourceName);
            }
        }
        catch (EntryPointNotFoundException)
        {
            _capture.Dispose();
            throw new NativeLibraryUnavailableException(NativeLibraryGate.Probe() with { Status = NativeProbeStatus.MissingExport });
        }
        catch
        {
            _capture.Dispose();
            throw;
        }
    }

    internal static TileManifestCapture Read(string directory, string absoluteDirectory) => new(directory, absoluteDirectory);

    private byte[] Original => _original ??= _capture.Read(KHAOZ_TILES_FILE_MANIFEST_BYTES);

    internal string ReadOriginalText()
    {
        using var reader = new StreamReader(new MemoryStream(Original, writable: false));
        return reader.ReadToEnd();
    }

    internal string ReadRevision() => Convert.ToHexStringLower(SHA256.HashData(Original));

    internal TileLoadedManifest Open(TileWorldLoadOptions? options)
    {
        byte[]? migrated = options is not null && options.Migrations.Count != 0
            ? TileManifestMigration.Prepare(ReadOriginalText(), _sourceName, options)
            : null;
        return _capture.Borrow(token => Open(token, migrated));
    }

    private unsafe TileLoadedManifest Open(ulong capture, byte[]? migrated)
    {
        using var world = new TileFileHandle();
        khaoz_tiles_file_world_info info;
        fixed (byte* text = migrated)
        {
            var input = new khaoz_tiles_byte_view
            {
                byte_size = (uint)sizeof(khaoz_tiles_byte_view),
                abi_version = KHAOZ_NATIVE_ABI_VERSION,
                bytes = text,
                count = (uint)(migrated?.Length ?? 0),
            };
            ulong token;
            khaoz_tiles_refusal refusal;
            int status = khaoz_tiles_open_world(capture, migrated is null ? null : &input, &token, &info, &refusal);
            world.Own(token);
            TileNativeRefusal.ThrowIfFileFailed(status, refusal, _sourceName);
        }

        var rows = TileManifestRows.Decode(world.Read(KHAOZ_TILES_FILE_MANIFEST_ROWS));
        if (rows.Manifest.Regions.Count != info.region_count || rows.Manifest.PlaneCount != info.plane_count ||
            info.revision.state != (uint)khaoz_tiles_file_revision_state.KHAOZ_TILES_REVISION_PRESENT)
            throw new InvalidDataException("Native tiles returned inconsistent world data.");
        return new(rows, Convert.ToHexStringLower(info.revision.digest.bytes));
    }

    internal static unsafe khaoz_tiles_text_view TextView(char* text, int length) =>
        new() { units = (ushort*)text, count = (uint)length, present = 1 };

    public void Dispose() => _capture.Dispose();
}

internal readonly record struct TileLoadedManifest(TileManifestRows Rows, string Revision);
