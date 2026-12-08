using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using Xunit;

namespace KhaozEngine.Tests.Physics;

internal sealed class SupportFootprintProofReuseFixture : IDisposable
{
    readonly SupportQueryDiagnostics.ThreadState _prior =
        SupportQueryDiagnostics.Exchange(SupportQueryDiagnostics.ThreadState.Fresh(true));

    internal IPhysicsWorld Physics { get; }
    internal BepuPhysicsWorld World => (BepuPhysicsWorld)Physics;
    internal SupportFootprintReuseDomain Domain { get; } = new(new object(), new object());
    internal SupportFootprintRequest Request { get; } = SupportFootprintTests.Request();
    internal SupportFootprintMember[] Members { get; } = new SupportFootprintMember[256];
    internal ulong[] Joins { get; } = new ulong[1024];

    internal SupportFootprintProofReuseFixture(bool empty = false)
        : this(new BepuPhysicsWorld(Vector3.Zero), empty)
    {
    }

    internal SupportFootprintProofReuseFixture(IPhysicsWorld world, bool empty = false)
    {
        Physics = world;
        if (!empty) Physics.AddStatic(new BoxShape(new(1, 0.1f, 1)), Pose.At(new(0, -0.1f, 0)));
    }

    internal IPhysicsSupportFootprintReuseSession Open(IPhysicsQueryLease lease, IPhysicsWorld? receiver = null)
    {
        Xunit.Assert.True(((IPhysicsSupportFootprintReuseSource)(receiver ?? Physics)).TryOpenSupportFootprintReuse(lease, out var session));
        Xunit.Assert.NotNull(session);
        session.ResetSource(Domain);
        return session;
    }

    internal SupportFootprintResult Query(IPhysicsQueryLease lease) =>
        ((IPhysicsSupportFootprint)Physics).QuerySupportFootprint(lease, Request, Members, Joins);

    internal static IPhysicsSupportFootprintReuseSession Open(IPhysicsWorld world, IPhysicsQueryLease lease)
    {
        Assert.True(((IPhysicsSupportFootprintReuseSource)world).TryOpenSupportFootprintReuse(lease, out var session));
        Assert.NotNull(session);
        session.ResetSource(new(new object(), new object()));
        return session;
    }

    internal static SupportFootprintScene Geometry(string scenario, out SupportFootprintRequest request)
    {
        request = SupportFootprintTests.Request();
        if (scenario == "mesh-edge-joins") return SupportFootprintScenes.Grid(2, candidate: false);
        if (scenario == "coincident-statics") return SupportFootprintScenes.Cluster(3, false, FootprintPartition.Boxes, candidate: false);
        if (scenario == "coincident-children") return SupportFootprintScenes.Cluster(3, false, FootprintPartition.Compound, candidate: false);
        var scene = new SupportFootprintScene(candidate: false);
        switch (scenario)
        {
            case "tilted-cylinder":
                scene.Install(new CylinderShape(0.3f, 2), new(new(0, -0.25f, 0),
                    Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 6)));
                request = SupportFootprintTests.Request(z: 0.1f, lower: -2, upper: 2, cosine: 0.4f);
                break;
            case "capsule-crown":
                scene.Install(new CapsuleShape(0.25f, 0.5f), Pose.At(new(0, -0.5f, 0)));
                break;
            case "tiny-face":
                scene.Install(new TriangleMeshShape([new(-0.001f, 0, -0.001f), new(0.001f, 0, -0.001f),
                    new(0, 0, 0.001f)], [0, 1, 2]), Pose.Identity);
                break;
            case "compound-hulls":
                Vector3[] corners = new Vector3[8];
                for (int i = 0; i < corners.Length; i++)
                    corners[i] = new((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1);
                var hull = new ConvexHullShape(corners);
                scene.Install(new CompoundShape([new(hull, Pose.At(new(-1, -1, 0))),
                    new(hull, Pose.At(new(1, -1, 0)))]), Pose.Identity);
                break;
            case "certified-hull":
                scene.Install(CertifiedHullSweepTests.Tetrahedron(), Pose.Identity);
                request = SupportFootprintTests.Request(x: 0.25f, z: 0.25f, cosine: 0.4f, lower: -1, upper: 2);
                break;
            case "independent-roof":
                scene.Install(new BoxShape(new(2, 1, 2)), Pose.At(new(0, -1, 0)));
                scene.Install(new TriangleMeshShape([new(-1, 0.25f, -1), new(1, 0.25f, -1),
                    new(0, 0.25f, 1)], [0, 1, 2]), Pose.Identity);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(scenario));
        }
        return scene;
    }

    internal long[] Bits(in SupportFootprintResult result) => Bits(result, Members, Joins);

    internal static byte[] SerializePayloadBits(in SupportFootprintResult result,
        ReadOnlySpan<SupportFootprintMember> members, ReadOnlySpan<ulong> joins)
    {
        long[] bits = Bits(result, members, joins);
        byte[] payload = new byte[bits.Length * sizeof(long)];
        for (int i = 0; i < bits.Length; i++) BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(i * sizeof(long)), bits[i]);
        return payload;
    }

    internal void FillSentinels()
    {
        for (int i = 0; i < Members.Length; i++) Members[i] = new(default, default, int.MinValue + i,
            new(i, -0.0f, -i), 0, default, 0, 0, false, 0, 0, byte.MaxValue, 0, default, default);
        for (int i = 0; i < Joins.Length; i++) Joins[i] = 73UL + (ulong)i;
    }

    // Enumerate named fields, including both inline witness slots, rather than managed struct padding.
    internal static long[] Bits(in SupportFootprintResult result, ReadOnlySpan<SupportFootprintMember> members,
        ReadOnlySpan<ulong> joins)
    {
        var bits = new List<long> { (int)result.Status, result.Members, result.Witnesses,
            result.RequiredElements, result.JoinWordsPerRow };
        Verdict(result.AxisVerdict);
        Verdict(result.FootVerdict);
        foreach (SupportFootprintMember member in members[..result.Members])
        {
            bits.Add(member.Static.Value); bits.Add((int)member.Kind); bits.Add(member.ElementId);
            Vector(member.PlanePoint); Float(member.PlanePointErrorMetres);
            Vector(member.Normal); Float(member.NormalError); Double(member.UpwardLower);
            bits.Add(member.HasDiscMaximum ? 1 : 0); Double(member.DiscHeightLower); Double(member.DiscHeightUpper);
            bits.Add(member.ProposalMask); bits.Add(member.WitnessCount);
            Witness(member.First); Witness(member.Second);
        }
        foreach (ulong word in joins[..(result.Members * result.JoinWordsPerRow)]) bits.Add(unchecked((long)word));
        return [.. bits];

        void Float(float value) => bits.Add(BitConverter.SingleToInt32Bits(value));
        void Double(double value) => bits.Add(BitConverter.DoubleToInt64Bits(value));
        void Vector(Vector3 value) { Float(value.X); Float(value.Y); Float(value.Z); }
        void Verdict(SupportProposalVerdict value)
        { bits.Add((int)value.Status); Double(value.LowestLower); Double(value.LowestUpper); }
        void Witness(SupportFootprintWitness value)
        {
            bits.Add((int)value.Role); Vector(value.Position); Float(value.PositionErrorMetres);
            Vector(value.Normal); Float(value.NormalError); Double(value.UpwardLower);
        }
    }

    public void Dispose()
    {
        Physics.Dispose();
        SupportQueryDiagnostics.Exchange(_prior);
    }
}
