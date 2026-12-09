using System;
using System.Collections.Generic;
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
    public static IEnumerable<object[]> PublicationFaults()
    {
        foreach (string query in new[] { "evidence", "sweep", "footprint" })
        {
            yield return ["registration", false, query];
            yield return ["registration", true, query];
            yield return ["generation", false, query];
            yield return ["generation", true, query];
            yield return ["triangle identity", false, query];
            yield return ["inward bound", false, query];
        }
    }

    [Theory, Trait("Category", "Native"), MemberData(nameof(PublicationFaults))]
    public unsafe void SelectedQueriesRefuseAnInvalidWarmPublicationAndRecover(string fault, bool compound, string query)
    {
        bool inject = false;
        int faultsObserved = 0;
        StaticHandle target = default;
        ulong foreignToken = 0;
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero }, Intercept);
        PhysicsShape shape = compound
            ? new CompoundShape([new(new BoxShape(new(2, 0.5f, 2)), Pose.At(new(0, -0.5f, 0))),
                new(new BoxShape(Vector3.One), Pose.At(new(8, 0, 0)))])
            : new TriangleMeshShape([new(-2, 0, -2), new(0, 0, 2), new(2, 0, -2)], [0, 2, 1]);
        target = world.AddStatic(shape, Pose.Identity);
        var unrelated = world.AddStatic(new BoxShape(Vector3.One), Pose.At(new(12, 0, 0)));
        foreignToken = world.InstalledStatics[unrelated.Value].shape;
        Assert.NotEqual(0ul, foreignToken);
        Assert.NotEqual(world.InstalledStatics[target.Value].shape, foreignToken);

        using var view = world.CreateQueryViewExcludingStatics([unrelated]);
        var reads = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(view);
        CheckRead(refused: false);
        inject = true;
        world.InvalidateProofCaptureForTests();
        CheckRead(refused: true);
        Assert.True(faultsObserved > 0);

        inject = false;
        CheckRead(refused: true);
        world.AddStatic(new BoxShape(Vector3.One), Pose.At(new(16, 0, 0)));
        CheckRead(refused: false);

        void CheckRead(bool refused)
        {
            using var lease = reads.AcquireQueryReadLease();
            switch (query)
            {
                case "evidence": CheckEvidence(lease, refused); break;
                case "sweep": CheckSweep(refused); break;
                case "footprint": CheckFootprint(lease, refused); break;
                default: throw new ArgumentOutOfRangeException(nameof(query));
            }
            lease.AssertCurrent();
        }

        void CheckEvidence(IPhysicsQueryLease lease, bool refused)
        {
            var evidence = Assert.IsAssignableFrom<IPhysicsStaticEvidence>(view);
            int callbacks = 0;
            var status = evidence.CaptureStaticEvidence(lease, new(-3), new(3), 16, Visit);
            Assert.Equal(refused ? PhysicsEvidenceStatus.Unresolved : PhysicsEvidenceStatus.Complete, status);
            Assert.Equal(refused ? 0 : compound ? 6 : 1, callbacks);

            bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> vertices)
            {
                Assert.Equal(target, face.Static);
                Assert.Equal(compound ? 4 : 3, vertices.Length);
                callbacks++;
                return true;
            }
        }

        void CheckSweep(bool refused)
        {
            var sweep = Assert.IsAssignableFrom<IPhysicsCapsuleGeometryQueries>(view);
            var result = sweep.SweepCapsuleCertified(new CapsuleShape(0.25f, 0.5f), Pose.At(new(0, 2, 0)),
                new(0, -2, 0), QueryFilter.StaticsOnly);
            if (refused) Refused(result);
            else HitContains(result, 1.5, 1.5);
        }

        void CheckFootprint(IPhysicsQueryLease lease, bool refused)
        {
            var footprint = Assert.IsAssignableFrom<IPhysicsSupportFootprint>(view);
            var sentinel = default(SupportFootprintMember) with { ElementId = -73 };
            var members = Enumerable.Repeat(sentinel, 256).ToArray();
            ulong[] joins = Enumerable.Repeat(73UL, 1024).ToArray();
            var support = footprint.QuerySupportFootprint(lease, SupportFootprintTests.Request(), members, joins, QueryFilter.StaticsOnly);
            Assert.Equal(refused ? CapsuleFeatureStatus.Unresolved : CapsuleFeatureStatus.Complete, support.Status);
            if (refused)
            {
                Assert.Equal(0, support.Members);
                Assert.Equal(0, support.Witnesses);
                Assert.All(members, member => Assert.Equal(sentinel, member));
                Assert.All(joins, word => Assert.Equal(73UL, word));
            }
            else
            {
                var top = Assert.Single(members.Take(support.Members), member => member.HasDiscMaximum);
                Assert.Equal(target, top.Static);
                Assert.Equal(0, top.DiscHeightUpper);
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
            if (shapeGeometry || kind != (uint)khaoz_leaf_record_kind.KHAOZ_RECORD_LIVE_LEAF_EVIDENCE) return status;
            foreach (ref var evidence in new Span<khaoz_leaf_evidence>(payload, checked((int)counts.written)))
            {
                ref var row = ref evidence.bounds;
                if (row.logical_id != (ulong)target.Value || row.leaf_id != (compound ? 1u : 0u)) continue;
                switch (fault)
                {
                    case "registration": row.shape = foreignToken; break;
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
