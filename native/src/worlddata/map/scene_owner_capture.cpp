#include "scene_owner_capture.hpp"
#include "scene_paint.hpp"

#include "answer_errors.hpp"
#include "building_intent.hpp"
#include "effective_attachments.hpp"
#include "map_tile_validation.hpp"
#include "prefab_digest.hpp"
#include "prefab_document_rules.hpp"
#include "prefab_set.hpp"
#include "scene_foliage_capture.hpp"
#include "scene_metadata_bytes.hpp"
#include "typed_value.hpp"

#include "common/fp_scope.hpp"

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;
constexpr effective_transform identity{0, 0, 0, 0, 1};
constexpr prefab_transform identity_frame{{0, 0, 0}, 0, 1};

effective_transform frame(prefab_transform pose) noexcept {
    return {pose.position.x, pose.position.y, pose.position.z, pose.yaw_radians, pose.scale};
}

struct dependencies {
    std::vector<scene_dependency_key> keys;
    std::set<scene_dependency_key, scene_key_less> index;
    bool allocation_failed = false;

    static void visit(void* context, scene_dependency_key value) noexcept {
        auto& self = *static_cast<dependencies*>(context);
        if (self.allocation_failed)
            return;
        try {
            if (self.index.insert(value).second)
                self.keys.push_back(value);
        } catch (const std::bad_alloc&) {
            self.allocation_failed = true;
        } catch (const std::length_error&) {
            self.allocation_failed = true;
        }
    }
};

std::vector<scene_dependency_key> child_dependencies(const prefab_child& child) {
    dependencies draft;
    if (auto error = scene_dependencies(child, {&draft, dependencies::visit}))
        reject(*error);
    if (draft.allocation_failed)
        throw std::bad_alloc();
    return std::move(draft.keys);
}

template <typename Value> prefab_child annotation(std::string_view kind, const Value& value) {
    return {{kind, value.id}, value, identity_frame, {}, kind};
}

} // namespace

class scene_owner_capture::owner_rows {
  public:
    owner_rows(scene_owner_capture& capture, std::string_view id, scene_owner& owner) noexcept
        : capture_(capture), id_(id), owner_(owner) {}

    static std::optional<refusal> observe(void* context, const effective_child& effective, const prefab_child& world) {
        auto& self = *static_cast<owner_rows*>(context);
        try {
            self.add_effective(effective, world);
            return {};
        } catch (limit_reached& reached) {
            return std::move(reached.detail);
        } catch (scene_refused& failure) {
            self.failed_ = std::move(failure);
            return refusal(reason::value_outside_range);
        } catch (const not_exact&) {
            self.failed_ = scene_refused{scene_status::not_representable, {}};
            return refusal(reason::value_outside_range);
        }
    }

    void add_effective(const effective_child& effective, const prefab_child& world) {
        const auto key = capture_.output_.key({effective.key.kind, effective.key.key});
        if (const auto* placement = std::get_if<prefab_placement>(&world.value)) {
            capture_.output_.required_assets.insert(capture_.output_.text(placement->asset_id.value_or("")));
            if (!capture_.placements_.insert(key.id).second)
                reject(refusal(reason::identity_duplicate).placement_id(key.id));
            if (const auto number = placement->numeric_id) {
                const auto cause = *number <= 0                     ? reason::value_outside_range
                                   : *number > capture_.high_water_ ? reason::numeric_id_high_water_exceeded
                                                                    : reason::identity_duplicate;
                if (*number <= 0 || *number > capture_.high_water_ || !capture_.numeric_.insert(*number).second)
                    reject(
                        refusal(cause).placement_id(key.id).numeric_id(*number).high_water_mark(capture_.high_water_));
            }
            if (!placement->y)
                owner_.placement_seats.emplace_back(effective.pose.x, effective.pose.z);
        }
        capture_.output_.poses.try_emplace(key, effective.pose);
        const auto bounds = scene_value(scene_child_bounds(world, effective.pose, capture_.shapes_, capture_.scan_));
        add(world, bounds, false, effective.pose);
        if (const auto* surface = std::get_if<prefab_surface_child>(&world.value)) {
            add_frame(key.id, surface->surface.frame);
            if (capture_.paint_)
                capture_.paint_->add(capture_.output_.rows.find(key)->second, *surface, effective, owner_,
                                     *capture_.assets_, capture_.output_, capture_.scan_);
        }
        if (const auto* record = std::get_if<prefab_record_child>(&world.value))
            for (const auto& row : record->envelope.data().records)
                if (const auto* footprint = std::get_if<space_footprint>(&row.value))
                    add_footprint(key.id, *footprint);
        if (const auto* marker = std::get_if<prefab_marker>(&world.value); marker && marker->height_mode == "Support")
            owner_.marker_seats.push_back({key.id, marker->position, effective.pose});
    }

