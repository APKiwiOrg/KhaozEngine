using System.Numerics;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Movement;

[Collection("AllocSensitive")]
public sealed class GroundPiecesSlopeProgressTests(ITestOutputHelper output)
{
    private const int TicksPerSecond = 30;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALongDescentArrivesWithoutReplanning(bool overPieces)
    {
        var tuning = PiecesSlope.Tuning with { Gravity = 0.6f };
        using var scene = new ContactTerrainFixture(6f, terrainEvidence: true, tuning: tuning, maxEdgeProbeSteps: 240);
        GroundNavigation whole = scene.Capture.BuildProfile(tuning, default,
            new GroundProfileOptions { MaxDropMetres = 6f, AllowTerrainDescents = true });
        using PathWorldLoader pieces = new PathWorldLoader(whole).LoadAll();
        var walk = new PiecesWalk(new MoveToRange(overPieces ? pieces.Navigation : whole), PiecesSlope.Standing(scene.From),
            tuning, ReachTarget.Point(scene.To + Vector3.UnitY * tuning.CapsuleHalfHeight), 0.01f, true, scene.Context);

        int dropping = 0;
        NavPath? route = null;
        RangeMoveStatus status = default;
        for (int tick = 0; tick < 240; tick++)
        {
            status = walk.Tick().Status;
            if (status == RangeMoveStatus.InRange) break;
            if (status != RangeMoveStatus.Dropping) continue;
            route ??= Assert.IsType<NavPath>(walk.Mover.ActivePathForTests);
            Assert.Same(route, walk.Mover.ActivePathForTests);
            dropping++;
        }

        output.WriteLine($"Drop duration {dropping} ticks; final status {status} at {walk.Feet}.");
        Assert.Equal(RangeMoveStatus.InRange, status);
        Assert.True(dropping * PiecesWalk.Dt > 3f);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void ABodyHeldBeforeItsSlopeCanLeaveUntilItsTimeRunsOut(bool overPieces, bool letGo) => HoldBeforeTheSlope(overPieces, letGo);

    [Fact]
    [Trait(WholeMapOnly.Reason, WholeMapOnly.NoTimeLimit)]
    public void ABodyHeldBeforeItsSlopeOnAWholeMapHasNoTimeThatRunsOut() => HoldBeforeTheSlope(overPieces: false, letGo: false);

    private void HoldBeforeTheSlope(bool overPieces, bool letGo)
    {
        using var scene = new PiecesSlope(cut: 6, oldBlockBytes: 0);
        Vector3 top = PiecesSlope.Above - new Vector3(0.05f, 0f, 0f);
        PiecesWalk walk = scene.Walk(overPieces ? scene.Pieces.Navigation : scene.Whole, from: top);
        int heldTicks = (letGo ? 5 : 6) * TicksPerSecond;
        int firstBlocked = 0;
        RangeSteering steering = walk.Steer();
        Assert.Equal(RangeMoveStatus.Following, steering.Status);
        Assert.True(steering.WorldDirection.X > 0);
        for (int tick = 2; tick <= heldTicks + (letGo ? 0 : 2); tick++)
        {
            steering = walk.Steer();
            if (steering.Status != RangeMoveStatus.Blocked) continue;
            firstBlocked = tick;
            break;
        }

        output.WriteLine($"First blocked tick {firstBlocked}; tick at the held position ended {steering.Status}.");
        Assert.Equal(top, walk.Feet);
        if (letGo)
        {
            Assert.Equal(0, firstBlocked);
            var remaining = walk.Go(240);
            Assert.Contains(remaining, tick => tick.Status == RangeMoveStatus.Dropping);
            Assert.Equal(RangeMoveStatus.InRange, remaining[^1].Status);
        }
        else if (overPieces)
        {
            Assert.InRange(firstBlocked, heldTicks, heldTicks + 2);
            Assert.Equal(RangeMoveStatus.Blocked, walk.Steer().Status);
            Assert.Equal(0u, scene.Pieces.Edit(scene.Landing).reason);
            Assert.Equal(0UL, scene.Pieces.OldBlocks.drops);
        }
        else
        {
            Assert.Equal(0, firstBlocked);
        }
    }
}
