using System.Collections.Generic;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Footprint = KhaozEngine.Tests.WorldData.Tiles.Oracle.ReachOracle.Footprint;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Maps and targets for the reach cases, built once as a product map and as the frozen map.</summary>
internal static class TileReachScenes
{
    private const int Most = int.MaxValue, Least = int.MinValue, LastRegion = Most / 64, FirstRegion = -LastRegion - 1;

    internal sealed class Scene
    {
        private readonly Dictionary<MapOracle.RegionCoord, ushort[][]> _frozen = [];

        internal Scene(int planes, params (int Rx, int Rz)[] regions)
        {
            Product = new TileCollisionMap(planes);
            Planes = planes;
            foreach (var (rx, rz) in regions)
            {
                Product.EnsureRegion(new(rx, rz));
                MapOracle.EnsureRegion(_frozen, planes, new(rx, rz));
            }
        }

        internal int Planes { get; }
        internal TileCollisionMap Product { get; }
        internal MovementOracle.Map Frozen => new(_frozen, Planes);
        internal Footprint[] Targets { get; set; } = [];
        internal int Plane { get; set; }

        internal void Flag(int x, int z, TileCollisionFlags flags)
        {
            Product.Or(x, z, Plane, flags);
            MapOracle.Or(_frozen, x, z, Plane, (ushort)flags);
        }

        internal void Remove(int rx, int rz)
        {
            Product.RemoveRegion(new(rx, rz));
            MapOracle.RemoveRegion(_frozen, new(rx, rz));
        }
    }

    internal static readonly string[] Names = ["open", "walls", "crowded", "seam", "missing", "removed", "limits"];

    internal static Scene Build(string name) => name switch
    {
        "open" => new Scene(1, (0, 0)) { Targets = [new(20, 20, 1, 1), new(30, 30, 2, 2), new(40, 12, 3, 1), new(12, 40, 4, 4)] },
        "walls" => Scattered(sparse: true),
        "crowded" => Scattered(sparse: false),
        "seam" => Seam(),
        "missing" => new Scene(1, (0, 0)) { Targets = [new(0, 0, 2, 2), new(63, 63, 1, 1), new(63, 30, 2, 3), new(100, 100, 2, 2)] },
        "removed" => Removed(),
        _ => Limits(),
    };

    /// <summary>Random walls, corners and blocked tiles around each target, one sided ones included, on plane 1.</summary>
    private static Scene Scattered(bool sparse)
    {
        var scene = new Scene(2, (0, 0)) { Plane = 1, Targets = [new(12, 12, 1, 1), new(30, 14, 2, 2), new(46, 14, 1, 3), new(20, 36, 4, 4)] };
        uint state = sparse ? 0x9e3779b9u : 0x85ebca6bu;
        foreach (var target in scene.Targets)
            for (int z = target.Z - 6; z < target.Z + target.Height + 6; z++)
                for (int x = target.X - 6; x < target.X + target.Width + 6; x++)
                {
                    uint roll = Next(ref state);
                    if (roll % (sparse ? 5u : 2u) != 0) continue;
                    var flags = (TileCollisionFlags)(1u << (int)(Next(ref state) % 9));
                    if (!sparse && Next(ref state) % 3 == 0) flags |= (TileCollisionFlags)(1u << (int)(Next(ref state) % 9));
                    scene.Flag(x, z, flags);
                }
        return scene;
    }

    private static Scene Seam()
    {
        var scene = new Scene(1, (-1, -1), (0, -1), (-1, 0), (0, 0))
        {
            Targets = [new(-1, -1, 2, 2), new(0, 20, 1, 1), new(-20, -1, 3, 2), new(-1, 30, 1, 1)],
        };
        scene.Flag(-2, -1, TileCollisionFlags.WallE);
        scene.Flag(1, 0, TileCollisionFlags.WallW);
        scene.Flag(-1, 1, TileCollisionFlags.Blocked);
        scene.Flag(-1, 20, TileCollisionFlags.WallE);
        scene.Flag(0, 31, TileCollisionFlags.CornerSW);
        scene.Flag(-20, -2, TileCollisionFlags.WallN);
        return scene;
    }

    private static Scene Removed()
    {
        var scene = new Scene(1, (0, 0), (1, 0), (0, 1)) { Targets = [new(63, 10, 2, 2), new(62, 30, 1, 1), new(10, 63, 2, 2)] };
        scene.Flag(64, 12, TileCollisionFlags.Blocked);
        scene.Remove(1, 0);
        return scene;
    }

    /// <summary>Targets on the first and last tiles of an int, where offsets leave the range or wrap.</summary>
    private static Scene Limits()
    {
        var scene = new Scene(1, (FirstRegion, FirstRegion), (LastRegion, LastRegion), (FirstRegion, LastRegion), (LastRegion, FirstRegion), (0, 0))
        {
            Targets =
            [
                new(Least, Least, 1, 1), new(Least, 5, 2, 2), new(Most - 2, Most - 2, 2, 2), new(Most - 1, Least, 1, 2),
                new(Most, 5, 1, 1), new(5, Most, 1, 1), new(Most, Most, 0, 3), new(20, 20, -1, 1),
                new(Most - 20, Most - 20, 2, 2), new(Least + 24, Least + 24, 1, 1),
            ],
        };
        scene.Flag(Most, Most - 1, TileCollisionFlags.WallW);
        scene.Flag(Least + 1, Least, TileCollisionFlags.WallN);
        return scene;
    }

    private static uint Next(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return state;
    }
}
