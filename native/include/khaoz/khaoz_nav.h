#ifndef KHAOZ_NAV_H
#define KHAOZ_NAV_H

#include "khaoz_worldstore.h"

#ifdef __cplusplus
extern "C" {
#endif

typedef struct khaoz_nav_vector {
    float x;
    float y;
    float z;
} khaoz_nav_vector;

/* Layer arrays are row-major. Cell transforms use the float pair and goal bounds use the double pair. */
typedef struct khaoz_nav_layer {
    int32_t width;
    int32_t height;
    float cell_size;
    float origin_x;
    float origin_z;
    float yaw_radians;
    float y_min;
    float y_max;
    float cell_yaw_cosine;
    float cell_yaw_sine;
    double box_yaw_cosine;
    double box_yaw_sine;
    const uint16_t* clearance;
    const float* surface_heights; /* null for a grid without heights */
    const float* resting_heights; /* null when they are the surface heights */
    const uint8_t* accepted;      /* null with exits for a plain map */
    const uint8_t* exits;
} khaoz_nav_layer;

enum khaoz_nav_link_kind { KHAOZ_NAV_LINK_STAIR = 0, KHAOZ_NAV_LINK_HOP = 1, KHAOZ_NAV_LINK_DROP = 2 };

/* The price is the caller's too. A map with columns tries the links of a cell by kind and then by the Z, X and */
/* height of the target, whatever their order here. The others try them in the order of the list. */
typedef struct khaoz_nav_link {
    int32_t from_layer, from_x, from_z;
    int32_t to_layer, to_x, to_z;
    float cost;
    uint32_t areas; /* areas on the faces that the terrain drop between the link's cells passes */
    uint8_t kind;
    uint8_t terrain; /* a drop over continuous ground joins the link's cells, whatever the link's kind */
    uint8_t reserved[6];
} khaoz_nav_link;

/* A captured surface, ascending in its column. */
typedef struct khaoz_nav_surface {
    float height;
    float headroom;
    uint32_t areas;
} khaoz_nav_surface;

/* The capture that the body's footprint reads. Null for a guarded and a plain map. */
typedef struct khaoz_nav_columns {
    const uint32_t* starts;
    const khaoz_nav_surface* surfaces;
    int32_t width;
    int32_t height;
    float min_x, min_z, max_x, max_z;
    float cell_size;
    uint32_t reserved;
} khaoz_nav_columns;

typedef struct khaoz_nav_body {
    double radius;
    double height;
    double surface_reach;
    double step;
    uint32_t required_areas;
    uint32_t excluded_areas;
    uint8_t checks_headroom;
    uint8_t reserved[7];
} khaoz_nav_body;

/* What the layers and the columns hold makes one of three kinds of map: */
/*   baked    accepted, exits and columns. The baked body and its footprint decide where a question starts and ends. */
/*   guarded  accepted and exits, no columns. The baked radius, the cell of each end, raw routes on cell centres. */
/*   plain    neither. Each question brings its radius and its snap radius, and a point route is pulled tight. */
/* No map mixes accepted layers with plain ones. A baked layer has no yaw. A map without columns may have layers of */
/* different origin, cell size or yaw. Its links may end on a closed cell or cost infinity. No search takes those, */
/* but they bound the price. */
typedef struct khaoz_nav_map_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    const khaoz_nav_layer* layers;
    const khaoz_nav_link* links;
    khaoz_nav_columns columns;
    khaoz_nav_body body;
    uint32_t layer_count;
    uint32_t link_count;
} khaoz_nav_map_desc;

/* Copies everything into pages. The caller's arrays can go after the call. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_map_create(const khaoz_nav_map_desc* desc, khaoz_worldstore_token* map);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_map_release(khaoz_worldstore_token map);

/* Adds exclusions to the input view and returns an independently releasable view of the same map. Needs columns. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_map_exclude(khaoz_worldstore_token map, uint32_t areas,
                                                        khaoz_worldstore_token* view);

typedef struct khaoz_nav_cell {
    int32_t layer;
    int32_t x;
    int32_t z;
    khaoz_nav_vector feet;
} khaoz_nav_cell;

enum khaoz_nav_goal_kind {
    KHAOZ_NAV_GOAL_POINT = 0,       /* the cell under the anchor */
    KHAOZ_NAV_GOAL_CAPSULE = 1,     /* each cell from which the body reaches the target capsule */
    KHAOZ_NAV_GOAL_BOX = 2,         /* each cell from which the body reaches the target box */
    KHAOZ_NAV_GOAL_REACH_POINT = 3, /* each cell from which the body reaches the target point */
    KHAOZ_NAV_GOAL_CELLS = 4        /* cells that the caller has chosen from khaoz_nav_list_cells */
};

/* A reach goal is searched in the square of half side extent around the anchor. The yaw pair turns a box. On a map */
/* without columns chosen cells need the anchor and the extent of their square too, and all layers need heights for */
/* any goal but a point. */
typedef struct khaoz_nav_goal {
    khaoz_nav_vector anchor;
    float extent;
    khaoz_nav_vector target;
    float target_radius;
    khaoz_nav_vector target_half_extents;
    float target_half_height;
    double yaw_cosine;
    double yaw_sine;
    float range;
    float body_radius;
    float body_half_height;
    uint32_t first_cell; /* in the cell list of the batch */
    uint32_t cell_count;
    uint8_t kind;
    uint8_t reserved[3];
} khaoz_nav_goal;

