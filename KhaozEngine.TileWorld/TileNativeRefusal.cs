using System;
using System.IO;
using System.Text.Json;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_refusal_family;
using static KhaozEngine.Native.Interop.khaoz_tiles_refusal_field;
using static KhaozEngine.Native.Interop.khaoz_tiles_file_data_kind;
using static KhaozEngine.Native.Interop.khaoz_tiles_scalar_presence;

namespace KhaozEngine.TileWorld;

internal sealed class TileAdmissionException(khaoz_tiles_admission_reason reason) :
    InvalidOperationException($"Native tiles refused admission ({reason}).")
{
    public khaoz_tiles_admission_reason Reason { get; } = reason;
    public RegionCoord? Region { get; init; }
    public int? Plane { get; init; }
    public string? Field { get; init; }
}

internal sealed class TileNativeOperationException(int status, khaoz_tiles_refusal refusal) :
    InvalidOperationException($"Native tile file operation failed ({(khaoz_status_code)status}).")
{
    internal khaoz_status_code Status { get; } = (khaoz_status_code)status;
    internal khaoz_tiles_refusal_family? Family { get; } = refusal.present == 1 ? (khaoz_tiles_refusal_family)refusal.family : null;
    internal khaoz_tiles_input_failure? Reason { get; } =
        refusal.family == (byte)KHAOZ_TILES_FAMILY_INPUT_CONTRACT && refusal.has_reason == 1
            ? (khaoz_tiles_input_failure)refusal.reason : null;
}

internal static class TileNativeRefusal
{
    internal static void ThrowIfFailed(int status, in khaoz_tiles_refusal value) => Check(status, value, fileOperation: false);

    internal static void ThrowIfFileFailed(int status, in khaoz_tiles_refusal value) => Check(status, value, fileOperation: true);

    internal static void ThrowIfFileFailed(int status, in khaoz_tiles_refusal value, string sourceName,
        RegionCoord? requestedRegion = null) => Check(status, value, fileOperation: true, sourceName, requestedRegion);

    internal static void ThrowIfSaveFailed(int status, in khaoz_tiles_refusal value, TileSaveLock lease) =>
        Check(status, value, fileOperation: true, TileWorldFile.ManifestPath(lease.Directory), saveLease: lease, writingFile: true);

    internal static void ThrowIfPrefabSaveFailed(int status, in khaoz_tiles_refusal value, string sourceName) =>
        Check(status, value, fileOperation: true, sourceName, detachedKind: KHAOZ_TILES_FILE_PREFAB_ROWS, writingFile: true);

    internal static void ThrowIfDetachedFileFailed(int status, in khaoz_tiles_refusal value, string sourceName,
        string absolutePath, khaoz_tiles_file_data_kind kind) =>
        Check(status, value, fileOperation: true, sourceName, diagnosticPath: absolutePath, detachedKind: kind);

    internal static void ThrowIfManifestOpenFailed(int status, in khaoz_tiles_refusal value, string sourceName,
        TileFileHandle? originalCapture) =>
        Check(status, value, fileOperation: true, sourceName, diagnosticCapture: originalCapture);

