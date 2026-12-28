using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Frozen;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Markers;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Support;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_map_field_kind;

namespace KhaozEngine.MapDoc.Interop;

/// <summary>One record of a native refusal, laid out as khaoz_map.h describes it.</summary>
internal sealed class MapRefusalRecord
{
    static readonly FrozenDictionary<string, Type> Types = new[]
    {
        typeof(MapSurfaceSeam), typeof(MapBoundaryChain), typeof(MapWallStrip), typeof(MapCavePortal), typeof(MapHorizontalOpening),
        typeof(MapVerticalLink), typeof(MapSpaceDoc), typeof(MapPrismDomain), typeof(MapSpaceFootprint),
        typeof(MapBoundKind), typeof(MapCellEdge), typeof(MapCellFlags), typeof(MapCellTopology), typeof(MapChainKind),
        typeof(MapFoliageClearanceKind), typeof(MapFoliageMaterialKind), typeof(MapHeightDatum), typeof(MapLightShadowExclusionKind),
        typeof(MapMarkerHeightMode), typeof(MapOverlayCut), typeof(MapPrefabAttachmentKind), typeof(MapPrefabChildKind),
        typeof(MapPrefabReferenceScope), typeof(MapPresencePolicy), typeof(MapRowDirection), typeof(MapSide), typeof(MapSpaceKind),
        typeof(MapStripFacing), typeof(MapSupportBindingKind), typeof(MapSurfaceRole), typeof(MapWaterMediumKind),
    }.ToFrozenDictionary(type => type.Name, StringComparer.Ordinal);

    readonly Dictionary<string, (khaoz_map_field_kind Kind, ReadOnlyMemory<byte> Value)> _fields = new(StringComparer.Ordinal);

