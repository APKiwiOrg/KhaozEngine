#include "scene_slots.hpp"

#include "effective_bound_slots.hpp"
#include "effective_source_geometry.hpp"
#include "map_text.hpp"
#include "scene_generation.hpp"
#include "scene_reach.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <variant>

namespace khaoz::worlddata::map {
namespace {

/// The corners of the smallest box around the cells. A corner of the slot itself can lie where no exact value does.
std::array<std::int32_t, 4> corners(std::span<const std::int32_t> cells) noexcept {
    constexpr auto side = static_cast<std::int32_t>(slot_cells_per_side);
    std::int32_t west = side, east = 0, first = side, last = 0;
    for (const auto cell : cells) {
        west = std::min(west, cell % side);
        east = std::max(east, cell % side);
        first = std::min(first, cell / side);
        last = std::max(last, cell / side);
    }
    return {first * side + west, first * side + east, last * side + west, last * side + east};
}

} // namespace

scene_slots::scene_slots(const scene_native_ground& ground, const map_lease& lease)
    : ground_(&ground), lease_(&lease), floors_(ground.declared.begin(), ground.declared.end()),
      built_(ground.built.begin(), ground.built.end()) {
    std::ranges::sort(floors_, ordinal_less{});
    std::ranges::sort(built_, ordinal_less{}, &scene_built_footprint::id);
}

std::optional<patch_key_view> scene_slots::next(const std::function<bool(patch_key_view)>& read) {
    const fp::FpScope scope;
    while (true) {
        while (next_asked_ != asked_.size()) {
            const auto key = asked_[next_asked_++];
            if (!read(key))
                return key;
        }
        asked_.clear();
        next_asked_ = 0;
        if (next_floor_ != floors_.size()) {
            const auto floor = scene_surface(*ground_, *lease_, floors_[next_floor_++]);
            if (floor.pose && floor.ground.role == static_cast<std::uint8_t>(surface_role::support_floor))
                ask(scope, floor, ground_->windows);
        } else if (next_built_ != built_.size()) {
            bounds(scope, *built_[next_built_++]);
        } else if (next_patch_ != patches_.size()) {
            for (const auto& record : patches_[next_patch_++]->records)
                if (const auto* footprint = std::get_if<space_footprint>(&record.value))
                    bounds(scope, *footprint);
        } else {
            return std::nullopt;
        }
        std::erase_if(asked_, read);
    }
}

void scene_slots::bounds(const fp::FpScope& scope, const space_footprint& footprint) {
    const auto lattice = scene_surface(*ground_, *lease_, footprint.lattice.surface_id);
    std::vector<effective_surface> asked;
    // The search for the patch of a footprint has read its floor and its ceiling where nothing is moved.
    for (const auto* bound : {&footprint.lower, &footprint.upper})
        if (bound->surface_id) {
            const auto surface = scene_surface(*ground_, *lease_, *bound->surface_id);
            if (lattice.pose || surface.pose)
                asked.push_back(surface);
        }
    bounds(scope, lattice, footprint.lattice, footprint.slot_cells, asked);
}

void scene_slots::bounds(const fp::FpScope& scope, const scene_built_footprint& footprint) {
    const auto name = footprint.lattice.surface_id;
    effective_surface lattice{};
    if (lease_->surface(name)) {
        lattice = scene_surface(*ground_, *lease_, name);
    } else {
        lattice.ground.frame = footprint.frame;
        if (const auto& pose = footprint.pose)
            lattice.pose = {pose->x, pose->y, pose->z, pose->yaw_radians, pose->scale};
    }
    std::vector<effective_surface> asked;
    asked.reserve(footprint.bounds.size());
    for (const auto id : footprint.bounds)
        if (!id.empty())
            asked.push_back(scene_surface(*ground_, *lease_, id));
    bounds(scope, lattice, footprint.lattice, footprint.cells, asked);
}

void scene_slots::bounds(const fp::FpScope& scope, const effective_surface& lattice, patch_key_view slot,
                         std::span<const std::int32_t> cells, std::span<const effective_surface> asked) {
    if (asked.empty())
        return;
    const auto touched = [&](const membership_rect& place) {
        return std::ranges::any_of(ground_->windows, [&](const auto& window) { return window.touches(place); });
    };
    const auto pose = lattice.pose ? std::optional(pose_of(*lattice.pose)) : std::nullopt;
    const auto extent = [&](std::span<const std::int32_t> part) {
        return effective_cells_extent(scope, lattice.ground.frame, pose ? &*pose : nullptr, slot, part);
    };
    if (!touched(extent(corners(cells))))
        return;
    std::vector<membership_rect> places;
    for (const auto& cell : cells)
        if (const auto place = extent({&cell, 1}); touched(place))
            places.push_back(place);
    for (const auto& surface : asked)
        ask(scope, surface, places);
}

void scene_slots::ask(const fp::FpScope& scope, const effective_surface& surface,
                      std::span<const membership_rect> places) {
    const auto patches = ground_->rows->by_surface.find(surface.ground.id);
    if (patches == ground_->rows->by_surface.end())
        return;
    std::vector<surface_slot_rect> slots;
    for (const auto& place : places)
        if (const auto around = effective_slots_around(scope, surface, place);
            std::ranges::find(slots, around) == slots.end())
            slots.push_back(around);
    for (const auto* patch : patches->second)
        if (const auto key = patch->key.view();
            std::ranges::any_of(slots, [&](const auto& slot) { return slot.contains(key.slot_x, key.slot_z); }))
            asked_.push_back(key);
}

} // namespace khaoz::worlddata::map
