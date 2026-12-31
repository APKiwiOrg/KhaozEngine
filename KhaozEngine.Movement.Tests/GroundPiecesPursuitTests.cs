using System;
using System.Numerics;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;
using static KhaozEngine.Tests.Movement.Fixtures.PiecesField;

namespace KhaozEngine.Tests.Movement;

/// <summary>Pursuits on a path world that changes while they plan.</summary>
public sealed class GroundPiecesPursuitTests
{
    private static readonly GroundNavigation Low = SegmentAdmissionFixture.Flat(64, 64, Tuning.CapsuleRadius);

    [Theory]
    [InlineData(1, GroundPursuitStatus.Ready, GroundPursuitDetail.None)]
    [InlineData(int.MaxValue, GroundPursuitStatus.NoPath, GroundPursuitDetail.MapChanged)]
    public void ARouteIsJudgedAgainWhenTheMapChangedAroundTheFirstTry(int changes, GroundPursuitStatus status,
        GroundPursuitDetail detail)
    {
        using var pieces = new PathWorldLoader(Low, InOneSquare).LoadAll();
        using var context = Ground();
        var pursuit = new GroundPursuit(new GroundPlanner(pieces.Navigation, straighten: true, MissingBlocks.Stop),
            pieces.Navigation.Map.Routes, Judge, follow: null);

        var found = pursuit.Admit(At(5.5f, 5.5f), Tuning, Target(20.5f, 5.5f), new(200f, 400f, 0.5f), context);

        Assert.Equal((status, detail), (found.Status, found.Detail));
        pursuit.Reset();
        changes = 0;
        pieces.Edit(new(0, 0));
        Assert.Equal(0ul, pieces.OldBlocks.routes);

        bool Judge(Vector3 from, Vector3 to)
        {
            if (changes-- <= 0) return pieces.Navigation.AllowsSegment(from, to);
            pieces.Edit(new(0, 0));
            return pieces.Navigation.AllowsSegment(from, to);
        }
    }
}
