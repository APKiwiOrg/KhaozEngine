using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.TileWorld.Physics.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Physics;

/// <summary>A body on its way to a slope that it only comes down, while its goal moves.</summary>
public class ContactTerrainMovingGoalTests
{
    private const float Top = 4f;

    [Theory]
    [InlineData(20, 1f)]
    [InlineData(200, 1f)]
    [InlineData(20, 7f)]
    [InlineData(200, 7f)]
    public void NobodyEntersTheSlopeForAGoalThatWentBackUp(int quota, float pace)
    {
        using var scene = new ContactTerrainScene(Top);
        GroundNavigation navigation = ContactTerrainRuntimeTests.Load(scene);
        using var pool = navigation.CreatePlanningWorkspaces(1, PathQueryBudget.Default);
        // The goal goes back up on each tick until the one that takes the body onto the slope. At the higher pace that is
        // the very tick that brings the answer.
        int enters = Descends(int.MaxValue);
        Assert.InRange(enters, 1, 400);
        for (int turn = 0; turn <= enters; turn++) Assert.Equal(-1, Descends(turn));

        int Descends(int turn)
        {
            var mover = new MoveToRange(navigation, new() { GoalRetargetTolerance = 0.1f, Planning = new(new(quota), pool) });
            MoveState body = OnTop(scene) with { SpeedScale = pace };
            for (int tick = 0; tick < Math.Min(turn, 400) + 200; tick++)
            {
                body = Step(scene, mover, body, tick < turn ? scene.To : Above(scene), tick);
                if (Feet(body).Y < Top - 0.01f) return tick;
            }
            mover.Reset();
            return -1;
        }
    }

    [Theory]
    [InlineData(20)]
    [InlineData(200)]
    public void AGoalThatWalksOnBelowTheSlopeCostsNoQuestion(int quota)
    {
        using var scene = new ContactTerrainScene(Top);
        GroundNavigation navigation = ContactTerrainRuntimeTests.Load(scene);
        using var pool = navigation.CreatePlanningWorkspaces(1, PathQueryBudget.Default);
        var mover = new MoveToRange(navigation, new() { GoalRetargetTolerance = 0.1f, Planning = new(new(quota), pool) });
        MoveState body = OnTop(scene);
        bool planned = false;
        for (int tick = 0; Feet(body).Y > Top - 0.01f; tick++)
        {
            body = Step(scene, mover, body, scene.To + new Vector3(0f, 0f, Math.Min(tick * 0.03f, 0.5f)), tick);
            Assert.False(planned && mover.PlanningPending, $"Asked again on tick {tick}.");
            planned |= !mover.PlanningPending;
            Assert.InRange(tick, 0, 400);
        }
    }

    [Fact]
    public void AGoalThatComesBackBeforeTheSlopeCostsNoQuestion()
    {
        using var scene = new ContactTerrainScene(Top);
        GroundNavigation navigation = ContactTerrainRuntimeTests.Load(scene);
        using var pool = navigation.CreatePlanningWorkspaces(1, PathQueryBudget.Default);
        var mover = new MoveToRange(navigation, new() { GoalRetargetTolerance = 0.1f, Planning = new(new(20), pool) });
        MoveState body = OnTop(scene);
        int strayed = 0;
        bool planned = false;
        for (int tick = 0; Feet(body).Y > Top - 0.01f; tick++)
        {
            bool strays = planned && Vector3.Distance(Feet(body), scene.From) < 0.15f;
            if (strays) strayed++;
            body = Step(scene, mover, body, strays ? Above(scene) : scene.To, tick);
            Assert.False(planned && mover.PlanningPending, $"Asked again on tick {tick}.");
            planned |= !mover.PlanningPending;
            Assert.InRange(tick, 0, 400);
        }
        Assert.InRange(strayed, 1, 20);
    }

    private static Vector3 Above(ContactTerrainScene scene) => scene.From + new Vector3(-0.25f, 0f, 0.75f);

    private static MoveState OnTop(ContactTerrainScene scene) => new()
    {
        Position = scene.From + Vector3.UnitY * ContactTerrainScene.Tuning.CapsuleHalfHeight,
        Grounded = true,
        SpeedScale = 1,
    };

    private static MoveState Step(ContactTerrainScene scene, MoveToRange mover, MoveState body, Vector3 goal, int tick)
    {
        var input = new PlayerPathInput(0.7f + tick * 0.1f);
        RangeSteering steering = mover.Tick(body, ContactTerrainScene.Tuning,
            ReachTarget.Point(goal + Vector3.UnitY * ContactTerrainScene.Tuning.CapsuleHalfHeight), 0f, false,
            ContactTerrainScene.Dt, scene.Context, input);
        return ContactTerrainRuntimeTests.Step(scene.Context, body, input.Command(steering, run: false));
    }

    private static Vector3 Feet(in MoveState body) => body.Position - Vector3.UnitY * ContactTerrainScene.Tuning.CapsuleHalfHeight;
}
