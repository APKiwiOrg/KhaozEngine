using System;
using System.Linq;
using KhaozEngine.Physics;

namespace KhaozEngine.TileWorld.Physics;

public sealed partial class TileWorldColliders
{
    internal static TileWorldColliders Build(TileWorldDocument document, TileWorldCatalogs catalogs,
        TileColliderOptions? options, string? capturedWorldId)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(catalogs);
        RequireTileSize(document.TileSize);
        if (capturedWorldId is not null && string.IsNullOrWhiteSpace(capturedWorldId))
            throw new ArgumentException("A movement world identity is required.", nameof(capturedWorldId));
        options ??= new TileColliderOptions();
        RequirePositive(options.WallThickness, nameof(TileColliderOptions.WallThickness));
        RequirePositive(options.WalkSurfaceThickness, nameof(TileColliderOptions.WalkSurfaceThickness));
        if (options.BlockedHeight is { } blockedHeight)
            RequirePositive(blockedHeight, nameof(TileColliderOptions.BlockedHeight));

        var regions = document.Regions.Keys.OrderBy(region => region.Rz).ThenBy(region => region.Rx).ToArray();
        using var hold = TileNativeWorld.Of(document).HoldCurrent(catalogs);
        var rows = TileNativeColliderRows.Read(hold, regions.Length, options.WallThickness,
            options.BlockedHeight ?? document.PlaneHeight, options.WalkSurfaceThickness);
        var snapshot = TileNativeColliderRows.Capture(hold, regions.Length, capturedWorldId is null);
        var captured = new TileMovementSnapshot(document, regions, snapshot);
        var colliders = new TileCollider[rows.Rows.Length];
        var owners = new TileColliderProvenance[rows.Rows.Length];
        for (int i = 0; i < rows.Rows.Length; i++)
        {
            var row = rows.Rows[i];
            var kind = (TileColliderKind)row.Kind;
            PhysicsShape shape = row.Vertices is { } vertices
                ? captured.WeakGroundMesh(row.Region, vertices, row.Indices!)
                : new BoxShape(row.HalfExtents);
            colliders[i] = new(kind, shape, new Pose(row.Position, row.Orientation));
            string owner = kind switch
            {
                TileColliderKind.Ground => FormattableString.Invariant($"ground/{row.Region.Rx}/{row.Region.Rz}/0"),
                TileColliderKind.Blocked => FormattableString.Invariant($"blocked/{row.Tile.Plane}/{row.Tile.X}/{row.Tile.Z}"),
                _ => FormattableString.Invariant($"placed/{row.ObjectId}"),
            };
            owners[i] = new(owner, row.Minimum, row.Maximum)
            {
                GroundRegion = kind == TileColliderKind.Ground ? row.Region : null,
            };
        }
        string worldId = capturedWorldId ?? snapshot.ContentId!;
        var medium = new TileMediumSampler(document, catalogs, regions, worldId, captured);
        var built = new TileWorldColliders(colliders, rows.Hash, new TileGroundSampler(document, regions), medium,
            owners, worldId, captured, DescribeExtent(document, regions, owners, captured, medium));
        GC.KeepAlive(rows.Rows);
        return built;
    }
}
