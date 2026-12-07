using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;

namespace KhaozEngine.Tests.Physics;

internal static class JoltCurvedInstallationOracle
{
    internal readonly record struct Leaf(PhysicsShape Shape, Pose Pose);

    internal static IReadOnlyList<Leaf> Flatten(PhysicsShape shape)
    {
        var leaves = new List<Leaf>();
        Visit(shape, Pose.Identity);
        return leaves;

        void Visit(PhysicsShape child, Pose local)
        {
            if (child is CompoundShape compound)
            {
                foreach (var part in compound.Children)
                    Visit(part.Shape, InstalledPoseOracle.Composed(part.Local, local));
            }
            else leaves.Add(new(child, local));
        }
    }

    internal static bool IsCurved(PhysicsShape shape) => shape is SphereShape or CapsuleShape or CylinderShape;

    internal static Pose[] Place(IReadOnlyList<Leaf> leaves, Pose authored)
    {
        var poses = new Pose[leaves.Count];
        Quaternion body = Normalize(authored.Orientation);
        Vector3 centreOfMass = Vector3.Zero;
        float totalMass = 0;
        for (int i = 0; i < poses.Length; i++)
        {
            var (shape, local) = leaves[i];
            Quaternion rotation = Normalize(local.Orientation);
            Vector3 position = local.Position;
            if (shape is CylinderShape cylinder)
                position += Rotate(rotation, new(0, cylinder.Length * 0.5f, 0));
            if (poses.Length == 1) centreOfMass = position;
            else
            {
                float mass;
                if (shape is ConvexHullShape hull)
                {
                    var properties = AuthoredHullMassProperties.Measure(hull);
                    position += Rotate(rotation, properties.Centre);
                    mass = Density * properties.Volume;
                }
                else mass = PrimitiveMass(shape);
                centreOfMass += position * mass;
                totalMass += mass;
            }
            poses[i] = new(position, rotation);
        }

        if (poses.Length > 1) centreOfMass = Divide(centreOfMass, totalMass);
        Vector3 worldCentre = authored.Position + Rotate(body, centreOfMass);
        for (int i = 0; i < poses.Length; i++)
        {
            Pose local = poses[i];
            Quaternion rotation = poses.Length == 1 ? local.Orientation : StoreCompoundRotation(local.Orientation);
            Vector3 offset = poses.Length == 1 ? Vector3.Zero : local.Position - centreOfMass;
            poses[i] = new(worldCentre + Rotate(body, offset), Multiply(body, rotation));
        }
        return poses;
    }

    // Jolt's four-lane sum is pairwise, and normalization divides by the rounded length.
    internal static Quaternion Normalize(Quaternion q)
    {
        float length = MathF.Sqrt(LengthSquared(q));
        return new(q.X / length, q.Y / length, q.Z / length, q.W / length);
    }

    static Quaternion StoreCompoundRotation(Quaternion q)
    {
        if (LengthSquared(new(q.X, q.Y, q.Z, q.W - 1)) <= 1e-12f ||
            LengthSquared(new(q.X, q.Y, q.Z, q.W + 1)) <= 1e-12f)
            return Quaternion.Identity;
        if (q.W < 0) q = new(-q.X, -q.Y, -q.Z, -q.W);
        float imaginary = (q.X * q.X + q.Y * q.Y) + q.Z * q.Z;
        return new(q.X, q.Y, q.Z, MathF.Sqrt(MathF.Max(1 - imaginary, 0)));
    }

    static float LengthSquared(Quaternion q) => (q.X * q.X + q.Y * q.Y) + (q.Z * q.Z + q.W * q.W);

    static Vector3 Divide(Vector3 v, float divisor) => new(v.X / divisor, v.Y / divisor, v.Z / divisor);

    static Vector3 Rotate(Quaternion q, Vector3 p)
    {
        var xyz = new Vector3(q.X, q.Y, q.Z);
        Vector3 cross = Cross(xyz, p);
        Vector3 offset = cross * q.W + Cross(xyz, cross);
        return p + (offset + offset);
    }

    static Vector3 Cross(Vector3 a, Vector3 b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    static Quaternion Multiply(Quaternion a, Quaternion b) =>
        new((a.X * b.W + a.Y * b.Z) + (a.W * b.X - a.Z * b.Y),
            (a.Y * b.W + a.Z * b.X) + (a.W * b.Y - a.X * b.Z),
            (a.Z * b.W + a.X * b.Y) + (a.W * b.Z - a.Y * b.X),
            -(a.X * b.X + a.Y * b.Y) + (a.W * b.W - a.Z * b.Z));

    const float Density = 1000;

    static float PrimitiveMass(PhysicsShape shape)
    {
        return shape switch
        {
            BoxShape b => (2 * b.HalfExtents.X) * (2 * b.HalfExtents.Y) * (2 * b.HalfExtents.Z) * Density,
            SphereShape s => Sphere(s.Radius),
            CapsuleShape c when c.Length == 0 => Sphere(c.Radius),
            CapsuleShape c => Capsule(c.Radius, c.Length),
            CylinderShape c => MathF.PI * (c.Radius * c.Radius) * c.Length * Density,
            _ => throw new NotSupportedException("The curved placement oracle needs the mass of a primitive compound leaf."),
        };

        static float Sphere(float radius) => (4f / 3f * MathF.PI) * radius * (radius * radius) * Density;
        static float Capsule(float radius, float length)
        {
            float squared = radius * radius;
            float cylinder = MathF.PI * length * squared * Density;
            float hemisphere = (2f * MathF.PI / 3f) * squared * radius * Density;
            return cylinder + hemisphere * 2;
        }
    }
}
