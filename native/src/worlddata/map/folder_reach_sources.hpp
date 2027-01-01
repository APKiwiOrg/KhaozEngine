#pragma once

#include "folder_back_links.hpp"
#include "folder_plant_links.hpp"

#include <map>
#include <memory_resource>
#include <span>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map {

class folder_settings;
class page_sources;
struct effective_child;
struct object_row;
struct square_pieces;
struct name_table;
struct name_entry;
struct reach_entry;
struct map_pieces;

/// Collects the owner data needed to write plant and back reach.
class folder_reach_sources {
  public:
    folder_reach_sources(const fp::FpScope& scope, const map_pieces& pieces, folder_budget& budget);

    void grouped(const prefab_child& row, const effective_child& effective, square_place home);
    void building_roofs(std::string_view id, square_place home, std::span<const prefab_reference> roofs);
    void placement(const object_row& row, std::string_view text, const effective_transform& pose, square_place home);
    void standalone(const square_pieces& square, const page_sources& sources);
    void paint(thing_kind kind, std::string_view owner, square_place home, std::string_view target);

    void finish(const name_table& names);
    /// What it has charged and still holds.
    [[nodiscard]] std::uint64_t held() const noexcept { return memory_.held() + backs_.held() + plants_.held(); }

    template <typename Visit> void each_square(const Visit& visit) const {
        for (const auto& plant : plant_rows_)
            visit(plant.square);
        for (const auto& back : back_rows_)
            visit(back.square);
    }

    [[nodiscard]] std::string write_region_reach(square_place region, std::string_view map_id,
                                                 std::span<const square_place> squares,
                                                 std::span<const reach_entry> things,
                                                 std::span<const name_entry> names);
    [[nodiscard]] const std::optional<plant_fanout>& largest() const noexcept { return plants_.largest(); }
    [[nodiscard]] const std::optional<plant_rule_work>& largest_rule_work() const noexcept {
        return plants_.largest_rule_work();
    }

  private:
    void read_layers(const folder_settings& settings);
    void read_masks(const map_pieces& pieces);

    const fp::FpScope& scope_;
    folder_budget& budget_;
    conversion::conversion_memory memory_;
    std::pmr::map<std::int32_t, plant_reach_layer> layers_{&memory_};
    folder_back_links backs_;
    folder_plant_links plants_;
    std::span<const plant_entry> plant_rows_{};
    std::span<const back_entry> back_rows_{};
};

} // namespace khaoz::worlddata::map
