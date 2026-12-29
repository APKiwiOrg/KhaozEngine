using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using KhaozEngine.Content;
using KhaozEngine.Serialization;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_tiles_file_data_kind;

namespace KhaozEngine.TileWorld;

/// <summary>What a ground material is, for the systems that care about the difference.</summary>
public enum GroundMaterialKind
{
    /// <summary>Ordinary walkable ground.</summary>
    Ground,
    /// <summary>Water, drawn and treated differently from ordinary ground.</summary>
    Water,
}

/// <summary>A ground material referenced by underlay/overlay id. Colour drives headless readers and flat fills,
/// while optional maps feed the textured ground renderer.</summary>
public sealed class GroundMaterial
{
    /// <summary>Catalog id, referenced from the underlay and overlay layers. 0 is reserved for void.</summary>
    public ushort Id { get; set => TileCatalogWrites.Set(ref field, value); }
    /// <summary>Authoring name shown in the editor and retained in refusal diagnostics.</summary>
    public string Name { get; set => TileCatalogWrites.Set(ref field, value); } = "";
    /// <summary><c>#rrggbb</c>.</summary>
    public string Color { get; set => TileCatalogWrites.Set(ref field, value); } = "#ffffff";
    /// <summary>Albedo map, resolved relative to the catalog file, null when the material is colour only.</summary>
    public string? Texture { get; set => TileCatalogWrites.Set(ref field, value); }
    /// <summary>Normal map, resolved relative to the catalog file. Uses the glTF convention: +X right,
    /// +Y toward the top of the image (green up).</summary>
    public string? NormalTexture { get; set => TileCatalogWrites.Set(ref field, value); }
    /// <summary>Roughness map, resolved relative to the catalog file. Read from GREEN, the grayscale value or
    /// the roughness channel of a glTF metallic-roughness texture.</summary>
    public string? RoughnessTexture { get; set => TileCatalogWrites.Set(ref field, value); }
    /// <summary>Height map, resolved relative to the catalog file and read from GREEN. Height 0.5 is level
    /// with a material that has no height map.</summary>
    public string? HeightTexture { get; set => TileCatalogWrites.Set(ref field, value); }
    /// <summary>How crisply the height map resolves blends, 1 soft to 64 crisp. Null takes the renderer's
    /// default of 8. Requires <see cref="HeightTexture"/>.</summary>
    public float? HeightBlendSharpness { get; set => TileCatalogWrites.Set(ref field, value); }
    /// <summary>Optional inward feather width and edge breakup for feathered overlays.</summary>
    public GroundMaterialFeather? Feather { get; set => TileCatalogWrites.Set(ref field, value); }
    /// <summary>Hex-tiling of top-down texture taps to hide repetition.</summary>
    public GroundMaterialAntiTiling AntiTiling { get; set => TileCatalogWrites.Set(ref field, value); }
    /// <summary>Ordinary ground or water.</summary>
    public GroundMaterialKind Kind { get; set => TileCatalogWrites.Set(ref field, value); } = GroundMaterialKind.Ground;
    /// <summary>Texture repeats per metre on the textured ground path, null to take the renderer default of 0.5.</summary>
    public float? TilesPerMetre { get; set => TileCatalogWrites.Set(ref field, value); }
    /// <summary>The material this one blends toward on steep ground, null when it keeps its own look at every
    /// slope. See <see cref="GroundMaterialSteep"/>.</summary>
    public GroundMaterialSteep? Steep { get; set => TileCatalogWrites.Set(ref field, value); }
}

/// <summary>How an archetype contributes to the derived collision map (the collision baker reads this, it is
/// never authored per tile).</summary>
public enum TileCollisionKind
{
    /// <summary>Blocks nothing.</summary>
    None,
    /// <summary>Blocks the whole tile it stands on.</summary>
    Solid,
    /// <summary>Blocks one tile edge, the one its rotation faces.</summary>
    Wall,
    /// <summary>Blocks the two edges meeting at the corner its rotation faces.</summary>
    WallCorner,
    /// <summary>Blocks the tile diagonally, along the diagonal its rotation selects.</summary>
    Diagonal,
}