/* A search lives between calls in a workspace that the caller creates once and releases when it is done. It grows */
/* with what its questions need and keeps that storage. One call at a time uses it. A release from another thread */
/* lets the running call finish. A search that stopped at a work limit keeps its map alive until it runs to the */
/* end, starts again or is released. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_search_create(khaoz_worldstore_token* search);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_search_release(khaoz_worldstore_token search);

enum khaoz_nav_state {
    KHAOZ_NAV_STATE_READY = 0,
    KHAOZ_NAV_STATE_WORK_LIMIT = 1, /* stopped, the question waits in the search for a resume */
    KHAOZ_NAV_STATE_ROUTE_ROOM = 3, /* finished, the route waits in the search for a resume with more room */
    KHAOZ_NAV_STATE_REFUSED = 4,
    KHAOZ_NAV_STATE_MISSING_BLOCK = 5, /* a path world question or its found route needs a block */
    KHAOZ_NAV_STATE_CHANGED = 6,       /* a path world question starts again on its next resume */
    KHAOZ_NAV_STATE_BLOCK_LIMIT = 7    /* a path world question reached its limit on distinct blocks */
};
enum khaoz_nav_status { KHAOZ_NAV_STATUS_COMPLETE = 0, KHAOZ_NAV_STATUS_PARTIAL = 1, KHAOZ_NAV_STATUS_UNREACHABLE = 2 };
enum khaoz_nav_reason {
    KHAOZ_NAV_REASON_NONE = 0,
    KHAOZ_NAV_REASON_SEARCH = 1,            /* the token names no live search */
    KHAOZ_NAV_REASON_SEARCH_BUSY = 2,       /* another call is using the search, or the loader takes an old list */
                                            /* from it. Repeat the call */
    KHAOZ_NAV_REASON_NOTHING_TO_RESUME = 3, /* the search holds no question */
    KHAOZ_NAV_REASON_VIEW = 4,              /* the token names no live view */
    KHAOZ_NAV_REASON_MAP = 5,               /* columns over layers of different frames, or straighten without columns */
    KHAOZ_NAV_REASON_QUESTION = 6,          /* a flag above one or a reserved byte that is not zero */
    KHAOZ_NAV_REASON_RADIUS = 7,            /* the radius is not the baked body's, a plain map takes any */
    KHAOZ_NAV_REASON_GOAL = 8,              /* not a goal, or a reach goal over a layer without heights */
    KHAOZ_NAV_REASON_CELLS = 9,             /* a range outside the list, a cell that is not open or is named twice, */
                                            /* or one outside the goal's square on a map without columns */
    KHAOZ_NAV_REASON_BLOCK = 10             /* it takes a block of a path world that exists and is not loaded */
};

typedef struct khaoz_nav_question {
    khaoz_worldstore_token view;
    khaoz_worldstore_token search;
    khaoz_nav_vector start;
    float radius;
    khaoz_nav_goal goal;
    float snap_radius;   /* how far a plain map moves an end to an open cell. The others keep to the end's own cell */
    uint32_t cell_limit; /* the most cells the search expands */
    uint32_t work_limit; /* work units for this call, zero runs to the end. The first step runs even if it costs more */
    uint8_t resume;      /* goes on with the held question, only search and work_limit are read beside the flags */
    uint8_t walk_only;
    uint8_t straighten; /* by the walk rule over the columns */
    uint8_t reserved;
} khaoz_nav_question;

enum khaoz_nav_waypoint_kind { KHAOZ_NAV_WAYPOINT_WALK = 0, KHAOZ_NAV_WAYPOINT_HOP = 1, KHAOZ_NAV_WAYPOINT_DROP = 2 };

typedef struct khaoz_nav_waypoint {
    float x;
    float z;
    int32_t layer;
    uint32_t kind;
} khaoz_nav_waypoint;

/* Before READY or ROUTE_ROOM only state, reason and work_spent mean something. With ROUTE_ROOM no waypoint is */
/* written and waypoint_count is the room that the route needs. */
typedef struct khaoz_nav_answer {
    double price;        /* of the found cells in metres, or the length of a line of sight that needed no search */
    uint64_t work_spent; /* in this call */
    uint32_t expanded_cells;
    uint32_t first_waypoint;
    uint32_t waypoint_count;
    uint32_t raw_waypoint_count; /* before straightening or the pull of a plain map */
    uint32_t reason;
    uint8_t state;
    uint8_t status;
    uint8_t straightened; /* a waypoint was dropped */
    uint8_t certified;    /* proven unreachable without a search */
} khaoz_nav_answer;

typedef struct khaoz_nav_batch {
    uint32_t byte_size;
    uint32_t abi_version;
    const khaoz_nav_question* questions;
    const khaoz_nav_cell* cells;
    khaoz_nav_answer* answers; /* one for each question, in the same order */
    khaoz_nav_waypoint* waypoints;
    uint32_t question_count;
    uint32_t cell_count;
    uint32_t waypoint_capacity;
    uint32_t waypoints_needed; /* the room for the routes of all READY and ROUTE_ROOM answers of this call */
} khaoz_nav_batch;

