using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Locomotion.Contacts;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Locomotion.Contacts;
using Xunit;
using R = KhaozEngine.Tests.Physics.InstalledPoseOracle.R;
using V = KhaozEngine.Tests.Physics.InstalledPoseOracle.V;
using Bounds = KhaozEngine.Tests.Physics.SupportFootprintExactOracle.Bounds;
using Point = KhaozEngine.Tests.Physics.SupportFootprintExactOracle.Point;
using StaticHandle = KhaozEngine.Physics.StaticHandle;

namespace KhaozEngine.Tests.Physics;

/// <summary>Closed-form proof strata over exact installed sources. Root bounds use the independent integer
/// square root owner. Production capture, extrema, intervals and source predicates are never called.</summary>
internal static partial class SupportFootprintCurvedProofOracle
{
    internal readonly record struct Reading(Point Witness, Point Normal, Bounds Contribution, Bounds PerPoint,
        SupportStatus Status, bool? HasAxis);
    internal readonly record struct InstalledPart(OracleTangent Tangent, Point Centre, Point Axis, R Radius, R Half);
    internal readonly record struct Boundary(Point Witness, Point Normal, Bounds Contribution, Bounds Derivative,
        Bounds AxialCoordinate);

    static Bounds Exact(double value) => R.From(value);
    static Bounds Min(Bounds a, Bounds b) => new(a.Lower < b.Lower ? a.Lower : b.Lower,
        a.Upper < b.Upper ? a.Upper : b.Upper);
    static Bounds Root(Bounds value) => new(Bounds.Root(value.Lower).Lower, Bounds.Root(value.Upper).Upper);
    static Point Add(Point a, Point b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    static Point Scale(Point a, Bounds b) => new(a.X * b, a.Y * b, a.Z * b);
    static Point Up => Point.Exact(V.UnitY);
    static Bounds Tangent(Point p, Point n, R x, R z) => p.Y +
        (n.X * (p.X - (Bounds)x) + n.Z * (p.Z - (Bounds)z)) / n.Y;

    internal static Reading Sphere(R centreY, R radius, R axisX, R discRadius, R cosineSquared)
    {
        R nearest = axisX > discRadius ? axisX - discRadius : R.Zero;
        Bounds y = Bounds.Root(radius.Square() - nearest.Square());
        var point = new Point(nearest, (Bounds)centreY + y, R.Zero);
        var normal = new Point(nearest / radius, y / (Bounds)radius, R.Zero);
        Bounds contribution = Min(point.Y, Tangent(point, normal, axisX, R.Zero));
        return new(point, normal, contribution, contribution,
            radius.Square() - nearest.Square() >= radius.Square() * cosineSquared
                ? SupportStatus.Walkable : SupportStatus.Steep, axisX <= radius);
    }

    internal static R AnisotropicContribution(R x, R z)
    {
        R height = -(x - R.One).Square() - new R(100, 1) * z.Square();
        R tangent = x.Square() + new R(100, 1) * z.Square() - R.One;
        return height < tangent ? height : tangent;
    }

    internal static Bounds AnisotropicSupremum() =>
        (Bounds.Root(new R(1585, 1)) - (Bounds)R.One) / (Bounds)new R(198, 1) - (Bounds)R.One;

    internal static Boundary WalkableBoundary(InstalledPart part, in SupportFootprintRequest request)
    {
        Point axis = part.Axis;
        Bounds k = axis.Y, u = Root(axis.X * axis.X + axis.Z * axis.Z);
        var e = new Point(axis.X / u, R.Zero, axis.Z / u);
        var f = new Point(-e.Z, R.Zero, e.X);
        var w = new Point(-k * e.X, u, -k * e.Z);
        Bounds dx = part.Centre.X - Exact(request.Axis.X), dz = part.Centre.Z - Exact(request.Axis.Y);
        Bounds p = dx * e.X + dz * e.Z, q = dx * f.X + dz * f.Z;
        Bounds v = Exact(request.CosMaxSlope) / u;
        Bounds z = -Root((Bounds)R.One - v * v);
        Bounds lateral = q + (Bounds)part.Radius * z;
        Bounds extent = Root(Exact(request.Radius) * Exact(request.Radius) - lateral * lateral);
        Bounds t = ((Bounds)part.Radius * k * v - p + extent) / u;
        Point normal = Add(Scale(w, v), Scale(f, z));
        normal = normal with { Y = Exact(request.CosMaxSlope) };
        Point witness = Add(Add(part.Centre, Scale(axis, t)), Scale(normal, part.Radius));
        Bounds contribution = Min(witness.Y, Tangent(witness, normal, R.From(request.Axis.X), R.From(request.Axis.Y)));
        Bounds derivative = -((Bounds)part.Radius * z / v + k * (Bounds)part.Radius * lateral / extent) / u;
        return new(witness, normal, contribution, derivative, t);
    }

    internal static Point CapPoint(InstalledPart part, R x, R z)
    {
        Point normal = Scale(part.Axis, new R(part.Tangent.Surface == OracleSurface.CylinderTop ? 1 : -1, 1));
        Point centre = Add(part.Centre, Scale(normal, part.Half));
        return new(x, Tangent(centre, normal, x, z), z);
    }

    internal static (double Lower, double Upper)? CapReading(OracleTangent part, in SupportFootprintRequest request)
    {
        if (part.ExactAxis is not { } source) return null;
        Point normal = Scale(source, new R(part.Surface == OracleSurface.CylinderTop ? 1 : -1, 1));
        if (normal.Y.Lower <= R.Zero) return null;
        Point centre = Add(Point.Exact(new(R.From(part.Centre.X), R.From(part.Centre.Y), R.From(part.Centre.Z))),
            Scale(normal, R.From(part.HalfLength)));
        Bounds plane = Tangent(centre, normal, R.From(request.Axis.X), R.From(request.Axis.Y));
        Bounds radius = Exact(part.Radius), disc = Exact(request.Radius);
        Bounds ax = Exact(request.Axis.X), az = Exact(request.Axis.Y);
        Bounds horizontal = Root(normal.X * normal.X + normal.Z * normal.Z);
        if (horizontal.Upper == R.Zero) return Publish(plane);
        Point crest = Add(centre, Scale(Add(Up, Scale(normal, -normal.Y)), radius / horizontal));
        Bounds DiscSquare(Point p) => (p.X - ax) * (p.X - ax) + (p.Z - az) * (p.Z - az);
        if (DiscSquare(crest).Upper <= (disc * disc).Lower) return Publish(Min(plane, crest.Y));
        bool InCap(Point p)
        {
            Bounds dx = p.X - centre.X, dy = p.Y - centre.Y, dz = p.Z - centre.Z;
            return (dx * dx + dy * dy + dz * dz).Upper <= (radius * radius).Lower;
        }
        var axisPoint = new Point(Exact(request.Axis.X), plane, Exact(request.Axis.Y));
        if (InCap(axisPoint)) return Publish(plane);
        // A certified feasible point above the axis plane attains the cap's constant tangent upper bound.
        Bounds x = (centre.X + Exact(request.Axis.X)) / (Bounds)new R(2, 1);
        Bounds z = (centre.Z + Exact(request.Axis.Y)) / (Bounds)new R(2, 1);
        Bounds y = centre.Y + (normal.X * (centre.X - x) + normal.Z * (centre.Z - z)) / normal.Y;
        var middle = new Point(x, y, z);
        return InCap(middle) && DiscSquare(middle).Upper <= (disc * disc).Lower && y.Lower >= plane.Upper
            ? Publish(plane) : null;
    }

    internal static double RoundSampleLower(OracleTangent part, double x, double z,
        in SupportFootprintRequest request)
    {
        double lower = double.NegativeInfinity;
        Point axis = part.ExactAxis ?? Point.Exact(new(R.From(part.Axis.X), R.From(part.Axis.Y), R.From(part.Axis.Z)));
        Point centre = Point.Exact(new(R.From(part.Centre.X), R.From(part.Centre.Y), R.From(part.Centre.Z)));
        R radius = R.From(part.Radius);
        foreach (double end in part.HalfLength == 0 ? new[] { 0.0 } : new[] { -part.HalfLength, part.HalfLength })
        {
            Point c = Add(centre, Scale(axis, R.From(end)));
            Bounds dx = Exact(x) - c.X, dz = Exact(z) - c.Z;
            Bounds square = (Bounds)radius.Square() - dx * dx - dz * dz;
            if (square.Lower <= R.Zero) continue;
            Bounds dy = Root(square);
            var normal = new Point(dx / (Bounds)radius, dy / (Bounds)radius, dz / (Bounds)radius);
            Bounds along = normal.X * axis.X + normal.Y * axis.Y + normal.Z * axis.Z;
            if (part.HalfLength != 0 && (end > 0 ? along.Lower < R.Zero : along.Upper > R.Zero)) continue;
            var point = new Point(Exact(x), c.Y + dy, Exact(z));
            Bounds contribution = Min(point.Y, Tangent(point, normal, R.From(request.Axis.X), R.From(request.Axis.Y)));
            lower = Math.Max(lower, Publish(contribution).Lower);
        }
        return lower;
    }

    internal static IReadOnlyList<InstalledPart> CapturedParts(IPhysicsWorld world, StaticHandle owner,
        PhysicsShape shape, Pose pose, int leaf = 0)
    {
        var roster = JoltCurvedInstallationOracle.Flatten(shape);
        var placed = JoltCurvedInstallationOracle.Place(roster, pose);
        Pose representedPose = placed[leaf];
        var definition = roster[leaf];
        Pose authoredPose = InstalledPoseOracle.Composed(definition.Pose, pose);
        shape = definition.Shape;
        var authoredBasis = InstalledPoseOracle.JoltRepresented(authoredPose.Orientation);
        Pose centre = SupportFootprintSourceFixture.PrimitiveCentre(shape, authoredPose, authoredBasis);
        var authored = Parts(owner, shape, centre, authoredBasis.Y, leaf);
        var represented = Parts(owner, shape, representedPose,
            InstalledPoseOracle.JoltRepresented(representedPose.Orientation).Y, leaf);
        var kind = shape switch
        {
            SphereShape => PhysicsEvidenceKind.Sphere,
            CapsuleShape => PhysicsEvidenceKind.Capsule,
            CylinderShape => PhysicsEvidenceKind.Cylinder,
            _ => throw new ArgumentException("A curved fixture leaf is required.", nameof(shape)),
        };
        var captured = new List<PhysicsEvidenceFace>();
        using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(world).AcquireQueryReadLease();
        var evidence = Assert.IsAssignableFrom<IPhysicsStaticEvidence>(world);
        Assert.Equal(PhysicsEvidenceStatus.Complete,
            evidence.CaptureStaticEvidence(lease, new(-16), new(16), 32, Visit));
        var face = Assert.Single(captured);
        Assert.Equal(owner, face.Static);
        Assert.Equal(leaf, face.Leaf);
        Assert.Equal(kind, face.Kind);
        Assert.Equal(representedPose.Position, face.Pose.Position);
        Assert.Equal(InstalledPoseOracle.JoltRepresented(representedPose.Orientation),
            InstalledPoseOracle.JoltRepresented(face.Pose.Orientation));
        Assert.NotEmpty(represented);
        for (int i = 0; i < represented.Count; i++)
        {
            Assert.Equal(represented[i].Radius, R.From(face.Radius));
            Assert.Equal(represented[i].Half, R.From(face.HalfLength));
            Assert.Single(AuthoredGeometryMatch.Tangents(represented[i].Tangent, [authored[i].Tangent]));
        }
        lease.AssertCurrent();
        return represented;

        bool Visit(in PhysicsEvidenceFace value, ReadOnlySpan<PhysicsEvidencePoint> vertices)
        {
            if (value.Static == owner && value.Leaf == leaf)
            {
                Assert.True(vertices.IsEmpty);
                captured.Add(value);
            }
            return true;
        }
    }

    internal static IReadOnlyList<InstalledPart> RepresentedJoltParts(
        IReadOnlyList<JoltCurvedInstallationOracle.Leaf> roster, Pose pose, StaticHandle owner)
    {
        Pose[] placed = JoltCurvedInstallationOracle.Place(roster, pose);
        var parts = new List<InstalledPart>();
        for (int leaf = 0; leaf < roster.Count; leaf++)
        {
            var geometry = roster[leaf].Shape;
            if (!JoltCurvedInstallationOracle.IsCurved(geometry)) continue;
            Pose centre = placed[leaf];
            var basis = InstalledPoseOracle.JoltRepresented(centre.Orientation);
            parts.AddRange(Parts(owner, geometry, centre, basis.Y, leaf));
        }
        return parts;
    }

    internal static IReadOnlyList<InstalledPart> AuthoredParts(PhysicsShape shape, Pose pose, StaticHandle owner)
    {
        if (shape is CompoundShape compound)
        {
            var parts = new List<InstalledPart>();
            for (int leaf = 0; leaf < compound.Children.Length; leaf++)
            {
                var child = compound.Children[leaf];
                if (child.Shape is CompoundShape)
                    throw new NotSupportedException("The curved fixture expects flattened children.");
                Pose local = SupportFootprintSourceFixture.PrimitiveCentre(child.Shape, child.Local,
                    InstalledPoseOracle.Represented(child.Local.Orientation));
                Pose composed = InstalledPoseOracle.Composed(local, pose);
                parts.AddRange(Parts(owner, child.Shape, composed, InstalledPoseOracle.Represented(composed.Orientation).Y, leaf));
            }
            return parts;
        }
        if (shape is CylinderShape cylinder)
            pose = InstalledPoseOracle.Composed(Pose.At(new(0, cylinder.Length * 0.5f, 0)), pose);
        return Parts(owner, shape, pose, InstalledPoseOracle.Represented(pose.Orientation).Y);
    }

    internal static IReadOnlyList<InstalledPart> Parts(StaticHandle owner, PhysicsShape shape, Pose centeredPose,
        V axisColumn, int leaf = 0)
    {
        Point centre = Point.Exact(V.From(centeredPose.Position));
        Bounds length = Bounds.Root(axisColumn.LengthSquared);
        var axis = new Point((Bounds)axisColumn.X / length, (Bounds)axisColumn.Y / length, (Bounds)axisColumn.Z / length);
        int id = leaf * SupportNeighborhoodOracle.TangentLeafStride;
        return shape switch
        {
            SphereShape sphere => [Part(OracleSurface.Round, sphere.Radius, 0, 0)],
            CapsuleShape capsule => [Part(OracleSurface.Round, capsule.Radius, capsule.Length / 2, 0)],
            CylinderShape cylinder =>
            [
                Part(OracleSurface.CylinderSide, cylinder.Radius, cylinder.Length / 2, 0),
                Part(OracleSurface.CylinderTop, cylinder.Radius, cylinder.Length / 2, 1),
                Part(OracleSurface.CylinderBottom, cylinder.Radius, cylinder.Length / 2, 2),
            ],
            _ => [],
        };

        InstalledPart Part(OracleSurface surface, float radius, float half, int offset) => new(
            new OracleTangent(owner, id + offset, surface, centre.Middle, axis.Middle, radius, half)
            { ExactAxis = axis }, centre, axis, R.From(radius), R.From(half));
    }

    // The row admits the whole crest. A global height bound independently certifies the per-point supremum
    // when its tangent is no lower. On a cap every tangent is its one constant plane at the query axis.
    internal static Reading Crest(InstalledPart part, in SupportFootprintRequest request)
    {
        Point axis = part.Axis.Y.Upper < R.Zero ? Scale(part.Axis, -R.One) : part.Axis;
        bool cap = part.Tangent.Surface is OracleSurface.CylinderTop or OracleSurface.CylinderBottom;
        if (cap) axis = Scale(part.Axis, new R(part.Tangent.Surface == OracleSurface.CylinderTop ? 1 : -1, 1));
        Point end = Add(part.Centre, Scale(axis, part.Half));
        Point normal;
        if (part.Tangent.Surface == OracleSurface.Round) normal = Up;
        else
        {
            Bounds horizontal = Root(axis.X * axis.X + axis.Z * axis.Z);
            Point radial = Add(Up, Scale(axis, -axis.Y));
            normal = horizontal.Upper == R.Zero ? Point.Exact(V.Zero) : Scale(radial, (Bounds)R.One / horizontal);
        }
        Point witness = Add(end, Scale(normal, part.Radius));
        if (cap) normal = axis;
        Bounds plane = Tangent(witness, normal, R.From(request.Axis.X), R.From(request.Axis.Y));
        Bounds contribution = Min(witness.Y, plane);
        if (!cap && plane.Lower < witness.Y.Upper && part.Tangent.Surface != OracleSurface.Round)
            throw new InvalidOperationException("The crest row must certify its global height as the alternate reading.");
        return new(witness, normal, contribution, cap ? Min(witness.Y, plane) : witness.Y,
            normal.Y.Lower >= R.From(request.CosMaxSlope) ? SupportStatus.Walkable : SupportStatus.Steep,
            null);
    }

    internal static (double Lower, double Upper) Publish(Bounds bounds)
    {
        double lower = Approximate(bounds.Lower);
        double upper = Approximate(bounds.Upper);
        while (R.From(lower) > bounds.Lower) lower = Math.BitDecrement(lower);
        while (R.From(upper) < bounds.Upper) upper = Math.BitIncrement(upper);
        return (lower, upper);
    }

    // Nested rational root bounds can have huge numerator and denominator while their ratio stays small.
    // Scale each integer before conversion, then certify the publication direction against the exact ratio.
    static double Approximate(R value)
    {
        BigInteger numerator = BigInteger.Abs(value.Numerator);
        int numeratorShift = Math.Max(0, checked((int)numerator.GetBitLength()) - 64);
        int denominatorShift = Math.Max(0, checked((int)value.Denominator.GetBitLength()) - 64);
        double ratio = (double)(numerator >> numeratorShift) / (double)(value.Denominator >> denominatorShift);
        return value.Numerator.Sign * Math.ScaleB(ratio, numeratorShift - denominatorShift);
    }
}
