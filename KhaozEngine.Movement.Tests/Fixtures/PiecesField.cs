using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;

namespace KhaozEngine.Tests.Movement.Fixtures;

/// <summary>Flat ground of one-metre cells with two walls, each with a gap at its other end. It has more cells than a
/// question compares with its goal before it searches, so whole and in pieces it costs the same work.</summary>
internal static class PiecesField
{
    internal const int Width = 200, Depth = 170;

    private static readonly Lazy<GroundNavigation> s_whole = new(() => SegmentAdmissionFixture.Flat(Width, Depth,
        Tuning.CapsuleRadius, allowsEdge: (x, z, nx, nz) =>
            Crosses(x, z, nx, nz, wall: 70, gap: 3) && Crosses(x, z, nx, nz, wall: 140, gap: 60)));

    internal static MoveTuning Tuning => MoveTuning.Default with { CapsuleRadius = 0.25f };

    internal static GroundNavigation Whole => s_whole.Value;

    /// <summary>Four blocks by three of one square, which begin at the corner of the field.</summary>
    internal static PathWorldPlace InOneSquare => new(0, 0);

    /// <summary>The same blocks, of which the upper two rows lie in another square. Its first row touches the border.</summary>
    internal static PathWorldPlace InTwoSquares => new(0, 192, 0f, -192f);

    internal static Vector3 Centre(float x, float z) => new(x, Tuning.CapsuleHalfHeight, z);

    internal static MoveState At(float x, float z) => new() { Position = Centre(x, z), Grounded = true, SpeedScale = 1f };

    internal static ReachTarget Target(float x, float z) => ReachTarget.Point(Centre(x, z));

    internal static GroundMoveContext Ground() => new((_, _) => 0f);

    private static bool Crosses(int x, int z, int nx, int nz, int wall, int gap)
        => x < wall == nx < wall || (Math.Abs(z - gap) <= 1 && Math.Abs(nz - gap) <= 1);
}
