#pragma once

#include "worlddata/map/map_json.hpp"
#include "worlddata/map/paint_regions.hpp"
#include "worlddata/map/surface_patch.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <charconv>
#include <fstream>
#include <ostream>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::test::paint_fixture {

using namespace worlddata::map;

inline std::vector<std::string_view> fields(std::string_view row) {
    std::vector<std::string_view> result;
    for (auto end = row.find('\t'); end != std::string_view::npos; end = row.find('\t')) {
        result.push_back(row.substr(0, end));
        row.remove_prefix(end + 1);
    }
    result.push_back(row);
    return result;
}

template <typename T = std::int32_t> T integer(std::string_view text) {
    T result{};
    REQUIRE(parse_integer(text, result));
    return result;
}

inline double floating(std::string_view text) {
    std::uint64_t bits{};
    const auto parsed = std::from_chars(text.data(), text.data() + text.size(), bits, 16);
    REQUIRE(parsed.ec == std::errc{});
    REQUIRE(parsed.ptr == text.data() + text.size());
    return std::bit_cast<double>(bits);
}

struct descriptor {
    std::string id;
    std::string target;
    ground_surface surface;
    std::optional<space_pose> pose;
};

struct scene {
    explicit scene(const std::vector<std::string_view>& row)
        : name(row[2]), target(row[3]),
          limits{integer(row[5]), integer(row[6]), integer(row[7]), integer(row[8]), integer(row[9]), integer(row[10])},
          has_context(row[4] == "1"), status(static_cast<space_acquire_status>(integer<std::uint8_t>(row[11]))),
          includes_paint(row[12] == "1") {}

    void add(const std::vector<std::string_view>& row) {
        if (row[0] == "A") {
            carried.emplace(refusal_reason::work_capacity_exceeded);
            carried->budget(row[1]).actual_count(integer<std::int64_t>(row[2])).limit(integer<std::int64_t>(row[3]));
        } else if (row[0] == "S") {
            descriptor item{std::string(row[1]), row[5] == "-" ? std::string{} : std::string(row[5]), {}, {}};
            item.surface.role = integer<std::uint8_t>(row[2]);
            item.surface.policy = integer<std::uint8_t>(row[3]);
            item.surface.paint_priority = integer(row[4]);
            item.surface.frame = {{{integer(row[6]), integer(row[7])},
                                   {integer(row[8]), integer(row[9])},
                                   static_cast<row_direction>(integer<std::uint8_t>(row[10]))},
                                  0};
            descriptors.push_back(std::move(item));
        } else if (row[0] == "T") {
            REQUIRE_FALSE(descriptors.empty());
            REQUIRE(descriptors.back().id == row[1]);
            descriptors.back().pose =
                space_pose{floating(row[2]), floating(row[3]), floating(row[4]), floating(row[5]), floating(row[6])};
        } else if (row[0] == "P") {
            auto decoded =
                decode_surface_patch(row[4], {row[1], integer<std::int64_t>(row[2]), integer<std::int64_t>(row[3])});
            REQUIRE(std::holds_alternative<surface_patch>(decoded));
            patches.push_back(std::get<surface_patch>(std::move(decoded)));
        }
    }

    map_effective_view view() {
        surfaces.clear();
        reads.clear();
        for (auto& item : descriptors) {
            item.surface.id = item.id;
            auto color = item.target.empty() ? std::nullopt : std::optional<std::string_view>(item.target);
            surfaces.push_back({item.surface, {}, item.pose, color});
        }
        for (const auto& patch : patches)
            reads.push_back({patch.data().key, surface_patch_status::present, &patch, {}});
        constexpr static std::array roles{surface_role::support_floor, surface_role::ceiling,
                                          surface_role::paint_override};
        map_effective_view result{};
        result.scope.roles = includes_paint ? std::span(roles).first(3) : std::span(roles).first(1);
        result.status = status;
        result.surfaces = surfaces;
        result.reads = reads;
        result.has_effective_context = has_context;
        return result;
    }

    paint_allowance allowance() const noexcept { return {.acquired_capacity = carried ? &*carried : nullptr}; }

    std::string name;
    std::string target;
    space_refinement_limits limits;
    bool has_context;
    space_acquire_status status;
    bool includes_paint;
    std::optional<refusal> carried;
    std::vector<descriptor> descriptors;
    std::vector<surface_patch> patches;
    std::vector<effective_surface> surfaces;
    std::vector<space_patch_read> reads;
};

} // namespace khaoz::test::paint_fixture
