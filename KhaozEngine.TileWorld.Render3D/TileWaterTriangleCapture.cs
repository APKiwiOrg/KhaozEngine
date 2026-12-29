using System;
using System.Collections.Generic;
using KhaozEngine.Determinism;
using KhaozEngine.Render3D;
using KhaozEngine.TileWorld.Render3D;

namespace KhaozEngine.TileWorld;

internal static partial class TileWaterTrianglePreparation
{
    internal static Request Capture(TileWaterPreparation water, RegionCoord region, int plane,
        Func<RegionCoord, TileGroundSurfaceSnapshot?> sources, in TileWaterSourceContext context)
    {
        if (water.Planes.Length == 0) return Request.Empty;
        using var fp = DeterministicFpScope.Enter();
        var captured = new List<CapturedLevel>();
        var keys = new List<(RegionCoord Region, int Plane)>();
        var inspected = new HashSet<TileWaterOpticsDependency>();
        var observed = new List<(RegionCoord Region, TileGroundSurfaceSnapshot? Snapshot)>();
        var levels = new HashSet<float>();
        var rects = new List<WaterPlane>();
        foreach (WaterPlane first in water.Planes)
        {
            if (!levels.Add(first.SurfaceY)) continue;
            rects.Clear();
            foreach (WaterPlane p in water.Planes)
                if (p.SurfaceY == first.SurfaceY) rects.Add(p);
            CapturedLevel level = CaptureLevel(region, plane, first.SurfaceY, water.Padding, rects, sources, context,
                keys, inspected, observed);
            captured.Add(level);
            if (level.Failure is not null) break;
        }
        return new Request(captured.ToArray(), Distinct(observed), null);
    }

    internal sealed record CapturedLevel(LevelGeometry? Geometry, TileGroundSurfaceId[] Ids,
        TileWaterTriangleOutcome.Support[] Support, (RegionCoord Region, int Plane)[] SourceKeys,
        TileWaterSourceStamp? Availability, TileWaterOpticsFailure? Failure);

    internal sealed class Request(CapturedLevel[] levels,
        (RegionCoord Region, TileGroundSurfaceSnapshot? Snapshot)[] observed, TileWaterOpticsFailure? refusal)
    {
        internal static Request Empty { get; } = new([], [], null);

        internal static Request Refused(TileWaterOpticsFailure refusal) => new([], [], refusal);

        internal bool NeedsWorker => levels.Length > 0 && levels[0].Geometry is not null;

        internal IEnumerable<TileWaterSourceStamp> Stamps()
        {
            foreach (CapturedLevel level in levels)
                if (level.Availability is { } stamp) yield return stamp;
        }

        internal ReadOnlySpan<CapturedLevel> Levels => levels;
        internal ReadOnlySpan<(RegionCoord Region, TileGroundSurfaceSnapshot? Snapshot)> Observed => observed;

        internal TileWaterTriangleOutcome Certify(Action? onProof = null)
        {
            if (refusal is { } refused) return TileWaterTriangleOutcome.Empty.Refused(refused);
            if (levels.Length == 0) return TileWaterTriangleOutcome.Empty;
            using var fp = DeterministicFpScope.Enter();
            var fields = new TileWaterTriangleBuild[levels.Length];
            var ids = new List<TileGroundSurfaceId>();
            var support = new List<TileWaterTriangleOutcome.Support>();
            for (int i = 0; i < levels.Length; i++)
            {
                CapturedLevel level = levels[i];
                if (level.Geometry is not null) onProof?.Invoke();
                LevelResult result = level.Geometry?.Certify() ?? new(null, level.Failure);
                if (result.Failure is { } failure)
                    return new TileWaterTriangleOutcome([], [], level.SourceKeys, [], failure, level.Availability);
                fields[i] = result.Build!;
                ids.AddRange(level.Ids);
                support.AddRange(level.Support);
            }
            CapturedLevel last = levels[^1];
            return new TileWaterTriangleOutcome(fields, Distinct(ids), last.SourceKeys, support.ToArray(), null,
                last.Availability);
        }
    }