    void add(const prefab_child& child, std::optional<scene_box> bounds, bool prepaid = false,
             effective_transform pose = identity) {
        capture_.foliage_.add_child(child, pose);
        const auto deps = child_dependencies(child);
        if (!prepaid) {
            const auto bytes = scene_value(scene_child_bytes(child));
            require(capture_.scan_.retain(static_cast<std::uint64_t>(bytes) + id_.size(), deps.size() + 1));
        }
        capture_.output_.add_owned(owner_, id_, {child.key.kind, child.key.key}, bounds, deps,
                                   take_prefab_digest(prefab_child_digest(child)));
        if (bounds)
            bounds_ = bounds_ ? scene_union(*bounds_, *bounds) : bounds;
    }

    void add_frame(std::string_view id, const prefab_frame& frame) {
        const auto rows = frame.row_direction == "NegativeZ" ? row_direction::negative_z : row_direction::positive_z;
        if (const ground_frame cells{{frame.cell_unit, frame.height_unit, rows}, 0}; !is_imported_frame(cells)) {
            constexpr std::uint64_t frame_row = 96;
            capture_.scan_.count_footprint(frame_row);
            capture_.frames_.try_emplace(id, cells);
        }
    }

    void add_footprint(std::string_view id, const space_footprint& footprint) {
        const auto ground = [&](const bound_ref& bound) {
            return bound.surface_id && capture_.lease_.surface(*bound.surface_id)
                       ? capture_.output_.text(*bound.surface_id)
                       : std::string_view{};
        };
        const std::array bounds{ground(footprint.lower), ground(footprint.upper)};
        if (bounds[0].empty() && bounds[1].empty())
            return;
        // A full list of footprints grows to twice its size.
        capture_.scan_.count_footprint(2 * sizeof(scene_built_footprint) + footprint.slot_cells.size_bytes());
        auto& added = owner_.footprints.emplace_back();
        added.id = id;
        added.lattice = footprint.lattice;
        added.lattice.surface_id = capture_.output_.text(footprint.lattice.surface_id);
        added.cells.assign(footprint.slot_cells.begin(), footprint.slot_cells.end());
        added.bounds = bounds;
    }

    void finish() {
        std::ranges::sort(owner_.marker_seats, ordinal_less{}, &scene_marker_seat::id);
        for (const auto key : owner_.resources) {
            auto& row = capture_.output_.rows.find(key)->second;
            if (!row.bounds)
                row.bounds = bounds_.value_or(capture_.world_);
        }
    }

    void rethrow() {
        if (failed_)
            throw std::move(*failed_);
    }

  private:
    scene_owner_capture& capture_;
    std::string_view id_;
    scene_owner& owner_;
    std::optional<scene_box> bounds_;
    std::optional<scene_refused> failed_;
};

scene_owner_capture::scene_owner_capture(std::shared_ptr<const map_root> root,
                                         std::shared_ptr<const verified_assets> assets, const map_lease& lease,
                                         std::string_view digest, scene_box world, scene_owners& output,
                                         scene_scan& scan, scene_foliage_capture& foliage)
    : root_(std::move(root)), assets_(std::move(assets)), lease_(lease), digest_(digest), world_(world),
      output_(output), scan_(scan), foliage_(foliage),
      shapes_(std::shared_ptr<const asset_graph>(assets_, &assets_->graph())) {
    layouts_ = scene_value(make_effective_layout_cache(assets_));
    if (const auto* rows = root_->resource_transforms())
        for (const auto& row : rows->rows()) {
            native_poses_.try_emplace(scene_dependency_key{row.kind, row.owner_id}, &row);
            poses_by_owner_[row.owner_id].push_back(&row);
        }
    if (const auto* set = root_->prefabs())
        for (const auto& row : set->data().attachments)
            attachments_[row.placement_id].push_back(&row);
    if (const auto mark = root_->member("numericIdHighWaterMark"))
        high_water_ = numeric_id_of(*mark, true);
    if (const auto* water = root_->water(); water && !water->bodies().empty())
        for (const auto& medium : water->media()) {
            media_bytes_ += 80U + medium.key.size();
            output_.globals.insert({"WaterMedium", medium.key});
        }
}

effective_transform scene_owner_capture::native_pose(scene_dependency_key name) const noexcept {
    const auto found = native_poses_.find(name);
    return found == native_poses_.end() ? identity : found->second->pose;
}

prefab_placement scene_owner_capture::own_placement(prefab_placement value) {
    const auto own = [&](std::optional<std::string_view>& text) {
        if (text)
            text = output_.text(*text);
    };
    value.id = output_.text(value.id);
    value.kind = output_.text(value.kind);
    own(value.asset_id);
    own(value.display_name);
    for (auto& tag : value.tags)
        tag = output_.text(tag);
    if (value.support_binding) {
        value.support_binding->kind = output_.text(value.support_binding->kind);
        own(value.support_binding->surface_id);
        own(value.support_binding->space_id);
    }
    return value;
}

