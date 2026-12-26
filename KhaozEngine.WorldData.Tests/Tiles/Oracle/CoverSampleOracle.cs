using System;
using System.Numerics;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen object rule and sample of O's TileFoliageSurface over plain values, which KhaozEngine.Render.Tests also compiles.</summary>
internal static class CoverSampleOracle
{
    private const int Full = 0, DiagonalHalf = 1, CornerQuarter = 2, CornerThreeQuarter = 3, SolidKind = 1, IndoorsBit = 2;

    internal enum Reason : byte { None, ZeroRaster, AbsentRegion, VoidUnderlay, UnderlayNotAllowed, Water, Indoors, Solid, Roof, Door, EdgeFade }

    /// <summary>What one tile stores, with the height of its southwest corner. A tile of an absent region has only the height.</summary>
    internal readonly record struct Tile(bool Resident, int Underlay, int Overlay, int Shape, int Rotation, int Settings, short HeightCm);

    /// <summary>A square of tiles on the plane of the layer, from X and Z on. Its coordinates wrap as an int does.</summary>
    internal readonly record struct Ground(float TileSize, int X, int Z, int Side, Tile[] Tiles, int[] Waters);

    internal readonly record struct Layer(int Plane, float OriginX, float OriginZ, float CellSize, int Width, int Height, byte[] Density,
        int[] AllowedUnderlays, bool ExcludeIndoors, bool ExcludeSolidObjects, float DoorClearance, float EdgeFade);

    /// <summary>An object with the values of the archetype that its key finds.</summary>
    internal readonly record struct Placed(int X, int Z, int Rotation, int Plane, int SizeX, int SizeZ, int Collision, bool Roof,
        string?[]? Tags, string?[]? ArchetypeTags);

    internal readonly record struct Surface(Ground Ground, Layer Layer, Placed[] Objects, bool SmoothNormals);

    internal readonly record struct Decision(float Height, Vector3 Normal, float Density, Reason Reason, int VisibleMaterial);

    private enum Point : byte { Sw, Se, Nw, Ne, MidS, MidE, MidN, MidW }

    private readonly record struct Plan(float X, float Y);

    private readonly record struct Triangle(Point A, Point B, Point C, bool Overlay);

    private readonly record struct Fan(Point Corner, Point AlongX, Point AlongZ, Point Opposite, Point MidX, Point MidZ);

    private readonly record struct Vertex(Plan Local, float Height, Vector3 Normal);

    private readonly record struct GroundPoint(float Height, Vector3 Normal, bool Overlay);

    private readonly record struct CoverObject(int X, int Z, int Width, int Height, int Plane, bool Solid, bool Roof, bool Door);

    internal static Decision SampleDetailed(Surface surface, float worldX, float worldZ)
    {
        float tileSize = surface.Ground.TileSize;
        float density = RasterDensity(surface.Layer, worldX, worldZ);
        float tileX = worldX / tileSize;
        float tileZ = -worldZ / tileSize;
        int x = (int)MathF.Floor(tileX);
        int z = (int)MathF.Floor(tileZ);
        float fx = tileX - x;
        float fz = tileZ - z;
        GroundPoint ground = GroundAt(surface, x, z, fx, fz);
        Reason reason = Reason.ZeroRaster;
        int visible = 0;
        if (density > 0f && (reason = Eligibility(surface, x, z, ground.Overlay, out visible)) == Reason.None)
        {
            float door = DoorFactor(surface, worldX, worldZ);
            density *= door;
            float edge = EdgeFactor(surface, tileX, tileZ, x, z);
            density *= edge;
            if (door == 0f) reason = Reason.Door;
            else if (edge == 0f) reason = Reason.EdgeFade;
        }
        else
        {
            density = 0f;
        }

        return new(ground.Height, ground.Normal, Math.Clamp(density, 0f, 1f), reason, visible);
    }

