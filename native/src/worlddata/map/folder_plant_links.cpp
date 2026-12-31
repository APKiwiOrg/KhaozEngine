#include "folder_plant_links.hpp"

#include "answer_errors.hpp"
#include "folder_pages.hpp"
#include "normal_form.hpp"
#include "resource_pose.hpp"
#include "scene_capture_checks.hpp"
#include "scene_foliage_metadata.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <optional>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr effective_transform identity_pose{0, 0, 0, 0, 1};

std::optional<float> door_padding(foliage::clearance_kind kind, float clearance) noexcept {
    return kind == foliage::clearance_kind::door ? std::optional(clearance) : std::nullopt;
}

thing_kind owner_kind(foliage::child_kind kind) {
    switch (kind) {
    case foliage::child_kind::placement:
        return thing_kind::placement;
    case foliage::child_kind::surface:
        return thing_kind::surface;
    case foliage::child_kind::record:
        return thing_kind::record;
    case foliage::child_kind::marker:
        return thing_kind::marker;
    default:
        reject(refusal(refusal_reason::authored_reference_kind_invalid));
    }
}

effective_transform marker_pose(const fp::FpScope& scope, const prefab_marker& marker,
                                const effective_transform& pose) {
    exact_point point{};
    require(exact_value::from_single(marker.position.x, point.x));
    require(exact_value::from_single(marker.position.y, point.y));
    require(exact_value::from_single(marker.position.z, point.z));
    const auto world = scene_value(resource_pose(pose).point(scope, point));
    return {world.x.to_double(scope), world.y.to_double(scope), world.z.to_double(scope),
            pose.yaw_radians + static_cast<double>(marker.yaw_radians), pose.scale};
}

} // namespace

std::string_view folder_plant_links::keep(std::string_view text) {
    if (const auto found = texts_.find(text); found != texts_.end())
        return *found;
    return *texts_.emplace(text).first;
}

std::string_view folder_plant_links::quoted(std::string_view text) {
    const auto size = 6 * text.size() + 2;
    const budget_room room(budget_, 2 * (size + 1));
    std::string encoded;
    encoded.reserve(size);
    form_writer(scope_, encoded, member_order::written).text(text);
    return keep(encoded);
}

void folder_plant_links::add_rules(std::int32_t number, const foliage::layer& layer) {
    for (const auto& rule : layer.rules)
        add_rule({number, layer.door_clearance}, rule);
}

void folder_plant_links::add_rule(plant_reach_layer layer, const foliage::rule& rule) {
    const auto asset = keep(rule.asset_id);
    const auto tag = keep(rule.placement_tag.value_or(""));
    rules_[asset][tag].push_back({layer.number, rule.footprint, door_padding(rule.kind, layer.door_clearance)});
}

bool folder_plant_links::wants_owner(thing_kind kind, std::string_view id,
                                     std::optional<std::string_view> asset_id) const {
    return (asset_id && rules_.contains(*asset_id)) || masks_.contains({kind, id});
}

void folder_plant_links::add_mask(plant_reach_layer layer, const foliage::mask& mask) {
    const auto kind = owner_kind(mask.owner.kind);
    wants_records_ = wants_records_ || kind == thing_kind::record;
    masks_[{kind, keep(mask.owner.id)}].push_back(
        {layer.number, mask.footprint, door_padding(mask.kind, layer.door_clearance)});
}

void folder_plant_links::add_settings_mask(plant_reach_layer layer, const foliage::mask& mask, square_place home) {
    const auto bounds =
        foliage_proxy(scope_, identity_pose, mask.footprint, door_padding(mask.kind, layer.door_clearance));
    emit({{}, home, layer.number, thing_kind::surface, {}, bounds, {}}, mask.owner.id, mask.id);
}

void folder_plant_links::project(layer_bounds& bounds, const shape& part, const effective_transform& pose) {
    const auto projected = foliage_proxy(scope_, pose, part.footprint, part.door);
    auto [at, first] = bounds.try_emplace(part.layer, projected);
    if (!first)
        at->second = at->second.united(projected);
}

