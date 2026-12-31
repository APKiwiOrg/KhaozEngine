#pragma once

#include "folder_convert_memory.hpp"
#include "folder_plant_geometry.hpp"
#include "folder_plant_limits.hpp"
#include "foliage.hpp"
#include "foliage_rule_limit.hpp"
#include "foliage_rule_matches.hpp"
#include "map_text.hpp"
#include "prefab_records.hpp"

#include <cstdint>
#include <map>
#include <memory_resource>
#include <optional>
#include <set>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::map {

struct plant_reach_layer {
    std::int32_t number;
    float door_clearance;
};

/// Builds plant reach from effective owners and the layer rows of the pieces.
class folder_plant_links {
  public:
    folder_plant_links(const fp::FpScope& scope, folder_budget& budget,
                       std::uint64_t rule_limit = max_foliage_rule_checks)
        : scope_(scope), budget_(budget), rule_limit_(rule_limit), memory_(budget) {}

    void add_rules(std::int32_t number, const foliage::layer& layer);
    void add_rule(plant_reach_layer layer, const foliage::rule& rule);
    [[nodiscard]] bool wants_owner(thing_kind kind, std::string_view id,
                                   std::optional<std::string_view> asset_id = {}) const;
    /// Whether a mask has a room or another record as its owner.
    [[nodiscard]] bool wants_records() const noexcept { return wants_records_; }
    void add_mask(plant_reach_layer layer, const foliage::mask& mask);
    void add_settings_mask(plant_reach_layer layer, const foliage::mask& mask, square_place home);

    void add_owner(thing_kind kind, std::string_view id, square_place home, const effective_transform& pose,
                   const prefab_placement* placement = nullptr);
    void add_child(const prefab_child& child, square_place home, const effective_transform& pose);

    [[nodiscard]] std::span<const plant_entry> finish();
    [[nodiscard]] std::uint64_t held() const noexcept { return memory_.held(); }
    [[nodiscard]] const std::optional<plant_fanout>& largest() const noexcept { return largest_; }
    [[nodiscard]] const std::optional<plant_rule_work>& largest_rule_work() const noexcept {
        return largest_rule_work_;
    }

  private:
    struct owner_key {
        thing_kind kind;
        std::string_view id;

        auto operator<=>(const owner_key&) const = default;
    };
    struct shape {
        std::int32_t layer;
        foliage::rect footprint;
        std::optional<float> door;
    };
    using shapes = std::pmr::vector<shape>;
    using tag_rules = std::pmr::map<std::string_view, shapes, foliage_tag_less>;
    using layer_bounds = std::pmr::map<std::int32_t, foliage_bounds>;

    [[nodiscard]] std::string_view keep(std::string_view text);
    [[nodiscard]] std::string_view quoted(std::string_view text);
    void project(layer_bounds& bounds, const shape& part, const effective_transform& pose);
    void count_rules(square_place square, std::uint64_t count);
    void emit(plant_entry row, std::string_view owner, std::optional<std::string_view> mask_id = {});

    const fp::FpScope& scope_;
    folder_budget& budget_;
    std::uint64_t rule_limit_;
    conversion::conversion_memory memory_;
    std::pmr::set<std::pmr::string, std::less<>> texts_{&memory_};
    std::pmr::map<std::string_view, tag_rules, ordinal_less> rules_{&memory_};
    std::pmr::map<owner_key, shapes> masks_{&memory_};
    std::pmr::vector<plant_entry> links_{&memory_};
    std::optional<plant_fanout> largest_;
    bool wants_records_ = false;
    std::pmr::map<std::pair<std::int32_t, std::int32_t>, std::uint64_t> rule_checks_{&memory_};
    std::optional<plant_rule_work> largest_rule_work_;
};

} // namespace khaoz::worlddata::map
