#pragma once

#include "membership_bounds.hpp"
#include "membership_portal.hpp"
#include "membership_prism.hpp"
#include "membership_record_index.hpp"

#include <cstddef>
#include <span>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

enum class membership_room_failure : std::uint8_t { none, footprint, prism_count };

struct membership_prepared_prism {
    const topology_record* record;
    std::size_t space;
    std::size_t owner;
    std::size_t parent;
    exact_value lower;
    exact_value upper;
    membership_prism_rings rings;

    [[nodiscard]] bool contains(const fp::FpScope& scope, exact_xz point) const noexcept;
};

class membership_prepared_view {
  public:
    [[nodiscard]] static std::variant<membership_prepared_view, membership_prepare_failure>
    build(const map_effective_view& view, membership_prepare_limits limits = {}, bool scene_complete = true);
    static void build(const map_effective_view&&, membership_prepare_limits = {}, bool = true) = delete;

    [[nodiscard]] const map_effective_view& source() const noexcept { return *source_; }
    [[nodiscard]] map_effective_view indexed_view() const noexcept { return records_.bind(*source_); }
    [[nodiscard]] const membership_space_index& spaces() const noexcept { return spaces_; }
    [[nodiscard]] const membership_cells& cells() const noexcept { return cells_; }
    [[nodiscard]] std::span<const membership_opening> openings() const noexcept { return openings_; }
    [[nodiscard]] std::span<const membership_footprint> footprints() const noexcept { return footprints_; }
    [[nodiscard]] std::span<const membership_prepared_portal> portals() const noexcept { return portals_; }
    [[nodiscard]] std::span<const membership_prepared_prism> prisms() const noexcept { return prisms_; }
    [[nodiscard]] std::size_t parts() const noexcept { return query_limited_ ? 0 : parts_or_prism_count_; }
    [[nodiscard]] std::size_t prism_vertices() const noexcept { return prism_vertices_; }
    [[nodiscard]] membership_room_failure room_failure() const noexcept { return room_failure_; }
    [[nodiscard]] std::optional<membership_count_refusal> query_refusal() const noexcept {
        return query_limited_ ? membership_prism_refusal({.records = parts_or_prism_count_, .corners = prism_vertices_},
                                                         source_->scope.limits)
                              : std::nullopt;
    }

  private:
    friend class membership_preparation;
    membership_prepared_view(const map_effective_view& view, membership_record_index records,
                             membership_space_index spaces, membership_cells cells) noexcept;

    const map_effective_view* source_;
    membership_record_index records_;
    membership_space_index spaces_;
    membership_cells cells_;
    std::vector<membership_opening> openings_;
    std::vector<membership_footprint> footprints_;
    std::vector<membership_prepared_portal> portals_;
    std::vector<membership_prepared_prism> prisms_;
    std::size_t parts_or_prism_count_ = 0;
    std::size_t prism_vertices_ = 0;
    membership_room_failure room_failure_ = membership_room_failure::none;
    bool query_limited_ = false;
};

/// The borrowed acquisition outlives every stage and the finished view.
class membership_preparation {
  public:
    enum class measurement : std::uint8_t { membership, scene_header };

    [[nodiscard]] static std::variant<membership_preparation, membership_prepare_failure>
    measure(const map_effective_view& view, membership_prepare_limits limits, bool scene_complete,
            measurement mode = measurement::membership);
    static void measure(const map_effective_view&&, membership_prepare_limits, bool,
                        measurement = measurement::membership) = delete;

    [[nodiscard]] const membership_inventory& inventory() const noexcept { return inventory_; }
    /// The bytes of the indexes and of the walks that built them.
    [[nodiscard]] std::size_t storage_bytes() const noexcept { return storage_; }
    [[nodiscard]] std::size_t planning_bytes() const noexcept { return demands_.retained_bytes(); }
    [[nodiscard]] std::span<const topology_record* const> records() const noexcept { return records_.witness_order(); }
    [[nodiscard]] const membership_space_index& spaces() const noexcept { return spaces_; }
    [[nodiscard]] map_effective_view indexed_view() const noexcept { return records_.bind(*source_); }
    [[nodiscard]] std::optional<membership_prepare_failure> preflight(const fp::FpScope& scope) const;
    [[nodiscard]] std::optional<membership_prepare_failure>
    preflight_geometry(const fp::FpScope& scope, membership_prepare_limits workspace = {}) const;
    void admit_scene_bytes(std::size_t bytes, membership_byte_refusal& refusal) noexcept;
    [[nodiscard]] std::optional<membership_prepare_failure> plan(membership_demand_counts* counts = nullptr);
    [[nodiscard]] std::variant<membership_prepared_view, membership_prepare_failure>
    finish(const fp::FpScope& scope, membership_face_allowance* faces = nullptr,
           membership_geometry_counts* counts = nullptr, std::size_t* remaining_bytes = nullptr) &&;

  private:
    membership_preparation(const map_effective_view& view, membership_record_index records,
                           membership_space_index spaces, membership_inventory inventory,
                           membership_prepare_limits limits, std::size_t storage);

    const map_effective_view* source_;
    membership_record_index records_;
    membership_space_index spaces_;
    membership_inventory inventory_;
    membership_demands demands_;
    membership_prepare_limits limits_;
    std::size_t storage_;
};

} // namespace khaoz::worlddata::map
