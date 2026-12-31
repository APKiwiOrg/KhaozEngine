using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.TileWorld;

internal readonly record struct NativeTileColliderRow(byte Kind, RegionCoord Region, TileCoord Tile, long ObjectId,
    Vector3 Position, Quaternion Orientation, Vector3 HalfExtents, Vector3 Minimum, Vector3 Maximum,
    Vector3[]? Vertices, int[]? Indices);

internal readonly record struct NativeTileColliderList(NativeTileColliderRow[] Rows, byte[] Hash);

internal readonly record struct NativeTileGroundSnapshot(Dictionary<(int X, int Z), DrawnGroundTriangle[]> Cells,
    float MinimumY, float MaximumY, string Fingerprint, string? ContentId);

internal static unsafe class TileNativeColliderRows
{
    internal static NativeTileColliderList Read(in TileVersionHold hold, int regions,
        float wallThickness, float blockedHeight, float deckThickness)
    {
        var options = new khaoz_tiles_collider_options
        {
            wall_thickness = wallThickness, blocked_height = blockedHeight, deck_thickness = deckThickness,
        };
        ulong lease = hold.ProductLease(out var context);
        int initialRegions = Math.Min(regions, 64);
        int rows = initialRegions * 96, points = initialRegions * TileRegion.TileCount * 6;
        while (true)
        {
            var records = ArrayPool<khaoz_tiles_collider_row>.Shared.Rent(rows);
            var positions = ArrayPool<khaoz_tiles_vec3>.Shared.Rent(points);
            var indices = ArrayPool<int>.Shared.Rent(points);
            try
            {
                khaoz_tiles_refusal refusal;
                khaoz_tiles_product_outcome outcome;
                khaoz_tiles_collider_counts counts;
                int status;
                fixed (khaoz_tiles_collider_row* row = records)
                fixed (khaoz_tiles_vec3* position = positions)
                fixed (int* index = indices)
                {
                    var buffers = new khaoz_tiles_collider_buffers
                    {
                        rows = row, positions = position, indices = index, row_capacity = (uint)records.Length,
                        point_capacity = (uint)Math.Min(positions.Length, indices.Length),
                    };
                    status = khaoz_tiles_read_colliders(lease, &context, &options, &buffers, &counts, &outcome, &refusal);
                    if (status == (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY)
                    {
                        rows = checked((int)counts.rows_required);
                        points = checked((int)counts.points_required);
                        if (rows <= buffers.row_capacity && points <= buffers.point_capacity)
                            throw new InvalidDataException("The collider result did not report a larger capacity.");
                        continue;
                    }
                }
                TileProductOutcome.ThrowIfFailed(status, outcome, refusal);
                var output = new NativeTileColliderRow[counts.rows_written];
                for (int i = 0; i < output.Length; i++)
                    output[i] = Project(ref records[i], MemoryMarshal.Cast<khaoz_tiles_vec3, Vector3>(positions.AsSpan()), indices);
                ReadOnlySpan<byte> hash = counts.hash;
                return new(output, hash.ToArray());
            }
            finally
            {
                ArrayPool<khaoz_tiles_collider_row>.Shared.Return(records);
                ArrayPool<khaoz_tiles_vec3>.Shared.Return(positions);
                ArrayPool<int>.Shared.Return(indices);
            }
        }
    }

    static NativeTileColliderRow Project(ref khaoz_tiles_collider_row row, ReadOnlySpan<Vector3> positions, int[] indices)
    {
        int first = checked((int)row.mesh_first), count = checked((int)row.mesh_count);
        return new(row.kind, new(row.region.rx, row.region.rz), new(row.tile.x, row.tile.z, row.tile.plane),
            row.object_id, Vector(row.position), new(row.orientation[0], row.orientation[1], row.orientation[2], row.orientation[3]),
            Vector(row.half_extents), Vector(row.minimum), Vector(row.maximum),
            count == 0 ? null : positions.Slice(first, count).ToArray(),
            count == 0 ? null : indices.AsSpan(first, count).ToArray());
    }

    internal static NativeTileGroundSnapshot Capture(in TileVersionHold hold, int regions, bool contentId)
    {
        ulong lease = hold.ProductLease(out var context);
        int cells = Math.Min(regions, 64) * TileRegion.TileCount, triangles = cells * 2;
        while (true)
        {
            var records = ArrayPool<khaoz_tiles_ground_snapshot_cell>.Shared.Rent(cells);
            var positions = ArrayPool<khaoz_tiles_ground_snapshot_triangle>.Shared.Rent(triangles);
            try
            {
                khaoz_tiles_refusal refusal;
                khaoz_tiles_product_outcome outcome;
                khaoz_tiles_ground_snapshot_counts counts;
                int status;
                fixed (khaoz_tiles_ground_snapshot_cell* row = records)
                fixed (khaoz_tiles_ground_snapshot_triangle* position = positions)
                {
                    var buffers = new khaoz_tiles_ground_snapshot_buffers
                    {
                        cells = row, triangles = position, cell_capacity = (uint)records.Length,
                        triangle_capacity = (uint)positions.Length,
                    };
                    status = khaoz_tiles_read_ground_snapshot(lease, &context, contentId ? (byte)1 : (byte)0, &buffers,
                        &counts, &outcome, &refusal);
                    if (status == (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY)
                    {
                        cells = checked((int)counts.cells_required);
                        triangles = checked((int)counts.triangles_required);
                        if (cells <= records.Length && triangles <= positions.Length)
                            throw new InvalidDataException("The ground snapshot did not report a larger capacity.");
                        continue;
                    }
                }
                TileProductOutcome.ThrowIfFailed(status, outcome, refusal);
                var captured = new Dictionary<(int X, int Z), DrawnGroundTriangle[]>(checked((int)counts.cells_written));
                var ground = MemoryMarshal.Cast<khaoz_tiles_ground_snapshot_triangle, DrawnGroundTriangle>(positions.AsSpan());
                foreach (var cell in records.AsSpan(0, checked((int)counts.cells_written)))
                    captured.Add((cell.x, cell.z), ground.Slice(checked((int)cell.first), checked((int)cell.count)).ToArray());
                ReadOnlySpan<byte> fingerprint = counts.fingerprint;
                ReadOnlySpan<byte> identity = counts.content_id;
                return new(captured, counts.minimum_y, counts.maximum_y, Convert.ToHexString(fingerprint),
                    contentId ? "tile-content-v1/" + Convert.ToHexString(identity) : null);
            }
            finally
            {
                ArrayPool<khaoz_tiles_ground_snapshot_cell>.Shared.Return(records);
                ArrayPool<khaoz_tiles_ground_snapshot_triangle>.Shared.Return(positions);
            }
        }
    }

    static Vector3 Vector(khaoz_tiles_vec3 vector) => new(vector.x, vector.y, vector.z);
}
