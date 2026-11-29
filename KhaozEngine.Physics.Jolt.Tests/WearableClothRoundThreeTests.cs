using System;
using System.IO;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class WearableClothRoundThreeTests
{
    private static readonly Lazy<ClothFixtureCase> Reference = new(() =>
    {
        var assembly = typeof(WearableClothTests).Assembly;
        using Stream packet = assembly.GetManifestResourceStream("Cloth.portable-inputs.bin")!;
        using Stream manifest = assembly.GetManifestResourceStream("Cloth.reference.json")!;
        return ClothFixturePacket.Read(packet, manifest)[0];
    });

    [Fact]
    public void PacketNormalDragMatchesBareFall()
    {
        var material = Reference.Value.Patch;
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using var session = new WearableClothSession(world);
        Vector3[] nodes = [new(0, 3, 0), new(.25f, 3, 0), new(0, 3, .25f)];
        var bind = WearableClothReviewTests.Panel(nodes) with { Damping = material.Damping, NormalAirDrag = material.AirDrag, Density = material.Density };
        var pose = new WearableClothPose(1, nodes, nodes, default);
        Assert.True(session.TryRebind(bind, pose, out var status), status.ToString());
        const float h = 1f / 120;
        float velocity = 0, position = 3;
        float retain = MathF.Exp(-material.AirDrag / material.Density * h);
        var samples = new[] { pose };
        for (int tick = 1; tick <= 60; tick++)
        {
            velocity = (velocity - 9.81f * h) * retain;
            position += velocity * h;
            status = session.Advance(new(tick / 120d, samples, pose));
            Assert.Equal(WearableClothRefusal.None, status.Reason);
        }

        Assert.InRange(session.CurrentMaterial[0].Y, position - .008f, position + .008f);
    }

    [Fact]
    public void PacketNormalDragMatchesBareReleaseFromASupport()
    {
        var material = Reference.Value.Patch;
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using var session = new WearableClothSession(world);
        float thickness = material.HalfThickness;
        Vector3[] nodes = [new(0, thickness, 0), new(.25f, thickness, 0), new(0, thickness, .25f)];
        var bind = WearableClothReviewTests.Panel(nodes) with
        {
            HalfThickness = thickness, Damping = material.Damping, NormalAirDrag = material.AirDrag,
            Density = material.Density,
        };
        var floorPose = Pose.At(new(0, -.1f, 0));
        ulong floor = world.InstallClothSupport(new BoxShape(new(.5f, .1f, .5f)), floorPose, 702, 0);
        var loaded = new WearableClothPose(1, nodes, nodes, new[] { world.ClothSupportAt(floor, floorPose) });
        Assert.True(session.TryRebind(bind, loaded, out var status), status.ToString());
        Assert.Equal(WearableClothRefusal.None, session.Advance(new(1d / 120, new[] { loaded }, loaded)).Reason);
        Assert.Equal(floor, session.NativeContactEvidence[0].contact.support);
        float position = session.CurrentMaterial[0].Y;
        world.RemoveCosmeticClothSupport(floor);

        var released = loaded with { Epoch = 2, Supports = default };
        Assert.True(session.TryRebind(bind, released, out status), status.ToString());
        float velocity = 0;
        const float h = 1f / 120;
        float retain = MathF.Exp(-material.AirDrag / material.Density * h);
        var sample = new[] { released };
        for (int tick = 2; tick <= 61; tick++)
        {
            velocity = (velocity - 9.81f * h) * retain;
            position += velocity * h;
            status = session.Advance(new(tick / 120d, sample, released));
            Assert.Equal(WearableClothRefusal.None, status.Reason);
            Assert.InRange(session.CurrentMaterial[0].Y, position - .008f, position + .008f);
        }
    }

    [Fact]
    public void PendingFaceSolveReusesTheRecordedTick86Material()
    {
        ClothFixtureCase fixture = Reference.Value;
        var bind = WearableClothTests.CapeBind(fixture);
        using var stream = typeof(WearableClothTests).Assembly.GetManifestResourceStream("Cloth.flat-tick-86.bin")!;
        using var reader = new BinaryReader(stream);
        Vector3[] opening = Read(), material = Read();
        Assert.Equal(stream.Length, stream.Position);
        var pose = Sample(fixture.Motion.Ticks[86]);
        var proof = new ClothVisibleSurfaceOracle(bind);
        var lead = new WearableClothFrame(85d / 120, default, Sample(fixture.Motion.Ticks[85]));
        Assert.True(proof.TryStage(lead, opening, out var initial), initial.Status.ToString());
        proof.Accept(initial, lead.Pose.Supports.Span);
        Assert.True(proof.TryFit(new(86d / 120, default, pose), material, out var fitted, out var raw),
            fitted.Status.ToString());
        Assert.Equal(WearableClothRefusal.VisibleSupport, raw.Reason);
        Assert.InRange(raw.Witness.SignedDistance, -.000984f, -.000981f);

        Vector3[] Read()
        {
            var points = new Vector3[bind.Nodes.Length];
            for (int i = 0; i < points.Length; i++)
                points[i] = new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            return points;
        }

        WearableClothPose Sample(ClothPose pose)
        {
            var chest = pose.Chest * pose.Wearer;
            return new(1, Array.ConvertAll(fixture.Patch.Fitted, p => Vector3.Transform(p, chest)),
                Array.ConvertAll(fixture.Surface.Source, p => Vector3.Transform(p, chest)),
                new[] { Support(pose.Lip, 1), Support(pose.Recess, 2) });
        }

        static WearableClothSupport Support(ClothCapsule capsule, ulong id) =>
            new(id, WearableClothTests.RigidPose(capsule), new(0, .5f * Vector3.Distance(capsule.A, capsule.B), 0),
                capsule.Radius);
    }

    [Fact]
    public void SpatiallySeparateTrianglesDoNotFillTheMeshBounds()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        using var session = new WearableClothSession(world);
        Vector3[] wall = [new(-4, -2, -2), new(-4, 2, -2), new(-4, 0, 2),
            new(4, -2, -2), new(4, 2, -2), new(4, 0, 2)];
        world.AddStatic(new TriangleMeshShape(wall, [0, 1, 2, 3, 5, 4]), Pose.Identity);
        Vector3[] cloth = [Vector3.Zero, .2f * Vector3.UnitX, .2f * Vector3.UnitZ];
        var pose = new WearableClothPose(1, cloth, cloth, default);

        Assert.True(session.TryRebind(WearableClothReviewTests.Panel(cloth), pose, out var status), status.ToString());
        Assert.Equal(WearableClothRefusal.None, session.Advance(new(1d / 120, new[] { pose }, pose)).Reason);
    }

    [Fact]
    public void RotatingMeshRemainsClearInsideItsEmptyBounds()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        using var session = new WearableClothSession(world);
        Vector3[] wall = [new(-4, -2, -2), new(-4, 2, -2), new(-4, 0, 2),
            new(4, -2, -2), new(4, 2, -2), new(4, 0, 2)];
        ulong body = world.InstallClothSupport(new TriangleMeshShape(wall, [0, 1, 2, 3, 5, 4]), Pose.Identity,
            703, 0, cosmeticOnly: false);
        Vector3[] nodes = [Vector3.Zero, .2f * Vector3.UnitX, .2f * Vector3.UnitZ];
        var pose = new WearableClothPose(1, nodes, nodes, new[] { world.ClothSupportAt(body, Pose.Identity) });
        Assert.True(session.TryRebind(WearableClothReviewTests.Panel(nodes), pose, out var status), status.ToString());

        var rotation = new Pose(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitY, .5f));
        var turned = pose with { Supports = new[] { world.ClothSupportAt(body, rotation) } };
        Assert.Equal(WearableClothRefusal.None, session.Advance(new(1d / 120, new[] { turned }, turned)).Reason);
    }

    [Fact]
    public void NearbySixtyFifthLeafRefusesClothButCompletesTheRigidTick()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        using var session = new WearableClothSession(world);
        Vector3[] nodes = [Vector3.Zero, .2f * Vector3.UnitX, .2f * Vector3.UnitZ];
        var pose = new WearableClothPose(1, nodes, nodes, default);
        Assert.True(session.TryRebind(WearableClothReviewTests.Panel(nodes), pose, out var status), status.ToString());
        ulong accepted = session.Surface.Generation;
        for (int i = 0; i < 65; i++)
            world.AddStatic(new BoxShape(new(.05f, .001f, .05f)), Pose.At(new(.05f, .003f, .05f)));

        status = session.Advance(new(1d / 120, new[] { pose }, pose));
        Assert.Equal(WearableClothRefusal.WorkLimit, status.Reason);
        Assert.Equal(accepted, session.Surface.Generation);
        Assert.Equal(1ul, world.CompletedTick);
    }

    [Fact]
    public void DistantSixtyFifthStaticCannotFaultTheWorld()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        using var session = new WearableClothSession(world);
        for (int i = 0; i < 64; i++)
            world.AddStatic(new BoxShape(new(.2f)), Pose.At(new(5 + i, 0, 0)));
        Vector3[] cloth = [Vector3.Zero, .2f * Vector3.UnitX, .2f * Vector3.UnitZ];
        var pose = new WearableClothPose(1, cloth, cloth, default);
        Assert.True(session.TryRebind(WearableClothReviewTests.Panel(cloth), pose, out var status), status.ToString());

        world.AddStatic(new BoxShape(new(.2f)), Pose.At(new(70, 0, 0)));
        Assert.Equal(WearableClothRefusal.None, session.Advance(new(1d / 120, new[] { pose }, pose)).Reason);
        Assert.Equal(1ul, world.CompletedTick);
    }

    [Fact]
    public void RebaseRefusesArbitrarySkinTargets()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        using var session = new WearableClothSession(world);
        Vector3[] nodes = [Vector3.Zero, .2f * Vector3.UnitX, .2f * Vector3.UnitZ];
        var bind = WearableClothReviewTests.Panel(nodes);
        bind.Nodes[0] = bind.Nodes[0] with { MaxDistance = 0 };
        var pose = new WearableClothPose(1, nodes, nodes, default);
        Assert.True(session.TryRebind(bind, pose, out var status), status.ToString());
        Vector3[] wrong = (Vector3[])nodes.Clone();
        wrong[0] += Vector3.UnitY;
        ulong accepted = session.Surface.Generation;

        Assert.Equal(WearableClothRefusal.InvalidInput, session.Rebase(Vector3.Zero, pose with { Epoch = 2, Skin = wrong }).Reason);
        Assert.Equal(accepted, session.Surface.Generation);
        Assert.Equal(WearableClothRefusal.None, session.Advance(new(1d / 120, new[] { pose }, pose)).Reason);
    }
}
