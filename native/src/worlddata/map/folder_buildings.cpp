#include "folder_buildings.hpp"

#include "answer_errors.hpp"
#include "folder_child_links.hpp"
#include "folder_reach_sources.hpp"
#include "folder_row_form.hpp"
#include "patch_write.hpp"
#include "refusal_error.hpp"
#include "resource_pose.hpp"
#include "scene_capture_checks.hpp"
#include "support_payload.hpp"
#include "verified_assets.hpp"

#include "../json/json_writer.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <exception>
#include <limits>
#include <new>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

/// The models are the caller's, so the counters of a scene have nothing to stop here.
constexpr scene_scan_limits every_model{.scanned_bytes = std::numeric_limits<std::int64_t>::max(),
                                        .metadata_bytes = std::numeric_limits<std::int64_t>::max()};

prefab_child object_child(const prefab_placement& object) {
    return {{"Placement", object.id}, object, {{0, 0, 0}, 0, 1}, {}, "Placement"};
}

lattice_frame frame_of(const prefab_frame& frame) noexcept {
    return {frame.cell_unit, frame.height_unit,
            frame.row_direction == "NegativeZ" ? row_direction::negative_z : row_direction::positive_z};
}

patch_name name_of(const patch_key_view& key) { return {std::string(key.surface_id), key.slot_x, key.slot_z}; }

struct by_name {
    bool operator()(const standing_parts::outside_name& a, const standing_parts::outside_name& b) const {
        if (a.kind != b.kind)
            return a.kind < b.kind;
        const auto order = ordinal_compare(a.id, b.id);
        return order != 0 ? order < 0 : a.patch < b.patch;
    }
};

} // namespace

/// Copies what it needs of each child, because the values live only while it looks at them.
class folder_buildings::observer {
  public:
    enum class look : std::uint8_t { box, parts, inside };
    observer(folder_buildings& owner, look at, folder_reach_observation reach = {})
        : owner_(owner), at_(at), reach_(reach) {}

    static std::optional<refusal> visit(void* context, const effective_child& child, const prefab_child& world) {
        auto& self = *static_cast<observer*>(context);
        try {
            self.add_inner(child, world);
            if (self.at_ != look::inside)
                self.add(child, world);
            if (self.reach_.sources != nullptr)
                self.reach_.sources->grouped(world, child, self.reach_.home);
            return std::nullopt;
        } catch (...) {
            self.thrown_ = std::current_exception();
            return refusal(refusal_reason::prefab_state_unreadable);
        }
    }
    void rethrow() const {
        if (thrown_)
            std::rethrow_exception(thrown_);
    }

    /// Adds what depends on more than one child.
    void finish(const effective_enumeration& all) {
        // A local roof resolves to a child in the building's own square, so it cannot produce a back row.
        if (reach_.sources != nullptr && !reach_.instance.empty() && all.roofs)
            reach_.sources->building_roofs(reach_.instance, reach_.home, materialize_effective_roofs(*all.roofs));
        for (auto& [floor, points] : points_) {
            const auto found = inner.floors.find(floor);
            if (found == inner.floors.end())
                parts.outside.emplace(floor, std::move(points));
            else
                add_box(widened_box({found->second.frame, std::move(points), found->second.pose}));
        }
        for (const auto& frame : all.light_frames)
            if (const auto found = lights_.find(frame.light); found != lights_.end() && !found->second.hanging)
                found->second.hanging = &frame;
        for (const auto& [key, light] : lights_) {
            const auto* hanging = light.hanging;
            if (hanging != nullptr && !inner.seats.contains(hanging->placement)) {
                const auto& [position, yaw, scale] = hanging->local;
                parts.lights.push_back({std::string(hanging->placement),
                                        {position.x, position.y, position.z, yaw, scale},
                                        light.position,
                                        light.radius});
            } else {
                add_box(light_box(light.position, light.radius, light.pose));
            }
        }
        // The list of its roofs belongs to the building and to no child.
        if (at_ == look::parts && all.roofs)
            for (const auto& roof : materialize_effective_roofs(*all.roofs))
                add_link({kind_of_child(roof.kind), roof.id}, false);
        for (const auto& [name, chain] : links_)
            if (!own_.contains({name.kind, name.id}))
                parts.names.push_back({name.kind, name.id, name.patch, chain});
    }

    standing_parts parts;
    inner_parts inner;

  private:
    struct standing_light {
        prefab_vector position;
        float radius;
        effective_transform pose;
        const effective_light_frame* hanging = nullptr;
    };

