#include "map_random_window.hpp"

#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/effective_annotation_digest.hpp"
#include "worlddata/map/open_map.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/scene_dependencies.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <filesystem>
#include <new>
#include <set>
#include <stdexcept>
#include <variant>
#include <vector>

namespace map_random {
namespace {

using namespace khaoz::worlddata::map;

scene_scope window_scope(square place) {
    static constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    const auto x = static_cast<float>(64 * place.x);
    const auto z = static_cast<float>(64 * place.z);
    constexpr float inset = 1.0F / 4096;
    const auto east = x + 64 - inset;
    const auto south = z + 64 - inset;
    return {{{}, {x, z}, {east, south}, {}, {}, roles, {}, {}}, {x, -512, z, east, 512, south}, scene_channels::all};
}

void write_pose(form_writer& out, const effective_transform& pose) {
    out.array([&] {
        out.number(pose.x);
        out.number(pose.y);
        out.number(pose.z);
        out.number(pose.yaw_radians);
        out.number(pose.scale);
    });
}

void write_native_pose(form_writer& out, const scene_generation& generation, scene_dependency_key key) {
    if (const auto pose = generation.native().poses.find(key); pose != generation.native().poses.end())
        write_pose(out, pose->second->pose);
    else
        out.null();
}

void write_resource(form_writer& out, const scene_generation& generation, const scene_resource_identity& name) {
    const auto& contents = generation.contents();
    const scene_dependency_key key{name.kind, name.id};
    out.array([&] {
        out.text(name.kind);
        out.text(name.id);
        if (const auto resource = contents.rows.find(key); resource != contents.rows.end())
            out.text(resource->second.digest);
        if (key.kind == "Surface" || key.kind == "Record")
            write_native_pose(out, generation, key);
        if (const auto pose = contents.poses.find(key); pose != contents.poses.end())
            write_pose(out, pose->second);
    });
}

struct record_requests {
    std::vector<scene_dependency_key> keys;
    bool exhausted = false;

