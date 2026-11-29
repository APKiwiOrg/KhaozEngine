using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;

namespace KhaozEngine.Tests.Physics.Jolt;

internal static class CapeFixtureBinding
{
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
            patch.Damping, ImmutableArray.CreateRange(fixture.Surface.MaterialTriangles.Select(Material)), patch.AirDrag, patch.Density,
            ImmutableArray.CreateRange(patch.MaterialCoordinates), new(patch.WeftStiffness, patch.WarpStiffness, patch.ShearStiffness));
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
        var strainEdges = new HashSet<(int A, int B)>();
        var opposites = new Dictionary<(int, int), int>();
        var bends = new List<WearableClothBend>();
        foreach (var face in patch.Faces)
        {
            Edge(face.A, face.B, face.C);
            Edge(face.B, face.C, face.A);
            Edge(face.C, face.A, face.B);
        }
        var edges = strainEdges.Select(e => new WearableClothEdge(e.A, e.B,
            Vector3.Distance(patch.Rest[e.A], patch.Rest[e.B]), 0)).ToArray();
        return (edges, bends.ToArray());

        void Edge(int a, int b, int other)
        {
            var key = Ordered(a, b);
            strainEdges.Add(key);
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
            strainEdges.Add(Ordered(other, first));
        }

        static (int, int) Ordered(int a, int b) => a < b ? (a, b) : (b, a);
    }

    internal static Pose RigidPose(ClothCapsule capsule)
    {
        Vector3 axis = Vector3.Normalize(capsule.B - capsule.A);
        float dot = Vector3.Dot(Vector3.UnitY, axis);
        Quaternion rotation = dot <= -.999999f ? Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI) :
            Quaternion.Normalize(new(Vector3.Cross(Vector3.UnitY, axis), 1 + dot));
        return new((capsule.A + capsule.B) / 2, rotation);
    }
}
