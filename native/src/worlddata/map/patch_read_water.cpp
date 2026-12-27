#include "patch_read.hpp"

#include "int128.hpp"

namespace khaoz::worlddata::map::patch_wire {
namespace {

lattice_unit read_unit(node value, std::string_view path) {
    members(value, {"numerator", "denominator"}, path);
    const auto n = number<std::int32_t>(property(value, "numerator"));
    const auto d = number<std::int32_t>(property(value, "denominator"));
    if (n <= 0 || d <= 0)
        reject(refusal(refusal_reason::value_outside_range)
                   .field_path(n <= 0 ? "numerator" : "denominator")
                   .actual_integer(n <= 0 ? n : d)
                   .minimum_integer(1));
    if (gcd(uint128::from(static_cast<std::uint64_t>(n)), uint128::from(static_cast<std::uint64_t>(d))).low != 1)
        reject(refusal(refusal_reason::surface_unit_unreduced).numerator(n).denominator(d));
    return {n, d};
}

std::string_view water_text(node value, std::string_view path) {
    if (value.kind() != value_kind::string)
        reject(refusal(refusal_reason::schema_value_required).field_path(path));
    return value.string();
}

lattice_frame read_frame(node value) {
    constexpr std::string_view path = "$.frame";
    members(value, {"cellUnitMetres", "heightUnitMetres", "rowDirection", "datum"}, path);
    const auto cell = read_unit(property(value, "cellUnitMetres"), "$.frame.cellUnitMetres");
    const auto height = read_unit(property(value, "heightUnitMetres"), "$.frame.heightUnitMetres");
    const auto rows = water_text(property(value, "rowDirection"), "$.frame.rowDirection");
    if (rows != "PositiveZ" && rows != "NegativeZ")
        reject(refusal(refusal_reason::schema_enum_unsupported)
                   .field_path("$.frame.rowDirection")
                   .actual_text(rows)
                   .enum_type("MapRowDirection"));
    const auto datum = water_text(property(value, "datum"), "$.frame.datum");
    if (datum != "WorldY0")
        reject(refusal(refusal_reason::schema_enum_unsupported)
                   .field_path("$.frame.datum")
                   .actual_text(datum)
                   .enum_type("MapHeightDatum"));
    return {cell, height, rows == "PositiveZ" ? row_direction::positive_z : row_direction::negative_z};
}

} // namespace

water_domain read_water_domain(patch_storage& storage, node value) {
    members(value, {"frame", "rects", "rings"}, "$");
    const auto rects_node = property(value, "rects");
    const auto rects =
        read_array(storage, rects_node, water_array_count(rects_node, "$.rects"), [&](node item, std::size_t index) {
            const auto path = path_item("$.rects", index);
            members(item, {"minX", "minZ", "maxX", "maxZ"}, path);
            const auto read = [&](std::string_view name) {
                return signed_decimal(property(item, name), path_member(path, name), true);
            };
            return water_rect{read("minX"), read("minZ"), read("maxX"), read("maxZ")};
        });
    const auto rings_node = property(value, "rings");
    const auto rings =
        read_array(storage, rings_node, water_array_count(rings_node, "$.rings"), [&](node item, std::size_t index) {
            const auto path = path_item("$.rings", index);
            members(item, {"vertices"}, path);
            const auto vertices = property(item, "vertices");
            const auto vertex_path = path_member(path, "vertices");
            return read_array(storage, vertices, water_array_count(vertices, vertex_path),
                              [&](node address, std::size_t vertex) {
                                  return read_address(address, path_item(vertex_path, vertex));
                              });
        });
    return {read_frame(property(value, "frame")), rects, rings};
}

} // namespace khaoz::worlddata::map::patch_wire
