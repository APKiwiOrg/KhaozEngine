#pragma once

#include "worlddata/map/answer_errors.hpp"
#include "worlddata/map/effective_source_geometry.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/lattice_answer.hpp"
#include "worlddata/map/membership_prism_piece.hpp"
#include "worlddata/map/paint_clip.hpp"
#include "worlddata/map/scene_generation.hpp"
#include "worlddata/map/surface_ranges.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <map>
#include <memory>
#include <memory_resource>
#include <optional>
#include <span>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map::test_folder {

/// Whether the inside of a closed line lies in the open window: a part of the line passes it, or the line goes around
/// its middle. The reader of a folder cuts the area with the window instead.
inline bool line_goes_around(std::span<const wide_xz> ring, const wide_xz& low, const wide_xz& high) {
    paint::arithmetic math(*std::pmr::new_delete_resource());
    const auto zero = wide_rational::from(0), one = wide_rational::from(1);
    const auto passes = [&](const wide_xz& a, const wide_xz& b) {
        std::vector<wide_rational> entries, exits;
        for (const auto part : {&wide_xz::x, &wide_xz::z}) {
            const auto step = math.subtract(b.*part, a.*part);
            if (step.sign() == 0) {
                if (math.compare(a.*part, low.*part) <= 0 || math.compare(a.*part, high.*part) >= 0)
                    return false;
                continue;
            }
            auto first = math.divide(math.subtract(low.*part, a.*part), step);
            auto last = math.divide(math.subtract(high.*part, a.*part), step);
            if (step.sign() < 0)
                std::swap(first, last);
            entries.push_back(first);
            exits.push_back(last);
        }
        return std::ranges::all_of(entries,
                                   [&](const auto& entry) {
                                       return math.compare(entry, one) < 0 &&
                                              std::ranges::all_of(
                                                  exits,
                                                  [&](const auto& exit) { return math.compare(entry, exit) < 0; });
                                   }) &&
               std::ranges::all_of(exits, [&](const auto& exit) { return math.compare(exit, zero) > 0; });
    };
    const auto two = wide_rational::from(2);
    const wide_xz middle{math.divide(math.add(low.x, high.x), two), math.divide(math.add(low.z, high.z), two)};
    bool inside = false;
    for (std::size_t at = 0; at < ring.size(); ++at) {
        const auto& a = ring[at];
        const auto& b = ring[(at + 1) % ring.size()];
        if (passes(a, b))
            return true;
        const bool below = math.compare(a.z, middle.z) <= 0;
        if (below != (math.compare(b.z, middle.z) <= 0))
            inside ^= (math.cross(a, b, middle).sign() > 0) == below;
    }
    return inside;
}

/// Every record of a map in format 9 with the place where it really stands. It looks at each of them for each window.
class every_record {
  public:
    explicit every_record(const scene_generation& nine) {
        for (const auto& floor : nine.lease().picture().surfaces) {
            const auto* pose = nine.pose({"Surface", floor.ground.id});
            floors_.emplace(floor.ground.id, effective_surface{floor.ground, {}, pose_of_row(pose)});
        }
        for (const auto* row : nine.metadata()) {
            if (row->key.kind != "Patch")
                continue;
            const auto key = filled(nine.patch(row->key.id)).key;
            const auto* floor = nine.ground()->surface(key.surface_id);
            auto opened = nine.ground()->open({{}, {0, 0}, {1, 1}, {}, {}, {}, {}, {}}, {.floors = {&floor, 1}});
            REQUIRE(std::holds_alternative<std::unique_ptr<acquisition_source>>(opened));
            auto answer = std::get<std::unique_ptr<acquisition_source>>(opened)->read(key);
            REQUIRE(std::holds_alternative<patch_answer>(answer.value));
            const auto& patch = patches_.emplace_back(std::get<patch_answer>(answer.value).patch);
            REQUIRE(patch);
            for (const auto& record : patch->data().records)
                records_.emplace(record_ref{record.id, patch->data().key}, &record);
        }
        for (const auto& [reference, record] : records_)
            if (const auto* pose = nine.pose({"Record", reference.id}))
                poses_.emplace(reference.id, filled(pose_of_row(pose)));
    }