    private static CoverObject Capture(Placed o)
    {
        bool even = (o.Rotation & 1) == 0;
        return new(o.X, o.Z, even ? o.SizeX : o.SizeZ, even ? o.SizeZ : o.SizeX, o.Plane, o.Collision == SolidKind, o.Roof,
            HasTag(o.Tags, "door") || HasTag(o.ArchetypeTags, "door"));
    }

    private static bool HasTag(string?[]? tags, string wanted)
    {
        for (int i = 0; tags is not null && i < tags.Length; i++)
            if (string.Equals(tags[i], wanted, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool Holds(CoverObject o, int x, int z) =>
        x >= o.X && x < (long)o.X + o.Width && z >= o.Z && z < (long)o.Z + o.Height;

    private static bool IsSolid(Surface surface, int x, int z)
    {
        for (int i = 0; i < surface.Objects.Length; i++)
        {
            CoverObject obj = Capture(surface.Objects[i]);
            if (surface.Layer.ExcludeSolidObjects && obj.Plane == surface.Layer.Plane && obj.Solid && Holds(obj, x, z)) return true;
        }
        return false;
    }

    private static bool IsRoofed(Surface surface, int x, int z)
    {
        for (int i = 0; i < surface.Objects.Length; i++)
        {
            CoverObject obj = Capture(surface.Objects[i]);
            if (surface.Layer.ExcludeIndoors && obj.Roof && obj.Plane > surface.Layer.Plane && Holds(obj, x, z)) return true;
        }
        return false;
    }

    private static float DoorFactor(Surface surface, float worldX, float worldZ)
    {
        float tileSize = surface.Ground.TileSize;
        for (int i = 0; i < surface.Objects.Length; i++)
        {
            CoverObject obj = Capture(surface.Objects[i]);
            if (!(surface.Layer.DoorClearance > 0f && obj.Plane == surface.Layer.Plane && obj.Door)) continue;
            float centreX = obj.X + obj.Width * 0.5f;
            float centreZ = obj.Z + obj.Height * 0.5f;
            float distance = Vector2.Distance(new Vector2(worldX, worldZ), new Vector2(centreX * tileSize, -centreZ * tileSize));
            if (distance < surface.Layer.DoorClearance) return 0f;
        }
        return 1f;
    }

    private static Tile At(Ground ground, int x, int z)
    {
        uint column = (uint)(x - ground.X), row = (uint)(z - ground.Z);
        if (column >= (uint)ground.Side || row >= (uint)ground.Side) throw new ArgumentOutOfRangeException(nameof(x));
        return ground.Tiles[row * (uint)ground.Side + column];
    }

    private static bool TileAllowed(Surface surface, int x, int z) =>
        Eligibility(surface, x, z, OverlayAt(surface.Ground, x, z, 0.5f, 0.5f), out _) == Reason.None;

    private static Reason Eligibility(Surface surface, int x, int z, bool overlayAtPoint, out int visible)
    {
        visible = 0;
        Tile tile = At(surface.Ground, x, z);
        if (!tile.Resident) return Reason.AbsentRegion;
        if (tile.Underlay == 0) return Reason.VoidUnderlay;
        visible = tile.Overlay != 0 && overlayAtPoint ? tile.Overlay : tile.Underlay;
        if (surface.Layer.AllowedUnderlays.Length > 0 && !Contains(surface.Layer.AllowedUnderlays, visible)) return Reason.UnderlayNotAllowed;
        if (Contains(surface.Ground.Waters, visible)) return Reason.Water;
        if (surface.Layer.ExcludeIndoors && (tile.Settings & IndoorsBit) != 0) return Reason.Indoors;
        if (IsSolid(surface, x, z)) return Reason.Solid;
        if (IsRoofed(surface, x, z)) return Reason.Roof;
        return Reason.None;
    }

    private static bool Contains(int[] values, int value)
    {
        for (int i = 0; i < values.Length; i++)
            if (values[i] == value) return true;
        return false;
    }

    private static GroundPoint GroundAt(Surface surface, int x, int z, float localX, float localZ)
    {
        Ground doc = surface.Ground;
        Tile tile = At(doc, x, z);
        short h00 = tile.HeightCm;
        short h10 = At(doc, x + 1, z).HeightCm;
        short h01 = At(doc, x, z + 1).HeightCm;
        short h11 = At(doc, x + 1, z + 1).HeightCm;
        bool split = SplitSwNe(h00, h10, h01, h11, tile.Shape, tile.Rotation);
        int shape = tile.Overlay == 0 ? Full : tile.Shape;
        var triangles = new Triangle[4];
        int count = Triangulate(shape, tile.Rotation, split, triangles);

        Vertex sw = Corner(doc, x, z, h00, Point.Sw);
        Vertex se = Corner(doc, x + 1, z, h10, Point.Se);
        Vertex nw = Corner(doc, x, z + 1, h01, Point.Nw);
        Vertex ne = Corner(doc, x + 1, z + 1, h11, Point.Ne);
        var point = new Plan(localX, localZ);
        for (int i = 0; i < count; i++)
        {
            Triangle triangle = triangles[i];
            Vertex a = VertexAt(triangle.A, sw, se, nw, ne);
            Vertex b = VertexAt(triangle.B, sw, se, nw, ne);
            Vertex c = VertexAt(triangle.C, sw, se, nw, ne);
            if (!Barycentric(point, a.Local, b.Local, c.Local, out float wa, out float wb, out float wc)) continue;
            float height = a.Height * wa + b.Height * wb + c.Height * wc;
            Vector3 normal = surface.SmoothNormals
                ? Normalize(a.Normal * wa + b.Normal * wb + c.Normal * wc)
                : FaceNormal(doc.TileSize, a, b, c);
            return new(height, normal, triangle.Overlay);
        }
        throw new InvalidOperationException();
    }

    private static Vertex Corner(Ground doc, int x, int z, short heightCm, Point point) => new(Local(point), heightCm * 0.01f, CornerNormal(doc, x, z));

    private static Vector3 CornerNormal(Ground doc, int worldX, int worldZ)
    {
        float hx = At(doc, worldX + 1, worldZ).HeightCm * 0.01f - At(doc, worldX - 1, worldZ).HeightCm * 0.01f;
        float hz = At(doc, worldX, worldZ + 1).HeightCm * 0.01f - At(doc, worldX, worldZ - 1).HeightCm * 0.01f;
        float span = 2f * doc.TileSize;
        return Vector3.Normalize(new Vector3(-hx / span, 1f, hz / span));
    }

    private static Vertex VertexAt(Point point, Vertex sw, Vertex se, Vertex nw, Vertex ne)
    {
        Ends(point, out Point first, out Point second);
        Vertex a = Pick(first, sw, se, nw, ne);
        if (first == second) return a;
        Vertex b = Pick(second, sw, se, nw, ne);
        return new(new((a.Local.X + b.Local.X) * 0.5f, (a.Local.Y + b.Local.Y) * 0.5f), (a.Height + b.Height) * 0.5f, Normalize(a.Normal + b.Normal));
    }

    private static Vertex Pick(Point point, Vertex sw, Vertex se, Vertex nw, Vertex ne) => point switch
    {
        Point.Se => se,
        Point.Nw => nw,
        Point.Ne => ne,
        _ => sw,
    };

    private static Vector3 FaceNormal(float tileSize, Vertex a, Vertex b, Vertex c)
    {
        Vector3 pa = new(a.Local.X * tileSize, a.Height, -a.Local.Y * tileSize);
        Vector3 pb = new(b.Local.X * tileSize, b.Height, -b.Local.Y * tileSize);
        Vector3 pc = new(c.Local.X * tileSize, c.Height, -c.Local.Y * tileSize);
        Vector3 normal = Normalize(Vector3.Cross(pb - pa, pc - pa));
        return normal.Y < 0f ? -normal : normal;
    }

    private static bool Barycentric(Plan p, Plan a, Plan b, Plan c, out float wa, out float wb, out float wc)
    {
        float denominator = ((b.Y - c.Y) * (a.X - c.X)) + ((c.X - b.X) * (a.Y - c.Y));
        wa = (((b.Y - c.Y) * (p.X - c.X)) + ((c.X - b.X) * (p.Y - c.Y))) / denominator;
        wb = (((c.Y - a.Y) * (p.X - c.X)) + ((a.X - c.X) * (p.Y - c.Y))) / denominator;
        wc = 1f - wa - wb;
        return wa >= -1e-5f && wb >= -1e-5f && wc >= -1e-5f;
    }

    private static Vector3 Normalize(Vector3 value) => value.LengthSquared() > 1e-12f ? Vector3.Normalize(value) : Vector3.UnitY;

    private static bool OverlayAt(Ground doc, int x, int z, float localX, float localZ)
    {
        Tile tile = At(doc, x, z);
        bool split = SplitSwNe(tile.HeightCm, At(doc, x + 1, z).HeightCm, At(doc, x, z + 1).HeightCm, At(doc, x + 1, z + 1).HeightCm,
            tile.Shape, tile.Rotation);
        var triangles = new Triangle[4];
        int count = Triangulate(tile.Shape, tile.Rotation, split, triangles);
        var point = new Plan(localX, localZ);
        for (int i = 0; i < count; i++)
        {
            Triangle triangle = triangles[i];
            if (triangle.Overlay && Contains(point, Local(triangle.A), Local(triangle.B), Local(triangle.C))) return true;
        }
        return false;
    }

    private static bool Contains(Plan p, Plan a, Plan b, Plan c)
    {
        float ab = Cross(new(b.X - a.X, b.Y - a.Y), new(p.X - a.X, p.Y - a.Y));
        float bc = Cross(new(c.X - b.X, c.Y - b.Y), new(p.X - b.X, p.Y - b.Y));
        float ca = Cross(new(a.X - c.X, a.Y - c.Y), new(p.X - c.X, p.Y - c.Y));
        return (ab >= -1e-6f && bc >= -1e-6f && ca >= -1e-6f) ||
            (ab <= 1e-6f && bc <= 1e-6f && ca <= 1e-6f);
    }

    private static float Cross(Plan a, Plan b) => (a.X * b.Y) - (a.Y * b.X);

    private static float EdgeFactor(Surface surface, float tileX, float tileZ, int x, int z)
    {
        float tileSize = surface.Ground.TileSize, edgeFade = surface.Layer.EdgeFade;
        if (edgeFade <= 0f) return 1f;
        float fx = tileX - x;
        float fz = tileZ - z;
        float factor = 1f;
        if (!TileAllowed(surface, x - 1, z)) factor = MathF.Min(factor, fx * tileSize / edgeFade);
        if (!TileAllowed(surface, x + 1, z)) factor = MathF.Min(factor, (1f - fx) * tileSize / edgeFade);
        if (!TileAllowed(surface, x, z - 1)) factor = MathF.Min(factor, fz * tileSize / edgeFade);
        if (!TileAllowed(surface, x, z + 1)) factor = MathF.Min(factor, (1f - fz) * tileSize / edgeFade);
        return Math.Clamp(factor, 0f, 1f);
    }

    private static float RasterDensity(Layer layer, float worldX, float worldZ)
    {
        float u = (worldX - layer.OriginX) / layer.CellSize;
        float v = (worldZ - layer.OriginZ) / layer.CellSize;
        if (u < 0f || v < 0f || u > layer.Width - 1 || v > layer.Height - 1) return 0f;
        int x0 = Math.Min((int)MathF.Floor(u), layer.Width - 1);
        int z0 = Math.Min((int)MathF.Floor(v), layer.Height - 1);
        int x1 = Math.Min(x0 + 1, layer.Width - 1);
        int z1 = Math.Min(z0 + 1, layer.Height - 1);
        float fx = u - x0;
        float fz = v - z0;
        float south = Lerp(DensityAt(layer, x0, z0), DensityAt(layer, x1, z0), fx);
        float north = Lerp(DensityAt(layer, x0, z1), DensityAt(layer, x1, z1), fx);
        return Lerp(south, north, fz) / 255f;
    }

    private static byte DensityAt(Layer layer, int x, int z) => layer.Density[z * layer.Width + x];

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static bool SplitSwNe(short h00, short h10, short h01, short h11, int shape, int overlayRotation)
    {
        if (shape == DiagonalHalf) return (overlayRotation & 1) == 0;
        return Math.Abs(h00 - h11) <= Math.Abs(h10 - h01);
    }

    private static int Triangulate(int shape, int rotation, bool splitSwNe, Triangle[] into)
    {
        int count = shape switch
        {
            DiagonalHalf => Halves(rotation, splitSwNe, into),
            CornerQuarter => CornerCut(rotation, into, threeQuarter: false),
            CornerThreeQuarter => CornerCut(rotation, into, threeQuarter: true),
            _ => Whole(splitSwNe, into),
        };
        for (int i = 0; i < count; i++) into[i] = Wound(into[i]);
        return count;
    }

    private static int Whole(bool splitSwNe, Triangle[] into)
    {
        into[0] = splitSwNe ? new(Point.Sw, Point.Se, Point.Ne, true) : new(Point.Sw, Point.Se, Point.Nw, true);
        into[1] = splitSwNe ? new(Point.Sw, Point.Ne, Point.Nw, true) : new(Point.Se, Point.Ne, Point.Nw, true);
        return 2;
    }

    private static int Halves(int rotation, bool splitSwNe, Triangle[] into)
    {
        bool south = (rotation & 3) == (splitSwNe ? 2 : 3);
        into[0] = splitSwNe ? new(Point.Sw, Point.Se, Point.Ne, south) : new(Point.Sw, Point.Se, Point.Nw, south);
        into[1] = splitSwNe ? new(Point.Sw, Point.Ne, Point.Nw, !south) : new(Point.Se, Point.Ne, Point.Nw, !south);
        return 2;
    }

    private static int CornerCut(int rotation, Triangle[] into, bool threeQuarter)
    {
        Fan fan = (rotation & 3) switch
        {
            1 => new(Point.Nw, Point.Ne, Point.Sw, Point.Se, Point.MidN, Point.MidW),
            2 => new(Point.Ne, Point.Nw, Point.Se, Point.Sw, Point.MidN, Point.MidE),
            3 => new(Point.Se, Point.Sw, Point.Ne, Point.Nw, Point.MidS, Point.MidE),
            _ => new(Point.Sw, Point.Se, Point.Nw, Point.Ne, Point.MidS, Point.MidW),
        };
        into[0] = new(fan.Corner, fan.MidX, fan.MidZ, !threeQuarter);
        into[1] = new(fan.MidX, fan.AlongX, fan.Opposite, threeQuarter);
        into[2] = new(fan.MidX, fan.Opposite, fan.AlongZ, threeQuarter);
        into[3] = new(fan.MidX, fan.AlongZ, fan.MidZ, threeQuarter);
        return 4;
    }

    private static Triangle Wound(Triangle t) => SignedArea(Local(t.A), Local(t.B), Local(t.C)) < 0f ? new(t.A, t.C, t.B, t.Overlay) : t;

    private static float SignedArea(Plan a, Plan b, Plan c) => (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);

    private static Plan Local(Point point) => point switch
    {
        Point.Se => new(1f, 0f),
        Point.Nw => new(0f, 1f),
        Point.Ne => new(1f, 1f),
        Point.MidS => new(0.5f, 0f),
        Point.MidE => new(1f, 0.5f),
        Point.MidN => new(0.5f, 1f),
        Point.MidW => new(0f, 0.5f),
        _ => new(0f, 0f),
    };

    private static void Ends(Point point, out Point first, out Point second)
    {
        switch (point)
        {
            case Point.MidS: first = Point.Sw; second = Point.Se; break;
            case Point.MidE: first = Point.Se; second = Point.Ne; break;
            case Point.MidN: first = Point.Nw; second = Point.Ne; break;
            case Point.MidW: first = Point.Sw; second = Point.Nw; break;
            default: first = point; second = point; break;
        }
    }
}
