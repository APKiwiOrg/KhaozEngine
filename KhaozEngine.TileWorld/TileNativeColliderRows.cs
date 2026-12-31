using System;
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
        int rows = initialRegions * 96;
        int points = initialRegions * TileRegion.TileCount * TileTriangulation.MaxTriangles * 3;
        while (true)
        {
            using var records = new Scratch<khaoz_tiles_collider_row>(rows);
            using var positions = new Scratch<khaoz_tiles_vec3>(points);
            using var indices = new Scratch<int>(points);
            var buffers = new khaoz_tiles_collider_buffers
            {
                rows = records.Pointer, positions = positions.Pointer, indices = indices.Pointer,
                row_capacity = (uint)rows, point_capacity = (uint)points,
            };
            khaoz_tiles_refusal refusal;
            khaoz_tiles_product_outcome outcome;
            khaoz_tiles_collider_counts counts;
            int status = khaoz_tiles_read_colliders(lease, &context, &options, &buffers, &counts, &outcome, &refusal);
            if (status == (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY)
            {
                rows = checked((int)counts.rows_required);
                points = checked((int)counts.points_required);
                if (rows <= buffers.row_capacity && points <= buffers.point_capacity)
                    throw new InvalidDataException("The collider result did not report a larger capacity.");
                continue;
            }
            TileProductOutcome.ThrowIfFailed(status, outcome, refusal);
            int written = checked((int)counts.points_written);
            var vertices = MemoryMarshal.Cast<khaoz_tiles_vec3, Vector3>(positions.Values[..written]);
            var meshIndices = indices.Values[..written];
            var output = new NativeTileColliderRow[counts.rows_written];
            for (int i = 0; i < output.Length; i++)
                output[i] = Project(ref records.Values[i], vertices, meshIndices);
            ReadOnlySpan<byte> hash = counts.hash;
            return new(output, hash.ToArray());
        }
    }

    static NativeTileColliderRow Project(ref khaoz_tiles_collider_row row, ReadOnlySpan<Vector3> positions, ReadOnlySpan<int> indices)
    {
        int first = checked((int)row.mesh_first), count = checked((int)row.mesh_count);
        return new(row.kind, new(row.region.rx, row.region.rz), new(row.tile.x, row.tile.z, row.tile.plane),
            row.object_id, Vector(row.position), new(row.orientation[0], row.orientation[1], row.orientation[2], row.orientation[3]),
            Vector(row.half_extents), Vector(row.minimum), Vector(row.maximum),
            count == 0 ? null : positions.Slice(first, count).ToArray(),
            count == 0 ? null : indices.Slice(first, count).ToArray());
    }

    internal static NativeTileGroundSnapshot Capture(in TileVersionHold hold, int regions, bool contentId)
    {
        ulong lease = hold.ProductLease(out var context);
        int cells = Math.Min(regions, 64) * TileRegion.TileCount;
        int triangles = cells * TileTriangulation.MaxTriangles;
        while (true)
        {
            using var records = new Scratch<khaoz_tiles_ground_snapshot_cell>(cells);
            using var positions = new Scratch<khaoz_tiles_ground_snapshot_triangle>(triangles);
            var buffers = new khaoz_tiles_ground_snapshot_buffers
            {
                cells = records.Pointer, triangles = positions.Pointer,
                cell_capacity = (uint)cells, triangle_capacity = (uint)triangles,
            };
            khaoz_tiles_refusal refusal;
            khaoz_tiles_product_outcome outcome;
            khaoz_tiles_ground_snapshot_counts counts;
            int status = khaoz_tiles_read_ground_snapshot(lease, &context, contentId ? (byte)1 : (byte)0, &buffers,
                &counts, &outcome, &refusal);
            if (status == (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY)
            {
                cells = checked((int)counts.cells_required);
                triangles = checked((int)counts.triangles_required);
                if (cells <= buffers.cell_capacity && triangles <= buffers.triangle_capacity)
                    throw new InvalidDataException("The ground snapshot did not report a larger capacity.");
                continue;
            }
            TileProductOutcome.ThrowIfFailed(status, outcome, refusal);
            var captured = new Dictionary<(int X, int Z), DrawnGroundTriangle[]>(checked((int)counts.cells_written));
            var ground = MemoryMarshal.Cast<khaoz_tiles_ground_snapshot_triangle, DrawnGroundTriangle>(
                positions.Values[..checked((int)counts.triangles_written)]);
            foreach (var cell in records.Values[..checked((int)counts.cells_written)])
                captured.Add((cell.x, cell.z), ground.Slice(checked((int)cell.first), checked((int)cell.count)).ToArray());
            ReadOnlySpan<byte> fingerprint = counts.fingerprint;
            ReadOnlySpan<byte> identity = counts.content_id;
            return new(captured, counts.minimum_y, counts.maximum_y, Convert.ToHexString(fingerprint),
                contentId ? "tile-content-v1/" + Convert.ToHexString(identity) : null);
        }
    }

    static Vector3 Vector(khaoz_tiles_vec3 vector) => new(vector.x, vector.y, vector.z);

    readonly ref struct Scratch<T>(int length) where T : unmanaged
    {
        internal readonly T* Pointer = length == 0 ? null : (T*)NativeMemory.Alloc((nuint)length, (nuint)sizeof(T));

        internal Span<T> Values => new(Pointer, length);

        public void Dispose() => NativeMemory.Free(Pointer);
    }
}
