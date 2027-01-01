#include "folder_scene_owners.hpp"

#include "answer_errors.hpp"
#include "building_intent.hpp"
#include "filled.hpp"
#include "folder_child_links.hpp"
#include "map_tile_content.hpp"
#include "map_tile_validation.hpp"
#include "prefab_set.hpp"
#include "refusal_error.hpp"
#include "scene_capture_checks.hpp"
#include "scene_demand.hpp"
#include "scene_foliage_capture.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <limits>
#include <map>
#include <set>
#include <string>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

/// The lists out of which owners are made.
constexpr std::array owned_lists{thing_list::placement,  thing_list::instance, thing_list::light,
                                 thing_list::marker,     thing_list::roof,     thing_list::roof_link,
                                 thing_list::roof_group, thing_list::water};

/// The budget of the window counts, and the limits of a whole map have nothing to stop in one square.
constexpr scene_scan_limits one_square{.tiles = std::numeric_limits<std::int32_t>::max(),
                                       .metadata_rows = std::numeric_limits<std::int32_t>::max(),
                                       .memberships = std::numeric_limits<std::int32_t>::max(),
                                       .memberships_per_resource = std::numeric_limits<std::int32_t>::max(),
                                       .scanned_bytes = std::numeric_limits<std::int64_t>::max(),
                                       .metadata_bytes = std::numeric_limits<std::int64_t>::max()};

/// How a scene calls a kind that leads back to another owner.
std::string_view source_name(thing_kind kind) noexcept {
    switch (kind) {
    case thing_kind::roof_link:
        return "RoofLink";
    case thing_kind::roof_group:
        return "RoofGroup";
    case thing_kind::light:
        return "Light";
    case thing_kind::surface:
        return "Surface";
    default:
        return {};
    }
}

/// The box of a row in metres.
scene_box box_of(const std::array<std::int64_t, 4>& centimetres) noexcept {
    const auto metres = [](std::int64_t value) { return static_cast<double>(value) / 100; };
    constexpr auto infinity = std::numeric_limits<double>::infinity();
    const auto& [min_x, min_z, max_x, max_z] = centimetres;
    return {metres(min_x), -infinity, metres(min_z), metres(max_x), infinity, metres(max_z)};
}

std::uint64_t text_of(std::span<const std::string_view> rows) noexcept {
    std::uint64_t text = 0;
    for (const auto row : rows)
        text += row.size() + 1;
    return text;
}

/// What the tables of a square take for one thing and for one owner, beside the text of its row.
constexpr std::uint64_t table_node = 64;
constexpr std::uint64_t digest_text = 80;
constexpr std::uint64_t thing_bytes =
    sizeof(scene_owners::row_map::value_type) + sizeof(scene_owners::pose_map::value_type) +
    3 * (sizeof(std::string) + sizeof(scene_dependency_key)) + 6 * table_node + digest_text;
constexpr std::uint64_t owner_bytes = sizeof(scene_owners::owner_map::value_type) + 2 * table_node;

bool is_building_part(const scene_owner& owner) noexcept { return owner.instance != nullptr || owner.placement; }

} // namespace

void folder_scene_owners::keep(std::uint64_t bytes) {
    if (!budget_.charge(bytes))
        throw budget_exceeded{};
    charged_ += bytes;
}

void folder_scene_owners::list_room(std::uint64_t bytes) {
    if (bytes <= lists_)
        return;
    keep(bytes - lists_);
    lists_ = bytes;
}

folder_buildings& folder_scene_owners::buildings() {
    if (!buildings_)
        buildings_ = std::make_unique<folder_buildings>(assets_);
    return *buildings_;
}

square_owners* folder_scene_owners::at(square_place square) {
    const auto* loaded = reading_.take(square, thing_parts);
    if (loaded == nullptr || !loaded->things)
        return nullptr;
    const auto& things = *loaded->things;
    if (std::ranges::all_of(owned_lists, [&](thing_list list) { return things.of(list).empty(); }))
        return nullptr;
    const auto before = [](square_place a, square_place b) { return place_order(a, b) < 0; };
    const auto place_of_part = [](const std::unique_ptr<square_owners>& part) { return part->place; };
    if (const auto known = std::ranges::lower_bound(parts_, square, before, place_of_part);
        known != parts_.end() && (*known)->place == square)
        return known->get();
    // The ground of the square has a charge of its own.
    static_cast<void>(ground_.ground(square));
    budget_scope charged(budget_);
    auto added = decoded(*loaded);
    const auto bytes = added->bytes;
    auto* kept =
        parts_.insert(std::ranges::lower_bound(parts_, square, before, place_of_part), std::move(added))->get();
    charged.keep(bytes);
    charged_ += bytes;
    return kept;
}

