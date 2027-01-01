using System;
using System.Collections.Generic;
using KhaozEngine.Movement;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Movement;

/// <summary>Drops where something goes wrong in the middle of a tick.</summary>
public sealed class GroundPiecesDropInterruptionTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AFirstHoldThatIsCutShortLeavesTheNextTickAsIfNothingHadBeen(bool pieces, bool silent)
    {
        var water = new InterruptedWater();
        using var scene = new PiecesSlope(cut: 6, water: water);
        GroundNavigation map = pieces ? scene.Pieces.Navigation : scene.Whole;
        PiecesWalk walk = scene.Walk(map);
        water.Asked.Clear();
        Assert.Equal(RangeMoveStatus.Dropping, walk.Steer().Status);
        // The preview ends on the landing, and then the body asks about the place where it stands.
        int question = 1 + water.Asked.FindLastIndex(feet => feet.Y < 0.1f);
        List<WalkTick> undisturbed = scene.Walk(map).Go(240);
        int cut = 0;
        while (true)
        {
            walk = scene.Walk(map);
            water.At(++question, silent ? () => false : () => throw new TimeoutException());
            RangeMoveStatus? status = null;
            Exception? thrown = Record.Exception(() => status = walk.Steer().Status);
            Assert.True(water.Stop());
            // The pace of the first step is the first question after the hold, and the only one that has to be answered.
            if (thrown is InvalidOperationException || cut == 20) break;
            Assert.Equal(!silent, thrown is TimeoutException);
            if (status == RangeMoveStatus.Blocked) continue;
            cut++;
            PiecesWalk.Same(undisturbed, walk.Go(240));
        }
        Assert.InRange(cut, 5, 20);
    }
}
