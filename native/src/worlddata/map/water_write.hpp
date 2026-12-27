#pragma once

#include "../json/json_writer.hpp"
#include "normal_form.hpp"
#include "surface_records.hpp"

#include <charconv>
#include <cstdint>
#include <span>
#include <string_view>
#include <utility>

namespace khaoz::worlddata::map::water_wire {

template <typename Emit> auto field(std::string_view name, Emit emit) { return std::pair{name, std::move(emit)}; }

template <typename... Members> void object(form_writer& out, Members... members) {
    out.object({{members.first, std::move(members.second)}...});
}

template <typename... Members> void object(json::writer& out, const Members&... members) {
    out.begin_object();
    const auto write = [&](const auto& member) {
        out.name(member.first);
        member.second();
    };
    (write(members), ...);
    out.end_object();
}

template <typename Emit> void array(form_writer& out, const Emit& emit) { out.array(emit); }

template <typename Emit> void array(json::writer& out, const Emit& emit) {
    out.begin_array();
    emit();
    out.end_array();
}

inline void scalar(form_writer& out, std::string_view value) { out.text(value); }
inline void scalar(form_writer& out, std::int32_t value) { out.integer(value); }
template <typename T> void scalar(json::writer& out, T value) { out.value(value); }

template <typename Writer> void write_decimal(Writer& out, std::int64_t value) {
    char buffer[20];
    const auto end = std::to_chars(buffer, buffer + sizeof(buffer), value).ptr;
    scalar(out, std::string_view(buffer, static_cast<std::size_t>(end - buffer)));
}

template <typename Writer, typename T> auto write_scalar(Writer& out, std::string_view name, T value) {
    return field(name, [&out, value] { scalar(out, value); });
}

template <typename Writer> auto decimal_field(Writer& out, std::string_view name, std::int64_t value) {
    return field(name, [&out, value] { write_decimal(out, value); });
}

template <typename Writer> void write_address(Writer& out, lattice_address address) {
    object(out, decimal_field(out, "x", address.x), decimal_field(out, "z", address.z),
           write_scalar(out, "d", address.denominator));
}

template <typename Writer> auto unit_field(Writer& out, std::string_view name, lattice_unit unit) {
    return field(name, [&out, unit] {
        object(out, write_scalar(out, "numerator", unit.numerator), write_scalar(out, "denominator", unit.denominator));
    });
}

template <typename Writer, typename Row, typename Emit>
auto list_field(Writer& out, std::string_view name, std::span<const Row> rows, Emit emit) {
    return field(name, [&out, rows, emit] {
        array(out, [&] {
            for (const auto& row : rows)
                emit(out, row);
        });
    });
}

template <typename Writer, typename Emit> void write_domain(Writer& out, const water_domain& domain, Emit address) {
    const auto frame = field("frame", [&] {
        object(
            out, unit_field(out, "cellUnitMetres", domain.frame.cell_unit_metres),
            unit_field(out, "heightUnitMetres", domain.frame.height_unit_metres),
            write_scalar(out, "rowDirection",
                         std::string_view(domain.frame.rows == row_direction::positive_z ? "PositiveZ" : "NegativeZ")),
            write_scalar(out, "datum", std::string_view("WorldY0")));
    });
    const auto rects = list_field(out, "rects", domain.rects, [](Writer& w, const water_rect& rect) {
        object(w, decimal_field(w, "minX", rect.min_x), decimal_field(w, "minZ", rect.min_z),
               decimal_field(w, "maxX", rect.max_x), decimal_field(w, "maxZ", rect.max_z));
    });
    const auto rings = list_field(out, "rings", domain.rings, [address](Writer& w, water_ring ring) {
        object(w, list_field(w, "vertices", ring, address));
    });
    object(out, frame, rects, rings);
}

} // namespace khaoz::worlddata::map::water_wire