    void add_box(const scene_box& box) { parts.box = parts.box ? scene_union(*parts.box, box) : box; }

    void add_link(const child_link& link, bool chain) {
        links_[{link.kind, std::string(link.id), link.patch ? std::optional(name_of(*link.patch)) : std::nullopt,
                false}] |= chain;
    }

    void add_inner(const effective_child& child, const prefab_child& world) {
        const std::string key(child.key.key);
        own_.emplace(kind_of_child(child.key.kind), key);
        if (std::holds_alternative<prefab_placement>(world.value)) {
            inner.seats.emplace(key, child.pose);
        } else if (const auto* surface = std::get_if<prefab_surface_child>(&world.value)) {
            inner.floors.emplace(key, inner_parts::floor{frame_of(surface->surface.frame), child.pose});
        } else if (const auto* record = std::get_if<prefab_record_child>(&world.value); record && at_ == look::inside) {
            for (const auto& row : record->envelope.data().records)
                if (std::holds_alternative<boundary_chain>(row.value)) {
                    auto& chain = inner.chains[key];
                    chain.patch = name_of(record->anchor);
                    chain.row = json::writer::write({}, [&](auto& json) { patch_wire::write_record(json, row); });
                    add_points(chain.points, row);
                }
        }
    }

    void add(const effective_child& child, const prefab_child& world) {
        const auto& pose = child.pose;
        if (at_ == look::parts)
            each_child_link(world, [&](const child_link& link) { add_link(link, false); });
        if (const auto* object = std::get_if<prefab_placement>(&world.value)) {
            if (object->asset_id && !object->asset_id->empty())
                parts.models.emplace_back(*object->asset_id);
        } else if (const auto* light = std::get_if<prefab_light>(&world.value)) {
            lights_.emplace(child.key.key, standing_light{light->position, light->radius, pose});
            return;
        } else if (const auto* marker = std::get_if<prefab_marker>(&world.value)) {
            parts.markers.push_back(
                {std::string(child.key.key), std::string(marker->name), std::string(marker->role),
                 marker->archetype_id ? std::optional<std::string>(*marker->archetype_id) : std::nullopt,
                 marker->enabled, marker->position, pose});
        } else if (const auto* record = std::get_if<prefab_record_child>(&world.value)) {
            for (const auto& row : record->envelope.data().records)
                add_record(row);
        }
        const auto box = scene_value(scene_child_bounds(world, pose, owner_.shapes_, owner_.scan_));
        if (box)
            add_box(*box);
        if (const auto* surface = std::get_if<prefab_surface_child>(&world.value))
            if (const auto target = painted_floor_of(surface->surface); !target.empty()) {
                const fp::FpScope scope;
                parts.paints.push_back(
                    {std::string(target),
                     box ? std::optional(paint_search_of(scope, *surface, pose, *box)) : std::nullopt});
            }
    }

    void add_record(const topology_record& row) {
        add_points(points_, row);
        const auto follow = [&](const record_ref& chain) {
            add_link({thing_kind::record, chain.id, chain.anchor}, true);
        };
        if (const auto* strip = std::get_if<wall_strip>(&row.value)) {
            follow(strip->lower_chain);
            follow(strip->upper_chain);
        } else if (const auto* portal = std::get_if<cave_portal>(&row.value)) {
            follow(portal->band_bottom);
            if (portal->band_top)
                follow(*portal->band_top);
        }
    }

    folder_buildings& owner_;
    look at_;
    folder_reach_observation reach_;
    floor_points points_;
    std::map<std::string, standing_light, std::less<>> lights_;
    std::set<std::pair<thing_kind, std::string>> own_;
    /// The names that the children hold, and whether a strip or a portal follows them as chains.
    std::map<standing_parts::outside_name, bool, by_name> links_;
    std::exception_ptr thrown_;
};

std::uint64_t standing_parts::retained_bytes() const noexcept {
    // A node of the points, one more in some libraries, and what a growing list leaves behind.
    constexpr std::uint64_t node = 128;
    std::uint64_t bytes = 2 * (markers.size() * sizeof(marker) + lights.size() * sizeof(hanging_light) +
                               models.size() * sizeof(std::string) + names.size() * sizeof(outside_name) +
                               paints.size() * sizeof(paint)) +
                          (outside.size() + 1) * node;
    const auto add = [&](const std::string& text) { bytes += text.capacity() + 1; };
    for (const auto& name : names) {
        add(name.id);
        if (const auto& patch = name.patch)
            add(patch->surface);
    }
    for (const auto& [name, points] : outside) {
        add(name);
        bytes += points.capacity() * sizeof(lattice_address);
    }
    for (const auto& model : models)
        add(model);
    for (const auto& light : lights)
        add(light.owner);
    for (const auto& area : paints)
        add(area.target);
    for (const auto& row : markers) {
        for (const auto* text : {&row.id, &row.name, &row.role})
            add(*text);
        if (const auto& archetype = row.archetype)
            add(*archetype);
    }
    return bytes;
}

