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
            TileFileHandle.RequireExports();
            fixed (char* path = absoluteDirectory)
            {
                var input = TileFileHandle.PathView(path, absoluteDirectory.Length);
                ulong token;
                khaoz_tiles_refusal refusal;
                int status = khaoz_tiles_capture_world(&input, &token, &refusal);
                _capture.Own(token);
                TileNativeRefusal.ThrowIfFileFailed(status, refusal, _sourceName);
            }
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

    internal TileLoadedManifest Open(TileWorldLoadOptions? options, bool trackSaveState = false)
    {
        byte[]? migrated = options is not null && options.Migrations.Count != 0
            ? TileManifestMigration.Prepare(ReadOriginalText(), _sourceName, options)
            : null;
        return _capture.Borrow(token => Open(token, migrated, trackSaveState));
    }

    private unsafe TileLoadedManifest Open(ulong capture, byte[]? migrated, bool trackSaveState)
    {
        var world = new TileFileHandle();
        bool retained = false;
        try
        {
            var opened = Open(capture, migrated, world, out var info);
            if (!trackSaveState) return opened;
            var manifest = new TileSavedManifest(info.revision, opened.Rows, world);
            retained = true;
            return opened with { Folder = new(info.folder), SavedManifest = manifest };
        }
        finally
        {
            if (!retained) world.Dispose();
        }
    }

    private unsafe TileLoadedManifest Open(ulong capture, byte[]? migrated, TileFileHandle world,
        out khaoz_tiles_file_world_info openedInfo)
    {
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
            TileNativeRefusal.ThrowIfManifestOpenFailed(status, refusal, _sourceName, migrated is null ? _capture : null);
        }

        var rows = TileManifestRows.Decode(world.Read(KHAOZ_TILES_FILE_MANIFEST_ROWS));
        if (rows.Manifest.Regions.Count != info.region_count || rows.Manifest.PlaneCount != info.plane_count ||
            info.revision.state != (uint)khaoz_tiles_file_revision_state.KHAOZ_TILES_REVISION_PRESENT)
            throw new InvalidDataException("Native tiles returned inconsistent world data.");
        openedInfo = info;
        return new(rows, Convert.ToHexStringLower(info.revision.digest.bytes));
    }

    public void Dispose() => _capture.Dispose();
}

internal readonly record struct TileLoadedManifest(TileManifestRows Rows, string Revision,
    TileFolderId Folder = default, TileSavedManifest? SavedManifest = null);
