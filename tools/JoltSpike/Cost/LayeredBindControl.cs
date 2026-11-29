using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Physics.Jolt;

namespace JoltSpike.Cost;

internal sealed record ReferenceClothBind(string Disposition, string Projection, int BroadVisits, int NarrowCandidates,
    int SweepRefinements, string? DetailedProjection, int DetailedBroadVisits, int DetailedNarrowCandidates,
    int DetailedSweepRefinements, bool Published);

internal sealed record LayeredBindControl(int RateHz, int CohortWearers, int Frame, bool Accepted,
    int NativeProofSupportCount, ClothProofObservation Jolt, ulong Generation, ReferenceClothBind Reference)
{
    internal static LayeredBindControl Capture(int rate, int count, ClothFixtureCase fixture, PinnedFallbackHost host)
    {
        using var wearer = host.Create(true, true, fixture.Patch.Fitted.Length, fixture.Surface.Source.Length);
        wearer.Pose(0, Vector3.Zero);
        wearer.Prepare(0, false, true, false);
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using var session = new WearableClothSession(world);
        var ends = new Vector4[2 * wearer.Supports];
        wearer.CopySupports(ends);
        var supports = new WearableClothSupport[wearer.Supports];
        for (int i = 0; i < supports.Length; i++)
        {
            var a = ends[2 * i];
            var b = ends[2 * i + 1];
            var capsule = new ClothCapsule(new(a.X, a.Y, a.Z), new(b.X, b.Y, b.Z), a.W);
            var pose = CapeFixtureBinding.RigidPose(capsule);
            var shape = new CapsuleShape(capsule.Radius, Vector3.Distance(capsule.A, capsule.B));
            ulong token = world.InstallClothSupport(shape, pose, (ulong)i + 1, .5f);
            supports[i] = world.ClothSupportAt(token, pose);
        }
        var input = new WearableClothPose(1, fixture.Patch.Fitted, fixture.Surface.Source, supports);
        bool accepted = session.TryRebind(CapeFixtureBinding.CapeBind(fixture), input, out var proof, out int supplied);

        using var reference = host.Create(true, true, fixture.Patch.Fitted.Length, fixture.Surface.Source.Length);
        reference.Pose(0, Vector3.Zero);
        var (disposition, projection, broad, narrow, refinements, detail, detailBroad, detailNarrow, detailRefinements,
            published) = reference.RequestLiveCloth();
        return new(rate, count, 0, accepted, supplied, ClothProofObservation.From(proof)!, session.Surface.Generation,
            new(disposition, projection, broad, narrow, refinements, detail, detailBroad, detailNarrow, detailRefinements, published));
    }
}
