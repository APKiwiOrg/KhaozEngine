using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.Serialization;
using KhaozEngine.Tests.TileWorld;
using KhaozEngine.TileWorld;
using static KhaozEngine.TileWorld.TileWorldFile;

namespace KhaozEngine.Tests.WorldData;

internal static class TileLegacyFileReader
{
    internal static TileWorldManifest ReadManifest(string directory, TileWorldLoadOptions options)
    {
        string path = ManifestPath(directory);
        string json;
        try { json = File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new TileWorldException(TileWorldRefusal.ManifestReadFailed, $"{path}: cannot read world manifest. {ex.Message}", ex)
            { SourceName = path };
        }
        JsonObject root;
        try
        {
            root = Jsonc.ParseNode(json) as JsonObject
                ?? throw new TileWorldException(TileWorldRefusal.ManifestNotObject, $"{path}: manifest is not a JSON object")
                { SourceName = path };
        }
        catch (JsonException ex)
        {
            throw new TileWorldException(TileWorldRefusal.ManifestJsonMalformed, $"{path}: {ex.Message}", ex)
            { SourceName = path, Field = ex.Path };
        }

        JsonNode? versionNode = root["formatVersion"]
            ?? throw new TileWorldException(TileWorldRefusal.ManifestFormatVersionMissing, $"{path}: manifest has no formatVersion")
            { SourceName = path, Field = "formatVersion" };
        if (versionNode is not JsonValue versionValue || !versionValue.TryGetValue(out int version))
            throw new TileWorldException(TileWorldRefusal.ManifestFormatVersionNotInteger, $"{path}: formatVersion must be an integer")
            { SourceName = path, Field = "formatVersion" };
        if (version > CurrentFormatVersion)
            throw new TileWorldException(TileWorldRefusal.ManifestFormatVersionUnsupported, $"{path}: formatVersion {version} is newer than this engine's {CurrentFormatVersion}")
            { SourceName = path, FormatVersion = version, SupportedFormatVersion = CurrentFormatVersion };
        for (int v = version; v < CurrentFormatVersion; v++)
        {
            if (!options.Migrations.TryGetValue(v, out Func<JsonObject, JsonObject>? step))
                throw new TileWorldException(TileWorldRefusal.ManifestMigrationMissing, $"{path}: formatVersion {version} needs a migration from {v} to {v + 1}, and none is registered")
                { SourceName = path, FormatVersion = version, MigrationFrom = v, MigrationTo = v + 1 };
            root = step(root)
                ?? throw new TileWorldException(TileWorldRefusal.ManifestMigrationReturnedNull, $"{path}: migration from formatVersion {v} returned null")
                { SourceName = path, MigrationFrom = v, MigrationTo = v + 1 };
            root["formatVersion"] = v + 1;
        }

        TileWorldManifest m;
        try { m = RequireManifestResult(root.Deserialize<TileWorldManifest>(TileWorldJson.Manifest), path); }
        catch (JsonException ex)
        {
            throw new TileWorldException(TileWorldRefusal.ManifestJsonMalformed, $"{path}: {ex.Message}", ex)
            { SourceName = path, Field = ex.Path };
        }
        if (m.PlaneCount < 1)
            throw new TileWorldException(TileWorldRefusal.ManifestPlaneCountInvalid, $"{path}: planeCount must be at least 1")
            { SourceName = path, Field = "planeCount", PlaneCount = m.PlaneCount };
        if (!(m.TileSize > 0f))
            throw new TileWorldException(TileWorldRefusal.ManifestTileSizeInvalid, $"{path}: tileSize must be positive")
            { SourceName = path, Field = "tileSize", TileSize = m.TileSize };
        if (string.IsNullOrWhiteSpace(m.Id))
            throw new TileWorldException(TileWorldRefusal.ManifestIdMissing, $"{path}: id is required")
            { SourceName = path, Field = "id" };
        ValidateFoliageDtos(m.FoliageLayers, m.PlaneCount, path);
        ValidateClearanceDto(m.Clearance, path);
        return m;
    }

