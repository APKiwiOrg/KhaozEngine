#include "folder_reach_sources.hpp"

#include "building_intent.hpp"
#include "effective_children.hpp"
#include "folder_page_sources.hpp"
#include "folder_pages.hpp"
#include "folder_refusal.hpp"
#include "folder_writing.hpp"
#include "map_json.hpp"
#include "typed_value.hpp"

#include <algorithm>
#include <array>
#include <optional>
#include <string>
#include <utility>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

constexpr effective_transform standing_still{0, 0, 0, 0, 1};

float single(const fp::FpScope& scope, std::string_view text) {
    return binary32_of(value_reading{scope, {}}, json_value::document(text));
}

foliage::rect footprint(const fp::FpScope& scope, std::string_view text) {
    const canonical_object row(text);
    return {single(scope, row.at("minX")), single(scope, row.at("minZ")), single(scope, row.at("maxX")),
            single(scope, row.at("maxZ"))};
}

template <typename Enum, std::size_t Size>
Enum pick_enum(std::string_view token, const std::array<std::string_view, Size>& spellings) {
    const auto found = std::ranges::find(spellings, canonical_inside(token));
    if (found == spellings.end())
        throw json::read_error{};
    return static_cast<Enum>(found - spellings.begin());
}

} // namespace

folder_reach_sources::folder_reach_sources(const fp::FpScope& scope, const map_pieces& pieces, folder_budget& budget)
    : scope_(scope), budget_(budget), memory_(budget), backs_(scope, budget), plants_(scope, budget) {
    read_layers(pieces.settings);
    if (!layers_.empty())
        read_masks(pieces);
}

void folder_reach_sources::read_layers(const folder_settings& settings) {
    for (const auto& layer : settings.layers()) {
        const budget_room workspace(budget_, row_form::typed_bytes(layer.row.size()));
        const canonical_object fields(layer.row);
        const auto clearance = single(scope_, fields.at("doorClearance"));
        layers_.emplace(layer.number, plant_reach_layer{layer.number, clearance});
        for (const auto text : canonical_items(fields.at("clearanceRules"))) {
            const canonical_object row(text);
            const auto asset = canonical_decoded(row.at("assetId"));
            const auto tag_field = row.find("placementTag");
            const auto tag = tag_field ? std::optional(canonical_decoded(*tag_field)) : std::nullopt;
            const foliage::rule rule{"", asset, tag ? std::optional<std::string_view>(*tag) : std::nullopt,
                                     pick_enum<foliage::clearance_kind>(row.at("kind"), foliage::clearance_names),
                                     footprint(scope_, row.at("footprint"))};
            plants_.add_rule({layer.number, clearance}, rule);
        }
    }
}

void folder_reach_sources::read_masks(const map_pieces& pieces) {
    for (const auto& square : pieces.squares) {
        const auto rows = square.of(thing_list::plant_mask);
        for (std::size_t index = 0; index < rows.size(); ++index) {
            const auto where = square.row_of(thing_list::plant_mask, index);
            at_row(where, [&] {
                const auto text = rows[index];
                const budget_room workspace(budget_, row_form::typed_bytes(text.size()));
                const canonical_object row(text), owner(row.at("owner"));
                const auto number = canonical_int64(row.at("layer")).value_or(0);
                const auto layer = layers_.find(static_cast<std::int32_t>(number));
                if (layer == layers_.end())
                    refuse_row(where, folder_fault::other_owner);
                const auto mask_id = canonical_decoded(row.at("id")), owner_id = canonical_decoded(owner.at("id"));
                const auto kind = pick_enum<foliage::child_kind>(owner.at("kind"), foliage::child_names);
                const auto clearance = pick_enum<foliage::clearance_kind>(row.at("kind"), foliage::clearance_names);
                const foliage::mask mask{mask_id,
                                         {foliage::reference_scope::world, kind, owner_id},
                                         {},
                                         clearance,
                                         footprint(scope_, row.at("footprint"))};
                if (kind == foliage::child_kind::surface && pieces.settings.surface_digest(owner.at("id"))) {
                    const foliage_bounds origin{mask.footprint.min_x, mask.footprint.min_z, mask.footprint.min_x,
                                                mask.footprint.min_z};
                    const auto home = plant_squares(origin);
                    if (home.count() == 0)
                        refuse_row(where, folder_fault::out_of_range);
                    if (!home.contains(square.place))
                        refuse_row(where, folder_fault::other_owner);
                    plants_.add_settings_mask(layer->second, mask, square.place);
                } else {
                    plants_.add_mask(layer->second, mask);
                }
            });
        }
    }
}

