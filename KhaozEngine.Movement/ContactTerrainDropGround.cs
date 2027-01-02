using System;
using System.Numerics;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

/// <summary>What a body on its way down a slope asks the columns under both ends.</summary>
internal abstract class ContactTerrainDropGround
{
    /// <summary>Whether the body may rest on these feet.</summary>
    internal abstract bool Accepts(Vector3 feet);

    /// <summary>Whether a column lies within the radius of a steep face.</summary>
    internal abstract bool InBand(int x, int z);

    /// <summary>Whether feet may come down here first: beside a steep face or in the column of the target.</summary>
    internal abstract bool MayLand(Vector3 feet);

    /// <summary>Whether feet are in the column of the target.</summary>
    internal abstract bool AtTarget(Vector3 feet);
}

/// <summary>The ground of a whole map.</summary>
internal sealed class ContactTerrainDropMap(PhysicsNavBakeOptions options, NavAreaFootprint footprint,
    ContactTerrainBandIndex fringe, NavGrid target, NavLink link) : ContactTerrainDropGround
{
    internal override bool Accepts(Vector3 feet) => footprint.Accepts(feet);

    internal override bool InBand(int x, int z) => fringe.Covers(x, z);

    internal override bool MayLand(Vector3 feet)
    {
        int x = (int)Math.Floor((feet.X - (double)options.MinX) / options.CellSize);
        int z = (int)Math.Floor((feet.Z - (double)options.MinZ) / options.CellSize);
        return InBand(x, z) || x == link.ToX && z == link.ToZ;
    }

    internal override bool AtTarget(Vector3 feet)
    {
        var cell = target.CellOf(feet.X, feet.Z);
        return cell.X == link.ToX && cell.Z == link.ToZ;
    }
}