    private static void Check(int status, in khaoz_tiles_refusal value, bool fileOperation,
        string? sourceName = null, RegionCoord? requestedRegion = null, string? diagnosticPath = null,
        khaoz_tiles_file_data_kind detachedKind = default, TileFileHandle? diagnosticCapture = null, TileSaveLock? saveLease = null,
        bool writingFile = false)
    {
        using TileStoreHandle? detail = value.detail == 0
            ? null
            : TileStoreHandle.AdoptRefusalDetail(value.detail);
        if (status != (int)KHAOZ_OK)
        {
            if (sourceName is not null && status == (int)KHAOZ_ERROR_OUT_OF_MEMORY)
                throw new OutOfMemoryException($"{sourceName}: native tile file operation ran out of memory.");
            if (fileOperation) throw new TileNativeOperationException(status, value);
            if (status == (int)KHAOZ_ERROR_OUT_OF_MEMORY) throw new OutOfMemoryException();
            throw new InvalidOperationException($"Native tiles operation returned {(khaoz_status_code)status}.");
        }
        if (value.present == 0) return;
        if (value.present != 1 || value.has_reason != 1)
            throw new InvalidOperationException("Native tiles returned an unsupported refusal record.");

        if (value.family == (byte)KHAOZ_TILES_FAMILY_ADMISSION)
        {
            var code = (khaoz_tiles_admission_reason)value.reason;
            if (!Enum.IsDefined(code) || (code == khaoz_tiles_admission_reason.KHAOZ_TILES_UNCOVERED_FIELD) != (detail is not null))
                throw new InvalidOperationException("Invalid tiles admission refusal.");
            throw new TileAdmissionException(code)
            {
                Region = Has(value, KHAOZ_TILES_HAS_REGION) ? new RegionCoord(value.rx, value.rz) : null,
                Plane = Has(value, KHAOZ_TILES_HAS_PLANE) ? value.plane : null,
                Field = detail?.Borrow(ReadField),
            };
        }
        if (value.family == (byte)KHAOZ_TILES_FAMILY_INPUT_CONTRACT)
        {
            var fields = detail?.Borrow(TileRefusalDetails.Read) ?? TileRefusalDetails.Empty;
            var code = (khaoz_tiles_input_failure)value.reason;
            Exception cause = code switch
            {
                khaoz_tiles_input_failure.KHAOZ_TILES_DUPLICATE_ROOT => new ArgumentException("The manifest has a repeated root key.", "key"),
                khaoz_tiles_input_failure.KHAOZ_TILES_ARGUMENT_NULL => new ArgumentNullException(fields.Text(KHAOZ_TILES_FIELD_FIELD)),
                khaoz_tiles_input_failure.KHAOZ_TILES_ARGUMENT_OUT_OF_RANGE => new ArgumentOutOfRangeException(fields.Text(KHAOZ_TILES_FIELD_FIELD)),
                khaoz_tiles_input_failure.KHAOZ_TILES_NULL_REFERENCE when sourceName is not null => new NullReferenceException(),
                khaoz_tiles_input_failure.KHAOZ_TILES_UNICODE_DECODE when sourceName is not null => new InvalidOperationException("A JSON string has invalid encoding."),
                khaoz_tiles_input_failure.KHAOZ_TILES_INVALID_OPERATION when sourceName is not null => new InvalidOperationException("The region's exclusive edge is outside the signed 32-bit coordinate domain."),
                khaoz_tiles_input_failure.KHAOZ_TILES_NULL_REFERENCE or
                khaoz_tiles_input_failure.KHAOZ_TILES_UNICODE_DECODE or
                khaoz_tiles_input_failure.KHAOZ_TILES_INVALID_OPERATION => new TileNativeOperationException(status, value),
                _ => throw new InvalidDataException("Unknown tile input refusal reason."),
            };
            if (sourceName is null || code == khaoz_tiles_input_failure.KHAOZ_TILES_ARGUMENT_OUT_OF_RANGE) throw cause;
            var reason = detachedKind switch
            {
                KHAOZ_TILES_FILE_PREFAB_ROWS => TileWorldRefusal.PrefabJsonMalformed,
                KHAOZ_TILES_FILE_CATALOG_ROWS => TileWorldRefusal.CatalogJsonMalformed,
                _ when requestedRegion is not null => TileWorldRefusal.RegionJsonMalformed,
                _ => TileWorldRefusal.ManifestJsonMalformed,
            };
            string location = TileRefusalDetails.Location(sourceName);
            if (requestedRegion is { } coord) location += $": region {coord}";
            throw new TileWorldException(reason, $"{location}: malformed tile file. {TileRefusalDetails.Preview(cause.Message)}", cause)
            { SourceName = sourceName, Region = requestedRegion, Field = fields.Text(KHAOZ_TILES_FIELD_FIELD) };
        }
        if (writingFile && value.family == (byte)KHAOZ_TILES_FAMILY_WRITE)
        {
            var fields = detail?.Borrow(TileRefusalDetails.Read) ?? TileRefusalDetails.Empty;
            throw new TileWriteRefusedException(value.reason)
            {
                Region = Has(value, KHAOZ_TILES_HAS_REGION) ? new RegionCoord(value.rx, value.rz) : null,
                Plane = Has(value, KHAOZ_TILES_HAS_PLANE) ? value.plane : null,
                ObjectId = Has(value, KHAOZ_TILES_HAS_OBJECT_ID) ? value.object_id : null,
                Field = fields.Text(KHAOZ_TILES_FIELD_FIELD),
            };
        }
        if (value.family != (byte)KHAOZ_TILES_FAMILY_WORLD || !Enum.IsDefined((TileWorldRefusal)value.reason))
            throw new InvalidOperationException("Native tiles returned an unknown world refusal reason.");
        var worldReason = (TileWorldRefusal)value.reason;
        bool counts = worldReason == TileWorldRefusal.RegionPlaneCountMismatch;
        bool collider = worldReason == TileWorldRefusal.ColliderCollisionHeightMissing;
        if (!fileOperation && (counts || collider) != (detail is not null))
            throw new InvalidOperationException("Native tiles returned an unsupported world refusal detail.");
        var worldFields = detail?.Borrow(TileRefusalDetails.Read) ?? TileRefusalDetails.Empty;
        var diagnostic = worldReason switch
        {
            TileWorldRefusal.ManifestJsonMalformed when diagnosticCapture is not null => DiagnoseManifest(diagnosticCapture),
            TileWorldRefusal.PrefabJsonMalformed or TileWorldRefusal.CatalogJsonMalformed when diagnosticPath is not null =>
                TileDetachedFile.Diagnose(diagnosticPath, detachedKind, worldFields.Text(KHAOZ_TILES_FIELD_FIELD)),
            _ => null,
        };
        if (saveLease is not null && worldFields.Text(KHAOZ_TILES_FIELD_SOURCE) is { } nativeSource)
        {
            string relative = Path.GetRelativePath(saveLease.AbsoluteDirectory, nativeSource);
            sourceName = relative == "." ? saveLease.Directory : Path.Combine(saveLease.Directory, relative);
        }
        var refusal = worldFields.World(value, sourceName, diagnostic, diagnosticPath);
        if (counts && (refusal.ActualPlaneCount is null || refusal.ExpectedPlaneCount is null))
            throw new InvalidOperationException("Native tiles returned a plane count refusal without its counts.");
        if (collider && (refusal.CollisionKind is null || refusal.ObjectId is null || refusal.Tile is null))
            throw new InvalidOperationException("Native tiles returned a collision height refusal without its owner.");
        throw refusal;
    }

    private static JsonException? DiagnoseManifest(TileFileHandle capture)
    {
        try { return TileFileJsonDiagnostic.SyntaxError(capture.Read(KHAOZ_TILES_FILE_MANIFEST_BYTES), decodeText: true); }
        catch (Exception error) when (error is IOException or OutOfMemoryException) { return null; }
    }

    internal static string ReadField(ulong token)
    {
        try { return TileRefusalDetails.ReadAdmissionField(token); }
        catch (InvalidDataException error) { throw new InvalidOperationException("Invalid tile admission refusal detail.", error); }
    }

    internal static bool Has(in khaoz_tiles_refusal value, khaoz_tiles_scalar_presence flag) =>
        (value.scalar_presence & (ulong)flag) != 0;
}