void folder_scene_owners::know_layout(const prefab_instance& instance, square_owners& part) {
    const auto known = std::ranges::lower_bound(known_layouts_, instance.resource_id, ordinal_less{});
    if (known != known_layouts_.end() && *known == instance.resource_id)
        return;
    const auto* resource = assets_->graph().find_resource(instance.resource_id);
    if (resource == nullptr)
        return;
    const auto bytes = buildings().building_room(instance);
    if (!budget_.charge(bytes))
        throw budget_exceeded{};
    part.bytes += bytes;
    known_layouts_.insert(known, resource->declaration().reference.id);
}

void folder_scene_owners::add_objects(const loaded_square& square, scene_owner_capture& capture, scene_owners& made,
                                      growing_room& room) {
    const auto rows = filled(square.things).of(thing_list::placement);
    if (rows.empty())
        return;
    const budget_room rows_room(budget_, row_form::typed_bytes(text_of(rows)));
    std::string text(R"({"placements":)");
    for (const auto row : rows)
        text.append(row.data() == rows.front().data() ? "[" : ",").append(row);
    text.append(R"(],"spawns":[],"playerSpawns":[],"sculpt":[]})");
    const auto read = parse_map_tile(text, {square.place.x, square.place.z}, "map folder", "things");
    if (const auto* refused = std::get_if<refusal>(&read))
        reject(*refused);
    const auto& lists = std::get<map_tile_content>(read).lists;
    const map_tile_grid grid{root_->tile_size(), root_->sculpt_cell_size()};
    if (!lists.placements)
        reject(refusal(reason::prefab_state_unreadable));
    for (const auto& placed : *lists.placements) {
        if (!placed)
            reject(refusal(reason::prefab_state_unreadable));
        auto object = effective_placement(lists, *placed);
        const auto tile = grid.coord_of(object.x, object.z);
        const budget_room model(budget_, buildings().model_room(object));
        const auto before = made.rows.size();
        capture.add_placement(std::move(object), tile);
        room.charge(owner_bytes + (made.rows.size() - before) * thing_bytes);
    }
}

std::unique_ptr<square_owners> folder_scene_owners::decoded(const loaded_square& square) {
    const auto take = [&](std::uint64_t bytes) {
        if (!budget_.charge(bytes))
            throw budget_exceeded{};
    };
    constexpr std::uint64_t own_bytes = sizeof(square_owners) + 3 * sizeof(std::unique_ptr<square_owners>) +
                                        owned_lists.size() * sizeof(std::unique_ptr<const root_block>);
    take(own_bytes);
    auto part = std::make_unique<square_owners>();
    part->place = square.place;
    part->bytes = own_bytes;
    part->blocks.reserve(owned_lists.size());
    const auto block = [&]<typename Block>(thing_list list, std::type_identity<Block>) -> const Block* {
        const auto rows = square.things->of(list);
        if (rows.empty())
            return nullptr;
        const auto bytes = row_form::typed_bytes(text_of(rows));
        take(bytes);
        part->bytes += bytes;
        return &dynamic_cast<const Block&>(*part->blocks.emplace_back(ground_.form().read(list, rows)));
    };
    constexpr std::type_identity<prefab_set_block> prefabs;
    constexpr std::type_identity<building_intent_block> intent;
    scene_owner_lists lists;
    // The numbers of a folder are counted in each region, and whoever loads a square checks them.
    lists.high_water = std::numeric_limits<std::int64_t>::max();
    if (const auto* here = ground_.ground(square.place); here != nullptr && here->transforms)
        lists.transforms = dynamic_cast<const resource_transforms_block&>(*here->transforms).rows();
    if (const auto* rows = block(thing_list::instance, prefabs))
        lists.instances = rows->data().instances;
    if (const auto* rows = block(thing_list::attachment, prefabs))
        lists.attachments = rows->data().attachments;
    if (const auto* rows = block(thing_list::light, intent))
        lists.lights = rows->data().lights;
    if (const auto* rows = block(thing_list::marker, intent))
        lists.markers = rows->data().markers;
    if (const auto* rows = block(thing_list::roof, intent))
        lists.roofs = rows->data().roofs;
    if (const auto* rows = block(thing_list::roof_link, intent))
        lists.roof_links = rows->data().roof_links;
    if (const auto* rows = block(thing_list::roof_group, intent))
        lists.roof_groups = rows->data().roof_groups;
    if (const auto* rows = block(thing_list::water, std::type_identity<water_block>()))
        lists.water_bodies = rows->bodies();
    if (const auto* water = root_->water())
        lists.water_media = water->media();
    if (!layouts_)
        layouts_ = scene_value(make_effective_layout_cache(assets_));

    const scene_observer nobody;
    scene_scan scan(one_square);
    scene_foliage_metadata no_plants;
    scene_foliage_capture plants(nullptr, assets_->graph(), part->made, scan, no_plants);
    scene_owner_capture capture(root_, lists, assets_, digest_, std::nullopt, part->made, scan, plants, nobody,
                                layouts_);
    growing_room building(budget_);
    add_objects(square, capture, part->made, building);
    for (const auto& instance : lists.instances)
        if (!instance.removed) {
            know_layout(instance, *part);
            building.charge(buildings().building_room(instance));
        }
    part->loose = capture.add_part();
    const auto work = scan.work(true);
    const auto kept = static_cast<std::uint64_t>(work.retained_bytes) + part->made.owners.size() * owner_bytes +
                      part->made.rows.size() * thing_bytes + 2 * static_cast<std::uint64_t>(work.roof_name_bytes) +
                      part->loose.lights.capacity() * sizeof(scene_owner_capture::owned_light);
    take(kept);
    part->bytes += kept;
    return part;
}