/// <summary>An object archetype referenced by id from <see cref="TileObject.ArchetypeId"/>.</summary>
public sealed class TileObjectArchetype
{
    /// <summary>Catalog-unique id, the value a <see cref="TileObject"/> stores.</summary>
    public string Id { get; set => TileCatalogWrites.Set(ref field, value); } = "";
    /// <summary>Authoring name shown in the editor.</summary>
    public string Name { get; set => TileCatalogWrites.Set(ref field, value); } = "";
    /// <summary>Mesh this archetype draws with, resolved by the game's content pipeline.</summary>
    public string MeshRef { get; set => TileCatalogWrites.Set(ref field, value); } = "";
    /// <summary>Optional simplified mesh used for authored render LOD, null when none.</summary>
    public string? LodMeshRef { get; set => TileCatalogWrites.Set(ref field, value); }
    /// <summary>Unrotated footprint width in tiles, east.</summary>
    public int SizeX { get; set => TileCatalogWrites.Set(ref field, value); } = 1;
    /// <summary>Unrotated footprint depth in tiles, north.</summary>
    public int SizeZ { get; set => TileCatalogWrites.Set(ref field, value); } = 1;
    /// <summary>What this archetype blocks once baked.</summary>
    public TileCollisionKind CollisionKind { get; set => TileCatalogWrites.Set(ref field, value); } = TileCollisionKind.None;
    /// <summary>True when the object is a roof, hidden while the camera subject stands indoors.</summary>
    public bool IsRoof { get; set => TileCatalogWrites.Set(ref field, value); }
    /// <summary>True when the object can be clicked for an action.</summary>
    public bool Interactive { get; set => TileCatalogWrites.Set(ref field, value); }
    /// <summary>Extra yaw in degrees applied on top of the instance rotation, for meshes authored off-axis.</summary>
    public float YawOffsetDegrees { get; set => TileCatalogWrites.Set(ref field, value); }
    /// <summary>Free-form authoring tags, null when none. An array, ordinary list or owned tile list is copied.</summary>
    public TileList<string>? Tags { get; set => TileCatalogWrites.SetList(ref field, value); }
    /// <summary>The flat tops a body can stand on, in the mesh's local metres, null when the archetype has none.
    /// See <see cref="TileWalkSurface"/> and <see cref="TileWalkSurfaces"/>. An empty list loads as null.</summary>
    public TileList<TileWalkSurface>? WalkSurfaces { get; set => TileCatalogWrites.SetList(ref field, value); }
    /// <summary>How tall the object stands for collision, in metres, null when not authored. Finite and above 0 when
    /// present. Optional at load. A consumer that needs it decides what a missing height means. Tile world physics
    /// reads it for the box over the footprint, so it does not read it for an archetype that lists
    /// <see cref="CollisionBoxes"/>.</summary>
    public float? CollisionHeight { get; set => TileCatalogWrites.Set(ref field, value); }
    /// <summary>The boxes tile world physics builds for this archetype in place of the one box over its footprint, in
    /// the mesh's local metres, null when the archetype has none. See <see cref="TileCollisionBox"/>. Only a
    /// <c>Solid</c> or <c>Diagonal</c> archetype may list them, and an empty list loads as null. The tile collision
    /// map never reads them, so a boxed object still blocks the tiles its collision kind blocks.</summary>
    public TileList<TileCollisionBox>? CollisionBoxes { get; set => TileCatalogWrites.SetList(ref field, value); }
}

/// <summary>Footprint helpers. Rotation swaps X and Z on odd quarter turns, the anchor stays the SW tile.</summary>
public static class TileFootprint
{
    /// <summary>The archetype's footprint size after <paramref name="rotation"/> quarter turns.</summary>
    public static (int SizeX, int SizeZ) Rotated(TileObjectArchetype a, int rotation) =>
        (rotation & 1) == 0 ? (a.SizeX, a.SizeZ) : (a.SizeZ, a.SizeX);

    /// <summary>The world tile rect an instance covers, anchored at the SW tile (x, z).</summary>
    public static TileRect Of(TileObjectArchetype a, int x, int z, int rotation)
    {
        (int sx, int sz) = Rotated(a, rotation);
        return new TileRect(x, z, sx, sz);
    }
}

/// <summary>The ground materials and object archetypes a world references by id. Game content, loaded from
/// JSON files named by <see cref="TileWorldDocument.CatalogPaths"/>, never stored in the world.</summary>
public sealed class TileWorldCatalogs
{
    readonly Dictionary<ushort, GroundMaterial> _materials = new();
    readonly Dictionary<string, TileObjectArchetype> _archetypes = new(StringComparer.Ordinal);

    /// <summary>Creates empty catalogs and their read-only views.</summary>
    public TileWorldCatalogs()
    {
        Materials = new TileCatalogView<ushort, GroundMaterial>(_materials);
        Archetypes = new TileCatalogView<string, TileObjectArchetype>(_archetypes);
    }

