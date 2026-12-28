using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using KhaozEngine.Content;

namespace KhaozEngine.TileWorld;

/// <summary>Any tile-world document, file, catalog or prefab failure. Tile worlds are dev-authored content,
/// so a bad world fails loudly (a boot, a save, a tool call) instead of being quarantined. Inspect
/// <see cref="Reason"/> and the applicable identifiers rather than parsing the developer-facing message.
/// <para>Regions are planar and identified by <see cref="Region"/>. A region lookup that received tile
/// coordinates also carries <see cref="TileX"/> and <see cref="TileZ"/>. These identifiers do not imply a
/// plane, and a guard that received only a region coordinate leaves both tile coordinates null.</para></summary>
public sealed class TileWorldException : Exception
{
    IReadOnlyList<TileWorldIssue>? _issues;
    IReadOnlyList<TileClearanceOverlap>? _overlaps;
    IReadOnlyList<string>? _schemaFields;
    IReadOnlyList<JsonSchemaFinding>? _schemaFindings;
    IReadOnlyList<byte>? _actualMagic;
    IReadOnlyList<string>? _requiredTools;
    IReadOnlyList<string>? _archetypeIds;

    public TileWorldException(string message) : base(message) { }
    public TileWorldException(string message, Exception? inner) : base(message, inner) { }

    /// <summary>Creates a refusal with its stable reason and developer-facing message.</summary>
    public TileWorldException(TileWorldRefusal reason, string message) : base(message) => Reason = reason;

    /// <summary>Creates a refusal retaining the original cause, its stable reason and developer-facing message.</summary>
    public TileWorldException(TileWorldRefusal reason, string message, Exception inner) : base(message, inner) => Reason = reason;

    /// <summary>This refusal named for <paramref name="sourceName"/>, with the same reason and every identifier, the
    /// message prefixed with the source and this instance kept as the inner exception. A wrapper that only adds the
    /// source uses this, so it never flattens the refusal it wraps or drops an identifier added later.</summary>
    internal TileWorldException WithSourceName(string sourceName) => new(this, sourceName);

    // The collection identifiers are already owned read-only snapshots, so the copy shares them.
    TileWorldException(TileWorldException inner, string? sourceName, string? message = null,
        string? worldDirectory = null, TileWorldSaveOutcome? saveOutcome = null)
        : base(message ?? $"{sourceName}: {inner.Message}", saveOutcome is null ? inner : inner.InnerException ?? inner)
    {
        Reason = inner.Reason;
        SourceName = sourceName;
        _issues = inner._issues; _overlaps = inner._overlaps; _schemaFields = inner._schemaFields;
        _schemaFindings = inner._schemaFindings; _actualMagic = inner._actualMagic;
        _requiredTools = inner._requiredTools; _archetypeIds = inner._archetypeIds;
        Region = inner.Region; TileX = inner.TileX; TileZ = inner.TileZ; WorldDirectory = worldDirectory ?? inner.WorldDirectory;
        SaveOutcome = saveOutcome ?? inner.SaveOutcome; DiskChange = inner.DiskChange;
        ExpectedHash = inner.ExpectedHash; ActualHash = inner.ActualHash; ActualPlaneCount = inner.ActualPlaneCount;
        ExpectedPlaneCount = inner.ExpectedPlaneCount; ObjectId = inner.ObjectId; ArchetypeId = inner.ArchetypeId;
        CollisionKind = inner.CollisionKind;
        Tile = inner.Tile; Plane = inner.Plane; PlaneCount = inner.PlaneCount; MarkerName = inner.MarkerName;
        ActualRegion = inner.ActualRegion; Field = inner.Field; TileSize = inner.TileSize;
        FormatVersion = inner.FormatVersion; SupportedFormatVersion = inner.SupportedFormatVersion;
        MigrationFrom = inner.MigrationFrom; MigrationTo = inner.MigrationTo; LayerName = inner.LayerName;
        ActualByteCount = inner.ActualByteCount; ExpectedByteCount = inner.ExpectedByteCount;
        ResourceName = inner.ResourceName; WorldId = inner.WorldId; IssueCount = inner.IssueCount;
        PrefabName = inner.PrefabName; Width = inner.Width; Height = inner.Height; ActualCount = inner.ActualCount;
        ExpectedCount = inner.ExpectedCount; FirstSourceName = inner.FirstSourceName; MaterialId = inner.MaterialId;
        MaterialName = inner.MaterialName; MaterialCount = inner.MaterialCount;
        MaximumMaterialCount = inner.MaximumMaterialCount; ReferenceMaterialId = inner.ReferenceMaterialId;
        ReferenceMaterialName = inner.ReferenceMaterialName; ExpectedWidth = inner.ExpectedWidth;
        ExpectedHeight = inner.ExpectedHeight; TexturePath = inner.TexturePath; ColourText = inner.ColourText;
        CharacterIndex = inner.CharacterIndex; Character = inner.Character; SurfaceIndex = inner.SurfaceIndex;
        CollisionBoxIndex = inner.CollisionBoxIndex; Value = inner.Value; MinField = inner.MinField; MaxField = inner.MaxField; Minimum = inner.Minimum;
        Maximum = inner.Maximum; CompanionMaterialId = inner.CompanionMaterialId;
        CompanionMaterialName = inner.CompanionMaterialName; FromDegrees = inner.FromDegrees;
        ToDegrees = inner.ToDegrees; FromIsDefault = inner.FromIsDefault; ToIsDefault = inner.ToIsDefault;
        ExpectedMagic = inner.ExpectedMagic; MaxValue = inner.MaxValue; ByteOffset = inner.ByteOffset;
        BitsPerSample = inner.BitsPerSample; RequiredByteCount = inner.RequiredByteCount;
        AvailableByteCount = inner.AvailableByteCount; ParsedValue = inner.ParsedValue; MeshRoot = inner.MeshRoot;
        ResolvedMeshRoot = inner.ResolvedMeshRoot; CellSize = inner.CellSize; WaiverTag = inner.WaiverTag;
        RuleName = inner.RuleName; RuleCount = inner.RuleCount; RuleIndex = inner.RuleIndex;
        Tolerance = inner.Tolerance; TagCount = inner.TagCount; TagIndex = inner.TagIndex; Tag = inner.Tag;
        LayerId = inner.LayerId; LayerIndex = inner.LayerIndex; OriginX = inner.OriginX; OriginZ = inner.OriginZ;
        SampleCount = inner.SampleCount; MaximumSampleCount = inner.MaximumSampleCount; Spacing = inner.Spacing;
        ScaleMin = inner.ScaleMin; ScaleMax = inner.ScaleMax; RootOffset = inner.RootOffset;
        DoorClearance = inner.DoorClearance; EdgeFade = inner.EdgeFade; ArchetypeCount = inner.ArchetypeCount;
        ArchetypeIndex = inner.ArchetypeIndex; Weight = inner.Weight; TotalWeight = inner.TotalWeight;
        Limit = inner.Limit; Actual = inner.Actual;
    }