    static CapturedLevel CaptureLevel(RegionCoord region, int plane, float reference, float padding,
        List<WaterPlane> rects, Func<RegionCoord, TileGroundSurfaceSnapshot?> sources, TileWaterSourceContext context,
        List<(RegionCoord Region, int Plane)> keys, HashSet<TileWaterOpticsDependency> inspected,
        List<(RegionCoord Region, TileGroundSurfaceSnapshot? Snapshot)> observed)
    {
        TileWorldDocument document = context.Document;
        float tileSize = document.TileSize;
        double budget = PositionBudget(tileSize);
        TileRect domain = default;
        var selected = new List<SelectedSurface>();
        var support = new List<TileWaterTriangleOutcome.Support>();
        CapturedLevel Stop(TileWaterOpticsFailureKind kind, RegionCoord? missing = null) =>
            new(null, [], support.ToArray(), Distinct(keys), Stamp(inspected, context),
                new TileWaterOpticsFailure(region, plane, reference, kind, missing, domain));
        var certificates = new Bounds[rects.Count];
        var tiles = new Bounds[rects.Count];
        double domainX0 = double.PositiveInfinity, domainZ0 = double.PositiveInfinity;
        double domainX1 = double.NegativeInfinity, domainZ1 = double.NegativeInfinity;
        // Expand outward by displacement and the positional budget before narrowing anything.
        double reach = (double)padding + budget;
        for (int i = 0; i < rects.Count; i++)
        {
            WaterPlane p = rects[i];
            Bounds world = WorldBounds(p, reach);
            Bounds tile = TileBounds(world, tileSize);
            certificates[i] = world;
            tiles[i] = tile;
            domainX0 = Math.Min(domainX0, Math.Ceiling(tile.MinX) - 1);
            domainZ0 = Math.Min(domainZ0, Math.Ceiling(tile.MinZ) - 1);
            domainX1 = Math.Max(domainX1, Math.Floor(tile.MaxX));
            domainZ1 = Math.Max(domainZ1, Math.Floor(tile.MaxZ));
        }
        if (!(domainX0 >= int.MinValue && domainZ0 >= int.MinValue && domainX1 <= int.MaxValue &&
            domainZ1 <= int.MaxValue && domainX1 - domainX0 < WaterOpticsTriangleField.MaxDimension &&
            domainZ1 - domainZ0 < WaterOpticsTriangleField.MaxDimension))
            return Stop(TileWaterOpticsFailureKind.FieldTooLarge);
        domain = new TileRect((int)domainX0, (int)domainZ0, (int)(domainX1 - domainX0) + 1,
            (int)(domainZ1 - domainZ0) + 1);

        var absentRegions = new List<RegionCoord>();
        RegionCoord? missingSurface = null;
        RegionCoord min = RegionCoord.Of((int)domainX0, (int)domainZ0);
        RegionCoord max = RegionCoord.Of((int)domainX1, (int)domainZ1);
        Span<uint> validation = stackalloc uint[TileGroundSurfaceAudit.StackValidationWords];
        for (int rz = min.Rz; rz <= max.Rz; rz++)
            for (int rx = min.Rx; rx <= max.Rx; rx++)
            {
                var source = new RegionCoord(rx, rz);
                if (!Touches(source.OriginX, source.OriginZ, (long)source.OriginX + TileRegion.Size,
                    (long)source.OriginZ + TileRegion.Size, tiles)) continue;
                keys.Add((source, plane));
                TileGroundSurfaceSnapshot? accepted = sources(source);
                observed.Add((source, accepted));
                inspected.Add(new TileWaterOpticsDependency(source, null));
                byte availability = TileGroundHeightWitness.Availability(document, source);
                if (availability == 0)
                {
                    absentRegions.Add(source);
                    continue;
                }
                TileGroundSurfaceSnapshot? snapshot = availability == 2 ? accepted : null;
                if (snapshot is null || snapshot.Id.Region != source || snapshot.Id.Plane != plane ||
                    snapshot.TileSize != tileSize)
                {
                    missingSurface ??= source;
                    continue;
                }
                TileGroundSurfaceAudit audit = snapshot.SourceWitness;
                int words = audit.ValidationWordCount;
                Span<uint> visited = context.Reads is not null ? context.Reads.Visited(audit)
                    : words <= validation.Length ? validation[..words] : new uint[words];
                if (context.Reads is null) visited.Clear();
                var ranges = new List<int>();
                for (int k = 0; k < audit.Ranges.Length; k++)
                {
                    TileGroundSurfaceRange range = audit.Ranges[k];
                    if (!Touches(range.Tiles.X, range.Tiles.Z, range.Tiles.X1, range.Tiles.Z1, tiles)) continue;
                    if (!audit.IsRangeRepresentable(k)) return Stop(TileWaterOpticsFailureKind.FieldTooLarge);
                    // A strict-read fallback emitted a plausible mesh that cannot certify an optical bed.
                    if (!audit.IsRangeAvailable(k, out RegionCoord unavailable))
                    {
                        inspected.Add(new TileWaterOpticsDependency(unavailable, null));
                        return Stop(TileWaterOpticsFailureKind.MissingHeightData, unavailable);
                    }
                    if (!audit.IsRangeCurrent(k, document, context.Catalogs, context.Options, visited, context.Reads))
                    {
                        missingSurface ??= source;
                        break;
                    }
                    ranges.Add(k);
                    support.Add(new TileWaterTriangleOutcome.Support(snapshot, k));
                    foreach (int height in audit.HeightIndices(k))
                        foreach (RegionCoord candidate in audit.HeightReads[height].InspectedRegions)
                            inspected.Add(new TileWaterOpticsDependency(candidate, null));
                }
                selected.Add(new SelectedSurface(snapshot, ranges.ToArray()));
            }
        if (missingSurface is { } absent) return Stop(TileWaterOpticsFailureKind.MissingSurfaceData, absent);

        var geometry = new LevelGeometry(region, plane, reference, tileSize, budget, domain, certificates,
            selected.ToArray(), absentRegions.ToArray());
        var ids = new TileGroundSurfaceId[selected.Count];
        for (int i = 0; i < ids.Length; i++) ids[i] = selected[i].Snapshot.Id;
        return new(geometry, ids, support.ToArray(), Distinct(keys), Stamp(inspected, context), null);
    }