    /// <summary>Every ground material, by id.</summary>
    public IReadOnlyDictionary<ushort, GroundMaterial> Materials { get; }
    /// <summary>Every object archetype, by id.</summary>
    public IReadOnlyDictionary<string, TileObjectArchetype> Archetypes { get; }

    internal int MaterialCount => _materials.Count;
    internal int ArchetypeCount => _archetypes.Count;
    internal Dictionary<ushort, GroundMaterial>.Enumerator MaterialEntries() => _materials.GetEnumerator();
    internal Dictionary<string, TileObjectArchetype>.Enumerator ArchetypeEntries() => _archetypes.GetEnumerator();
    internal (string Name, bool IsFile) MaterialOrigin(ushort key) => _materialSources.GetValueOrDefault(key);
    internal (string Name, bool IsFile) ArchetypeOrigin(string key) => _archetypeSources.GetValueOrDefault(key);
    internal Dictionary<ushort, GroundMaterial>.KeyCollection MaterialKeys => _materials.Keys;
    internal Dictionary<ushort, GroundMaterial>.ValueCollection MaterialValues => _materials.Values;

    // The concrete value collection, whose struct enumerator allocates nothing. Walking Archetypes.Values through
    // the interface boxes one per walk, and the walk-surface query runs per drawn body per frame.
    internal Dictionary<string, TileObjectArchetype>.ValueCollection ArchetypeValues => _archetypes.Values;

    /// <summary>The material with this id, or null when the catalogs do not define it.</summary>
    public GroundMaterial? Material(ushort id) => _materials.TryGetValue(id, out GroundMaterial? m) ? m : null;

    /// <summary>The catalog FILE this material was loaded from, or null when it did not come from one.</summary>
    /// <remarks>Only <see cref="Load(IEnumerable{string})"/> records a file. A catalog built in memory (through
    /// <see cref="LoadJson(string, string)"/> with a label, <see cref="Merge"/>, or <see cref="Greybox"/>) carries a source name
    /// for error messages that is not a path, and reports null here rather than handing a caller a name it would
    /// go on to resolve a relative texture against.</remarks>
    public string? MaterialSource(ushort id) =>
        _materialSources.TryGetValue(id, out (string Name, bool IsFile) s) && s.IsFile ? s.Name : null;
    /// <summary>The archetype with this id, or null when the catalogs do not define it. A null or empty id is
    /// undefined rather than an error, because content can carry one and the validator has to be able to ask
    /// about it without a dictionary lookup throwing the whole validation pass down.</summary>
    public TileObjectArchetype? Archetype(string? id) =>
        !string.IsNullOrEmpty(id) && _archetypes.TryGetValue(id, out TileObjectArchetype? a) ? a : null;

    /// <summary>The catalog FILE this archetype was loaded from, or null when it did not come from one.</summary>
    /// <remarks>Only <see cref="Load(IEnumerable{string})"/> records a file. A catalog built in memory (through
    /// <see cref="LoadJson(string, string)"/> with a label, <see cref="Merge"/>, or <see cref="Greybox"/>) carries a source name
    /// for error messages that is not a path, and reports null here rather than handing a caller a name it would
    /// go on to write an archetype edit into.</remarks>
    public string? ArchetypeSource(string id) =>
        !string.IsNullOrEmpty(id) && _archetypeSources.TryGetValue(id, out (string Name, bool IsFile) s) && s.IsFile
            ? s.Name : null;

    internal static TileWorldCatalogs FromRows(TileCatalogRows rows)
    {
        var catalog = new TileWorldCatalogs();
        foreach (var row in rows.Materials)
        {
            catalog._materials.Add(row.Key, row.Value);
            catalog._materialSources.Add(row.Key, (row.SourceName, row.IsFile));
        }
        foreach (var row in rows.Archetypes)
        {
            catalog._archetypes.Add(row.Key, row.Value);
            catalog._archetypeSources.Add(row.Key, (row.SourceName, row.IsFile));
        }
        return catalog;
    }

    /// <summary>Catalogs with nothing in them.</summary>
    public static TileWorldCatalogs Empty() => new();