void folder_plant_links::add_owner(thing_kind kind, std::string_view id, square_place home,
                                   const effective_transform& pose, const prefab_placement* placement) {
    if (!wants_owner(kind, id, placement ? placement->asset_id : std::nullopt))
        return;
    layer_bounds bounds(&memory_);
    if (placement && placement->asset_id && rules_.contains(*placement->asset_id)) {
        constexpr std::size_t tag_node_room = 3 * sizeof(std::string_view) + 8 * sizeof(void*);
        const budget_room room(budget_, (placement->tags.size() + 2) * tag_node_room);
        visit_foliage_rules(rules_, *placement->asset_id, placement->tags, [&](const shapes& matched) {
            count_rules(home, matched.size());
            for (const auto& part : matched)
                project(bounds, part, pose);
        });
    }
    if (const auto masks = masks_.find({kind, id}); masks != masks_.end())
        for (const auto& part : masks->second)
            project(bounds, part, pose);
    std::optional<foliage_bounds> all_layers;
    for (const auto& [layer, rectangle] : bounds) {
        emit({{}, home, layer, kind, {}, rectangle, {}}, id);
        if (kind == thing_kind::placement)
            all_layers = all_layers ? all_layers->united(rectangle) : rectangle;
    }
    if (all_layers)
        emit({{}, home, 0, kind, {}, *all_layers, {}}, id);
}

void folder_plant_links::add_child(const prefab_child& child, square_place home, const effective_transform& pose) {
    if (const auto* placement = std::get_if<prefab_placement>(&child.value)) {
        add_owner(thing_kind::placement, child.key.key, home, pose, placement);
    } else if (std::holds_alternative<prefab_surface_child>(child.value)) {
        add_owner(thing_kind::surface, child.key.key, home, pose);
    } else if (std::holds_alternative<prefab_record_child>(child.value)) {
        add_owner(thing_kind::record, child.key.key, home, pose);
    } else if (const auto* marker = std::get_if<prefab_marker>(&child.value)) {
        if (masks_.contains({thing_kind::marker, child.key.key}))
            add_owner(thing_kind::marker, child.key.key, home, marker_pose(scope_, *marker, pose));
    }
}

void folder_plant_links::count_rules(square_place square, std::uint64_t count) {
    auto& checked = rule_checks_[{square.z, square.x}];
    if (count > rule_limit_ - checked) {
        const auto first_over = rule_limit_ + 1;
        throw plant_rule_work_exceeded({square, first_over, rule_limit_});
    }
    checked += count;
    if (!largest_rule_work_ || checked > largest_rule_work_->count ||
        (checked == largest_rule_work_->count && place_order(square, largest_rule_work_->square) < 0))
        largest_rule_work_ = plant_rule_work{square, checked, rule_limit_};
}

void folder_plant_links::emit(plant_entry row, std::string_view owner, std::optional<std::string_view> mask_id) {
    if (!valid_plant_rectangle(row.bounds))
        throw not_exact(exact_status::overflow);
    const auto squares = plant_squares(row.bounds);
    const auto count = squares.count();
    const plant_fanout fanout{row.kind, refusal_text(owner), row.layer,
                              count,    max_plant_fanout,    refusal_text(mask_id.value_or(""))};
    if (count > max_plant_fanout)
        throw plant_fanout_exceeded(fanout);
    if (!largest_ || count > largest_->count)
        largest_ = fanout;
    if (count == 0 || (count == 1 && squares.contains(row.home)))
        return;
    row.id = quoted(owner);
    if (mask_id)
        row.mask_id = quoted(*mask_id);
    for (auto z = squares.first.z; z <= squares.last.z; ++z)
        for (auto x = squares.first.x; x <= squares.last.x; ++x)
            if (row.square = {x, z}; row.square != row.home)
                links_.push_back(row);
}

std::span<const plant_entry> folder_plant_links::finish() {
    std::ranges::sort(links_, [](const plant_entry& a, const plant_entry& b) { return page_before(a, b); });
    return links_;
}

} // namespace khaoz::worlddata::map
