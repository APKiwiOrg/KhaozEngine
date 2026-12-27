#include "map_tile_read.hpp"

#include "decoded_file.hpp"
#include "member_check.hpp"
#include "member_name.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <new>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

void check_tile_syntax(std::string_view text) {
    json::token_reader reader(text);
    try {
        while (reader.read() != json::token::end) {
        }
    } catch (const json::read_error&) {
        const auto before = text.substr(0, reader.position());
        const auto line_start = before.rfind('\n') + 1;
        reject(refusal(refusal_reason::schema_malformed)
                   .line_number(std::ranges::count(before, '\n'))
                   .byte_position_in_line(static_cast<std::int64_t>(before.size() - line_start)));
    }
}

map_tile_lists read_tile_lists(std::string_view bytes) {
    const auto text = decoded_file(bytes);
    check_tile_syntax(text);
    const auto root = json_value::document(text);
    if (root.kind() != json_kind::object)
        reject(refusal(refusal_reason::schema_object_required).field_path("$"));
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
