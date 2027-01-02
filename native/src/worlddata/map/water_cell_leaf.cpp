#include "water_cell_leaf.hpp"

#include "paint_clip.hpp"
#include "refusal_error.hpp"
#include "scene_dependency_store.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <limits>
#include <memory_resource>

namespace khaoz::worlddata::map {
namespace {

constexpr std::array surface_roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};

std::int16_t nearest_frame(float world) {
    if (!std::isfinite(world))
        throw paint::precision_error{};
    constexpr auto low = static_cast<float>(std::numeric_limits<std::int16_t>::min());
    constexpr auto high = static_cast<float>(std::numeric_limits<std::int16_t>::max());
    return static_cast<std::int16_t>(std::clamp(std::nearbyint(world / 128.0F), low, high));
}

float local_bound(double value, bool lower) {
    const auto narrowed = static_cast<float>(value);
    if (!std::isfinite(narrowed))
        throw paint::precision_error{};
    if (lower ? narrowed > value : narrowed < value) {
        const auto direction = lower ? -std::numeric_limits<float>::infinity() : std::numeric_limits<float>::infinity();
        return std::nextafter(narrowed, direction);
    }
    return narrowed;
}

scene_scope dependency_scope(const space_query_limits& limits, const water_geometry::bounds& box) {
    const fp::FpScope fp;
    const auto min_x = box.minimum.x.to_double(fp), min_z = box.minimum.z.to_double(fp);
    const auto max_x = box.maximum.x.to_double(fp), max_z = box.maximum.z.to_double(fp);
    const membership_frame frame{nearest_frame(static_cast<float>(min_x)), nearest_frame(static_cast<float>(min_z))};
    const auto anchor_x = static_cast<double>(frame.x) * 128;
    const auto anchor_z = static_cast<double>(frame.z) * 128;
    constexpr auto vertical = std::numeric_limits<float>::max();
    return {{frame,
             {local_bound(min_x - anchor_x, true), local_bound(min_z - anchor_z, true)},
             {local_bound(max_x - anchor_x, false), local_bound(max_z - anchor_z, false)},
             {},
             {},
             surface_roles,
             {},
             limits},
            {min_x, -vertical, min_z, max_x, vertical, max_z},
            scene_channels::water};
}

void push_ring(water_domain_shape& output, std::span<const wide_xz> ring) {
    if (ring.empty())
        return;
    std::vector<exact_xz> narrowed;
    narrowed.reserve(ring.size());
    for (const auto& vertex : ring) {
        exact_xz value;
        if (vertex.try_narrow(value) != exact_status::ok)
            throw paint::precision_error{};
        narrowed.push_back(value);
    }
    const auto first = output.pieces.empty();
    const auto& piece = output.pieces.emplace_back(std::move(narrowed), output.pieces.size(), false);
    if (first)
        output.extent = piece.extent();
    else
        output.extent = {{std::min(output.extent.minimum.x, piece.extent().minimum.x),
                          std::min(output.extent.minimum.z, piece.extent().minimum.z)},
                         {std::max(output.extent.maximum.x, piece.extent().maximum.x),
                          std::max(output.extent.maximum.z, piece.extent().maximum.z)}};
}

} // namespace

void* water_leaf_memory::do_allocate(std::size_t bytes, std::size_t alignment) {
    auto* memory = std::pmr::new_delete_resource()->allocate(bytes, alignment);
    live_ += bytes;
    peak_ = std::max(peak_, live_);
    return memory;
}

void water_leaf_memory::do_deallocate(void* address, std::size_t bytes, std::size_t alignment) {
    std::pmr::new_delete_resource()->deallocate(address, bytes, alignment);
    live_ -= bytes;
}

water_cell_leaf prepare_water_cell(const fp::FpScope& fp, const open_map& map, const scoped_scene& scene,
                                   const water_cell_source& source, water_cell_grid grid, water_cell_address address,
                                   const water_work_limits& limits, scene_acquisition_admission& admission,
                                   scene_dependency_store* dependencies, water_dependency_provider provider) {
    auto& active = dependencies ? dependencies->admission() : admission;
    auto workspace = active.begin();
    auto& upstream = *std::pmr::new_delete_resource();
    water_exact_storage box_storage(upstream);
    const auto box = water_cell_extent(box_storage, grid, address);
    water_domain_shape domain;
    for (const auto* part : source.parts) {
        workspace.reserve(64U + 32U * (part->ring.size() + 4U));
        water_exact_storage clipped_storage(upstream);
        const auto ring = water_geometry::clip_to_rect(clipped_storage, part->ring, box);
        push_ring(domain, ring);
    }
    if (domain.pieces.empty())
        return {};
    const auto request = dependency_scope(scene.acquisition().view().scope.limits, box);
    water_cell_leaf result;
    result.selected = true;
    if (provider)
        result.dependency = provider(scene, request);
    else
        result.dependency = dependencies ? acquire_scene_dependencies(map, scene, request, *dependencies)
                                         : acquire_scene_dependencies(map, scene, request, &active);
    if (result.dependency.scene) {
        result.workspace.emplace(std::move(workspace));
        result.limbs = std::make_unique<water_leaf_memory>();
        auto body = source.body;
        body.scene = &*result.workspace;
        body.limbs = result.limbs.get();
        try {
            result.compiled.emplace(compile_water_body(
                fp, result.dependency.scene->surface_view(), body, limits,
                water_effective_domain{source.level, std::move(domain), std::string(source.transform_digest)}));
        } catch (const refusal_error& failed) {
            result.compiled.emplace(failed.detail);
        }
    }
    return result;
}

} // namespace khaoz::worlddata::map
