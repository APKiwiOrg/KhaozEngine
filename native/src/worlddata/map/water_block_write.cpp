#include "water_block.hpp"

#include "map_text.hpp"
#include "water_write.hpp"

#include <algorithm>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

using namespace water_wire;

template <typename Row, typename Emit>
auto ordered(form_writer& out, std::string_view name, std::span<const Row> rows, std::string_view Row::* key,
             Emit emit) {
    return field(name, [&out, rows, key, emit] {
        std::vector<const Row*> order;
        order.reserve(rows.size());
        for (const auto& row : rows)
            order.push_back(&row);
        std::ranges::sort(order, [key](const Row* a, const Row* b) {
            const auto by_key = ordinal_compare(a->*key, b->*key);
            return by_key == 0 ? a < b : by_key < 0;
        });
        out.array([&] {
            for (const auto* row : order)
                emit(out, *row);
        });
    });
}

void write_cover(form_writer& out, const record_ref& cover) {
    object(out, write_scalar(out, "id", cover.id), field("anchor", [&] {
               object(out, write_scalar(out, "surfaceId", cover.anchor.surface_id),
                      decimal_field(out, "slotX", cover.anchor.slot_x),
                      decimal_field(out, "slotZ", cover.anchor.slot_z));
           }));
}

} // namespace

void write_water_body(form_writer& out, const water_body& body) {
    using namespace water_wire;
    std::vector<form_writer::member> members{
        {"id", [&] { out.text(body.id); }},
        {"surfaceY", [&] { out.number(body.surface_y == 0.0F ? 0.0F : body.surface_y); }},
        {"medium", [&] { out.text(body.medium); }},
        {"renderMaterial", [&] { out.text(body.render_material); }},
        {"domain", [&] { write_domain(out, body.domain, write_address<form_writer>); }},
        {"covers", list_field(out, "covers", body.covers, write_cover).second},
    };
    if (body.display_name)
        members.push_back({"displayName", [&] { out.text(*body.display_name); }});
    out.object(std::move(members));
}

void write_water_medium(form_writer& out, const water_medium& medium) {
    using namespace water_wire;
    object(
        out, write_scalar(out, "key", medium.key), write_scalar(out, "kind", std::string_view("Water")),
        field("wadeSpeedScale", [&] { out.number(medium.wade_speed_scale == 0.0F ? 0.0F : medium.wade_speed_scale); }));
}

void water_block::write(form_writer& out) const {
    water_wire::object(out, ordered(out, "media", media_, &water_medium::key, write_water_medium),
                       ordered(out, "bodies", bodies_, &water_body::id, write_water_body));
}

} // namespace khaoz::worlddata::map
