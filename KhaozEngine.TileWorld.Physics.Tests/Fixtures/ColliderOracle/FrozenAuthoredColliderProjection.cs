using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Physics;

namespace KhaozEngine.Tests.TileWorld.Physics;

/// <summary>The frozen managed projection used by the authored tile trace.</summary>
internal static class FrozenAuthoredColliderProjection
{
    const int Plane = 0;

    internal static TileObject[] PlacedObjects(TileWorldDocument document, RegionCoord[] regions) =>
        regions.SelectMany(c => document.GetRegion(c)!.Objects
                .Where(o => o.Plane == Plane)
                .OrderBy(o => o.Z).ThenBy(o => o.X).ThenBy(o => o.Id))
            .ToArray();

    internal static void AddAuthoredBoxes(TileWorldDocument document, TileWorldCatalogs catalogs, TileObject[] objects,
        List<TileCollider> into, List<TileColliderProvenance> provenance)
    {
        var corners = TileLoadedCorners.Of(document);
        foreach (var item in objects)
            if (catalogs.Archetype(item.ArchetypeId) is { IsRoof: false } archetype && TileCollisionBoxes.Describes(archetype))
                AddBoxes(document, corners, archetype, item, into, provenance);
    }

    static void AddBoxes(TileWorldDocument document, TileLoadedCorners corners, TileObjectArchetype archetype,
        TileObject o, List<TileCollider> into, List<TileColliderProvenance>? provenance)
    {
        foreach (TileCollisionBox? box in archetype.CollisionBoxes!)
        {
            if (!TileCollisionBoxes.TryPlace(document, corners, archetype, o, box, out TilePlacedCollisionBox placed))
                continue;
            into.Add(new TileCollider(TileColliderKind.Object, new BoxShape(placed.HalfExtents),
                new Pose(placed.Centre, placed.Orientation)));
            provenance?.Add(FrozenTileColliderProvenance.Capture(FormattableString.Invariant($"placed/{o.Id}"), into[^1]));
        }
    }

    internal static void AddWalkSurfaces(TileWorldDocument document, TileWorldCatalogs catalogs, TileObject[] placed,
        float thickness, List<TileCollider> into, List<TileColliderProvenance>? provenance)
    {
        float tileSize = document.TileSize;
        foreach (TileObject o in placed)
        {
            if (catalogs.Archetype(o.ArchetypeId) is not { IsRoof: false, WalkSurfaces: { Count: > 0 } surfaces } archetype)
                continue;

            // Null extents use the footprint's half sizes.
            TileObjectPlacement.AnchorPlanar(tileSize, archetype, o, out float anchorX, out float anchorZ);
            TileObjectPlacement.PlanarBasis(archetype, o.Rotation, out float cos, out float sin);
            float anchorY = document.HeightAt(anchorX, anchorZ, o.Plane);
            float footX = archetype.SizeX * tileSize * 0.5f, footZ = archetype.SizeZ * tileSize * 0.5f;
            bool quarterTurn = (cos == 0f && MathF.Abs(sin) == 1f) || (sin == 0f && MathF.Abs(cos) == 1f);
            Quaternion orientation = quarterTurn
                ? Quaternion.Identity
                : TileObjectPlacement.YawOrientation(TileObjectPlacement.YawRadians(archetype, o.Rotation));

            foreach (TileWalkSurface? surface in surfaces)
            {
                if (surface is null) continue;
                float minX = surface.MinX ?? -footX, maxX = surface.MaxX ?? footX;
                float minZ = surface.MinZ ?? -footZ, maxZ = surface.MaxZ ?? footZ;
                if (!(minX < maxX && minZ < maxZ)) continue;

                // Halving a wide sum or width can fit even when the float operation would overflow.
                double localX = ((double)minX + maxX) * 0.5, localZ = ((double)minZ + maxZ) * 0.5;
                float halfX = (float)(((double)maxX - minX) * 0.5), halfZ = (float)(((double)maxZ - minZ) * 0.5);
                float centreX = anchorX + (float)localX * cos + (float)localZ * sin;
                float centreZ = anchorZ + (float)localZ * cos - (float)localX * sin;
                if (!float.IsFinite(centreX)) centreX = (float)(anchorX + localX * cos + localZ * sin);
                if (!float.IsFinite(centreZ)) centreZ = (float)(anchorZ + localZ * cos - localX * sin);
                if (quarterTurn && sin != 0f) (halfX, halfZ) = (halfZ, halfX);

                float top = (float)((double)anchorY + surface.Height);
                float bottom = (float)((double)top - thickness);
                var centre = new Vector3(centreX, (float)((double)top - thickness * 0.5f), centreZ);
                var halfExtents = new Vector3(halfX, thickness * 0.5f, halfZ);
                if (!FrozenTileColliderBounds.HoldsBox(centre, halfExtents, bottom, top, orientation)) continue;

                into.Add(new TileCollider(TileColliderKind.WalkSurface,
                    new BoxShape(halfExtents), new Pose(centre, orientation)));
                provenance?.Add(FrozenTileColliderProvenance.Capture(FormattableString.Invariant($"placed/{o.Id}"), into[^1]));
            }
        }
    }
}
