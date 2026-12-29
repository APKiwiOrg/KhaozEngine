#pragma once

#include <cstddef>

namespace khaoz::worlddata::map {

struct membership_geometry_counts {
    std::size_t ceiling_read_writes = 0;
    std::size_t ceiling_validations = 0;
    std::size_t failed_bound_associations = 0;
    std::size_t unique_cell_products = 0;
    std::size_t unique_footprint_polygons = 0;
    std::size_t polygons = 0;
    std::size_t polygon_corners = 0;
    std::size_t triangles = 0;
    std::size_t span_triangles = 0;
    std::size_t legacy_triangles = 0;
    std::size_t opening_faces = 0;
    std::size_t opening_triangles = 0;
    std::size_t portal_triangles = 0;
    std::size_t face_key_rows = 0;
};

} // namespace khaoz::worlddata::map