void scene_owner_capture::add_placement(prefab_placement value, map_tile_coord storage) {
    const auto [id, owner] = output_.start({.kind = "Placement", .id = value.id}, storage);
    require_prospective_scene_rows(scan_, 1);
    owner.placement = own_placement(std::move(value));
    std::set<std::string_view, ordinal_less> selected;
    const auto append_poses = [&](std::string_view target) {
        const auto found = poses_by_owner_.find(target);
        if (found != poses_by_owner_.end() && selected.insert(target).second)
            for (const auto* pose : found->second)
                owner.transforms.push_back(*pose);
    };
    append_poses(owner.placement->id);
    const auto captured = attachments_.find(owner.placement->id);
    if (captured != attachments_.end())
        for (const auto* row : captured->second) {
            owner.attachments.push_back(*row);
            for (const auto& child : row->children)
                append_poses(child.world_id);
        }
    capture_rows(id, owner);
}

void scene_owner_capture::add_instance(const prefab_instance& instance) {
    if (instance.removed)
        return;
    require_prospective_scene_rows(scan_, instance.bindings.entries.size());
    require(scan_.retain_bytes(static_cast<std::uint64_t>(scene_value(scene_instance_bytes(instance)))));
    const auto* resource = assets_->graph().find_resource(instance.resource_id);
    if (!resource)
        reject(refusal(reason::reference_missing).resource_id(instance.resource_id));
    const auto& entry = resource->declaration();
    if (entry.kind != asset_resource_kind::prefab || entry.reference.sha256 != instance.resource_sha256)
        reject(refusal(reason::prefab_asset_pin_mismatch)
                   .instance_id(instance.id)
                   .resource_id(instance.resource_id)
                   .expected_hash(instance.resource_sha256)
                   .actual_hash(std::string_view(entry.reference.sha256)));
    const map_tile_grid grid{root_->tile_size(), root_->sculpt_cell_size()};
    const auto [id, owner] = output_.start({.kind = "Prefab", .id = instance.id},
                                           grid.coord_of(instance.transform.position.x, instance.transform.position.z));
    owner.instance = &instance;
    capture_rows(id, owner);
}

void scene_owner_capture::capture_rows(std::string_view id, scene_owner& owner) {
    owner_rows rows(*this, id, owner);
    effective_enumeration_options options{.metadata_only = true,
                                          .root_digest = digest_,
                                          .authored = owner.input(),
                                          .checked_bases = bases_,
                                          .metadata_observer = effective_metadata_observer{&rows, owner_rows::observe},
                                          .shared_layouts = layouts_};
    auto result = enumerate_effective_children(root_, assets_, options);
    rows.rethrow();
    const auto enumeration = scene_value(std::move(result));
    std::map<std::string_view, const prefab_light*, ordinal_less> lights;
    for (const auto& child : enumeration->children)
        if (child.light)
            lights.try_emplace(child.key.key, child.light);
    for (const auto& light : enumeration->light_frames)
        lights_.push_back({output_.key({"Light", light.light}), output_.text(light.placement), frame(light.local),
                           *lights.find(light.light)->second, false});
    rows.finish();
    roof_names_.add(materialize_effective_roofs(*enumeration->roofs), output_, scan_);
}