    internal TileWorldException WithSaveResult(string message, string directory, TileWorldSaveOutcome outcome) =>
        new(this, SourceName ?? TileWorldFile.ManifestPath(directory), message, directory, outcome);

    /// <summary>The durable outcome when a save operation reports a failure.</summary>
    public TileWorldSaveOutcome? SaveOutcome { get; init; }

    /// <summary>The observed changes when a destination conflicts with the saved revision.</summary>
    public TileWorldDiskChange? DiskChange { get; init; }

    /// <summary>The stable reason for the refusal. Null only for an instance built through a message-only
    /// constructor by code outside the engine.</summary>
    public TileWorldRefusal? Reason { get; }

    /// <summary>The region refused, when the guard knows its coordinate.</summary>
    public RegionCoord? Region { get; init; }

    /// <summary>The requested world tile's X coordinate, when the guard received a tile. Planar, with no
    /// implied plane. Null when only a region coordinate was supplied.</summary>
    public int? TileX { get; init; }

    /// <summary>The requested world tile's Z coordinate, when the guard received a tile. Planar, with no
    /// implied plane. Null when only a region coordinate was supplied.</summary>
    public int? TileZ { get; init; }

    /// <summary>The source file or content name, when the refusal has one.</summary>
    public string? SourceName { get; init; }

    /// <summary>The maximum allowed size or count for a bounded file operation.</summary>
    public long? Limit { get; init; }

    /// <summary>The size or count found by a bounded file operation.</summary>
    public long? Actual { get; init; }

    /// <summary>The supplied world directory refused because it already holds a world manifest.</summary>
    public string? WorldDirectory { get; init; }

    /// <summary>The region hash recorded in the manifest for <see cref="TileWorldRefusal.RegionHashMismatch"/>.</summary>
    public string? ExpectedHash { get; init; }

    /// <summary>The hash of the region bytes read for <see cref="TileWorldRefusal.RegionHashMismatch"/>.</summary>
    public string? ActualHash { get; init; }

    /// <summary>The plane count carried by the refused region or prefab.</summary>
    public int? ActualPlaneCount { get; init; }

