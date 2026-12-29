using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Render3D;
using KhaozEngine.TileWorld.Render3D;

namespace KhaozEngine.TileWorld;

internal static partial class TileWaterTrianglePreparation
{
    internal readonly record struct Bounds(double MinX, double MinZ, double MaxX, double MaxZ);
    internal readonly record struct SelectedSurface(TileGroundSurfaceSnapshot Snapshot, int[] Ranges);
    internal readonly record struct LevelResult(TileWaterTriangleBuild? Build, TileWaterOpticsFailure? Failure);

    internal sealed class LevelGeometry(RegionCoord region, int plane, float reference, float tileSize, double budget,
        TileRect domain, Bounds[] certificates, SelectedSurface[] selected, RegionCoord[] absentRegions)
    {
        internal TileRect Domain => domain;

        TileWaterOpticsFailure Fail(TileWaterOpticsFailureKind kind, int columns = 0, int rows = 0) =>
            new(region, plane, reference, kind, null, Domain, columns, rows);

        internal LevelResult Certify(TileWaterProof proof)
        {
            proof.Begin();
            var vertices = new List<Vertex>();
            var continuation = new TileWaterManifestContinuation(tileSize, Domain, absentRegions);
            double minX = double.PositiveInfinity, minZ = double.PositiveInfinity;
            foreach ((TileGroundSurfaceSnapshot snapshot, int[] ranges) in selected)
            {
                int firstVertex = vertices.Count;
                Matrix4x4 m = snapshot.WorldTransform;
                ReadOnlySpan<Vector3> positions = snapshot.Payload.Positions;
                ReadOnlySpan<uint> indices = snapshot.Payload.Indices;
                foreach (int k in ranges)
                {
                    TileGroundSurfaceRange range = snapshot.SourceWitness.Ranges[k];
                    int end = TriangleEnd(range);
                    for (int i = range.FirstIndex; i < end; i++)
                    {
                        Vertex v = Transform(positions[(int)indices[i]], m);
                        if (!double.IsFinite(v.X) || !double.IsFinite(v.Y) || !double.IsFinite(v.Z))
                            return new(null, Fail(TileWaterOpticsFailureKind.UnrepresentableSurface));
                        minX = Math.Min(minX, v.X);
                        minZ = Math.Min(minZ, v.Z);
                        vertices.Add(v);
                    }
                }
                continuation.Add(snapshot, vertices, firstVertex);
            }
            int sourceVertices = vertices.Count;
            continuation.Append(vertices);
            for (int i = sourceVertices; i < vertices.Count; i++)
            {
                minX = Math.Min(minX, vertices[i].X);
                minZ = Math.Min(minZ, vertices[i].Z);
            }
            if (vertices.Count == 0) return new(null, Fail(TileWaterOpticsFailureKind.IncompleteSurfaceCoverage));
            // Whole-metre binding origin below 2^23 m. Every WorldFrame anchor is an integer multiple of 128 m of
            // magnitude at most 2^22 m, so origin minus anchor is an integer below 2^24 m, exact in binary32.
            double flooredX = Math.Floor(minX), flooredZ = Math.Floor(minZ);
            if (!(Math.Abs(flooredX) < MaxOriginMetres && Math.Abs(flooredZ) < MaxOriginMetres))
                return new(null, Fail(TileWaterOpticsFailureKind.UnrepresentableSurface));
            float originX = (float)flooredX, originZ = (float)flooredZ;

            var triangles = new List<WaterOpticsTriangle>(vertices.Count / 3);
            var errors = new List<(double Depth, double Horizontal, double Slope)>(vertices.Count / 3);
            float sizeX = 0f, sizeZ = 0f;
            Span<Vector3> local = stackalloc Vector3[3];
            for (int t = 0; t + 2 < vertices.Count; t += 3)
            {
                double depthError = 0, horizontalError = 0;
                for (int j = 0; j < 3; j++)
                {
                    Vertex v = vertices[t + j];
                    // Negation is exact, so depth error is only the binary32 rounding of y, zero for binary32 y.
                    double exactX = v.X - originX, exactZ = v.Z - originZ, exactDepth = -v.Y;
                    local[j] = new Vector3((float)exactX, (float)exactDepth, (float)exactZ);
                    // Binary64 evaluation slack covers the transform sum and these subtractions.
                    double slackX = v.Slack + Binary64Slack * (Math.Abs(v.X) + Math.Abs(originX));
                    double slackZ = v.Slack + Binary64Slack * (Math.Abs(v.Z) + Math.Abs(originZ));
                    horizontalError = Math.Max(horizontalError, Math.Max(
                        Math.Abs(local[j].X - exactX) + slackX, Math.Abs(local[j].Z - exactZ) + slackZ));
                    depthError = Math.Max(depthError, Math.Abs(local[j].Y - exactDepth) + v.YSlack);
                }
                if (!float.IsFinite(local[0].Y) || !float.IsFinite(local[1].Y) || !float.IsFinite(local[2].Y))
                    return new(null, Fail(TileWaterOpticsFailureKind.UnrepresentableSurface));
                // Vertical faces have no projected area and support no bed. They are not candidates.
                if (!HasProjectedArea(local[0], local[1], local[2])) continue;
                triangles.Add(new WaterOpticsTriangle(local[0], local[1], local[2]));
                errors.Add((depthError, horizontalError, Slope(local[0], local[1], local[2])));
                sizeX = MathF.Max(sizeX, MathF.Max(local[0].X, MathF.Max(local[1].X, local[2].X)));
                sizeZ = MathF.Max(sizeZ, MathF.Max(local[0].Z, MathF.Max(local[1].Z, local[2].Z)));
            }
            if (triangles.Count == 0 || sizeX <= 0f || sizeZ <= 0f)
                return new(null, Fail(TileWaterOpticsFailureKind.IncompleteSurfaceCoverage));

            // Render-origin reduction is charged zero only for the default quantized render origin and any other
            // 128 m WorldFrame anchor, where origin minus anchor is exact. An explicit non-grid Scene3D.RenderOrigin
            // override rounds the reduced origin like all other submitted geometry and is outside this certificate.
            // Source conversion error against the origin costs depth directly and through each triangle's slope.
            double conversion = 0;
            foreach ((double depth, double horizontal, double slope) in errors)
                conversion = Math.Max(conversion, depth + slope * horizontal);
            if (!(conversion <= budget)) return new(null, Fail(TileWaterOpticsFailureKind.UnrepresentableSurface));

            var size = new Vector2(sizeX, sizeZ);
            var local2 = new WaterOpticsRectangle[certificates.Length];
            for (int i = 0; i < certificates.Length; i++)
            {
                Bounds c = certificates[i];
                var lo = new Vector2(Down(c.MinX - originX), Down(c.MinZ - originZ));
                var hi = new Vector2(Up(c.MaxX - originX), Up(c.MaxZ - originZ));
                // Support never reaches the certificate. Complete triangles are never moved or clipped to fit.
                if (!(lo.X >= 0f && lo.Y >= 0f && hi.X <= size.X && hi.Y <= size.Y && lo.X < hi.X && lo.Y < hi.Y))
                    return new(null, Fail(TileWaterOpticsFailureKind.IncompleteSurfaceCoverage));
                local2[i] = new WaterOpticsRectangle(lo, hi);
            }

            int baseColumns = Math.Clamp((int)Math.Min(WaterOpticsTriangleField.MaxDimension, Math.Ceiling(size.X / tileSize)),
                1, WaterOpticsTriangleField.MaxDimension);
            int baseRows = Math.Clamp((int)Math.Min(WaterOpticsTriangleField.MaxDimension, Math.Ceiling(size.Y / tileSize)),
                1, WaterOpticsTriangleField.MaxDimension);
            WaterOpticsTriangle[] packed = triangles.ToArray();
            WaterOpticsTriangleField? field = null;
            int columns = 0, rows = 0;
            for (int attempt = 0; attempt < MaxPackingAttempts && field is null; attempt++)
            {
                columns = Math.Min(WaterOpticsTriangleField.MaxDimension, baseColumns << attempt);
                rows = Math.Min(WaterOpticsTriangleField.MaxDimension, baseRows << attempt);
                try
                {
                    field = new WaterOpticsTriangleField(size, columns, rows, packed, local2);
                }
                catch (WaterOpticsSurfaceException capacity) when (capacity.Reason == WaterOpticsSurfaceFailure.CapacityExceeded)
                {
                    if (columns == WaterOpticsTriangleField.MaxDimension && rows == WaterOpticsTriangleField.MaxDimension) break;
                }
                catch (WaterOpticsSurfaceException refused)
                {
                    return new(null, Fail(Kind(refused.Reason), columns: columns, rows: rows));
                }
            }
            if (field is null) return new(null, Fail(TileWaterOpticsFailureKind.SurfaceCapacityExceeded, columns: columns, rows: rows));
            if (!(conversion + field.ReconstructionErrorBoundMetres <= budget))
                return new(null, Fail(TileWaterOpticsFailureKind.UnrepresentableSurface, columns: columns, rows: rows));
            return new(new TileWaterTriangleBuild(field, new Vector3(originX, 0f, originZ), Domain, reference,
                conversion), null);
        }

        static Vertex Transform(Vector3 p, Matrix4x4 m)
        {
            double x = (double)p.X * m.M11 + (double)p.Y * m.M21 + (double)p.Z * m.M31 + m.M41;
            double y = (double)p.X * m.M12 + (double)p.Y * m.M22 + (double)p.Z * m.M32 + m.M42;
            double z = (double)p.X * m.M13 + (double)p.Y * m.M23 + (double)p.Z * m.M33 + m.M43;
            double magnitude = Math.Abs((double)p.X) * (Math.Abs(m.M11) + Math.Abs(m.M12) + Math.Abs(m.M13)) +
                Math.Abs((double)p.Y) * (Math.Abs(m.M21) + Math.Abs(m.M22) + Math.Abs(m.M23)) +
                Math.Abs((double)p.Z) * (Math.Abs(m.M31) + Math.Abs(m.M32) + Math.Abs(m.M33)) +
                Math.Abs(m.M41) + Math.Abs(m.M42) + Math.Abs(m.M43);
            // The identity Y row evaluates y as exactly p.Y, otherwise y carries the transform slack.
            bool exactY = m.M12 == 0f && m.M22 == 1f && m.M32 == 0f && m.M42 == 0f;
            double slack = Binary64Slack * magnitude;
            return new Vertex(x, y, z, slack, exactY ? 0d : slack);
        }

        static double Slope(Vector3 a, Vector3 b, Vector3 c)
        {
            double dx = (double)b.X - a.X, dz = (double)b.Z - a.Z, ex = (double)c.X - a.X, ez = (double)c.Z - a.Z;
            double db = (double)b.Y - a.Y, dc = (double)c.Y - a.Y;
            double determinant = dx * ez - dz * ex;
            double gx = (db * ez - dc * dz) / determinant, gz = (dx * dc - ex * db) / determinant;
            // A small relative margin covers this binary64 gradient evaluation.
            return (Math.Abs(gx) + Math.Abs(gz)) * (1 + 1e-9);
        }
    }

}
