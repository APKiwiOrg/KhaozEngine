using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Two flat meshes with a water domain each: a triangle that cuts its mesh, and a raised star of five triangles.</summary>
internal readonly record struct BoundedWaterMeshes(MeshHandle Cut, MeshHandle Raised)
{
    static readonly Vector2[] Triangle = [new(-1.8f, -1.4f), new(2.2f, -1.7f), new(.2f, 1.7f)];

    internal static BoundedWaterMeshes Load(Scene3D scene) => new(LoadCut(scene), Load(scene, Flat(3f, 6, .25f), Star(5)));

    /// <summary>The mesh whose domain is one triangle, mirrored on demand so that another part of it stays.</summary>
    internal static MeshHandle LoadCut(Scene3D scene, bool mirrored = false) =>
        Load(scene, Flat(4f, 16, 0f), mirrored ? [.. Triangle.Select(corner => new Vector2(corner.X, -corner.Y))] : Triangle);

    internal static MeshHandle Load(Scene3D scene, GltfMesh mesh, Vector2[] domain) =>
        scene.LoadWaterMesh(mesh, WaterSurfaceDomain.Encode(domain));

    /// <summary>A floor that reaches past the view, since water with nothing behind it does not show.</summary>
    internal static Action<Vector3> Floor(Scene3D scene)
    {
        var floor = scene.LoadMesh(MeshPrimitives.Tile(60f));
        return centre => scene.Draw(floor, Matrix4x4.CreateTranslation(centre), new Color(.42f, .5f, .4f));
    }

    internal static GltfMesh Flat(float size, int cells, float height)
    {
        var plane = MeshPrimitives.Plane(size, size, cells, cells);
        for (int i = 0; i < plane.Vertices.Length; i++) plane.Vertices[i].Position.Y = height;
        return plane;
    }

    /// <summary>Triangles around the middle, wound both ways, whose rim comes in at every third corner.</summary>
    internal static Vector2[] Star(int points)
    {
        List<Vector2> corners = [];
        for (int i = 0; i < points; i++)
        {
            Vector2 near = Rim(i), far = Rim((i + 1) % points);
            corners.AddRange(i % 2 == 0 ? [Vector2.Zero, near, far] : [Vector2.Zero, far, near]);
        }
        return [.. corners];

        Vector2 Rim(int corner)
        {
            var (sin, cos) = MathF.SinCos(corner * MathF.Tau / points);
            return new Vector2(sin, cos) * (corner % 3 == 2 ? .8f : 1.4f);
        }
    }
}