/* Runs the questions in order. A question starts its search or goes on with what the search holds. A search holds */
/* one question, and a new start gives up the one before it, also within a batch. So only the last question that a */
/* search was given can be resumed, and questions that may stop or lack room need a search each. A refused question */
/* leaves its search as it was, except a BLOCK and a GOAL or CELLS that only the search finds, which give it up. A */
/* start or a point goal where the body may not stand, or that finds no open cell, is no refusal. It answers READY */
/* with UNREACHABLE. */
/* A point question on a plain map also pays 2 units for each cell that a line of sight tests, before the search and */
/* in the pull, 3 for each line that the pull tries and 1 for each cell of its runs. */
/* A call that returns an error for its batch has written nothing, except when memory runs out. Then no answer */
/* counts, and the search that was running has given up its question. */
/* A batch resumes only its own questions. Over a path world, REFUSED with reason BLOCK, CHANGED and BLOCK_LIMIT */
/* end the question. Start it again after loading the needed blocks, after the change or with a larger limit. */
/* Use khaoz_nav_world_path when the question needs to name and wait for a missing block. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_find_paths(khaoz_nav_batch* batch);

/* The byte that a question about a place or a line is answered with. On a map it is never BLOCK. */
enum khaoz_nav_verdict {
    KHAOZ_NAV_VERDICT_NO = 0,
    KHAOZ_NAV_VERDICT_YES = 1,
    KHAOZ_NAV_VERDICT_BLOCK = 2,  /* it takes a block of a path world that exists and is not loaded */
    KHAOZ_NAV_VERDICT_UNSURE = 3, /* only about the level of a leg: nothing where the feet are says it */
    KHAOZ_NAV_VERDICT_BACK = 4    /* only about a start: near an edge, from where the body first goes back */
};

/* For each point the cell in which a search from there would start and whether the body may stand there. Without a */
/* start cell the row is layer, x and z of -1. A route starts only where admitted is YES or BACK. Only a plain map */
/* reads the two radii, which are those of the question. Without columns admitted says that there is a start cell. */
/* BACK is the answer for a body that no stand admits because it hangs over an edge. The cell is then the nearest */
/* stand to which it can go back in a straight line, and its route is that stand and the route from there. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_find_starts(khaoz_worldstore_token view, const khaoz_nav_vector* feet,
                                                        uint32_t count, float radius, float snap_radius,
                                                        khaoz_nav_cell* cells, uint8_t* admitted);

/* The rule of a body that already follows a route, and of the bake's proofs. */
typedef struct khaoz_nav_segment {
    khaoz_nav_vector from;
    khaoz_nav_vector to;
} khaoz_nav_segment;
enum khaoz_nav_segment_rule {
    KHAOZ_NAV_SEGMENT_FOOTPRINT = 0, /* the columns alone, a point when both ends are equal */
    KHAOZ_NAV_SEGMENT_WALK = 1,      /* the columns and each crossed step */
    KHAOZ_NAV_SEGMENT_BACK = 2       /* a step of a body whose start is BACK: no farther from its stand, close to the */
    /* line there and no more than a step of height down. From its end the body still goes back there, or to a stand */
    /* that is at least a centimetre nearer, or can walk there. Never from where it may stand */
};
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_check_segments(khaoz_worldstore_token view, uint32_t rule,
                                                           const khaoz_nav_segment* segments, uint32_t count,
                                                           uint8_t* allowed);

/* Accepted cells whose feet lie in the square around the anchor, ordered by layer, Z and X. A plain map measures */
/* them against its body's radius, so a map that is asked with several radii is made with the smallest. */
/* With insufficient capacity, only needed is written. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_list_cells(khaoz_worldstore_token view, khaoz_nav_vector anchor,
                                                       float extent, khaoz_nav_cell* cells, uint32_t capacity,
                                                       uint32_t* needed);
/* A rectangle's row-major column prefixes and surfaces. Starts holds width * height + 1 entries. */
/* Pass null buffers and zero capacity to query needed surfaces. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_read_columns(khaoz_worldstore_token view, int32_t x, int32_t z,
                                                         int32_t width, int32_t height, uint32_t* starts,
                                                         khaoz_nav_surface* surfaces, uint32_t capacity,
                                                         uint32_t* needed);

/* A square of 256 by 256 columns of a path world as one file, and its 16 blocks of 64 by 64 columns in memory. The */
/* version of the file is still open, so a file of today may not be read tomorrow. */

/* A sampled water surface. The column counts along X first, and the rows ascend by it. */
typedef struct khaoz_nav_water {
    uint32_t column;
    float height;
    uint32_t areas;
} khaoz_nav_water;

/* Who a body is: the numbers that a search reads, and the caller's digest of everything that shaped its facts. */
typedef struct khaoz_nav_square_body {
    khaoz_nav_body numbers;
    uint8_t source[32];
} khaoz_nav_square_body;

/* How a body tries a drop out before it leaves the edge. The bake proved its drops with the same numbers. */
typedef struct khaoz_nav_drop_trial {
    float slice_seconds;
    uint32_t slices;
    uint32_t live_faces; /* the most faces that one look at the live shapes takes */
} khaoz_nav_drop_trial;

typedef struct khaoz_nav_column_box {
    int32_t x, z; /* its first column of the path world */
    int32_t width, height;
} khaoz_nav_column_box;

/* A drop down a slope is proven over the shapes and not over columns. So the file of its source has a record of it: */
/* the faces under its way and what the bake found them to be. A body compares them with the live shapes. */
typedef struct khaoz_nav_shape_point {
    double x, y, z;
} khaoz_nav_shape_point;

enum khaoz_nav_face_kind {
    KHAOZ_NAV_FACE_TRIANGLE = 0,
    KHAOZ_NAV_FACE_POLYGON = 1, /* a side of a solid */
    KHAOZ_NAV_FACE_SPHERE = 2,
    KHAOZ_NAV_FACE_CAPSULE = 3,
    KHAOZ_NAV_FACE_CYLINDER = 4
};

/* What a face is to one drop, one bit each. All but the first take ground that lies on the way. */
enum khaoz_nav_face_set {
    KHAOZ_NAV_FACE_ON_WAY = 1, /* without it a side of a solid that has another side on the way */
    KHAOZ_NAV_FACE_UPPER = 2,  /* level enough to walk on and joined to the source */
    KHAOZ_NAV_FACE_STEEP = 4,
    KHAOZ_NAV_FACE_LANDING = 8, /* level enough to walk on and joined to the target */
    KHAOZ_NAV_FACE_SOURCE = 16, /* joined to the source within its column */
    KHAOZ_NAV_FACE_TARGET = 32  /* joined to the target within its column */
};

