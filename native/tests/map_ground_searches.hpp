#pragma once

#include "map_moved_ground.hpp"

#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/scene_manifest.hpp"
#include "worlddata/map/scoped_scene.hpp"

#include <doctest/doctest.h>

#include <cmath>
#include <compare>
#include <cstddef>
#include <cstdint>
#include <map>
#include <memory>
#include <set>
#include <string>
#include <string_view>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map::test_folder {

/// A patch by its floor and its slot.
struct patch_place {
    std::string floor;
    std::int64_t x = 0;
    std::int64_t z = 0;

    friend auto operator<=>(const patch_place&, const patch_place&) = default;
};

inline patch_place place_of_patch(patch_key_view key) { return {std::string(key.surface_id), key.slot_x, key.slot_z}; }

inline std::string text_of(const patch_place& place) {
    return place.floor + "/" + std::to_string(place.x) + "/" + std::to_string(place.z);
}

/// The patches that a window searches around, and what each of these searches reads.
using ground_searches = std::map<patch_place, std::set<patch_place>>;

/// A ground that notes the searches in it.
class noted_ground final : public stored_ground {
  public:
    explicit noted_ground(std::shared_ptr<const stored_ground> ground) : ground_(std::move(ground)) {}

    [[nodiscard]] std::string_view snapshot_id() const noexcept override { return ground_->snapshot_id(); }
    [[nodiscard]] std::string_view root_sha256() const noexcept override { return ground_->root_sha256(); }
    [[nodiscard]] std::string_view folder() const noexcept override { return ground_->folder(); }
    [[nodiscard]] const map_surface* surface(std::string_view id) const override { return ground_->surface(id); }
    [[nodiscard]] lattice_result<std::vector<record_ref>> over(const membership_rect& window) const noexcept override {
        return ground_->over(window);
    }
    [[nodiscard]] ground_session open(const space_scope& scope, const ground_options& options) const noexcept override {
        auto inner = ground_->open(scope, options);
        auto* session = std::get_if<std::unique_ptr<acquisition_source>>(&inner);
        if (session == nullptr || !options.around_patch)
            return inner;
        std::set<patch_place>* read = nullptr;
        note([&] { read = &searches_[searched(scope, options.floors.front()->ground)]; });
        if (read == nullptr)
            return inner;
        return std::make_unique<noting_session>(std::move(*session), *this, *read);
    }
    /// Whether every search found room for its note.
    [[nodiscard]] bool complete() const noexcept { return complete_; }
    [[nodiscard]] const ground_searches& searches() const noexcept { return searches_; }

  private:
    class noting_session final : public passing_session {
      public:
        noting_session(std::unique_ptr<acquisition_source> inner, const noted_ground& ground,
                       std::set<patch_place>& read)
            : passing_session(std::move(inner)), ground_(ground), read_(read) {}

        acquisition_observation<patch_answer> read(patch_key_view key) noexcept override {
            ground_.note([&] { read_.insert(place_of_patch(key)); });
            return passing_session::read(key);
        }

      private:
        const noted_ground& ground_;
        std::set<patch_place>& read_;
    };

    template <typename Write> void note(const Write& write) const noexcept {
        try {
            write();
        } catch (...) {
            complete_ = false;
        }
    }

    /// The patch in whose middle the middle of the search lies.
    static patch_place searched(const space_scope& scope, const ground_surface& floor) {
        const auto cell = floor.frame.lattice.cell_unit_metres;
        const auto side = static_cast<double>(slot_cells_per_side * cell.numerator) / cell.denominator;
        const auto slot = [&](std::int32_t frame, float minimum, float maximum) {
            return std::floor((frame * 128.0 + (static_cast<double>(minimum) + maximum) / 2) / side);
        };
        const auto x = slot(scope.frame.x, scope.minimum.x, scope.maximum.x);
        const auto z = slot(scope.frame.z, scope.minimum.z, scope.maximum.z);
        const auto to_south = floor.frame.lattice.rows == row_direction::positive_z;
        return {std::string(floor.id), static_cast<std::int64_t>(x), static_cast<std::int64_t>(to_south ? z : -1 - z)};
    }

    std::shared_ptr<const stored_ground> ground_;
    mutable ground_searches searches_;
    mutable bool complete_ = true;
};

struct window_searches {
    ground_searches around;
    /// How often the window looked at the ground that it had put together.
    std::int32_t views = 0;
    /// The patches that the window reads, and those of them that it holds whole.
    std::set<patch_place> seen;
    std::set<patch_place> whole;
    std::set<std::string> records;
    std::set<std::string> required;
};

inline window_searches searches_of(const scene_manifest& manifest, const std::shared_ptr<const scene_source>& source,
                                   const scene_scope& scope) {
    const auto ground = std::make_shared<const noted_ground>(source->ground());
    const auto answer = acquire_scene(manifest, std::make_shared<const scene_on_ground>(source, ground), scope, {});
    REQUIRE(answer.scene);
    REQUIRE(ground->complete());
    REQUIRE(ground->searches().size() == answer.work.native_queries);
    window_searches found{ground->searches(),
                          answer.work.patch_scopes - static_cast<std::int32_t>(answer.work.native_queries),
                          {},
                          {},
                          {},
                          {}};
    for (const auto& record : answer.scene->surface_view().records)
        found.records.emplace(record.reference.id);
    for (const auto& read : answer.scene->surface_view().reads)
        if (read.status == surface_patch_status::present) {
            found.seen.insert(place_of_patch(read.key));
            if (!read.aside)
                found.whole.insert(place_of_patch(read.key));
        }
    for (const auto& row : answer.witness.required)
        found.required.insert(std::string(row.kind) + " " + std::string(row.id));
    return found;
}

} // namespace khaoz::worlddata::map::test_folder
