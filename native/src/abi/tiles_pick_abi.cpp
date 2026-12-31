#include "abi_guard.hpp"
#include "tiles_query_io.hpp"
#include "tiles_query_view.hpp"
#include "worlddata/tiles/pick_objects.hpp"
#include "worlddata/tiles/pick_surface.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <iterator>
#include <span>
#include <utility>
#include <vector>

namespace {
using namespace khaoz::worlddata::tiles;

khaoz_tiles_pick_object_slot slot_record(const pick_object_slot& slot) noexcept {
    return {{slot.region.rx, slot.region.rz}, slot.slot, 0, slot.id};
}

khaoz_tiles_pick_object_hit hit_record(const object_pick_hit& hit) noexcept {
    return {hit.id, hit.distance, static_cast<std::uint8_t>(hit.starts_inside), {}};
}

pick_object_box box_value(const khaoz_tiles_pick_box& box) noexcept {
    const auto& [region, slot, reserved, id] = box.source;
    return {{{region.rx, region.rz}, slot, id},
            {box.low.x, box.low.y, box.low.z},
            {box.high.x, box.high.y, box.high.z},
            box.cut != 0};
}

std::array<output_range, 6> borrowed_scene(const khaoz_tiles_pick_inputs* scene) noexcept {
    if (!sized_descriptor(scene))
        return {};
    std::array ranges{output_range(scene->regions, scene->region_count),
                      output_range(scene->water, scene->water_count),
                      output_range(scene->cut_archetypes, scene->cut_archetype_count),
                      output_range(scene->cut_units, scene->cut_unit_count),
                      output_range{},
                      output_range{}};
    if (scene->cut) {
        ranges[4] = output_range(scene->cut);
        if (ranges[4].valid)
            ranges[5] = output_range(scene->cut->texels, scene->cut->texel_bytes);
    }
    return ranges;
}

scene_pick_inputs scene_view(const khaoz_tiles_pick_inputs& scene) noexcept {
    return {{scene.regions, scene.region_count},
            {scene.water, scene.water_count},
            scene.cut,
            {scene.cut_archetypes, scene.cut_archetype_count},
            {scene.cut_units, scene.cut_unit_count}};
}

bool valid_cut(const scene_pick_inputs& scene) noexcept {
    if (scene.cut == nullptr)
        return true;
    const auto& cut = *scene.cut;
    if (cut.cells == 0 || cut.texel_bytes % 4 != 0 || std::uint64_t{cut.cells} * cut.cells != cut.texel_bytes / 4 ||
        !(cut.inverse_cell_size > 0.F) || !std::isfinite(cut.inverse_cell_size) || !(cut.inverse_step_y > 0.F) ||
        !std::isfinite(cut.inverse_step_y))
        return false;
    return std::ranges::all_of(scene.cut_archetypes, [&](const auto& range) {
        return std::uint64_t{range.first_unit} + range.unit_count <= scene.cut_units.size();
    });
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_pick_object_candidates(const void* view, const khaoz_tiles_ray_request* request,
                                                           khaoz_tiles_pick_object_slot* candidates,
                                                           std::uint32_t capacity, std::uint32_t* count,
                                                           khaoz_tiles_product_outcome* outcome) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto* held = static_cast<const held_tile_queries*>(view);
        const std::array inputs{output_range(held), output_range(request)};
        const std::array destinations{output_range(candidates, capacity)};
        if (!clear_product_records(inputs, destinations, count, outcome) || !held->has_catalog())
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_descriptor(request); status != KHAOZ_OK)
            return status;
        product_outcome failure;
        const auto rows = pick_object_candidates(scope, held->read(), kernel_request(*request), failure);
        if (failure.failed()) {
            *outcome = outcome_record(failure);
            return KHAOZ_OK;
        }
        if (!std::in_range<std::uint32_t>(rows.size()))
            return KHAOZ_ERROR_UNSUPPORTED;
        *count = static_cast<std::uint32_t>(rows.size());
        if (*count > capacity)
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        if (*count != 0)
            std::ranges::transform(rows, std::span(candidates, capacity).begin(), slot_record);
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_pick(const void* view, const khaoz_tiles_ray_request* request, std::uint32_t kind,
                                         const khaoz_tiles_pick_inputs* scene, const khaoz_tiles_pick_box* boxes,
                                         std::uint32_t box_count, khaoz_tiles_pick_object_hit* hits,
                                         std::uint32_t hit_capacity, khaoz_tiles_pick_result* result,
                                         khaoz_tiles_product_outcome* outcome) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto* held = static_cast<const held_tile_queries*>(view);
        constexpr auto flags = static_cast<std::uint32_t>(KHAOZ_TILES_PICK_SURFACE) |
                               static_cast<std::uint32_t>(KHAOZ_TILES_PICK_OBJECTS) |
                               static_cast<std::uint32_t>(KHAOZ_TILES_PICK_GAMEPLAY);
        const auto nested = borrowed_scene(scene);
        const std::array inputs{output_range(held),
                                output_range(request),
                                scene ? output_range(scene) : output_range{},
                                output_range(boxes, box_count),
                                nested[0],
                                nested[1],
                                nested[2],
                                nested[3],
                                nested[4],
                                nested[5]};
        const std::array destinations{output_range(hits, hit_capacity)};
        if (!clear_product_records(inputs, destinations, result, outcome) || !held->has_catalog() ||
            (kind & ~flags) != 0)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_descriptor(request); status != KHAOZ_OK)
            return status;
        if (scene != nullptr)
            if (const auto status = check_descriptor(scene); status != KHAOZ_OK)
                return status;
        const auto prepared = scene ? scene_view(*scene) : scene_pick_inputs{};
        if (!valid_cut(prepared))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto ray = kernel_request(*request);
        const auto source = held->read();
        product_outcome failure;
        ray_hit surface{};
        if ((kind & KHAOZ_TILES_PICK_SURFACE) != 0 && check_plane(source, ray.plane, failure))
            surface = pick_surface(scope, source, held->surface_reach(), ray, prepared, failure);
        if (failure.failed()) {
            *outcome = outcome_record(failure);
            return KHAOZ_OK;
        }

        if ((kind & KHAOZ_TILES_PICK_OBJECTS) != 0) {
            const auto supplied = std::span(boxes, box_count);
            std::vector<pick_object_box> owned;
            owned.reserve(supplied.size());
            std::ranges::transform(supplied, std::back_inserter(owned), box_value);
            const auto rows =
                pick_objects(scope, source, ray, prepared, (kind & KHAOZ_TILES_PICK_GAMEPLAY) != 0, owned, failure);
            if (failure.failed()) {
                *outcome = outcome_record(failure);
                return KHAOZ_OK;
            }
            if (!std::in_range<std::uint32_t>(rows.size()))
                return KHAOZ_ERROR_UNSUPPORTED;
            result->object_count = static_cast<std::uint32_t>(rows.size());
            if (result->object_count > hit_capacity)
                return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
            if (result->object_count != 0)
                std::ranges::transform(rows, std::span(hits, hit_capacity).begin(), hit_record);
        }
        result->surface = result_record(surface);
        return KHAOZ_OK;
    });
}
