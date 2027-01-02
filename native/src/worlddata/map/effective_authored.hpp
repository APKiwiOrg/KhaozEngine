#pragma once

#include "effective_source_input.hpp"
#include "map_root.hpp"
#include "prefab_records.hpp"
#include "water_block.hpp"

#include <iterator>
#include <memory>
#include <optional>
#include <span>

namespace khaoz::worlddata::map {

struct map_tile_lists;
struct map_tile_placement;
class scene_roofs;

class effective_authored_instances {
  public:
    effective_authored_instances() noexcept = default;
    effective_authored_instances(std::span<const prefab_instance> values) noexcept : values_(values) {}
    explicit effective_authored_instances(std::span<const prefab_instance* const> references) noexcept
        : refs_(references) {}

    [[nodiscard]] std::size_t size() const noexcept { return refs_.empty() ? values_.size() : refs_.size(); }
    [[nodiscard]] bool empty() const noexcept { return size() == 0; }
    [[nodiscard]] const prefab_instance& operator[](std::size_t index) const noexcept {
        return refs_.empty() ? values_[index] : *refs_[index];
    }

    struct iterator {
        using value_type = prefab_instance;
        using difference_type = std::ptrdiff_t;
        using iterator_concept = std::forward_iterator_tag;

        const effective_authored_instances* instances{};
        std::size_t index{};

        [[nodiscard]] const prefab_instance& operator*() const noexcept { return (*instances)[index]; }
        iterator& operator++() noexcept {
            ++index;
            return *this;
        }
        iterator operator++(int) noexcept {
            auto previous = *this;
            ++*this;
            return previous;
        }
        bool operator==(const iterator&) const noexcept = default;
    };

    [[nodiscard]] iterator begin() const noexcept { return {this, 0}; }
    [[nodiscard]] iterator end() const noexcept { return {this, size()}; }

  private:
    std::span<const prefab_instance> values_;
    std::span<const prefab_instance* const> refs_;
};

template <typename Rows> [[nodiscard]] Rows effective_rows_or_empty(const std::optional<Rows>& rows) noexcept {
    return rows.value_or(Rows{});
}

struct effective_authored_patch {
    const surface_patch* patch;
    std::optional<digest256> digest;
    const held_record_ids* held = nullptr;
};

struct effective_authored_geometry {
    std::optional<std::span<const root_surface>> surfaces;
    std::optional<std::span<const effective_authored_patch>> patches;
    std::optional<std::span<const root_surface* const>> selected_surfaces{};
    std::shared_ptr<const void> backing{};

    template <typename Visit> void each_surface(Visit visit) const {
        if (selected_surfaces) {
            for (const auto* row : *selected_surfaces)
                visit(*row);
        } else {
            for (const auto& row : surfaces.value_or(std::span<const root_surface>{}))
                visit(row);
        }
    }
};

/// An absent list borrows the root list. An empty list selects no rows.
struct effective_authored_rows {
    std::optional<std::span<const prefab_placement>> placements;
    std::optional<effective_authored_instances> instances;
    std::optional<std::span<const prefab_attachment_transfer>> attachments;
    std::optional<std::span<const standalone_transform>> transforms;
    std::optional<std::span<const prefab_reference>> roofs;
    std::shared_ptr<const void> backing;
    effective_authored_geometry geometry;
    std::optional<std::span<const prefab_binding_transfer>> transfers;
    std::optional<std::span<const prefab_roof_link>> roof_links;
    std::optional<std::span<const prefab_roof_group>> roof_groups;
    std::optional<std::span<const prefab_light>> lights;
    std::optional<std::span<const prefab_marker>> markers;
    std::optional<std::span<const prefab_storey>> storeys;
    std::optional<std::span<const water_medium>> water_media;
    std::optional<std::span<const water_body>> water_bodies;
    /// The roofs of the whole map for a scene that holds a part of it. A whole document answers for itself.
    const scene_roofs* map_roofs = nullptr;
};

/// Retains the authored overrides and fills the defaults that the root already exposes as typed spans.
[[nodiscard]] effective_authored_rows effective_root_defaults(const map_root& root,
                                                              effective_authored_rows input) noexcept;

/// Converts a tile placement while borrowing its text from the retained tile.
[[nodiscard]] prefab_placement effective_placement(const map_tile_lists& lists, const map_tile_placement& item);

} // namespace khaoz::worlddata::map