void folder_reach_sources::grouped(const prefab_child& row, const effective_child& effective, square_place home) {
    backs_.add_grouped(row, home);
    const bool standalone_placement =
        std::holds_alternative<prefab_placement>(row.value) && !effective.instance && !effective.placement_owner;
    if (!layers_.empty() && !standalone_placement)
        plants_.add_child(row, home, effective.pose);
}

void folder_reach_sources::building_roofs(std::string_view id, square_place home,
                                          std::span<const prefab_reference> roofs) {
    backs_.add_roofs(id, home, roofs);
}

void folder_reach_sources::placement(const object_row& row, std::string_view text, const effective_transform& pose,
                                     square_place home) {
    if (layers_.empty() || !plants_.wants_owner(thing_kind::placement, row.id, row.value.asset_id))
        return;
    const budget_room workspace(budget_, row_form::typed_bytes(text.size()));
    const auto tags = canonical_items(canonical_object(text).at("tags"));
    auto placement = row.value;
    std::vector<std::string> kept;
    kept.reserve(tags.size());
    placement.tags.reserve(tags.size());
    for (const auto tag : tags)
        placement.tags.push_back(kept.emplace_back(canonical_decoded(tag)));
    plants_.add_owner(thing_kind::placement, row.id, home, pose, &placement);
}

void folder_reach_sources::paint(thing_kind kind, std::string_view owner, square_place home, std::string_view target) {
    backs_.add_paint(kind, owner, home, target);
}

void folder_reach_sources::standalone(const square_pieces& square, const page_sources& sources) {
    backs_.add_standalone(square, sources.form());
    for (const auto text : square.of(thing_list::surface)) {
        const budget_room workspace(budget_, row_form::typed_bytes(text.size()));
        const auto name = canonical_decoded(canonical_object(text).at("id"));
        if (const auto target = sources.paint_target(name))
            paint(thing_kind::surface, name, square.place, target->id);
        if (!layers_.empty()) {
            const auto pose = sources.pose("Surface", name).value_or(standing_still);
            plants_.add_owner(thing_kind::surface, name, square.place, pose);
        }
    }
    if (layers_.empty())
        return;
    const auto patches = plants_.wants_records() ? square.patches() : std::span<const std::string_view>{};
    for (const auto patch : patches) {
        const budget_room workspace(budget_, row_form::typed_bytes(patch.size()));
        for (const auto text : canonical_items(canonical_object(patch).at("records"))) {
            const auto name = canonical_decoded(canonical_object(text).at("id"));
            const auto pose = sources.pose("Record", name).value_or(standing_still);
            plants_.add_owner(thing_kind::record, name, square.place, pose);
        }
    }
    const typed_rows<building_intent_block> markers(sources.form(), square, thing_list::marker, budget_);
    const auto rows = square.of(thing_list::marker);
    if (markers)
        for (std::size_t index = 0; index < rows.size(); ++index) {
            const auto& marker = markers->data().markers[index];
            if (!plants_.wants_owner(thing_kind::marker, marker.id))
                continue;
            const budget_room workspace(budget_, row_form::typed_bytes(rows[index].size()));
            const prefab_child child{{"Marker", marker.id}, marker, {{0, 0, 0}, 0, 1}, {}, "Marker"};
            plants_.add_child(child, square.place, sources.pose("Marker", marker.id).value_or(standing_still));
        }
}

void folder_reach_sources::finish(const name_table& names) {
    plant_rows_ = plants_.finish();
    back_rows_ = backs_.finish(names);
}

std::string folder_reach_sources::write_region_reach(square_place region, std::string_view map_id,
                                                     std::span<const square_place> squares,
                                                     std::span<const reach_entry> things,
                                                     std::span<const name_entry> names) {
    std::pmr::vector<plant_entry> plants(&memory_);
    std::pmr::vector<back_entry> backs(&memory_);
    const auto before = [](square_place left, square_place right) { return place_order(left, right) < 0; };
    for (const auto square : squares) {
        const auto plant_rows = std::ranges::equal_range(plant_rows_, square, before, &plant_entry::square);
        plants.insert(plants.end(), plant_rows.begin(), plant_rows.end());
        const auto back_rows = std::ranges::equal_range(back_rows_, square, before, &back_entry::square);
        backs.insert(backs.end(), back_rows.begin(), back_rows.end());
    }
    if (things.empty() && names.empty() && plants.empty() && backs.empty())
        return {};
    return write_reach(region, map_id, things, names, plants, backs, budget_);
}

} // namespace khaoz::worlddata::map
