#include "map_tile_write.hpp"

#include "map_write.hpp"
#include "root_table.hpp"
#include "string_enum.hpp"

#include <optional>
#include <span>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

using members = std::vector<form_writer::member>;

void add_text(members& fields, form_writer& out, std::string_view name, std::optional<std::string_view> text) {
    if (text)
        fields.push_back({name, [&out, value = *text] { out.text(value); }});
}

void add_number(members& fields, form_writer& out, std::string_view name, std::optional<float> number) {
    if (number)
        fields.push_back({name, [&out, value = *number] { out.number(value); }});
}

void add_tags(members& fields, form_writer& out, const map_tile_lists& lists, const map_tile_tags& tags) {
    if (tags) {
        fields.push_back({"tags", [&] {
                              out.array([&] {
                                  for (const auto tag : *tags) {
                                      if (const auto text = lists.view(tag))
                                          out.text(*text);
                                      else
                                          out.null();
                                  }
                              });
                          }});
    }
}

void write_binding(form_writer& out, const map_tile_lists& lists, const map_tile_binding& binding) {
    const auto member = members_of(type_named("MapSupportBinding")).front();
    const auto type = enum_at(value_at(member.value).reference);
    members fields{{"kind", [&] { write_string_enum(out, binding.kind, type); }}};
    add_text(fields, out, "surfaceId", lists.view(binding.surface_id));
    add_text(fields, out, "spaceId", lists.view(binding.space_id));
    add_number(fields, out, "referenceY", binding.reference_y);
    add_number(fields, out, "searchBelow", binding.search_below);
    add_number(fields, out, "searchAbove", binding.search_above);
    out.object(std::move(fields));
}

} // namespace

void write_map_tile_row(form_writer& out, const map_tile_lists& lists, const map_tile_placement& row,
                        bool display_name) {
    members fields;
    add_text(fields, out, "id", lists.view(row.id));
    add_text(fields, out, "kind", lists.view(row.kind));
    add_number(fields, out, "x", row.x);
    add_number(fields, out, "z", row.z);
    add_number(fields, out, "y", row.y);
    add_number(fields, out, "yaw", row.yaw);
    add_number(fields, out, "scale", row.scale);
    add_tags(fields, out, lists, row.tags);
    if (row.support_binding)
        fields.push_back({"supportBinding", [&] { write_binding(out, lists, *row.support_binding); }});
    if (row.numeric_id)
        fields.push_back({"numericId", [&] { with_signed_decimal(*row.numeric_id, [&](auto id) { out.text(id); }); }});
    add_text(fields, out, "assetId", lists.view(row.asset_id));
    if (display_name)
        add_text(fields, out, "displayName", lists.view(row.display_name));
    out.object(std::move(fields));
}

void write_map_tile_row(form_writer& out, const map_tile_lists& lists, const map_tile_spawn& row) {
    members fields;
    add_text(fields, out, "id", lists.view(row.id));
    add_text(fields, out, "archetypeId", lists.view(row.archetype_id));
    add_number(fields, out, "x", row.x);
    add_number(fields, out, "z", row.z);
    fields.push_back({"enabled", [&] { out.boolean(row.enabled); }});
    add_tags(fields, out, lists, row.tags);
    out.object(std::move(fields));
}

void write_map_tile_row(form_writer& out, const map_tile_lists& lists, const map_tile_player_spawn& row) {
    members fields;
    add_text(fields, out, "id", lists.view(row.id));
    add_number(fields, out, "x", row.x);
    add_number(fields, out, "z", row.z);
    add_number(fields, out, "yaw", row.yaw);
    fields.push_back({"enabled", [&] { out.boolean(row.enabled); }});
    add_tags(fields, out, lists, row.tags);
    out.object(std::move(fields));
}

void write_map_tile_row(form_writer& out, const map_tile_lists& lists, const map_tile_sculpt& row) {
    out.object({{"tileX", [&] { out.integer(row.coord.x); }},
                {"tileZ", [&] { out.integer(row.coord.z); }},
                {"deltas", [&] {
                     out.array([&] {
                         for (const auto delta :
                              std::span(lists.deltas).subspan(row.delta_start, sculpt_tile_side * sculpt_tile_side))
                             out.number(delta);
                     });
                 }}});
}

} // namespace khaoz::worlddata::map
