using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using KhaozEngine.Tests.TileWorld.Physics.Fixtures;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Physics;

public class ContactTerrainRepresentationTests
{
    const int FlagsOffset = 6;

    static readonly PhysicsNavBakeOptions Options = ContactTerrainOptInTests.Options with { CaptureTerrainDescentEvidence = true };
    static readonly NavBakeProfile[] Profiles = [new NavBakeProfile("player", ContactTerrainScene.Tuning, default)
        { MaxDropMetres = 6, AllowTerrainDescents = true }];

    public static IEnumerable<object[]> BackendPairs() =>
        from baked in PhysicsBackendWorlds.Backends()
        from live in PhysicsBackendWorlds.Backends()
        from reload in new[] { false, true }
        select new object[] { baked[0], live[0], reload };

    public static IEnumerable<object[]> BackendsBeforeAndAfterReload() =>
        from backend in PhysicsBackendWorlds.Backends()
        from reload in new[] { false, true }
        select new object[] { backend[0], reload };

    public static IEnumerable<object[]> Rebases() =>
        from row in BackendsBeforeAndAfterReload()
        from changed in new[] { false, true }
        select new object[] { row[0], row[1], changed };

    [Theory]
    [Trait("Category", "PhysicsParity")]
    [MemberData(nameof(BackendPairs))]
    public void APackedTerrainRepresentationMismatchRefusesTheCertificate(bool bakedOnCandidate, bool liveOnCandidate, bool reload)
    {
        using var baked = Scene(bakedOnCandidate);
        var navigation = Navigation(baked, reload);
        using var live = Scene(liveOnCandidate);
        Assert.Equal(bakedOnCandidate == liveOnCandidate ? RangeMoveStatus.Dropping : RangeMoveStatus.Blocked,
            Preview(navigation, live));
    }

    [Theory]
    [Trait("Category", "PhysicsParity")]
    [MemberData(nameof(Rebases))]
    public void ARebaseKeepsTheCertificateOnlyWhileAbsoluteRepresentedGeometryIsUnchanged(bool candidate, bool reload, bool changed)
    {
        using var baked = Scene(candidate, canopy: true);
        var navigation = Navigation(baked, reload);
        using var rebased = Scene(candidate, canopy: true, origin: changed ? ChangedOrigin : UnchangedOrigin);
        Assert.Equal(candidate && changed ? RangeMoveStatus.Blocked : RangeMoveStatus.Dropping, Preview(navigation, rebased));
    }

    [Theory]
    [Trait("Category", "PhysicsParity")]
    [MemberData(nameof(BackendsBeforeAndAfterReload))]
    public void AnEditElsewhereInTheMeshRefusesOnlyARepackedRepresentation(bool candidate, bool reload)
    {
        using var baked = Scene(candidate, stableKeys: true);
        var navigation = Navigation(baked, reload);
        using var same = Scene(candidate, stableKeys: true);
        Assert.Equal(RangeMoveStatus.Dropping, Preview(navigation, same));
        using var edited = Scene(candidate, stableKeys: true, document: EditedElsewhere());
        Assert.Equal(candidate ? RangeMoveStatus.Blocked : RangeMoveStatus.Dropping, Preview(navigation, edited));
    }

    // Each row first runs the certificate on the world it was baked in, so the capture's own read and the shared
    // read both describe that world before it changes.
    [Theory]
    [InlineData("rebase-changed", false, RangeMoveStatus.Blocked)]
    [InlineData("rebase-changed", true, RangeMoveStatus.Blocked)]
    [InlineData("rebase-unchanged", false, RangeMoveStatus.Dropping)]
    [InlineData("rebase-unchanged", true, RangeMoveStatus.Dropping)]
    [InlineData("reinstall-edited", false, RangeMoveStatus.Blocked)]
    [InlineData("reinstall-edited", true, RangeMoveStatus.Blocked)]
    [InlineData("reinstall-same", false, RangeMoveStatus.Dropping)]
    [InlineData("reinstall-same", true, RangeMoveStatus.Dropping)]
    public void AChangeToTheBakedWorldInvalidatesItsEarlierRead(string change, bool reload, RangeMoveStatus expected)
    {
        if (!PhysicsBackendWorlds.CandidateEnabled) return;
        bool rebase = change.StartsWith("rebase", StringComparison.Ordinal);
        var baked = Scene(candidate: true, stableKeys: !rebase, canopy: rebase);
        var live = baked;
        try
        {
            var navigation = Navigation(baked, reload);
            Assert.Equal(RangeMoveStatus.Dropping, Preview(navigation, baked));
            if (rebase) baked.World.Rebase(change == "rebase-changed" ? ChangedOrigin : UnchangedOrigin);
            else live = baked.Reinstall(change == "reinstall-edited" ? EditedElsewhere() : ContactTerrainScene.Document(4));
            Assert.Equal(expected, Preview(navigation, live));
        }
        finally { live.Dispose(); }
    }