void scene_owner_capture::add_globals(const scene_owners::record_places& records) {
    auto validated = prepare_prefab_document(*root_, assets_);
    if (const auto* error = std::get_if<prefab_child_refusal>(&validated)) {
        if (const auto* simple = std::get_if<refusal>(error))
            reject(*simple);
        reject(std::get<findings_refusal>(*error).first);
    }
    bases_ = std::get<std::shared_ptr<const prefab_document::prefab_base_cache>>(std::move(validated));
    if (const auto* set = root_->prefabs())
        for (const auto& row : set->data().instances)
            add_instance(row);

    if (const auto* block = root_->building_intent()) {
        const auto& intent = block->data();
        for (const auto& light : intent.lights) {
            const auto [id, owner] = output_.start({.kind = "Light", .id = light.id}, {});
            require_prospective_scene_rows(scan_, 1);
            owner.light = &light;
            const auto explicit_pose = native_poses_.find({"Light", light.id});
            if (explicit_pose != native_poses_.end())
                owner.transforms.push_back(*explicit_pose->second);
            const auto placed = light.owner ? output_.poses.find({"Placement", light.owner->id}) : output_.poses.end();
            const auto pose = explicit_pose != native_poses_.end() ? explicit_pose->second->pose
                              : placed != output_.poses.end()      ? placed->second
                                                                   : identity;
            owner_rows rows(*this, id, owner);
            rows.add(annotation("Light", light), scene_value(scene_light(light, pose)), false,
                     native_pose({"Light", light.id}));
            if (light.owner)
                lights_.push_back({{"Light", light.id}, light.owner->id, pose, light, true});
        }
        for (const auto& storey : intent.storeys) {
            require(scan_.retain(64U + storey.id.size() + storey.name.size()));
            output_.globals.insert({"Storey", storey.id});
        }
        for (const auto& roof : intent.roofs)
            output_.roof_annotations[{roof.kind, roof.id}].push_back(&roof);
        roof_names_.add(intent.roofs, output_, scan_);
        for (const auto& marker : intent.markers) {
            const auto [id, owner] = output_.start({.kind = "Marker", .id = marker.id}, {});
            require_prospective_scene_rows(scan_, 1);
            owner.marker = &marker;
            const auto found = native_poses_.find({"Marker", marker.id});
            if (found != native_poses_.end())
                owner.transforms.push_back(*found->second);
            const auto pose = native_pose({"Marker", marker.id});
            owner_rows rows(*this, id, owner);
            rows.add(annotation("Marker", marker), scene_value(scene_point(marker.position, pose)), false, pose);
            if (marker.height_mode == "Support")
                owner.marker_seats.push_back(
                    {marker.id, marker.position,
                     found == native_poses_.end() ? std::nullopt : std::optional(found->second->pose)});
        }
        for (const auto& link : intent.roof_links) {
            const auto [id, owner] = output_.start({.kind = "RoofLink", .id = link.id}, {});
            require_prospective_scene_rows(scan_, 1);
            owner.roof_link = &link;
            owner_rows rows(*this, id, owner);
            rows.add(annotation("RoofLink", link), {}, false, native_pose({"RoofLink", link.id}));
            rows.finish();
        }
        for (const auto& group : intent.roof_groups) {
            const auto [id, owner] = output_.start({.kind = "RoofGroup", .id = group.id}, {});
            require_prospective_scene_rows(scan_, 1);
            owner.roof_group = &group;
            owner_rows rows(*this, id, owner);
            rows.add(annotation("RoofGroup", group), {}, false, native_pose({"RoofGroup", group.id}));
            rows.finish();
        }
    }
    if (const auto* water = root_->water())
        for (const auto& body : water->bodies()) {
            const auto [id, owner] = output_.start({.kind = "WaterBody", .id = body.id}, {});
            owner.water = &body;
            owner.media = water->media();
            const auto found = native_poses_.find({"WaterBody", body.id});
            if (found != native_poses_.end())
                owner.transforms.push_back(*found->second);
            const auto pose = native_pose({"WaterBody", body.id});
            auto block = water_block::retain_views({}, std::span(&body, 1));
            prefab_child child{
                {"WaterBody", body.id}, prefab_water_child{std::move(block)}, identity_frame, {}, "WaterBody"};
            const auto deps = child_dependencies(child);
            const auto bytes = static_cast<std::uint64_t>(scene_value(scene_child_bytes(child)));
            require(scan_.retain(bytes + id.size() + 128U + media_bytes_, deps.size() + 1));
            owner_rows rows(*this, id, owner);
            rows.add(child, scene_value(scene_domain(body.domain, pose)), true, pose);
        }
    patch_lights();
    place_footprints();
    output_.roofs = roof_names_.finish(root_->prefabs() ? &root_->prefabs()->data() : nullptr, output_);
    output_.complete_edges(records);
}

void scene_owner_capture::place_footprints() {
    for (auto& [id, owner] : output_.owners)
        for (auto& footprint : owner.footprints) {
            const auto name = footprint.lattice.surface_id;
            if (const auto cells = frames_.find(name); cells != frames_.end())
                footprint.frame = cells->second;
            if (const auto pose = output_.poses.find({"Surface", name}); pose != output_.poses.end())
                footprint.pose = pose->second;
        }
}

void scene_owner_capture::patch_lights() {
    const fp::FpScope scope;
    for (const auto& pending : lights_) {
        const auto owner = output_.poses.find({"Placement", pending.placement});
        if (owner == output_.poses.end())
            reject(refusal(reason::reference_missing)
                       .placement_id(pending.placement)
                       .entity_id(pending.key.id)
                       .subject_kind("light owner"));
        auto pose = pending.local;
        if (!native_poses_.contains(pending.key))
            pose = pending.authored ? owner->second : scene_value(compose_pose(scope, owner->second, pending.local));
        else if (const auto found = output_.poses.find(pending.key); found != output_.poses.end())
            pose = found->second;
        output_.rows.find(pending.key)->second.bounds = scene_value(scene_light(pending.light, pose));
    }
}

} // namespace khaoz::worlddata::map
