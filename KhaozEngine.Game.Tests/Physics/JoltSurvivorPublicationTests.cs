using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;
using static KhaozEngine.Tests.Physics.CertifiedGeneralSweepFixture;

namespace KhaozEngine.Tests.Physics;

public sealed class JoltSurvivorPublicationTests
{
    [NativeTheory]
    [InlineData("registration", false)]
    [InlineData("generation", false)]
    [InlineData("registration", true)]
    [InlineData("generation", true)]
    [InlineData("triangle identity", false)]
    [InlineData("inward bound", false)]
    public unsafe void SelectedQueriesRefuseAnInvalidWarmPublicationAndRecover(string fault, bool compound)
    {
        bool inject = false;
        int faultsObserved = 0;
        StaticHandle target = default;
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero }, Intercept);
        PhysicsShape shape = compound
            ? new CompoundShape([new(new BoxShape(new(2, 0.5f, 2)), Pose.At(new(0, -0.5f, 0))),
                new(new BoxShape(Vector3.One), Pose.At(new(8, 0, 0)))])
            : new TriangleMeshShape([new(-2, 0, -2), new(0, 0, 2), new(2, 0, -2)], [0, 2, 1]);
        target = world.AddStatic(shape, Pose.Identity);
        var unrelated = world.AddStatic(new BoxShape(Vector3.One), Pose.At(new(12, 0, 0)));
        using var view = world.CreateQueryViewExcludingStatics([unrelated]);
        var reads = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(view);
        var sweep = Assert.IsAssignableFrom<IPhysicsCapsuleGeometryQueries>(view);
        var evidence = Assert.IsAssignableFrom<IPhysicsStaticEvidence>(view);
        var footprint = Assert.IsAssignableFrom<IPhysicsSupportFootprint>(view);
        var probe = new CapsuleShape(0.25f, 0.5f);
        var filter = QueryFilter.StaticsOnly;
        var sentinel = default(SupportFootprintMember) with { ElementId = -73 };

        CheckRead(refused: false);
        inject = true;
        world.InvalidateProofCaptureForTests();
        CheckRead(refused: true);
        Assert.True(faultsObserved > 0);

        world.AddStatic(new BoxShape(Vector3.One), Pose.At(new(16, 0, 0)));
        CheckRead(refused: true);
        inject = false;
        world.InvalidateProofCaptureForTests();
        CheckRead(refused: false);

        void CheckRead(bool refused)
        {
            using var lease = reads.AcquireQueryReadLease();
            StaticHandle captured = default;
            int callbacks = 0;
            var status = evidence.CaptureStaticEvidence(lease, new(-3), new(3), 16, Visit);
            var result = sweep.SweepCapsuleCertified(probe, Pose.At(new(0, 2, 0)), new(0, -2, 0), filter);
            var members = Enumerable.Repeat(sentinel, 256).ToArray();
            ulong[] joins = Enumerable.Repeat(73UL, 1024).ToArray();
            var support = footprint.QuerySupportFootprint(lease, SupportFootprintTests.Request(), members, joins, filter);
            if (refused)
            {
                Assert.Equal(PhysicsEvidenceStatus.Unresolved, status);
                Assert.Equal(0, callbacks);
                Refused(result);
                Assert.Equal(CapsuleFeatureStatus.Unresolved, support.Status);
                Assert.Equal(0, support.Members);
                Assert.Equal(0, support.Witnesses);
                Assert.All(members, member => Assert.Equal(sentinel, member));
                Assert.All(joins, word => Assert.Equal(73UL, word));
            }
            else
            {
                Assert.Equal(PhysicsEvidenceStatus.Complete, status);
                Assert.Equal(compound ? 6 : 1, callbacks);
                Assert.Equal(target, captured);
                HitContains(result, 1.5, 1.5);
                Assert.Equal(CapsuleFeatureStatus.Complete, support.Status);
                var top = Assert.Single(members.Take(support.Members), member => member.HasDiscMaximum);
                Assert.Equal(target, top.Static);
                Assert.Equal(0, top.DiscHeightUpper);
            }
            lease.AssertCurrent();

            bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> vertices)
            {
                Assert.Equal(target, face.Static);
                Assert.Equal(compound ? 4 : 3, vertices.Length);
                captured = face.Static;
                callbacks++;
                return true;
            }
        }

        int Intercept(bool shapeGeometry, uint kind, void* payload, int status, ref khaoz_counts counts)
        {
            if (!inject || payload == null || status != 0) return status;
            if (shapeGeometry && kind == (uint)khaoz_geometry_kind.KHAOZ_GEOMETRY_TRIANGLE && fault == "triangle identity")
            {
                ((khaoz_geometry_triangle*)payload)->feature_id++;
                faultsObserved++;
            }
            if (shapeGeometry || kind != (uint)khaoz_leaf_record_kind.KHAOZ_RECORD_LIVE_LEAF_BOUNDS) return status;
            foreach (ref var row in new Span<khaoz_leaf_bounds>(payload, checked((int)counts.written)))
            {
                if (row.logical_id != (ulong)target.Value || row.leaf_id != (compound ? 1u : 0u)) continue;
                switch (fault)
                {
                    case "registration": row.shape = 0; break;
                    case "generation": row.generation--; break;
                    case "inward bound": row.minimum.x = row.pose.position.x; break;
                    default: continue;
                }
                faultsObserved++;
            }
            return status;
        }
    }
}
