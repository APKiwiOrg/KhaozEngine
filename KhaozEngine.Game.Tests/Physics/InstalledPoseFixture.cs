using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

namespace KhaozEngine.Tests.Physics;

internal static partial class InstalledPoseSourceChecks
{
    internal static void Coefficients(Quaternion rotation, M actual) =>
        Assert.Equal(Represented(rotation), actual);

    internal static void PointOperations(Quaternion rotation, Vector3 translation, Vector3 local, V actual) =>
        Assert.Equal(RoundedPoint(Represented(rotation), V.From(translation), V.From(local)), actual);

    internal static Pose Composition(Pose child, Pose root, Pose actual)
    {
        Pose expected = Composed(child, root);
        Assert.Equal(expected.Position, actual.Position);
        Assert.Equal(expected.Orientation, actual.Orientation);
        return expected;
    }
}

internal sealed partial class InstalledPoseScene : IDisposable
{
    internal IPhysicsWorld World { get; }
    internal IPhysicsWorldQueryView View { get; private set; } = null!;
    internal IPhysicsCapsuleFeatures Features { get; private set; } = null!;
    internal IPhysicsQueryLease Lease { get; private set; } = null!;
    internal StaticHandle Target { get; private set; }
    internal Pose? InstalledHullLocalPose { get; private set; }
    internal Pose? InstalledHullPose { get; private set; }

    internal InstalledPoseScene(IPhysicsWorld world, PhysicsShape shape, Pose targetPose)
        : this(world, shape, targetPose, null) { }