    [[nodiscard]] std::vector<record_ref> over(const membership_rect& window) const {
        const fp::FpScope scope;
        std::vector<record_ref> found;
        for (const auto& [reference, record] : records_)
            if (touches(scope, *record, window))
                found.push_back(reference);
        return found;
    }

  private:
    struct reference_less {
        bool operator()(const record_ref& a, const record_ref& b) const noexcept {
            return compare_record_ref(a, b) < 0;
        }
    };

    static std::optional<space_pose> pose_of_row(const standalone_transform* row) {
        if (row == nullptr)
            return std::nullopt;
        return space_pose{row->pose.x, row->pose.y, row->pose.z, row->pose.yaw_radians, row->pose.scale};
    }

    [[nodiscard]] bool touches(const fp::FpScope& scope, const topology_record& record,
                               const membership_rect& window) const {
        if (const auto* ring = std::get_if<prism_domain>(&record.value))
            return ring_touches(scope, *ring, record.id, window);
        const auto cells = [&](patch_key_view lattice, std::span<const std::int32_t> slots) {
            const auto& floor = floors_.at(lattice.surface_id);
            const auto pose = floor.pose ? std::optional(pose_of(*floor.pose)) : std::nullopt;
            return std::ranges::any_of(slots, [&](std::int32_t slot) {
                const auto corners = lattice_value(
                    surface_cell_polygon(scope, floor.ground.frame, pose ? &*pose : nullptr, lattice, slot));
                membership_rect box{corners[0], corners[0]};
                for (const auto& corner : corners) {
                    box.minimum = {std::min(box.minimum.x, corner.x), std::min(box.minimum.z, corner.z)};
                    box.maximum = {std::max(box.maximum.x, corner.x), std::max(box.maximum.z, corner.z)};
                }
                return window.touches(box);
            });
        };
        if (const auto* footprint = std::get_if<space_footprint>(&record.value))
            return cells(footprint->lattice, footprint->slot_cells);
        if (const auto* opening = std::get_if<horizontal_opening>(&record.value))
            return cells(opening->patch, opening->slot_cells);
        const record_places places{[this](std::string_view id) -> const effective_surface& { return floors_.at(id); },
                                   [this](const record_ref& reference) -> const topology_record* {
                                       const auto at = records_.find(reference);
                                       return at != records_.end() ? at->second : nullptr;
                                   },
                                   [](std::string_view) { return std::optional<space_pose>(); },
                                   [](patch_key_view) { return true; }};
        return record_lies_over(scope, record, places, [&](const auto& extent) { return window.touches(extent); });
    }

    [[nodiscard]] bool ring_touches(const fp::FpScope& scope, const prism_domain& prism, std::string_view id,
                                    const membership_rect& window) const {
        const auto at = poses_.find(id);
        const auto pose = at != poses_.end() ? std::optional(pose_of(at->second)) : std::nullopt;
        auto low = window.minimum, high = window.maximum;
        exact_value step;
        require(exact_value::make(1, pose_quantum, step));
        for (const auto part : {&exact_xz::x, &exact_xz::z})
            if (const auto middle = low.*part; middle == high.*part) {
                require(middle.subtract(step, low.*part));
                require(middle.add(step, high.*part));
            }
        const auto& outline = prism.footprint;
        for (std::size_t part = 0; part < outline.rects.size() + outline.rings.size(); ++part) {
            const membership_prism_piece piece{outline, part};
            std::vector<wide_xz> ring;
            for (std::size_t vertex = 0; vertex < piece.size(); ++vertex) {
                exact_xz point{};
                require(frame_world(ground_frame{outline.frame, 0}, piece.address(vertex), point));
                ring.push_back(wide_xz::from(pose ? lattice_value(pose->xz(scope, point)) : point));
            }
            if (line_goes_around(ring, wide_xz::from(low), wide_xz::from(high)))
                return true;
        }
        return false;
    }

    std::map<std::string_view, effective_surface, std::less<>> floors_;
    std::vector<std::shared_ptr<const surface_patch>> patches_;
    std::map<record_ref, const topology_record*, reference_less> records_;
    std::map<std::string_view, space_pose, std::less<>> poses_;
};

} // namespace khaoz::worlddata::map::test_folder
