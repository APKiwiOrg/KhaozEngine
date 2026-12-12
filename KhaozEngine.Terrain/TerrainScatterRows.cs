using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Terrain;

internal sealed class TerrainScatterRows
{
    private readonly Dictionary<string, uint> _idIndices = new(StringComparer.Ordinal);
    private readonly List<string> _ids = [];
    private uint? _nullId;

    internal readonly List<khaoz_terrain_prop_kind> Kinds = [];
    internal readonly List<khaoz_terrain_area> Areas = [];
    internal readonly List<khaoz_terrain_point> Points = [];

    internal static bool IsBuiltIn(IArea2D? area) => area is DiscArea2D or BoxArea2D or PolygonArea2D;

    internal uint Intern(string id)
    {
        if (id is null)
            return _nullId ??= AddId(id!);
        if (!_idIndices.TryGetValue(id, out uint index))
        {
            index = AddId(id);
            _idIndices.Add(id, index);
        }
        return index;
    }

    private uint AddId(string id)
    {
        uint index = (uint)_ids.Count;
        _ids.Add(id);
        return index;
    }

    internal uint AddKinds(ReadOnlySpan<PropKind> kinds)
    {
        uint offset = (uint)Kinds.Count;
        foreach (PropKind kind in kinds)
            Kinds.Add(new() { id_index = Intern(kind.Id), weight = kind.Weight });
        return offset;
    }

    internal uint AddArea(IArea2D area)
    {
        uint index = (uint)Areas.Count;
        khaoz_terrain_area native = default;
        switch (area)
        {
            case DiscArea2D disc:
                native.kind = (uint)khaoz_terrain_area_kind.KHAOZ_TERRAIN_AREA_DISC;
                native.data.disc = disc.Describe();
                break;
            case BoxArea2D box:
                native.kind = (uint)khaoz_terrain_area_kind.KHAOZ_TERRAIN_AREA_BOX;
                native.data.box = box.Describe();
                break;
            case PolygonArea2D polygon:
                ReadOnlySpan<Vector2> points = polygon.Points;
                native.kind = (uint)khaoz_terrain_area_kind.KHAOZ_TERRAIN_AREA_POLYGON;
                native.data.polygon.point_offset = (uint)Points.Count;
                native.data.polygon.point_count = (uint)points.Length;
                foreach (Vector2 point in points)
                    Points.Add(new() { x = point.X, z = point.Y });
                break;
            default:
                throw new InvalidOperationException("Only built-in areas have a native descriptor.");
        }
        Areas.Add(native);
        return index;
    }

    internal khaoz_terrain_placement Describe(PropPlacement placement) => new()
    {
        id_index = Intern(placement.Id),
        x = placement.X,
        y = placement.Y,
        z = placement.Z,
        scale = placement.Scale,
        yaw = placement.Yaw,
        variant = placement.Variant,
    };

    internal List<PropPlacement> Decode(ReadOnlySpan<khaoz_terrain_placement> placements)
    {
        var result = new List<PropPlacement>(placements.Length);
        foreach (var placement in placements)
            result.Add(new(_ids[(int)placement.id_index], placement.x, placement.y, placement.z, placement.scale,
                placement.yaw, placement.variant));
        return result;
    }
}