    [Theory]
    [Trait("Issue", "2114")]
    [InlineData(false)]
    [InlineData(true)]
    public void AChangedInstalledOwnerRefusesTheCertificateOnTheSameWorld(bool reload)
    {
        if (!PhysicsBackendWorlds.CandidateEnabled) return;
        StaticHandle canopy = default;
        using var scene = Scene(candidate: true, extra: (world, builder) =>
        {
            canopy = AddCanopy(world);
            RegisterCanopy(builder, canopy, "canopy");
        });
        var navigation = Navigation(scene, reload);
        Assert.Equal(RangeMoveStatus.Dropping, Preview(navigation, scene));

        var builder = scene.Installed.CreateMovementRegistrationBuilder("world", scene.Registration.Extent);
        RegisterCanopy(builder, canopy, "renamed-canopy");
        OrdinaryMovementRegistration registration;
        using (var lease = ((IPhysicsQueryLeaseSource)scene.World).AcquireQueryReadLease())
            registration = builder.Build(lease);
        using var rebound = new GroundMoveContext(scene.Colliders.MovementGroundHeight, scene.Colliders.MovementGroundNormal,
            scene.World, null, null, null, null, registration, scene.Context.MovementBoundary);
        Assert.Equal(RangeMoveStatus.Blocked, Preview(navigation, scene, rebound));
    }

    [Theory]
    [Trait("Category", "PhysicsParity")]
    [MemberData(nameof(BackendsBeforeAndAfterReload))]
    public void AFaceReachingFarBeyondTheColumnsDoesNotWidenTheRead(bool candidate, bool reload)
    {
        using var baked = Scene(candidate, extra: LongFaceOverACrowd);
        var navigation = Navigation(baked, reload);
        using var live = Scene(candidate, extra: LongFaceOverACrowd);
        Assert.Equal(RangeMoveStatus.Dropping, Preview(navigation, live));
    }