/* The names of what a face belongs to, as their bytes in UTF-8. The names of a list follow one another. One of white */
/* space alone, as .NET counts it, is refused as VALUE. */
typedef struct khaoz_nav_shape_owner {
    uint32_t world_bytes, local_bytes;
} khaoz_nav_shape_owner;

/* Ground goes by its address and part at its source and by its owner. Every other face goes by a number that its */
/* solid alone has in the map, or in a record that was read, and by its part there. */
typedef struct khaoz_nav_descent_face {
    int64_t address;
    int32_t part;
    int32_t leaf, feature; /* with drift, where the shapes hold it */
    float drift;           /* with drift, how far its corners may lie from the authored ones */
    uint32_t first_point;
    uint32_t point_count;      /* none of a round one. With drift, the three authored corners of ground follow them */
    khaoz_nav_vector position; /* this and the next three of a round one, and zero for others */
    float rotation[4];
    float radius, half_length;
    uint32_t owner;
    uint32_t installed_owner; /* with drift, what it belongs to among the shapes */
    uint8_t kind;
    uint8_t ground;
    uint8_t sets;
    uint8_t reserved;
} khaoz_nav_descent_face;

typedef struct khaoz_nav_descent {
    int32_t from_layer, from_x, from_z; /* the cells of its link */
    int32_t to_layer, to_x, to_z;
    khaoz_nav_column_box way; /* the columns around both ends and twice the radius, in columns of the map */
    uint32_t first_face, face_count;
    uint32_t first_fringe; /* the byte where its bits begin: one for each column of the way by Z and X, lowest first, */
                           /* set where a steep face is within the radius */
} khaoz_nav_descent;

/* Every drop down a slope of one map that starts in the square. Others are passed over. */
typedef struct khaoz_nav_descents {
    const khaoz_nav_descent* drops;
    const khaoz_nav_descent_face* faces; /* those of each drop, so one under two drops comes twice */
    const khaoz_nav_shape_point* points;
    const khaoz_nav_shape_owner* owners;
    const uint8_t* names;
    const uint8_t* fringe;
    uint32_t drop_count, face_count, point_count, owner_count, name_bytes, fringe_bytes;
    uint32_t drifted; /* 1 when the shapes can hold a face off its authored corners, and then all "with drift" counts */
    uint32_t reserved;
} khaoz_nav_descents;

/* The exact edge of the path world, which no footprint may pass. */
typedef struct khaoz_nav_world_edge {
    float min_x, min_z, max_x, max_z;
} khaoz_nav_world_edge;

/* A square to write from baked maps of one frame. First is the column of the path world under column zero of the */
/* maps. The ground is the capture that all bodies share, and starts of null take the columns of the first map. A */
/* body whose map has other columns, as one that swims has, gets own ones. A body repeats the numbers of its map. */
/* The maps may be a window of the path world. It has to hold each column that a body touches from the square or a */
/* block that the square relies on, up to the edge, and each link that starts there. All lists come from one bake, */
/* because the writer cannot tell a list of another one. */
typedef struct khaoz_nav_square_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    const khaoz_worldstore_token* maps;
    const khaoz_nav_square_body* bodies; /* one for each map */
    const khaoz_nav_drop_trial* trials;  /* one for each map. Each number is above zero and below 2^31, others are */
                                         /* refused in MAP as VALUE */
    const khaoz_nav_descents* descents;  /* one for each map, or null when none has a drop down a slope */
    khaoz_nav_columns ground;
    const khaoz_nav_water* water;
    uint32_t body_count;
    uint32_t water_count;
    int32_t square_x, square_z;
    int32_t first_x, first_z;
    khaoz_nav_world_edge edge; /* for whole maps the bounds of their capture */
    uint32_t rules;            /* the caller's version of the rules that made the maps */
    uint32_t reserved;
} khaoz_nav_square_desc;

/* What the reader of a file expects. The origin is the corner of column zero of the path world. */
typedef struct khaoz_nav_square_expected {
    uint32_t byte_size;
    uint32_t abi_version;
    const khaoz_nav_square_body* bodies;
    uint32_t body_count;
    int32_t square_x, square_z;
    uint32_t rules;
    float cell_size, origin_x, origin_z;
    khaoz_nav_world_edge edge;
    uint32_t reserved;
} khaoz_nav_square_expected;