    /// <summary>The document's required region plane count, or the prefab's declared plane count.</summary>
    public int? ExpectedPlaneCount { get; init; }

    /// <summary>The refused object's document-unique id.</summary>
    public long? ObjectId { get; init; }

    /// <summary>The refused or required catalog or foliage archetype id, as supplied.</summary>
    public string? ArchetypeId { get; init; }

    /// <summary>The placed archetype's collision kind refused because it has no collision height, or the archetype's
    /// collision kind refused because it builds no object collider for its collision boxes.</summary>
    public TileCollisionKind? CollisionKind { get; init; }

    /// <summary>The requested archetype ids absent from an edited catalog, in ordinal order. Setting this
    /// property copies the collection into an owned read-only snapshot.</summary>
    public IReadOnlyList<string>? ArchetypeIds
    {
        get => _archetypeIds;
        init => _archetypeIds = value is null ? null : ImmutableArray.Create(value.ToArray());
    }

    /// <summary>The refused object's or marker's authored tile address, including its known plane.
    /// Prefab refusals use prefab-relative coordinates.</summary>
    public TileCoord? Tile { get; init; }

    /// <summary>The refused plane index, including the current plane of an already placed plane or layer.</summary>
    public int? Plane { get; init; }

    /// <summary>The document's or prefab's plane count for an object, marker or foliage plane refusal, or the invalid
    /// plane count refused by manifest or prefab-file admission.</summary>
    public int? PlaneCount { get; init; }

    /// <summary>The refused marker's name.</summary>
    public string? MarkerName { get; init; }

    /// <summary>The coordinate stored in a region file that disagrees with <see cref="Region"/>.</summary>
    public RegionCoord? ActualRegion { get; init; }

    /// <summary>The refused clearance, foliage, catalog, manifest, steep-band or PGM header field, or the parser's JSON
    /// path for malformed region, manifest, prefab or catalog data, when available.</summary>
    public string? Field { get; init; }

    /// <summary>The non-positive tile size refused by manifest admission.</summary>
    public float? TileSize { get; init; }

    /// <summary>The manifest's original format version for an unsupported version or missing migration.</summary>
    public int? FormatVersion { get; init; }

    /// <summary>The engine's supported manifest version for an unsupported-version refusal.</summary>
    public int? SupportedFormatVersion { get; init; }

    /// <summary>The source version of the missing or null-returning manifest migration step.</summary>
    public int? MigrationFrom { get; init; }

    /// <summary>The target version of the missing or null-returning manifest migration step.</summary>
    public int? MigrationTo { get; init; }

    /// <summary>The dense layer refused, such as heights, underlay or settings.</summary>
    public string? LayerName { get; init; }

    /// <summary>The decoded byte count for <see cref="TileWorldRefusal.LayerByteCountMismatch"/>.</summary>
    public int? ActualByteCount { get; init; }

    /// <summary>The required byte count for <see cref="TileWorldRefusal.LayerByteCountMismatch"/>.</summary>
    public int? ExpectedByteCount { get; init; }

    /// <summary>The embedded schema resource name absent from the assembly.</summary>
    public string? ResourceName { get; init; }

    /// <summary>The document id for validation, clearance save admission or a missing clearance declaration.</summary>
    public string? WorldId { get; init; }

    /// <summary>The total number of semantic validation or clearance issues, including those beyond the message's summary.</summary>
    public int? IssueCount { get; init; }

    /// <summary>All semantic validation or clearance issues. Setting this property copies the supplied collection into an
    /// owned read-only snapshot, so neither the source nor a cast of the exposed list can change it.</summary>
    public IReadOnlyList<TileWorldIssue>? Issues
    {
        get => _issues;
        init => _issues = value is null ? null : ImmutableArray.Create(value.ToArray());
    }

    /// <summary>The refused prefab's authored name, when admission has a prefab value.</summary>
    public string? PrefabName { get; init; }

    /// <summary>The refused prefab footprint width in tiles, PGM image or foliage raster width in samples,
    /// or ground material texture width in texels.</summary>
    public int? Width { get; init; }

    /// <summary>The refused prefab footprint height in tiles, PGM image or foliage raster height in samples,
    /// or ground material texture height in texels.</summary>
    public int? Height { get; init; }

    /// <summary>The entry count carried by a refused prefab layer or foliage density raster.</summary>
    public int? ActualCount { get; init; }

    /// <summary>The required entry count for a refused prefab layer or foliage density raster.</summary>
    public int? ExpectedCount { get; init; }

    /// <summary>The catalog source that first defined a duplicate material or archetype id.</summary>
    public string? FirstSourceName { get; init; }

