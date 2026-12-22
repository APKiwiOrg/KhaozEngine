#include "ground_mesh.hpp"

#include "common/fp_scope.hpp"
#include "ground_triangles.hpp"

#include <array>
#include <cstdint>
#include <numeric>
#include <span>

namespace khaoz::worlddata::tiles {

ground_mesh build_ground_mesh(const fp::FpScope& scope, const version& snapshot, region_coord region,
                              std::int32_t plane, product_outcome& outcome) {
    const auto view = product_view_of(snapshot, product_need::world);
    const tile_origin origin{wrap_multiply(region.rx, region_edge), wrap_multiply(region.rz, region_edge),
                             view.geometry.tile_size};
    ground_mesh mesh;
    std::array<ground_triangle, 4> triangles{};
    for (std::int32_t z = 0; z < region_edge; ++z)
        for (std::int32_t x = 0; x < region_edge; ++x) {
            const tile_coord tile{origin.x + x, origin.z + z, plane};
            const auto cell = describe_ground(scope, view, tile, false, origin, triangles, outcome);
            if (outcome.failed())
                return {};
            for (const auto& triangle : std::span(triangles).first(cell.triangle_count))
                for (const auto& vertex : {triangle.a, triangle.b, triangle.c})
                    mesh.positions.push_back(vertex.local_metres);
        }
    mesh.indices.resize(mesh.positions.size());
    std::iota(mesh.indices.begin(), mesh.indices.end(), 0);
    return mesh;
}

} // namespace khaoz::worlddata::tiles
