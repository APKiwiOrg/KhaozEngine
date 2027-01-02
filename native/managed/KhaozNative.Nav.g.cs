using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal partial struct khaoz_nav_vector
{
    public float x;

    public float y;

    public float z;
}

internal unsafe partial struct khaoz_nav_layer
{
    [NativeTypeName("int32_t")]
    public int width;

    [NativeTypeName("int32_t")]
    public int height;

    public float cell_size;

    public float origin_x;

    public float origin_z;

    public float yaw_radians;

    public float y_min;

    public float y_max;

    public float cell_yaw_cosine;

    public float cell_yaw_sine;

    public double box_yaw_cosine;

    public double box_yaw_sine;

    [NativeTypeName("const uint16_t *")]
    public ushort* clearance;

    [NativeTypeName("const float *")]
    public float* surface_heights;

    [NativeTypeName("const float *")]
    public float* resting_heights;

    [NativeTypeName("const uint8_t *")]
    public byte* accepted;

    [NativeTypeName("const uint8_t *")]
    public byte* exits;
}

internal enum khaoz_nav_link_kind
{
    KHAOZ_NAV_LINK_STAIR = 0,
    KHAOZ_NAV_LINK_HOP = 1,
    KHAOZ_NAV_LINK_DROP = 2,
}

internal partial struct khaoz_nav_link
{
    [NativeTypeName("int32_t")]
    public int from_layer;

    [NativeTypeName("int32_t")]
    public int from_x;

    [NativeTypeName("int32_t")]
    public int from_z;

    [NativeTypeName("int32_t")]
    public int to_layer;

    [NativeTypeName("int32_t")]
    public int to_x;

    [NativeTypeName("int32_t")]
    public int to_z;

    public float cost;

    [NativeTypeName("uint32_t")]
    public uint areas;

    [NativeTypeName("uint8_t")]
    public byte kind;

    [NativeTypeName("uint8_t")]
    public byte terrain;