    /// <summary>Copies material values into an owned catalog for detached region builds.</summary>
    internal TileWorldCatalogs CopyMaterials()
    {
        var copy = new TileWorldCatalogs();
        foreach (KeyValuePair<ushort, GroundMaterial> entry in _materials)
        {
            GroundMaterial material = entry.Value;
            copy._materials.Add(entry.Key, new GroundMaterial
            {
                Id = material.Id,
                Name = material.Name,
                Color = material.Color,
                Texture = material.Texture,
                NormalTexture = material.NormalTexture,
                RoughnessTexture = material.RoughnessTexture,
                HeightTexture = material.HeightTexture,
                HeightBlendSharpness = material.HeightBlendSharpness,
                Feather = material.Feather?.Clone(),
                AntiTiling = material.AntiTiling,
                Kind = material.Kind,
                TilesPerMetre = material.TilesPerMetre,
                Steep = material.Steep?.Clone(),
            });
            copy._materialSources.Add(entry.Key, ("region build materials", false));
        }
        return copy;
    }

    sealed class CatalogFile
    {
        public List<GroundMaterial>? Materials { get; set; }
        public List<TileObjectArchetype>? Archetypes { get; set; }
    }

    static readonly JsonSerializerOptions ReadOptions = CreateReadOptions();

