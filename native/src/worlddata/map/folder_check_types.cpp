#include "folder_check_facts.hpp"

#include "foliage.hpp"
#include "map_root.hpp"
#include "water_block.hpp"

#include <cstdint>
#include <string_view>

namespace khaoz::worlddata::map::check {
namespace {

template <typename Enum> std::uint8_t number_of(Enum value) { return static_cast<std::uint8_t>(value); }

void add_binding(fact_values& values, const foliage::binding& binding) {
    values.add(number_of(binding.kind))
        .add(binding.id)
        .add(binding.reference_y)
        .add(binding.search_below)
        .add(binding.search_above);
}
void add_owner(fact_values& values, const foliage::owner_ref& owner) {
    values.add(number_of(owner.scope)).add(number_of(owner.kind)).add(owner.id);
}
void add_rectangle(fact_values& values, const foliage::rect& rect) {
    values.add(rect.min_x).add(rect.min_z).add(rect.max_x).add(rect.max_z);
}

void add_layer_types(fact_list& facts, const foliage::layer& layer) {
    fact_values values;
    add_binding(values, layer.support);
    values.add(layer.origin_x).add(layer.origin_z).add(layer.cell_size).add(layer.width).add(layer.depth);
    values.add(number_of(layer.direction)).add(layer.seed).add(layer.spacing).add(layer.scale_min);
    values.add(layer.scale_max).add(layer.root_offset).add(layer.exclude_indoors).add(layer.exclude_solid_objects);
    values.add(layer.door_clearance).add(layer.edge_fade);
    values.add(layer.sampling.id).add(layer.sampling.version).add(layer.sampling.normal_boundary_height);
    add_unordered(values, layer.models,
                  [](const foliage::model& row) { return fact_values{}.add(row.asset_id).add(row.weight); });
    add_unordered(values, layer.allowed_materials, [](std::uint16_t row) { return fact_values{}.add(row); });
    add_unordered(values, layer.materials, [](const foliage::material& row) {
        return fact_values{}.add(row.id).add(row.resource_id).add(number_of(row.kind));
    });
    add_unordered(values, layer.ordinals, [](const foliage::compatibility_ordinal& row) {
        return fact_values{}.add(row.surface_id).add(row.ordinal);
    });
    add_unordered(values, layer.rules, [](const foliage::rule& row) {
        fact_values one;
        one.add(row.id).add(row.asset_id).add(row.placement_tag).add(number_of(row.kind));
        add_rectangle(one, row.footprint);
        return one;
    });
    facts.add(check_kind::plant_layer, {layer.id, "types"}, values);
    for (const auto& mask : layer.masks) {
        fact_values one;
        add_owner(one, mask.owner);
        add_binding(one, mask.support);
        one.add(number_of(mask.kind));
        add_rectangle(one, mask.footprint);
        facts.add(check_kind::plant_mask, {mask.id, layer.id, "types"}, one);
    }
    for (const auto& owner : layer.owners) {
        fact_values one;
        add_owner(one, owner.owner);
        add_binding(one, owner.support);
        facts.add(
            check_kind::plant_owner,
            {owner.owner.id, foliage::child_names.at(static_cast<std::size_t>(owner.owner.kind)), layer.id, "types"},
            one);
    }
}

void add_body_types(fact_list& facts, const water_body& body) {
    const auto& [frame, rects, rings] = body.domain;
    fact_values values;
    values.add(body.surface_y).add(body.medium).add(body.render_material).add(body.display_name);
    values.add(frame.cell_unit_metres.numerator).add(frame.cell_unit_metres.denominator);
    values.add(frame.height_unit_metres.numerator).add(frame.height_unit_metres.denominator).add(number_of(frame.rows));
    add_unordered(values, rects, [](const water_rect& row) {
        return fact_values{}.add(row.min_x).add(row.min_z).add(row.max_x).add(row.max_z);
    });
    add_unordered(values, rings, [](const water_ring& ring) {
        fact_values one;
        for (const auto& point : ring)
            one.add(point.x).add(point.z).add(point.denominator);
        return one;
    });
    add_unordered(values, body.covers, [](const record_ref& row) { return fact_values{}.add(row.id).add(row.anchor); });
    facts.add(check_kind::water, {body.id, "types"}, values);
}

} // namespace

void add_types(fact_list& facts, const map_root& root) {
    if (const auto* foliage = root.foliage())
        for (const auto& layer : foliage->layers)
            add_layer_types(facts, layer);
    if (const auto* water = root.water()) {
        for (const auto& medium : water->media())
            facts.add(check_kind::medium, {medium.key, "types"}, fact_values{}.add(medium.wade_speed_scale));
        for (const auto& body : water->bodies())
            add_body_types(facts, body);
    }
}

} // namespace khaoz::worlddata::map::check
