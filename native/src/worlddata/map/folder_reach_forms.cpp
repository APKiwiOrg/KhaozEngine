#include "folder_reach_forms.hpp"

#include "folder_budget.hpp"
#include "folder_cells.hpp"
#include "folder_page_rows.hpp"
#include "normal_form.hpp"

#include "../json/dotnet_number_text.hpp"
#include "../json/json_reader.hpp"

#include <cmath>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map {
namespace {

constexpr std::size_t number_text_limit = 32;

double read_edge(const fp::FpScope& scope, const folder_cells& cells, std::string_view text, std::string& canonical) {
    double value{};
    cells.require(json::parse_number(scope, text, value) == json::number_status::parsed && std::isfinite(value));
    canonical.clear();
    json::append_number(scope, canonical, value);
    cells.require(canonical == text);
    return value;
}

std::string_view read_id(const folder_cells& cells, std::string_view value) {
    const auto id = cells.text(value);
    cells.require(id != R"("")");
    return id;
}

std::string_view kind_name_of(thing_kind kind) noexcept { return thing_kind_names[static_cast<std::size_t>(kind)]; }

void append_place(form_writer& out, square_place place) {
    out.integer(place.x);
    out.integer(place.z);
}

} // namespace

plant_entry read_plant_reach(const fp::FpScope& scope, const folder_cells& cells, std::string_view text,
                             folder_budget& budget) {
    const auto values = cells.list<13>(text);
    cells.require(values[0] == R"("plant")");
    const auto square = place_of(cells, values[1], values[2]);
    const auto home = place_of(cells, values[6], values[7]);
    const auto layer = static_cast<std::int32_t>(cells.whole(values[3], 0, 65535));
    const auto kind = kind_of(cells, values[4]);
    const bool is_mask = values[12] != "null";
    cells.require(home != square && is_plant_owner(kind));
    cells.require(layer != 0 || (kind == thing_kind::placement && !is_mask));
    cells.require(!is_mask || kind == thing_kind::surface);

    const budget_room number_bytes(budget, 2 * number_text_limit);
    std::string canonical;
    canonical.reserve(number_text_limit);
    const foliage_bounds bounds{
        read_edge(scope, cells, values[8], canonical), read_edge(scope, cells, values[9], canonical),
        read_edge(scope, cells, values[10], canonical), read_edge(scope, cells, values[11], canonical)};
    cells.require(valid_plant_rectangle(bounds) && plant_squares(bounds).contains(square));
    return {square,
            home,
            layer,
            kind,
            read_id(cells, values[5]),
            bounds,
            is_mask ? std::optional(read_id(cells, values[12])) : std::nullopt};
}

back_entry read_back_reach(const folder_cells& cells, std::string_view text) {
    const auto values = cells.list<9>(text);
    cells.require(values[0] == R"("back")");
    const auto square = place_of(cells, values[1], values[2]);
    const auto source = place_of(cells, values[7], values[8]);
    const auto target_kind = kind_of(cells, values[3]);
    const auto source_kind = kind_of(cells, values[5]);
    cells.require(source != square && can_link_back({source_kind, target_kind}));
    return {square, source, target_kind, source_kind, read_id(cells, values[4]), read_id(cells, values[6])};
}

void append_plant_reach(const fp::FpScope& scope, std::string& text, const plant_entry& row) {
    form_writer out(scope, text, member_order::written);
    out.array([&] {
        out.text("plant");
        append_place(out, row.square);
        out.integer(row.layer);
        out.text(kind_name_of(row.kind));
        out.encoded(row.id);
        append_place(out, row.home);
        out.number(row.bounds.min_x);
        out.number(row.bounds.min_z);
        out.number(row.bounds.max_x);
        out.number(row.bounds.max_z);
        out.encoded(row.mask_id.value_or("null"));
    });
}

void append_back_reach(const fp::FpScope& scope, std::string& text, const back_entry& row) {
    form_writer out(scope, text, member_order::written);
    out.array([&] {
        out.text("back");
        append_place(out, row.square);
        out.text(kind_name_of(row.target_kind));
        out.encoded(row.target_id);
        out.text(kind_name_of(row.source_kind));
        out.encoded(row.source_id);
        append_place(out, row.source_square);
    });
}

} // namespace khaoz::worlddata::map