    /// <summary>The refused ground material catalog id, including a disallowed foliage underlay.</summary>
    public ushort? MaterialId { get; init; }

    /// <summary>The refused ground material's authoring name.</summary>
    public string? MaterialName { get; init; }

    /// <summary>The number of catalog materials refused by the single-set layer limit.</summary>
    public int? MaterialCount { get; init; }

    /// <summary>The maximum catalog material count in one set, excluding the reserved missing layer.</summary>
    public int? MaximumMaterialCount { get; init; }

    /// <summary>The first decoded map's material id, establishing dimensions for the refused map's size class.</summary>
    public ushort? ReferenceMaterialId { get; init; }

    /// <summary>The authoring name of the material that established the refused map's size class.</summary>
    public string? ReferenceMaterialName { get; init; }

    /// <summary>The width in texels established by the first decoded map in the refused map's size class.</summary>
    public int? ExpectedWidth { get; init; }

    /// <summary>The height in texels established by the first decoded map in the refused map's size class.</summary>
    public int? ExpectedHeight { get; init; }

    /// <summary>The authored relative texture path refused because its catalog has no source file.</summary>
    public string? TexturePath { get; init; }

    /// <summary>The malformed authored colour text. Null for a null-colour refusal.</summary>
    public string? ColourText { get; init; }

    /// <summary>The zero-based index of a non-hex character in the authored colour, including its leading hash.</summary>
    public int? CharacterIndex { get; init; }

    /// <summary>The refused non-hex character in the authored colour.</summary>
    public char? Character { get; init; }

    /// <summary>The zero-based index of the refused walk surface.</summary>
    public int? SurfaceIndex { get; init; }

    /// <summary>The zero-based index of the refused collision box in its archetype's list.</summary>
    public int? CollisionBoxIndex { get; init; }

    /// <summary>The refused collision height, or the non-finite walk-surface or collision-box value.</summary>
    public float? Value { get; init; }

    /// <summary>The lower-bound field of an unordered walk-surface extent or collision-box axis.</summary>
    public string? MinField { get; init; }

    /// <summary>The upper-bound field of an unordered walk-surface extent or collision-box axis.</summary>
    public string? MaxField { get; init; }

    /// <summary>The lower-bound value of an unordered walk-surface extent or collision-box axis, the minimum
    /// permitted PGM maxval or the minimum clearance cell size.</summary>
    public float? Minimum { get; init; }

    /// <summary>The upper-bound value of an unordered walk-surface extent or collision-box axis, the maximum
    /// permitted PGM maxval or the maximum clearance cell size.</summary>
    public float? Maximum { get; init; }

    /// <summary>The failing instance locations as JSON Pointers for a catalog schema mismatch.
    /// Setting this property copies the collection into an owned read-only snapshot.</summary>
    public IReadOnlyList<string>? SchemaFields
    {
        get => _schemaFields;
        init => _schemaFields = value is null ? null : ImmutableArray.Create(value.ToArray());
    }

    /// <summary>The structured findings for a catalog schema mismatch. Setting this property copies the
    /// collection into an owned read-only snapshot. Each finding is immutable and engine-owned.</summary>
    public IReadOnlyList<JsonSchemaFinding>? SchemaFindings
    {
        get => _schemaFindings;
        init => _schemaFindings = value is null ? null : ImmutableArray.Create(value.ToArray());
    }

    /// <summary>The catalog id of a self-referencing, missing or water steep companion.</summary>
    public ushort? CompanionMaterialId { get; init; }

    /// <summary>The refused water steep companion's authoring name.</summary>
    public string? CompanionMaterialName { get; init; }

    /// <summary>The resolved steep-band start in degrees, when an endpoint or band is refused.</summary>
    public float? FromDegrees { get; init; }

    /// <summary>The resolved steep-band end in degrees, when an endpoint or band is refused.</summary>
    public float? ToDegrees { get; init; }

    /// <summary>Whether an unordered steep band's start used the engine default.</summary>
    public bool? FromIsDefault { get; init; }

    /// <summary>Whether an unordered steep band's end used the engine default.</summary>
    public bool? ToIsDefault { get; init; }

    /// <summary>The required binary PGM signature, P5, for an unsupported-magic refusal.</summary>
    public string? ExpectedMagic { get; init; }

    /// <summary>The available first two image bytes, or fewer for truncated input. Setting this property
    /// copies the collection into an owned read-only snapshot.</summary>
    public IReadOnlyList<byte>? ActualMagic
    {
        get => _actualMagic;
        init => _actualMagic = value is null ? null : ImmutableArray.Create(value.ToArray());
    }

    /// <summary>The PGM header's refused maxval.</summary>
    public int? MaxValue { get; init; }

