using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using static KhaozEngine.Tests.WorldData.TileLayoutTests;

namespace KhaozEngine.Tests.WorldData;

public sealed unsafe class TileColliderLayoutTests
{
    [NativeFact]
    public void ColliderAndGroundRecordsMatchC11Layout()
    {
        CheckLayout<khaoz_tiles_collider_options>(12, 4,
            (nameof(khaoz_tiles_collider_options.wall_thickness), 0),
            (nameof(khaoz_tiles_collider_options.blocked_height), 4),
            (nameof(khaoz_tiles_collider_options.deck_thickness), 8));
        CheckLayout<khaoz_tiles_collider_row>(104, 8,
            (nameof(khaoz_tiles_collider_row.position), 28),
            (nameof(khaoz_tiles_collider_row.orientation), 52),
            (nameof(khaoz_tiles_collider_row.minimum), 68),
            (nameof(khaoz_tiles_collider_row.mesh_first), 92),
            (nameof(khaoz_tiles_collider_row.kind), 100));
        CheckLayout<khaoz_tiles_collider_buffers>(32, 8,
            (nameof(khaoz_tiles_collider_buffers.rows), 0),
            (nameof(khaoz_tiles_collider_buffers.positions), 8),
            (nameof(khaoz_tiles_collider_buffers.indices), 16),
            (nameof(khaoz_tiles_collider_buffers.row_capacity), 24),
            (nameof(khaoz_tiles_collider_buffers.point_capacity), 28));
        CheckLayout<khaoz_tiles_collider_counts>(48, 4,
            (nameof(khaoz_tiles_collider_counts.hash), 16));
        CheckLayout<khaoz_tiles_ground_snapshot_cell>(16, 4,
            (nameof(khaoz_tiles_ground_snapshot_cell.x), 0),
            (nameof(khaoz_tiles_ground_snapshot_cell.z), 4),
            (nameof(khaoz_tiles_ground_snapshot_cell.first), 8),
            (nameof(khaoz_tiles_ground_snapshot_cell.count), 12));
        CheckLayout<khaoz_tiles_ground_snapshot_triangle>(40, 4,
            (nameof(khaoz_tiles_ground_snapshot_triangle.first), 4));
        CheckLayout<khaoz_tiles_ground_snapshot_buffers>(24, 8,
            (nameof(khaoz_tiles_ground_snapshot_buffers.cells), 0),
            (nameof(khaoz_tiles_ground_snapshot_buffers.triangles), 8),
            (nameof(khaoz_tiles_ground_snapshot_buffers.cell_capacity), 16),
            (nameof(khaoz_tiles_ground_snapshot_buffers.triangle_capacity), 20));
        CheckLayout<khaoz_tiles_ground_snapshot_counts>(88, 4,
            (nameof(khaoz_tiles_ground_snapshot_counts.fingerprint), 24),
            (nameof(khaoz_tiles_ground_snapshot_counts.content_id), 56));
    }
}