scene_box light_box(const prefab_vector& position, float radius, const effective_transform& pose) {
    prefab_light light{};
    light.position = position;
    light.radius = radius;
    return scene_value(scene_light(light, pose));
}

std::optional<scene_box> whole_box(const fp::FpScope& scope, const standing_parts& parts,
                                   const outside_places& places) {
    auto box = parts.box;
    const auto cover = [&](const scene_box& part) { box = box ? scene_union(*box, part) : part; };
    const auto stand_on = [&](const floor_points& points_by_floor) {
        for (const auto& [name, points] : points_by_floor)
            if (const auto floor = places.floor(name))
                cover(widened_box({floor->frame, points, floor->pose}));
    };
    stand_on(parts.outside);
    for (const auto& name : parts.names)
        if (const auto* points = places.chain(name))
            stand_on(*points);
    for (const auto& light : parts.lights) {
        const auto pose = scene_value(compose_pose(scope, places.seat(light.owner), light.local));
        cover(light_box(light.position, light.radius, pose));
    }
    return box;
}

searched_thing searched_box(const fp::FpScope& scope, const standing_parts& parts, const outside_places& places) {
    searched_thing found{whole_box(scope, parts, places)};
    for (const auto& paint : parts.paints) {
        if (!paint.search)
            continue;
        const auto target = places.floor(paint.target);
        const auto cell =
            target ? painted_cell_metres(scope, {paint.target, target->frame.cell_unit_metres, target->pose}) : 0.0;
        const auto wide = widen_floor_search(scope, paint.search->box, paint.search->distance, cell);
        found.box = found.box ? scene_union(*found.box, wide) : wide;
        found.turned = found.turned || paint.search->turned || (target && is_turned(target->pose));
    }
    return found;
}

folder_buildings::folder_buildings(std::shared_ptr<const verified_assets> assets)
    : assets_(std::move(assets)), layouts_(scene_value(make_effective_layout_cache(assets_))),
      shapes_(std::shared_ptr<const asset_graph>(assets_, &assets_->graph())), scan_(every_model),
      any_parts_(std::ranges::any_of(assets_->graph().assets(),
                                     [&](const asset_descriptor* model) { return support_needs_parts(*model); })) {}

void folder_buildings::collect(effective_authored_rows rows, observer& seen) {
    if (!rows.placements)
        rows.placements.emplace();
    if (!rows.instances)
        rows.instances.emplace();
    if (!rows.attachments)
        rows.attachments.emplace();
    if (!rows.transforms)
        rows.transforms.emplace();
    rows.roofs.emplace();
    effective_enumeration_options options;
    options.metadata_only = true;
    options.authored = std::move(rows);
    options.metadata_observer = effective_metadata_observer{&seen, observer::visit};
    options.shared_layouts = layouts_;
    const auto answer = enumerate_effective_children(nullptr, assets_, options);
    seen.rethrow();
    seen.finish(*scene_value(answer));
}

std::size_t folder_buildings::text_of(std::string_view resource) const noexcept {
    const auto* found = assets_->graph().find_resource(resource);
    return found == nullptr ? 0 : found->byte_count();
}

void folder_buildings::collect(const prefab_instance& instance, folder_budget& budget, observer& seen) {
    if (assets_->find_prefab(instance.resource_id) == nullptr)
        reject(refusal(refusal_reason::reference_missing).resource_id(instance.resource_id).subject_kind("prefab"));
    // The cache takes no layout of a building with changes of its own.
    if (instance.overrides.empty() && !known_.contains(instance.resource_id)) {
        if (!budget.charge(building_room(instance)))
            throw budget_exceeded{};
        known_.emplace(instance.resource_id);
    }
    effective_authored_rows rows;
    rows.instances = effective_authored_instances(std::span(&instance, 1));
    collect(std::move(rows), seen);
}

standing_parts folder_buildings::building(const prefab_instance& instance, folder_budget& budget,
                                          folder_reach_observation reach) {
    const budget_room room(budget, building_room(instance));
    observer seen(*this, observer::look::parts, reach);
    collect(instance, budget, seen);
    if (!budget.charge(seen.parts.retained_bytes()))
        throw budget_exceeded{};
    return std::move(seen.parts);
}

