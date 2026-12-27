#include "typed_value.hpp"

#include <cmath>
#include <limits>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

constexpr std::int64_t deltas_per_tile = 1024;
constexpr float default_cell_size = 0.5F;

struct sculpt_tile {
    std::int32_t index;
    std::optional<std::int32_t> x;
    std::optional<std::int32_t> z;

    [[nodiscard]] refusal keyed(reason code, std::string_view path) const noexcept {
        auto refused = refusal(code).field_path(path).index(index);
        if (x && z)
            refused.sculpt_tile_x(*x).sculpt_tile_z(*z);
        return refused;
    }
};

std::int32_t read_coordinate(const json_value& value, std::string_view path) {
    const auto read = value.kind() == json_kind::number ? whole_of(value) : std::nullopt;
    if (!read || *read < std::numeric_limits<std::int32_t>::min() || *read > std::numeric_limits<std::int32_t>::max())
        refuse_value(path);
    return static_cast<std::int32_t>(*read);
}

void check_deltas(const json_value& value, const sculpt_tile& tile, const std::string& path, std::string_view outer) {
    if (value.kind() != json_kind::array)
        surface_detail::reject_surface(tile.keyed(reason::schema_array_required, path));
    std::int64_t count = 0;
    const auto mismatch = [&] {
        surface_detail::reject_surface(
            tile.keyed(reason::schema_array_length_mismatch, path).actual_count(count).expected_count(deltas_per_tile));
    };
    value.for_each_element([&](std::size_t, const json_value& delta) {
        if (count >= deltas_per_tile) {
            ++count;
            mismatch();
        }
        if (delta.kind() != json_kind::number)
            refuse_value(outer);
        ++count;
    });
    if (count != deltas_per_tile)
        mismatch();
}

void check_tile(const json_value& from, std::int32_t index, std::string_view outer) {
    const auto path = "$.tiles[" + std::to_string(index) + ']';
    sculpt_tile tile{index, {}, {}};
    if (from.kind() != json_kind::object)
        surface_detail::reject_surface(
            refusal(reason::schema_object_required).field_path(std::string_view(path)).index(index));
    bool deltas = false;
    from.for_each_member([&](const raw_text& raw, const json_value& value) {
        const auto name = readable_text(raw);
        if (name == "tileX") {
            tile.x = read_coordinate(value, outer);
        } else if (name == "tileZ") {
            tile.z = read_coordinate(value, outer);
        } else if (name == "deltas") {
            check_deltas(value, tile, path + ".deltas", outer);
            deltas = true;
        }
    });
    if (!deltas)
        surface_detail::reject_surface(tile.keyed(reason::schema_member_missing, path + ".deltas"));
}

} // namespace

float check_terrain_overrides(const json_value& from, value_reading& reading) {
    float cell_size = default_cell_size;
    if (from.kind() == json_kind::null)
        return cell_size;
    if (from.kind() != json_kind::object)
        surface_detail::reject_surface(refusal(reason::schema_object_required).field_path("$"));
    from.for_each_member([&](const raw_text& raw, const json_value& value) {
        const auto name = readable_text(raw);
        if (name == "cellSize") {
            if (value.kind() != json_kind::number)
                refuse_value(reading.path);
            cell_size = binary32_of(reading, value);
        } else if (name == "tiles") {
            if (value.kind() != json_kind::array)
                surface_detail::reject_surface(refusal(reason::schema_array_required).field_path("$.tiles"));
            value.for_each_element([&](std::size_t index, const json_value& tile) {
                check_tile(tile, static_cast<std::int32_t>(index), reading.path);
            });
        }
    });
    // C# fails here with an argument error of its own.
    if (!(cell_size > 0.0F) || std::isinf(cell_size))
        refuse_unreadable();
    return cell_size;
}

} // namespace khaoz::worlddata::map