    static void add(void* context, scene_dependency_key dependency) noexcept {
        auto& requests = *static_cast<record_requests*>(context);
        if (requests.exhausted)
            return;
        try {
            requests.keys.push_back(dependency);
        } catch (const std::bad_alloc&) {
            requests.exhausted = true;
        } catch (const std::length_error&) {
            requests.exhausted = true;
        }
    }
};

using patch_names = std::set<std::string, ordinal_less>;

bool ownerless_group_meets(const scene_generation& generation, const scene_resource& group, scene_box window) {
    if (group.key.kind != "RoofGroup" || !group.owner)
        return false;
    const auto owner = generation.contents().owners.find(*group.owner);
    if (owner == generation.contents().owners.end() || !owner->second.owner_edges.empty())
        return false;
    std::optional<scene_box> bounds;
    for (const auto room : group.dependencies) {
        if (room.kind != "Record")
            continue;
        const auto native = generation.native().records.find(room.id);
        if (native == generation.native().records.end())
            continue;
        const auto patch = generation.contents().rows.find({"Patch", scene_patch_id(native->second)});
        if (patch == generation.contents().rows.end())
            continue;
        if (const auto& area = patch->second.bounds; area)
            bounds = bounds ? scene_union(*bounds, *area) : *area;
    }
    return bounds && bounds->min_x <= window.max_x && bounds->max_x >= window.min_x && bounds->min_z <= window.max_z &&
           bounds->max_z >= window.min_z;
}

patch_names needed_patches(const scene_generation& generation, const scene_demand_result& demand) {
    patch_names selected;
    std::vector<patch_key_view> pending;
    const auto add_patch = [&](patch_key_view key) {
        if (selected.insert(scene_patch_id(key)).second)
            pending.push_back(key);
    };
    const auto add_record = [&](std::string_view id) {
        const auto native = generation.native().records.find(id);
        if (native != generation.native().records.end())
            add_patch(native->second);
    };
    for (const auto key : demand.native_patches)
        add_patch(key);
    for (const auto key : demand.required)
        if (key.kind == "Record")
            add_record(key.id);
    const auto authored = generation.lease().picture().root->patches();
    for (std::size_t index = 0; index < pending.size(); ++index) {
        const auto key = pending[index];
        const auto metadata = generation.native().patches.find(scene_patch_id(key));
        if (metadata != generation.native().patches.end())
            for (const auto& dependency : metadata->second->dependencies)
                add_patch(dependency.view());
        const auto patch =
            std::ranges::find_if(authored, [&](const surface_patch& value) { return value.data().key == key; });
        if (patch == authored.end())
            continue;
        record_requests requested;
        for (const auto& record : patch->data().records)
            scene_record_dependencies(record, {&requested, record_requests::add});
        if (requested.exhausted)
            throw std::bad_alloc();
        for (const auto dependency : requested.keys)
            if (dependency.kind == "Record")
                add_record(dependency.id);
    }
    return selected;
}

scene_demand_result demand_for(const open_map& map, const std::shared_ptr<const scene_generation>& generation,
                               const scene_scope& scope, bool without_roof_roots) {
    if (!without_roof_roots)
        return discover_scene(map, generation, scope, {}, {}, scene_merge_mode::defer);
    const scene_row_filter annotations{nullptr, [](const void*, const scene_resource& row) noexcept {
                                           return row.key.kind == "Light" || row.key.kind == "Marker" ||
                                                  row.key.kind == "Storey";
                                       }};
    std::uint64_t visited = 0;
    auto explicit_roots =
        generation->spatial().query(scene_discovery_bounds(scope), annotations, generation->metadata().size(), visited);
    for (const auto* row : generation->metadata())
        if (ownerless_group_meets(*generation, *row, scene_discovery_bounds(scope)))
            explicit_roots.push_back(row->key);
    auto filtered = scope;
    const auto channels =
        static_cast<unsigned>(filtered.channels) & ~static_cast<unsigned>(scene_channels::annotations);
    filtered.channels = static_cast<scene_channels>(channels);
    return discover_scene(map, generation, filtered, {}, scene_foliage_demand{explicit_roots, {}},
                          scene_merge_mode::defer);
}

using scene_names = std::set<scene_dependency_key, scene_key_less>;

std::vector<prefab_reference> copied(roof_reference_view refs) {
    std::vector<prefab_reference> result;
    for (const auto ref : refs)
        result.push_back(ref);
    return result;
}

std::string annotations_in(const effective_product& product, const scene_names& selected) {
    const auto published = product.building_intent().view();
    std::vector<prefab_reference> roofs;
    std::vector<prefab_roof_group> groups;
    std::vector<prefab_roof_link> links;
    std::vector<effective_annotation_light> lights;
    std::vector<effective_marker> markers;
    for (const auto roof : published.roofs)
        if (selected.contains({roof.kind, roof.id}))
            roofs.push_back(roof);
    for (const auto group : published.groups)
        if (selected.contains({"RoofGroup", group.id}))
            groups.push_back({group.id, copied(group.rooms)});
    for (const auto link : published.links)
        if (selected.contains({"RoofLink", link.id}))
            links.push_back({link.id, link.roof, copied(link.rooms), copied(link.groups), link.above_y});
    for (const auto& light : product.annotations().lights)
        if (selected.contains({"Light", light.value.id}))
            lights.push_back(light);
    for (const auto& marker : product.markers().markers)
        if (selected.contains({"Marker", marker.value->id}))
            markers.push_back(marker);
    auto digest = effective_annotations_digest({roofs, groups, links}, lights, markers);
    if (const auto* failure = std::get_if<refusal>(&digest))
        throw window_refusal{"annotation", 0, *failure, {}};
    return std::get<std::string>(std::move(digest));
}

std::string digest_scene(const scene_acquisition_result& acquired, const scene_generation& generation,
                         const scene_demand_result* demand, bool filter_roofs, std::string* ground_chain) {
    const auto selected = demand ? needed_patches(generation, *demand) : patch_names{};
    scene_names resources;
    if (filter_roofs)
        resources.insert(demand->required.begin(), demand->required.end());
    const auto incidental = [&](const std::string& id) {
        return demand && generation.native().patches.contains(id) && !selected.contains(id);
    };
    const khaoz::fp::FpScope scope;
    std::string bytes;
    auto hash = digest_stream("");
    form_writer out(scope, bytes, member_order::written, hash);
    out.array([&] {
        out.array([&] {
            for (const auto& name : acquired.witness.required) {
                const auto keep = name.kind == "Patch" ? !incidental(name.id)
                                                       : !filter_roofs || resources.contains({name.kind, name.id});
                if (keep)
                    write_resource(out, generation, name);
            }
        });
        out.array([&] {
            for (const auto& patch : acquired.scene->patches()) {
                const auto key = patch.patch->data().key;
                const auto id = scene_patch_id(key);
                // Native incidence can bring in patches whose cells and named records the window never uses.
                if (incidental(id)) {
                    if (ground_chain)
                        ground_chain->append(id).append(":").append(patch.digest).push_back('\n');
                    continue;
                }
                if (!generation.native().patches.contains(id) && filter_roofs &&
                    !resources.contains({"Surface", key.surface_id}))
                    continue;
                out.array([&] {
                    out.text(id);
                    out.text(patch.digest);
                    write_native_pose(out, generation, {"Surface", key.surface_id});
                    for (const auto& record : patch.patch->data().records)
                        write_native_pose(out, generation, {"Record", record.id});
                });
            }
        });
        const auto& product = acquired.scene->product();
        out.text(filter_roofs ? annotations_in(product, resources) : product.annotation_digest());
    });
    out.flush();
    return hex_text(hash.digest());
}

std::shared_ptr<const verified_assets> read_models(const map_root& root, std::span<const asset_file> files) {
    const auto graph = map_prefab_inventory_trace::document_graph(root, [&](const asset_reference& reference) {
        const auto found = std::ranges::find(files, reference.path, &asset_file::path);
        if (found != files.end())
            return found->text;
        return map_prefab_inventory_trace::file(std::filesystem::path("fixtures/map/maps/yard") / reference.path);
    });
    auto verified = verify_assets(graph);
    if (const auto* refused = std::get_if<khaoz::worlddata::map::refusal>(&verified))
        throw window_refusal{"assets", 0, *refused, {}};
    if (const auto* findings = std::get_if<findings_refusal>(&verified))
        throw window_refusal{"assets", 0, findings->first, {}};
    return std::get<std::shared_ptr<const verified_assets>>(std::move(verified));
}

} // namespace

old_map::old_map(std::string_view document, std::span<const asset_file> files,
                 std::shared_ptr<const verified_assets> models)
    : models_(std::move(models)) {
    auto opened = open_map::from_memory(document);
    if (const auto* refused = std::get_if<khaoz::worlddata::map::refusal>(&opened))
        throw window_refusal{"open", 0, *refused, {}};
    map_ = std::get<std::unique_ptr<open_map>>(std::move(opened));
    if (!models_)
        models_ = read_models(*map_->lease().picture().root, files);
    auto captured = scene_generation::capture(*map_, models_);
    if (const auto* failure = std::get_if<scene_capture_failure>(&captured))
        refusal_ = window_refusal{"capture", static_cast<std::uint8_t>(failure->status), failure->detail, {}};
    else
        generation_ = std::get<std::shared_ptr<const scene_generation>>(std::move(captured));
}

old_map::~old_map() = default;

std::string old_map::window(square place, std::string* ground_chain, std::string* roof_expansion) const {
    if (const auto& saved = refusal_)
        throw window_refusal{saved->stage, saved->status, saved->reason, saved->at, saved->capacity};
    const auto request = window_scope(place);
    const auto acquired = acquire_scene(*map_, generation_, request);
    if (!acquired.scene || !acquired.witness.unavailable.empty())
        throw window_refusal{"window", static_cast<std::uint8_t>(acquired.status), acquired.detail, place,
                             acquired.capacity};
    if (!ground_chain && !roof_expansion)
        return digest_scene(acquired, *generation_, nullptr, false, nullptr);

    const auto demand = demand_for(*map_, generation_, request, false);
    if (demand.status != scene_status::ready)
        throw window_refusal{"discovery", static_cast<std::uint8_t>(demand.status), demand.detail, place};
    auto ordinary = digest_scene(acquired, *generation_, &demand, false, ground_chain);
    if (!roof_expansion)
        return ordinary;

    // Roof links and groups enter through named owners, without seeding discovery from a fallback box.
    *roof_expansion = std::move(ordinary);
    const auto filtered = demand_for(*map_, generation_, request, true);
    if (filtered.status != scene_status::ready)
        throw window_refusal{"discovery", static_cast<std::uint8_t>(filtered.status), filtered.detail, place};
    return digest_scene(acquired, *generation_, &filtered, true, nullptr);
}

} // namespace map_random
