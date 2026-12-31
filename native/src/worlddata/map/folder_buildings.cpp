#include "folder_buildings.hpp"

#include "answer_errors.hpp"
#include "folder_reach_sources.hpp"
#include "folder_row_form.hpp"
#include "refusal_error.hpp"
#include "scene_capture_checks.hpp"
#include "verified_assets.hpp"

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

} // namespace

/// Copies what it needs of each child, because the values live only while it looks at them.
class folder_buildings::observer {
  public:
    observer(folder_buildings& owner, standing_parts& parts, folder_reach_observation reach) noexcept
        : owner_(owner), parts_(parts), reach_(reach) {}

    static std::optional<refusal> visit(void* context, const effective_child& child, const prefab_child& world) {
        auto& self = *static_cast<observer*>(context);
        try {
            self.add(child, world);
            if (self.reach_.sources)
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
        if (reach_.sources && !reach_.instance.empty() && all.roofs)
            reach_.sources->building_roofs(reach_.instance, reach_.home, materialize_effective_roofs(*all.roofs));
        for (const auto& [floor, points] : points_) {
            const auto found = floors_.find(floor);
            if (found == floors_.end())
                reject(refusal(refusal_reason::reference_missing).surface_id(std::string_view(floor)));
            add_box(widened_box({found->second.first, points, found->second.second}));
        }
        for (const auto& [key, light] : lights_) {
            const auto hanging = std::ranges::find(all.light_frames, key, &effective_light_frame::light);
            if (hanging != all.light_frames.end() && !parts_.seats.contains(hanging->placement)) {
                const auto& [position, yaw, scale] = hanging->local;
                parts_.lights.push_back({std::string(hanging->placement),
                                         {position.x, position.y, position.z, yaw, scale},
                                         light.position,
                                         light.radius});
            } else {
                add_box(light_box(light.position, light.radius, light.pose));
            }
        }
    }

  private:
    struct standing_light {
        prefab_vector position;
        float radius;
        effective_transform pose;
    };

    void add_box(const scene_box& box) { parts_.box = parts_.box ? scene_union(*parts_.box, box) : box; }

    void add(const effective_child& child, const prefab_child& world) {
        const auto& pose = child.pose;
        const std::string key(child.key.key);
        if (const auto* object = std::get_if<prefab_placement>(&world.value)) {
            parts_.seats.emplace(key, pose);
            if (object->asset_id && !object->asset_id->empty())
                parts_.models.emplace_back(*object->asset_id);
        } else if (const auto* light = std::get_if<prefab_light>(&world.value)) {
            lights_.emplace(key, standing_light{light->position, light->radius, pose});
            return;
        } else if (const auto* marker = std::get_if<prefab_marker>(&world.value)) {
            parts_.markers.push_back(
                {key, std::string(marker->name), std::string(marker->role),
                 marker->archetype_id ? std::optional<std::string>(*marker->archetype_id) : std::nullopt,
                 marker->enabled, marker->position, pose});
        } else if (const auto* surface = std::get_if<prefab_surface_child>(&world.value)) {
            floors_.emplace(key, std::pair(frame_of(surface->surface.frame), pose));
        } else if (const auto* record = std::get_if<prefab_record_child>(&world.value)) {
            for (const auto& row : record->envelope.data().records)
                add_points(points_, row);
        }
        if (const auto box = scene_value(scene_child_bounds(world, pose, owner_.shapes_, owner_.scan_)))
            add_box(*box);
    }

    folder_buildings& owner_;
    standing_parts& parts_;
    folder_reach_observation reach_;
    floor_points points_;
    std::map<std::string, std::pair<lattice_frame, effective_transform>, std::less<>> floors_;
    std::map<std::string, standing_light, std::less<>> lights_;
    std::exception_ptr thrown_;
};

std::uint64_t standing_parts::retained_bytes() const noexcept {
    // A node of the seats, one more in some libraries, and what a growing list leaves behind.
    constexpr std::uint64_t node = 128;
    std::uint64_t bytes = 2 * (markers.size() * sizeof(marker) + lights.size() * sizeof(hanging_light) +
                               models.size() * sizeof(std::string)) +
                          (seats.size() + 1) * node;
    const auto add = [&](const std::string& text) { bytes += text.capacity() + 1; };
    for (const auto& [name, pose] : seats)
        add(name);
    for (const auto& model : models)
        add(model);
    for (const auto& light : lights)
        add(light.owner);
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

folder_buildings::folder_buildings(std::shared_ptr<const verified_assets> assets)
    : assets_(std::move(assets)), layouts_(scene_value(make_effective_layout_cache(assets_))),
      shapes_(std::shared_ptr<const asset_graph>(assets_, &assets_->graph())), scan_(every_model) {}

standing_parts folder_buildings::collect(effective_authored_rows rows, folder_reach_observation reach) {
    if (!rows.placements)
        rows.placements.emplace();
    if (!rows.instances)
        rows.instances.emplace();
    if (!rows.attachments)
        rows.attachments.emplace();
    if (!rows.transforms)
        rows.transforms.emplace();
    rows.roofs.emplace();
    standing_parts parts;
    observer seen(*this, parts, reach);
    effective_enumeration_options options;
    options.metadata_only = true;
    options.authored = std::move(rows);
    options.metadata_observer = effective_metadata_observer{&seen, observer::visit};
    options.shared_layouts = layouts_;
    const auto answer = enumerate_effective_children(nullptr, assets_, options);
    seen.rethrow();
    seen.finish(*scene_value(answer));
    return parts;
}

std::size_t folder_buildings::text_of(std::string_view resource) const noexcept {
    const auto* found = assets_->graph().find_resource(resource);
    return found == nullptr ? 0 : found->byte_count();
}

standing_parts folder_buildings::building(const prefab_instance& instance, folder_budget& budget,
                                          folder_reach_observation reach) {
    if (assets_->find_prefab(instance.resource_id) == nullptr)
        reject(refusal(refusal_reason::reference_missing).resource_id(instance.resource_id));
    const auto bytes = row_form::typed_bytes(text_of(instance.resource_id));
    const budget_room room(budget, bytes);
    if (!known_.contains(instance.resource_id)) {
        if (!budget.charge(bytes))
            throw budget_exceeded{};
        known_.emplace(instance.resource_id);
    }
    effective_authored_rows rows;
    rows.instances = effective_authored_instances(std::span(&instance, 1));
    auto parts = collect(std::move(rows), reach);
    if (!budget.charge(parts.retained_bytes()))
        throw budget_exceeded{};
    return parts;
}

scene_box folder_buildings::object(const prefab_placement& object, const effective_transform& pose,
                                   std::span<const prefab_attachment_transfer> attachments, folder_budget& budget,
                                   folder_reach_observation reach) {
    const auto point = scene_value(scene_point({0, 0, 0}, pose));
    const auto asset = object.asset_id.value_or("");
    if (asset.empty())
        return point;
    const auto* model = assets_->graph().find_asset(asset);
    if (model == nullptr)
        reject(refusal(refusal_reason::reference_missing).asset_id(asset).subject_kind("asset"));
    if (model->support_resource_ids.empty() && model->light_resource_ids.empty())
        return scene_value(scene_child_bounds(object_child(object), pose, shapes_, scan_)).value_or(point);
    std::size_t text = 0;
    for (const auto* resources : {&model->support_resource_ids, &model->light_resource_ids})
        for (const auto& resource : *resources)
            text += text_of(resource);
    const budget_room room(budget, row_form::typed_bytes(text));
    const standalone_transform moved{"Placement", object.id, pose, {}};
    effective_authored_rows rows;
    rows.placements = std::span(&object, 1);
    rows.transforms = std::span(&moved, 1);
    rows.attachments = attachments;
    return collect(std::move(rows), reach).box.value_or(point);
}

} // namespace khaoz::worlddata::map
