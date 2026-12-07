using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;

namespace KhaozEngine.TileWorld.Physics;

/// <summary>Identity from the same private captured lattice used by the installed ground's analytic field.</summary>
internal sealed partial class TileAnalyticSupportSource(TileMovementSnapshot snapshot, string worldId,
    TileColliderProvenance[] provenance) : IMovementFlatAnalyticSupportSource, IMovementAnalyticSupportCandidates, IMovementAnalyticCaptureSource
{
    readonly string _source = worldId + "/tile-ground-v1/" + snapshot.Ground.Fingerprint;
    readonly MovementSupportKey _owner = new(worldId, "tile-ground");
    readonly Func<float, float, float> _height = snapshot.Height;
    readonly Func<float, float, Vector3> _normal = snapshot.Normal;
    readonly Dictionary<string, RegionCoord> _groundRegions = provenance.Where(row => row.GroundRegion.HasValue)
        .ToDictionary(row => row.OwnerLocalId, row => row.GroundRegion!.Value, StringComparer.Ordinal);
    readonly ConcurrentDictionary<RegionCoord, int[]> _featureEnds = new();

    public bool Matches(Func<float, float, float> height, Func<float, float, Vector3>? normal, OrdinaryGroundSpace space) =>
        space == OrdinaryGroundSpace.World && height.Equals(_height) && normal is not null && normal.Equals(_normal);

    public MovementAvailability Describe(Vector2 absoluteAxis, out MovementSurfaceFeature feature)
    {
        feature = default;
        CapturedTileGround ground = snapshot.Ground;
        if (!ground.TryCoordinates(absoluteAxis.X, absoluteAxis.Y, out float tx, out float tz) ||
            tx != TileWorldSpace.TileX(absoluteAxis.X, ground.TileSize) ||
            tz != TileWorldSpace.TileZ(absoluteAxis.Y, ground.TileSize) ||
            tx < int.MinValue || tx >= int.MaxValue || tz < int.MinValue || tz >= int.MaxValue)
            return MovementAvailability.Unresolved;
        int x = (int)MathF.Floor(tx), z = (int)MathF.Floor(tz);
        int selected = DrawnGroundTriangle.Select(ground.Triangles(x, z), new(tx - x, tz - z), out _);
        return selected < 0 ? MovementAvailability.Unresolved : GetFeature(new(_source, Address(x, z), selected), out feature);
    }

    public MovementAvailability GetFeature(MovementSurfaceFeatureKey key, out MovementSurfaceFeature feature)
    {
        feature = default;
        if (!TryTriangle(key, out int x, out int z, out var triangle)) return MovementAvailability.Unresolved;
        Vector3 origin = TileWorldSpace.ToWorld(x, 0, z, snapshot.Ground.TileSize);
        feature = new(key, _owner, origin + triangle.A, origin + triangle.B, origin + triangle.C, triangle.Normal);
        return MovementAvailability.Known;
    }

    public MovementAvailability VisitCaptureCandidates(MovementSupportKey installedOwner, int feature,
        MovementAnalyticSupportCandidateVisitor visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        if (installedOwner.WorldId != _owner.WorldId || feature < 0 ||
            !_groundRegions.TryGetValue(installedOwner.LocalId, out var region)) return MovementAvailability.Unresolved;
        int[] ends = _featureEnds.GetOrAdd(region, BuildFeatureEnds);
        if (feature >= ends[^1]) return MovementAvailability.Unresolved;
        int first = 0, last = ends.Length;
        while (first < last)
        {
            int middle = first + (last - first) / 2;
            if (ends[middle] <= feature) first = middle + 1;
            else last = middle;
        }
        int x = region.OriginX + first % TileRegion.Size, z = region.OriginZ + first / TileRegion.Size;
        int part = feature - (first == 0 ? 0 : ends[first - 1]);
        return visitor(new(_source, Address(x, z), part)) ? MovementAvailability.Known : MovementAvailability.CapacityExceeded;
    }

    private int[] BuildFeatureEnds(RegionCoord region)
    {
        var ends = new int[TileRegion.Size * TileRegion.Size];
        int count = 0;
        // The ground installer emits TileGroundTriangles.Build order, with only the winding swapped.
        for (int cell = 0; cell < ends.Length; cell++)
        {
            int x = region.OriginX + cell % TileRegion.Size, z = region.OriginZ + cell / TileRegion.Size;
            count += snapshot.Ground.Triangles(x, z).Length;
            ends[cell] = count;
        }
        return ends;
    }

    public bool AreAdjacent(MovementSurfaceFeatureKey first, MovementSurfaceFeatureKey second)
    {
        if (!TryTriangle(first, out int ax, out int az, out var a) ||
            !TryTriangle(second, out int bx, out int bz, out var b)) return false;
        if (first == second) return true;
        if (Math.Abs((long)ax - bx) > 1 || Math.Abs((long)az - bz) > 1) return false;
        Span<Lattice> left = stackalloc Lattice[3] { At(ax, az, a.PlanA), At(ax, az, a.PlanB), At(ax, az, a.PlanC) };
        Span<Lattice> right = stackalloc Lattice[3] { At(bx, bz, b.PlanA), At(bx, bz, b.PlanB), At(bx, bz, b.PlanC) };
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                if (SharedEdge(left[i], left[(i + 1) % 3], right[j], right[(j + 1) % 3])) return true;
        return false;
    }

    public MovementAvailability VisitAdjacentCandidates(MovementSurfaceFeatureKey key, MovementAnalyticSupportCandidateVisitor visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        if (!TryTriangle(key, out int x, out int z, out _)) return MovementAvailability.Unresolved;
        // AreAdjacent first refuses any pair farther than one authored cell in either axis.
        // Visit every triangle in that exact key neighbourhood, leaving SharedEdge as the decider.
        for (int dz = -1; dz <= 1; dz++) for (int dx = -1; dx <= 1; dx++)
        {
            long nx = (long)x + dx, nz = (long)z + dz;
            if (nx < int.MinValue || nx > int.MaxValue || nz < int.MinValue || nz > int.MaxValue) continue;
            var triangles = snapshot.Ground.Triangles((int)nx, (int)nz);
            for (int part = 0; part < triangles.Length; part++)
                if (!visitor(new(_source, Address((int)nx, (int)nz), part))) return MovementAvailability.CapacityExceeded;
        }
        return MovementAvailability.Known;
    }

    bool TryTriangle(MovementSurfaceFeatureKey key, out int x, out int z, out DrawnGroundTriangle triangle)
    {
        x = (int)(key.Address >> 32);
        z = unchecked((int)key.Address);
        triangle = default;
        if (!key.IsValid || !string.Equals(key.Source, _source, StringComparison.Ordinal)) return false;
        ReadOnlySpan<DrawnGroundTriangle> triangles = snapshot.Ground.Triangles(x, z);
        if ((uint)key.Part >= (uint)triangles.Length) return false;
        triangle = triangles[key.Part];
        return true;
    }

    static long Address(int x, int z) => ((long)x << 32) | (uint)z;
    readonly record struct Lattice(long X, long Z);
    static Lattice At(int x, int z, TileLatticePoint point)
    {
        Vector2 local = TileTriangulation.Local(point);
        return new(2L * x + (int)(2 * local.X), 2L * z + (int)(2 * local.Y));
    }

    // Positive edge overlap in the original integer half-tile lattice. This also handles a mid-edge cut
    // meeting a full edge on the next tile. A common point alone never establishes adjacency.
    static bool SharedEdge(Lattice a, Lattice b, Lattice c, Lattice d)
    {
        long x = b.X - a.X, z = b.Z - a.Z;
        if (x * (c.Z - a.Z) != z * (c.X - a.X) || x * (d.Z - a.Z) != z * (d.X - a.X)) return false;
        return x != 0
            ? Math.Max(Math.Min(a.X, b.X), Math.Min(c.X, d.X)) < Math.Min(Math.Max(a.X, b.X), Math.Max(c.X, d.X))
            : Math.Max(Math.Min(a.Z, b.Z), Math.Min(c.Z, d.Z)) < Math.Min(Math.Max(a.Z, b.Z), Math.Max(c.Z, d.Z));
    }
}
