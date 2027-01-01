using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Movement;

/// <summary>Drops where something goes wrong in the middle of a tick.</summary>
public sealed class GroundPiecesDropInterruptionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NobodyLeavesTheGroundWhenThePathWorldEndsInTheSameTick(bool slope)
    {
        var water = new InterruptedWater();
        using PiecesDrop? edge = slope ? null : new PiecesDrop(cut: 0, water: water);
        using PiecesSlope? hill = slope ? new PiecesSlope(cut: 0, water: water) : null;
        PiecesWalk Walk(GroundNavigation map) => hill?.Walk(map) ?? edge!.From(PiecesDrop.Above, map);
        GroundNavigation whole = hill?.Whole ?? edge!.Whole;
        int lands = 1 + Walk(whole).Go(240).FindLastIndex(tick => tick.Status == RangeMoveStatus.Dropping);
        int onTheGround = 0, inTheAir = 0;
        // Every question until the body leaves, and some of those on its way down.
        for (int tick = 1, next; tick < lands; tick = next)
        {
            PiecesWalk undisturbed = Walk(whole);
            for (int before = 0; before < tick; before++) undisturbed.Tick();
            int step = undisturbed.Body.Grounded ? 1 : 4;
            next = tick + step;
            water.Asked.Clear();
            undisturbed.Steer();
            // On the ground the mover asks for the pace once more when the drop has decided, and an end there is one after it.
            int questions = water.Asked.Count - (undisturbed.Body.Grounded ? 1 : 0);
            for (int question = 1; question <= questions; question += step)
            {
                using PathWorldLoader pieces = new PathWorldLoader(whole).LoadAll();
                PiecesWalk walk = Walk(pieces.Navigation);
                for (int before = 0; before < tick; before++) walk.Tick();
                MoveState body = walk.Body;
                float feet = walk.Feet.Y;
                water.At(question, () =>
                {
                    pieces.World.Dispose();
                    return true;
                });

                RangeMoveStatus status = walk.Steer().Status;

                Assert.True(water.Stop());
                Assert.NotEqual(RangeMoveStatus.Dropping, status);
                List<WalkTick> rest = [];
                Exception? told = Record.Exception(() => rest = walk.Go(120));
                // A body that comes down beside its goal needs no map any more, so its host hears nothing.
                Assert.True(told is InvalidOperationException || rest[^1].Status == RangeMoveStatus.InRange,
                    $"{told} after question {question} of tick {tick}");
                Assert.True(walk.Body.Grounded);
                Assert.Equal(body.Grounded ? feet : 0f, walk.Feet.Y, 3);
                Assert.Equal(0UL, pieces.OldBlocks.drops);
                if (body.Grounded) onTheGround++;
                else inTheAir++;
            }
        }
        Assert.True(onTheGround > 0 && inTheAir > 0, $"{onTheGround} on the ground, {inTheAir} in the air");
    }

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