    internal static byte[] ReadRegionBytes(string directory, RegionCoord c)
    {
        string path = RegionPath(directory, c);
        try { return File.ReadAllBytes(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new TileWorldException(TileWorldRefusal.RegionReadFailed, $"{path}: cannot read region {c}. {ex.Message}", ex)
            { SourceName = path, Region = c };
        }
    }

    static TileWorldManifest RequireManifestResult(TileWorldManifest? result, string path) =>
        result ?? throw new TileWorldException(TileWorldRefusal.ManifestEmpty, $"{path}: empty manifest")
        { SourceName = path };

    static void ValidateFoliageDtos(List<TileFoliageLayerDto>? rows, int planeCount, string path)
    {
        if (rows is null) return;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < rows.Count; index++)
        {
            TileFoliageLayerDto dto = rows[index];
            try
            {
                TileFoliageLayer layer = TileFoliageRows.Layer(dto, index);
                if (!ids.Add(layer.Id))
                    throw new TileFoliageArgumentException(TileWorldRefusal.FoliageLayerDuplicate,
                        TileFoliageLayer.InvalidMessage($"layer '{layer.Id}' is listed twice"), null)
                    { LayerId = layer.Id };
                if ((uint)layer.Plane >= (uint)planeCount)
                    throw new TileFoliageArgumentException(TileWorldRefusal.FoliagePlaneOutsideWorld,
                        TileFoliageLayer.InvalidMessage($"layer '{layer.Id}' uses plane {layer.Plane}, the world has planes 0 through {planeCount - 1}"), null)
                    { LayerId = layer.Id, Plane = layer.Plane, PlaneCount = planeCount };
            }
            catch (TileFoliageArgumentException ex)
            {
                // The sample-limit guard precedes density length, so ExpectedCount fits the existing int property.
                throw new TileWorldException(ex.Reason, $"{path}: {ex.Message}", ex)
                {
                    SourceName = path,
                    LayerId = ex.LayerId,
                    LayerIndex = ex.LayerIndex,
                    Plane = ex.Plane,
                    PlaneCount = ex.PlaneCount,
                    OriginX = ex.OriginX,
                    OriginZ = ex.OriginZ,
                    CellSize = ex.CellSize,
                    Width = ex.Width,
                    Height = ex.Height,
                    SampleCount = ex.SampleCount,
                    MaximumSampleCount = ex.MaximumSampleCount,
                    ActualCount = ex.ActualCount,
                    ExpectedCount = (int?)ex.ExpectedCount,
                    Spacing = ex.Spacing,
                    ScaleMin = ex.ScaleMin,
                    ScaleMax = ex.ScaleMax,
                    RootOffset = ex.RootOffset,
                    DoorClearance = ex.DoorClearance,
                    EdgeFade = ex.EdgeFade,
                    ArchetypeCount = ex.ArchetypeCount,
                    ArchetypeId = ex.ArchetypeId,
                    ArchetypeIndex = ex.ArchetypeIndex,
                    Weight = ex.Weight,
                    TotalWeight = ex.TotalWeight,
                    MaterialId = ex.MaterialId,
                };
            }
            catch (ArgumentNullException ex) when (ex.ParamName == "density")
            {
                throw new TileWorldException(TileWorldRefusal.FoliageDensityNull, $"{path}: {ex.Message}", ex)
                { SourceName = path, LayerId = dto.Id, Field = "density" };
            }
        }
    }

    internal static TileClearanceSettings ClearanceFromDto(TileWorldClearanceDto dto)
    {
        if (dto.Rules is null)
            throw new TileClearanceArgumentException(TileWorldRefusal.ClearanceRulesNull,
                "Invalid clearance settings: rules cannot be null.", null)
            { Field = "rules" };
        return new TileClearanceSettings(dto.MeshRoot, dto.CellSize ?? TileClearanceSettings.DefaultCellSize,
            dto.WaiverTag, dto.Rules.Select((r, index) => r is null
                ? throw new TileClearanceArgumentException(TileWorldRefusal.ClearanceRuleNull,
                    "Invalid clearance settings: a rule entry cannot be null.", null)
                { RuleIndex = index }
                : new TileClearanceRule(r.Name, r.SubjectTags, r.ObstacleTags, r.Tolerance ?? 0f)).ToList());
    }

    static void ValidateClearanceDto(TileWorldClearanceDto? dto, string path)
    {
        if (dto is null) return;
        try { ClearanceFromDto(dto); }
        catch (TileClearanceArgumentException ex)
        {
            throw new TileWorldException(ex.Reason, $"{path}: {ex.Message}", ex)
            {
                SourceName = path,
                MeshRoot = ex.MeshRoot,
                CellSize = ex.CellSize,
                Minimum = ex.Minimum,
                Maximum = ex.Maximum,
                WaiverTag = ex.WaiverTag,
                RuleName = ex.RuleName,
                RuleCount = ex.RuleCount,
                RuleIndex = ex.RuleIndex,
                Field = ex.Field,
                Tolerance = ex.Tolerance,
                TagCount = ex.TagCount,
                TagIndex = ex.TagIndex,
                Tag = ex.Tag,
            };
        }
        catch (ArgumentNullException ex) when (ex.ParamName == "meshRoot")
        {
            throw new TileWorldException(TileWorldRefusal.ClearanceMeshRootNull, $"{path}: {ex.Message}", ex)
            { SourceName = path, Field = "meshRoot" };
        }
    }
}
