using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class RigidMotionTuningTests
{
    private static readonly BoxShape Box = new(new Vector3(0.5f));

    [NativeFact]
    public void InitialVelocitySurvivesTheFirstStepWithoutForces()
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        Vector3 initialLinear = new(600, 20, 0);
        Vector3 initialAngular = new(0, 0, 60);
        var body = world.AddDynamic(Box, Pose.Identity, new DynamicBodyDescription(1)
        {
            LinearVelocity = initialLinear,
            AngularVelocity = initialAngular,
        });
        world.Step(1f / 60f);
        world.GetDynamicVelocity(body, out Vector3 linear, out Vector3 angular);
        Assert.Equal(initialLinear, linear);
        Assert.Equal(initialAngular, angular);
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExplicitVelocitySurvivesWrite(bool kinematic)
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var body = world.AddDynamic(Box, Pose.Identity, new DynamicBodyDescription(kinematic ? 0 : 1));
        Vector3 nextLinear = new(0, -650, 20);
        Vector3 nextAngular = new(0, -70, 10);
        world.SetDynamicVelocity(body, nextLinear, nextAngular);
        world.GetDynamicVelocity(body, out Vector3 linear, out Vector3 angular);
        Assert.Equal(nextLinear, linear);
        Assert.Equal(nextAngular, angular);
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void OversizeVelocityIsRefusedDuringInstallAndWrite(bool install)
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var oversize = new Vector3(float.MaxValue, 0, 0);
        if (install)
        {
            var refusal = Assert.Throws<PhysicsWorldException>(() => world.AddDynamic(
                Box, Pose.Identity, new DynamicBodyDescription(1) { LinearVelocity = oversize }));
            Assert.Equal(PhysicsWorldFailureReason.VelocityMagnitudeOutOfRange, refusal.Reason);
            Assert.Empty(world.CopyLiveLeafBounds());
            return;
        }

        var body = world.AddDynamic(Box, Pose.Identity, DynamicBodyDescription.WithMass(1));
        var writeRefusal = Assert.Throws<PhysicsWorldException>(
            () => world.SetDynamicVelocity(body, Vector3.Zero, oversize));
        Assert.Equal(PhysicsWorldFailureReason.VelocityMagnitudeOutOfRange, writeRefusal.Reason);
        Assert.Equal((ulong)body.Value, writeRefusal.LogicalId);
        world.GetDynamicVelocity(body, out Vector3 linear, out Vector3 angular);
        Assert.Equal(Vector3.Zero, linear);
        Assert.Equal(Vector3.Zero, angular);
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExplicitSpringFrequencyChangesJointDeflection(bool weld)
    {
        float soft = JointDeflection(weld, 2);
        float stiff = JointDeflection(weld, 20);
        Assert.True(soft - stiff > 0.02f, $"Soft deflection {soft} m, stiff deflection {stiff} m.");
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void HingeOrSliderRefusesUnsupportedSpringTuning(bool slider)
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var body = world.AddDynamic(Box, Pose.Identity, DynamicBodyDescription.WithMass(1));
        var anchor = ConstraintAttachment.AtWorld(Vector3.Zero);
        var attached = ConstraintAttachment.OnBody(body);
        var joint = slider
            ? ConstraintDescription.SliderJoint(anchor, attached, Vector3.Zero, Vector3.Zero, Vector3.UnitX, -1, 1)
            : ConstraintDescription.HingeJoint(anchor, attached, Vector3.Zero, Vector3.Zero, Vector3.UnitX, Vector3.UnitX);

        var refusal = Assert.Throws<PhysicsWorldException>(() => world.AddConstraint(joint.WithSpring(2, 0.5f)));
        Assert.Equal(PhysicsWorldFailureReason.UnsupportedSpringTuning, refusal.Reason);
    }

    private static float JointDeflection(bool weld, float frequency)
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var body = world.AddDynamic(Box, Pose.Identity, new DynamicBodyDescription(1) { SleepThreshold = 0 });
        var anchor = ConstraintAttachment.AtWorld(Vector3.Zero);
        var attached = ConstraintAttachment.OnBody(body);
        var joint = weld
            ? ConstraintDescription.WeldJoint(anchor, attached, Vector3.Zero)
            : ConstraintDescription.BallSocketJoint(anchor, attached, Vector3.Zero, Vector3.Zero);
        world.AddConstraint(joint.WithSpring(frequency, 1));

        for (int tick = 0; tick < 60; ++tick)
            world.Step(1f / 60f);

        return -world.GetDynamicPose(body).Position.Y;
    }
}
