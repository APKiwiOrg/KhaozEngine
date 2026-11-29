using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class WearableClothTests(ITestOutputHelper output)
{
    private static readonly Lazy<System.Collections.Generic.IReadOnlyList<ClothFixtureCase>> Cases = new(() =>
    {
        var assembly = typeof(WearableClothTests).Assembly;
        using Stream packet = assembly.GetManifestResourceStream("Cloth.portable-inputs.bin")!;
        using Stream manifest = assembly.GetManifestResourceStream("Cloth.reference.json")!;
        return ClothFixturePacket.Read(packet, manifest);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DetailedCapeMeetsFrozenGates(bool flat, bool batch)
    {
        ClothFixtureCase fixture = Cases.Value.Single(row => row.Flat == flat);
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var receipt = new ClothQualificationReceipt(flat, batch);
        using var session = new WearableClothSession(world) { Evidence = receipt };
        var bind = CapeBind(fixture);
        ClothPose initial = fixture.Motion.Ticks[0];
        var lip = InstallCapsule(initial.Lip, 1);
        var recess = InstallCapsule(initial.Recess, 2);
        var pose = Sample(initial);
        bool requireQualification = Environment.GetEnvironmentVariable("KE_JOLT_CLOTH_QUALIFY") == "1";
        bool bound = session.TryRebind(bind, pose, out var status);
        if (!bound)
        {
            receipt.Observe(0, status);
            receipt.Write(output);
            Assert.Equal(0ul, session.Surface.Generation);
        }
        Assert.True(bound, status.ToString());
        AssertClearAtBind(fixture.Surface.Faces, initial, session.Surface.Current.Span);

        var frames = new ClothFrame[fixture.Samples.Count(sample => sample.Measured)];
        int next = 0, tick = 0;
        var ticks = new WearableClothPose[2];
        Span<WearableClothStatus> batchStatus = stackalloc WearableClothStatus[1];
        foreach (ClothSample sample in fixture.Samples)
        {
            int target = (int)Math.Floor(sample.Time * fixture.Motion.StepHz + 1e-9);
            for (int i = tick; i < target; i++)
                ticks[i - tick] = Sample(fixture.Motion.Ticks[i + 1]);
            var frame = new WearableClothFrame(sample.Time, ticks.AsMemory(0, target - tick), Sample(sample.Closing));
            ulong accepted = session.Surface.Generation;
            if (tick != target || sample.Time > 0)
            {
                if (batch)
                {
                    WearableClothSession.AdvanceBatch([session], [frame], batchStatus);
                    status = batchStatus[0];
                }
                else
                {
                    status = session.Advance(frame);
                }
            }
            tick = target;
            receipt.Observe(sample.Time, status);
            if (status.Reason != WearableClothRefusal.None)
                Assert.Equal(accepted, session.Surface.Generation);
            if (sample.Measured)
            {
                Vector3[] positions = session.Surface.Current.ToArray();
                Assert.True(Matrix4x4.Invert(sample.Closing.Wearer, out var local));
                for (int i = 0; i < positions.Length; i++)
                    positions[i] = Vector3.Transform(positions[i], local);
                frames[next++] = new(sample.Time, positions, status.Reason != WearableClothRefusal.None, status.Recovered,
                    status.BroadVisits, status.NarrowCandidates);
            }
        }

        Assert.Equal(frames.Length, next);
        Assert.Equal(20ul * 120, world.CompletedTick);
        receipt.Score = ClothReferenceMeasurements.Score(fixture, frames);
        receipt.Write(output);
        string evidence = $"{receipt.Score} First candidate refusal {receipt.FirstRefusal}";
        if (requireQualification)
            Assert.True(receipt.Passed, evidence);
        else if (!receipt.Passed)
            AssertExpectedHold(flat, receipt, evidence);

        ulong InstallCapsule(ClothCapsule capsule, ulong id) => world.InstallClothSupport(
            new CapsuleShape(capsule.Radius, Vector3.Distance(capsule.A, capsule.B)), RigidPose(capsule), id, .5f);

        WearableClothPose Sample(ClothPose sample)
        {
            var chest = sample.Chest * sample.Wearer;
            return new(1, Array.ConvertAll(fixture.Patch.Fitted, point => Vector3.Transform(point, chest)),
                Array.ConvertAll(fixture.Surface.Source, point => Vector3.Transform(point, chest)),
                new[] { world.ClothSupportAt(lip, RigidPose(sample.Lip)), world.ClothSupportAt(recess, RigidPose(sample.Recess)) });
        }
    }

    private static void AssertExpectedHold(bool flat, ClothQualificationReceipt receipt, string evidence)
    {
        Assert.NotNull(receipt.Score);
        ClothFailure expected = flat ? ClothFailure.Bearing | ClothFailure.LateReentry | ClothFailure.Plumb :
            ClothFailure.Plumb | ClothFailure.Tangent;
        Assert.True((receipt.Score.Failures & ~expected) == ClothFailure.None, evidence);
        Assert.Null(receipt.FirstRefusal);
    }

    private static void AssertClearAtBind(ReadOnlySpan<ClothTriangle> faces, in ClothPose pose,
        ReadOnlySpan<Vector3> positions)
    {
        int crossings = 0, contained = 0;
        float minimum = float.PositiveInfinity;
        foreach (var face in faces)
        {
            Vector3 a = positions[face.A], b = positions[face.B], c = positions[face.C];
            minimum = MathF.Min(minimum, ClothGeometry.Contact(pose.Lip, a, b, c, ref crossings, ref contained));
            minimum = MathF.Min(minimum, ClothGeometry.Contact(pose.Recess, a, b, c, ref crossings, ref contained));
        }
        Assert.True(minimum >= -.000001f);
        Assert.Equal(0, crossings);
        Assert.Equal(0, contained);
    }

    [Fact]
    public void MovingSupportAndNonNeighborFoldClearContinuously()
    {
        var bind = Panels();
        Vector3[] start = bind.Nodes.Select(node => node.Fitted).ToArray();
        Vector3[] across = (Vector3[])start.Clone();
        for (int i = 3; i < across.Length; i++)
            across[i].Z = -1;

        var oracle = new ClothVisibleSurfaceOracle(bind);
        var opening = new WearableClothPose(1, start, start, default);
        var closing = new WearableClothPose(1, across, across, default);
        Assert.True(oracle.TryStage(new(0, default, opening), start, out var first));
        oracle.Accept(first, opening.Supports.Span);
        Assert.True(new ClothVisibleSurfaceOracle(bind).TryStage(new(0, default, closing), across, out _));
        Assert.False(oracle.TryStage(new(1d / 120, default, closing), across, out var fold));
        Assert.Equal(WearableClothRefusal.VisibleFold, fold.Refusal);
        Assert.Equal(.5f, fold.Status.Witness.Fraction);
        Assert.Equal(0f, fold.Status.Witness.SignedDistance);

        var far = new Pose(new Vector3(3, 0, -1), Quaternion.Identity);
        Vector3[] corners = [new(-.02f, -.2f, -.02f), new(.02f, -.2f, -.02f),
            new(0, .2f, -.02f), new(0, 0, .02f)];
        WearableClothTriangle[] armourFaces = [new(0, 2, 1), new(0, 1, 3), new(1, 2, 3), new(2, 0, 3)];
        var armour = new WearableClothSupport(1, far, Vector3.Zero,
            HullVertices: ImmutableArray.CreateRange(corners), HullFaces: ImmutableArray.CreateRange(armourFaces));
        var lower = new WearableClothSupport(2, far, new(.1f, 0, 0), .01f);
        var wall = new WearableClothSupport(0, new(new Vector3(3, 0, 0), Quaternion.Identity), new(.01f, 1, 2));
        foreach (var support in new[] { armour, lower })
        {
            var proof = new ClothVisibleSurfaceOracle(bind);
            var before = support with { Pose = new(new(0, 0, -.5f), Quaternion.Identity) };
            var after = support with { Pose = new(new(0, 0, .5f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, .4f)) };
            Assert.True(proof.TryStage(new(0, default, opening with { Supports = new[] { before, wall } }), start, out var accepted));
            proof.Accept(accepted, new[] { before, wall });
            Assert.True(new ClothVisibleSurfaceOracle(bind).TryStage(new(0, default, opening with
                { Supports = new[] { after, wall } }), start, out _));
            Assert.False(proof.TryStage(new(1d / 120, default, opening with { Supports = new[] { after, wall } }),
                start, out var contact));
            Assert.Equal(WearableClothRefusal.VisibleSupport, contact.Refusal);
            Assert.Equal(support.Body, contact.Support);
            Assert.True(contact.Status.Witness.SignedDistance < 0);
            Assert.InRange(contact.Status.Witness.Fraction, .25f, .75f);
        }
    }

    [Fact]
    public void ClothFrictionControlsRejectHoverAndWeld()
    {
        var fixture = Cases.Value.Single(row => !row.Flat);
        foreach (var (name, expected) in new[] { ("hover", ClothFailure.Bearing), ("weld", ClothFailure.Withdrawal) })
        {
            var (input, trace) = fixture.Controls.Single(control => control.Name == name).Apply(fixture);
            var score = ClothReferenceMeasurements.Score(input, trace);
            Assert.True(score.Failures.HasFlag(expected), score.ToString());
        }

        Assert.InRange(SledTravel(0).Length(), 0, .002f);
        Assert.InRange(Vector3.Distance(SledTravel(.5f), .025f * Vector3.UnitX), 0, .002f);
    }

    [Fact]
    public void ReplacementChecksCurrentSupportsAndRetainsLastAcceptedSurfaceOnRefusal()
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using var session = new WearableClothSession(world);
        var bind = Panels();
        Vector3[] nodes = bind.Nodes.Select(node => node.Fitted).ToArray();
        Vector3 half = new(.5f);
        Pose clearPose = Pose.At(2 * Vector3.UnitX);
        ulong body = world.InstallClothSupport(new BoxShape(half), clearPose, 73, 0);
        var clear = world.ClothSupportAt(body, clearPose);
        var blocked = world.ClothSupportAt(body, Pose.Identity);
        var pose = new WearableClothPose(4, nodes, nodes, new[] { clear });
        Assert.True(session.TryRebind(bind, pose, out var status), status.ToString());
        Vector3[] settled = session.Surface.Current.ToArray();
        ulong accepted = session.Surface.Generation;

        var replacement = bind with { Source = bind.Source + 1 };
        Assert.False(session.TryRebind(replacement, pose with { Epoch = 5, Supports = new[] { blocked } }, out status));
        Assert.Equal(WearableClothRefusal.VisibleSupport, status.Reason);
        Assert.Equal(replacement.Source, status.Source);
        Assert.Equal(5ul, status.Epoch);
        Assert.Equal(accepted, session.Surface.Generation);
        Assert.Equal(settled, session.Surface.Current.ToArray());

        Vector3[] acrossOldSupport = Array.ConvertAll(nodes, node => node + 2 * Vector3.UnitX);
        var nextSupport = clear with { Pose = new(new(4, 0, 0), Quaternion.Identity) };
        var next = new WearableClothPose(5, acrossOldSupport, acrossOldSupport, new[] { nextSupport });
        var fittedReplacement = replacement with
        {
            Nodes = replacement.Nodes.Select((node, index) => node with { Fitted = acrossOldSupport[index] }).ToArray(),
        };
        Assert.True(session.TryRebind(fittedReplacement, next, out status), status.ToString());
        Assert.True(session.Surface.Generation > accepted);
        Assert.Equal(acrossOldSupport, session.Surface.Current.ToArray());
        Assert.True(session.TryRebind(fittedReplacement with { Source = bind.Source }, next with { Epoch = 6 },
            out status), status.ToString());
        Assert.All(session.Surface.Current.ToArray().Zip(acrossOldSupport), pair =>
            Assert.InRange(Vector3.Distance(pair.First, pair.Second), 0, .0005f));
        Assert.False(session.TryRebind(bind, pose, out status));
        Assert.Equal(WearableClothRefusal.StaleEpoch, status.Reason);

        var live = next with { Epoch = 6 };
        Assert.Equal(WearableClothRefusal.None, session.Advance(new(1d / 120, new[] { live }, live)).Reason);
        var beforeRebase = session.NativeContactEvidence[0];
        Assert.True(beforeRebase.current.y < beforeRebase.previous.y);

        Vector3 shift = new(12, -1, 3);
        Vector3[] shifted = Array.ConvertAll(acrossOldSupport, node => node + shift);
        var rebased = new WearableClothPose(7, shifted, shifted,
            new[] { nextSupport with { Pose = new(nextSupport.Pose.Position + shift, nextSupport.Pose.Orientation) } });
        Assert.Equal(WearableClothRefusal.None, session.Rebase(shift, rebased).Reason);
        Assert.Equal(WearableClothRefusal.None, session.Advance(new(2d / 120, new[] { rebased }, rebased)).Reason);
        var afterRebase = session.NativeContactEvidence[0];
        Assert.InRange(Vector3.Distance(JoltPhysicsWorld.Vector(beforeRebase.current) + shift,
            JoltPhysicsWorld.Vector(afterRebase.previous)), 0, .000002f);
        Assert.True(afterRebase.current.y < afterRebase.previous.y);

        var teleported = pose with { Epoch = 8 };
        Assert.Equal(WearableClothRefusal.None, session.Teleport(teleported).Reason);
        Assert.Equal(session.Surface.Current.ToArray(), session.Surface.Previous.ToArray());
        Assert.Equal(WearableClothRefusal.None, session.Advance(new(3d / 120, new[] { teleported }, teleported)).Reason);
        var afterTeleport = session.NativeContactEvidence[0];
        Assert.Equal(nodes[0], JoltPhysicsWorld.Vector(afterTeleport.previous));
        Assert.True(JoltPhysicsWorld.Vector(afterTeleport.current).Y < nodes[0].Y);
        Assert.True(session.TryRebind(bind, pose with { Epoch = 9 }, out status), status.ToString());
        Assert.All(session.Surface.Current.ToArray().Zip(settled), pair =>
            Assert.InRange(Vector3.Distance(pair.First, pair.Second), 0, .0005f));

        Vector3[] fallback = Array.ConvertAll(nodes, point => point + .012f * Vector3.UnitY);
        var handoff = pose with { Epoch = 9, Fallback = fallback, Skin = fallback };
        Vector3[] conflicted = Array.ConvertAll(nodes, point => point + 2 * Vector3.UnitX);
        ulong beforeHandoff = session.Surface.Generation;
        Assert.Equal(WearableClothRefusal.VisibleSupport,
            session.Advance(new(3d / 120, default, handoff with { Fallback = conflicted, Skin = conflicted }, 0)).Reason);
        Assert.Equal(beforeHandoff, session.Surface.Generation);
        foreach (float weight in new[] { .5f, 0, .5f, 1 })
        {
            Assert.Equal(WearableClothRefusal.None, session.Advance(new(3d / 120, default, handoff, weight)).Reason);
            ReadOnlySpan<Vector3> current = session.Surface.Current.Span;
            for (int i = 0; i < fallback.Length; i++)
                Assert.InRange(Vector3.Distance(current[i], Vector3.Lerp(fallback[i], settled[i], weight)), 0, .0005f);
        }

    }

    [Theory]
    [InlineData(60, false)]
    [InlineData(144, true)]
    public void PresentationRatesShareOneFixedWorldClock(int displayHz, bool batch)
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        using var first = new WearableClothSession(world);
        using var second = new WearableClothSession(world);
        var bind = Panels();
        Vector3[] nodes = bind.Nodes.Select(node => node.Fitted).ToArray();
        var pose1 = new WearableClothPose(1, nodes, nodes, default);
        Vector3[] offset = Array.ConvertAll(nodes, point => point + new Vector3(3, 0, 0));
        var pose2 = new WearableClothPose(1, offset, offset, default);
        Assert.True(first.TryRebind(bind, pose1, out var status), status.ToString());
        if (batch)
            {
            var offsetBind = bind with { Nodes = bind.Nodes.Select((node, i) => node with { Fitted = offset[i] }).ToArray() };
            Assert.True(second.TryRebind(offsetBind, pose2, out status), status.ToString());
        }
        WearableClothPose[] ticks1 = [pose1, pose1];
        WearableClothPose[] ticks2 = [pose2, pose2];
        Span<WearableClothStatus> statuses = stackalloc WearableClothStatus[2];
        int tick = 0;
        for (int i = 1; i <= displayHz; i++)
        {
            int now = i * 120 / displayHz;
            double time = i / (double)displayHz;
            var frame1 = new WearableClothFrame(time, ticks1.AsMemory(0, now - tick), pose1);
            if (batch)
            {
                var frame2 = new WearableClothFrame(time, ticks2.AsMemory(0, now - tick), pose2);
                WearableClothSession.AdvanceBatch([first, second], [frame1, frame2], statuses);
                Assert.Equal(WearableClothRefusal.None, statuses[0].Reason);
                Assert.Equal(WearableClothRefusal.None, statuses[1].Reason);
            }
            else
            {
                Assert.Equal(WearableClothRefusal.None, first.Advance(frame1).Reason);
            }
            tick = now;
        }

        Assert.Equal(120ul, world.CompletedTick);
        Assert.Empty(world.ReadCompletedBodies().ToArray());
        Assert.Equal(nodes, first.Surface.Current.ToArray());
        if (batch)
            Assert.Equal(offset, second.Surface.Current.ToArray());
    }

    private static Vector3 SledTravel(float friction)
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using var session = new WearableClothSession(world);
        const float thickness = .00075f;
        Vector3[] rest = [new(-.06f, thickness, -.06f), new(.06f, thickness, -.06f),
            new(-.06f, thickness, .06f), new(.06f, thickness, .06f)];
        WearableClothTriangle[] faces = [new(0, 2, 3), new(0, 3, 1)];
        var bind = Patch(2, rest, faces, thickness, friction);
        var half = new Vector3(.5f, .05f, .5f);
        var center = new Pose(new(0, -.05f, 0), Quaternion.Identity);
        ulong body = world.InstallClothSupport(new BoxShape(half), center, 1, 1);
        var support = world.ClothSupportAt(body, center);
        var pose = new WearableClothPose(1, rest, rest, new[] { support });
        Assert.True(session.TryRebind(bind, pose, out var status), status.ToString());
        var tick = new WearableClothPose[1];
        for (int i = 1; i <= 60; i++)
        {
            double time = i / 120d;
            var moving = support with { Pose = new(center.Position + .1f * (float)(time * time) * Vector3.UnitX,
                center.Orientation) };
            pose = pose with { Supports = new[] { moving } };
            tick[0] = pose;
            status = session.Advance(new(time, tick, pose));
            Assert.Equal(WearableClothRefusal.None, status.Reason);
        }

        ReadOnlySpan<Vector3> current = session.Surface.Current.Span;
        return (current[0] + current[3] - rest[0] - rest[3]) / 2;
    }

    internal static WearableClothBind CapeBind(ClothFixtureCase fixture)
    {
        var patch = fixture.Patch;
        var nodes = new WearableClothNode[patch.Rest.Length];
        float[] area = new float[nodes.Length];
        foreach (var face in patch.Faces)
        {
            float share = Vector3.Cross(patch.Rest[face.B] - patch.Rest[face.A],
                patch.Rest[face.C] - patch.Rest[face.A]).Length() / 6f;
            area[face.A] += share;
            area[face.B] += share;
            area[face.C] += share;
        }
        var pins = patch.Pins.Select(pin => pin.Node).ToHashSet();
        for (int i = 0; i < nodes.Length; i++)
            nodes[i] = new(patch.Rest[i], patch.Fitted[i], 1 / (area[i] * patch.Density),
                pins.Contains(i) ? 0 : .75f, 0, 0, (ulong)i);
        var detail = fixture.Surface.Material.Select(entry =>
            new WearableClothDetail(entry.Vertex, entry.Triangle, entry.Weights, entry.Offset)).ToArray();
        var (edges, bends) = AuthoredConstraints(patch);
        return new(1, nodes, Array.ConvertAll(patch.Faces, Face), edges, bends, detail,
            Array.ConvertAll(fixture.Surface.Faces, Face), patch.HalfThickness, patch.StaticFriction, patch.KineticFriction,
            patch.Damping, ImmutableArray.CreateRange(fixture.Surface.MaterialTriangles.Select(Material)), patch.AirDrag, patch.Density);
        WearableClothMaterialTriangle Material(ClothMaterialTriangle face)
        {
            Vector3 a = face.A.Read(fixture.Surface.Pattern);
            Vector3 u = face.B.Read(fixture.Surface.Pattern) - a, v = face.C.Read(fixture.Surface.Pattern) - a;
            return new(new(face.A.Lining, face.A.Outer), new(face.B.Lining, face.B.Outer), new(face.C.Lining, face.C.Outer),
                WearableClothMaterialTriangle.Dot(u, u), WearableClothMaterialTriangle.Dot(u, v),
                WearableClothMaterialTriangle.Dot(v, v));
        }

        static WearableClothTriangle Face(ClothTriangle face) => new(face.A, face.B, face.C);
    }

    private static (WearableClothEdge[] Edges, WearableClothBend[] Bends) AuthoredConstraints(ClothPatch patch)
    {
        var areas = new Dictionary<(int A, int B), float>();
        var opposites = new Dictionary<(int, int), int>();
        var bends = new List<WearableClothBend>();
        foreach (var face in patch.Faces)
        {
            float area = .5f * Vector3.Cross(patch.Rest[face.B] - patch.Rest[face.A],
                patch.Rest[face.C] - patch.Rest[face.A]).Length();
            Edge(face.A, face.B, face.C, area);
            Edge(face.B, face.C, face.A, area);
            Edge(face.C, face.A, face.B, area);
        }
        var edges = areas.Select(pair => Spring(pair.Key.A, pair.Key.B, pair.Value)).ToArray();
        return (edges, bends.ToArray());

        WearableClothEdge Spring(int a, int b, float area)
        {
            Vector2 uv = patch.MaterialCoordinates[b] - patch.MaterialCoordinates[a];
            float rest = Vector3.Distance(patch.Rest[a], patch.Rest[b]);
            bool shear = uv.X != 0 && uv.Y != 0;
            float scale = shear ? MathF.Abs(uv.X * uv.Y) / rest : rest;
            float modulus = shear ? patch.ShearStiffness : uv.X == 0 ? patch.WarpStiffness : patch.WeftStiffness;
            return new(a, b, rest, scale * scale / (area * modulus));
        }

        void Edge(int a, int b, int other, float area)
        {
            var key = Ordered(a, b);
            float previousArea = areas.GetValueOrDefault(key);
            areas[key] = previousArea + area;
            if (opposites.TryAdd(key, other))
                return;

            int first = opposites[key];
            Vector3 axis = patch.Rest[b] - patch.Rest[a];
            Vector3 up = Vector3.Cross(axis, patch.Rest[other] - patch.Rest[a]);
            Vector3 down = Vector3.Cross(patch.Rest[first] - patch.Rest[a], axis);
            Vector3 n1 = Vector3.Normalize(up), n2 = Vector3.Normalize(down);
            float angle = MathF.Atan2(Vector3.Dot(Vector3.Cross(n2, n1), Vector3.Normalize(axis)), Vector3.Dot(n2, n1));
            float dual = 3 * axis.LengthSquared() / (up.Length() + down.Length());
            bends.Add(new(a, b, other, first, angle, 1 / (patch.BendModulus * dual)));

            Vector2 uv = patch.MaterialCoordinates[b] - patch.MaterialCoordinates[a];
            if (uv.X == 0 || uv.Y == 0)
                return;
            float halfArea = .5f * (previousArea + area);
            areas[key] = halfArea;
            areas.TryAdd(Ordered(other, first), halfArea);
        }

        static (int, int) Ordered(int a, int b) => a < b ? (a, b) : (b, a);
    }

    private static WearableClothBind Panels() => Patch(1,
        [new(-.2f, -.2f, 0), new(.2f, -.2f, 0), new(0, .2f, 0),
         new(-.2f, -.2f, 1), new(.2f, -.2f, 1), new(0, .2f, 1)],
        [new(0, 1, 2), new(3, 4, 5)], .00075f, 0);

    private static WearableClothBind Patch(ulong id, Vector3[] rest, WearableClothTriangle[] faces,
        float thickness, float friction) => new(id, rest.Select((point, index) =>
            new WearableClothNode(point, point, 1, 2, 0, 0, (ulong)index)).ToArray(),
        faces, [], [], [], faces, thickness, friction, friction == 0 ? 0 : .3f, 0);

    internal static Pose RigidPose(ClothCapsule capsule)
    {
        Vector3 axis = Vector3.Normalize(capsule.B - capsule.A);
        float dot = Vector3.Dot(Vector3.UnitY, axis);
        Quaternion rotation = dot <= -.999999f ? Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI) :
            Quaternion.Normalize(new(Vector3.Cross(Vector3.UnitY, axis), 1 + dot));
        return new((capsule.A + capsule.B) / 2, rotation);
    }
}