    static JsonSerializerOptions CreateReadOptions()
    {
        var o = new JsonSerializerOptions(Jsonc.Options) { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        o.Converters.Add(new JsonStringEnumConverter());
        return o;
    }

    /// <summary>Parses one catalog file's JSON (JSONC tolerated), schema-checked. Errors name
    /// <paramref name="sourceName"/>.</summary>
    public static TileWorldCatalogs LoadJson(string json, string sourceName)
    {
        ArgumentNullException.ThrowIfNull(json);
        ValidationReport report;
        try { report = JsonSchemaValidator.Validate(json, TileWorldSchema.GetCatalogJson()); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw MalformedCatalog(sourceName, ex);
        }
        if (!report.IsValid)
            throw new TileWorldException(TileWorldRefusal.CatalogSchemaMismatch, $"{TileRefusalDetails.Location(sourceName)}: catalog has {report.Errors.Count} schema errors: {string.Join("; ", report.Errors.Take(5).Select(TileRefusalDetails.Preview))}")
            {
                SourceName = sourceName,
                SchemaFields = report.Findings.Select(finding => finding.InstanceLocation).Distinct().ToArray(),
                SchemaFindings = report.Findings,
            };
        CatalogFile file;
        try { file = JsonSerializer.Deserialize<CatalogFile>(json, ReadOptions) ?? new CatalogFile(); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw MalformedCatalog(sourceName, ex);
        }

        var c = new TileWorldCatalogs();
        foreach (GroundMaterial m in file.Materials ?? new()) c.AddMaterial(m, sourceName);
        foreach (TileObjectArchetype a in file.Archetypes ?? new()) c.AddArchetype(a, sourceName);
        // A steep companion resolves inside its own file, so the check runs per file, before any merge.
        GroundMaterialSteepRules.ThrowIfInvalid(c, sourceName);
        GroundMaterialReliefRules.ThrowIfInvalid(c, sourceName);
        return c;
    }

    private static TileWorldException MalformedCatalog(string sourceName, Exception error) =>
        new(TileWorldRefusal.CatalogJsonMalformed,
            $"{TileRefusalDetails.Location(sourceName)}: {TileRefusalDetails.Preview(error.Message)}", error)
        { SourceName = sourceName, Field = (error as JsonException)?.Path };

    /// <summary>Loads and merges catalog files. A duplicate id across files names both.</summary>
    public static unsafe TileWorldCatalogs Load(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var merged = new TileWorldCatalogs();
        var emptyPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (string path in paths)
        {
            string absolute = Path.GetFullPath(path);
            if (emptyPaths.Contains(absolute)) continue;
            var rows = TileCatalogRows.DecodeFile(
                TileDetachedFile.Read(path, khaoz_tiles_open_catalog, KHAOZ_TILES_FILE_CATALOG_ROWS, absolute), path);
            if (rows.Materials.Length == 0 && rows.Archetypes.Length == 0) emptyPaths.Add(absolute);
            foreach (var row in rows.Materials) merged.AddMaterial(row.Value, row.SourceName, row.IsFile, admitted: true);
            foreach (var row in rows.Archetypes) merged.AddArchetype(row.Value, row.SourceName, row.IsFile, admitted: true);
        }
        return merged;
    }

    /// <summary>Merges already-loaded catalogs into one. A duplicate id across parts throws.</summary>
    public static TileWorldCatalogs Merge(params TileWorldCatalogs[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var merged = new TileWorldCatalogs();
        for (int i = 0; i < parts.Length; i++) merged.MergeFrom(parts[i], $"catalog #{i}");
        return merged;
    }

    readonly Dictionary<ushort, (string Name, bool IsFile)> _materialSources = new();
    readonly Dictionary<string, (string Name, bool IsFile)> _archetypeSources = new(StringComparer.Ordinal);

    void MergeFrom(TileWorldCatalogs other, string sourceName)
    {
        foreach (GroundMaterial m in other._materials.Values)
        {
            (string Name, bool IsFile) origin = other._materialSources.GetValueOrDefault(m.Id, (sourceName, false));
            AddMaterial(m, origin.Name, origin.IsFile);
        }
        foreach (TileObjectArchetype a in other._archetypes.Values)
        {
            (string Name, bool IsFile) origin = other._archetypeSources.GetValueOrDefault(a.Id, (sourceName, false));
            AddArchetype(a, origin.Name, origin.IsFile);
        }
    }

    void AddMaterial(GroundMaterial m, string source, bool sourceIsFile = false, bool admitted = false)
    {
        if (!admitted && m.Id == 0)
            throw new TileWorldException(TileWorldRefusal.CatalogMaterialIdReserved, $"{TileRefusalDetails.Location(source)}: material id 0 is reserved for void")
            { SourceName = source, MaterialId = m.Id };
        if (_materials.ContainsKey(m.Id))
            throw new TileWorldException(TileWorldRefusal.CatalogMaterialDuplicate, $"{TileRefusalDetails.Location(source)}: material {m.Id} ('{TileRefusalDetails.Preview(m.Name)}') is already defined in {TileRefusalDetails.Location(_materialSources[m.Id].Name)}")
            { SourceName = source, FirstSourceName = _materialSources[m.Id].Name, MaterialId = m.Id, MaterialName = m.Name };
        _materials.Add(m.Id, m);
        _materialSources[m.Id] = (source, sourceIsFile);
    }

    void AddArchetype(TileObjectArchetype a, string source, bool sourceIsFile = false, bool admitted = false)
    {
        if (!admitted && string.IsNullOrWhiteSpace(a.Id))
            throw new TileWorldException(TileWorldRefusal.CatalogArchetypeIdMissing, $"{TileRefusalDetails.Location(source)}: an archetype has no id")
            { SourceName = source, ArchetypeId = a.Id };
        if (_archetypes.ContainsKey(a.Id))
            throw new TileWorldException(TileWorldRefusal.CatalogArchetypeDuplicate, $"{TileRefusalDetails.Location(source)}: archetype '{TileRefusalDetails.Preview(a.Id)}' is already defined in {TileRefusalDetails.Location(_archetypeSources[a.Id].Name)}")
            { SourceName = source, FirstSourceName = _archetypeSources[a.Id].Name, ArchetypeId = a.Id };
        if (!admitted)
        {
            if (string.IsNullOrWhiteSpace(a.LodMeshRef)) a.LodMeshRef = null;
            if (a.WalkSurfaces is { Count: 0 }) a.WalkSurfaces = null;
            if (a.CollisionBoxes is { Count: 0 }) a.CollisionBoxes = null;
            ValidateWalkSurfaces(a, source);
            ValidateCollisionHeight(a, source);
            TileCollisionBoxRules.ThrowIfInvalid(a, source);
        }
        _archetypes.Add(a.Id, a);
        _archetypeSources[a.Id] = (source, sourceIsFile);
    }

    // The schema cannot say either of these. JSON has no NaN literal, but a merged catalog carries archetypes a
    // caller can have edited in memory since their own load, and Merge re-adds them through here. A rect whose
    // min is not below its max covers nothing and is always an authoring mistake, so it fails the load naming
    // the archetype rather than silently dropping a deck. A pair with a null side is not checked, because the
    // footprint edge it resolves to depends on a tile size the catalog does not know.
    static void ValidateWalkSurfaces(TileObjectArchetype a, string source)
    {
        if (a.WalkSurfaces is not { } surfaces) return;
        for (int i = 0; i < surfaces.Count; i++)
        {
            string at = $"{TileRefusalDetails.Location(source)}: archetype '{TileRefusalDetails.Preview(a.Id)}' walk surface {i}";
            if (surfaces[i] is not { } s)
                throw new TileWorldException(TileWorldRefusal.CatalogWalkSurfaceNull, $"{at} is null")
                { SourceName = source, ArchetypeId = a.Id, SurfaceIndex = i };
            RequireFinite(source, a.Id, i, at, "height", s.Height);
            RequireFinite(source, a.Id, i, at, "minX", s.MinX);
            RequireFinite(source, a.Id, i, at, "maxX", s.MaxX);
            RequireFinite(source, a.Id, i, at, "minZ", s.MinZ);
            RequireFinite(source, a.Id, i, at, "maxZ", s.MaxZ);
            RequireOrdered(source, a.Id, i, at, "minX", s.MinX, "maxX", s.MaxX);
            RequireOrdered(source, a.Id, i, at, "minZ", s.MinZ, "maxZ", s.MaxZ);
        }
    }

    // The schema refuses a non-positive height, but not a NaN or an infinity edited in after load, which Merge re-adds
    // through here like every other archetype field.
    static void ValidateCollisionHeight(TileObjectArchetype a, string source)
    {
        if (a.CollisionHeight is { } h && !(float.IsFinite(h) && h > 0f))
            throw new TileWorldException(TileWorldRefusal.CatalogCollisionHeightInvalid,
                $"{TileRefusalDetails.Location(source)}: archetype '{TileRefusalDetails.Preview(a.Id)}': collisionHeight {h.ToString(CultureInfo.InvariantCulture)} is not a finite number above 0")
            { SourceName = source, ArchetypeId = a.Id, Field = "collisionHeight", Value = h };
    }

    static void RequireFinite(string source, string archetypeId, int surfaceIndex, string at, string field, float? value)
    {
        if (value is { } v && !float.IsFinite(v))
            throw new TileWorldException(TileWorldRefusal.CatalogWalkSurfaceNonFinite, $"{at}: {field} {v.ToString(CultureInfo.InvariantCulture)} is not a finite number")
            { SourceName = source, ArchetypeId = archetypeId, SurfaceIndex = surfaceIndex, Field = field, Value = v };
    }

    static void RequireOrdered(string source, string archetypeId, int surfaceIndex, string at, string minField, float? min, string maxField, float? max)
    {
        if (min is { } lo && max is { } hi && !(lo < hi))
            throw new TileWorldException(TileWorldRefusal.CatalogWalkSurfaceBoundsUnordered,
                $"{at}: {minField} {lo.ToString(CultureInfo.InvariantCulture)} is not below {maxField} {hi.ToString(CultureInfo.InvariantCulture)}")
            { SourceName = source, ArchetypeId = archetypeId, SurfaceIndex = surfaceIndex, MinField = minField, MaxField = maxField, Minimum = lo, Maximum = hi };
    }

    /// <summary>The engine's minimal test/greybox catalogs: six materials and twelve archetypes covering every
    /// <see cref="TileCollisionKind"/>, square and non-square footprints included. Games ship their own.</summary>
    public static TileWorldCatalogs Greybox()
    {
        var c = new TileWorldCatalogs();
        void Mat(ushort id, string name, string color, GroundMaterialKind kind = GroundMaterialKind.Ground) =>
            c.AddMaterial(new GroundMaterial { Id = id, Name = name, Color = color, Kind = kind }, "greybox");
        void Arch(string id, TileCollisionKind kind, int sx = 1, int sz = 1, bool roof = false, bool interactive = false) =>
            c.AddArchetype(new TileObjectArchetype
            {
                Id = id,
                Name = id,
                MeshRef = $"greybox/{id}.glb",
                SizeX = sx,
                SizeZ = sz,
                CollisionKind = kind,
                IsRoof = roof,
                Interactive = interactive,
            }, "greybox");

        Mat(1, "grass", "#4d8a3a");
        Mat(2, "dirt", "#8a6a3a");
        Mat(3, "stone", "#7a7a7a");
        Mat(4, "water", "#2a5a9a", GroundMaterialKind.Water);
        Mat(5, "wood_floor", "#9a6a3a");
        Mat(6, "road", "#6a6a5a");

        Arch("wall", TileCollisionKind.Wall);
        Arch("wall_corner", TileCollisionKind.WallCorner);
        Arch("doorway", TileCollisionKind.None);
        Arch("fence", TileCollisionKind.Wall);
        Arch("tree", TileCollisionKind.Solid);
        Arch("rock_large", TileCollisionKind.Solid, 2, 2);
        Arch("bench", TileCollisionKind.Solid, 1, 2);
        Arch("bush", TileCollisionKind.None);
        Arch("roof_flat", TileCollisionKind.None, roof: true);
        Arch("stairs", TileCollisionKind.Solid, interactive: true);
        Arch("bank_booth", TileCollisionKind.Solid, interactive: true);
        Arch("diag_wall", TileCollisionKind.Diagonal);
        return c;
    }
}