    InstalledPoseScene(IPhysicsWorld world, PhysicsShape shape, Pose targetPose,
        Action<InstalledPoseScene, PhysicsShape, Pose>? validateInstallation)
    {
        World = world;
        try
        {
            PhysicsShape frozen = Freeze(shape);
            StaticHandle floor = World.AddStatic(new BoxShape(new Vector3(8, 0.5f, 8)), Pose.At(new Vector3(0, -16, 0)));
            Target = World.AddStatic(shape, targetPose);
            View = World.CreateQueryViewExcludingStatics([floor]);
            Features = Assert.IsAssignableFrom<IPhysicsCapsuleFeatures>(View);
            Lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(View).AcquireQueryReadLease();
            Lease.AssertCurrent();
            Assert.Same(World, View.SourceWorld);
            Assert.Same(World, Lease.SourceWorld);
            Assert.Equal(Vector3.Zero, Lease.Origin);
            Assert.Equal(World.Origin, Lease.Origin);
            validateInstallation?.Invoke(this, frozen, targetPose);
            // A receiver/selection control uses no ray witness as expected feature geometry.
            Assert.True(World.Raycast(new Vector3(0, -14, 0), -Vector3.UnitY, 3, out RayHit hit, QueryFilter.StaticsOnly));
            Assert.Equal(floor, hit.Body);
            Assert.False(View.Raycast(new Vector3(0, -14, 0), -Vector3.UnitY, 3, out _, QueryFilter.StaticsOnly));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    static PhysicsShape Freeze(PhysicsShape source) => source switch
    {
        BoxShape box => new BoxShape(box.HalfExtents),
        ConvexHullShape hull => new ConvexHullShape((Vector3[])hull.Points.Clone()),
        TriangleMeshShape mesh => new TriangleMeshShape((Vector3[])mesh.Vertices.Clone(), (int[])mesh.Indices.Clone()),
        CompoundShape compound => new CompoundShape(Array.ConvertAll(compound.Children,
            child => new CompoundChild(Freeze(child.Shape), child.Local))),
        _ => throw new ArgumentException("This bounded fixture requires box, hull, mesh or box-compound data.", nameof(source)),
    };

    internal void CheckTargetRay(Vector3 origin, Vector3 direction)
    {
        Lease.AssertCurrent();
        Assert.True(View.Raycast(origin, Vector3.Normalize(direction), 2, out RayHit hit, QueryFilter.StaticsOnly));
        Assert.Equal(Target, hit.Body);
        Lease.AssertCurrent();
    }

    internal CapsuleFeatureResult Query(Vector3 proposal, CapsuleIncidentFace[] faces)
    {
        CapsuleIncidentFace[] before = (CapsuleIncidentFace[])faces.Clone();
        try
        {
            return Features.QueryCapsuleFeature(Lease, Target, new CapsuleShape(0.25f, 0), Pose.At(proposal),
                0.001f, faces, QueryFilter.StaticsOnly);
        }
        catch
        {
            Assert.Equal(before, faces);
            throw;
        }
    }

    internal void AssertComplete(Vector3 proposal, params Face[] expected)
    {
        foreach (Face face in expected) AssertContactBand(face);
        CapsuleIncidentFace[] faces = Sentinels(), before = (CapsuleIncidentFace[])faces.Clone();
        CapsuleFeatureResult result = Query(proposal, faces);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        Assert.Same(View, result.QueryWorld);
        Assert.Same(World, result.SourceWorld);
        Assert.Same(Lease, result.Lease);
        Assert.Equal(Lease.Origin, result.Origin);
        Assert.Equal(Lease.GeometryGeneration, result.GeometryGeneration);
        Assert.Equal(Target, result.Target);
        Assert.Equal(0, result.LeafId);
        Assert.True(result.FeatureId >= 0);
        Assert.Equal(CapsuleFeatureKind.FaceInterior, result.Kind);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.RequiredCapacity);
        Assert.True(faces[0].FaceId >= 0);
        Assert.Equal(CapsuleFeatureKind.FaceInterior, faces[0].Incidence);
        AssertPublication(result, faces[0], expected);
        for (int i = result.Written; i < faces.Length; i++) Assert.Equal(before[i], faces[i]);
        Features.AssertFeatureCurrent(result, Lease);
        Lease.AssertCurrent();
    }

    internal void AssertRefused(Vector3 proposal, CapsuleFeatureStatus status)
    {
        CapsuleIncidentFace[] faces = Sentinels(), before = (CapsuleIncidentFace[])faces.Clone();
        CapsuleFeatureResult result = Query(proposal, faces);
        Assert.Equal(status, result.Status);
        Assert.Equal(before, faces);
        Assert.Equal(0, result.Written);
        Assert.Equal(0, result.RequiredCapacity);
        Assert.Null(result.QueryWorld);
        Assert.Null(result.SourceWorld);
        Assert.Null(result.Lease);
        Assert.Equal(Vector3.Zero, result.Origin);
        Assert.Equal(0L, result.GeometryGeneration);
        Assert.Equal(default(StaticHandle), result.Target);
        Assert.Equal(0, result.LeafId);
        Assert.Equal(0, result.FeatureId);
        Assert.Equal(CapsuleFeatureKind.None, result.Kind);
        Assert.Equal(Vector3.Zero, result.AxisPoint);
        Assert.Equal(Vector3.Zero, result.GeometryPoint);
        Assert.Equal(Vector3.Zero, result.SeparationNormal);
        Assert.Equal(0d, result.SeparationLower);
        Assert.Equal(0d, result.SeparationUpper);
        Assert.Equal(0f, result.PositionErrorMetres);
        Assert.Equal(0f, result.NormalError);
        Lease.AssertCurrent();
    }

    static CapsuleIncidentFace[] Sentinels() =>
    [
        new(700, new Vector3(7, -11, 13), 0.125f, CapsuleFeatureKind.Vertex),
        new(701, new Vector3(7, -11, 13), 0.125f, CapsuleFeatureKind.Vertex),
        new(702, new Vector3(7, -11, 13), 0.125f, CapsuleFeatureKind.Vertex),
        new(703, new Vector3(7, -11, 13), 0.125f, CapsuleFeatureKind.Vertex),
    ];

    public void Dispose()
    {
        try { Lease?.Dispose(); }
        finally
        {
            try { View?.Dispose(); }
            finally { World.Dispose(); }
        }
    }
}
