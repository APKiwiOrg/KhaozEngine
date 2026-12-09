using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class JoltPublicationTests
{
    private const float Tick = 1f / 60f;
    private static readonly TriangleMeshShape Triangle = new([new(-2, 0, -2), new(2, 0, -2), new(-2, 0, 2)], [0, 1, 2]);

    [Theory, Trait("Category", "Native")]
    [InlineData("manifest")]
    [InlineData("aligned bounds")]
    [InlineData("rotated bounds")]
    public unsafe void RebaseRefusesInvalidProofBeforePublishingTheNewFrame(string fault)
    {
        bool inject = false;
        bool refuseLiveCopy = false;
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default,
            (bool shape, uint kind, void* payload, int status, ref khaoz_counts counts) =>
            {
                if (refuseLiveCopy && !shape && kind == (uint)khaoz_leaf_record_kind.KHAOZ_RECORD_LIVE_LEAF_EVIDENCE)
                    return (int)khaoz_status_code.KHAOZ_ERROR_INTERNAL;
                if (!inject) return status;
                if (fault == "manifest") return LoseRecord(fault, shape, kind, payload, status, ref counts);
                if (!shape && kind == (uint)khaoz_leaf_record_kind.KHAOZ_RECORD_REBASE_LEAF_EVIDENCE && payload is not null && status == 0)
                {
                    ref var row = ref ((khaoz_leaf_evidence*)payload)->bounds;
                    row.minimum.x = row.pose.position.x;
                }
                return status;
            });
        if (fault == "manifest") world.Step(Tick);
        var rotation = fault == "rotated bounds" ? Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f) : Quaternion.Identity;
        var floor = world.AddStatic(new BoxShape(new(1, 0.5f, 1)), new Pose(new(0, -0.5f, 0), rotation));
        if (fault != "manifest") world.Step(Tick);
        long staticGeneration = world.StaticGeometryGeneration;
        long geometryGeneration;
        using (var before = world.AcquireQueryReadLease())
            geometryGeneration = before.GeometryGeneration;
        var origin = new Vector3(16, 8, -16);
        inject = true;

        var refusal = Assert.Throws<PhysicsEvidencePublicationException>(() => world.Rebase(origin));
        Assert.Equal(PhysicsEvidencePublicationFailure.StageRejected, refusal.Reason);
        Assert.Null(refusal.PendingTick);
        Assert.Equal(geometryGeneration + 1, refusal.GeometryGeneration);
        Assert.Equal(Vector3.Zero, world.Origin);
        Assert.Equal(staticGeneration, world.StaticGeometryGeneration);
        using (var afterRefusal = world.AcquireQueryReadLease())
            Assert.Equal(geometryGeneration, afterRefusal.GeometryGeneration);
        Assert.Equal(1ul, world.CompletedTick);
        Assert.True(world.Raycast(Vector3.UnitY, -Vector3.UnitY, 2, out var hit));
        Assert.Equal(floor, hit.Body);
        Assert.Equal(Vector3.Zero, hit.Point);

        inject = false;
        world.Rebase(origin);
        Assert.Equal(origin, world.Origin);
        Assert.Equal(staticGeneration, world.StaticGeometryGeneration);
        Assert.Equal(1ul, world.CompletedTick);
        refuseLiveCopy = true;
        using var lease = world.AcquireQueryReadLease();
        Assert.Equal(geometryGeneration + 1, lease.GeometryGeneration);
        bool captured = false;
        Assert.Equal(PhysicsEvidenceStatus.Complete, world.CaptureStaticEvidence(lease, new Vector3(-2) - origin,
            new Vector3(2) - origin, 8, (in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> vertices) =>
            {
                Assert.Equal(floor, face.Static);
                Assert.All(vertices.ToArray(), point => Assert.InRange(point.Y, -9d, -8d));
                captured = true;
                return true;
            }));
        Assert.True(captured);
    }

    [Fact, Trait("Category", "Native")]
    public void CompletedBodyReadsRetainTheirTickWhenTheWorldStepsAgain()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.AddDynamic(new BoxShape(new(.25f)), Pose.At(Vector3.UnitY), new DynamicBodyDescription(1));
        world.Step(Tick);
        var retained = world.ReadCompletedBodies();
        float firstHeight = retained.Span[0].pose.position.y;
        world.Step(Tick);
        world.Step(Tick);

        Assert.True(world.ReadCompletedBodies().Span[0].pose.position.y < firstHeight);
        Assert.Equal(firstHeight, retained.Span[0].pose.position.y);
    }

    [Fact, Trait("Category", "Native")]
    public unsafe void CompletedContactReadsRetainTheirRowsThroughShorterAndRejectedTicks()
    {
        bool reject = false;
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default,
            (bool shape, uint kind, void* payload, int status, ref khaoz_counts counts) =>
            {
                if (reject && !shape && kind == (uint)khaoz_leaf_record_kind.KHAOZ_RECORD_LEAF_EVIDENCE &&
                    payload is not null && status == 0)
                    counts.written--;
                return status;
            });
        world.AddStatic(new BoxShape(new(4, .5f, 4)), Pose.At(new(0, -.5f, 0)));
        var box = new BoxShape(new(.25f));
        var moving = new DynamicBodyDescription(1) { LinearVelocity = -Vector3.UnitY };
        var left = world.AddDynamic(box, Pose.At(new(-1, .24f, 0)), moving);
        var right = world.AddDynamic(box, Pose.At(new(1, .24f, 0)), moving);

        world.Step(Tick);
        var retained = world.ReadCompletedContacts();
        var first = retained.ToArray();

        world.RemoveDynamic(right);
        world.SetDynamicVelocity(left, -Vector3.UnitY, Vector3.Zero);
        world.Step(Tick);
        ulong acceptedTick = world.CompletedTick;
        var shorter = world.ReadCompletedContacts().ToArray();
        Assert.NotEmpty(shorter);
        Assert.True(first.Length > shorter.Length);
        Assert.All(shorter, row => Assert.True(row.body_a == (ulong)left.Value || row.body_b == (ulong)left.Value));

        reject = true;
        Assert.Throws<PhysicsEvidencePublicationException>(() => world.Step(Tick));
        Assert.Equal(acceptedTick, world.CompletedTick);
        Assert.Equal(shorter, world.ReadCompletedContacts().ToArray());
        Assert.Equal(first, retained.ToArray());
    }

    [Fact, Trait("Category", "Native")]
    public unsafe void HeldMutationLeaseRefusesCurrentnessAfterRejectedPublication()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default,
            (bool shape, uint kind, void* payload, int status, ref khaoz_counts counts) =>
                LoseRecord("tick-written", shape, kind, payload, status, ref counts));
        world.AddDynamic(new BoxShape(new(.25f)), Pose.At(Vector3.UnitY), new DynamicBodyDescription(1));
        using var lease = world.AcquireStaticMutationLease();
        Assert.Equal(world.StaticGeometryGeneration, lease.StaticGeometryGeneration);
        Assert.Throws<PhysicsEvidencePublicationException>(() => world.Step(Tick));
        var current = Assert.Throws<PhysicsWorldException>(lease.AssertCurrent);
        var generation = Assert.Throws<PhysicsWorldException>(() => lease.StaticGeometryGeneration);
        Assert.Equal(PhysicsWorldFailureReason.Faulted, current.Reason);
        Assert.Equal(current.Reason, generation.Reason);
    }

    [Theory, Trait("Category", "Native")]
    [InlineData("manifest")]
    [InlineData("triangle")]
    [InlineData("tick-written")]
    [InlineData("tick-required")]
    public unsafe void StepRefusesMissingEvidenceAndRetainsTheCompletedTick(string fault)
    {
        bool inject = false;
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default,
            (bool shape, uint kind, void* payload, int status, ref khaoz_counts counts) => inject
                ? LoseRecord(fault, shape, kind, payload, status, ref counts) : status);
        world.Step(Tick);
        ulong completed = world.CompletedTick;
        Assert.Equal(1ul, completed);
        world.AddStatic(Triangle, Pose.Identity);
        inject = true;

        var refusal = Assert.Throws<PhysicsEvidencePublicationException>(() => world.Step(Tick));
        if (fault == "manifest")
        {
            Assert.Equal(PhysicsEvidencePublicationFailure.StageRejected, refusal.Reason);
            Assert.Equal(completed + 1, refusal.PendingTick);
            Assert.Equal(3, refusal.GeometryGeneration);
        }
        else
        {
            Assert.Equal(PhysicsEvidencePublicationFailure.CopyCountMismatch, refusal.Reason);
            Assert.Equal(1u, refusal.CopyCapacity);
            Assert.Equal(fault == "tick-required" ? 1u : 0u, refusal.WrittenCount);
            Assert.Equal(fault == "tick-required" ? 2u : 1u, refusal.RequiredCount);
        }
        Assert.Equal(completed, world.CompletedTick);
        Assert.Empty(world.ReadCompletedBodies().ToArray());
        Assert.Empty(world.ReadCompletedLeafBounds().ToArray());
        var stopped = Assert.Throws<PhysicsWorldException>(() => world.Raycast(Vector3.UnitY, -Vector3.UnitY, 2, out _));
        Assert.Equal(PhysicsWorldFailureReason.Faulted, stopped.Reason);
        var replacementPose = Pose.At(new(8, 0, 0));
        var replacementShape = new BoxShape(Vector3.One);
        var armed = Assert.Throws<PhysicsWorldException>(() => world.AddStatic(replacementShape, replacementPose));
        Assert.Equal(PhysicsWorldFailureReason.Faulted, armed.Reason);
        inject = false;
        var disarmed = Assert.Throws<PhysicsWorldException>(() => world.AddStatic(replacementShape, replacementPose));
        Assert.Equal(PhysicsWorldFailureReason.Faulted, disarmed.Reason);
        Assert.Equal(completed, world.CompletedTick);
        Assert.Empty(world.ReadCompletedLeafBounds().ToArray());
    }

    [Theory, Trait("Category", "Native")]
    [InlineData("none", PhysicsEvidenceStatus.Complete)]
    [InlineData("manifest", PhysicsEvidenceStatus.Unresolved)]
    [InlineData("triangle", null)]
    public unsafe void CaptureDispatchesOnlyAuthenticatedTrianglePayload(string fault, PhysicsEvidenceStatus? expected)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default,
            (bool shape, uint kind, void* payload, int status, ref khaoz_counts counts) =>
                LoseRecord(fault, shape, kind, payload, status, ref counts));
        world.AddStatic(Triangle, Pose.Identity);
        using var lease = world.AcquireQueryReadLease();
        PhysicsEvidenceFace? captured = null;
        if (expected is null)
        {
            var refusal = Assert.Throws<PhysicsEvidencePublicationException>(() => Capture());
            Assert.Equal(PhysicsEvidencePublicationFailure.CopyCountMismatch, refusal.Reason);
            Assert.Equal(1u, refusal.CopyCapacity);
            Assert.Equal(0u, refusal.WrittenCount);
            Assert.Equal(1u, refusal.RequiredCount);
        }
        else
        {
            Assert.Equal(expected.Value, Capture());
        }
        if (expected == PhysicsEvidenceStatus.Complete)
            Assert.Equal(PhysicsEvidenceKind.Triangle, captured?.Kind);
        else
            Assert.Null(captured);

        PhysicsEvidenceStatus Capture() => world.CaptureStaticEvidence(lease, new(-3), new(3), 1,
            (in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> vertices) =>
            {
                Assert.Null(captured);
                captured = face;
                Assert.Equal(3, vertices.Length);
                Assert.NotEqual(vertices[0], vertices[1]);
                Assert.NotEqual(vertices[1], vertices[2]);
                return true;
            });
    }

    private static unsafe int LoseRecord(string fault, bool shape, uint kind, void* payload, int status, ref khaoz_counts counts)
    {
        if (fault == "manifest" && shape && kind == (uint)khaoz_geometry_kind.KHAOZ_GEOMETRY_MANIFEST)
        {
            counts = default;
            return 0;
        }
        if (status != 0 || payload == null) return status;
        if (fault == "triangle" && shape && kind == (uint)khaoz_geometry_kind.KHAOZ_GEOMETRY_TRIANGLE)
        {
            *(khaoz_geometry_triangle*)payload = default;
            counts.written = 0;
        }
        if (!shape && kind == (uint)khaoz_record_kind.KHAOZ_RECORD_BODY)
        {
            if (fault == "tick-written") counts.written--;
            if (fault == "tick-required") counts.required++;
        }
        return status;
    }
}
