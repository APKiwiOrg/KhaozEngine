#include "map_tile_read.hpp"

#include "../json/json_reader.hpp"

#include "member_name.hpp"
#include "root_table.hpp"

#include <charconv>
#include <limits>
#include <utility>

namespace khaoz::worlddata::map {

template <typename Read> void map_tile_reader::fields(const json_value& object, Read read) {
    if (object.kind() != json_kind::object)
        refuse_value(reading_.path);
    object.for_each_member([&](const raw_text& raw, const json_value& value) {
        const auto name = readable_text(raw);
        const path_step member(reading_, name);
        read(name, value);
    });
}

template <typename Row, typename Read>
void map_tile_reader::rows(const json_value& value, map_tile_rows<Row>& result, Read read) {
    if (value.kind() == json_kind::null) {
        result.reset();
        return;
    }
    if (value.kind() != json_kind::array)
        refuse_value(reading_.path);
    // A row takes many times the bytes of an empty object, so the list is made once and never grows.
    std::size_t count = 0;
    value.for_each_element([&](std::size_t, const json_value& item) {
        if (root_checked_ && item.kind() == json_kind::null)
            refuse_value(reading_.path);
        ++count;
    });
    auto& list = result.emplace();
    list.reserve(count);
    value.for_each_element([&](std::size_t index, const json_value& item) {
        const path_step element(reading_, index);
        if (item.kind() == json_kind::null)
            list.emplace_back();
        else
            read(list.emplace_back(std::in_place).value(), item);
    });
}

map_tile_text map_tile_reader::text(const json_value& value) {
    if (value.kind() == json_kind::null)
        return map_tile_text::null();
    if (value.kind() != json_kind::string)
        refuse_value(reading_.path);
    const auto raw = value.string();
    const auto start = lists.text.size();
    if (!raw.escaped && raw.fault == json::text_fault::none)
        lists.text.append(raw.raw);
    else
        lists.text.append(readable_text(raw));
    return {start, lists.text.size() - start};
}

map_tile_tags map_tile_reader::tags(const json_value& value) {
    if (value.kind() == json_kind::null)
        return std::nullopt;
    if (value.kind() != json_kind::array)
        refuse_value(reading_.path);
    std::vector<map_tile_text> result;
    value.for_each_element([&](std::size_t index, const json_value& item) {
        const path_step element(reading_, index);
        result.push_back(text(item));
    });
    return result;
}

float map_tile_reader::number(const json_value& value) const {
    if (value.kind() != json_kind::number)
        refuse_value(reading_.path);
    return binary32_of(reading_, value);
}

std::optional<float> map_tile_reader::optional_number(const json_value& value) const {
    if (value.kind() == json_kind::null)
        return std::nullopt;
    return number(value);
}

std::int32_t map_tile_reader::coordinate(const json_value& value) const {
    const auto parsed = value.kind() == json_kind::number ? whole_of(value) : std::nullopt;
    if (!parsed || *parsed < std::numeric_limits<std::int32_t>::min() ||
        *parsed > std::numeric_limits<std::int32_t>::max())
        refuse_value(reading_.path);
    return static_cast<std::int32_t>(*parsed);
}

bool map_tile_reader::boolean(const json_value& value) const {
    if (value.kind() != json_kind::boolean)
        refuse_value(reading_.path);
    return value.boolean();
}

std::optional<map_tile_binding> map_tile_reader::binding(const json_value& value) {
    if (value.kind() == json_kind::null)
        return std::nullopt;
    map_tile_binding result;
    fields(value, [&](std::string_view name, const json_value& item) {
        if (same_member_name(name, "kind")) {
            const auto member = members_of(type_named("MapSupportBinding")).front();
            const auto parsed = read_string_enum(item, enum_at(value_at(member.value).reference));
            if (!parsed)
                refuse_value(reading_.path);
            result.kind = *parsed;
        } else if (same_member_name(name, "surfaceId")) {
            result.surface_id = text(item);
        } else if (same_member_name(name, "spaceId")) {
            result.space_id = text(item);
        } else if (same_member_name(name, "referenceY")) {
            result.reference_y = optional_number(item);
        } else if (same_member_name(name, "searchBelow")) {
            result.search_below = optional_number(item);
        } else if (same_member_name(name, "searchAbove")) {
            result.search_above = optional_number(item);
        }
    });
    return result;
}

bool map_tile_reader::entity_field(std::string_view name, const json_value& value, map_tile_entity& row) {
    if (same_member_name(name, "id"))
        row.id = text(value);
    else if (same_member_name(name, "x"))
        row.x = number(value);
    else if (same_member_name(name, "z"))
        row.z = number(value);
    else if (same_member_name(name, "tags"))
        row.tags = tags(value);
    else
        return false;
    return true;
}

void map_tile_reader::placements(const json_value& value) {
    rows(value, lists.placements, [&](map_tile_placement& row, const json_value& item) {
        fields(item, [&](std::string_view name, const json_value& field) {
            if (entity_field(name, field, row))
                return;
            if (same_member_name(name, "kind")) {
                row.kind = text(field);
            } else if (same_member_name(name, "y")) {
                row.y = optional_number(field);
            } else if (same_member_name(name, "yaw")) {
                row.yaw = number(field);
            } else if (same_member_name(name, "scale")) {
                row.scale = number(field);
            } else if (same_member_name(name, "supportBinding")) {
                row.support_binding = binding(field);
            } else if (same_member_name(name, "numericId") && field.kind() != json_kind::null) {
                if (!root_checked_)
                    check_numeric_id(field, false);
                const auto id = readable_text(field.string());
                std::int64_t parsed = 0;
                (void)std::from_chars(id.data(), id.data() + id.size(), parsed);
                row.numeric_id = parsed;
            } else if (same_member_name(name, "assetId")) {
                row.asset_id = text(field);
            } else if (same_member_name(name, "displayName")) {
                row.display_name = text(field);
            }
        });
    });
}

void map_tile_reader::spawns(const json_value& value) {
    rows(value, lists.spawns, [&](map_tile_spawn& row, const json_value& item) {
        fields(item, [&](std::string_view name, const json_value& field) {
            if (entity_field(name, field, row))
                return;
            if (same_member_name(name, "archetypeId"))
                row.archetype_id = text(field);
            else if (same_member_name(name, "enabled"))
                row.enabled = boolean(field);
        });
    });
}

void map_tile_reader::player_spawns(const json_value& value) {
    rows(value, lists.player_spawns, [&](map_tile_player_spawn& row, const json_value& item) {
        fields(item, [&](std::string_view name, const json_value& field) {
            if (entity_field(name, field, row))
                return;
            if (same_member_name(name, "yaw"))
                row.yaw = number(field);
            else if (same_member_name(name, "enabled"))
                row.enabled = boolean(field);
        });
    });
}

void map_tile_reader::sculpt(const json_value& value, bool exact_names) {
    if (value.kind() == json_kind::null) {
        unreadable_sculpt_ = true;
        return;
    }
    if (value.kind() != json_kind::array)
        refuse_value(reading_.path);
    const auto names_match = [exact_names](std::string_view actual, std::string_view expected) {
        return exact_names ? actual == expected : same_member_name(actual, expected);
    };
    value.for_each_element([&](std::size_t index, const json_value& item) {
        if (item.kind() == json_kind::null) {
            if (!invalid_sculpt_)
                unreadable_sculpt_ = true;
            return;
        }
        const path_step element(reading_, index);
        auto& row = lists.sculpt.emplace_back(map_tile_sculpt{{}, lists.deltas.size()});
        fields(item, [&](std::string_view name, const json_value& field) {
            if (names_match(name, "tileX"))
                row.coord.x = coordinate(field);
            else if (names_match(name, "tileZ"))
                row.coord.z = coordinate(field);
            else if (names_match(name, "deltas") && field.kind() != json_kind::null) {
                if (field.kind() != json_kind::array)
                    refuse_value(reading_.path);
                auto tokens = field.tokens();
                tokens.read();
                const auto start = tokens.position() - 1;
                std::size_t delta = 0;
                for (auto token = tokens.read(); token != json::token::end_array; token = tokens.read()) {
                    if (token != json::token::number) {
                        const path_step entry_path(reading_, delta);
                        refuse_value(reading_.path);
                    }
                    float sample{};
                    (void)json::parse_number(reading_.document_fp, tokens.text(), sample);
                    lists.deltas.push_back(sample);
                    ++delta;
                }
                row.delta_wire_bytes = tokens.position() - start;
            }
        });
        if (!invalid_sculpt_ && !unreadable_sculpt_ && lists.deltas.size() - row.delta_start != sculpt_tile_cells)
            invalid_sculpt_ = index;
    });
}

void map_tile_reader::finish_sculpt() const {
    if (unreadable_sculpt_)
        refuse_unreadable();
    if (invalid_sculpt_)
        refuse_value("$.sculpt[" + std::to_string(*invalid_sculpt_) + "].deltas");
}

} // namespace khaoz::worlddata::map
