#include "scene_paint.hpp"

#include "answer_errors.hpp"
#include "effective_children.hpp"
#include "open_map.hpp"
#include "patch_storage.hpp"
#include "prefab_asset.hpp"
#include "scene_capture_checks.hpp"
#include "scene_demand.hpp"
#include "scene_generation.hpp"
#include "scene_metadata_bytes.hpp"
#include "scene_surface_admission.hpp"
#include "support_payload.hpp"

#include <algorithm>
#include <limits>
#include <set>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr auto paint_role = static_cast<std::uint8_t>(surface_role::paint_override);
constexpr std::uint64_t floor_bytes = 96;
constexpr std::uint64_t patch_bytes = 48;

bool is_paint(const prefab_surface_child& child) noexcept { return child.surface.role == "PaintOverride"; }

const prefab_surface_child* surface_value(const prefab_child* child) noexcept {
    return child ? std::get_if<prefab_surface_child>(&child->value) : nullptr;
}

space_pose pose_in_space(const effective_transform& pose) noexcept {
    return {pose.x, pose.y, pose.z, pose.yaw_radians, pose.scale};
}

scene_paint_floor generated_ref(const scene_generation& source, const scene_paint_catalog::floor& floor) {
    return paint_floor_of(source.contents(), floor);
}

scene_paint_floor native_ref(const scene_generation& source, const map_surface& floor) {
    return paint_floor_of(floor, source.pose({"Surface", floor.ground.id}));
}

std::optional<scene_paint_floor> target_ref(const scene_generation& source, std::string_view id) {
    if (const auto* native = source.lease().surface(id))
        return native_ref(source, *native);
    const auto& floors = source.paint().floors();
    const auto floor = floors.find(id);
    if (floor != floors.end())
        return generated_ref(source, floor->second);
    return std::nullopt;
}

root_surface describe_generated(const scene_paint_floor& floor, std::string_view target) {
    root_surface surface{};
    surface.id = floor.id;
    const auto& frame = floor.search.frame.lattice;
    surface.frame = root_frame{{frame.cell_unit_metres.numerator, frame.cell_unit_metres.denominator},
                               {frame.height_unit_metres.numerator, frame.height_unit_metres.denominator},
                               static_cast<std::int64_t>(frame.rows),
                               0};
    surface.role = paint_role;
    surface.presence_policy = static_cast<std::uint8_t>(
        floor.original->presence_policy == "Native" ? presence_policy::native : presence_policy::legacy_tile_world);
    surface.paint_priority = floor.original->paint_priority;
    surface.paint_target_surface_id = target;
    return surface;
}

struct wanted_patch {
    scene_paint_floor painter;
    std::string_view target;
    const surface_patch* original;
};

struct bare_paint {
    std::shared_ptr<const scene_acquisition_admission::retention> ownership;
    std::shared_ptr<const surface_patch> original;
    surface_patch geometry;
};

std::shared_ptr<const surface_patch> paint_geometry(std::shared_ptr<const surface_patch> original, patch_key_view key,
                                                    scene_acquisition_admission::workspace* workspace,
                                                    std::uint64_t& retained_bytes) {
    constexpr std::uint64_t retained = 768;
    std::shared_ptr<const scene_acquisition_admission::retention> ownership;
    if (workspace) {
        auto construction = workspace->subscope();
        construction.reserve(retained);
        ownership = construction.publish(retained);
        retained_bytes += retained;
    }
    auto geometry = original->data();
    geometry.key = key;
    geometry.records = {};
    geometry.corner_dependencies = {};
    const auto backing = std::make_shared<const bare_paint>(
        bare_paint{std::move(ownership), std::move(original), patch_storage::retain_view(geometry)});
    return {backing, &backing->geometry};
}

} // namespace

scene_paint_floor paint_floor_of(const map_surface& floor, const standalone_transform* pose) noexcept {
    return {floor.ground.id,
            {floor.ground.frame, pose != nullptr ? std::optional(pose_in_space(pose->pose)) : std::nullopt},
            floor.row,
            nullptr,
            {}};
}

scene_paint_floor paint_floor_of(const scene_owners& owners, const scene_paint_catalog::floor& floor) {
    const auto& frame = floor.original->frame;
    const ground_frame lattice{
        {{frame.cell_unit.numerator, frame.cell_unit.denominator},
         {frame.height_unit.numerator, frame.height_unit.denominator},
         frame.row_direction == "NegativeZ" ? row_direction::negative_z : row_direction::positive_z},
        0};
    const auto id = floor.row->key.id;
    const auto pose = owners.poses.find({"Surface", id});
    if (pose == owners.poses.end())
        reject(refusal(refusal_reason::reference_missing).surface_id(id).field_path("Transform"));
    return {id, {lattice, pose_in_space(pose->second)}, nullptr, floor.original, floor.row->owner};
}

