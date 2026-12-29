#pragma once

#include "building_records.hpp"
#include "exact_value.hpp"
#include "membership_byte_request.hpp"

#include <cstddef>
#include <cstdint>
#include <span>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {

struct membership_observation;
class roof_intent_index;

enum class roof_mode : std::uint8_t { automatic, always_visible, always_hidden };

struct roof_intent_row {
    std::string_view roof;
    bool colour_visible = true;
    bool cast_shadows = true;
    bool camera_boom_blocks = true;
    bool sky_picking_blocks = true;
};

struct roof_intent_view {
    std::span<const prefab_reference> roofs;
    std::span<const prefab_roof_group> groups;
    std::span<const prefab_roof_link> links;
};

void require_roof_mode(roof_mode mode);

/// Immutable links and initial rows. The authored ids outlive the prepared intent and its results.
class roof_intent {
  public:
    [[nodiscard]] bool build(roof_intent_view source, const roof_intent_index& index, std::size_t& bytes,
                             membership_byte_refusal& refusal);

    [[nodiscard]] std::vector<roof_intent_row> make_rows() const { return rows_; }
    void evaluate(const membership_observation& observation, roof_mode mode, std::span<roof_intent_row> rows) const;

  private:
    struct intent_link {
        std::size_t roof;
        exact_value above_y;
    };
    using room_edge = std::pair<std::string_view, std::size_t>;
    using group_edge = std::pair<std::size_t, std::size_t>;

    std::vector<roof_intent_row> rows_;
    std::vector<intent_link> links_;
    std::vector<room_edge> direct_;
    std::vector<room_edge> room_groups_;
    std::vector<group_edge> group_links_;
};

[[nodiscard]] std::vector<roof_intent_row>
evaluate_cold_roof_intent(roof_intent_view source, const membership_observation& observation, roof_mode mode);

} // namespace khaoz::worlddata::map