std::optional<folder_scene_owners::owned_row> folder_scene_owners::find(scene_dependency_key key) const {
    for (const auto& part : parts_)
        if (const auto found = part->made.rows.find(key); found != part->made.rows.end())
            return owned_row{part.get(), &found->second};
    return std::nullopt;
}

row_answer<const scene_resource*> folder_scene_owners::row(scene_dependency_key key) {
    constexpr const scene_resource* nobody = nullptr;
    if (const auto known = find(key))
        return known->row;
    // The map has floors, records, storeys and media of its own, and they have no owner.
    const auto of_the_map = [&](const auto& answer) -> std::optional<row_answer<const scene_resource*>> {
        if (const auto* missing = std::get_if<not_loaded>(&answer))
            return *missing;
        return std::get<0>(answer) != nullptr ? std::optional(row_answer<const scene_resource*>(nobody)) : std::nullopt;
    };
    std::optional<row_answer<const scene_resource*>> own;
    if (key.kind == "Surface")
        own = of_the_map(ground_.surface(key.id));
    else if (key.kind == "Record")
        own = of_the_map(ground_.record(key.id));
    else if (key.kind == "Storey")
        own = of_the_map(ground_.storey(key.id));
    else if (key.kind == "WaterMedium" && root_->water() != nullptr &&
             std::ranges::find(root_->water()->media(), key.id, &water_medium::key) != root_->water()->media().end())
        own = nobody;
    if (own)
        return *std::move(own);
    const auto named = ground_.home_named(kind_of_child(key.kind), key.id);
    if (const auto* missing = std::get_if<not_loaded>(&named))
        return *missing;
    const auto& home = std::get<std::optional<square_place>>(named);
    if (!home)
        return nobody;
    if (reading_.state(*home) == square_state::not_loaded)
        return not_loaded{.squares = {*home}};
    static_cast<void>(at(*home));
    const auto found = find(key);
    return found ? found->row : nobody;
}

row_answer<bool> folder_scene_owners::is_global(scene_dependency_key key) {
    if (key.kind == "WaterMedium") {
        const auto* water = root_->water();
        return water != nullptr &&
               std::ranges::find(water->media(), key.id, &water_medium::key) != water->media().end();
    }
    if (key.kind != "Storey")
        return false;
    const auto storey = ground_.storey(key.id);
    if (const auto* missing = std::get_if<not_loaded>(&storey))
        return *missing;
    return std::get<const prefab_storey*>(storey) != nullptr;
}

std::span<const prefab_reference* const> folder_scene_owners::roofs_of(scene_dependency_key key) const {
    const auto found = find(key);
    if (!found)
        return {};
    const auto& named = found->part->made.roof_annotations;
    const auto rows = named.find(key);
    return rows != named.end() ? std::span<const prefab_reference* const>(rows->second)
                               : std::span<const prefab_reference* const>();
}

