using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;
using static KhaozEngine.Tests.Physics.CertifiedGeneralSweepFixture;

namespace KhaozEngine.Tests.Physics;

public sealed class JoltSurvivorScratchTests
{
    [Fact, Trait("Category", "Native")]
    [Trait("Issue", "2086")]
    public void SelectedCompoundSweepSurvivesReentryAndReturnsEveryLoanAfterAnException()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        var owner = world.AddStatic(new CompoundShape([
            new(new SphereShape(0.5f), Pose.Identity),
            new(new BoxShape(Vector3.One), Pose.At(new(8, 0, 0))),
        ]), Pose.Identity);
        using var visible = world.CreateQueryViewExcludingStatics([]);
        using var hidden = world.CreateQueryViewExcludingStatics([owner]);
        var included = Assert.IsAssignableFrom<IPhysicsCapsuleGeometryQueries>(visible);
        var excluded = Assert.IsAssignableFrom<IPhysicsCapsuleGeometryQueries>(hidden);
        HitContains(Read(included), 1, 1);
        Clear(Read(excluded), 2);

        var active = new HashSet<object>();
        object? parent = null;
        object? child = null;
        bool fail = false;
        world.ObserveSweepScratchForTests = Observe;
        HitContains(Read(included), 1, 1);
        Assert.NotNull(parent);
        Assert.NotNull(child);
        Assert.NotSame(parent, child);
        Assert.Empty(active);

        object priorParent = parent;
        (parent, child, fail) = (null, null, true);
        Assert.Throws<AbortSweep>(ReadVisible);
        Assert.NotNull(parent);
        Assert.NotNull(child);
        Assert.Same(priorParent, parent);
        Assert.Empty(active);
        object aborted = parent;

        (parent, child, fail) = (null, null, false);
        HitContains(Read(included), 1, 1);
        Assert.NotNull(parent);
        Assert.Same(aborted, parent);
        Assert.NotNull(child);
        Assert.Empty(active);

        void ReadVisible() => Read(included);
        static CapsuleSweepResult Read(IPhysicsCapsuleGeometryQueries receiver) =>
            receiver.SweepCapsuleCertified(new CapsuleQueryDimensions(0.25f, 0.5f),
                Pose.At(new(0, 2, 0)), new(0, -2, 0), QueryFilter.StaticsOnly);

        void Observe(object loan, bool entering)
        {
            if (!entering)
            {
                Assert.True(active.Remove(loan));
                return;
            }
            Assert.True(active.Add(loan));
            if (parent is not null)
            {
                child = loan;
                return;
            }

            parent = loan;
            Clear(Read(excluded), 2);
            Assert.NotNull(child);
            Assert.Contains(parent, active);
            Assert.DoesNotContain(child, active);
            if (fail) throw new AbortSweep();
        }
    }

    sealed class AbortSweep : Exception;
}
