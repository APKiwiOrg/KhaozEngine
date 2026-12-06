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
    [MemberData(nameof(BackendPairs))]
    public void ACertificateExecutesOnlyOnTheBackendThatCapturedIt(bool bakedOnCandidate, bool liveOnCandidate, bool reload)
    {
        using var baked = Scene(bakedOnCandidate);
        var navigation = Navigation(baked, reload);
        using var live = Scene(liveOnCandidate);
        Assert.Equal(bakedOnCandidate == liveOnCandidate ? RangeMoveStatus.Dropping : RangeMoveStatus.Blocked,
            Preview(navigation, live));
    }

    [Theory]
    [MemberData(nameof(Rebases))]
    public void ARebaseKeepsTheCertificateOnlyWhileAbsoluteRepresentedGeometryIsUnchanged(bool candidate, bool reload, bool changed)
    {
        using var baked = Scene(candidate, canopy: true);
        var navigation = Navigation(baked, reload);
        using var rebased = Scene(candidate, canopy: true, origin: changed ? ChangedOrigin : UnchangedOrigin);
        Assert.Equal(candidate && changed ? RangeMoveStatus.Blocked : RangeMoveStatus.Dropping, Preview(navigation, rebased));
    }

    [Theory]
    [MemberData(nameof(BackendsBeforeAndAfterReload))]
    public void AnEditElsewhereInTheMeshRefusesOnlyARepackedRepresentation(bool candidate, bool reload)
    {
        using var baked = Scene(candidate, stableKeys: true);
        var navigation = Navigation(baked, reload);
        using var same = Scene(candidate, stableKeys: true);
        Assert.Equal(RangeMoveStatus.Dropping, Preview(navigation, same));
        var document = ContactTerrainScene.Document(4);
        document.SetCornerHeightCm(5, 0, 0, 600);
        using var edited = Scene(candidate, stableKeys: true, document: document);
        Assert.Equal(candidate ? RangeMoveStatus.Blocked : RangeMoveStatus.Dropping, Preview(navigation, edited));
    }

    [Theory]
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

    // T-6. Packed neighbours add sliver references, so only exact evidence charges references to the layer cell limit.
    [Theory]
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

    [Theory]
    [InlineData("flag-cleared")]
    [InlineData("encoding")]
    [InlineData("trailing")]
    [InlineData("authored")]
    public void TheVersionedEvidenceReaderRefusesAChangedEncoding(string mutation)
    {
        if (!PhysicsBackendWorlds.CandidateEnabled) return;
        using var scene = Scene(candidate: true);
        byte[] bytes = Bytes(scene);
        int payload = GroundNavigationBake.HeaderLength + (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8));
        var (evidence, length) = EvidenceBlock(bytes, payload);
        switch (mutation)
        {
            case "flag-cleared": bytes[FlagsOffset] = 0; break;
            case "encoding": bytes[evidence]++; break;
            case "authored": bytes[evidence + length - 1] ^= 1; break;
            default:
                bytes = [.. bytes[..(evidence + length)], 0, .. bytes[(evidence + length)..]];
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(evidence - 4), length + 1);
                BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(12), (ulong)(bytes.Length - payload));
                break;
        }
        SHA256.HashData(bytes.AsSpan(payload), bytes.AsSpan(20, 32));
        using var stream = new MemoryStream(bytes);
        var status = GroundNavigationBake.Load(stream, new(Options, Sources(), Profiles)).Status;
        Assert.Contains(status, new[] { NavBakeLoadStatus.Corrupt, NavBakeLoadStatus.UnsupportedFormat });
    }

    [Fact]
    public void AnExactBakeWithTheVersionedEvidenceFlagIsRefused()
    {
        using var scene = Scene(candidate: false);
        byte[] bytes = Bytes(scene);
        bytes[FlagsOffset] = 1;
        using var stream = new MemoryStream(bytes);
        var status = GroundNavigationBake.Load(stream, new(Options, Sources(), Profiles)).Status;
        Assert.Contains(status, new[] { NavBakeLoadStatus.Corrupt, NavBakeLoadStatus.UnsupportedFormat });
    }

    // The canopy's pose minus the first origin is exact in single precision. Minus the second it rounds.
    static readonly Vector3 CanopyPose = new(1.5f, 8, -1.375f);
    static readonly Vector3 UnchangedOrigin = new(0.5f, 0.25f, -0.5f);
    static readonly Vector3 ChangedOrigin = new(0.1f, 0.3f, 0.7f);

    static ContactTerrainScene Scene(bool candidate, bool stableKeys = false, TileWorldDocument? document = null,
        Vector3 origin = default, bool canopy = false) => new(4, backend: candidate ? PhysicsBackend.Jolt : PhysicsBackend.Bepu,
            stableKeys: stableKeys, document: document, origin: origin, extra: canopy ? Canopy : null);

    // A vertical face above the body: inside the certificate's columns, unseen by column rays and clear of the drop.
    static void Canopy(IPhysicsWorld world, OrdinaryMovementRegistration.Builder builder)
    {
        var handle = world.AddStatic(new TriangleMeshShape([new(0, 0, -0.25f), new(0, 1, -0.25f), new(0, 1, 0.25f)], [0, 1, 2]),
            Pose.At(CanopyPose));
        builder.Add(handle, 0, 0, new("world", "canopy"), CanopyPose + new Vector3(0, 0, -0.25f), CanopyPose + new Vector3(0, 1, 0.25f));
    }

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

    static RangeMoveStatus Preview(GroundNavigation navigation, ContactTerrainScene live)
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
            ContactTerrainScene.Tuning, false, ContactTerrainScene.Dt, live.Context, new(), new PlayerPathInput(0.7f));
    }

    static (int Start, int Length) EvidenceBlock(byte[] bytes, int payload)
    {
        var reader = new NavBakeReader(bytes.AsSpan(payload));
        Assert.True(reader.TryReadInt32(out int width)); Assert.True(reader.TryReadInt32(out int height));
        Assert.True(reader.TryReadBytes(12, out _)); Assert.True(reader.TryReadInt32(out int surfaces));
        Assert.True(reader.TryReadBytes(width * height + surfaces * 12, out _));
        Assert.True(reader.TryReadInt32(out int water)); Assert.True(reader.TryReadBytes(water * 12, out _));
        Assert.True(reader.TryReadInt32(out int evidence));
        return (payload + reader.Position, evidence);
    }
}