enum khaoz_nav_piece_reason {
    KHAOZ_NAV_PIECE_REASON_NONE = 0,
    KHAOZ_NAV_PIECE_REASON_SIZE = 1,      /* too short, too long or not the length that it names */
    KHAOZ_NAV_PIECE_REASON_MAGIC = 2,     /* no file of a square */
    KHAOZ_NAV_PIECE_REASON_VERSION = 3,   /* another version of the file */
    KHAOZ_NAV_PIECE_REASON_DAMAGED = 4,   /* the bytes do not have their hash */
    KHAOZ_NAV_PIECE_REASON_SQUARE = 5,    /* another square */
    KHAOZ_NAV_PIECE_REASON_FRAME = 6,     /* other cells, origin or edge, or maps that do not fit or are too small */
    KHAOZ_NAV_PIECE_REASON_RULES = 7,     /* made by other rules */
    KHAOZ_NAV_PIECE_REASON_BODY = 8,      /* other bodies */
    KHAOZ_NAV_PIECE_REASON_LENGTH = 9,    /* a section that is not as long as its counts say */
    KHAOZ_NAV_PIECE_REASON_COUNT = 10,    /* more than the format holds */
    KHAOZ_NAV_PIECE_REASON_ORDER = 11,    /* not sorted, named twice, or written in another form than the one it has */
    KHAOZ_NAV_PIECE_REASON_VALUE = 12,    /* a number outside its range */
    KHAOZ_NAV_PIECE_REASON_REACH = 13,    /* a step, note or link that leads too far or where nobody stands */
    KHAOZ_NAV_PIECE_REASON_LAYER = 14,    /* two stands that do not agree on the layer */
    KHAOZ_NAV_PIECE_REASON_PRICE = 15,    /* a link below its distance, or a drop that does not descend */
    KHAOZ_NAV_PIECE_REASON_CELL = 16,     /* a map with a cell that no surface stands for */
    KHAOZ_NAV_PIECE_REASON_DIGEST = 17,   /* a block that does not have the digest that the file names */
    KHAOZ_NAV_PIECE_REASON_RELIED = 18,   /* a block relied on that the file leaves out, or one that it need not name */
    KHAOZ_NAV_PIECE_REASON_REVISION = 19, /* loaded blocks of one square would come from different files */
    KHAOZ_NAV_PIECE_REASON_OLD_BLOCKS = 20, /* old blocks fill the budget, or new holds came during every count */
    KHAOZ_NAV_PIECE_REASON_LOW_BODY = 21,   /* a body whose height is less than its step */
    KHAOZ_NAV_PIECE_REASON_DESCENT = 22     /* a drop down a slope without a record, or a record without such a drop */
};

enum khaoz_nav_piece_section {
    KHAOZ_NAV_PIECE_HEAD = 0,
    KHAOZ_NAV_PIECE_BLOCKS = 1,
    KHAOZ_NAV_PIECE_INPUTS = 2,
    KHAOZ_NAV_PIECE_GROUND = 3,
    KHAOZ_NAV_PIECE_BODY = 4,
    KHAOZ_NAV_PIECE_OWN_COLUMNS = 5,
    KHAOZ_NAV_PIECE_DESCENTS = 6,
    KHAOZ_NAV_PIECE_MAP = 7 /* the maps to write, not a file */
};

/* A call that refuses its file or map returns KHAOZ_OK with present set, as the calls of khaoz_map.h do. */
typedef struct khaoz_nav_refusal {
    uint32_t reason;
    uint32_t present;
    uint32_t section;
    uint32_t body;
    int32_t x, z; /* the column of the path world, or the first one of what was refused as a whole */
} khaoz_nav_refusal;

/* The same maps give the same bytes, whatever the order of their layers and links. Insufficient capacity sets */
/* needed, clears refusal and leaves bytes alone. A body lower than its step is refused in MAP with its index. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_square_write(const khaoz_nav_square_desc* desc, uint8_t* bytes,
                                                         uint64_t capacity, uint64_t* needed,
                                                         khaoz_nav_refusal* refusal);

/* Checks a whole file and makes the chosen blocks, one bit for each of the 16 along X first. The bytes may go after */
/* the call. A refused file gives no token. An expected body that is lower than its step is refused in BODY. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_square_read(const uint8_t* bytes, uint64_t count,
                                                        const khaoz_nav_square_expected* expected, uint32_t chosen,
                                                        khaoz_worldstore_token* blocks, khaoz_nav_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_blocks_release(khaoz_worldstore_token blocks);

enum khaoz_nav_rank { KHAOZ_NAV_NO_RANK = 255 };

/* A surface in the columns of a body. Its rank counts from below among those that the body may stand on. */
typedef struct khaoz_nav_block_surface {
    int32_t x, z; /* the column of the path world */
    float height;
    float headroom;
    uint32_t areas;
    float resting; /* not a number where the body may not stand, and what follows is then zero */
    uint8_t may_stand;
    uint8_t rank;
    uint8_t steps;         /* the raw exits, a diagonal still needs both cells beside it in the same layer */
    uint8_t refused;       /* by the excluded areas */
    uint8_t refused_steps; /* by the excluded areas */
    uint8_t component;     /* of the surfaces that steps and links join within the block */
    uint8_t reserved[2];
    uint8_t same_layer[8]; /* the rank in each neighbour column that lies in the same layer, or KHAOZ_NAV_NO_RANK */
} khaoz_nav_block_surface;

typedef struct khaoz_nav_block_link {
    int32_t from_x, from_z;
    int32_t to_x, to_z;
    float landing; /* the height at rest where it ends */
    float price;
    uint32_t areas;
    uint8_t from_rank;
    uint8_t to_rank;
    uint8_t kind;
    uint8_t terrain;
    uint8_t refused; /* by the excluded areas */
    uint8_t reserved[3];
} khaoz_nav_block_link;

typedef struct khaoz_nav_block_rows {
    uint32_t byte_size;
    uint32_t abi_version;
    khaoz_nav_block_surface* surfaces;
    khaoz_nav_block_link* links;
    khaoz_nav_water* water; /* the column counts within the block */
    uint32_t surface_capacity, link_capacity, water_capacity;
    uint32_t surfaces_needed, links_needed, water_needed;
} khaoz_nav_block_rows;

/* The facts of one body in one of the blocks, by its number in the square. What a view with these exclusions */
/* refuses is marked. With insufficient capacity, only the needed counts are written. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_blocks_facts(khaoz_worldstore_token blocks, uint32_t block, uint32_t body,
                                                         uint32_t exclusions, khaoz_nav_block_rows* rows);

/* A path world publishes immutable lists of loaded blocks. */
/* Start, rest, segment, cell and column calls take the newest list for the call's duration. They do not take the */
/* publication lock, create a hold or contribute to the old block budget. */
/* Its cells are stands: x and z count the columns of the path world and can be negative, and layer is the rank and */
/* no layer of a map. The ranks of two columns say nothing about each other. Cells are listed by Z, X and rank. */
/* A column beyond the edge or in a square that does not exist is empty. */

