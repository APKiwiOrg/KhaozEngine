using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using JoltSpike.Trace;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class PhysicsCheckpointTests
{
    [Fact]
    public void CheckpointRestoresTopologyAndContinuesCanonicalTicks()
    {
        using var fixture = File.OpenRead(Path.Combine(System.AppContext.BaseDirectory, "ordered-world.bin"));
        var operations = PhysicsFixtureStream.Read(fixture);
        TraceFile expected = FixtureRunner.Run(operations, JoltWorkerMode.Single);
        TraceFile actual = FixtureRunner.Run(operations, JoltWorkerMode.Single, restoreTick: 32);
        Assert.NotEmpty(expected.Ticks);
        var retained = expected.Ticks.SelectMany(tick => tick.Fields);
        Assert.Contains(retained, field => field.Path == "constraint[1].solver.positionLambda.y" && field.Bits != 0);
        Assert.Contains(retained, field => field.Path.StartsWith("contactCache.", StringComparison.Ordinal) &&
            field.Path.EndsWith(".normalLambda", StringComparison.Ordinal) && field.Bits != 0);
        Assert.Contains(retained, field => field.Path.StartsWith("body[", StringComparison.Ordinal) &&
            field.Path.EndsWith(".solver.nativeIdDigest", StringComparison.Ordinal));
        Assert.Contains(retained, field => field.Path.StartsWith("contactCache.", StringComparison.Ordinal) &&
            field.Path.EndsWith(".sortKeyDigest", StringComparison.Ordinal));
        var restoredTick = Assert.Single(actual.Ticks, sample => sample.Tick == 32);
        Assert.Contains(restoredTick.Fields, field => field.Path.StartsWith("solveOrder.", StringComparison.Ordinal) &&
            field.Path.Contains("part[", StringComparison.Ordinal));
        Assert.Contains(restoredTick.Fields, field => field.Path.StartsWith("contactCache.", StringComparison.Ordinal) &&
            field.Path.Contains("part[", StringComparison.Ordinal));
        Assert.Null(CanonicalTickFields.FirstDifference(expected, actual));
        Assert.Equal(expected.Ticks.Length, actual.Ticks.Length);
        foreach (var (a, b) in expected.Ticks.Zip(actual.Ticks))
            Assert.Equal(a.Hash, b.Hash);
    }

    [Fact]
    public void TraceDiffNamesFirstChangedScalar()
    {
        PhysicsTickRecord first = new(12, [new("body[4].linear.x", 0x3f800000)]);
        PhysicsTickRecord changed = new(12, [new("body[4].linear.x", 0x40000000)]);
        var expected = new TraceFile([first]);
        var actual = new TraceFile([changed]);

        Assert.Equal(new TraceDifference(12, "body[4].linear.x", 0x3f800000, 0x40000000),
            CanonicalTickFields.FirstDifference(expected, actual));
        Assert.False(CanonicalTickFields.Hash(first).AsSpan().SequenceEqual(CanonicalTickFields.Hash(changed)));
    }

    [Fact]
    public void CanonicalHashDistinguishesNativeBodyIdsAtTheSameTick()
    {
        using var repeated = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using var reused = JoltPhysicsWorld.Create(JoltWorldOptions.Default);

        for (int index = 0; index < 2; index++)
        {
            var body = repeated.AddStatic(new BoxShape(Vector3.One), Pose.Identity);
            repeated.RemoveStatic(body);
        }
        var first = reused.AddStatic(new BoxShape(Vector3.One), Pose.Identity);
        var second = reused.AddStatic(new BoxShape(Vector3.One), Pose.Identity);
        reused.RemoveStatic(first);
        reused.RemoveStatic(second);

        repeated.AddStatic(new BoxShape(Vector3.One), Pose.Identity);
        reused.AddStatic(new BoxShape(Vector3.One), Pose.Identity);
        repeated.Step(1f / 60f);
        reused.Step(1f / 60f);

        var repeatedTick = CanonicalTickFields.Capture(repeated, []);
        var reusedTick = CanonicalTickFields.Capture(reused, []);
        Assert.Equal(repeatedTick.Tick, reusedTick.Tick);
        Assert.Equal(repeated.StaticGeometryGeneration, reused.StaticGeometryGeneration);
        var repeatedDigest = Assert.Single(repeatedTick.Fields,
            field => field.Path.EndsWith(".solver.nativeIdDigest", StringComparison.Ordinal));
        var reusedDigest = Assert.Single(reusedTick.Fields,
            field => field.Path.EndsWith(".solver.nativeIdDigest", StringComparison.Ordinal));
        Assert.NotEqual(repeatedDigest.Bits, reusedDigest.Bits);
        Assert.False(repeatedTick.Hash.AsSpan().SequenceEqual(reusedTick.Hash));
    }

    [Fact]
    public void RestoreRetainsTheOuterFeatureMapAndProofRefusalForAPartitionedHull()
    {
        const int sides = 130;
        var points = new Vector3[sides * 2];
        for (int index = 0; index < sides; index++)
        {
            float angle = index * (2 * MathF.PI / sides);
            float y = 8 * MathF.Cos(angle), z = 8 * MathF.Sin(angle);
            points[2 * index] = new(-1, y, z);
            points[2 * index + 1] = new(1, y, z);
        }

        using var source = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        StaticHandle body = source.AddStatic(new ConvexHullShape(points), Pose.Identity);
        var installed = Assert.Single(source.CopyLiveLeafBounds());
        using var restored = JoltPhysicsWorld.Restore(source.ReadCheckpoint());
        var rebound = Assert.Single(restored.CopyLiveLeafBounds());
        Assert.NotEqual(installed.shape, rebound.shape);
        Assert.Equal(installed.logical_id, rebound.logical_id);
        Assert.Equal(installed.generation, rebound.generation);
        Assert.Equal(installed.leaf_id, rebound.leaf_id);
        var faces = source.CopyShapeFaces(installed.shape);
        Assert.NotEmpty(faces);
        Assert.Equal(faces, restored.CopyShapeFaces(rebound.shape));

        Vector3 start = new(-3, 0.25f, 0.125f);
        Assert.True(restored.Raycast(start, Vector3.UnitX, 5, out var hit));
        Assert.Equal(body, hit.Body);
        var probe = new CapsuleShape(0.25f, 0.5f);
        Assert.Equal(CapsuleSweepStatus.Unresolved,
            restored.SweepCapsuleCertified(probe, Pose.At(start), 5 * Vector3.UnitX).Status);
        using var selected = restored.CreateQueryViewExcludingStatics([body]);
        Assert.Equal(CapsuleSweepStatus.Clear,
            ((IPhysicsCapsuleGeometryQueries)selected).SweepCapsuleCertified(probe, Pose.At(start), 5 * Vector3.UnitX).Status);
    }

    [Fact]
    public unsafe void CheckpointRebindRejectsPostCaptureAllocation()
    {
        using var source = NativeWorldHandle.Create(new khaoz_world_desc
        {
            byte_size = (uint)sizeof(khaoz_world_desc), abi_version = KhaozNative.KHAOZ_NATIVE_ABI_VERSION,
            body_capacity = 16, pair_capacity = 64, contact_capacity = 64, scratch_capacity = 1024 * 1024,
        });
        khaoz_counts counts = default;
        Assert.Equal((int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY, source.ReadCheckpoint(null, 0, &counts));
        byte[] data = new byte[counts.required];
        fixed (byte* dst = data)
            Assert.Equal(0, source.ReadCheckpoint(dst, (uint)data.Length, &counts));
        using var restored = NativeWorldHandle.Restore(data);
        ulong token = AddBox(source, 11);
        AddBox(restored, 42);
        var failure = Assert.Throws<PhysicsCheckpointException>(() => restored.RebindCheckpoint(token));
        Assert.Equal(PhysicsCheckpointFailure.SourceNotCaptured, failure.Reason);

        static ulong AddBox(NativeWorldHandle world, ulong id) => PhysicsBatch.Apply(world,
            khaoz_operation_tag.KHAOZ_OP_ADD_STATIC_BOX, new khaoz_static_box
            {
                logical_id = id, half_extents = PhysicsBatch.Vector(Vector3.One),
                pose = PhysicsBatch.Pose(Pose.Identity), friction = 1,
            }).token;
    }

    [Theory]
    [InlineData("friction")]
    [InlineData("restitution")]
    [InlineData("mass")]
    [InlineData("inverseInertia.x")]
    [InlineData("sleepThreshold")]
    [InlineData("target")]
    [InlineData("drive")]
    [InlineData("maxForce")]
    [InlineData("maxSpeed")]
    [InlineData("frequency")]
    [InlineData("damping")]
    [InlineData("previousStepDeltaTime")]
    public void SolverFacingSettingsChangeTheHashWithoutChangingTheSampledPose(string field)
    {
        var expected = Capture(false);
        var actual = Capture(true);
        Assert.True(expected.Fields.Where(f => f.Path.Contains(".position.", StringComparison.Ordinal))
            .SequenceEqual(actual.Fields.Where(f => f.Path.Contains(".position.", StringComparison.Ordinal))));
        Assert.False(expected.Hash.AsSpan().SequenceEqual(actual.Hash));
        string kind = field is "friction" or "restitution" or "mass" or "inverseInertia.x" or "sleepThreshold"
            ? "body" : "constraint";
        string path = field == "previousStepDeltaTime" ? $"world.{field}" : $"{kind}[1].solver.{field}";
        var before = Assert.Single(expected.Fields, value => value.Path == path);
        var after = Assert.Single(actual.Fields, value => value.Path == path);
        Assert.NotEqual(before.Bits, after.Bits);

        PhysicsTickRecord Capture(bool changed)
        {
            using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
            bool Vary(string name) => changed && field == name;
            var halfExtents = Vary("inverseInertia.x") ? new Vector3(1, 2, 1) : Vector3.One;
            var body = world.AddDynamic(new BoxShape(halfExtents), Pose.At(new(0, 8, 0)),
                new DynamicBodyDescription(Vary("mass") ? 2 : 1) { SleepThreshold = Vary("sleepThreshold") ? 0 : -1 });
            world.Step(Vary("previousStepDeltaTime") ? 1f / 40f : 1f / 60f);
            world.SetBodyMaterial(body, new PhysicsMaterial(Vary("friction") ? 0.5f : 1, Vary("restitution") ? 0.5f : 0));
            var a = ConstraintAttachment.OnBody(body);
            var b = ConstraintAttachment.AtWorld(new Vector3(0, 8, 0));
            var motor = ConstraintDescription.HingeJoint(a, b, Vector3.Zero, Vector3.Zero, Vector3.UnitZ, Vector3.UnitZ)
                .WithHingeServo(0, maxSpeed: Vary("maxSpeed") ? 3 : 2, maxTorque: Vary("maxForce") ? 3 : 2);
            var joint = world.AddConstraint(motor with
            {
                Motor = Vary("drive") ? ConstraintMotor.HingeVelocity : motor.Motor,
                Stiffness = Vary("frequency") ? 60 : 30,
                DampingRatio = Vary("damping") ? 2 : 1,
            });
            world.SetConstraintTarget(joint, Vary("target") ? 0.25f : 0);
            return CanonicalTickFields.Capture(world, []);
        }
    }

    [Theory]
    [InlineData(PhysicsCheckpointFailure.WrongBuild)]
    [InlineData(PhysicsCheckpointFailure.WrongSchema)]
    [InlineData(PhysicsCheckpointFailure.Truncated)]
    [InlineData(PhysicsCheckpointFailure.Corrupt)]
    public void RestoreRefusesOneInvalidEnvelopeField(PhysicsCheckpointFailure expected)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        byte[] checkpoint = world.ReadCheckpoint();
        using var control = JoltPhysicsWorld.Restore(checkpoint);
        switch (expected)
        {
            case PhysicsCheckpointFailure.WrongBuild:
                checkpoint[16 + 8] ^= 1;
                Seal(checkpoint);
                break;
            case PhysicsCheckpointFailure.WrongSchema:
                checkpoint[16 + 4] ^= 1;
                Seal(checkpoint);
                break;
            case PhysicsCheckpointFailure.Truncated:
                Array.Resize(ref checkpoint, checkpoint.Length - 1);
                break;
            case PhysicsCheckpointFailure.Corrupt:
                checkpoint[^1] ^= 1;
                break;
        }

        JoltPhysicsWorld? restored = null;
        var failure = Assert.Throws<PhysicsCheckpointException>(() => restored = JoltPhysicsWorld.Restore(checkpoint));
        Assert.Equal(expected, failure.Reason);
        Assert.Null(restored);
    }

    [Fact]
    public void RestoreRefusesCoherentPacketWhenLiveEvidenceDoesNotMatchItsOwner()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var original = world.AddStatic(new BoxShape(Vector3.One), Pose.Identity);
        world.RemoveStatic(original);
        world.AddStatic(new BoxShape(Vector3.One), Pose.Identity);
        world.Step(1f / 60f);
        byte[] checkpoint = world.ReadCheckpoint();
        using var control = JoltPhysicsWorld.Restore(checkpoint);
        int metadataStart = 16 + BinaryPrimitives.ReadInt32LittleEndian(checkpoint.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(checkpoint.AsSpan(metadataStart + 48), original.Value);
        Seal(checkpoint);

        JoltPhysicsWorld? restored = null;
        var failure = Assert.Throws<PhysicsEvidencePublicationException>(() => restored = JoltPhysicsWorld.Restore(checkpoint));
        Assert.Equal(PhysicsEvidencePublicationFailure.StageRejected, failure.Reason);
        Assert.Equal(world.CompletedTick, failure.PendingTick);
        Assert.Equal(4L, failure.GeometryGeneration);
        Assert.Null(restored);
    }

    [Fact]
    public void UnchangedVelocityResetsRetainedSleepStateBeforeTheOutcomesDiverge()
    {
        using var control = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        using var reset = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        var box = new BoxShape(Vector3.One);
        var first = control.AddDynamic(box, Pose.Identity, new DynamicBodyDescription(1));
        var second = reset.AddDynamic(box, Pose.Identity, new DynamicBodyDescription(1));
        control.Step(0.25f);
        reset.Step(0.25f);
        Assert.True(control.IsAwake(first));
        Assert.True(reset.IsAwake(second));

        reset.SetDynamicVelocity(second, Vector3.Zero, Vector3.Zero);
        var expected = CanonicalTickFields.Capture(control, []);
        var actual = CanonicalTickFields.Capture(reset, []);
        Assert.Equal(control.GetDynamicPose(first), reset.GetDynamicPose(second));
        Assert.Empty(control.ReadCompletedContacts().ToArray());
        Assert.Empty(reset.ReadCompletedContacts().ToArray());

        control.Step(0.25f);
        reset.Step(0.25f);
        Assert.False(control.IsAwake(first));
        Assert.True(reset.IsAwake(second));
        Assert.False(expected.Hash.AsSpan().SequenceEqual(actual.Hash));
        static bool Timer(TraceScalar field) => field.Path == "body[1].solver.sleep.timer";
        Assert.NotEqual(Assert.Single(expected.Fields, Timer).Bits, Assert.Single(actual.Fields, Timer).Bits);
        Assert.Equal(3, actual.Fields.Count(field => field.Path.StartsWith("body[1].solver.sleep.sphere[", StringComparison.Ordinal) &&
            field.Path.EndsWith(".radius", StringComparison.Ordinal)));
    }

    [Fact]
    public void TraceUsesNamedDegreesOfFreedomSpringAndMotorFlags()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        var body = world.AddDynamic(new BoxShape(Vector3.One), Pose.Identity, new DynamicBodyDescription(1));
        var joint = ConstraintDescription.HingeJoint(ConstraintAttachment.OnBody(body),
            ConstraintAttachment.AtWorld(Vector3.Zero), Vector3.Zero, Vector3.Zero, Vector3.UnitZ, Vector3.UnitZ);
        world.AddConstraint(joint.WithHingeMotor(0));
        world.Step(1f / 60f);
        var fields = CanonicalTickFields.Capture(world, []).Fields;
        Assert.Contains(new TraceScalar("body[1].solver.allowedDofs.translateX", 1), fields);
        Assert.Contains(new TraceScalar("body[1].solver.allowedDofs.rotateZ", 1), fields);
        Assert.Contains(new TraceScalar("constraint[1].solver.motor.spring.frequencyMode", 1), fields);
        Assert.Contains(new TraceScalar("constraint[1].solver.motor.velocityEnabled", 1), fields);
        Assert.Contains(new TraceScalar("constraint[1].solver.motor.positionEnabled", 0), fields);
    }

    [Fact]
    public void CheckpointRefusalCanBeCaughtAsAWorldFailure()
    {
        PhysicsWorldException failure = Assert.ThrowsAny<PhysicsWorldException>(() => JoltPhysicsWorld.Restore([]));
        Assert.Equal(PhysicsWorldFailureReason.InvalidArgument, failure.Reason);
        Assert.Equal(PhysicsCheckpointFailure.Truncated, Assert.IsType<PhysicsCheckpointException>(failure).Reason);
    }

    [Fact]
    public void LiveWakeChangesTheHashBeforeAnotherStep()
    {
        using var fixture = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "ordered-world.bin"));
        var operations = PhysicsFixtureStream.Read(fixture);
        FixtureRunner.Run(operations, JoltWorkerMode.Single, restoreTick: 32, restoreCheckpoint: Wake);

        static JoltPhysicsWorld Wake(byte[] checkpoint)
        {
            var world = JoltPhysicsWorld.Restore(checkpoint);
            try
            {
                var sleeper = new DynamicBodyHandle(8);
                Assert.False(world.IsAwake(sleeper));
                var asleep = CanonicalTickFields.Capture(world, []);
                world.SetDynamicVelocity(sleeper, Vector3.Zero, Vector3.Zero);
                Assert.True(world.IsAwake(sleeper));
                var awake = CanonicalTickFields.Capture(world, []);

                Assert.Equal(asleep.Tick, awake.Tick);
                Assert.Equal(1ul, Assert.Single(asleep.Fields, field => field.Path == "body[8].solver.sleeping").Bits);
                Assert.Equal(0ul, Assert.Single(awake.Fields, field => field.Path == "body[8].solver.sleeping").Bits);
                Assert.False(asleep.Hash.AsSpan().SequenceEqual(awake.Hash));
                return world;
            }
            catch
            {
                world.Dispose();
                throw;
            }
        }
    }

    [Fact]
    public void FixtureSamplesTheRetainedBodyAfterRestoring()
    {
        TraceFile trace = FixtureRunner.Run(
            [new InstallBody(1, 1, Vector3.Zero, new Vector3(2), 1, -1),
             new Advance(1f / 60f), new Sample(), new Advance(1f / 60f), new Sample()],
            JoltWorkerMode.Single, restoreTick: 1,
            restoreCheckpoint: bytes =>
            {
                var restored = JoltPhysicsWorld.Restore(bytes);
                restored.Rebase(Vector3.UnitX);
                return restored;
            });

        var field = Assert.Single(trace.Ticks[0].Fields, row => row.Path == "body[1].position.x");
        Assert.Equal((ulong)BitConverter.SingleToUInt32Bits(-1), field.Bits);
    }

    [Fact]
    public void TraceReaderRefusesACorruptStoredDigest()
    {
        var tick = new PhysicsTickRecord(1, [new("body[1].linear.x", 1)]);
        using var control = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new TraceFile([tick])));
        Assert.Equal(tick.Hash, Program.ReadTrace(control).Ticks[0].Hash);

        byte[] invalid = tick.Hash;
        invalid[0] ^= 1;
        using var corrupt = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(
            new { Ticks = new[] { new { tick.Tick, tick.Fields, Hash = invalid } } }));
        Assert.Throws<InvalidDataException>(() => Program.ReadTrace(corrupt));
    }

    private static void Seal(Span<byte> checkpoint)
        => SHA256.HashData(checkpoint[..^SHA256.HashSizeInBytes], checkpoint[^SHA256.HashSizeInBytes..]);
}