    static double PositionBudget(float tileSize) => Math.Min(0.0001, (double)tileSize / 1024);

    static Bounds WorldBounds(WaterPlane plane, double reach) =>
        new((double)plane.CenterX - plane.HalfExtentX - reach, (double)plane.CenterZ - plane.HalfExtentZ - reach,
            (double)plane.CenterX + plane.HalfExtentX + reach, (double)plane.CenterZ + plane.HalfExtentZ + reach);

    // World Z is minus tile Z, so the tile-space Z interval is reversed.
    static Bounds TileBounds(Bounds world, float size) =>
        new(world.MinX / size, -world.MaxZ / size, world.MaxX / size, -world.MinZ / size);

    internal static RegionCoord? FindSourceInReach(WaterPlane[] planes, float padding, float tileSize,
        Func<RegionCoord, bool> match)
    {
        using var fp = DeterministicFpScope.Enter();
        foreach (WaterPlane plane in planes)
        {
            Bounds tiles = TileBounds(WorldBounds(plane, (double)padding + PositionBudget(tileSize)), tileSize);
            double x0 = Math.Ceiling(tiles.MinX) - 1, z0 = Math.Ceiling(tiles.MinZ) - 1;
            double x1 = Math.Floor(tiles.MaxX), z1 = Math.Floor(tiles.MaxZ);
            if (!(x0 >= int.MinValue && z0 >= int.MinValue && x1 <= int.MaxValue && z1 <= int.MaxValue &&
                x1 - x0 < WaterOpticsTriangleField.MaxDimension && z1 - z0 < WaterOpticsTriangleField.MaxDimension)) continue;
            RegionCoord min = RegionCoord.Of((int)x0, (int)z0), max = RegionCoord.Of((int)x1, (int)z1);
            for (int z = min.Rz; z <= max.Rz; z++)
                for (int x = min.Rx; x <= max.Rx; x++)
                {
                    var region = new RegionCoord(x, z);
                    if (match(region)) return region;
                }
        }
        return null;
    }

    // Closed support: a block touching a certificate boundary participates.
    static bool Touches(double x0, double z0, double x1, double z1, Bounds[] tiles)
    {
        foreach (Bounds tile in tiles)
            if (x0 <= tile.MaxX && x1 >= tile.MinX && z0 <= tile.MaxZ && z1 >= tile.MinZ) return true;
        return false;
    }
}
