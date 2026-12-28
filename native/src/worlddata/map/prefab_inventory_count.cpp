#include "prefab_inventory_count.hpp"

#include "ground_shape.hpp"

#include <type_traits>

namespace khaoz::worlddata::map::inventory {

refusal overflow(std::string_view operation, std::optional<std::string_view> document_id) noexcept {
    auto error = refusal(refusal_reason::work_capacity_exceeded)
                     .budget("PrefabExpansionCount")
                     .limit(count_maximum)
                     .operation(operation);
    if (document_id)
        error.document_id(*document_id);
    return error;
}

void counter::check() const {
    for (const auto& field : budget_fields) {
        const auto actual = work.*field.value;
        const auto limit = maximum_.*field.value;
        if (actual > limit) {
            auto error = refusal(refusal_reason::work_capacity_exceeded)
                             .budget(field.name)
                             .actual_count(actual)
                             .limit(limit)
                             .operation("Count");
            if (field.value == &prefab_expansion_work::payload_bytes)
                error.actual_byte_count(actual);
            reject(error);
        }
    }
}

void counter::add(std::int64_t& field, std::int64_t amount) const {
    if (amount > count_maximum - field)
        reject(overflow("Count", document_id_));
    field += amount;
}

void counter::product(std::int64_t& field, std::int64_t items, std::int64_t copies) const {
    const auto result = add_prefab_inventory_product(field, items, copies);
    if (const auto* error = std::get_if<refusal>(&result))
        reject(*error);
    field = std::get<std::int64_t>(result);
}

void counter::text(std::string_view value) {
    product(work.payload_bytes, length(value));
    check();
}

bool counter::apply(const prefab_expansion_work& delta) {
    for (const auto& field : budget_fields)
        if (delta.*field.value > maximum_.*field.value - work.*field.value)
            return false;
    for (const auto& field : budget_fields)
        work.*field.value += delta.*field.value;
    return true;
}

void counter::domain(const water_domain& value, bool checked_product) {
    if (checked_product)
        product(work.geometry_elements, length(value.rects), 4);
    else
        add(work.geometry_elements, 4 * length(value.rects));
    for (const auto ring : value.rings) {
        if (checked_product)
            product(work.geometry_elements, length(ring));
        else
            add(work.geometry_elements, length(ring));
    }
}

namespace {

std::int64_t record_edges(const record_payload& row) {
    return std::visit(
        []<typename T>(const T& value) -> std::int64_t {
            if constexpr (std::is_same_v<T, wall_strip>)
                return 4;
            else if constexpr (std::is_same_v<T, cave_portal>)
                return 2 * (3 + value.band_top.has_value()) + length(value.interval);
            else if constexpr (std::is_same_v<T, vertical_link>)
                return 2 * (2 + length(value.openings) + length(value.portals) + length(value.geometry_owners));
            else if constexpr (std::is_same_v<T, space_record>)
                return 2 * (static_cast<int>(value.parent.has_value()) + value.alias_of.has_value() +
                            length(value.walls) + length(value.portals) + length(value.links));
            else if constexpr (std::is_same_v<T, prism_domain>)
                return 5;
            else if constexpr (std::is_same_v<T, space_footprint>)
                return 3 + 2 * (static_cast<int>(value.lower.opening.has_value()) + value.upper.opening.has_value()) +
                       value.lower.surface_id.has_value() + value.upper.surface_id.has_value();
            else if constexpr (std::is_same_v<T, boundary_chain>)
                return length(value.vertices) + value.source_patch.has_value();
            else if constexpr (std::is_same_v<T, horizontal_opening>)
                return 1;
            else
                return 6 + 2 * length(value.pairs);
        },
        row);
}

} // namespace

void counter::record(const topology_record& value, bool references) {
    add(work.records, 1);
    if (references)
        product(work.reference_edges, record_edges(value.value));
    std::visit(
        [&]<typename T>(const T& row) {
            if constexpr (std::is_same_v<T, prism_domain>)
                domain(row.footprint, false);
            else if constexpr (std::is_same_v<T, space_footprint> || std::is_same_v<T, horizontal_opening>)
                add(work.geometry_elements, length(row.slot_cells));
            else if constexpr (std::is_same_v<T, boundary_chain>)
                add(work.geometry_elements, length(row.vertices));
            else if constexpr (std::is_same_v<T, cave_portal>)
                add(work.geometry_elements, length(row.interval));
            else if constexpr (std::is_same_v<T, surface_seam>)
                add(work.geometry_elements, 2 * length(row.pairs));
        },
        value.value);
    check();
}

void counter::patch(const surface_patch& value, bool legacy, bool references) {
    const auto& data = value.data();
    add(work.patches, 1);
    add(work.geometry_elements, length(data.heights) + length(data.cells) + length(data.edge_subdivisions));
    ground_surface ground{};
    ground.policy = static_cast<std::uint8_t>(legacy ? presence_policy::legacy_tile_world : presence_policy::native);
    product(work.geometry_elements, count_leading_faces(ground, value, data.cells.size()));
    for (const auto& edge : data.edge_subdivisions)
        product(work.geometry_elements, edge.segments - 1);
    product(work.reference_edges, length(data.corner_dependencies));
    for (const auto& row : data.records)
        record(row, references);
    check();
}

} // namespace khaoz::worlddata::map::inventory
