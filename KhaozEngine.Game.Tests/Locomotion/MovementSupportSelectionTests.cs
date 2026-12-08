using KhaozEngine.Tests.Physics;
using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.Locomotion.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Locomotion;

public partial class MovementSupportSelectionTests
{
    static readonly MovementSpaceKey Room = new("world", "room");
    static readonly MovementSupportKey Low = new("world", "low");
    static readonly MovementSupportKey High = new("world", "high");

    [Fact]
    public void HigherEligibleSupportWinsOverTheCurrentLowerOwner()
    {
        using var scene = new Scene();
        scene.Floor(0f);
        scene.Floor(2f);
        scene.Candidates = [Candidate(Low, 0f), Candidate(High, 2f)];
        Capture result = scene.Select(rise: 3f, current: Low);
        Assert.Equal(MovementAvailability.Known, result.Availability);
        Assert.Equal(High, result.Candidate!.Value.Owner);
        Assert.InRange(result.Centre.Y, 2.75f, 2.752f);
    }

    [Fact]
    public void ClearanceIsAppliedBeforeChoosingTheHighestSupport()
    {
        using var scene = new Scene();
        scene.Floor(0f);
        scene.Floor(2f);
        scene.World.AddStatic(new BoxShape(new Vector3(3f, 0.1f, 3f)), Pose.At(new Vector3(0f, 2.9f, 0f)));
        scene.Candidates = [Candidate(Low, 0f), Candidate(High, 2f)];
        Capture result = scene.Select(rise: 3f);
        Assert.Equal(MovementAvailability.Known, result.Availability);
        Assert.Equal(Low, result.Candidate!.Value.Owner);
    }

    [Fact]
    public void IndependentEqualHeightOwnersAreAmbiguousEvenWhenOneIsCurrent()
    {
        using var scene = new Scene();
        scene.Floor(0f);
        scene.Candidates = [Candidate(Low, 0f), Candidate(High, 0f)];
        Capture result = scene.Select(current: Low);
        Assert.Equal(MovementAvailability.Invalid, result.Availability);
        Assert.Null(result.Candidate);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CanonicalSeamAliasesDoNotCreateAnIndependentOwnerTie(bool reverse)
    {
        using var scene = new Scene();
        scene.Floor(0f);
        var a = Candidate(Low, 0f);
        var b = new MovementSupportCandidate(Low, Room, Vector3.Zero, Vector3.UnitY, "declared-seam");
        scene.Candidates = reverse ? [b, a] : [a, b];
        Capture result = scene.Select(current: Low);
        Assert.Equal(MovementAvailability.Known, result.Availability);
        Assert.Equal(Low, result.Candidate!.Value.Owner);
        Assert.InRange(result.Centre.Y, 0.75f, 0.752f);
    }

    [Fact]
    public void AnotherSpaceWithoutLegalLinkProvenanceCannotBecomeSupport()
    {
        using var scene = new Scene();
        scene.Floor(0f);
        scene.Candidates = [new MovementSupportCandidate(High, new MovementSpaceKey("world", "other-room"),
            Vector3.Zero, Vector3.UnitY, null)];
        Capture result = scene.Select();
        Assert.Equal(MovementAvailability.Invalid, result.Availability);
        Assert.Null(result.Candidate);
    }

    [Fact]
    public void AProducerCertifiedPortalCandidateCanBeSelected()
    {
        using var scene = new Scene();
        scene.Floor(0f);
        scene.Candidates = [new MovementSupportCandidate(High, new MovementSpaceKey("world", "other-room"),
            Vector3.Zero, Vector3.UnitY, "portal")];
        Capture result = scene.Select();
        Assert.Equal(MovementAvailability.Known, result.Availability);
        Assert.Equal(High, result.Candidate!.Value.Owner);
    }

    [Fact]
    public void ARealSideWallCannotBeHiddenByTheFloorContact()
    {
        using var scene = new Scene();
        scene.Floor(0f);
        scene.World.AddStatic(new BoxShape(new Vector3(0.1f, 2f, 3f)), Pose.At(new Vector3(0.3f, 1f, 0f)));
        scene.Candidates = [Candidate(Low, 0f)];
        Capture result = scene.Select();
        Assert.Equal(MovementAvailability.Known, result.Availability);
        Assert.Null(result.Candidate);
    }

    [Fact]
    public void TiltedSupportUsesTheShellAndVerticalPlacementSkin()
    {
        using var scene = new Scene();
        Quaternion rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 6f);
        Vector3 normal = Vector3.Transform(Vector3.UnitY, rotation);
        scene.World.AddStatic(new BoxShape(new Vector3(3f, 0.05f, 3f)), new Pose(-normal * 0.05f, rotation));
        scene.Candidates = [new MovementSupportCandidate(Low, Room, Vector3.Zero, normal, null)];
        Capture result = scene.Select();
        Assert.Equal(MovementAvailability.Known, result.Availability);
        Assert.Equal(Low, result.Candidate!.Value.Owner);
        Assert.InRange(result.Centre.Y, 0.7509f, 0.7511f);
        Assert.Equal(Vector3.Zero, result.Candidate.Value.Feet);
    }

