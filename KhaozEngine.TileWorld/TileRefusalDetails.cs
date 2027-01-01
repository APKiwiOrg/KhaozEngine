using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using KhaozEngine.Content;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_refusal_field;
using static KhaozEngine.Native.Interop.khaoz_tiles_scalar_presence;
using static KhaozEngine.Native.Interop.khaoz_tiles_wire_type;

namespace KhaozEngine.TileWorld;

internal sealed class TileRefusalDetails
{
    private const int MaxSchemaFindings = 1_000;
    internal static readonly TileRefusalDetails Empty = new();
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly Dictionary<khaoz_tiles_refusal_field, Field> _fields = [];

    private readonly record struct Field(khaoz_tiles_wire_type Type, bool Present, ReadOnlyMemory<byte> Bytes);

    internal static unsafe TileRefusalDetails Read(ulong token)
    {
        uint size;
        if (khaoz_tiles_read_refusal(token, null, 0, &size) != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY ||
            size < sizeof(uint) || size > Array.MaxLength)
            throw new InvalidDataException("Unreadable tile refusal detail.");
        var bytes = new byte[size];
        uint written;
        fixed (byte* dst = bytes)
            if (khaoz_tiles_read_refusal(token, dst, size, &written) != (int)KHAOZ_OK || written != size)
                throw new InvalidDataException("Unreadable tile refusal detail.");

        var detail = new TileRefusalDetails();
        ReadOnlyMemory<byte> data = bytes.AsMemory(sizeof(uint));
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        if (count > (uint)data.Length / 8) throw InvalidDetail();
        for (uint i = 0; i < count; i++)
        {
            if (data.Length < 8) throw InvalidDetail();
            var header = data.Span;
            var tag = (khaoz_tiles_refusal_field)BinaryPrimitives.ReadUInt16LittleEndian(header);
            var type = (khaoz_tiles_wire_type)header[2];
            byte present = header[3];
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
            data = data[8..];
            if (!Enum.IsDefined(tag) || !Enum.IsDefined(type) || present > 1 || length > (uint)data.Length ||
                (present == 0 && length != 0) || !detail._fields.TryAdd(tag, new(type, present == 1, data[..(int)length])))
                throw InvalidDetail();
            data = data[(int)length..];
        }
        if (!data.IsEmpty) throw InvalidDetail();
        return detail;
    }

    internal static string ReadAdmissionField(ulong token)
    {
        var details = Read(token);
        if (details._fields.Count != 1 ||
            !details.TryField(KHAOZ_TILES_FIELD_FIELD, KHAOZ_TILES_WIRE_UTF8, out var bytes) || bytes.IsEmpty)
            throw InvalidDetail();
        return Utf8.GetString(bytes.Span);
    }

    private static InvalidDataException InvalidDetail() => new("Invalid tile refusal detail.");

    private bool TryField(khaoz_tiles_refusal_field tag, khaoz_tiles_wire_type type, out ReadOnlyMemory<byte> bytes)
    {
        bytes = default;
        if (!_fields.TryGetValue(tag, out var field) || !field.Present) return false;
        int width = type switch
        {
            KHAOZ_TILES_WIRE_BOOL => 1,
            KHAOZ_TILES_WIRE_U16 => sizeof(ushort),
            KHAOZ_TILES_WIRE_I32 or KHAOZ_TILES_WIRE_F32 => sizeof(int),
            KHAOZ_TILES_WIRE_I64 or KHAOZ_TILES_WIRE_REGION_COORD => 2 * sizeof(int),
            KHAOZ_TILES_WIRE_TILE_COORD => 3 * sizeof(int),
            _ => 0,
        };
        if (field.Type != type || (width != 0 && field.Bytes.Length != width)) throw InvalidDetail();
        bytes = field.Bytes;
        return true;
    }