row_answer<const scene_roofs*> folder_scene_owners::roofs() {
    if (!roofs_.empty() && roof_parts_ == parts_.size())
        return roofs_.back().get();
    not_loaded missing;
    growing_room room(budget_);
    std::set<std::string_view, ordinal_less> standing, vain;
    const auto add = [&](std::set<std::string_view, ordinal_less>& names, std::string_view name) {
        room.charge(128);
        names.insert(name);
    };
    for (const auto& part : parts_) {
        for (const auto name : part->loose.roofs) {
            if (find({"Placement", name})) {
                add(standing, name);
                continue;
            }
            const auto named = ground_.home_named(thing_kind::placement, name);
            if (const auto* more = std::get_if<not_loaded>(&named))
                missing.add(*more);
            else if (!std::get<std::optional<square_place>>(named) && !ground_.is_kept(thing_kind::placement, name))
                add(vain, name);
        }
        const auto backs = reading_.backs_of(part->place);
        if (!reading_.reach_read(part->place))
            missing.reach.push_back(part->place);
        for (const auto& back : backs)
            if (back.source_kind == thing_kind::instance)
                if (const auto roof = find({"Placement", canonical_decoded(back.target_id)}))
                    add(standing, roof->row->key.id);
    }
    if (missing.any())
        return missing;
    keep(sizeof(scene_roofs) + 3 * sizeof(std::unique_ptr<const scene_roofs>) +
         (standing.size() + vain.size()) * sizeof(std::string_view));
    roofs_.push_back(std::make_unique<const scene_roofs>(std::vector(standing.begin(), standing.end()),
                                                         std::vector(vain.begin(), vain.end())));
    roof_parts_ = parts_.size();
    return roofs_.back().get();
}

row_answer<const effective_transform*> folder_scene_owners::seat_of(std::string_view placement) {
    const scene_dependency_key key{"Placement", placement};
    const auto object = row(key);
    if (const auto* missing = std::get_if<not_loaded>(&object))
        return *missing;
    const auto found = find(key);
    if (!found)
        return static_cast<const effective_transform*>(nullptr);
    return &found->part->made.poses.find(key)->second;
}

folder_scene_owners::place_answer folder_scene_owners::place_of_light(square_owners& part, scene_resource& row) {
    const auto light = std::ranges::find(part.loose.lights, row.key.id,
                                         [](const scene_owner_capture::owned_light& one) { return one.key.id; });
    if (light == part.loose.lights.end())
        reject(refusal(reason::prefab_state_unreadable).entity_id(row.key.id));
    const auto seat = seat_of(light->placement);
    if (const auto* missing = std::get_if<not_loaded>(&seat))
        return *missing;
    const auto* object = std::get<const effective_transform*>(seat);
    if (object == nullptr)
        reject(refusal(reason::reference_missing)
                   .placement_id(light->placement)
                   .entity_id(row.key.id)
                   .subject_kind("light owner"));
    row.bounds = scene_owner_capture::light_bounds(*light, *object);
    return row.bounds;
}

row_answer<bool> folder_scene_owners::is_brought(square_owners& part, const scene_resource& group) {
    not_loaded missing;
    for (const auto room : group.dependencies) {
        const auto found = row(room);
        if (const auto* more = std::get_if<not_loaded>(&found))
            missing.add(*more);
        else if (std::get<const scene_resource*>(found) != nullptr)
            return true;
    }
    for (const auto& [key, other] : part.made.rows)
        if (key.kind == "RoofLink" &&
            std::ranges::find(other.dependencies, group.key.id, &scene_dependency_key::id) != other.dependencies.end())
            return true;
    const auto backs = reading_.backs_of(part.place);
    if (!reading_.reach_read(part.place))
        missing.reach.push_back(part.place);
    const auto name = page_text(group.key.id);
    if (std::ranges::any_of(backs, [&](const back_entry& back) {
            return back.target_kind == thing_kind::roof_group && back.target_id == name;
        }))
        return true;
    if (missing.any())
        return missing;
    return false;
}