typedef struct khaoz_nav_world_square {
    int32_t x, z;
} khaoz_nav_world_square;

/* Places count 64-column blocks from the origin of the world, including negative coordinates. */
typedef struct khaoz_nav_block_place {
    int32_t x, z;
} khaoz_nav_block_place;

typedef struct khaoz_nav_block_need {
    khaoz_nav_block_place block;
    uint32_t present;
} khaoz_nav_block_need;

typedef struct khaoz_nav_world_verdict {
    khaoz_nav_block_need need;
    uint8_t verdict;
    uint8_t reserved[3];
} khaoz_nav_world_verdict;

/* BLOCK names the first missing block of that item. Load it and repeat the item if needed. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_world_find_starts(khaoz_worldstore_token view, const khaoz_nav_vector* feet,
                                                              uint32_t count, khaoz_nav_cell* cells,
                                                              khaoz_nav_world_verdict* admitted);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_world_check_segments(khaoz_worldstore_token view, uint32_t rule,
                                                                 const khaoz_nav_segment* segments, uint32_t count,
                                                                 khaoz_nav_world_verdict* allowed);
/* A missing block reports KHAOZ_OK and its place, with no rows written. Load it and repeat the call. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_world_list_cells(khaoz_worldstore_token view, khaoz_nav_vector anchor,
                                                             float extent, khaoz_nav_cell* cells, uint32_t capacity,
                                                             uint32_t* needed, khaoz_nav_block_need* missing);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_world_read_columns(khaoz_worldstore_token view, int32_t x, int32_t z,
                                                               int32_t width, int32_t height, uint32_t* starts,
                                                               khaoz_nav_surface* surfaces, uint32_t capacity,
                                                               uint32_t* needed, khaoz_nav_block_need* missing);

#define KHAOZ_NAV_DEFAULT_OLD_BLOCK_BYTES 33554432u
#define KHAOZ_NAV_DEFAULT_BLOCK_LIMIT 256u
#define KHAOZ_NAV_MAX_BLOCK_LIMIT 65536u

typedef struct khaoz_nav_old_blocks {
    uint64_t bytes, blocks;
    uint64_t searches, routes, drops; /* holds with at least one old block */
    uint64_t waiting_changes;         /* cumulative attempts that ended with KHAOZ_NAV_PIECE_REASON_OLD_BLOCKS */
    uint64_t deferred_bytes;          /* waits to be freed, outside the held-block limit. A block that only a waiting */
                                      /* list still keeps is not in it */
} khaoz_nav_old_blocks;

/* Worlds that use the same budget share its byte limit. Zero bytes allows no old blocks. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_world_budget_create(uint64_t bytes, khaoz_worldstore_token* budget);
/* Zero uses the default budget. Call it beside the loader and not in the tick, because it waits for a change that is */
/* being counted. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_world_budget_counts(khaoz_worldstore_token budget,
                                                                khaoz_nav_old_blocks* counts);
/* Frees pending storage on the loader, outside publication locks. Zero uses the default budget. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_world_budget_drain(khaoz_worldstore_token budget);
/* Release the budget last and on the loader's thread, after its worlds, searches, routes and drops. Its last holder */
/* frees everything that still waits. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_world_budget_release(khaoz_worldstore_token budget);

typedef struct khaoz_nav_world_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    const khaoz_nav_square_body* bodies;
    const khaoz_nav_world_square* squares; /* those that exist, ascending by Z and X */
    const khaoz_worldstore_token* blocks;  /* from khaoz_nav_square_read, can be none */
    uint32_t body_count;
    uint32_t square_count;
    uint32_t block_count;
    uint32_t rules;
    float cell_size, origin_x, origin_z; /* as in khaoz_nav_square_expected */
    khaoz_nav_world_edge edge;
    uint32_t reserved;
    khaoz_worldstore_token budget; /* zero shares the process's default 32 MiB budget */
} khaoz_nav_world_desc;

/* The view of the first body without exclusions. A refusal gives no token. A body lower than its step is refused */
/* in HEAD with its index. A block refusal names the first column of a block or where it leads to a missing stand. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_world_create(const khaoz_nav_world_desc* desc,
                                                         khaoz_worldstore_token* world, khaoz_nav_refusal* refusal);
/* Adds, replaces and removes blocks in one publication. Call from the loader thread. Readers can keep using their */
/* earlier lists. A removal must name a resident place. A refusal leaves the published list as it was. After */
/* KHAOZ_NAV_PIECE_REASON_OLD_BLOCKS call again with the same blocks, at the latest when old holds have ended. The */
/* oldest searches and routes can have been asked to let go. Those answer CHANGED and zero, although the list stayed. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_world_change(khaoz_worldstore_token world,
                                                         const khaoz_worldstore_token* blocks, uint32_t count,
                                                         const khaoz_nav_block_place* remove, uint32_t remove_count,
                                                         khaoz_nav_refusal* refusal);
/* A view of the live world for one of its bodies, without these areas beside any the view leaves out already. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_world_view(khaoz_worldstore_token world, uint32_t body, uint32_t areas,
                                                       khaoz_worldstore_token* view);
/* Releases one view. Other views and questions that hold the world remain valid. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_world_release(khaoz_worldstore_token world);

/* A surface in a column of a path world that the body may stand on. */
typedef struct khaoz_nav_stand {
    int32_t x, z;
    uint32_t rank; /* or KHAOZ_NAV_NO_RANK for none */
} khaoz_nav_stand;

