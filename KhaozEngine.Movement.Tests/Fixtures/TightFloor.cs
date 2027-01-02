using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;

namespace KhaozEngine.Tests.Movement.Fixtures;

/// <summary>A floor with other captured ground so near to it that no body fits between, and a wall with a way around its
/// end. Under a deck the level stays in doubt beside the middle of a column. Over ground it never does.</summary>
internal sealed record TightFloor(float Floor, float Other, MoveTuning Tuning, float FeetAbove)
{
    internal const float Cell = 0.25f;
    private const int Side = 80;

    internal static readonly Vector2 Start = new(4.125f, 4.125f), End = new(14.125f, 5.125f);

    internal static TightFloor Of(bool underDeck) => underDeck
        ? new(0f, 0.42f, MoveTuning.Default with { CapsuleRadius = 0.15f, CapsuleHalfHeight = 0.2f }, 0.05f)
        : new(0.65f, 0f, MoveTuning.Default with { CapsuleRadius = 0.4f, CapsuleHalfHeight = 0.5f }, 0.001f);

    internal GroundNavigation Bake()
    {
        const int Count = Side * Side;
        var options = new PhysicsNavBakeOptions(0, 0, Side * Cell, Side * Cell, Cell, 8, 9, 0.8f, 2 * Count, 2 * Count);
        var starts = new int[Count + 1];
        var surfaces = new PhysicsNavSurface[2 * Count];
        (float low, float high) = Floor < Other ? (Floor, Other) : (Other, Floor);
        for (int i = 0; i < Count; i++)
        {
            starts[i] = 2 * i;
            surfaces[2 * i] = new(low, high - low, 0u);
            surfaces[2 * i + 1] = new(high, float.PositiveInfinity, 0u);
        }
        starts[Count] = 2 * Count;
        var columns = PhysicsNavColumns.Own(options, Side, Side, starts, surfaces, []);
        return SegmentAdmissionFixture.BuildLayers(new NavAreaFootprint(columns, options, Tuning, default), Tuning, [Floor],
            allowsEdge: (x, z, nx, nz) => x < 40 == nx < 40 || (z >= 40 && nz >= 40));
    }

    internal GroundMoveContext Ground() => new((_, _) => Floor + FeetAbove);

    internal MoveState At(Vector2 place) => new()
    {
        Position = new(place.X, Floor + FeetAbove + Tuning.CapsuleHalfHeight, place.Y),
        Grounded = true,
        SpeedScale = 1f,
    };

    internal ReachTarget Target => ReachTarget.Point(At(End).Position);
}