    [NativeTypeName("uint8_t[6]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(6)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_nav_surface
{
    public float height;

    public float headroom;

    [NativeTypeName("uint32_t")]
    public uint areas;
}

internal unsafe partial struct khaoz_nav_columns
{
    [NativeTypeName("const uint32_t *")]
    public uint* starts;

    [NativeTypeName("const khaoz_nav_surface *")]
    public khaoz_nav_surface* surfaces;

    [NativeTypeName("int32_t")]
    public int width;

    [NativeTypeName("int32_t")]
    public int height;

    public float min_x;

    public float min_z;

    public float max_x;

    public float max_z;

    public float cell_size;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_nav_body
{
    public double radius;

    public double height;

    public double surface_reach;

    public double step;

    [NativeTypeName("uint32_t")]
    public uint required_areas;

    [NativeTypeName("uint32_t")]
    public uint excluded_areas;

    [NativeTypeName("uint8_t")]
    public byte checks_headroom;

    [NativeTypeName("uint8_t[7]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(7)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal unsafe partial struct khaoz_nav_map_desc
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("const khaoz_nav_layer *")]
    public khaoz_nav_layer* layers;

    [NativeTypeName("const khaoz_nav_link *")]
    public khaoz_nav_link* links;

    public khaoz_nav_columns columns;

    public khaoz_nav_body body;

    [NativeTypeName("uint32_t")]
    public uint layer_count;

    [NativeTypeName("uint32_t")]
    public uint link_count;
}

internal partial struct khaoz_nav_cell
{
    [NativeTypeName("int32_t")]
    public int layer;

    [NativeTypeName("int32_t")]
    public int x;

    [NativeTypeName("int32_t")]
    public int z;

    public khaoz_nav_vector feet;
}

internal enum khaoz_nav_goal_kind
{
    KHAOZ_NAV_GOAL_POINT = 0,
    KHAOZ_NAV_GOAL_CAPSULE = 1,
    KHAOZ_NAV_GOAL_BOX = 2,
    KHAOZ_NAV_GOAL_REACH_POINT = 3,
    KHAOZ_NAV_GOAL_CELLS = 4,
}

internal partial struct khaoz_nav_goal
{
    public khaoz_nav_vector anchor;

    public float extent;

    public khaoz_nav_vector target;

    public float target_radius;

    public khaoz_nav_vector target_half_extents;

    public float target_half_height;

    public double yaw_cosine;

    public double yaw_sine;

    public float range;

    public float body_radius;

    public float body_half_height;

    [NativeTypeName("uint32_t")]
    public uint first_cell;

    [NativeTypeName("uint32_t")]
    public uint cell_count;

    [NativeTypeName("uint8_t")]
    public byte kind;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal enum khaoz_nav_state
{
    KHAOZ_NAV_STATE_READY = 0,
    KHAOZ_NAV_STATE_WORK_LIMIT = 1,
    KHAOZ_NAV_STATE_ROUTE_ROOM = 3,
    KHAOZ_NAV_STATE_REFUSED = 4,
    KHAOZ_NAV_STATE_MISSING_BLOCK = 5,
    KHAOZ_NAV_STATE_CHANGED = 6,
    KHAOZ_NAV_STATE_BLOCK_LIMIT = 7,
}

internal enum khaoz_nav_status
{
    KHAOZ_NAV_STATUS_COMPLETE = 0,
    KHAOZ_NAV_STATUS_PARTIAL = 1,
    KHAOZ_NAV_STATUS_UNREACHABLE = 2,
}

internal enum khaoz_nav_reason
{
    KHAOZ_NAV_REASON_NONE = 0,
    KHAOZ_NAV_REASON_SEARCH = 1,
    KHAOZ_NAV_REASON_SEARCH_BUSY = 2,
    KHAOZ_NAV_REASON_NOTHING_TO_RESUME = 3,
    KHAOZ_NAV_REASON_VIEW = 4,
    KHAOZ_NAV_REASON_MAP = 5,
    KHAOZ_NAV_REASON_QUESTION = 6,
    KHAOZ_NAV_REASON_RADIUS = 7,
    KHAOZ_NAV_REASON_GOAL = 8,
    KHAOZ_NAV_REASON_CELLS = 9,
    KHAOZ_NAV_REASON_BLOCK = 10,
}

internal partial struct khaoz_nav_question
{
    [NativeTypeName("khaoz_worldstore_token")]
    public ulong view;

    [NativeTypeName("khaoz_worldstore_token")]
    public ulong search;

    public khaoz_nav_vector start;

    public float radius;

    public khaoz_nav_goal goal;

    public float snap_radius;

    [NativeTypeName("uint32_t")]
    public uint cell_limit;

    [NativeTypeName("uint32_t")]
    public uint work_limit;

    [NativeTypeName("uint8_t")]
    public byte resume;

    [NativeTypeName("uint8_t")]
    public byte walk_only;

    [NativeTypeName("uint8_t")]
    public byte straighten;

    [NativeTypeName("uint8_t")]
    public byte reserved;
}

internal enum khaoz_nav_waypoint_kind
{
    KHAOZ_NAV_WAYPOINT_WALK = 0,
    KHAOZ_NAV_WAYPOINT_HOP = 1,
    KHAOZ_NAV_WAYPOINT_DROP = 2,
}

internal partial struct khaoz_nav_waypoint
{
    public float x;

    public float z;

    [NativeTypeName("int32_t")]
    public int layer;

    [NativeTypeName("uint32_t")]
    public uint kind;
}

internal partial struct khaoz_nav_answer
{
    public double price;

    [NativeTypeName("uint64_t")]
    public ulong work_spent;

    [NativeTypeName("uint32_t")]
    public uint expanded_cells;

    [NativeTypeName("uint32_t")]
    public uint first_waypoint;

    [NativeTypeName("uint32_t")]
    public uint waypoint_count;

    [NativeTypeName("uint32_t")]
    public uint raw_waypoint_count;

    [NativeTypeName("uint32_t")]
    public uint reason;

    [NativeTypeName("uint8_t")]
    public byte state;

    [NativeTypeName("uint8_t")]
    public byte status;

    [NativeTypeName("uint8_t")]
    public byte straightened;

    [NativeTypeName("uint8_t")]
    public byte certified;
}

internal unsafe partial struct khaoz_nav_batch
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("const khaoz_nav_question *")]
    public khaoz_nav_question* questions;

    [NativeTypeName("const khaoz_nav_cell *")]
    public khaoz_nav_cell* cells;

    public khaoz_nav_answer* answers;

    public khaoz_nav_waypoint* waypoints;

    [NativeTypeName("uint32_t")]
    public uint question_count;

    [NativeTypeName("uint32_t")]
    public uint cell_count;

    [NativeTypeName("uint32_t")]
    public uint waypoint_capacity;

    [NativeTypeName("uint32_t")]
    public uint waypoints_needed;
}

internal enum khaoz_nav_verdict
{
    KHAOZ_NAV_VERDICT_NO = 0,
    KHAOZ_NAV_VERDICT_YES = 1,
    KHAOZ_NAV_VERDICT_BLOCK = 2,
    KHAOZ_NAV_VERDICT_UNSURE = 3,
    KHAOZ_NAV_VERDICT_BACK = 4,
}

internal partial struct khaoz_nav_segment
{
    public khaoz_nav_vector from;

    public khaoz_nav_vector to;
}

internal enum khaoz_nav_segment_rule
{
    KHAOZ_NAV_SEGMENT_FOOTPRINT = 0,
    KHAOZ_NAV_SEGMENT_WALK = 1,
    KHAOZ_NAV_SEGMENT_BACK = 2,
}

internal partial struct khaoz_nav_water
{
    [NativeTypeName("uint32_t")]
    public uint column;

    public float height;

    [NativeTypeName("uint32_t")]
    public uint areas;
}

internal partial struct khaoz_nav_square_body
{
    public khaoz_nav_body numbers;

    [NativeTypeName("uint8_t[32]")]
    public _source_e__FixedBuffer source;

    [InlineArray(32)]
    public partial struct _source_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_nav_drop_trial
{
    public float slice_seconds;

    [NativeTypeName("uint32_t")]
    public uint slices;

    [NativeTypeName("uint32_t")]
    public uint live_faces;
}

internal partial struct khaoz_nav_column_box
{
    [NativeTypeName("int32_t")]
    public int x;

    [NativeTypeName("int32_t")]
    public int z;

    [NativeTypeName("int32_t")]
    public int width;

    [NativeTypeName("int32_t")]
    public int height;
}

internal partial struct khaoz_nav_shape_point
{
    public double x;

    public double y;

    public double z;
}

internal enum khaoz_nav_face_kind
{
    KHAOZ_NAV_FACE_TRIANGLE = 0,
    KHAOZ_NAV_FACE_POLYGON = 1,
    KHAOZ_NAV_FACE_SPHERE = 2,
    KHAOZ_NAV_FACE_CAPSULE = 3,
    KHAOZ_NAV_FACE_CYLINDER = 4,
}

internal enum khaoz_nav_face_set
{
    KHAOZ_NAV_FACE_ON_WAY = 1,
    KHAOZ_NAV_FACE_UPPER = 2,
    KHAOZ_NAV_FACE_STEEP = 4,
    KHAOZ_NAV_FACE_LANDING = 8,
    KHAOZ_NAV_FACE_SOURCE = 16,
    KHAOZ_NAV_FACE_TARGET = 32,
}

internal partial struct khaoz_nav_shape_owner
{
    [NativeTypeName("uint32_t")]
    public uint world_bytes;

    [NativeTypeName("uint32_t")]
    public uint local_bytes;
}

internal partial struct khaoz_nav_descent_face
{
    [NativeTypeName("int64_t")]
    public long address;

    [NativeTypeName("int32_t")]
    public int part;

    [NativeTypeName("int32_t")]
    public int leaf;

    [NativeTypeName("int32_t")]
    public int feature;

    public float drift;

    [NativeTypeName("uint32_t")]
    public uint first_point;

    [NativeTypeName("uint32_t")]
    public uint point_count;

    public khaoz_nav_vector position;

    [NativeTypeName("float[4]")]
    public _rotation_e__FixedBuffer rotation;

    public float radius;

    public float half_length;

    [NativeTypeName("uint32_t")]
    public uint owner;

    [NativeTypeName("uint32_t")]
    public uint installed_owner;

    [NativeTypeName("uint8_t")]
    public byte kind;

    [NativeTypeName("uint8_t")]
    public byte ground;

    [NativeTypeName("uint8_t")]
    public byte sets;

    [NativeTypeName("uint8_t")]
    public byte reserved;

    [InlineArray(4)]
    public partial struct _rotation_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_nav_descent
{
    [NativeTypeName("int32_t")]
    public int from_layer;

    [NativeTypeName("int32_t")]
    public int from_x;

    [NativeTypeName("int32_t")]
    public int from_z;

    [NativeTypeName("int32_t")]
    public int to_layer;

    [NativeTypeName("int32_t")]
    public int to_x;

    [NativeTypeName("int32_t")]
    public int to_z;

    public khaoz_nav_column_box way;

    [NativeTypeName("uint32_t")]
    public uint first_face;

    [NativeTypeName("uint32_t")]
    public uint face_count;

    [NativeTypeName("uint32_t")]
    public uint first_fringe;
}

internal unsafe partial struct khaoz_nav_descents
{
    [NativeTypeName("const khaoz_nav_descent *")]
    public khaoz_nav_descent* drops;

    [NativeTypeName("const khaoz_nav_descent_face *")]
    public khaoz_nav_descent_face* faces;

    [NativeTypeName("const khaoz_nav_shape_point *")]
    public khaoz_nav_shape_point* points;

    [NativeTypeName("const khaoz_nav_shape_owner *")]
    public khaoz_nav_shape_owner* owners;

    [NativeTypeName("const uint8_t *")]
    public byte* names;

    [NativeTypeName("const uint8_t *")]
    public byte* fringe;

    [NativeTypeName("uint32_t")]
    public uint drop_count;

    [NativeTypeName("uint32_t")]
    public uint face_count;

    [NativeTypeName("uint32_t")]
    public uint point_count;

    [NativeTypeName("uint32_t")]
    public uint owner_count;

    [NativeTypeName("uint32_t")]
    public uint name_bytes;

    [NativeTypeName("uint32_t")]
    public uint fringe_bytes;

    [NativeTypeName("uint32_t")]
    public uint drifted;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_nav_world_edge
{
    public float min_x;

    public float min_z;

    public float max_x;

    public float max_z;
}

internal unsafe partial struct khaoz_nav_square_desc
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("const khaoz_worldstore_token *")]
    public ulong* maps;

    [NativeTypeName("const khaoz_nav_square_body *")]
    public khaoz_nav_square_body* bodies;

    [NativeTypeName("const khaoz_nav_drop_trial *")]
    public khaoz_nav_drop_trial* trials;

    [NativeTypeName("const khaoz_nav_descents *")]
    public khaoz_nav_descents* descents;

    public khaoz_nav_columns ground;

    [NativeTypeName("const khaoz_nav_water *")]
    public khaoz_nav_water* water;

    [NativeTypeName("uint32_t")]
    public uint body_count;

    [NativeTypeName("uint32_t")]
    public uint water_count;

    [NativeTypeName("int32_t")]
    public int square_x;

    [NativeTypeName("int32_t")]
    public int square_z;

    [NativeTypeName("int32_t")]
    public int first_x;

    [NativeTypeName("int32_t")]
    public int first_z;

    public khaoz_nav_world_edge edge;

    [NativeTypeName("uint32_t")]
    public uint rules;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal unsafe partial struct khaoz_nav_square_expected
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("const khaoz_nav_square_body *")]
    public khaoz_nav_square_body* bodies;

    [NativeTypeName("uint32_t")]
    public uint body_count;

    [NativeTypeName("int32_t")]
    public int square_x;

    [NativeTypeName("int32_t")]
    public int square_z;

    [NativeTypeName("uint32_t")]
    public uint rules;

    public float cell_size;

    public float origin_x;

    public float origin_z;

    public khaoz_nav_world_edge edge;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal enum khaoz_nav_piece_reason
{
    KHAOZ_NAV_PIECE_REASON_NONE = 0,
    KHAOZ_NAV_PIECE_REASON_SIZE = 1,
    KHAOZ_NAV_PIECE_REASON_MAGIC = 2,
    KHAOZ_NAV_PIECE_REASON_VERSION = 3,
    KHAOZ_NAV_PIECE_REASON_DAMAGED = 4,
    KHAOZ_NAV_PIECE_REASON_SQUARE = 5,
    KHAOZ_NAV_PIECE_REASON_FRAME = 6,
    KHAOZ_NAV_PIECE_REASON_RULES = 7,
    KHAOZ_NAV_PIECE_REASON_BODY = 8,
    KHAOZ_NAV_PIECE_REASON_LENGTH = 9,
    KHAOZ_NAV_PIECE_REASON_COUNT = 10,
    KHAOZ_NAV_PIECE_REASON_ORDER = 11,
    KHAOZ_NAV_PIECE_REASON_VALUE = 12,
    KHAOZ_NAV_PIECE_REASON_REACH = 13,
    KHAOZ_NAV_PIECE_REASON_LAYER = 14,
    KHAOZ_NAV_PIECE_REASON_PRICE = 15,
    KHAOZ_NAV_PIECE_REASON_CELL = 16,
    KHAOZ_NAV_PIECE_REASON_DIGEST = 17,
    KHAOZ_NAV_PIECE_REASON_RELIED = 18,
    KHAOZ_NAV_PIECE_REASON_REVISION = 19,
    KHAOZ_NAV_PIECE_REASON_OLD_BLOCKS = 20,
    KHAOZ_NAV_PIECE_REASON_LOW_BODY = 21,
    KHAOZ_NAV_PIECE_REASON_DESCENT = 22,
}

internal enum khaoz_nav_piece_section
{
    KHAOZ_NAV_PIECE_HEAD = 0,
    KHAOZ_NAV_PIECE_BLOCKS = 1,
    KHAOZ_NAV_PIECE_INPUTS = 2,
    KHAOZ_NAV_PIECE_GROUND = 3,
    KHAOZ_NAV_PIECE_BODY = 4,
    KHAOZ_NAV_PIECE_OWN_COLUMNS = 5,
    KHAOZ_NAV_PIECE_DESCENTS = 6,
    KHAOZ_NAV_PIECE_MAP = 7,
}

internal partial struct khaoz_nav_refusal
{
    [NativeTypeName("uint32_t")]
    public uint reason;

    [NativeTypeName("uint32_t")]
    public uint present;

    [NativeTypeName("uint32_t")]
    public uint section;

    [NativeTypeName("uint32_t")]
    public uint body;

    [NativeTypeName("int32_t")]
    public int x;

    [NativeTypeName("int32_t")]
    public int z;
}

internal enum khaoz_nav_rank
{
    KHAOZ_NAV_NO_RANK = 255,
}

internal partial struct khaoz_nav_block_surface
{
    [NativeTypeName("int32_t")]
    public int x;

    [NativeTypeName("int32_t")]
    public int z;

    public float height;

    public float headroom;

    [NativeTypeName("uint32_t")]
    public uint areas;

    public float resting;

    [NativeTypeName("uint8_t")]
    public byte may_stand;

    [NativeTypeName("uint8_t")]
    public byte rank;

    [NativeTypeName("uint8_t")]
    public byte steps;

    [NativeTypeName("uint8_t")]
    public byte refused;

    [NativeTypeName("uint8_t")]
    public byte refused_steps;

    [NativeTypeName("uint8_t")]
    public byte component;

    [NativeTypeName("uint8_t[2]")]
    public _reserved_e__FixedBuffer reserved;

    [NativeTypeName("uint8_t[8]")]
    public _same_layer_e__FixedBuffer same_layer;

    [InlineArray(2)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }

    [InlineArray(8)]
    public partial struct _same_layer_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_nav_block_link
{
    [NativeTypeName("int32_t")]
    public int from_x;

    [NativeTypeName("int32_t")]
    public int from_z;

    [NativeTypeName("int32_t")]
    public int to_x;

    [NativeTypeName("int32_t")]
    public int to_z;

    public float landing;

    public float price;

    [NativeTypeName("uint32_t")]
    public uint areas;

    [NativeTypeName("uint8_t")]
    public byte from_rank;

    [NativeTypeName("uint8_t")]
    public byte to_rank;

    [NativeTypeName("uint8_t")]
    public byte kind;

    [NativeTypeName("uint8_t")]
    public byte terrain;

    [NativeTypeName("uint8_t")]
    public byte refused;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal unsafe partial struct khaoz_nav_block_rows
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    public khaoz_nav_block_surface* surfaces;

    public khaoz_nav_block_link* links;

    public khaoz_nav_water* water;

    [NativeTypeName("uint32_t")]
    public uint surface_capacity;

    [NativeTypeName("uint32_t")]
    public uint link_capacity;

    [NativeTypeName("uint32_t")]
    public uint water_capacity;

    [NativeTypeName("uint32_t")]
    public uint surfaces_needed;

    [NativeTypeName("uint32_t")]
    public uint links_needed;

    [NativeTypeName("uint32_t")]
    public uint water_needed;
}

internal partial struct khaoz_nav_world_square
{
    [NativeTypeName("int32_t")]
    public int x;

    [NativeTypeName("int32_t")]
    public int z;
}

internal partial struct khaoz_nav_block_place
{
    [NativeTypeName("int32_t")]
    public int x;

    [NativeTypeName("int32_t")]
    public int z;
}

internal partial struct khaoz_nav_block_need
{
    public khaoz_nav_block_place block;

    [NativeTypeName("uint32_t")]
    public uint present;
}

internal partial struct khaoz_nav_world_verdict
{
    public khaoz_nav_block_need need;

    [NativeTypeName("uint8_t")]
    public byte verdict;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_nav_old_blocks
{
    [NativeTypeName("uint64_t")]
    public ulong bytes;

    [NativeTypeName("uint64_t")]
    public ulong blocks;

    [NativeTypeName("uint64_t")]
    public ulong searches;

    [NativeTypeName("uint64_t")]
    public ulong routes;

    [NativeTypeName("uint64_t")]
    public ulong drops;

    [NativeTypeName("uint64_t")]
    public ulong waiting_changes;

    [NativeTypeName("uint64_t")]
    public ulong deferred_bytes;
}

internal unsafe partial struct khaoz_nav_world_desc
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("const khaoz_nav_square_body *")]
    public khaoz_nav_square_body* bodies;

    [NativeTypeName("const khaoz_nav_world_square *")]
    public khaoz_nav_world_square* squares;

    [NativeTypeName("const khaoz_worldstore_token *")]
    public ulong* blocks;

    [NativeTypeName("uint32_t")]
    public uint body_count;

    [NativeTypeName("uint32_t")]
    public uint square_count;

    [NativeTypeName("uint32_t")]
    public uint block_count;

    [NativeTypeName("uint32_t")]
    public uint rules;

    public float cell_size;

    public float origin_x;

    public float origin_z;

    public khaoz_nav_world_edge edge;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [NativeTypeName("khaoz_worldstore_token")]
    public ulong budget;
}

internal partial struct khaoz_nav_stand
{
    [NativeTypeName("int32_t")]
    public int x;

    [NativeTypeName("int32_t")]
    public int z;

    [NativeTypeName("uint32_t")]
    public uint rank;
}

internal partial struct khaoz_nav_waypoint_stand
{
    public khaoz_nav_stand stand;

    [NativeTypeName("uint32_t")]
    public uint new_level;
}

internal unsafe partial struct khaoz_nav_world_question
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    public khaoz_nav_question question;

    [NativeTypeName("const khaoz_nav_cell *")]
    public khaoz_nav_cell* cells;

    public khaoz_nav_waypoint* waypoints;

    public khaoz_nav_waypoint_stand* stands;

    [NativeTypeName("uint32_t")]
    public uint cell_count;

    [NativeTypeName("uint32_t")]
    public uint waypoint_capacity;

    [NativeTypeName("uint32_t")]
    public uint block_limit;

    [NativeTypeName("uint8_t")]
    public byte close_missing;

    [NativeTypeName("uint8_t")]
    public byte keep_route;

    [NativeTypeName("uint8_t[2]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(2)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_nav_world_answer
{
    public khaoz_nav_answer answer;

    public khaoz_nav_block_place missing;

    [NativeTypeName("khaoz_worldstore_token")]
    public ulong route;

    [NativeTypeName("uint8_t")]
    public byte used_closed;

    [NativeTypeName("uint8_t[7]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(7)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal enum khaoz_nav_drop_kind
{
    KHAOZ_NAV_DROP_NONE = 0,
    KHAOZ_NAV_DROP_EDGE = 1,
    KHAOZ_NAV_DROP_SLOPE = 2,
}

internal unsafe partial struct khaoz_nav_descent_rows
{
    public khaoz_nav_descent_face* faces;

    public khaoz_nav_shape_point* points;

    public khaoz_nav_shape_owner* owners;

    [NativeTypeName("uint8_t *")]
    public byte* names;

    [NativeTypeName("uint8_t *")]
    public byte* fringe;

    [NativeTypeName("uint32_t")]
    public uint face_capacity;

    [NativeTypeName("uint32_t")]
    public uint point_capacity;

    [NativeTypeName("uint32_t")]
    public uint owner_capacity;

    [NativeTypeName("uint32_t")]
    public uint name_capacity;

    [NativeTypeName("uint32_t")]
    public uint fringe_capacity;

    [NativeTypeName("uint32_t")]
    public uint faces_needed;

    [NativeTypeName("uint32_t")]
    public uint points_needed;

    [NativeTypeName("uint32_t")]
    public uint owners_needed;

    [NativeTypeName("uint32_t")]
    public uint names_needed;

    [NativeTypeName("uint32_t")]
    public uint fringe_needed;

    public khaoz_nav_column_box way;

    [NativeTypeName("uint32_t")]
    public uint drifted;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal unsafe partial struct khaoz_nav_drop_rows
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    public khaoz_nav_stand from;

    public khaoz_nav_stand to;

    [NativeTypeName("uint32_t")]
    public uint close_missing;

    [NativeTypeName("uint32_t")]
    public uint start_capacity;

    [NativeTypeName("uint32_t")]
    public uint surface_capacity;

    [NativeTypeName("uint32_t *")]
    public uint* starts;

    public khaoz_nav_surface* surfaces;

    public khaoz_nav_world_verdict verdict;

    [NativeTypeName("uint32_t")]
    public uint kind;

    public khaoz_nav_vector from_feet;

    public khaoz_nav_vector to_feet;

    public khaoz_nav_drop_trial trial;

    public khaoz_nav_column_box from_ground;

    public khaoz_nav_column_box to_ground;

    [NativeTypeName("uint32_t")]
    public uint starts_needed;

    [NativeTypeName("uint32_t")]
    public uint surfaces_needed;

    public khaoz_nav_descent_rows descent;
}

internal partial struct khaoz_nav_leg_body
{
    public khaoz_nav_stand from;

    public float begin_x;

    public float begin_z;

    public khaoz_nav_waypoint_stand to;

    public khaoz_nav_vector feet;

    [NativeTypeName("uint8_t")]
    public byte close_missing;

    [NativeTypeName("uint8_t[3]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(3)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_nav_rest_point
{
    public float x;

    public float z;

    public khaoz_nav_stand stand;
}

internal enum khaoz_nav_rest_state
{
    KHAOZ_NAV_REST_NONE = 0,
    KHAOZ_NAV_REST_FOUND = 1,
    KHAOZ_NAV_REST_BLOCK = 2,
}

internal partial struct khaoz_nav_rest
{
    public khaoz_nav_stand stand;

    public float height;

    public float water_depth;

    [NativeTypeName("uint32_t")]
    public uint state;

    public khaoz_nav_block_place missing;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_map_create([NativeTypeName("const khaoz_nav_map_desc *")] khaoz_nav_map_desc* desc, [NativeTypeName("khaoz_worldstore_token *")] ulong* map);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_map_release([NativeTypeName("khaoz_worldstore_token")] ulong map);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_map_exclude([NativeTypeName("khaoz_worldstore_token")] ulong map, [NativeTypeName("uint32_t")] uint areas, [NativeTypeName("khaoz_worldstore_token *")] ulong* view);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_search_create([NativeTypeName("khaoz_worldstore_token *")] ulong* search);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_search_release([NativeTypeName("khaoz_worldstore_token")] ulong search);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_find_paths(khaoz_nav_batch* batch);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_find_starts([NativeTypeName("khaoz_worldstore_token")] ulong view, [NativeTypeName("const khaoz_nav_vector *")] khaoz_nav_vector* feet, [NativeTypeName("uint32_t")] uint count, float radius, float snap_radius, khaoz_nav_cell* cells, [NativeTypeName("uint8_t *")] byte* admitted);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_check_segments([NativeTypeName("khaoz_worldstore_token")] ulong view, [NativeTypeName("uint32_t")] uint rule, [NativeTypeName("const khaoz_nav_segment *")] khaoz_nav_segment* segments, [NativeTypeName("uint32_t")] uint count, [NativeTypeName("uint8_t *")] byte* allowed);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_list_cells([NativeTypeName("khaoz_worldstore_token")] ulong view, khaoz_nav_vector anchor, float extent, khaoz_nav_cell* cells, [NativeTypeName("uint32_t")] uint capacity, [NativeTypeName("uint32_t *")] uint* needed);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_read_columns([NativeTypeName("khaoz_worldstore_token")] ulong view, [NativeTypeName("int32_t")] int x, [NativeTypeName("int32_t")] int z, [NativeTypeName("int32_t")] int width, [NativeTypeName("int32_t")] int height, [NativeTypeName("uint32_t *")] uint* starts, khaoz_nav_surface* surfaces, [NativeTypeName("uint32_t")] uint capacity, [NativeTypeName("uint32_t *")] uint* needed);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_square_write([NativeTypeName("const khaoz_nav_square_desc *")] khaoz_nav_square_desc* desc, [NativeTypeName("uint8_t *")] byte* bytes, [NativeTypeName("uint64_t")] ulong capacity, [NativeTypeName("uint64_t *")] ulong* needed, khaoz_nav_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_square_read([NativeTypeName("const uint8_t *")] byte* bytes, [NativeTypeName("uint64_t")] ulong count, [NativeTypeName("const khaoz_nav_square_expected *")] khaoz_nav_square_expected* expected, [NativeTypeName("uint32_t")] uint chosen, [NativeTypeName("khaoz_worldstore_token *")] ulong* blocks, khaoz_nav_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_blocks_release([NativeTypeName("khaoz_worldstore_token")] ulong blocks);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_blocks_facts([NativeTypeName("khaoz_worldstore_token")] ulong blocks, [NativeTypeName("uint32_t")] uint block, [NativeTypeName("uint32_t")] uint body, [NativeTypeName("uint32_t")] uint exclusions, khaoz_nav_block_rows* rows);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_world_find_starts([NativeTypeName("khaoz_worldstore_token")] ulong view, [NativeTypeName("const khaoz_nav_vector *")] khaoz_nav_vector* feet, [NativeTypeName("uint32_t")] uint count, khaoz_nav_cell* cells, khaoz_nav_world_verdict* admitted);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_world_check_segments([NativeTypeName("khaoz_worldstore_token")] ulong view, [NativeTypeName("uint32_t")] uint rule, [NativeTypeName("const khaoz_nav_segment *")] khaoz_nav_segment* segments, [NativeTypeName("uint32_t")] uint count, khaoz_nav_world_verdict* allowed);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_world_list_cells([NativeTypeName("khaoz_worldstore_token")] ulong view, khaoz_nav_vector anchor, float extent, khaoz_nav_cell* cells, [NativeTypeName("uint32_t")] uint capacity, [NativeTypeName("uint32_t *")] uint* needed, khaoz_nav_block_need* missing);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_world_read_columns([NativeTypeName("khaoz_worldstore_token")] ulong view, [NativeTypeName("int32_t")] int x, [NativeTypeName("int32_t")] int z, [NativeTypeName("int32_t")] int width, [NativeTypeName("int32_t")] int height, [NativeTypeName("uint32_t *")] uint* starts, khaoz_nav_surface* surfaces, [NativeTypeName("uint32_t")] uint capacity, [NativeTypeName("uint32_t *")] uint* needed, khaoz_nav_block_need* missing);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_world_budget_create([NativeTypeName("uint64_t")] ulong bytes, [NativeTypeName("khaoz_worldstore_token *")] ulong* budget);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_world_budget_counts([NativeTypeName("khaoz_worldstore_token")] ulong budget, khaoz_nav_old_blocks* counts);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_world_budget_drain([NativeTypeName("khaoz_worldstore_token")] ulong budget);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_world_budget_release([NativeTypeName("khaoz_worldstore_token")] ulong budget);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_world_create([NativeTypeName("const khaoz_nav_world_desc *")] khaoz_nav_world_desc* desc, [NativeTypeName("khaoz_worldstore_token *")] ulong* world, khaoz_nav_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_world_change([NativeTypeName("khaoz_worldstore_token")] ulong world, [NativeTypeName("const khaoz_worldstore_token *")] ulong* blocks, [NativeTypeName("uint32_t")] uint count, [NativeTypeName("const khaoz_nav_block_place *")] khaoz_nav_block_place* remove, [NativeTypeName("uint32_t")] uint remove_count, khaoz_nav_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_world_view([NativeTypeName("khaoz_worldstore_token")] ulong world, [NativeTypeName("uint32_t")] uint body, [NativeTypeName("uint32_t")] uint areas, [NativeTypeName("khaoz_worldstore_token *")] ulong* view);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_world_release([NativeTypeName("khaoz_worldstore_token")] ulong world);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_find_paths_on_stands(khaoz_nav_batch* batch, khaoz_nav_waypoint_stand* stands);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_world_path([NativeTypeName("const khaoz_nav_world_question *")] khaoz_nav_world_question* question, khaoz_nav_world_answer* answer);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_route_step([NativeTypeName("khaoz_worldstore_token")] ulong route, [NativeTypeName("uint8_t *")] byte* newest);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_route_release([NativeTypeName("khaoz_worldstore_token")] ulong route);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_world_read_drop([NativeTypeName("khaoz_worldstore_token")] ulong view, khaoz_nav_drop_rows* rows);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_drop_hold([NativeTypeName("khaoz_worldstore_token")] ulong route, [NativeTypeName("const khaoz_nav_block_place *")] khaoz_nav_block_place* places, [NativeTypeName("uint32_t")] uint count, [NativeTypeName("khaoz_worldstore_token *")] ulong* drop);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_drop_release([NativeTypeName("khaoz_worldstore_token")] ulong drop);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_world_check_levels([NativeTypeName("khaoz_worldstore_token")] ulong view, [NativeTypeName("const khaoz_nav_leg_body *")] khaoz_nav_leg_body* bodies, [NativeTypeName("uint32_t")] uint count, khaoz_nav_world_verdict* on_level);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_world_stands_under([NativeTypeName("khaoz_worldstore_token")] ulong view, [NativeTypeName("const khaoz_nav_vector *")] khaoz_nav_vector* feet, [NativeTypeName("uint32_t")] uint count, khaoz_nav_stand* stands, khaoz_nav_world_verdict* found);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_rest_heights([NativeTypeName("khaoz_worldstore_token")] ulong world, [NativeTypeName("const khaoz_nav_rest_point *")] khaoz_nav_rest_point* points, [NativeTypeName("uint32_t")] uint count, khaoz_nav_rest* rests);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_find_rests([NativeTypeName("khaoz_worldstore_token")] ulong world, [NativeTypeName("const khaoz_nav_vector *")] khaoz_nav_vector* points, [NativeTypeName("uint32_t")] uint count, khaoz_nav_rest* rests, [NativeTypeName("uint8_t *")] byte* admitted);

    [NativeTypeName("#define KHAOZ_NAV_DEFAULT_OLD_BLOCK_BYTES 33554432u")]
    public const uint KHAOZ_NAV_DEFAULT_OLD_BLOCK_BYTES = 33554432U;

    [NativeTypeName("#define KHAOZ_NAV_DEFAULT_BLOCK_LIMIT 256u")]
    public const uint KHAOZ_NAV_DEFAULT_BLOCK_LIMIT = 256U;

    [NativeTypeName("#define KHAOZ_NAV_MAX_BLOCK_LIMIT 65536u")]
    public const uint KHAOZ_NAV_MAX_BLOCK_LIMIT = 65536U;
}
