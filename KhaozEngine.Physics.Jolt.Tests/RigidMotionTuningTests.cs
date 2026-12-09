using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class RigidMotionTuningTests
{
    private static readonly BoxShape Box = new(new Vector3(0.5f));

    [NativeFact, Trait("NativePhysicsStageCanary", "true")]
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

    [Theory, Trait("Category", "Native")]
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

    [Theory, Trait("Category", "Native")]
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
            () => world.SetDynamicVelocity(body, Vector3.UnitY, oversize));
        Assert.Equal(PhysicsWorldFailureReason.VelocityMagnitudeOutOfRange, writeRefusal.Reason);
        Assert.Equal((ulong)body.Value, writeRefusal.LogicalId);
        world.GetDynamicVelocity(body, out Vector3 linear, out Vector3 angular);
        Assert.Equal(Vector3.Zero, linear);
        Assert.Equal(Vector3.Zero, angular);
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(false)]
    [InlineData(true)]
    public void ExplicitSpringFrequencyChangesJointDeflection(bool weld)
    {
        float soft = JointDeflection(weld, 2);
        float stiff = JointDeflection(weld, 20);
        Assert.True(soft > stiff, $"Soft deflection {soft} m, stiff deflection {stiff} m.");
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(false)]
    [InlineData(true)]
    public void HingeOrSliderSpringFrequencyChangesPinAndAlignmentDeflection(bool slider)
    {
        var soft = LoadedJoint(slider, 2);
        var stiff = LoadedJoint(slider, 20);
        Assert.True(soft.Transverse > stiff.Transverse);
        Assert.True(soft.Alignment > stiff.Alignment);
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(false)]
    [InlineData(true)]
    public void TunedUnlimitedHingeKeepsTwistFree(bool fullTurnRange)
    {
        using JoltPhysicsWorld world = CreateWithoutGravity();
        var twist = 2 * Vector3.UnitX;
        var body = world.AddDynamic(Box, Pose.Identity, new DynamicBodyDescription(1) { AngularVelocity = twist });
        var joint = AxialJoint(body, slider: false, Vector3.Zero);
        if (fullTurnRange)
            joint = joint.WithAngularLimit(-MathF.PI, MathF.PI);
        world.AddConstraint(joint.WithSpring(2, 0.5f));

        StepForOneSecond(world);

        world.GetDynamicVelocity(body, out _, out Vector3 angular);
        Assert.Equal(twist, angular);
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TunedJointDriveFollowsRetargeting(bool slider, bool servo)
    {
        using JoltPhysicsWorld world = CreateWithoutGravity();
        var body = world.AddDynamic(Box, Pose.Identity, DynamicBodyDescription.WithMass(1));
        var joint = AxialJoint(body, slider, Vector3.Zero).WithSpring(2, 0.5f);
        joint = (slider, servo) switch
        {
            (true, true) => joint.WithSliderServo(0),
            (true, false) => joint.WithSliderMotor(0),
            (false, true) => joint.WithHingeServo(0),
            _ => joint.WithHingeMotor(0),
        };
        var handle = world.AddConstraint(joint);
        world.Step(1f / 60f);
        world.SetConstraintTarget(handle, 0.5f);

        StepForOneSecond(world);

        if (servo)
        {
            var pose = world.GetDynamicPose(body);
            float position = slider ? pose.Position.X : 2 * MathF.Atan2(pose.Orientation.X, pose.Orientation.W);
            Assert.InRange(position, 0.45f, 0.55f);
        }
        else
        {
            world.GetDynamicVelocity(body, out Vector3 linear, out Vector3 angular);
            if (slider)
                Assert.InRange(linear.X, 0.45f, 0.55f);
            else
                Assert.InRange(angular.X, -0.55f, -0.45f);
        }
    }

    [Fact, Trait("Category", "Native")]
    public void LimitedHingeRefusesExplicitSpringTuning()
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var body = world.AddDynamic(Box, Pose.Identity, DynamicBodyDescription.WithMass(1));
        var joint = AxialJoint(body, slider: false, Vector3.Zero).WithAngularLimit(-0.5f, 0.5f);

        var refusal = Assert.Throws<PhysicsWorldException>(() => world.AddConstraint(joint.WithSpring(2, 0.5f)));
        Assert.Equal(PhysicsWorldFailureReason.UnsupportedSpringTuning, refusal.Reason);
    }

    [Fact, Trait("Category", "Native")]
    public void TunedSliderSpringFrequencyChangesAxialStopDeflection()
    {
        float soft = SliderTravel(2);
        float stiff = SliderTravel(20);
        Assert.True(stiff >= 1, $"Stiff slider travel {stiff} m did not reach the 1 m stop.");
        Assert.True(soft > stiff, $"Soft slider travel {soft} m, stiff slider travel {stiff} m.");
    }

    private static float SliderTravel(float frequency)
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(
            JoltWorldOptions.Default with { Gravity = 9.81f * Vector3.UnitX });
        var body = world.AddDynamic(Box, Pose.Identity, new DynamicBodyDescription(1) { SleepThreshold = 0 });
        world.AddConstraint(AxialJoint(body, slider: true, Vector3.Zero).WithSpring(frequency, 0.5f));

        StepForOneSecond(world);

        return world.GetDynamicPose(body).Position.X;
    }

    private static (float Transverse, float Alignment) LoadedJoint(bool slider, float frequency)
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.4f);
        var body = world.AddDynamic(Box, new Pose(Vector3.UnitX, rotation),
            new DynamicBodyDescription(1) { SleepThreshold = 0 });
        world.AddConstraint(AxialJoint(body, slider, -Vector3.UnitX).WithSpring(frequency, 0.5f));

        StepForOneSecond(world);

        var pose = world.GetDynamicPose(body);
        var bodyAxis = Vector3.Transform(Vector3.UnitX, pose.Orientation);
        var anchor = pose.Position - bodyAxis;
        var alignment = slider
            ? 1 - MathF.Abs(Quaternion.Dot(rotation, pose.Orientation))
            : Vector3.Cross(Vector3.UnitX, bodyAxis).Length();
        return (MathF.Abs(anchor.Y), alignment);
    }

    private static ConstraintDescription AxialJoint(DynamicBodyHandle body, bool slider, Vector3 localAnchor)
    {
        var world = ConstraintAttachment.AtWorld(Vector3.Zero);
        var attached = ConstraintAttachment.OnBody(body);
        return slider
            ? ConstraintDescription.SliderJoint(world, attached, Vector3.Zero, localAnchor, Vector3.UnitX, -1, 1)
            : ConstraintDescription.HingeJoint(world, attached, Vector3.Zero, localAnchor, Vector3.UnitX, Vector3.UnitX);
    }

    private static JoltPhysicsWorld CreateWithoutGravity()
        => JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });

    private static void StepForOneSecond(JoltPhysicsWorld world)
    {
        for (int tick = 0; tick < 60; ++tick)
            world.Step(1f / 60f);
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

        StepForOneSecond(world);

        return -world.GetDynamicPose(body).Position.Y;
    }
}
