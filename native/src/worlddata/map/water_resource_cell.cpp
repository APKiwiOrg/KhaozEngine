#include "water_resource_cell.hpp"

#include "water_body.hpp"
#include "water_hash.hpp"

#include <array>
#include <bit>
#include <cstdint>
#include <memory_resource>

namespace khaoz::worlddata::map {

std::string water_resource_identity(const fp::FpScope& scope, const water_resource_cell_key& key) {
    return hash_water(scope, "kemap/water-cell-key/1", [&](auto& out) {
        out.array([&] {
            out.text(key.body);
            out.text(key.space);
            out.text(key.fragment);
            out.integer(key.address.owner_x);
            out.integer(key.address.owner_z);
            out.integer(key.address.x);
            out.integer(key.address.z);
            out.text(key.policy);
        });
    });
}

digest256 water_resource_digest(const fp::FpScope& scope, const water_resource_cell& cell) {
    return hash_water_bytes(scope, "kemap/water-cell/1", [&](auto& out) {
        out.array([&] {
            out.text(water_resource_identity(scope, cell.key));
            out.integer(std::bit_cast<std::int32_t>(cell.level));
            out.text(water_medium_manifest(scope, {cell.medium, cell.wade_speed_scale}));
            out.text(cell.material);
            for (const auto& region : cell.regions) {
                out.integer(static_cast<std::uint8_t>(region.kind));
                for (const auto& triangle : region.triangles)
                    for (const auto& point : triangle) {
                        out.text(water_rational_text(point.x));
                        out.text(water_rational_text(point.y));
                        out.text(water_rational_text(point.z));
                    }
            }
        });
    });
}

bool water_cell_draws(const water_resource_cell& cell, const water_geometry::bounds& draw, water_pair_budget& pairs,
                      scene_acquisition_admission::workspace& preparation) {
    auto work = preparation.subscope();
    auto& memory = *std::pmr::new_delete_resource();
    for (const auto& region : cell.regions) {
        for (const auto& triangle : region.triangles) {
            pairs.charge(1);
            work.reserve(512);
            const std::array ring{wide_point::from(triangle[0]).xz(), wide_point::from(triangle[2]).xz(),
                                  wide_point::from(triangle[1]).xz()};
            water_exact_storage scratch(memory);
            if (!water_geometry::clip_to_rect(scratch, ring, draw).empty())
                return true;
            work.release(512);
        }
    }
    return false;
}

} // namespace khaoz::worlddata::map
