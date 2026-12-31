using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using KhaozEngine.Physics;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Physics;
using static KhaozEngine.Tests.TileWorld.Physics.TileWorldPhysicsTestData;

namespace KhaozEngine.Tests.TileWorld.Physics;

internal static class TileColliderAnswerOracle
{
    internal static TileWorldDocument SeamedWorld()
    {
        var document = RoughWorld(new(1, -1), new(0, -1), new(-2, 1));
        document.TileSize = 0.875f;
        document.GetOrCreateRegion(new(2, 2));
        for (int turn = 3; turn >= 0; turn--)
        {
            document.AddObject("wall_corner", 60 + 2 * turn, -60, 0, turn);
            document.AddObject("wall", 60 + 2 * turn, -63, 0, turn);
            document.AddObject("deck", 61 + 2 * turn, -55, 0, turn);
        }
        var bench = document.AddObject("bench_boxed", 12, -52, 0, 1);
        document.AddObject("diag_boxed", 12, -52, 0, 2).Id = bench.Id;
        document.AddObject("deck_skewed", 15, -50, 0, 3);
        document.AddObject("bench", 16, -32, 0, 3);
        document.AddObject("diag_wall", 17, -32, 0, 0);
        document.AddObject("undefined_é_𐐀", 18, -32, 0, 0);
        document.AddObject("roof_boxed", 19, -32, 0, 1);
        document.AddObject("wall", 18, -32, 1, 1);
        document.SetUnderlay(3, -61, 1, 1);
        document.SetCornerHeightCm(3, -61, 1, 1800);
        document.SetUnderlay(62, -10, 0, 0);
        document.SetSettings(63, -10, 0, TileSettings.Blocked);
        document.SetSettings(64, -10, 0, TileSettings.NoDraw);
        for (int x = 62; x < 66; x++)
            document.SetUnderlay(x, -9, 0, Water);
        return document;
    }

    internal static TileWorldDocument SignedEdgeWorld()
    {
        var document = new TileWorldDocument();
        document.GetOrCreateRegion(RegionCoord.Of(int.MaxValue, 0));
        document.GetOrCreateRegion(RegionCoord.Of(int.MinValue, 0));
        document.SetUnderlay(int.MaxValue, 0, 0, 1);
        document.SetUnderlay(int.MinValue, 0, 0, 1);
        document.SetCornerHeightCm(int.MinValue, 0, 0, -101);
        document.SetCornerHeightCm(int.MaxValue, 0, 0, 203);
        return document;
    }

    internal static string[] Capture(TileWorldDocument document, TileWorldColliders built)
    {
        using var shapes = new MemoryStream();
        using var bounds = new MemoryStream();
        using var poses = new BinaryWriter(shapes);
        using var extents = new BinaryWriter(bounds);
        poses.Write(built.Colliders.Count);
        foreach (var collider in built.Colliders)
        {
            poses.Write((byte)collider.Kind);
            PropCollisionFormat.Write(collider.Shape, shapes);
            Write(poses, collider.Pose.Position);
            poses.Write(collider.Pose.Orientation.X);
            poses.Write(collider.Pose.Orientation.Y);
            poses.Write(collider.Pose.Orientation.Z);
            poses.Write(collider.Pose.Orientation.W);

            TileColliderProvenance provenance = TileColliderProvenance.Capture("", collider);
            Write(extents, provenance.AbsoluteMinimum);
            Write(extents, provenance.AbsoluteMaximum);
        }
        Write(extents, built.MovementExtent.Minimum);
        Write(extents, built.MovementExtent.Maximum);
        extents.Write(built.MovementExtent.AnalyticMinimumY!.Value);
        extents.Write(built.MovementExtent.AnalyticMaximumY!.Value);

        var regions = document.Regions.Keys.OrderBy(r => r.Rz).ThenBy(r => r.Rx).ToArray();
        var snapshot = new TileMovementSnapshot(document, regions);
        return [ Digest(shapes), Digest(bounds), Convert.ToHexString(built.Hash),
            snapshot.Ground.Fingerprint, built.MovementWorldId ];
    }

    static string Digest(MemoryStream bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes.GetBuffer().AsSpan(0, (int)bytes.Length)));

    static void Write(BinaryWriter writer, Vector3 value)
    {
        writer.Write(value.X);
        writer.Write(value.Y);
        writer.Write(value.Z);
    }
}
