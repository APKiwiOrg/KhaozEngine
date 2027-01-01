#include "scene_paint.hpp"

#include "answer_errors.hpp"
#include "paint_window_search.hpp"
#include "patch_storage.hpp"
#include "scene_capture_checks.hpp"
#include "scene_demand.hpp"
#include "scene_metadata_bytes.hpp"
#include "scene_surface_admission.hpp"

#include <algorithm>
#include <set>

namespace khaoz::worlddata::map {

void scene_paint_catalog::add(std::string_view owner, const prefab_surface_child& child,
                              const effective_transform& pose, scene_scan& scan) {
    const auto& surface = child.surface;
    require(scan.retain_bytes(192 + owner.size() + surface.id.size() +
                              surface.paint_target_surface_id.value_or("").size()));
    if (!storage_)
        storage_.emplace();
    auto& memory = *storage_;
    root_surface row{};
    row.id = surface.id;
    const auto& frame = surface.frame;
    row.frame = root_frame{{frame.cell_unit.numerator, frame.cell_unit.denominator},
                           {frame.height_unit.numerator, frame.height_unit.denominator},
                           static_cast<std::int64_t>(frame.row_direction == "NegativeZ" ? row_direction::negative_z
                                                                                        : row_direction::positive_z),
                           0};
    row.role = static_cast<std::uint8_t>(surface.role == "PaintOverride" ? surface_role::paint_override
                                         : surface.role == "Ceiling"     ? surface_role::ceiling
                                                                         : surface_role::support_floor);
    row.presence_policy = static_cast<std::uint8_t>(
        surface.presence_policy == "Native" ? presence_policy::native : presence_policy::legacy_tile_world);
    row.paint_priority = surface.paint_priority;
    if (surface.paint_target_surface_id)
        row.paint_target_surface_id = *surface.paint_target_surface_id;
    const auto id = memory.own(surface.id);
    floor added{std::move(row), {"Surface", id, pose, {}}, memory.own(owner), {}, !child.patches.empty()};
    if (surface.role == "PaintOverride") {
        added.patches.reserve(child.patches.size());
        for (const auto& patch : child.patches) {
            auto view = patch.data();
            require(scan.retain_bytes(256 + view.heights.size_bytes() + view.cells.size_bytes() +
                                      view.presence.size_bytes() + view.edge_subdivisions.size_bytes()));
            view.key.surface_id = id;
            view.heights = memory.copy(view.heights);
            view.cells = memory.copy(view.cells);
            view.presence = memory.copy(view.presence);
            view.edge_subdivisions = memory.copy(view.edge_subdivisions);
            view.records = {};
            view.corner_dependencies = {};
            added.patches.push_back(patch_storage::retain_view(view));
        }
    }
    floors_.emplace(id, std::move(added));
}

namespace {

struct floor_ref {
    const root_surface* surface;
    std::string_view id;
    ground_frame frame;
    const standalone_transform* pose;