folder_scene_owners::place_answer folder_scene_owners::place_of(square_owners& part, scene_resource& row) {
    if (row.bounds || !row.owner)
        return row.bounds;
    if (row.key.kind == "Light")
        return place_of_light(part, row);
    const auto& owner = part.made.owners.find(*row.owner)->second;
    if (row.key.kind == "RoofLink") {
        const auto roof = std::ranges::find(row.dependencies, "Placement", &scene_dependency_key::kind);
        if (roof != row.dependencies.end()) {
            const auto found = this->row(*roof);
            if (const auto* missing = std::get_if<not_loaded>(&found))
                return *missing;
            if (const auto* placed = std::get<const scene_resource*>(found))
                return row.bounds = placed->bounds;
        }
    }
    if (!is_building_part(owner))
        return std::optional<scene_box>();
    if (row.key.kind == "RoofGroup") {
        const auto brought = is_brought(part, row);
        if (const auto* missing = std::get_if<not_loaded>(&brought))
            return *missing;
        if (std::get<bool>(brought))
            return std::optional<scene_box>();
    }
    return whole_place(part, owner);
}

folder_scene_owners::place_answer folder_scene_owners::whole_place(square_owners& part, const scene_owner& owner) {
    const auto known =
        std::ranges::find(part.boxes, &owner, &std::pair<const scene_owner*, std::optional<scene_box>>::first);
    if (known != part.boxes.end())
        return known->second;
    const auto kind = owner.instance != nullptr ? thing_kind::instance : thing_kind::placement;
    const auto id = owner.instance != nullptr ? owner.instance->id : filled(owner.placement).id;
    std::optional<scene_box> box;
    if (const auto* row = reading_.reaching_from(part.place, kind, page_text(id))) {
        box = box_of(row->box);
    } else {
        const auto answer = measured(part, owner);
        if (const auto* missing = std::get_if<not_loaded>(&answer))
            return *missing;
        box = std::get<std::optional<scene_box>>(answer);
    }
    keep(3 * sizeof(part.boxes.front()));
    part.boxes.emplace_back(&owner, box);
    return box;
}

folder_scene_owners::place_answer folder_scene_owners::measured(const square_owners& part, const scene_owner& owner) {
    const auto before = budget_.used();
    const auto object = [&] {
        const auto& placed = filled(owner.placement);
        return buildings().object_parts(
            {placed, part.made.poses.find({"Placement", placed.id})->second, owner.attachments}, budget_);
    };
    const auto parts = owner.instance != nullptr ? buildings().building(*owner.instance, budget_) : object();
    // The layout of a prefab stays in the cache of the buildings, and the parts go with this answer.
    budget_.release(parts.retained_bytes());
    charged_ += budget_.used() - before;
    const budget_room held(budget_, parts.retained_bytes());
    not_loaded missing;
    growing_room room(budget_);
    std::map<std::string, std::optional<outside_places::standing_floor>, ordinal_less> floors;
    std::map<const standing_parts::outside_name*, floor_points> chains;
    std::map<std::string, effective_transform, ordinal_less> seats;
    constexpr std::uint64_t node = 256;
    const auto stand_on = [&](const floor_points& points) {
        for (const auto& [name, list] : points) {
            if (floors.contains(name))
                continue;
            const auto floor = floor_named(name);
            if (const auto* more = std::get_if<not_loaded>(&floor)) {
                missing.add(*more);
                continue;
            }
            room.charge(node + name.size());
            floors.emplace(name, std::get<std::optional<outside_places::standing_floor>>(floor));
        }
    };
    stand_on(parts.outside);
    for (const auto& name : parts.names) {
        if (!name.chain || !name.patch)
            continue;
        const auto chain = chain_named(name);
        if (const auto* more = std::get_if<not_loaded>(&chain)) {
            missing.add(*more);
            continue;
        }
        const auto& points = std::get<std::optional<floor_points>>(chain);
        if (!points)
            continue;
        for (const auto& [floor, list] : *points)
            room.charge(node + floor.size() + list.size() * sizeof(lattice_address));
        stand_on(chains.emplace(&name, *points).first->second);
    }
    for (const auto& light : parts.lights) {
        const auto seat = seat_of(light.owner);
        if (const auto* more = std::get_if<not_loaded>(&seat)) {
            missing.add(*more);
            continue;
        }
        const auto* pose = std::get<const effective_transform*>(seat);
        if (pose == nullptr)
            reject(refusal(reason::reference_missing)
                       .placement_id(std::string_view(light.owner))
                       .subject_kind("light owner"));
        room.charge(node + light.owner.size());
        seats.emplace(light.owner, *pose);
    }
    if (missing.any())
        return missing;
    const fp::FpScope scope;
    const auto box = whole_box(scope, parts,
                               {[&](std::string_view name) {
                                    const auto found = floors.find(name);
                                    return found != floors.end() ? found->second : std::nullopt;
                                },
                                [&](const standing_parts::outside_name& name) -> const floor_points* {
                                    const auto found = chains.find(&name);
                                    return found != chains.end() ? &found->second : nullptr;
                                },
                                [&](std::string_view name) { return seats.find(name)->second; }});
    return box ? std::optional(box_of(widened_area(*box).box)) : std::nullopt;
}