    internal static MapDocumentFinding Read(ReadOnlyMemory<byte> bytes)
    {
        var span = bytes.Span;
        var reason = (MapDocumentRefusal)BinaryPrimitives.ReadUInt32LittleEndian(span);
        if (!Enum.IsDefined(reason)) throw Invalid();
        var record = new MapRefusalRecord();
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(span[4..]);
        int at = 8;
        for (uint i = 0; i < count; i++)
        {
            int name = span[at + 1], value = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(span[(at + 2)..]));
            var kind = (khaoz_map_field_kind)span[at];
            at += 6;
            record._fields.Add(Encoding.ASCII.GetString(span.Slice(at, name)), (kind, bytes.Slice(at + name, value)));
            at += name + value;
        }
        if (at != span.Length) throw Invalid();
        var finding = record.Finding(reason);
        return record._fields.Count == 0 ? finding : throw Invalid();
    }

    MapDocumentFinding Finding(MapDocumentRefusal reason) => new(reason, $"The native map reader refused the map ({reason}).")
    {
        Patch = Patch("patch"),
        ExpectedPatch = Patch("expected_patch"),
        FieldPath = Text("field_path"),
        ActualText = Text("actual_text"),
        Budget = Text("budget"),
        RecordId = Text("record_id"),
        RecordType = Named("record_type"),
        EnumType = Named("enum_type"),
        ActualByteCount = Integer("actual_byte_count"),
        ExpectedByteCount = Integer("expected_byte_count"),
        ActualCount = Integer("actual_count"),
        ExpectedCount = Integer("expected_count"),
        ActualInteger = Integer("actual_integer"),
        PreviousInteger = Integer("previous_integer"),
        MinimumInteger = Integer("minimum_integer"),
        MaximumInteger = Integer("maximum_integer"),
        Limit = Integer("limit"),
        Index = Int32("index"),
        Width = Int32("width"),
        Depth = Int32("depth"),
        Numerator = Int32("numerator"),
        Denominator = Int32("denominator"),
        CellX = Int32("cell_x"),
        CellZ = Int32("cell_z"),
        ActualVersion = Int32("actual_version"),
        Edge = (MapCellEdge?)Int32("edge"),
        ResolutionStatus = (MapResolveStatus?)Int32("resolution_status"),
        SupportedVersions = Integers("supported_versions"),
        SurfaceId = Text("surface_id"),
        ActualHash = Text("actual_hash"),
        ExpectedHash = Text("expected_hash"),
        SubjectKind = Text("subject_kind"),
        OtherIndex = Int32("other_index"),
        SculptTile = Pair("sculpt_tile_x", "sculpt_tile_z") is var (sx, sz) ? new(sx, sz) : null,
        TargetVersion = Int32("target_version"),
        Tile = Pair("tile_x", "tile_z") is var (tx, tz) ? new(tx, tz) : null,
        ActualNumber = Number("actual_number"),
        LineNumber = Integer("line_number"),
        BytePositionInLine = Integer("byte_position_in_line"),
        SourceName = Text("source_name"),
        FileName = Text("file_name"),
        Path = Text("path"),
        EntityId = Text("entity_id"),
        PlacementId = Text("placement_id"),
        PositionX = Number("position_x"),
        PositionY = Number("position_y"),
        PositionZ = Number("position_z"),
        MinimumNumber = Number("minimum_number"),
        MaximumNumber = Number("maximum_number"),
        ExpectedNumber = Number("expected_number"),
        DigestKind = Text("digest_kind"),
        PatchStatus = (MapPatchStatus?)Int32("patch_status"),
        PreviousTile = Pair("previous_tile_x", "previous_tile_z") is var (px, pz) ? new(px, pz) : null,
        PayloadVersion = Int32("payload_version"),
        ResolverVersion = Int32("resolver_version"),
        OptionsResolverVersion = Int32("options_resolver_version"),
        ExpectedResolverVersion = Int32("expected_resolver_version"),
        SupportRecipe = (MapSupportRecipe?)Int32("support_recipe"),
        ExpectedSupportRecipe = (MapSupportRecipe?)Int32("expected_support_recipe"),
        DocumentId = Text("document_id"),
        Operation = Text("operation"),
        ChildKind = ChildKind("child_kind"),
        ExpectedChildKind = ChildKind("expected_child_kind"),
        Child = Child("child_key_kind", "child_key"),
        ExpectedChild = Child("expected_child_key_kind", "expected_child_key"),
        LayerId = Text("layer_id"),
        FoliageChunk = Pair("foliage_chunk_x", "foliage_chunk_z") is var (fx, fz) ? new(fx, fz) : null,
        AssetId = Text("asset_id"),
        OtherAssetId = Text("other_asset_id"),
        ResourceId = Text("resource_id"),
        SpaceId = Text("space_id"),
        PolicyId = Text("policy_id"),
        ExpectedPolicyId = Text("expected_policy_id"),
        ReferenceScope = (MapPrefabReferenceScope?)Int32("reference_scope"),
        ExpectedReferenceScope = (MapPrefabReferenceScope?)Int32("expected_reference_scope"),
        SlotCell = Int32("slot_cell"),
        RelatedSlotCell = Int32("related_slot_cell"),
        Address = Numbers("address", KHAOZ_MAP_FIELD_ADDRESS, 3) is [var x, var z, var unit] ? MapLatticeAddress.Create(x, z, checked((int)unit)) : null,
        ReferencePath = Text("reference_path"),
        OwnerId = Text("owner_id"),
        WorldId = Text("world_id"),
        InstanceId = Text("instance_id"),
        MarkerId = Text("marker_id"),
        MarkerName = Text("marker_name"),
        ProviderPlacementId = Text("provider_placement_id"),
        OtherSurfaceId = Text("other_surface_id"),
        DependencyId = Text("dependency_id"),
        ExpectedSchema = Text("expected_schema"),
        StoragePath = Text("storage_path"),
        SourceId = Text("source_id"),
        ActualSnapshot = Text("actual_snapshot"),
        ExpectedSnapshot = Text("expected_snapshot"),
        RelatedRecordId = Text("related_record_id"),
        ExpectedRecordType = Named("expected_record_type"),
        AttachmentKind = (MapPrefabAttachmentKind?)Int32("attachment_kind"),
        ActualResourceKind = (MapResourceKind?)Int32("actual_resource_kind"),
        ExpectedResourceKind = (MapResourceKind?)Int32("expected_resource_kind"),
        SupportStatus = (MapSupportStatus?)Int32("support_status"),
        AcquireStatus = (MapAcquireStatus?)Int32("acquire_status"),
        DocumentForm = (MapDocumentForm?)Int32("document_form"),
        NumericId = Integer("numeric_id"),
        ExpectedNumericId = Integer("expected_numeric_id"),
        HighWaterMark = Integer("high_water_mark"),
        ExpectedVersion = Int32("expected_version"),
        ActualAnchor = Patch("actual_anchor"),
        ActualTransform = Pose("actual_transform"),
        ExpectedTransform = Pose("expected_transform"),
        ResourceIds = Texts("resource_ids"),
        ExpectedResourceIds = Texts("expected_resource_ids"),
        SourceIds = Texts("source_ids"),
        SpaceIds = Texts("space_ids"),
        MarkerIds = Texts("marker_ids"),
    };

    bool Take(string name, out khaoz_map_field_kind kind, out ReadOnlySpan<byte> value)
    {
        bool found = _fields.Remove(name, out var field);
        kind = field.Kind;
        value = field.Value.Span;
        return found;
    }

    string? Text(string name) => !Take(name, out var kind, out var value) ? null
        : Decoded(value, cut: kind == KHAOZ_MAP_FIELD_CUT_TEXT, valid: kind is KHAOZ_MAP_FIELD_TEXT or KHAOZ_MAP_FIELD_CUT_TEXT);

    // A name that the native side cut must not read like another whole name.
    static string Decoded(ReadOnlySpan<byte> value, bool cut, bool valid) =>
        valid ? Encoding.UTF8.GetString(value) + (cut ? "\u2026" : "") : throw Invalid();

    long? Integer(string name) => Numbers(name, KHAOZ_MAP_FIELD_INTEGER, 1) is [var value] ? value : null;

    int? Int32(string name) => Integer(name) is { } value ? checked((int)value) : null;

    double? Number(string name) => Numbers(name, KHAOZ_MAP_FIELD_NUMBER, 1) is [var bits] ? BitConverter.Int64BitsToDouble(bits) : null;

    int[]? Integers(string name) => Numbers(name, KHAOZ_MAP_FIELD_INTEGERS) is { } values ? Array.ConvertAll(values, value => checked((int)value)) : null;

    long[]? Numbers(string name, khaoz_map_field_kind expected, int? count = null)
    {
        if (!Take(name, out var kind, out var value)) return null;
        if (kind != expected || value.Length % 8 != 0 || count is { } needed && value.Length != 8 * needed) throw Invalid();
        var values = new long[value.Length / 8];
        for (int i = 0; i < values.Length; i++) values[i] = BinaryPrimitives.ReadInt64LittleEndian(value[(8 * i)..]);
        return values;
    }

    (int X, int Z)? Pair(string x, string z) => (Int32(x), Int32(z)) switch
    {
        ({ } first, { } second) => (first, second),
        (null, null) => null,
        _ => throw Invalid(),
    };

    MapEffectiveTransform? Pose(string name) =>
        Numbers(name, KHAOZ_MAP_FIELD_POSE, 5)?.Select(BitConverter.Int64BitsToDouble).ToArray() is [var x, var y, var z, var yaw, var scale]
            ? new(x, y, z, yaw, scale) : null;

    MapPatchKey? Patch(string name)
    {
        if (!Take(name, out var kind, out var value)) return null;
        string surface = Decoded(value[16..], cut: kind == KHAOZ_MAP_FIELD_CUT_PATCH, valid: kind is KHAOZ_MAP_FIELD_PATCH or KHAOZ_MAP_FIELD_CUT_PATCH);
        return new(surface, BinaryPrimitives.ReadInt64LittleEndian(value), BinaryPrimitives.ReadInt64LittleEndian(value[8..]));
    }

    string[]? Texts(string name)
    {
        if (!Take(name, out var kind, out var value)) return null;
        if (kind != KHAOZ_MAP_FIELD_TEXTS) throw Invalid();
        var texts = new List<string>();
        while (!value.IsEmpty)
        {
            int size = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(value));
            texts.Add(Encoding.UTF8.GetString(value.Slice(4, size)));
            value = value[(4 + size)..];
        }
        return [.. texts];
    }

    Type? Named(string name) => Text(name) is { } type ? Types.GetValueOrDefault(type) : null;

    MapPrefabChildKind? ChildKind(string name) => Text(name) is not { } text ? null
        : Enum.TryParse(text, out MapPrefabChildKind kind) ? kind : throw Invalid();

    MapPrefabChildKey? Child(string kind, string key) => (ChildKind(kind), Text(key)) switch
    {
        ({ } known, var text) => new(known, text!),
        (null, null) => null,
        _ => throw Invalid(),
    };

    static InvalidOperationException Invalid() => new("The native map reader gave an invalid refusal record.");
}