const prefab_surface_child* scene_paint_catalog::local_surface(const effective_child& child, const scene_owner& owner,
                                                               const verified_assets& assets) {
    if (!owner.instance || !child.definition)
        return nullptr;
    const auto& instance = *owner.instance;
    if (!instance.overrides.empty()) {
        auto [row, fresh] = overrides_.try_emplace(&instance);
        if (fresh)
            for (const auto& value : instance.overrides) {
                const auto* replacement = std::get_if<prefab_replace_override>(&value.value);
                const auto* addition = std::get_if<prefab_add_override>(&value.value);
                if (replacement || addition)
                    if (const auto* surface =
                            surface_value(replacement ? replacement->value.get() : addition->value.get()))
                        row->second.insert_or_assign(value.child.key, surface);
            }
        if (const auto changed = row->second.find(child.definition->key.key); changed != row->second.end())
            return changed->second;
    }
    const auto* prefab = assets.find_prefab(instance.resource_id);
    if (!prefab)
        return nullptr;
    auto [row, fresh] = base_sources_.try_emplace(prefab);
    if (fresh)
        for (const auto& definition : prefab->children)
            if (const auto* surface = surface_value(&definition))
                row->second.emplace(definition.key.key, surface);
    const auto original = row->second.find(child.definition->key.key);
    return original == row->second.end() ? nullptr : original->second;
}

void scene_paint_catalog::add(const scene_resource& row, const prefab_surface_child& world,
                              const effective_child& child, const scene_owner& owner, const verified_assets& assets,
                              scene_owners& names, scene_scan& scan) {
    if (world.patches.empty())
        return;
    const auto bad = [&] {
        reject(refusal(refusal_reason::reference_missing).surface_id(row.key.id).field_path("PaintSource"));
    };
    const auto painting = is_paint(world);
    const auto bytes = floor_bytes + (painting ? patch_bytes * world.patches.size() : 0);
    require(scan.reserve_working_bytes(bytes));
    working_bytes_ += bytes;
    const prefab_surface* original_ref = nullptr;
    std::vector<patch> patches;
    if (painting)
        patches.reserve(world.patches.size());
    if (const auto* support = child.support) {
        auto [at, fresh] = supports_.try_emplace(support);
        auto& origins = at->second;
        if (fresh) {
            require(scan.scratch(64 * (support->patches.size() + support->surfaces.size())));
            for (const auto& patch : support->patches)
                origins.patches.emplace(patch.data().heights.data(), &patch);
            for (const auto& floor : support->surfaces)
                origins.surfaces.emplace(floor.id, &floor);
        }
        for (const auto& patch : world.patches) {
            const auto found = origins.patches.find(patch.data().heights.data());
            if (found == origins.patches.end())
                bad();
            const auto surface = origins.surfaces.find(found->second->data().key.surface_id);
            if (surface == origins.surfaces.end())
                bad();
            original_ref = surface->second;
            if (painting)
                patches.push_back({found->second, {}});
        }
    } else {
        const auto* local = local_surface(child, owner, assets);
        if (!local)
            bad();
        original_ref = &local->surface;
        if (painting) {
            auto [at, fresh] = local_patches_.try_emplace(local);
            if (fresh) {
                require(scan.scratch(64 * local->patches.size()));
                for (const auto& original : local->patches) {
                    const auto key = original.data().key;
                    at->second.emplace(std::pair(key.slot_x, key.slot_z), &original);
                }
            }
            for (const auto& patch : world.patches) {
                const auto key = patch.data().key;
                const auto found = at->second.find({key.slot_x, key.slot_z});
                if (found == at->second.end())
                    bad();
                patches.push_back({found->second, {}});
            }
        }
    }
    const auto target =
        world.surface.paint_target_surface_id ? names.text(*world.surface.paint_target_surface_id) : std::string_view{};
    floors_.emplace(row.key.id, floor{&row, original_ref, target, std::move(patches)});
}

void scene_paint_catalog::forget_sources() noexcept {
    base_sources_.clear();
    overrides_.clear();
    local_patches_.clear();
    supports_.clear();
}