void folder_buildings::look_inside(const prefab_instance& instance, folder_budget& budget, const inner_work& work) {
    const budget_room room(budget, building_room(instance));
    observer seen(*this, observer::look::inside);
    collect(instance, budget, seen);
    work(seen.inner);
}

const asset_descriptor* folder_buildings::model_of(const prefab_placement& object) const {
    const auto asset = object.asset_id.value_or("");
    if (asset.empty())
        return nullptr;
    const auto* model = assets_->graph().find_asset(asset);
    if (model == nullptr)
        reject(refusal(refusal_reason::reference_missing).asset_id(asset).subject_kind("asset"));
    return model;
}

std::size_t folder_buildings::files_of(const asset_descriptor* model) const noexcept {
    std::size_t text = 0;
    if (model != nullptr)
        for (const auto* resources : {&model->support_resource_ids, &model->light_resource_ids})
            for (const auto& resource : *resources)
                text += text_of(resource);
    return text;
}

std::uint64_t folder_buildings::model_room(const prefab_placement& object) const {
    return row_form::typed_bytes(files_of(model_of(object)));
}

std::uint64_t folder_buildings::building_room(const prefab_instance& instance) const {
    auto text = text_of(instance.resource_id);
    const auto add_model = [&](const std::optional<std::string_view>& asset) {
        text += files_of(assets_->graph().find_asset(asset.value_or("")));
    };
    const auto add = [&](const prefab_child& child) {
        if (const auto* object = std::get_if<prefab_placement>(&child.value))
            add_model(object->asset_id);
    };
    if (const auto* prefab = assets_->find_prefab(instance.resource_id))
        std::ranges::for_each(prefab->children, add);
    for (const auto& change : instance.overrides)
        std::visit(
            [&](const auto& to) {
                if constexpr (requires { to.asset_id; })
                    add_model(to.asset_id);
                else if constexpr (requires { to.value; })
                    add(*to.value);
            },
            change.value);
    return row_form::typed_bytes(text);
}

void folder_buildings::collect(const standing_object& object, observer& seen) {
    const standalone_transform moved{"Placement", object.row.id, object.pose, {}};
    effective_authored_rows rows;
    rows.placements = std::span(&object.row, 1);
    rows.transforms = std::span(&moved, 1);
    rows.attachments = object.attachments;
    collect(std::move(rows), seen);
}

scene_box folder_buildings::object(const standing_object& object, folder_budget& budget,
                                   folder_reach_observation reach) {
    const auto point = scene_value(scene_point({0, 0, 0}, object.pose));
    const auto* model = model_of(object.row);
    if (model == nullptr)
        return point;
    if (model->support_resource_ids.empty() && model->light_resource_ids.empty())
        return scene_value(scene_child_bounds(object_child(object.row), object.pose, shapes_, scan_)).value_or(point);
    const budget_room room(budget, model_room(object.row));
    observer seen(*this, observer::look::box, reach);
    collect(object, seen);
    return seen.parts.box.value_or(point);
}

standing_parts folder_buildings::object_parts(const standing_object& object, folder_budget& budget,
                                              folder_reach_observation reach) {
    const budget_room room(budget, model_room(object.row));
    observer seen(*this, observer::look::parts, reach);
    collect(object, seen);
    if (!budget.charge(seen.parts.retained_bytes()))
        throw budget_exceeded{};
    return std::move(seen.parts);
}

void folder_buildings::look_inside(const standing_object& object, folder_budget& budget, const inner_work& work) {
    const budget_room room(budget, model_room(object.row));
    observer seen(*this, observer::look::inside);
    collect(object, seen);
    work(seen.inner);
}

bool folder_buildings::model_needs_parts(std::string_view asset) const noexcept {
    const auto* model = assets_->graph().find_asset(asset);
    return model != nullptr && support_needs_parts(*model);
}

bool folder_buildings::support_needs_parts(const asset_descriptor& model) const noexcept {
    return std::ranges::any_of(model.support_resource_ids, [&](const std::string& resource) {
        const auto* support = assets_->find_support(resource);
        return support != nullptr &&
               (std::ranges::any_of(support->references,
                                    [](const prefab_reference_slot& slot) { return slot.target.scope == "World"; }) ||
                std::ranges::any_of(support->surfaces,
                                    [](const prefab_surface& surface) { return !painted_floor_of(surface).empty(); }));
    });
}

} // namespace khaoz::worlddata::map