    [Fact]
    public void AProfileForbiddenSlopeIsNotEligible()
    {
        using var scene = new Scene();
        Quaternion rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 3f);
        Vector3 normal = Vector3.Transform(Vector3.UnitY, rotation);
        scene.World.AddStatic(new BoxShape(new Vector3(3f, 0.05f, 3f)), new Pose(-normal * 0.05f, rotation));
        scene.Candidates = [new MovementSupportCandidate(Low, Room, Vector3.Zero, normal, null)];
        Capture result = scene.Select();
        Assert.Equal(MovementAvailability.Known, result.Availability);
        Assert.Null(result.Candidate);
    }

    [Fact]
    public void MissingPhysicalSupportIsUnresolvedRatherThanAUsableFloatingPlacement()
    {
        using var scene = new Scene();
        scene.Candidates = [Candidate(Low, 0f)];
        Capture result = scene.Select();
        Assert.Equal(MovementAvailability.Unresolved, result.Availability);
        Assert.Null(result.Candidate);
    }

    [Fact]
    public void BackendCoverageRefusalIsNotClearSupport()
    {
        using var scene = new Scene();
        scene.Candidates = [Candidate(Low, 0f)];
        if (scene.World is JoltPhysicsWorld)
        {
            scene.Floor(0f);
            // The mesh's bounds reach the shell but stay outside the smaller support probes.
            Pose shellOnly = Pose.At(new(1.25f, 0f, 0f));
            StaticHandle control = scene.World.AddStatic(
                CapsuleContactMeshCoverageFixture.AtJoltWorkLimit(overLimit: false), shellOnly);
            Capture supported = scene.Select();
            Assert.Equal(MovementAvailability.Known, supported.Availability);
            Assert.Equal(Low, supported.Candidate!.Value.Owner);
            scene.World.RemoveStatic(control);
            scene.World.AddStatic(CapsuleContactMeshCoverageFixture.AtJoltWorkLimit(overLimit: true), shellOnly);
        }
        else scene.World.AddStatic(CapsuleContactMeshCoverageFixture.OverBepuSmoothingLimit(), Pose.Identity);
        Capture result = scene.Select();
        Assert.Equal(MovementAvailability.Unresolved, result.Availability);
        Assert.Null(result.Candidate);
    }

    [Fact]
    public void KnownEmptyCandidatesRemainDistinctFromUnresolvedCandidates()
    {
        using var scene = new Scene();
        Capture result = scene.Select();
        Assert.Equal(MovementAvailability.Known, result.Availability);
        Assert.Null(result.Candidate);
    }

    [Fact]
    public void CandidateCapacityRefusalReturnsNoPlacement()
    {
        using var scene = new Scene();
        scene.Candidates = new MovementSupportCandidate[257];
        Capture result = scene.Select();
        Assert.Equal(MovementAvailability.CapacityExceeded, result.Availability);
        Assert.Null(result.Candidate);
    }

    static MovementSupportCandidate Candidate(MovementSupportKey owner, float y) =>
        new(owner, Room, new Vector3(0f, y, 0f), Vector3.UnitY, null);

    sealed class Scene : IDisposable
    {
        public IPhysicsWorld World { get; } = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        public MovementSupportCandidate[] Candidates = [];
        public void Floor(float y) => World.AddStatic(new BoxShape(new Vector3(3f, 0.05f, 3f)), Pose.At(new Vector3(0f, y - 0.05f, 0f)));
        public Capture Select(float rise = 0.5f, MovementSupportKey? current = null, MoveTuning? tuning = null)
        {
            using var view = World.CreateQueryViewExcludingStatics([]);
            var identity = new MovementQueryIdentity("closure", 1u, "scope");
            var frame = new MovementFrameDescriptor(WorldFrame.Origin, Vector3.Zero, 1ul);
            var scope = new MovementQueryScope(new Vector3(-8f), new Vector3(8f), 3f, 2f, Room, identity, frame);
            var environment = new EnvironmentAcquisitionFixture(view, scope) { ContactSupportEnabled = true };
            environment.OnContactSupport = (in MovementContactSupportRequest request, out MovementContactSupportBinding binding) =>
            {
                binding = default;
                foreach (MovementSupportCandidate candidate in Candidates)
                {
                    if (Math.Abs((double)candidate.Feet.Y - request.Height) > request.HeightError) continue;
                    binding = new(candidate.Owner, candidate.Space, candidate.TraversedLinkId, identity);
                    return MovementAvailability.Known;
                }
                return MovementAvailability.Unresolved;
            };
            environment.OnSupport = (in MovementSupportRequest _, Span<MovementSupportCandidate> output) =>
            {
                if (Candidates.Length > output.Length)
                    return new MovementSupportSet(MovementAvailability.CapacityExceeded, 0, Candidates.Length, identity);
                Candidates.AsSpan().CopyTo(output);
                return new MovementSupportSet(MovementAvailability.Known, Candidates.Length, Candidates.Length, identity);
            };
            var acquired = environment.Acquire();
            using var lease = Assert.IsType<MovementQueryLease>(acquired.Lease);
            float halfHeight = tuning?.CapsuleHalfHeight ?? 0.75f;
            var body = new MovementBodyQuery(new Vector3(0f, halfHeight, 0f),
                tuning?.CapsuleRadius ?? 0.3f, halfHeight, Room, current);
            var request = new MovementSupportRequest(body, rise, 2f, MathF.PI / 4f,
                new MovementTransitionContext(Room, body.Feet));
            if (tuning is not { } profile) return SelectSupport(request, lease);
            MovementAvailability status = MovementSupportResolver.Select(request, profile, lease, out var placement);
            return new Capture(status, placement?.Candidate, placement?.Centre ?? default);
        }
        public void Dispose() => World.Dispose();
    }

    readonly record struct Capture(MovementAvailability Availability, MovementSupportCandidate? Candidate, Vector3 Centre);
    static Capture SelectSupport(in MovementSupportRequest request, MovementQueryLease lease)
    {
        MovementAvailability availability = MovementSupportResolver.Select(request, lease, out var placement);
        return new Capture(availability, placement?.Candidate, placement?.Centre ?? default);
    }
}