void scene_paint_catalog::finish_part(scene_scan& scan) {
    forget_sources();
    for (auto& [id, floor] : floors_)
        floor.retained = true;
    retain_floors(scan);
}

void scene_paint_catalog::finish(const scene_generation& source, scene_scan& scan) {
    forget_sources();
    const auto keep = [&](const scene_paint_floor& target) {
        if (target.original)
            floors_.find(target.id)->second.retained = true;
    };
    for (auto& [id, floor] : floors_) {
        if (floor.patches.empty() || floor.target.empty())
            continue;
        const auto target = target_ref(source, floor.target);
        if (!target) {
            std::vector<patch>().swap(floor.patches);
            continue;
        }
        floor.retained = true;
        keep(*target);
        const auto paint = generated_ref(source, floor);
        for (auto& patch : floor.patches) {
            surface_slot_rect cells{};
            require(patch_cells(patch.geometry->data(), cells));
            patch.bounds = painted_patch_box(cells, paint.search, target->search);
        }
        has_paint_ = true;
        turned_ |= turned_paint_search(paint.search, target->search);
    }
    for (const auto& [id, entry] : source.native().patches) {
        const auto* surface = source.lease().surface(entry->key.surface_id);
        if (!surface || surface->ground.role != paint_role || !surface->row->paint_target_surface_id)
            continue;
        const auto target = target_ref(source, *surface->row->paint_target_surface_id);
        if (!target)
            continue;
        keep(*target);
        require(scan.retain_bytes(patch_bytes));
        const auto paint = native_ref(source, *surface);
        native_.emplace(scene_dependency_key{"Patch", id},
                        native_patch{surface, entry, painted_patch_box(entry->cells, paint.search, target->search)});
        has_paint_ = true;
        turned_ |= turned_paint_search(paint.search, target->search);
    }
    retain_floors(scan);
}

void scene_paint_catalog::retain_floors(scene_scan& scan) {
    std::erase_if(floors_, [](const auto& entry) { return !entry.second.retained; });
    std::uint64_t retained_bytes = 0;
    for (const auto& [id, floor] : floors_)
        retained_bytes += floor_bytes + patch_bytes * floor.patches.size();
    scan.release_working_bytes(std::exchange(working_bytes_, 0));
    if (retained_bytes != 0)
        require(scan.retain_bytes(retained_bytes));
}

scene_row_bounds scene_paint_catalog::bounds() const noexcept {
    return {this, [](const void* opaque, const scene_resource& row) -> std::optional<scene_box> {
                const auto& index = *static_cast<const scene_paint_catalog*>(opaque);
                if (row.key.kind == "Patch") {
                    const auto at = index.native_.find(row.key);
                    if (at != index.native_.end())
                        return at->second.bounds.extent();
                } else if (row.key.kind == "Surface") {
                    const auto at = index.floors_.find(row.key.id);
                    if (at == index.floors_.end() || at->second.patches.empty() || at->second.target.empty())
                        return std::nullopt;
                    const auto& patches = at->second.patches;
                    auto box = patches.front().bounds.extent();
                    for (const auto& patch : std::span(patches).subspan(1))
                        box = scene_union(box, patch.bounds.extent());
                    return box;
                }
                return std::nullopt;
            }};
}

std::vector<scene_painter> scene_paint_catalog::near(const scene_generation& source,
                                                     const membership_rect& window) const {
    std::vector<scene_painter> painters;
    if (empty())
        return painters;
    const auto search = paint_index_window(window, turned());
    std::uint64_t visits = 0;
    const auto hits = source.spatial().query(search, {nullptr, [](const void*, const scene_resource&) { return true; }},
                                             std::numeric_limits<std::size_t>::max(), visits, bounds());
    for (const auto key : hits) {
        if (key.kind == "Patch") {
            const auto& row = native_.find(key)->second;
            if (const auto target = target_ref(source, row.surface->row->paint_target_surface_id.value_or("")))
                painters.push_back(
                    {native_ref(source, *row.surface), *target, {{row.entry->key.view(), row.entry->cells, nullptr}}});
            continue;
        }
        const auto& row = floors_.find(key.id)->second;
        const auto target = target_ref(source, row.target);
        if (!target)
            continue;
        painters.push_back({generated_ref(source, row), *target, {}});
        auto& painter = painters.back();
        for (const auto& patch : row.patches) {
            if (!touches(search, patch.bounds.extent()))
                continue;
            const auto& data = patch.geometry->data();
            surface_slot_rect cells{};
            require(patch_cells(data, cells));
            painter.patches.push_back({{painter.paint.id, data.key.slot_x, data.key.slot_z}, cells, patch.geometry});
        }
    }
    return painters;
}

