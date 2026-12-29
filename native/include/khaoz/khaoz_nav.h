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
    const float* surface_heights; /* null for a plain grid without heights */
    const float* resting_heights; /* null when they are the surface heights */
    const uint8_t* accepted;      /* null with exits for a plain grid */
    const uint8_t* exits;
} khaoz_nav_layer;

enum khaoz_nav_link_kind { KHAOZ_NAV_LINK_STAIR = 0, KHAOZ_NAV_LINK_HOP = 1, KHAOZ_NAV_LINK_DROP = 2 };

/* The price is the caller's too. Links of one cell are tried in the order of the list. */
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

/* The capture that the body's footprint reads. Null columns for a plain grid. */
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

/* Adds exclusions to the input view and returns an independently releasable view of the same map. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_map_exclude(khaoz_worldstore_token map, uint32_t areas,
                                                        khaoz_worldstore_token* view);

typedef struct khaoz_nav_cell {
    int32_t layer;
    int32_t x;
    int32_t z;
    khaoz_nav_vector feet;
} khaoz_nav_cell;

/* The rule of a body that already follows a route, and of the bake's proofs. */
typedef struct khaoz_nav_segment {
    khaoz_nav_vector from;
    khaoz_nav_vector to;
} khaoz_nav_segment;
enum khaoz_nav_segment_rule {
    KHAOZ_NAV_SEGMENT_FOOTPRINT = 0, /* the columns alone, a point when both ends are equal */
    KHAOZ_NAV_SEGMENT_WALK = 1       /* the columns and each crossed step */
};
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_nav_check_segments(khaoz_worldstore_token view, uint32_t rule,
                                                           const khaoz_nav_segment* segments, uint32_t count,
                                                           uint8_t* allowed);

/* Accepted cells whose feet lie in the square around the anchor, ordered by layer, Z and X. */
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

#ifdef __cplusplus
}
#endif

#endif
