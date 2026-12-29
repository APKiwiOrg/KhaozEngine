#include "map_tile_read.hpp"

#include "decoded_file.hpp"
#include "map_json_syntax.hpp"
#include "member_check.hpp"
#include "member_name.hpp"

#include "common/fp_scope.hpp"

#include <new>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

/// Refuses a tile with too many rows before a row is made, since one takes many times the bytes of an empty object.
void require_tile_rows(const json_value& root) {
    std::int64_t rows = 0;
    root.for_each_member([&](const raw_text& raw, const json_value& value) {
        // A name that C# cannot read is refused by the member checks.
        const auto name = value.kind() == json_kind::array ? raw.decoded() : std::nullopt;
        if (name && (same_member_name(*name, "placements") || same_member_name(*name, "spawns") ||
                     same_member_name(*name, "playerSpawns") || same_member_name(*name, "sculpt")))
            value.for_each_element([&](std::size_t, const json_value&) { ++rows; });
    });
    if (rows > max_map_tile_rows)
        reject(refusal(refusal_reason::work_capacity_exceeded)
                   .budget("MaxTileRows")
                   .actual_count(rows)
                   .limit(max_map_tile_rows));
}

map_tile_lists read_tile_lists(std::string_view bytes) {
    if (bytes.size() > max_map_tile_bytes)
        reject(refusal(refusal_reason::work_capacity_exceeded)
                   .budget("MaxTileBytes")
                   .actual_byte_count(static_cast<std::int64_t>(bytes.size()))
                   .limit(static_cast<std::int64_t>(max_map_tile_bytes)));
    const auto text = decoded_file(bytes);
    const auto spans = check_map_json_syntax(text);
    const auto root = json_value::document(text, &spans);
    if (root.kind() != json_kind::object)
        reject(refusal(refusal_reason::schema_object_required).field_path("$"));
    require_tile_rows(root);
    require_unique_members(root);
    check_tile_members(root);
    if (!root.has_readable_text())
        refuse_unreadable();

    const fp::FpScope document_fp;
    value_reading reading{document_fp, {}};
    map_tile_reader result(reading);
    root.for_each_member([&](const raw_text& raw, const json_value& value) {
        const auto name = readable_text(raw);
        const path_step step(reading, name);
        if (same_member_name(name, "placements"))
            result.placements(value);
        else if (same_member_name(name, "spawns"))
            result.spawns(value);
        else if (same_member_name(name, "playerSpawns"))
            result.player_spawns(value);
        else if (same_member_name(name, "sculpt"))
            result.sculpt(value, false);
        else if (value.kind() != json_kind::null && value.kind() != json_kind::string)
            refuse_value(reading.path);
    });
    result.finish_sculpt();
    return std::move(result.lists);
}

} // namespace

map_tile_result parse_map_tile(std::string_view bytes, map_tile_coord coord, std::string_view source,
                               std::string_view path) noexcept {
    try {
        return map_tile_content{coord, read_tile_lists(bytes)};
    } catch (const refusal_error& error) {
        auto detail = error.detail;
        return detail.source_name(source).path(path).tile_x(coord.x).tile_z(coord.z);
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(refusal_reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