scene_paint_input find_scene_paint(const std::shared_ptr<const scene_source>& source, const scene_demand_result& demand,
                                   const scene_scope& scope, const scene_native_input& native,
                                   scene_surface_admission& admission,
                                   scene_acquisition_admission::workspace* workspace) {
    scene_paint_input output;
    auto* shared = admission.shared();
    const auto owner_selected = [&](std::string_view owner) {
        return std::ranges::binary_search(demand.owners, owner, ordinal_less{});
    };
    const auto target_held = [&](const scene_paint_floor& target) {
        if (target.original)
            return target.owner && owner_selected(*target.owner);
        const auto found = std::ranges::lower_bound(native.patches, target.id, ordinal_less{}, [](const auto& patch) {
            return patch.payload->data().key.surface_id;
        });
        return found != native.patches.end() && found->payload->data().key.surface_id == target.id;
    };
    std::map<patch_key_view, wanted_patch, surface_detail::key_less> wanted;
    const auto want = [&](patch_key_view key, const scene_paint_floor& painter, std::string_view target,
                          const surface_patch* payload) {
        const auto held =
            std::ranges::lower_bound(native.patches, key, surface_detail::key_less{},
                                     [](const scene_native_patch& row) { return row.payload->data().key; });
        if ((held != native.patches.end() && held->payload->data().key == key) || wanted.contains(key))
            return;
        if (shared)
            shared->before_resource("Patch", scene_patch_id(key));
        if (workspace)
            workspace->reserve(256);
        wanted.emplace(key, wanted_patch{painter, target, payload});
    };
    const auto inspect = [&](const membership_rect& window) {
        for (const auto& painter : source->painters_near(window)) {
            const auto& [paint, target, patches] = painter;
            if ((paint.owner && owner_selected(*paint.owner)) || !target_held(target))
                continue;
            const auto cells = paint_search_cells(window, paint.search, target.search);
            for (const auto& patch : patches)
                if (patch.cells.overlaps(cells))
                    want(patch.key, paint, target.id, patch.original);
        }
    };
    for (std::size_t index = demand.main_paint ? 0 : 1; index < demand.windows.size(); ++index)
        if (!std::ranges::binary_search(demand.windows_without_paint, index))
            inspect(demand.windows[index]);
    for (const auto& window : demand.paint_only_windows)
        inspect(window);

    std::set<std::string_view, ordinal_less> described;
    std::unique_ptr<acquisition_source> reader;
    for (const auto& [key, row] : wanted) {
        admission.before_paint_target(row.target);
        if (described.insert(row.painter.id).second) {
            if (row.painter.native)
                output.descriptors.emplace_back(std::in_place_type<const root_surface*>, row.painter.native);
            else
                output.descriptors.emplace_back(std::in_place_type<root_surface>,
                                                describe_generated(row.painter, row.target));
            if (const auto& p = row.painter.search.pose)
                output.transforms.push_back(
                    {"Surface", row.painter.id, {p->x, p->y, p->z, p->yaw_radians, p->scale}, {}});
        }
        if (row.original) {
            auto patch = paint_geometry({source, row.original}, key, workspace, output.retained_payload_bytes);
            output.patches.push_back({{}, std::move(patch), {}});
            continue;
        }
        if (!reader) {
            admission.before_scope(scope.surfaces);
            output.opened_native = true;
            reader = scene_value(
                source->ground()->open(scope.surfaces, {.charge_skipped = true, .scene_admission = shared}));
        }
        auto read = scene_value(reader->read(key).value);
        if (!read.patch)
            reject(read.finding.value_or(refusal(refusal_reason::storage_read_changed).patch(key)));
        auto hold =
            shared ? shared->retain_patch(*source->root(), *read.patch) : scene_acquisition_admission::patch_hold{};
        output.retained_payload_bytes += hold.charged_bytes;
        const auto& data = read.patch->data();
        if (!data.records.empty() || !data.corner_dependencies.empty()) {
            read.patch = paint_geometry(std::move(read.patch), key, workspace, output.retained_payload_bytes);
            read.semantic_sha256.clear();
        }
        output.patches.push_back({std::move(hold.ownership), std::move(read.patch), std::move(read.semantic_sha256)});
    }
    return output;
}

} // namespace khaoz::worlddata::map
