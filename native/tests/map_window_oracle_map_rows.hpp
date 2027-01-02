#pragma once

#include "map_window_oracle_maps.hpp"

#include "worlddata/map/ground_lattice.hpp"
#include "worlddata/map/ground_surface.hpp"
#include "worlddata/map/patch_storage.hpp"
#include "worlddata/map/root_surfaces.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <cstddef>
#include <cstdint>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace map_window_oracle {

using namespace khaoz::worlddata::map;
using khaoz::worlddata::digest256;

struct map_rows {
    std::ostringstream surfaces;
    std::ostringstream patches;
    std::ostringstream placements;
    std::ostringstream poses;
    std::vector<map_border> borders;
    bool first_surface = true;
    bool first_patch = true;
    unsigned numeric_ids = 0;
};

struct floor_spec {
    std::string_view id;
    std::int32_t numerator;
    std::int32_t denominator;
    std::int32_t height;
    surface_role role = surface_role::support_floor;
    row_direction rows = row_direction::positive_z;
    std::string_view painted_floor{};
};

inline constexpr std::uint16_t ground_material = 1;
inline constexpr std::uint16_t paint_material = 3;

class floor_rows {
  public:
    floor_rows(map_rows& map, floor_spec floor) : map_(map), floor_(floor) {}

    void patch(patch_key_view key, std::span<const topology_record> records = {}, std::int32_t x = 0,
               std::int32_t z = 0, std::int32_t side = 2, bool opening_at_start = false) {
        const auto length = static_cast<std::size_t>(side);
        const auto total = length * length;
        const std::vector<std::int32_t> heights((length + 1) * (length + 1), floor_.height);
        const auto material = floor_.role == surface_role::paint_override ? paint_material : ground_material;
        const std::vector<surface_cell> cells(total, {material, 0, 0, 0, 0, 0});
        std::vector<std::uint64_t> presence((total + 63) / 64, ~std::uint64_t{0});
        if (total % 64 != 0)
            presence.back() = (std::uint64_t{1} << (total % 64)) - 1;
        if (opening_at_start)
            presence.front() &= ~std::uint64_t{1};
        append_patch(key, {x, z, side, side}, heights, cells, presence, records);
    }

    void band_patch(patch_key_view key, std::span<const surface_cell> cells, std::span<const std::uint64_t> presence) {
        constexpr auto side = static_cast<std::int32_t>(slot_cells_per_side);
        const std::vector<std::int32_t> heights(static_cast<std::size_t>((side + 1) * (side + 1)), floor_.height);
        append_patch(key, {0, 0, side, side}, heights, cells, presence, {});
    }

    void border(patch_key_view key) {
        const auto cell = static_cast<float>(floor_.numerator) / static_cast<float>(floor_.denominator);
        map_.borders.push_back(
            {static_cast<float>(key.slot_x * 64) * cell, static_cast<float>(key.slot_z * 64) * cell, cell});
    }

    void finish() {
        const khaoz::fp::FpScope fp;
        root_surface surface{};
        surface.id = floor_.id;
        surface.role = static_cast<std::int64_t>(floor_.role);
        surface.frame =
            root_frame{{floor_.numerator, floor_.denominator}, {1, 100}, static_cast<std::int64_t>(floor_.rows), 0};
        if (!floor_.painted_floor.empty())
            surface.paint_target_surface_id = floor_.painted_floor;
        const auto digest = surface_digest(surface, patch_list_text(std::move(digests_), fp), fp);
        REQUIRE(digest);
        if (!std::exchange(map_.first_surface, false))
            map_.surfaces << ',';
        map_.surfaces << "{\"id\":\"" << floor_.id << R"(","frame":{"cellUnitMetres":{"numerator":)" << floor_.numerator
                      << ",\"denominator\":" << floor_.denominator
                      << R"(},"heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":")"
                      << (floor_.rows == row_direction::negative_z ? "NegativeZ" : "PositiveZ")
                      << R"(","datum":"WorldY0"},)"
                      << R"("role":")" << role_name() << R"(","presencePolicy":"Native",)";
        if (!floor_.painted_floor.empty())
            map_.surfaces << R"("paintTargetSurfaceId":")" << floor_.painted_floor << R"(",)";
        map_.surfaces << R"("semanticSha256":")" << digest.value_or("") << "\"}";
    }

  private:
    std::string_view role_name() const {
        return floor_.role == surface_role::ceiling          ? "Ceiling"
               : floor_.role == surface_role::paint_override ? "PaintOverride"
                                                             : "SupportFloor";
    }

    void append_patch(patch_key_view key, patch_rectangle rectangle, std::span<const std::int32_t> heights,
                      std::span<const surface_cell> cells, std::span<const std::uint64_t> presence,
                      std::span<const topology_record> records) {
        const auto payload = patch_storage::retain_view({key, rectangle, heights, cells, presence, {}, {}, records});
        const auto digest = surface_patch_digest(payload);
        if (const auto* error = std::get_if<refusal>(&digest))
            FAIL("Generated patch refused " << key.surface_id << '/' << key.slot_x << '/' << key.slot_z
                                            << " field=" << error->field_path().view()
                                            << " reason=" << static_cast<unsigned>(error->reason));
        REQUIRE(std::holds_alternative<digest256>(digest));
        digests_.push_back({key, std::get<digest256>(digest)});
        const auto encoded = encode_surface_patch(payload);
        REQUIRE(std::holds_alternative<std::string>(encoded));
        if (!std::exchange(map_.first_patch, false))
            map_.patches << ',';
        map_.patches << std::get<std::string>(encoded);
    }

    map_rows& map_;
    floor_spec floor_;
    std::vector<patch_digest> digests_;
};

void surface_pose(map_rows& map, std::string_view id, double x, double z, double yaw, double scale);
[[nodiscard]] std::string encode_map(const map_rows& map, bool uses_storeys);

} // namespace map_window_oracle
