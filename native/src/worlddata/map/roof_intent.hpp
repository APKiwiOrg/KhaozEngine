#pragma once

#include "building_records.hpp"
#include "exact_value.hpp"

#include <cstddef>
#include <cstdint>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

struct membership_observation;
enum class membership_prepare_status : std::uint8_t;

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
    [[nodiscard]] static membership_prepare_status preflight(roof_intent_view source) noexcept;

    explicit roof_intent(roof_intent_view source);

    [[nodiscard]] std::vector<roof_intent_row> make_rows() const { return rows_; }
    void evaluate(const membership_observation& observation, roof_mode mode, std::span<roof_intent_row> rows) const;

  private:
    struct room_link {
        std::string_view room;
        std::size_t roof;
        exact_value above_y;
    };

    std::vector<roof_intent_row> rows_;
    std::vector<room_link> links_;
};

} // namespace khaoz::worlddata::map
