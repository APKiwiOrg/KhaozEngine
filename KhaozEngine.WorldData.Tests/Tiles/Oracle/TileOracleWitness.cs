using System;
using System.Numerics;
using KhaozEngine.Native;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

internal static class TileOracleWitness
{
    internal static TileRow[] Evaluate(in TileCommand input)
    {
        int rotation = (int)input.Word(0);
        float yawOffset = input.Float(4), boxYaw = input.Float(8);
        float from = CosOf(input.Float(12)), to = CosOf(input.Float(16));
        float yawRadians = YawRadians(rotation, yawOffset);
        PlanarBasis(rotation * (double)DegreesPerRotation + yawOffset, yawRadians, out float cos, out float sin);
        float height = InterpolateHeight(1f, 3f, 2f, 4f, 0.5f, 0.5f);
        Matrix4x4 matrix = LocalToWorld(yawRadians, new Vector3(4.5f, height, -8.5f));
        Quaternion box = BoxOrientation(rotation, yawOffset, boxYaw);
        Quaternion walk = WalkOrientation(cos, sin, yawRadians);

        return
        [
            TileRow.Float(1, yawRadians), TileRow.Float(2, cos), TileRow.Float(3, sin),
            TileRow.Float(4, (float)BoxCentreX(0f, 0d, 1d, cos, sin)),
            TileRow.Float(5, matrix.M11), TileRow.Float(6, matrix.M12), TileRow.Float(7, matrix.M13),
            TileRow.Float(8, matrix.M14), TileRow.Float(9, matrix.M21), TileRow.Float(10, matrix.M22),
            TileRow.Float(11, matrix.M23), TileRow.Float(12, matrix.M24), TileRow.Float(13, matrix.M31),
            TileRow.Float(14, matrix.M32), TileRow.Float(15, matrix.M33), TileRow.Float(16, matrix.M34),
            TileRow.Float(17, matrix.M41), TileRow.Float(18, matrix.M42), TileRow.Float(19, matrix.M43),
            TileRow.Float(20, matrix.M44), TileRow.Float(21, box.X), TileRow.Float(22, box.Y),
            TileRow.Float(23, box.Z), TileRow.Float(24, box.W), TileRow.Float(25, walk.X),
            TileRow.Float(26, walk.Y), TileRow.Float(27, walk.Z), TileRow.Float(28, walk.W),
            TileRow.Float(29, from), TileRow.Float(30, to), new(31, TileFieldType.Bool, to < from ? 1u : 0u),
        ];
    }

    internal static TileRow[] MinimalManifest(in TileCommand input) =>
    [
        new(1, TileFieldType.U32, 1),
        TileRow.String(2, TileFieldType.Utf8, input.ManifestId),
        TileRow.String(3, TileFieldType.Utf8, ""),
        TileRow.Float(4, DefaultTileSize),
        new(5, TileFieldType.I32, DefaultPlaneCount),
        TileRow.Float(6, DefaultPlaneHeight),
        new(7, TileFieldType.I64, 1),
        new(8, TileFieldType.U32, 0),
        new(9, TileFieldType.U32, 0),
        new(10, TileFieldType.U32, 0),
    ];

    // BEGIN O EXCERPTS
    public const float DegreesPerRotation = 90f;

    internal static float YawRadians(int rotation, float yawOffset)
    {
        return -(rotation * DegreesPerRotation + yawOffset) * (MathF.PI / 180f);
    }

    internal static Matrix4x4 LocalToWorld(float yawRadians, Vector3 anchor) =>
        RotationY(yawRadians)
        * Matrix4x4.CreateTranslation(anchor);

    private static Matrix4x4 RotationY(float yawRadians)
    {
        float sin = PortableMath.Sin(yawRadians);
        float cos = PortableMath.Cos(yawRadians);
        return new Matrix4x4(
            cos, 0f, -sin, 0f,
            0f,  1f, 0f,   0f,
            sin, 0f, cos,  0f,
            0f,  0f, 0f,   1f);
    }

    internal static void PlanarBasis(double turnDegrees, float yawRadians, out float cos, out float sin)
    {
        double quarters = turnDegrees / DegreesPerRotation;
        if (quarters == Math.Floor(quarters) && Math.Abs(quarters) < 1e15)
        {
            // The yaw is minus the turn, so quarter k is an angle of -k * 90 degrees.
            switch ((int)(((long)quarters % 4 + 4) % 4))
            {
                case 0: cos = 1f; sin = 0f; return;
                case 1: cos = 0f; sin = -1f; return;
                case 2: cos = -1f; sin = 0f; return;
                default: cos = 0f; sin = 1f; return;
            }
        }
        cos = PortableMath.Cos(yawRadians);
        sin = PortableMath.Sin(yawRadians);
    }

    internal static Quaternion YawOrientation(float yawRadians)
    {
        float halfYaw = yawRadians * 0.5f;
        float sin = PortableMath.Sin(halfYaw);
        float cos = PortableMath.Cos(halfYaw);
        // Multiplying the unused axis components preserves the signed zeros of CreateFromAxisAngle.
        return new Quaternion(Vector3.UnitY * sin, cos);
    }

    internal static float InterpolateHeight(float h00, float h10, float h01, float h11, float fx, float fz)
    {
        float south = h00 + (h10 - h00) * fx;
        float north = h01 + (h11 - h01) * fx;
        return south + (north - south) * fz;
    }

    static float CosOf(float degrees) => PortableMath.Cos(degrees * (MathF.PI / 180f));

    private static double BoxCentreX(float anchorX, double localX, double localZ, float cos, float sin) =>
        anchorX + localX * cos + localZ * sin;

    private static Quaternion BoxOrientation(int rotation, float yawOffset, float boxYaw)
    {
        double turnDegrees =
            rotation * (double)DegreesPerRotation + yawOffset + boxYaw;
        float turn = rotation * DegreesPerRotation + yawOffset + boxYaw;
        float yawRadians = -turn * (MathF.PI / 180f);
        PlanarBasis(turnDegrees, yawRadians, out float boxCos, out float boxSin);
        bool quarterTurn = (boxCos == 0f && MathF.Abs(boxSin) == 1f) || (boxSin == 0f && MathF.Abs(boxCos) == 1f);
        return quarterTurn
            ? Quaternion.Identity
            : YawOrientation(yawRadians);
    }

    private static Quaternion WalkOrientation(float cos, float sin, float yawRadians)
    {
        bool quarterTurn = (cos == 0f && MathF.Abs(sin) == 1f) || (sin == 0f && MathF.Abs(cos) == 1f);
        return quarterTurn
            ? Quaternion.Identity
            : YawOrientation(yawRadians);
    }

    public const int DefaultPlaneCount = 4;

    public const float DefaultTileSize = 1f;

    public const float DefaultPlaneHeight = 3f;
    // END O EXCERPTS
}