/* What a waypoint of a path world says beside its khaoz_nav_waypoint. A waypoint of a map has no rank here. */
typedef struct khaoz_nav_waypoint_stand {
    khaoz_nav_stand stand;
    uint32_t new_level; /* the way here leaves the level of the waypoint before, as each hop and drop does */
} khaoz_nav_waypoint_stand;

/* khaoz_nav_find_paths with a second row for each waypoint, so stands has room for waypoint_capacity of them. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_find_paths_on_stands(khaoz_nav_batch* batch,
                                                                 khaoz_nav_waypoint_stand* stands);

typedef struct khaoz_nav_world_question {
    uint32_t byte_size, abi_version;
    khaoz_nav_question question;
    const khaoz_nav_cell* cells;
    khaoz_nav_waypoint* waypoints;
    khaoz_nav_waypoint_stand* stands; /* optional */
    uint32_t cell_count, waypoint_capacity;
    uint32_t block_limit;  /* zero uses KHAOZ_NAV_DEFAULT_BLOCK_LIMIT */
    uint8_t close_missing; /* a missing block has no ground. Turned on when resuming, it starts the question over */
    uint8_t keep_route;    /* requests a hold when a nonempty route is delivered */
    uint8_t reserved[2];
} khaoz_nav_world_question;

typedef struct khaoz_nav_world_answer {
    khaoz_nav_answer answer;
    khaoz_nav_block_place missing; /* with KHAOZ_NAV_STATE_MISSING_BLOCK */
    khaoz_worldstore_token route;  /* an independently releasable hold, or zero */
    uint8_t used_closed;           /* a closed block refused a stand, a step or a line */
    uint8_t reserved[7];
} khaoz_nav_world_answer;

/* Starts or resumes one path world question. Resume uses this same call and repeats the input with the same */
/* body, areas and world. The caller may change the work limit and route buffer, request a hold and turn on */
/* close_missing. For MISSING_BLOCK, load the named block or turn on close_missing, then resume. A route is */
/* delivered once every block is there within the body's radius and half a cell of it. With close_missing the radius */
/* alone counts. A change can end its hold before the first step. */
/* For CHANGED, the next resume starts the same question again. A BLOCK_LIMIT ends the question. To retry it */
/* with a larger limit, start a new question with resume set to zero. A ROUTE_ROOM retry checks the blocks again. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_world_path(const khaoz_nav_world_question* question,
                                                       khaoz_nav_world_answer* answer);
/* Before each step of the mover, also the first, checks the blocks within the body's radius and half a cell of its */
/* walking legs and airborne endpoints. A zero releases the hold: a block changed, or the budget asked for the old */
/* ones. Plan again before using that route. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_route_step(khaoz_worldstore_token route, uint8_t* newest);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_route_release(khaoz_worldstore_token route);

enum khaoz_nav_drop_kind {
    KHAOZ_NAV_DROP_NONE = 0,
    KHAOZ_NAV_DROP_EDGE = 1,
    KHAOZ_NAV_DROP_SLOPE = 2 /* over ground that goes on, with a record */
};

/* The record of a drop down a slope. Its faces come by name, each with points of its own. */
typedef struct khaoz_nav_descent_rows {
    khaoz_nav_descent_face* faces;
    khaoz_nav_shape_point* points;
    khaoz_nav_shape_owner* owners;
    uint8_t* names;
    uint8_t* fringe;
    uint32_t face_capacity, point_capacity, owner_capacity, name_capacity, fringe_capacity;
    uint32_t faces_needed, points_needed, owners_needed, names_needed, fringe_needed;
    khaoz_nav_column_box way;
    uint32_t drifted;
    uint32_t reserved;
} khaoz_nav_descent_rows;

/* What a body needs before it drops from one stand of its route to the next. */
typedef struct khaoz_nav_drop_rows {
    uint32_t byte_size;
    uint32_t abi_version;
    khaoz_nav_stand from, to;
    uint32_t close_missing; /* 1 for a route that closed missing blocks. They have no ground then */
    uint32_t start_capacity, surface_capacity;
    uint32_t* starts;            /* by Z and X, first those of from_ground, then those of to_ground, and the end */
    khaoz_nav_surface* surfaces; /* what the body's footprint reads there */
    khaoz_nav_world_verdict verdict;
    uint32_t kind;
    khaoz_nav_vector from_feet, to_feet; /* at rest */
    khaoz_nav_drop_trial trial;
    khaoz_nav_column_box from_ground, to_ground;
    uint32_t starts_needed, surfaces_needed;
    khaoz_nav_descent_rows descent; /* of a slope, and its needs are zero for an edge */
} khaoz_nav_drop_rows;

/* NO when the view has no drop from one to the other. BLOCK names a block that lacks, and the rest is zero then. */
/* Both grounds hold the columns within the body's radius and half a cell of its middle. Other columns of the */
/* boxes are empty. Over the blocks of a current route BLOCK never comes. Without any buffer the call says all but */
/* the columns and the record. With too little room it does the same and returns KHAOZ_ERROR_INSUFFICIENT_CAPACITY. */
/* It reads the newest list. Before the body leaves, take the hold of the drop while the route is still current. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_world_read_drop(khaoz_worldstore_token view, khaoz_nav_drop_rows* rows);
/* Holds one or two blocks of a route separately for the duration of a drop. Zero when the route has let go: plan */
/* again. A place that the route does not hold is KHAOZ_ERROR_INVALID_ARGUMENT. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_drop_hold(khaoz_worldstore_token route, const khaoz_nav_block_place* places,
                                                      uint32_t count, khaoz_worldstore_token* drop);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_drop_release(khaoz_worldstore_token drop);

/* A body that follows a route, and the leg that it is on by the stands of the waypoints at both ends. */
typedef struct khaoz_nav_leg_body {
    khaoz_nav_stand from;        /* on the way to the first waypoint its rank is KHAOZ_NAV_NO_RANK */
    float begin_x, begin_z;      /* where that way began. Not read beside a rank */
    khaoz_nav_waypoint_stand to; /* the level of a leg is the one where it ends */
    khaoz_nav_vector feet;
    uint8_t close_missing; /* 1: a block that is not loaded has no stand and no floor, and BLOCK never comes */
    uint8_t reserved[3];
} khaoz_nav_leg_body;