    internal string? Text(khaoz_tiles_refusal_field tag)
    {
        if (!_fields.TryGetValue(tag, out var field) || !field.Present) return null;
        var bytes = field.Bytes;
        if (field.Type == KHAOZ_TILES_WIRE_UTF8) return Utf8.GetString(bytes.Span);
        if (field.Type != KHAOZ_TILES_WIRE_RAW_UTF16_LE || (bytes.Length & 1) != 0) throw InvalidDetail();
        return string.Create(bytes.Length / 2, bytes, static (chars, raw) =>
        {
            for (int i = 0; i < chars.Length; i++)
                chars[i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(raw.Span[(2 * i)..]);
        });
    }

    private int? Int(khaoz_tiles_refusal_field tag) =>
        TryField(tag, KHAOZ_TILES_WIRE_I32, out var bytes) ? BinaryPrimitives.ReadInt32LittleEndian(bytes.Span) : null;

    private float? Float(khaoz_tiles_refusal_field tag) =>
        TryField(tag, KHAOZ_TILES_WIRE_F32, out var bytes) ? BinaryPrimitives.ReadSingleLittleEndian(bytes.Span) : null;

    private long? Long(khaoz_tiles_refusal_field tag) =>
        TryField(tag, KHAOZ_TILES_WIRE_I64, out var bytes) ? BinaryPrimitives.ReadInt64LittleEndian(bytes.Span) : null;

    private ushort? Material(khaoz_tiles_refusal_field tag) =>
        TryField(tag, KHAOZ_TILES_WIRE_U16, out var bytes) ? BinaryPrimitives.ReadUInt16LittleEndian(bytes.Span) : null;

    private bool? Flag(khaoz_tiles_refusal_field tag) =>
        TryField(tag, KHAOZ_TILES_WIRE_BOOL, out var bytes) ? bytes.Span[0] != 0 : null;

    private delegate T Decode<T>(ref TileManifestRows.Reader row);

    private T[]? Rows<T>(khaoz_tiles_refusal_field tag, Decode<T> decode)
    {
        if (!TryField(tag, KHAOZ_TILES_WIRE_ROWS, out var bytes)) return null;
        var data = bytes.Span;
        uint count = ReadWord(ref data);
        if (count > (uint)data.Length / sizeof(uint)) throw InvalidDetail();
        var rows = new T[count];
        for (int i = 0; i < rows.Length; i++)
        {
            uint length = ReadWord(ref data);
            if (length > (uint)data.Length) throw InvalidDetail();
            var row = new TileManifestRows.Reader(data[..(int)length]);
            rows[i] = decode(ref row);
            row.End();
            data = data[(int)length..];
        }
        if (!data.IsEmpty) throw InvalidDetail();
        return rows;
    }

    private static uint ReadWord(ref ReadOnlySpan<byte> data)
    {
        if (data.Length < sizeof(uint)) throw InvalidDetail();
        uint word = BinaryPrimitives.ReadUInt32LittleEndian(data);
        data = data[sizeof(uint)..];
        return word;
    }

    private Exception? Cause(int? plane, string? path)
    {
        if (!TryField(KHAOZ_TILES_FIELD_INNER_CAUSE, KHAOZ_TILES_WIRE_ROWS, out var payload)) return null;
        var cause = payload.Span;
        if (cause.Length != 13 || BinaryPrimitives.ReadUInt32LittleEndian(cause) != 1 ||
            BinaryPrimitives.ReadUInt32LittleEndian(cause[4..]) != 5) throw new InvalidDataException();
        var reason = (TileWorldRefusal)BinaryPrimitives.ReadInt32LittleEndian(cause[9..]);
        return cause[8] switch
        {
            1 => new JsonException("Invalid tile JSON.", Text(KHAOZ_TILES_FIELD_FIELD), null, null),
            2 => new TileFoliageArgumentException(reason, "Invalid foliage.", Text(KHAOZ_TILES_FIELD_PARAM_NAME))
            {
                Plane = plane,
                ExpectedCount = Long(KHAOZ_TILES_FIELD_FOLIAGE_EXPECTED_COUNT),
                LayerId = Text(KHAOZ_TILES_FIELD_LAYER_ID),
                LayerIndex = Int(KHAOZ_TILES_FIELD_LAYER_INDEX),
                PlaneCount = Int(KHAOZ_TILES_FIELD_PLANE_COUNT),
                OriginX = Float(KHAOZ_TILES_FIELD_ORIGIN_X),
                OriginZ = Float(KHAOZ_TILES_FIELD_ORIGIN_Z),
                CellSize = Float(KHAOZ_TILES_FIELD_CELL_SIZE),
                Width = Int(KHAOZ_TILES_FIELD_WIDTH),
                Height = Int(KHAOZ_TILES_FIELD_HEIGHT),
                SampleCount = Long(KHAOZ_TILES_FIELD_SAMPLE_COUNT),
                MaximumSampleCount = Int(KHAOZ_TILES_FIELD_MAXIMUM_SAMPLE_COUNT),
                ActualCount = Int(KHAOZ_TILES_FIELD_ACTUAL_COUNT),
                Spacing = Float(KHAOZ_TILES_FIELD_SPACING),
                ScaleMin = Float(KHAOZ_TILES_FIELD_SCALE_MIN),
                ScaleMax = Float(KHAOZ_TILES_FIELD_SCALE_MAX),
                RootOffset = Float(KHAOZ_TILES_FIELD_ROOT_OFFSET),
                DoorClearance = Float(KHAOZ_TILES_FIELD_DOOR_CLEARANCE),
                EdgeFade = Float(KHAOZ_TILES_FIELD_EDGE_FADE),
                ArchetypeCount = Int(KHAOZ_TILES_FIELD_ARCHETYPE_COUNT),
                ArchetypeId = Text(KHAOZ_TILES_FIELD_ARCHETYPE_ID),
                ArchetypeIndex = Int(KHAOZ_TILES_FIELD_ARCHETYPE_INDEX),
                Weight = Float(KHAOZ_TILES_FIELD_WEIGHT),
                TotalWeight = Float(KHAOZ_TILES_FIELD_TOTAL_WEIGHT),
                MaterialId = Material(KHAOZ_TILES_FIELD_MATERIAL_ID),
            },
            3 => new TileClearanceArgumentException(reason, "Invalid clearance.", Text(KHAOZ_TILES_FIELD_PARAM_NAME))
            {
                MeshRoot = Text(KHAOZ_TILES_FIELD_MESH_ROOT),
                CellSize = Float(KHAOZ_TILES_FIELD_CELL_SIZE),
                Minimum = Float(KHAOZ_TILES_FIELD_MINIMUM),
                Maximum = Float(KHAOZ_TILES_FIELD_MAXIMUM),
                WaiverTag = Text(KHAOZ_TILES_FIELD_WAIVER_TAG),
                RuleName = Text(KHAOZ_TILES_FIELD_RULE_NAME),
                RuleCount = Int(KHAOZ_TILES_FIELD_RULE_COUNT),
                RuleIndex = Int(KHAOZ_TILES_FIELD_RULE_INDEX),
                Field = Text(KHAOZ_TILES_FIELD_FIELD),
                Tolerance = Float(KHAOZ_TILES_FIELD_TOLERANCE),
                TagCount = Int(KHAOZ_TILES_FIELD_TAG_COUNT),
                TagIndex = Int(KHAOZ_TILES_FIELD_TAG_INDEX),
                Tag = Text(KHAOZ_TILES_FIELD_TAG),
            },
            4 => new ArgumentNullException(Text(KHAOZ_TILES_FIELD_PARAM_NAME)),
            5 => new FormatException(),
            7 => new FileNotFoundException("The tile file was not found.", path),
            8 => new DirectoryNotFoundException($"{Location(path)}: tile file directory was not found."),
            9 => new UnauthorizedAccessException($"{Location(path)}: access to the tile file was denied."),
            10 => FileIoCause(path, Long(KHAOZ_TILES_FIELD_FILE_SYSTEM_ERROR)),
            11 => new EndOfStreamException($"{Location(path)}: the tile file ended before all bytes were read."),
            _ => throw new InvalidDataException(),
        };
    }

    private static IOException FileIoCause(string? path, long? systemError)
    {
        if (systemError is null) return new IOException($"{Location(path)}: could not read the tile file.");

        int code = unchecked((int)systemError.Value);
        bool windows = OperatingSystem.IsWindows();
        int nameTooLong = windows ? 206 : OperatingSystem.IsMacOS() ? 63 : 36;
        string message = $"{Location(path)}: {Marshal.GetPInvokeErrorMessage(code)}";
        if (code == nameTooLong) return new PathTooLongException(message);

        int hresult = windows ? unchecked((int)0x80070000) | code : code;
        return new IOException(message, hresult);
    }

    internal TileWorldException World(in khaoz_tiles_refusal error, string? logicalSource = null,
        JsonException? diagnostic = null, string? absolutePath = null)
    {
        var reason = (TileWorldRefusal)error.reason;
        int? plane = TileNativeRefusal.Has(error, KHAOZ_TILES_HAS_PLANE) ? error.plane : null;
        static int Word(ReadOnlyMemory<byte> data, int offset) => BinaryPrimitives.ReadInt32LittleEndian(data.Span[offset..]);
        string? physicalSource = absolutePath ?? Text(KHAOZ_TILES_FIELD_SOURCE);
        string? source = logicalSource ?? physicalSource;
        RegionCoord? region = TileNativeRefusal.Has(error, KHAOZ_TILES_HAS_REGION) ? new(error.rx, error.rz) : null;
        var cause = Cause(plane, physicalSource ?? source);
        if (diagnostic is not null)
            cause = new JsonException(Preview(diagnostic.Message), Text(KHAOZ_TILES_FIELD_FIELD), diagnostic.LineNumber, diagnostic.BytePositionInLine);
        var findings = Rows(KHAOZ_TILES_FIELD_SCHEMA_FINDINGS, (ref TileManifestRows.Reader row) =>
            new JsonSchemaFinding(row.RequiredText(173), row.RequiredText(174), row.Text(175)));
        string message = Describe(reason, source, region, cause, findings?.Length == MaxSchemaFindings);
        string? firstSource = Text(KHAOZ_TILES_FIELD_FIRST_SOURCE);
        if (logicalSource is not null && firstSource == string.Empty) firstSource = logicalSource;
        return new TileWorldException(reason, message, cause!)
        {
            Region = region,
            Plane = plane,
            ObjectId = TileNativeRefusal.Has(error, KHAOZ_TILES_HAS_OBJECT_ID) ? error.object_id : null,
            ActualRegion = TryField(KHAOZ_TILES_FIELD_ACTUAL_REGION, KHAOZ_TILES_WIRE_REGION_COORD, out var key)
                ? new(Word(key, 0), Word(key, 4)) : null,
            Tile = TryField(KHAOZ_TILES_FIELD_TILE, KHAOZ_TILES_WIRE_TILE_COORD, out var tile)
                ? new(Word(tile, 0), Word(tile, 4), Word(tile, 8)) : null,
            SourceName = source,
            FirstSourceName = firstSource,
            MaterialName = Text(KHAOZ_TILES_FIELD_MATERIAL_NAME),
            CollisionKind = (TileCollisionKind?)Int(KHAOZ_TILES_FIELD_COLLISION_KIND),
            SurfaceIndex = Int(KHAOZ_TILES_FIELD_SURFACE_INDEX),
            CollisionBoxIndex = Int(KHAOZ_TILES_FIELD_COLLISION_BOX_INDEX),
            Value = Float(KHAOZ_TILES_FIELD_VALUE),
            MinField = Text(KHAOZ_TILES_FIELD_MIN_FIELD),
            MaxField = Text(KHAOZ_TILES_FIELD_MAX_FIELD),
            CompanionMaterialId = Material(KHAOZ_TILES_FIELD_COMPANION_MATERIAL_ID),
            CompanionMaterialName = Text(KHAOZ_TILES_FIELD_COMPANION_MATERIAL_NAME),
            FromDegrees = Float(KHAOZ_TILES_FIELD_FROM_DEGREES),
            ToDegrees = Float(KHAOZ_TILES_FIELD_TO_DEGREES),
            FromIsDefault = Flag(KHAOZ_TILES_FIELD_FROM_IS_DEFAULT),
            ToIsDefault = Flag(KHAOZ_TILES_FIELD_TO_IS_DEFAULT),
            SchemaFields = Rows(KHAOZ_TILES_FIELD_SCHEMA_FIELDS, (ref TileManifestRows.Reader row) => row.RequiredText(171)),
            SchemaFindings = findings,
            Field = Text(KHAOZ_TILES_FIELD_FIELD),
            ExpectedHash = Text(KHAOZ_TILES_FIELD_EXPECTED_HASH),
            ActualHash = Text(KHAOZ_TILES_FIELD_ACTUAL_HASH),
            FormatVersion = Int(KHAOZ_TILES_FIELD_FORMAT_VERSION),
            SupportedFormatVersion = Int(KHAOZ_TILES_FIELD_SUPPORTED_FORMAT_VERSION),
            MigrationFrom = Int(KHAOZ_TILES_FIELD_MIGRATION_FROM),
            MigrationTo = Int(KHAOZ_TILES_FIELD_MIGRATION_TO),
            Limit = Long(KHAOZ_TILES_FIELD_LIMIT),
            Actual = Long(KHAOZ_TILES_FIELD_ACTUAL),
            PlaneCount = Int(KHAOZ_TILES_FIELD_PLANE_COUNT),
            TileSize = Float(KHAOZ_TILES_FIELD_TILE_SIZE),
            LayerId = Text(KHAOZ_TILES_FIELD_LAYER_ID),
            ArchetypeId = Text(KHAOZ_TILES_FIELD_ARCHETYPE_ID),
            LayerIndex = Int(KHAOZ_TILES_FIELD_LAYER_INDEX),
            Width = Int(KHAOZ_TILES_FIELD_WIDTH),
            Height = Int(KHAOZ_TILES_FIELD_HEIGHT),
            MaximumSampleCount = Int(KHAOZ_TILES_FIELD_MAXIMUM_SAMPLE_COUNT),
            ActualCount = Int(KHAOZ_TILES_FIELD_ACTUAL_COUNT),
            ExpectedCount = Int(KHAOZ_TILES_FIELD_EXPECTED_COUNT),
            SampleCount = Long(KHAOZ_TILES_FIELD_SAMPLE_COUNT),
            OriginX = Float(KHAOZ_TILES_FIELD_ORIGIN_X),
            OriginZ = Float(KHAOZ_TILES_FIELD_ORIGIN_Z),
            CellSize = Float(KHAOZ_TILES_FIELD_CELL_SIZE),
            Spacing = Float(KHAOZ_TILES_FIELD_SPACING),
            ScaleMin = Float(KHAOZ_TILES_FIELD_SCALE_MIN),
            ScaleMax = Float(KHAOZ_TILES_FIELD_SCALE_MAX),
            RootOffset = Float(KHAOZ_TILES_FIELD_ROOT_OFFSET),
            DoorClearance = Float(KHAOZ_TILES_FIELD_DOOR_CLEARANCE),
            EdgeFade = Float(KHAOZ_TILES_FIELD_EDGE_FADE),
            ArchetypeCount = Int(KHAOZ_TILES_FIELD_ARCHETYPE_COUNT),
            ArchetypeIndex = Int(KHAOZ_TILES_FIELD_ARCHETYPE_INDEX),
            Weight = Float(KHAOZ_TILES_FIELD_WEIGHT),
            TotalWeight = Float(KHAOZ_TILES_FIELD_TOTAL_WEIGHT),
            MaterialId = Material(KHAOZ_TILES_FIELD_MATERIAL_ID),
            MeshRoot = Text(KHAOZ_TILES_FIELD_MESH_ROOT),
            WaiverTag = Text(KHAOZ_TILES_FIELD_WAIVER_TAG),
            RuleName = Text(KHAOZ_TILES_FIELD_RULE_NAME),
            Tag = Text(KHAOZ_TILES_FIELD_TAG),
            Minimum = Float(KHAOZ_TILES_FIELD_MINIMUM),
            Maximum = Float(KHAOZ_TILES_FIELD_MAXIMUM),
            Tolerance = Float(KHAOZ_TILES_FIELD_TOLERANCE),
            RuleCount = Int(KHAOZ_TILES_FIELD_RULE_COUNT),
            RuleIndex = Int(KHAOZ_TILES_FIELD_RULE_INDEX),
            TagCount = Int(KHAOZ_TILES_FIELD_TAG_COUNT),
            TagIndex = Int(KHAOZ_TILES_FIELD_TAG_INDEX),
            MarkerName = Text(KHAOZ_TILES_FIELD_MARKER_NAME),
            PrefabName = Text(KHAOZ_TILES_FIELD_PREFAB_NAME),
            LayerName = Text(KHAOZ_TILES_FIELD_LAYER_NAME),
            ActualPlaneCount = Int(KHAOZ_TILES_FIELD_ACTUAL_PLANE_COUNT),
            ExpectedPlaneCount = Int(KHAOZ_TILES_FIELD_EXPECTED_PLANE_COUNT),
            ActualByteCount = Int(KHAOZ_TILES_FIELD_ACTUAL_BYTE_COUNT),
            ExpectedByteCount = Int(KHAOZ_TILES_FIELD_EXPECTED_BYTE_COUNT),
        };
    }

    /// <summary>Escapes a value from a file for a message and cuts it at 200 characters.</summary>
    internal static string Preview(string? value) => Escape(value, 200);

    /// <summary>Escapes a path for a message. Only a reference too long for any system to open is cut.</summary>
    internal static string Location(string? path) => Escape(path, MaxLocation);

    /// <summary>Returns the text of a cause for a message, with the path and the system's reason of a file error whole.</summary>
    internal static string Reason(Exception? cause) =>
        Escape(cause?.Message, cause is IOException or UnauthorizedAccessException ? 2 * MaxLocation : 200);

    private const int MaxLocation = 4_096;

    private static string Escape(string? value, int limit)
    {
        if (string.IsNullOrEmpty(value)) return "";

        var preview = new StringBuilder(Math.Min(value.Length, limit));
        for (int i = 0; i < value.Length;)
        {
            char ch = value[i];
            int units = char.IsSurrogatePair(value, i) ? 2 : 1;
            bool escape = units == 1 && (char.IsSurrogate(ch) || char.GetUnicodeCategory(ch) is
                UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);
            i += units;
            int width = escape ? 6 : units;
            if (preview.Length + width > limit - (i < value.Length ? 1 : 0))
            {
                preview.Append('…');
                break;
            }
            if (escape) preview.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
            else preview.Append(value, i - units, units);
        }
        return preview.ToString();
    }

    private string Describe(TileWorldRefusal reason, string? source, RegionCoord? region, Exception? cause, bool findingsAtLimit)
    {
        string location = source is null ? "Tile world" : Location(source);
        if (region is { } key) location += $": region {key}";
        string? field = Text(KHAOZ_TILES_FIELD_FIELD);
        string diagnostic = reason switch
        {
            TileWorldRefusal.RegionHashMismatch =>
                $"region hash {Preview(Text(KHAOZ_TILES_FIELD_ACTUAL_HASH))} does not match the manifest hash {Preview(Text(KHAOZ_TILES_FIELD_EXPECTED_HASH))} (an interrupted save or a hand edit without updating the manifest).",
            TileWorldRefusal.ManifestFormatVersionUnsupported =>
                $"formatVersion {Int(KHAOZ_TILES_FIELD_FORMAT_VERSION)} is newer than this engine's {Int(KHAOZ_TILES_FIELD_SUPPORTED_FORMAT_VERSION)}.",
            TileWorldRefusal.ManifestMigrationMissing =>
                $"formatVersion {Int(KHAOZ_TILES_FIELD_FORMAT_VERSION)} needs a migration from {Int(KHAOZ_TILES_FIELD_MIGRATION_FROM)} to {Int(KHAOZ_TILES_FIELD_MIGRATION_TO)}.",
            TileWorldRefusal.RegionPlaneCountMismatch =>
                $"region has {Int(KHAOZ_TILES_FIELD_ACTUAL_PLANE_COUNT)} planes, the world has {Int(KHAOZ_TILES_FIELD_EXPECTED_PLANE_COUNT)}.",
            TileWorldRefusal.ManifestPlaneCountInvalid =>
                $"planeCount {Int(KHAOZ_TILES_FIELD_PLANE_COUNT)} must be at least 1.",
            TileWorldRefusal.ManifestTileSizeInvalid =>
                $"tileSize {Float(KHAOZ_TILES_FIELD_TILE_SIZE)} must be positive.",
            TileWorldRefusal.ColliderCollisionHeightMissing =>
                $"placed archetype {Preview(Text(KHAOZ_TILES_FIELD_ARCHETYPE_ID))} has no collision height.",
            TileWorldRefusal.WorldFileLimitExceeded =>
                $"{Preview(field)} {Long(KHAOZ_TILES_FIELD_ACTUAL)} exceeds the limit of {Long(KHAOZ_TILES_FIELD_LIMIT)}.",
            TileWorldRefusal.WorldFilePathUnsafe when field == "contentRoot" =>
                "use a relative path with forward slashes within the supplied contentRoot. Pass a wider contentRoot to include sibling assets.",
            TileWorldRefusal.WorldFilePathUnsafe =>
                "the file path cannot be traversed safely within the world directory. Save to a separate folder with regular files.",
            TileWorldRefusal.WorldSaveLockBusy => "another writer holds the save lock. Close it or retry after it finishes.",
            TileWorldRefusal.WorldSaveLockUnavailable =>
                "cannot open the save lock. Check write permissions or save to a writable folder.",
            TileWorldRefusal.WorldSaveRegionUnavailable =>
                "the manifest's region bytes are missing or damaged. Restore them from a backup or force-save a loaded copy.",
            TileWorldRefusal.WorldSaveIoFailed => "cannot finish the interrupted save. Check the folder and retry.",
            TileWorldRefusal.ManifestReadFailed => "cannot read world manifest.",
            TileWorldRefusal.RegionReadFailed => "cannot read region file.",
            TileWorldRefusal.CatalogSchemaMismatch when findingsAtLimit =>
                "the catalog fails its schema. Further findings beyond the first 1,000 are omitted.",
            _ when field is not null => $"tile operation refused ({reason}) at {Preview(field)}.",
            _ => $"tile operation refused ({reason}).",
        };
        return cause is null ? $"{location}: {diagnostic}" : $"{location}: {diagnostic} {Reason(cause)}";
    }
}