    [[nodiscard]] paint_search_frame search() const noexcept {
        if (!pose)
            return {frame, {}};
        const auto& p = pose->pose;
        return {frame, space_pose{p.x, p.y, p.z, p.yaw_radians, p.scale}};
    }
};

floor_ref generated_ref(const scene_paint_catalog::floor& floor) {
    if (!floor.surface.frame)
        reject(refusal(refusal_reason::schema_value_required).surface_id(floor.transform.owner_id).field_path("Frame"));
    const auto& row = *floor.surface.frame;
    return {&floor.surface,
            floor.transform.owner_id,
            {{{row.cell_unit.numerator, row.cell_unit.denominator},
              {row.height_unit.numerator, row.height_unit.denominator},
              static_cast<row_direction>(row.row_direction)},
             0},
            &floor.transform};
}

floor_ref native_ref(const scene_generation& source, const map_surface& floor) noexcept {
    const auto at = source.native().poses.find({"Surface", floor.ground.id});
    return {floor.row, floor.ground.id, floor.ground.frame, at != source.native().poses.end() ? at->second : nullptr};
}

struct paint_patch {
    floor_ref paint;
    floor_ref target;
    const surface_patch* payload;
};

struct bare_paint {
    std::shared_ptr<const scene_acquisition_admission::retention> ownership;
    std::shared_ptr<const surface_patch> original;
    surface_patch geometry;
};

} // namespace

scene_paint_input find_scene_paint(const std::shared_ptr<const scene_generation>& source,
                                   const scene_demand_result& demand, const scene_scope& scope,
                                   const scene_native_input& native, scene_surface_admission& admission,
                                   scene_acquisition_admission::workspace* workspace) {
    scene_paint_input output;
    auto* shared = admission.shared();
    if (std::ranges::find(scope.surfaces.roles, surface_role::paint_override) == scope.surfaces.roles.end())
        return output;
    const auto& generated = source->paint().floors();
    const auto selected_owner = [&](std::string_view owner) {
        return std::ranges::binary_search(demand.owners, owner, ordinal_less{});
    };
    const auto target_of = [&](const root_surface& paint) -> std::optional<floor_ref> {
        if (!paint.paint_target_surface_id)
            return std::nullopt;
        if (const auto* target = source->lease().surface(*paint.paint_target_surface_id)) {
            const auto id = target->ground.id;
            const auto held = std::ranges::lower_bound(native.patches, id, ordinal_less{}, [](const auto& patch) {
                return patch.payload->data().key.surface_id;
            });
            if (held != native.patches.end() && held->payload->data().key.surface_id == id)
                return native_ref(*source, *target);
        }
        const auto found = generated.find(*paint.paint_target_surface_id);
        if (found != generated.end() && found->second.has_patches && selected_owner(found->second.owner))
            return generated_ref(found->second);
        return std::nullopt;
    };
    std::map<patch_key_view, paint_patch, surface_detail::key_less> requested;
    const auto want = [&](patch_key_view key, floor_ref paint, floor_ref target, const surface_patch* payload) {
        const auto at = std::ranges::lower_bound(native.patches, key, surface_detail::key_less{},
                                                 [](const scene_native_patch& row) { return row.payload->data().key; });
        if ((at != native.patches.end() && at->payload->data().key == key) || requested.contains(key))
            return;
        if (workspace)
            workspace->reserve(256);
        requested.emplace(key, paint_patch{paint, target, payload});
    };
    for (const auto& floor : source->lease().picture().surfaces) {
        if (floor.ground.role != static_cast<std::uint8_t>(surface_role::paint_override))
            continue;
        const auto target = target_of(*floor.row);
        const auto entries = source->native().by_surface.find(floor.ground.id);
        if (!target || entries == source->native().by_surface.end())
            continue;
        const auto paint = native_ref(*source, floor);
        for (const auto& window : demand.windows) {
            const auto cells = paint_search_cells(window, paint.search(), target->search());
            for (const auto* entry : entries->second)
                if (entry->cells.overlaps(cells))
                    want(entry->key.view(), paint, *target, nullptr);
        }
    }
    for (const auto& [id, floor] : generated) {
        if (floor.patches.empty() || selected_owner(floor.owner))
            continue;
        const auto target = target_of(floor.surface);
        if (!target)
            continue;
        const auto paint = generated_ref(floor);
        for (const auto& window : demand.windows) {
            const auto cells = paint_search_cells(window, paint.search(), target->search());
            for (const auto& patch : floor.patches) {
                surface_slot_rect patch_range;
                require(patch_cells(patch.data(), patch_range));
                if (patch_range.overlaps(cells))
                    want(patch.data().key, paint, *target, &patch);
            }
        }
    }
    std::set<std::string_view, ordinal_less> declared;
    const auto describe = [&](floor_ref row) {
        if (!declared.insert(row.id).second)
            return;
        output.descriptors.push_back(row.surface);
        if (row.pose)
            output.transforms.push_back(*row.pose);
    };
    std::unique_ptr<surface_session> reader;
    for (const auto& [key, row] : requested) {
        admission.before_paint_target(row.target.id);
        describe(row.paint);
        if (shared)
            shared->before_resource("Patch", scene_patch_id(key));
        if (row.payload) {
            output.patches.push_back({{}, {source, row.payload}, {}});
            continue;
        }
        if (!reader) {
            admission.before_scope(scope.surfaces);
            output.opened_native = true;
            reader = scene_value(surface_session::open(map_lease::of(source->lease_owner()), scope.surfaces,
                                                       {{}, {}, true, shared, {}}));
        }
        auto read = scene_value(reader->read(key));
        if (!read.patch)
            reject(read.finding.value_or(refusal(refusal_reason::storage_read_changed).patch(key)));
        auto hold = shared ? shared->retain_patch(*source->lease().picture().root, *read.patch)
                           : scene_acquisition_admission::patch_hold{};
        output.retained_payload_bytes += hold.charged_bytes;
        auto geometry = read.patch->data();
        if (!geometry.records.empty() || !geometry.corner_dependencies.empty()) {
            constexpr std::uint64_t retained = 768;
            std::shared_ptr<const scene_acquisition_admission::retention> ownership;
            if (workspace) {
                auto construction = workspace->subscope();
                construction.reserve(retained);
                ownership = construction.publish(retained);
                output.retained_payload_bytes += retained;
            }
            geometry.records = {};
            geometry.corner_dependencies = {};
            const auto backing = std::make_shared<const bare_paint>(
                bare_paint{std::move(ownership), std::move(read.patch), patch_storage::retain_view(geometry)});
            read.patch = {backing, &backing->geometry};
            read.semantic_sha256.clear();
        }
        output.patches.push_back({std::move(hold.ownership), std::move(read.patch), std::move(read.semantic_sha256)});
    }
    return output;
}

} // namespace khaoz::worlddata::map
