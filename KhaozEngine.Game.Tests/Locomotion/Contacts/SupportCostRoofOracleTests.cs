using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Locomotion.Contacts;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public sealed class SupportCostRoofOracleTests(ITestOutputHelper output)
{
    static readonly MoveTuning Tuning = SupportGateCostScenes.Tuning;

    // A paced climb along +X from the floor toward a 0.25 tread at x 0.3, beside a ceiling over z 0.1 and beyond, its
    // underside at 1.85. The roof point that stops the climb is the ceiling's edge, off the axis, where the capsule's
    // rounded top lies below its apex.
    [Theory, MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    [Trait("Category", "PhysicsParity")]
    public void AnOffAxisRoofLimitIsWhereThePacedBodyStops(bool candidate)
    {
        using var scene = new SupportFootprintScene(candidate);
        Install(new BoxShape(new(2, 0.1f, 2)), Pose.At(new(0, -0.1f, 0)));
        Install(new BoxShape(new(1.35f, 0.125f, 2)), Pose.At(new(1.65f, 0.125f, 0)));
        Install(new BoxShape(new(2, 0.1f, 1)), Pose.At(new(0, 1.95f, 1.1f)));
        using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(scene.Physics).AcquireQueryReadLease();
        ContactQueryContext queries = DryQueries.For(null, null, scene.Physics, lease, Tuning);
        const float dt = 1f / 30f;
        double budget = (double)Tuning.MaxStepClimbSpeed * dt;
        GroundStepResult result = GroundCore.Step(Vector3.Zero, new Vector2(Tuning.WalkSpeed * dt, 0), dt, Tuning,
            new GroundCoreSettings(), queries);
        var axis = new Vector2(result.Feet.X, result.Feet.Z);
        double? roof = SupportCostRoofOracle.Limit(scene, axis, 0.2, 0.25, Tuning);
        double rho = 0.1 - axis.Y, flatTop = 1.85 - 2 * (double)Tuning.CapsuleHalfHeight - ShellMotion.ContactSkin;
        output.WriteLine($"end {result.Feet}, footing {result.Footing}, support {result.Support.Height:R}, " +
            $"limit {roof:R}, flat top {flatTop:R}");
        Assert.NotNull(roof);
        double limit = roof.Value;
        Assert.Equal(GroundFooting.Walkable, result.Footing);
        Assert.InRange(Math.Abs(result.Support.Height - 0.25), 0, result.Support.HeightError + 1e-6);
        Assert.True(result.Feet.X > 0.1f, $"The climb moved {result.Feet}");
        Assert.InRange(rho, 0.001, 0.2);
        // The roof binds below the budgeted height and the tread, and the rounded top lifts it above a flat top.
        Assert.True(limit < budget && limit > flatTop + 0.001, $"Limit {limit:R}");
        Assert.InRange(Math.Abs(result.Feet.Y - limit), 0, 0.001);
        Assert.True(SupportCostExecution.PacedEndReaches(result.Feet.Y, 0.25, 0, budget, limit));
        // A lag beyond the roof limit fails, though a flat top model would have excused it.
        Assert.True(limit - 0.005 > flatTop - 0.001);
        Assert.False(SupportCostExecution.PacedEndReaches(limit - 0.005, 0.25, 0, budget, limit));

        void Install(BoxShape box, Pose pose)
        {
            if (candidate) SupportFootprintSourceFixture.InstallPolyhedron(scene, box, pose);
            else scene.Install(box, pose);
        }
    }

    public static IEnumerable<object[]> AuthoredCostRows() => PhysicsBackendWorlds.WithBackends([["box"], ["hull"], ["mesh"]]);

    [Theory, MemberData(nameof(AuthoredCostRows)), Trait("Category", "PhysicsParity")]
    public void DryCostTickKeepsItsAuthoredSupportAndPlacement(string kind, bool candidate)
    {
        var row = new SupportCostRow("flat " + kind);
        using var execution = new SupportCostExecution(row, "DryTick", SupportGateCostScenes.AuthoredFlat(kind, candidate));
        var reads = new List<SupportFindObservation>();
        var prior = SupportQueryDiagnostics.Exchange(SupportQueryDiagnostics.ThreadState.Fresh(true) with { Find = reads.Add });
        SupportCostOutput tick;
        try { tick = execution.Invoke(); }
        finally { SupportQueryDiagnostics.Exchange(prior); }

        Assert.NotEmpty(reads);
        bool matched = true;
        foreach (var read in reads)
        {
            execution.CheckFind(read, out bool agrees);
            matched &= agrees;
        }
        var checkedTick = execution.CheckGeometry(tick, matched);
        Assert.True(checkedTick.GeometryMatchesOracle);
        Assert.True(checkedTick.GeometryPassed);
        Assert.InRange(Math.Abs(checkedTick.EndFeet.Y), 0, 0.001);
        Assert.True(checkedTick.Motion.X > 0);
    }
}