/* Whether each body is on the level of its leg. This is meant for a body that something carries, or that has come */
/* down where it lands. In the air over a level, nearer to it than to any other, it can get YES. */
/* The level is followed by the layers of the bake, from a waypoint along the leg and then to the side to the feet. */
/* One of three ways to the side is enough, the straight one or one around a corner. */
/* YES takes a stand of the level in the column of the feet, and the feet have to rest on it: it is the nearest to */
/* them by the height of khaoz_nav_rest_heights at their very point, the lower one of two, it lies less than the */
/* body's height over them, and no captured surface on which the body could be instead can be nearer. */
/* The column under the middle of the feet decides, as for the start of a search. So a body that hangs on the rim */
/* of a deck is on the level below it. Between the middles of two columns that a step joins the ground counts as */
/* even. */
/* NO says that the level has a stand in that column and the feet do not rest on it, or that it has none and another */
/* stand lies within a step of them. A leg gets NO too when the list does not have the stand at its nearer end. */
/* UNSURE says that nothing there tells: beside a wall, over an edge, behind a hole, beyond the edge of the world, */
/* or where a surface can slope up or down to the feet, carries no stand that says so, and leaves the body room. Go */
/* on towards the waypoint and ask again. It always lies on a stand. In the middle of its column a body gets YES */
/* when its feet are within half its height, less half a millimetre, of the height at rest there, and at that very */
/* height in the whole column. A body that cannot stop in the middle takes the walk to the next waypoint from */
/* khaoz_nav_world_check_segments instead. */
/* Areas do not affect any of it. The ground has to lie within 16,384 m above or below zero. Beyond, a float rounds a */
/* gap between two floors by more than the millimetre that this allows for. */
/* A view answers from the newest list, and the ranks of a route only hold there while the route is current. Ask */
/* khaoz_nav_route_step first, and again when a change may have come before the answer is used. */
/* BLOCK says that no way gives YES and that one needs a block that exists and is not loaded. Between the middle of a */
/* column and its border the height at the feet needs the next column too. A block that the world does not have */
/* counts as empty. Over the blocks of a current route, feet within the body's radius of a walking leg never get */
/* BLOCK, unless its question closed missing blocks. Other feet can. Ask with close_missing for such a route. Then a */
/* missing block counts as one without any ground, and the heights end level towards it as towards a wall. */
/* While a body falls, pass its drop in place of the view. Then the one or two blocks that the drop holds answer, */
/* whatever the newest list has in their place, and every other block that exists counts as not loaded. */
/* A from rank beyond KHAOZ_NAV_NO_RANK, a close_missing beyond 1 or a reserved byte that is not zero is */
/* KHAOZ_ERROR_INVALID_ARGUMENT. No row is written then. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_world_check_levels(khaoz_worldstore_token view,
                                                               const khaoz_nav_leg_body* bodies, uint32_t count,
                                                               khaoz_nav_world_verdict* on_level);
/* The stand under each body: the one whose height at rest is nearest to the feet, the lower one of two, as in */
/* khaoz_nav_find_rests, but only the block of that column has to be loaded. NO with KHAOZ_NAV_NO_RANK where the */
/* column has none. It takes a view or a drop too. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_world_stands_under(khaoz_worldstore_token view,
                                                               const khaoz_nav_vector* feet, uint32_t count,
                                                               khaoz_nav_stand* stands, khaoz_nav_world_verdict* found);

/* Where a body rests on its way between the centres of a path world, for a mover without shapes. */
typedef struct khaoz_nav_rest_point {
    float x, z;
    khaoz_nav_stand stand; /* where the body stands or stood last, in the column of the point or one beside it */
} khaoz_nav_rest_point;

enum khaoz_nav_rest_state {
    KHAOZ_NAV_REST_NONE = 0, /* no stand there, or none that a step or a stair joins with the one of the point */
    KHAOZ_NAV_REST_FOUND = 1,
    KHAOZ_NAV_REST_BLOCK = 2 /* it takes a block that exists and is not loaded */
};

typedef struct khaoz_nav_rest {
    khaoz_nav_stand stand; /* under the point. Its rank is KHAOZ_NAV_NO_RANK unless it is found */
    float height;          /* the stored one on the centre of a cell */
    float water_depth;     /* from the height up to the water in the column, zero where that is dry */
    uint32_t state;
    khaoz_nav_block_place missing; /* with KHAOZ_NAV_REST_BLOCK */
} khaoz_nav_rest;

/* With headroom checks, the height changes evenly between cells joined by a step or stair. Without them, stands */
/* closer together vertically than the body is high can give different heights at a border. Areas do not affect it. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_rest_heights(khaoz_worldstore_token world,
                                                         const khaoz_nav_rest_point* points, uint32_t count,
                                                         khaoz_nav_rest* rests);
/* For each point in the world the rest on the level nearest to its Y, the lower one of two, and whether the body of */
/* the view may stand there with its whole footprint. A BLOCK verdict names the missing block. Load it and */
/* repeat that item if needed. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_find_rests(khaoz_worldstore_token world, const khaoz_nav_vector* points,
                                                       uint32_t count, khaoz_nav_rest* rests, uint8_t* admitted);

#ifdef __cplusplus
}
#endif

#endif