    /// <summary>The zero-based byte offset where a PGM header refusal was detected. For integer overflow,
    /// this is the digit that first made the parsed value exceed the supported range. At end of input,
    /// this equals the input byte count.</summary>
    public int? ByteOffset { get; init; }

    /// <summary>The PGM raster's bits per sample, 8 or 16, for a truncated-raster refusal.</summary>
    public int? BitsPerSample { get; init; }

    /// <summary>The raster byte count required by the PGM header, calculated before allocating samples.</summary>
    public long? RequiredByteCount { get; init; }

    /// <summary>The byte count following the PGM header's single raster delimiter.</summary>
    public long? AvailableByteCount { get; init; }

    /// <summary>The PGM header integer accumulated through the first digit that exceeded the supported range.</summary>
    public long? ParsedValue { get; init; }

    /// <summary>The supplied clearance mesh root.</summary>
    public string? MeshRoot { get; init; }

    /// <summary>The normalized absolute mesh directory used by a refused clearance save.</summary>
    public string? ResolvedMeshRoot { get; init; }

    /// <summary>Every penetrating pair from a refused clearance save. Setting this property copies the
    /// immutable overlap values into an owned read-only snapshot. Empty for clearance failures without overlaps.</summary>
    public IReadOnlyList<TileClearanceOverlap>? Overlaps
    {
        get => _overlaps;
        init => _overlaps = value is null ? null : ImmutableArray.Create(value.ToArray());
    }

    /// <summary>The refused clearance or foliage sampling cell edge in world units.</summary>
    public float? CellSize { get; init; }

    /// <summary>The refused clearance waiver tag.</summary>
    public string? WaiverTag { get; init; }

    /// <summary>The refused or missing clearance rule name.</summary>
    public string? RuleName { get; init; }

    /// <summary>The number of clearance rules requiring a mesh root.</summary>
    public int? RuleCount { get; init; }

    /// <summary>The zero-based index of a null clearance rule entry.</summary>
    public int? RuleIndex { get; init; }

    /// <summary>The refused clearance overlap tolerance in world units.</summary>
    public float? Tolerance { get; init; }

    /// <summary>The refused tag list count. Null when the list itself is null.</summary>
    public int? TagCount { get; init; }

    /// <summary>The zero-based index of a refused clearance tag.</summary>
    public int? TagIndex { get; init; }

    /// <summary>The refused clearance tag. Null when the tag itself is null.</summary>
    public string? Tag { get; init; }

    /// <summary>The tool names required to establish a missing declaration. Setting this property copies
    /// the collection into an owned read-only snapshot.</summary>
    public IReadOnlyList<string>? RequiredTools
    {
        get => _requiredTools;
        init => _requiredTools = value is null ? null : ImmutableArray.Create(value.ToArray());
    }

    /// <summary>The refused or required foliage layer id, as supplied.</summary>
    public string? LayerId { get; init; }

    /// <summary>The zero-based index of a null foliage layer entry, when the caller supplied an index.</summary>
    public int? LayerIndex { get; init; }

    /// <summary>The refused foliage raster origin on the world X axis.</summary>
    public float? OriginX { get; init; }

    /// <summary>The refused foliage raster origin on the world Z axis.</summary>
    public float? OriginZ { get; init; }

    /// <summary>The foliage raster sample count, calculated without integer overflow.</summary>
    public long? SampleCount { get; init; }

    /// <summary>The maximum supported foliage raster sample count.</summary>
    public int? MaximumSampleCount { get; init; }

    /// <summary>The refused foliage placement spacing in world units.</summary>
    public float? Spacing { get; init; }

    /// <summary>The refused foliage scale range minimum.</summary>
    public float? ScaleMin { get; init; }

    /// <summary>The refused foliage scale range maximum.</summary>
    public float? ScaleMax { get; init; }

    /// <summary>The refused foliage root offset in world units.</summary>
    public float? RootOffset { get; init; }

    /// <summary>The refused foliage door clearance in world units.</summary>
    public float? DoorClearance { get; init; }

    /// <summary>The refused foliage edge fade in world units.</summary>
    public float? EdgeFade { get; init; }

    /// <summary>The number of supplied foliage archetypes.</summary>
    public int? ArchetypeCount { get; init; }

    /// <summary>The zero-based index of a null or blank-id foliage archetype entry.</summary>
    public int? ArchetypeIndex { get; init; }

    /// <summary>The refused foliage archetype weight.</summary>
    public float? Weight { get; init; }

    /// <summary>The accumulated foliage archetype weight.</summary>
    public float? TotalWeight { get; init; }
}