void folder_scene_owners::look_inside(const owned_row& child, const inner_work& work) {
    const auto& owner = child.part->made.owners.find(filled(child.row->owner))->second;
    const auto before = budget_.used();
    if (owner.instance != nullptr)
        buildings().look_inside(*owner.instance, budget_, work);
    else if (owner.placement)
        buildings().look_inside(
            folder_buildings::standing_object{*owner.placement,
                                              child.part->made.poses.find({"Placement", owner.placement->id})->second,
                                              owner.attachments},
            budget_, work);
    charged_ += budget_.used() - before;
}

folder_scene_owners::floor_answer folder_scene_owners::floor_named(std::string_view id) {
    std::optional<outside_places::standing_floor> found;
    const auto owned = row({"Surface", id});
    if (const auto* missing = std::get_if<not_loaded>(&owned))
        return *missing;
    if (const auto child = find({"Surface", id})) {
        look_inside(*child, [&](const inner_parts& inner) {
            if (const auto floor = inner.floors.find(id); floor != inner.floors.end())
                found = {floor->second.frame, floor->second.pose};
        });
        return found;
    }
    const auto native = ground_.surface(id);
    if (const auto* missing = std::get_if<not_loaded>(&native))
        return *missing;
    if (const auto* floor = std::get<const map_surface*>(native)) {
        const auto moved = ground_.pose({"Surface", id});
        if (const auto* missing = std::get_if<not_loaded>(&moved))
            return *missing;
        const auto* pose = std::get<const standalone_transform*>(moved);
        found = {floor->ground.frame.lattice, pose != nullptr ? std::optional(pose->pose) : std::nullopt};
    }
    return found;
}

row_answer<std::optional<floor_points>> folder_scene_owners::chain_named(const standing_parts::outside_name& name) {
    std::optional<floor_points> found;
    const auto& anchor = filled(name.patch);
    if (!has({"Record", name.id}) && !has({"Surface", anchor.surface})) {
        const auto native = ground_.patch({anchor.surface, anchor.slot_x, anchor.slot_z});
        if (const auto* missing = std::get_if<not_loaded>(&native))
            return *missing;
        if (const auto* patch = std::get<const folder_patch*>(native)) {
            for (const auto& record : patch->patch.data().records)
                if (record.id == name.id && std::holds_alternative<boundary_chain>(record.value))
                    add_points(found.emplace(), record);
            return found;
        }
    }
    const auto owned = row({"Record", name.id});
    if (const auto* missing = std::get_if<not_loaded>(&owned))
        return *missing;
    if (const auto child = find({"Record", name.id}))
        look_inside(*child, [&](const inner_parts& inner) {
            if (const auto chain = inner.chains.find(name.id);
                chain != inner.chains.end() && chain->second.patch == anchor)
                found = chain->second.points;
        });
    return found;
}

