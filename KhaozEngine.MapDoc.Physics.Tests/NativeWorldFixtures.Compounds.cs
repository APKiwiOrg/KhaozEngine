using System;
using System.Numerics;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Physics;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.Physics;

namespace KhaozEngine.Tests.MapDoc.Physics;

internal static partial class NativeWorldFixtures
{
    internal static MapBuiltWorld BuildNestedCompound(int levels)
    {
        PhysicsShape shape = NestedCompoundShape(levels);
        var source = new NativeWorldAssetSource();
        MapAssetRef mesh = source.Add(SharedMeshId, "mesh:nested-compound");
        MapAssetRef collider = source.Add("nested-compound.collider", ColliderBytes(shape));
        MapAssetRef root = source.Add("nested-compound.assets", new JsonObject
        {
            ["payloadVersion"] = 1,
            // The authored render extent ends before the seam. Only the installed collider adds tile X 1.
            ["assets"] = new JsonArray(Asset("nested-compound", new(-1, -0.5f, -0.5f), new(0.453125f, 0.5f, 0.5f), collider.Id, null)),
            ["resources"] = new JsonArray(Resource(mesh, MapResourceKind.Mesh), Resource(collider, MapResourceKind.Collider))
        }.ToJsonString());
        var assets = MapAssetClosure.Load(new[] { root }, source);
        var document = new MapDocument
        {
            Id = "nested-compound-world",
            TileSize = 64,
            ResolverIdentity = new(1, 2),
            SupportRecipe = MapSupportRecipe.AuthoredBindingsV2,
            NativeAssets = new() { root },
            Bounds = new() { MinX = 0, MinZ = -64, MaxX = 64, MaxZ = 0 },
            PlayableBounds = new() { MinX = 0, MinZ = -64, MaxX = 64, MaxZ = 0 }
        };
        document.Placements.Add(new()
        {
            Id = "nested-compound",
            Kind = "prop",
            AssetId = "nested-compound",
            X = 63.5f,
            Y = 0,
            Z = 0,
            Scale = 1
        });
        return MapWorldBuilder.Build(document, assets, Options());
    }

    internal static MapBuiltWorld BuildRotationCancellation(bool orientedChild, bool preciseYaw, bool extremeOffset)
    {
        float offset = extremeOffset ? 655360.25f : 1024.25f;
        float z = extremeOffset ? 63.9375f : 64f;
        int tileX = extremeOffset ? 926784 : 1408;
        var inner = new CompoundShape(new[] { new CompoundChild(new BoxShape(new(1f / 1024, 0.5f, 1f / 1024)),
            new Pose(Vector3.Zero, orientedChild ? new Quaternion(0, 1, 0, 0) : Quaternion.Identity)) });
        var shape = new CompoundShape(new[] { new CompoundChild(inner, Pose.At(new(offset, 0, offset))) });
        var source = new NativeWorldAssetSource();
        MapAssetRef mesh = source.Add(SharedMeshId, "mesh:rotation-cancellation");
        MapAssetRef collider = source.Add("rotation-cancellation.collider", ColliderBytes(shape));
        // A visual marker at the root cannot add the missing tile on behalf of the remote collider.
        JsonObject asset = Asset("rotation-cancellation", Vector3.Zero, Vector3.Zero, collider.Id, null);
        MapAssetRef root = source.Add("rotation-cancellation.assets", new JsonObject
        {
            ["payloadVersion"] = 1,
            ["assets"] = new JsonArray(asset),
            ["resources"] = new JsonArray(Resource(mesh, MapResourceKind.Mesh), Resource(collider, MapResourceKind.Collider))
        }.ToJsonString());
        var document = new MapDocument
        {
            Id = "rotation-cancellation-world",
            TileSize = 64,
            ResolverIdentity = new(1, 2),
            SupportRecipe = MapSupportRecipe.AuthoredBindingsV2,
            NativeAssets = new() { root },
            Bounds = new() { MinX = tileX, MinZ = 0, MaxX = tileX + 64, MaxZ = 64 },
            PlayableBounds = new() { MinX = tileX, MinZ = 0, MaxX = tileX + 64, MaxZ = 64 }
        };
        document.Placements.Add(new()
        {
            Id = "rotation-cancellation",
            Kind = "prop",
            AssetId = "rotation-cancellation",
            X = 0,
            Y = 0,
            Z = z,
            Yaw = (float)(Math.PI / 4),
            Scale = 1
        });
        if (preciseYaw)
            document.NativeResourceTransforms = new[] { new MapStandaloneResourceTransform(MapPrefabChildKind.Placement,
                "rotation-cancellation", new(0, 0, z, Math.PI / 4, 1), new string('a', 64)) };
        return MapWorldBuilder.Build(document, MapAssetClosure.Load(new[] { root }, source), Options());
    }
}