    [Theory]
    [Trait("Category", "PhysicsParity")]
    [MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    public void OnlyDriftedEvidenceSetsTheVersionedEvidenceFlagAndBothRewriteIdentically(bool candidate)
    {
        using var scene = Scene(candidate);
        byte[] bytes = Bytes(scene);
        Assert.Equal(4, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4)));
        Assert.Equal(candidate ? 1 : 0, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(FlagsOffset)));
        using var stream = new MemoryStream(bytes);
        var loaded = GroundNavigationBake.Load(stream, new(Options, Sources(), Profiles));
        Assert.Equal(NavBakeLoadStatus.Loaded, loaded.Status);
        using var rewritten = new MemoryStream();
        loaded.Bake!.WriteTo(rewritten);
        Assert.Equal(bytes, rewritten.ToArray());
    }

    // Packed neighbours add sliver references, so only exact evidence charges references to the layer cell limit.
    [Theory]
    [Trait("Category", "PhysicsParity")]
    [MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    public void DriftedReferencesAreBudgetedApartFromTheLayerCellLimit(bool candidate)
    {
        using var scene = Scene(candidate);
        var options = Options with { MaxLayerCells = 256 };
        if (candidate)
        {
            using var capture = PhysicsNavBake.Capture(scene.Context, options, _ => 0);
            Assert.InRange(capture.DescentEvidence!.ReferenceCount, options.MaxLayerCells + 1,
                options.MaxLayerCells * DescentReferenceBudget.ReferencesPerLayerCell);
            return;
        }
        var refusal = Assert.Throws<PhysicsNavDescentEvidenceException>(() => PhysicsNavBake.Capture(scene.Context, options, _ => 0));
        Assert.Equal(PhysicsNavDescentEvidenceReason.CapacityExceeded, refusal.Reason);
    }

    // Each row reseals the workload digest and the payload checksum, so only the named decoder check can refuse it.
    [Theory]
    [InlineData("encoding", NavBakeLoadStatus.UnsupportedFormat)]
    [InlineData("trailing", NavBakeLoadStatus.Corrupt)]
    public void AResealedVersionedEvidenceBlockIsRefusedByItsDecoderCheck(string mutation, NavBakeLoadStatus expected)
    {
        if (!PhysicsBackendWorlds.CandidateEnabled) return;
        using var scene = Scene(candidate: true);
        byte[] bytes = Bytes(scene);
        Assert.Equal(NavBakeLoadStatus.Loaded, Load(Resealed(bytes)));
        var (evidence, length) = EvidenceBlock(bytes);
        if (mutation == "encoding") bytes[evidence]++;
        else
        {
            bytes = [.. bytes[..(evidence + length)], 0, .. bytes[(evidence + length)..]];
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(evidence - 4), length + 1);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(12), (ulong)(bytes.Length - Payload(bytes)));
        }
        Assert.Equal(expected, Load(Resealed(bytes)));
    }

    // The evidence layout and the digest each refuse a flipped flag. TerrainEvidenceCodecTests isolates the digest binding.
    [Theory]
    [Trait("Category", "PhysicsParity")]
    [MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    public void AHeaderFlagThatDisagreesWithItsEvidenceNeverLoads(bool candidate)
    {
        using var scene = Scene(candidate);
        byte[] bytes = Bytes(scene);
        bytes[FlagsOffset] ^= 1;
        Assert.Equal(candidate ? NavBakeLoadStatus.Corrupt : NavBakeLoadStatus.UnsupportedFormat, Load(bytes));
    }

    // The canopy's pose minus the first origin is exact in single precision. Minus the second it rounds.
    static readonly Vector3 CanopyPose = new(1.5f, 8, -1.375f);
    static readonly Vector3 UnchangedOrigin = new(0.5f, 0.25f, -0.5f);
    static readonly Vector3 ChangedOrigin = new(0.1f, 0.3f, 0.7f);

    static ContactTerrainScene Scene(bool candidate, bool stableKeys = false, TileWorldDocument? document = null,
        Vector3 origin = default, bool canopy = false, Action<IPhysicsWorld, OrdinaryMovementRegistration.Builder>? extra = null) =>
        new(4, backend: candidate ? PhysicsBackend.Jolt : PhysicsBackend.Bepu, stableKeys: stableKeys, document: document,
            origin: origin, extra: extra ?? (canopy ? Canopy : null));

    static TileWorldDocument EditedElsewhere()
    {
        var document = ContactTerrainScene.Document(4);
        document.SetCornerHeightCm(5, 0, 0, 600);
        return document;
    }

    // One vertical face starts inside the certificate's columns and runs 20 m past them, above more far statics
    // than the read may visit. Column rays miss vertical faces, and all of it clears the drop.
    static void LongFaceOverACrowd(IPhysicsWorld world, OrdinaryMovementRegistration.Builder builder)
    {
        const int crowd = 1100;
        var longFace = world.AddStatic(new TriangleMeshShape([new(1.5f, 8, -1.5f), new(1.5f, 9, -1.5f), new(1.5f, 9, 19)], [0, 1, 2]),
            Pose.Identity);
        builder.Add(longFace, 0, 0, new("world", "long-face"), new(1.5f, 8, -1.5f), new(1.5f, 9, 19));
        var vertices = new Vector3[3 * crowd];
        for (int i = 0; i < crowd; i++)
        {
            float z = 10 + i / 128f;
            vertices[3 * i] = new(1.5f, 8, z); vertices[3 * i + 1] = new(1.5f, 8.5f, z); vertices[3 * i + 2] = new(1.75f, 8.5f, z);
        }
        var far = world.AddStatic(new TriangleMeshShape(vertices, Enumerable.Range(0, vertices.Length).ToArray()), Pose.Identity);
        builder.Add(far, 0, crowd - 1, new("world", "far-crowd"), new(1.5f, 8, 10), new(1.75f, 8.5f, 19));
    }

    // A vertical face above the body: inside the certificate's columns, unseen by column rays and clear of the drop.
    static void Canopy(IPhysicsWorld world, OrdinaryMovementRegistration.Builder builder) => RegisterCanopy(builder, AddCanopy(world), "canopy");

    static StaticHandle AddCanopy(IPhysicsWorld world) => world.AddStatic(
        new TriangleMeshShape([new(0, 0, -0.25f), new(0, 1, -0.25f), new(0, 1, 0.25f)], [0, 1, 2]), Pose.At(CanopyPose));

    static void RegisterCanopy(OrdinaryMovementRegistration.Builder builder, StaticHandle handle, string owner) =>
        builder.Add(handle, 0, 0, new("world", owner), CanopyPose + new Vector3(0, 0, -0.25f), CanopyPose + new Vector3(0, 1, 0.25f));

    static NavBakeSources Sources() => new NavBakeSources().Add("world", new byte[32]);

    static GroundNavigationBake Bake(ContactTerrainScene scene)
    {
        using var capture = PhysicsNavBake.Capture(scene.Context, Options, _ => 0);
        return GroundNavigationBake.Create(capture, Sources(), Profiles);
    }

    static byte[] Bytes(ContactTerrainScene scene)
    {
        using var stream = new MemoryStream();
        Bake(scene).WriteTo(stream);
        return stream.ToArray();
    }

    static GroundNavigation Navigation(ContactTerrainScene scene, bool reload)
    {
        var bake = Bake(scene);
        if (!reload) return bake.GetProfile("player");
        using var stream = new MemoryStream();
        bake.WriteTo(stream);
        stream.Position = 0;
        var loaded = GroundNavigationBake.Load(stream, new(Options, Sources(), Profiles));
        Assert.Equal(NavBakeLoadStatus.Loaded, loaded.Status);
        return loaded.Bake!.GetProfile("player");
    }

    static RangeMoveStatus Preview(GroundNavigation navigation, ContactTerrainScene live, GroundMoveContext? context = null)
    {
        var grid = navigation.Space.Layers[0];
        var (sx, sz) = grid.CellOf(live.From.X, live.From.Z);
        var (tx, tz) = grid.CellOf(live.To.X, live.To.Z);
        var link = navigation.Graph.Links.Single(l => l.Kind == NavLinkKind.Drop &&
            l.FromX == sx && l.FromZ == sz && l.ToX == tx && l.ToZ == tz);
        var body = new MoveState
        {
            Position = live.From + Vector3.UnitY * ContactTerrainScene.Tuning.CapsuleHalfHeight,
            Grounded = true,
            SpeedScale = 1
        };
        return ContactDropPreview.Prove(navigation, new NavDropTraversal(link, live.From, live.To), body,
            ContactTerrainScene.Tuning, false, ContactTerrainScene.Dt, context ?? live.Context, new(), new PlayerPathInput(0.7f));
    }

    static NavBakeLoadStatus Load(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        return GroundNavigationBake.Load(stream, new(Options, Sources(), Profiles)).Status;
    }

    static int Payload(byte[] bytes) => GroundNavigationBake.HeaderLength + (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8));

    // Rewrites the single profile's workload digest for the current bytes and flag, then the payload checksum.
    static byte[] Resealed(byte[] bytes)
    {
        int payload = Payload(bytes);
        var (evidence, length) = EvidenceBlock(bytes);
        var reader = new NavBakeReader(bytes.AsSpan(evidence + length));
        Assert.True(reader.TryReadInt32(out int dataLength)); Assert.True(reader.TryReadBytes(dataLength, out var data));
        Assert.True(reader.TryReadInt32(out int factsLength)); Assert.True(reader.TryReadBytes(factsLength, out var facts));
        byte[] digest = TerrainWorkload.Digest(bytes.AsSpan(GroundNavigationBake.HeaderLength, payload - GroundNavigationBake.HeaderLength),
            bytes.AsSpan(evidence, length), Profiles[0].Name, data, facts, bytes[FlagsOffset] == 1);
        digest.CopyTo(bytes.AsSpan(evidence + length + reader.Position));
        SHA256.HashData(bytes.AsSpan(payload), bytes.AsSpan(20, 32));
        return bytes;
    }

    static (int Start, int Length) EvidenceBlock(byte[] bytes)
    {
        int payload = Payload(bytes);
        var reader = new NavBakeReader(bytes.AsSpan(payload));
        Assert.True(reader.TryReadInt32(out int width)); Assert.True(reader.TryReadInt32(out int height));
        Assert.True(reader.TryReadBytes(12, out _)); Assert.True(reader.TryReadInt32(out int surfaces));
        Assert.True(reader.TryReadBytes(width * height + surfaces * 12, out _));
        Assert.True(reader.TryReadInt32(out int water)); Assert.True(reader.TryReadBytes(water * 12, out _));
        Assert.True(reader.TryReadInt32(out int evidence));
        return (payload + reader.Position, evidence);
    }
}