row_answer<std::vector<const scene_resource*>>
folder_scene_owners::touching(const scene_box& box, scene_channels channels, scene_row_filter filter) {
    const auto reached = ground_.reached(box, channels);
    if (const auto* missing = std::get_if<not_loaded>(&reached))
        return *missing;
    const auto& squares = std::get<std::vector<square_place>>(reached);
    not_loaded missing;
    std::vector<const scene_resource*> found;
    std::uint64_t rows = 0;
    const auto add = [&](square_owners& part) {
        rows += part.made.rows.size();
        list_room(3 * sizeof(const scene_resource*) * rows);
        for (const auto& [id, owner] : part.made.owners) {
            // All that borrow the box of their building wait for the same things.
            bool waits = false;
            for (const auto key : owner.resources) {
                auto& row = part.made.rows.find(key)->second;
                if ((waits && !row.bounds) || !filter.accepts(filter.context, row))
                    continue;
                const auto place = place_of(part, row);
                if (const auto* more = std::get_if<not_loaded>(&place)) {
                    waits = true;
                    missing.add(*more);
                } else if (const auto& known = std::get<std::optional<scene_box>>(place);
                           known && touches(box, *known)) {
                    found.push_back(&row);
                }
            }
        }
    };
    for (const auto square : squares)
        if (auto* part = at(square))
            add(*part);
    if ((static_cast<unsigned>(channels) & static_cast<unsigned>(scene_channels::annotations)) != 0)
        for (const auto square : squares) {
            // A link of a building stands at its roof, and the roof can stand outside.
            const auto backs = reading_.backs_of(square);
            if (!reading_.reach_read(square)) {
                missing.reach.push_back(square);
                continue;
            }
            for (const auto& back : backs) {
                if (back.source_kind != thing_kind::roof_link || back.target_kind != thing_kind::placement ||
                    std::ranges::find(squares, back.source_square) != squares.end())
                    continue;
                if (reading_.state(back.source_square) == square_state::not_loaded) {
                    missing.squares.push_back(back.source_square);
                    continue;
                }
                static_cast<void>(at(back.source_square));
                const auto link = find({"RoofLink", canonical_decoded(back.source_id)});
                if (!link || !filter.accepts(filter.context, *link->row))
                    continue;
                const auto place = place_of(*link->part, *link->row);
                if (const auto* more = std::get_if<not_loaded>(&place))
                    missing.add(*more);
                else if (const auto& known = std::get<std::optional<scene_box>>(place); known && touches(box, *known))
                    found.push_back(link->row);
            }
        }
    if (missing.any())
        return missing;
    return found;
}

not_loaded folder_scene_owners::link(square_owners& part, std::string_view id, scene_owner& owner) {
    not_loaded missing;
    std::vector<std::string_view> edges;
    const auto lead_to = [&](const scene_resource* other) {
        if (other != nullptr && other->owner && *other->owner != id &&
            std::ranges::find(edges, *other->owner) == edges.end() &&
            std::ranges::find(owner.owner_edges, *other->owner) == owner.owner_edges.end())
            edges.push_back(*other->owner);
    };
    const auto backs = reading_.backs_of(part.place);
    if (!reading_.reach_read(part.place))
        missing.reach.push_back(part.place);
    for (const auto key : owner.resources) {
        auto& row = part.made.rows.find(key)->second;
        for (const auto dependency : row.dependencies) {
            const auto target = this->row(dependency);
            if (const auto* more = std::get_if<not_loaded>(&target))
                missing.add(*more);
            else
                lead_to(std::get<const scene_resource*>(target));
        }
        // A scene looks under a floor without cells for the floor that it paints.
        if (key.kind == "Surface" && !row.bounds) {
            const auto place = place_of(part, row);
            if (const auto* more = std::get_if<not_loaded>(&place))
                missing.add(*more);
            else
                row.bounds = std::get<std::optional<scene_box>>(place);
        }
        if (backs.empty())
            continue;
        const auto kind = kind_of_child(key.kind);
        const auto name = page_text(key.id);
        for (const auto& back : backs) {
            if (back.target_kind != kind || back.target_id != name || back.source_kind == thing_kind::instance)
                continue;
            if (reading_.state(back.source_square) == square_state::not_loaded) {
                missing.squares.push_back(back.source_square);
                continue;
            }
            static_cast<void>(at(back.source_square));
            if (const auto source = find({source_name(back.source_kind), canonical_decoded(back.source_id)}))
                lead_to(source->row);
        }
    }
    if (missing.any())
        return missing;
    keep(3 * (edges.size() * sizeof(std::string_view) + sizeof(const scene_owner*)));
    owner.owner_edges.insert(owner.owner_edges.end(), edges.begin(), edges.end());
    part.linked.push_back(&owner);
    return missing;
}

row_answer<const scene_owner*> folder_scene_owners::owner(std::string_view id) {
    const auto holder = std::ranges::find_if(
        parts_, [&](const std::unique_ptr<square_owners>& part) { return part->made.owners.contains(id); });
    if (holder == parts_.end())
        return static_cast<const scene_owner*>(nullptr);
    // What an edge needs can add more parts to the list.
    auto& part = **holder;
    auto& [name, owner] = *part.made.owners.find(id);
    if (std::ranges::find(part.linked, &owner) == part.linked.end())
        if (auto missing = link(part, name, owner); missing.any())
            return missing;
    return &owner;
}

} // namespace khaoz::worlddata::map
