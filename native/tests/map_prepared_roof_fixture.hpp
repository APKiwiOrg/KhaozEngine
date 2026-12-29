#pragma once

#include "map_prepared_space_fixture.hpp"
#include "worlddata/map/roof_evaluation.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <limits>
#include <span>
#include <string_view>
#include <vector>

namespace map_space_tests {

class prepared_roof_fixture {
  public:
    prepared_roof_fixture(int seed, std::string_view geometry = {}, std::string_view fault = {})
        : spaces(seed, geometry, fault == "query-failure" ? query_failure_limits() : std::nullopt, false,
                 fault == "query-failure"),
          fault_(fault) {
        if (seed % 5 == 4)
            return;
        roofs_.assign({roof("a"), roof("b"), roof("c")});
        if (seed % 2 == 0) {
            roofs_.push_back(roof("d"));
            std::ranges::reverse(roofs_);
        }
        const std::vector<map::prefab_reference> rooms =
            seed % 3 == 0 ? std::vector{room("d-room")} : std::vector<map::prefab_reference>{};
        groups_ = {{"inner", rooms}, {"outer", rooms}};
        links_ = {{"a", roof("a"), rooms, {}, 1.5F},
                  {"b", roof("b"), {}, {group("outer")}, seed % 2 == 0 ? 1.5F : 1.75F},
                  {"c", roof("a"), {}, {group("inner")}, 1.25F}};
        if (fault == "duplicate-roof")
            roofs_[1] = roofs_[0];
        if (fault == "duplicate-group" || fault == "duplicate-header")
            groups_[1] = groups_[0];
        if (fault == "nested-group")
            groups_[1].rooms = {group("inner")};
        if (fault == "missing-room")
            links_[0].rooms = {room("missing")};
        if (fault == "repeated-room") {
            links_[0].rooms = {room("d-room"), room("d-room")};
            links_[0].groups = {group("outer")};
        }
        if (fault == "bad-first-link" || fault == "threshold-first" || fault == "missing-roof")
            links_[0].roof = roof("missing");
        if (fault == "bad-first-link" || fault == "threshold-first")
            links_[fault == "bad-first-link" ? 1 : 0].above_y = 1e-25F;
        if (fault == "missing-group" || fault == "duplicate-roof" || fault == "duplicate-group") {
            links_[0].groups = {group("missing")};
            if (fault != "missing-group")
                links_[0].above_y = 1e-25F;
        }
        if (fault.starts_with("header-") && geometry.empty())
            links_[0].above_y = 1e-25F;
        if (fault == "later-higher")
            links_[2].above_y = 1.75F;
        if (fault == "nan" || fault == "cold-reference-first")
            links_[0].above_y = std::numeric_limits<float>::quiet_NaN();
        if (fault == "positive-infinity")
            links_[0].above_y = std::numeric_limits<float>::infinity();
        if (fault == "negative-infinity")
            links_[0].above_y = -std::numeric_limits<float>::infinity();
        if (fault == "cold-overflow")
            links_[0].above_y = 1e-25F;
        if (fault == "cold-reference-first")
            links_[0].roof = roof("missing");
        if (fault == "empty-ids") {
            const auto placement = std::ranges::find(roofs_, "a", &map::prefab_reference::id);
            *placement = roof("");
            groups_[0].id = "";
            links_[0].roof = links_[2].roof = roof("");
            links_[2].groups = {group("")};
        }
    }

    [[nodiscard]] map::roof_intent_view intent() const noexcept { return {roofs_, groups_, links_}; }

    [[nodiscard]] std::vector<map::membership_frame_point> points() const {
        const auto& scope = spaces.view.scope;
        const auto frame = scope.frame;
        const auto x = spaces.centres[0].x.to_single() - static_cast<float>(frame.x) * 128.0F;
        const auto z = spaces.centres[0].z.to_single() - static_cast<float>(frame.z) * 128.0F;
        const map::membership_frame other{static_cast<std::int16_t>(frame.x + 1), frame.z};
        std::vector<map::membership_frame_point> points{{frame, x, std::nextafter(1.5F, 1.0F), z},
                                                        {frame, x, 1.5F, z},
                                                        {frame, x, std::nextafter(1.5F, 2.0F), z},
                                                        {other, x - 128.0F, 1.25F, z},
                                                        {frame, x, -1.0F, z},
                                                        {frame, scope.minimum.x - 2.0F, 1.25F, z}};
        if (fault_ == "missing-room" || fault_ == "later-higher") {
            points.push_back({frame, x, 1.125F, z});
            points.push_back({frame, x, fault_ == "missing-room" ? 1.375F : 1.625F, z});
        }
        return points;
    }

    prepared_fixture spaces;

  private:
    static map::prefab_reference roof(std::string_view id) noexcept { return {"world", "placement", id}; }
    static map::prefab_reference room(std::string_view id) noexcept { return {"world", "record", id}; }
    static map::prefab_reference group(std::string_view id) noexcept { return {"world", "roof-group", id}; }
    static std::optional<map::space_query_limits> query_failure_limits() noexcept {
        map::space_query_limits limits{};
        limits.record_reads = 0;
        return limits;
    }

    std::vector<map::prefab_reference> roofs_;
    std::vector<map::prefab_roof_group> groups_;
    std::vector<map::prefab_roof_link> links_;
    std::string_view fault_;
};

} // namespace map_space_tests
