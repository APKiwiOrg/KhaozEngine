using System;
using static KhaozEngine.TileWorld.TileValueEquality;

namespace KhaozEngine.TileWorld;

internal sealed class TileCatalogImage
{
    private readonly TileWorldCatalogs _selection;
    private readonly byte[] _rows;
    private readonly TileCatalogRows _frozen;

    internal ReadOnlySpan<byte> Rows => _rows;

    internal TileCatalogImage(TileWorldCatalogs selection, TileCatalogRows staged)
    {
        _selection = selection;
        _rows = staged.Encode();
        _frozen = TileCatalogRows.Decode(_rows);
    }

    internal bool SameSelection(TileCatalogImage? previous) =>
        previous is not null && _selection == previous._selection && Rows.SequenceEqual(previous.Rows);

    internal bool Matches(TileWorldCatalogs? catalog) => catalog == _selection && MatchesValues(_selection);

    internal bool MatchesValues(TileWorldCatalogs catalog)
    {
        if (catalog.MaterialCount != _frozen.Materials.Length ||
            catalog.ArchetypeCount != _frozen.Archetypes.Length) return false;
        var materials = catalog.MaterialEntries();
        foreach (var row in _frozen.Materials)
        {
            if (!materials.MoveNext()) return false;
            var (key, value) = materials.Current;
            if (key != row.Key || value is null || catalog.MaterialOrigin(key) != (row.SourceName, row.IsFile) ||
                !SameMaterial(row.Value, value)) return false;
        }
        var archetypes = catalog.ArchetypeEntries();
        foreach (var row in _frozen.Archetypes)
        {
            if (!archetypes.MoveNext()) return false;
            var (key, value) = archetypes.Current;
            if (key != row.Key || value is null || catalog.ArchetypeOrigin(key) != (row.SourceName, row.IsFile) ||
                !SameArchetype(row.Value, value)) return false;
        }
        return true;
    }

    private static bool SameMaterial(GroundMaterial a, GroundMaterial b) =>
        a.Id == b.Id && a.Name == b.Name && a.Color == b.Color && a.Texture == b.Texture &&
        a.NormalTexture == b.NormalTexture && a.RoughnessTexture == b.RoughnessTexture &&
        a.HeightTexture == b.HeightTexture && SameBits(a.HeightBlendSharpness, b.HeightBlendSharpness) &&
        (a.Feather is null) == (b.Feather is null) && SameBits(a.Feather?.WidthMetres, b.Feather?.WidthMetres) &&
        SameBits(a.Feather?.Breakup, b.Feather?.Breakup) && a.AntiTiling == b.AntiTiling && a.Kind == b.Kind &&
        SameBits(a.TilesPerMetre, b.TilesPerMetre) && a.Steep?.Material == b.Steep?.Material &&
        SameBits(a.Steep?.FromDegrees, b.Steep?.FromDegrees) && SameBits(a.Steep?.ToDegrees, b.Steep?.ToDegrees);

    private static bool SameArchetype(TileObjectArchetype a, TileObjectArchetype b)
    {
        if (a.Id != b.Id || a.Name != b.Name || a.MeshRef != b.MeshRef || a.LodMeshRef != b.LodMeshRef ||
            a.SizeX != b.SizeX || a.SizeZ != b.SizeZ || a.CollisionKind != b.CollisionKind ||
            a.IsRoof != b.IsRoof || a.Interactive != b.Interactive || !SameBits(a.YawOffsetDegrees, b.YawOffsetDegrees) ||
            !SameTags(a.Tags, b.Tags) || !SameBits(a.CollisionHeight, b.CollisionHeight) ||
            a.WalkSurfaces?.Count != b.WalkSurfaces?.Count || a.CollisionBoxes?.Count != b.CollisionBoxes?.Count)
            return false;
        for (int i = 0; i < a.WalkSurfaces?.Count; i++)
        {
            var x = a.WalkSurfaces[i];
            var y = b.WalkSurfaces![i];
            if (x is null || y is null) { if (x != y) return false; continue; }
            if (!SameBits(x.Height, y.Height) || !SameBits(x.MinX, y.MinX) || !SameBits(x.MaxX, y.MaxX) ||
                !SameBits(x.MinZ, y.MinZ) || !SameBits(x.MaxZ, y.MaxZ)) return false;
        }
        for (int i = 0; i < a.CollisionBoxes?.Count; i++)
        {
            var x = a.CollisionBoxes[i];
            var y = b.CollisionBoxes![i];
            if (x is null || y is null) { if (x != y) return false; continue; }
            if (!SameBits(x.MinX, y.MinX) || !SameBits(x.MaxX, y.MaxX) || !SameBits(x.MinY, y.MinY) ||
                !SameBits(x.MaxY, y.MaxY) || !SameBits(x.MinZ, y.MinZ) || !SameBits(x.MaxZ, y.MaxZ) ||
                !SameBits(x.YawDegrees, y.YawDegrees)) return false;
        }
        return true;
    }
}
