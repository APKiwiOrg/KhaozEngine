#include "folder_links.hpp"

#include "building_intent.hpp"
#include "foliage.hpp"
#include "map_text.hpp"
#include "open_map.hpp"
#include "prefab_set.hpp"
#include "prefab_walk.hpp"
#include "refusal_error.hpp"
#include "scene_generation.hpp"
#include "surface_patch.hpp"
#include "water_block.hpp"

#include <algorithm>
#include <array>
#include <exception>
#include <limits>
#include <map>
#include <set>
#include <string>
#include <tuple>
#include <type_traits>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map {
namespace {

using role = prefab_occurrence_role;

/// What format 9 calls the kinds of things.
constexpr std::array<std::pair<std::string_view, check_kind>, 12> scene_kinds{{{"Placement", check_kind::placement},
                                                                               {"Instance", check_kind::instance},
                                                                               {"Prefab", check_kind::instance},
                                                                               {"Surface", check_kind::surface},
                                                                               {"Record", check_kind::record},
                                                                               {"Storey", check_kind::storey},
                                                                               {"WaterMedium", check_kind::medium},
                                                                               {"WaterBody", check_kind::water},
                                                                               {"Light", check_kind::light},
                                                                               {"Marker", check_kind::marker},
                                                                               {"RoofLink", check_kind::roof_link},
                                                                               {"RoofGroup", check_kind::roof_group}}};

check_kind kind_of(std::string_view kind) {
    const auto found = scene_kind(kind);
    if (!found)
        reject(refusal(refusal_reason::operation_kind_unsupported).subject_kind(kind));
    return *found;
}

constexpr std::array<std::pair<thing_list, check_kind>, 15> list_kinds{
    {{thing_list::placement, check_kind::placement},
     {thing_list::instance, check_kind::instance},
     {thing_list::transfer, check_kind::transfer},
     {thing_list::attachment, check_kind::attachment},
     {thing_list::transform, check_kind::transform},
     {thing_list::light, check_kind::light},
     {thing_list::marker, check_kind::marker},
     {thing_list::roof, check_kind::roof},
     {thing_list::roof_link, check_kind::roof_link},
     {thing_list::roof_group, check_kind::roof_group},
     {thing_list::storey, check_kind::storey},
     {thing_list::surface, check_kind::surface},
     {thing_list::water, check_kind::water},
     {thing_list::plant_owner, check_kind::plant_owner},
     {thing_list::plant_mask, check_kind::plant_mask}}};

/// Names that the walk knows and the capture of format 9 does not follow. Only the ground of the map has them, because
/// a part of a building carries all its names beside it.
struct known_gap {
    check_kind holder;
    role place;
    check_kind target;
};
constexpr std::array known_gaps{
    // The anchor says where a named record stands, and the capture follows the record itself.
    known_gap{check_kind::record, role::record_anchor, check_kind::surface},
    known_gap{check_kind::surface, role::record_anchor, check_kind::surface},
    known_gap{check_kind::water, role::record_anchor, check_kind::surface},
    // A window of format 9 finds the floors under a record by the squares that it reads, not by their names.
    known_gap{check_kind::record, role::vertex, check_kind::surface},
    known_gap{check_kind::record, role::patch_key, check_kind::surface},
    known_gap{check_kind::record, role::surface_text, check_kind::surface},
    known_gap{check_kind::patch, role::patch_key, check_kind::surface},
    // Every storey of the map is in every window.
    known_gap{check_kind::record, role::surface_text, check_kind::storey},
};

struct found_name {
    link_name target;
    role place;
    std::optional<patch_key_view> anchor;
};

/// A record with points on floors that may have a pose of their own.
struct shape_point {
    std::string_view floor;
    lattice_address address;
};

} // namespace

std::optional<check_kind> scene_kind(std::string_view kind) noexcept {
    const auto found = std::ranges::find(scene_kinds, kind, &std::pair<std::string_view, check_kind>::first);
    return found == scene_kinds.end() ? std::nullopt : std::optional(found->second);
}

std::optional<check_kind> kind_of_list(thing_list list) noexcept {
    const auto found = std::ranges::find(list_kinds, list, &std::pair<thing_list, check_kind>::first);
    return found == list_kinds.end() ? std::nullopt : std::optional(found->second);
}

std::string joined_name(std::initializer_list<std::string_view> parts) {
    std::string name;
    for (const auto part : parts)
        name.append(name.empty() ? "" : " ").append(part);
    return name;
}

std::string name_of_row(thing_list list, const canonical_object& row, std::string_view layer) {
    const auto text = [](const canonical_object& from, std::string_view member) {
        return canonical_decoded(from.at(member));
    };
    switch (list) {
    case thing_list::transfer: {
        const canonical_object child(canonical_object(row.at("binding")).at("child"));
        return joined_name({text(row, "instanceId"), text(child, "kind"), text(child, "key")});
    }
    case thing_list::attachment:
        return joined_name({text(row, "placementId"), text(row, "kind"), text(row, "resourceId")});
    case thing_list::transform:
        return joined_name({text(row, "kind"), text(row, "ownerId")});
    case thing_list::roof:
        return joined_name({text(row, "kind"), text(row, "id")});
    case thing_list::plant_owner: {
        const canonical_object owner(row.at("owner"));
        return joined_name({layer, text(owner, "kind"), text(owner, "id")});
    }
    case thing_list::plant_mask:
        return joined_name({layer, text(row, "id")});
    default:
        return text(row, "id");
    }
}

std::strong_ordering link_order(link_name a, link_name b) noexcept {
    if (a.kind != b.kind)
        return a.kind <=> b.kind;
    return ordinal_compare(a.id, b.id) <=> 0;
}

class link_reader::work {
  public:
    work(folder_budget& budget, conversion::conversion_memory& memory, const open_map& source)
        : budget_(budget), memory_(memory), source_(source), lease_(source.lease()), root_(*lease_.picture().root),
          result_(std::make_unique<map_links>(memory)) {
        if (const auto* transforms = root_.resource_transforms())
            for (const auto& row : transforms->rows())
                if (row.kind == "Surface" || row.kind == "Record")
                    (row.kind == "Surface" ? floor_poses_ : record_poses_).emplace(row.owner_id, row.pose);
    }

    void add_patch(const surface_patch& patch) {
        const auto& data = patch.data();
        const link_name row{check_kind::patch, text(scene_patch_id(data.key))};
        const auto refused = walk_ground_patch(
            patch, {this, [](void* context, const topology_record* record, const prefab_occurrence& name) noexcept {
                        return static_cast<work*>(context)->ground_name(record, name);
                    }});
        rethrow();
        if (refused)
            reject(*refused);
        names_.clear();
        for (auto& [record, name] : ground_)
            if (record == nullptr)
                names_.push_back(name);
        // The patch of an entry in the corners names itself first.
        follow({});
        add_links(row, row, data.key.surface_id);
        for (const auto& record : data.records) {
            const link_name thing{check_kind::record, text(record.id)};
            result_->homes.emplace(thing, thing);
            patches_.emplace(thing.id, key(data.key));
            names_.clear();
            for (const auto& [owner, name] : ground_)
                if (owner == &record)
                    names_.push_back(name);
            followed_.clear();
            scene_record_dependencies(record, {this, on_followed});
            rethrow();
            follow(followed_);
            add_links(thing, thing);
            add_shape(thing, record);
        }
        ground_.clear();
    }

    std::unique_ptr<map_links> finish(const std::shared_ptr<const verified_assets>& models) {
        constexpr auto rows = std::numeric_limits<std::int32_t>::max();
        constexpr auto bytes = std::numeric_limits<std::int64_t>::max();
        // What the capture counts is less than what it takes.
        constexpr std::uint64_t real_bytes = 4;
        scene_scan_limits limits{
            rows, rows,  rows,
            rows, bytes, static_cast<std::int64_t>(std::min<std::uint64_t>(budget_.left() / real_bytes, bytes))};
        const scene_observer observer{
            this,
            [](void* context, const observed_thing& thing) noexcept {
                static_cast<work*>(context)->guarded(&work::add_thing, thing);
            },
            [](void* context, std::string_view instance, std::span<const prefab_reference> roofs) noexcept {
                static_cast<work*>(context)->guarded(&work::add_roofs, instance, roofs);
            },
            [](void* context) noexcept { static_cast<work*>(context)->seen_ = true; }};
        const auto captured = scene_generation::capture(source_, models, limits, observer);
        rethrow();
        const auto* failed = std::get_if<scene_capture_failure>(&captured);
        if (failed != nullptr && !seen_)
            refuse(*failed);
        add_rows();
        resolve();
        if (failed != nullptr) {
            if (result_->missing.first.empty())
                refuse(*failed);
            return std::move(result_);
        }
        const auto& generation = *std::get<std::shared_ptr<const scene_generation>>(captured);
        const budget_room room(budget_, real_bytes * static_cast<std::uint64_t>(generation.work().retained_bytes));
        add_boxes(generation.contents());
        return std::move(result_);
    }

  private:
    struct floor {
        ground_frame frame;
        effective_transform pose;
    };
    /// Format 9 takes no chain that stands in another patch than its anchor says.
    struct named_chain {
        std::string_view id;
        patch_key_view anchor;
    };
    struct shape {
        link_name row;
        std::span<const shape_point> points;
        std::array<named_chain, 2> chains;
    };

    [[noreturn]] static void refuse(const scene_capture_failure& failed) {
        if (failed.status == scene_status::out_of_memory)
            throw std::bad_alloc{};
        // Only the room for the capture has a limit here.
        if (failed.status == scene_status::capacity_exceeded)
            throw budget_exceeded{};
        reject(failed.detail ? *failed.detail : refusal(refusal_reason::prefab_state_unreadable));
    }

    template <typename... Values>
    void guarded(void (work::*add)(Values...), std::type_identity_t<Values>... values) noexcept {
        if (failure_)
            return;
        try {
            (this->*add)(values...);
        } catch (...) {
            failure_ = std::current_exception();
        }
    }
    void rethrow() const {
        if (failure_)
            std::rethrow_exception(failure_);
    }

    std::string_view text(std::string_view value) {
        if (const auto found = texts_.find(value); found != texts_.end())
            return *found;
        auto* const bytes = std::pmr::polymorphic_allocator<char>(&result_->texts).allocate(value.size() + 1);
        std::ranges::copy(value, bytes);
        return *texts_.emplace(bytes, value.size()).first;
    }
    patch_key_view key(patch_key_view value) { return {text(value.surface_id), value.slot_x, value.slot_z}; }
    link_name name(link_name value) { return {value.kind, text(value.id)}; }
    link_name name(check_kind kind, std::initializer_list<std::string_view> parts) {
        return {kind, text(joined_name(parts))};
    }

    // What a visitor gives.

    static found_name found(const prefab_occurrence& value) {
        return {{kind_of(value.kind), value.id},
                value.role,
                value.role == role::record_id && value.record ? std::optional(value.record->anchor) : std::nullopt};
    }
    std::optional<refusal> child_name(const prefab_occurrence& value) noexcept {
        guarded(&work::push, value);
        return {};
    }
    std::optional<refusal> ground_name(const topology_record* record, const prefab_occurrence& value) noexcept {
        guarded(&work::push_ground, record, value);
        return {};
    }
    void push(const prefab_occurrence& value) { names_.push_back(found(value)); }
    void push_ground(const topology_record* record, const prefab_occurrence& value) {
        ground_.emplace_back(record, found(value));
    }
    void push_reference(const prefab_reference& value) {
        names_.push_back({{kind_of(value.kind), value.id}, role::record_id, {}});
    }
    void push_followed(scene_dependency_key value) { followed_.push_back(value); }
    static void on_followed(void* context, scene_dependency_key value) noexcept {
        static_cast<work*>(context)->guarded(&work::push_followed, value);
    }

    /// Fills the list with all names of a part of a building or of a thing that stands alone.
    void walk(const prefab_child& child) {
        names_.clear();
        const auto refused =
            walk_prefab_child(child, {this, [](void* context, const prefab_occurrence& value) noexcept {
                                          return static_cast<work*>(context)->child_name(value);
                                      }});
        walk_prefab_annotations(child, {this, [](void* context, const prefab_reference& value) noexcept {
                                            static_cast<work*>(context)->guarded(&work::push_reference, value);
                                        }});
        rethrow();
        if (refused)
            reject(*refused);
    }

    /// Compares the names with those that the capture follows, each by its kind.
    void follow(std::span<const scene_dependency_key> captured) {
        follows_.clear();
        for (const auto& row : captured)
            follows_.insert({kind_of(row.kind), row.id});
        walked_.clear();
        for (const auto& row : names_)
            walked_.insert(row.target);
    }
    void compare(link_name holder) {
        auto& count = result_->followed;
        const auto unknown = [&](check_kind target, std::string_view who) {
            ++count.different;
            if (!result_->unknown)
                result_->unknown = check_target{
                    name_of(holder.kind), std::string_view(std::string(name_of(target)).append(" only ").append(who))};
        };
        for (const auto& row : names_) {
            if (row.target == holder)
                continue;
            const auto gap = [&](const known_gap& known) {
                return known.holder == holder.kind && known.place == row.place && known.target == row.target.kind;
            };
            if (follows_.contains(row.target))
                ++count.equal;
            else if (std::ranges::any_of(known_gaps, gap))
                ++count.approved;
            else
                unknown(row.target.kind, "in the walk");
        }
        for (const auto& row : follows_)
            if (row != holder && !walked_.contains(row))
                unknown(row.kind, "in the capture");
    }

    /// Keeps each name of a thing once. A patch does not name the floor that it lies on.
    void add_links(link_name row, link_name holder, std::string_view own_floor = {}) {
        compare(holder);
        const auto before = [](const found_name& a, const found_name& b) {
            if (const auto order = link_order(a.target, b.target); order != 0)
                return order < 0;
            if (!a.anchor || !b.anchor)
                return !a.anchor && b.anchor.has_value();
            return key_compare(*a.anchor, *b.anchor) < 0;
        };
        std::ranges::sort(names_, before);
        const found_name* last = nullptr;
        for (const auto& found : names_) {
            const bool again = last != nullptr && !before(*last, found);
            last = &found;
            if (again || found.target == holder ||
                (!own_floor.empty() && found.target == link_name{check_kind::surface, own_floor}))
                continue;
            result_->links.push_back({row, holder, name(found.target), {}, false});
            anchors_.push_back(found.anchor ? std::optional(key(*found.anchor)) : std::nullopt);
        }
    }
    void add_link(link_name row, link_name target) {
        result_->links.push_back({row, row, name(target), {}, false});
        anchors_.emplace_back();
    }

    void add_thing(const observed_thing& thing) {
        const auto& child = thing.child;
        const auto row = name({kind_of(thing.owner.kind), thing.owner.id});
        const auto own = name({kind_of(child.key.kind), child.key.key});
        result_->homes.emplace(own, row);
        if (const auto* record = std::get_if<prefab_record_child>(&child.value)) {
            patches_.emplace(own.id, key(record->anchor));
            for (const auto& content : record->envelope.data().records)
                add_shape(row, content, own.id);
        } else if (const auto* surface = std::get_if<prefab_surface_child>(&child.value)) {
            const auto& from = surface->surface.frame;
            floors_.emplace(own.id, floor{{{from.cell_unit, from.height_unit,
                                            from.row_direction == "NegativeZ" ? row_direction::negative_z
                                                                              : row_direction::positive_z},
                                           0},
                                          thing.pose});
        }
        if (child.key.kind == "Light")
            lights_.emplace_back(own.id, row);
        else if (thing.box)
            result_->boxes.push_back({row, *thing.box});
        walk(child);
        follow(thing.followed);
        add_links(row, own);
    }
    void add_roofs(std::string_view instance, std::span<const prefab_reference> roofs) {
        for (const auto& roof : roofs)
            if (roof.scope == "World")
                add_link(name({check_kind::instance, instance}), {kind_of(roof.kind), roof.id});
    }

    // The rows of the map that no walk and no capture has.

    void add_rows() {
        for (const auto& surface : lease_.picture().surfaces)
            add_floor(surface);
        if (const auto* water = root_.water())
            for (const auto& medium : water->media())
                has(check_kind::medium, medium.key);
        if (const auto* set = root_.prefabs())
            add_prefabs(set->data());
        if (const auto* block = root_.building_intent()) {
            for (const auto& storey : block->data().storeys)
                has(check_kind::storey, storey.id);
            for (const auto& roof : block->data().roofs)
                add_link(name(check_kind::roof, {roof.kind, roof.id}), {kind_of(roof.kind), roof.id});
        }
        if (const auto* transforms = root_.resource_transforms())
            for (const auto& row : transforms->rows())
                add_link(name(check_kind::transform, {row.kind, row.owner_id}), {kind_of(row.kind), row.owner_id});
        if (const auto* plants = root_.foliage())
            for (const auto& layer : plants->layers)
                add_layer(layer);
    }
    link_name has(check_kind kind, std::string_view id) {
        const auto own = name({kind, id});
        result_->homes.emplace(own, own);
        return own;
    }
    void add_floor(const map_surface& surface) {
        const auto own = has(check_kind::surface, surface.ground.id);
        const auto moved = floor_poses_.find(own.id);
        floors_.emplace(own.id,
                        floor{surface.ground.frame,
                              moved == floor_poses_.end() ? effective_transform{0, 0, 0, 0, 1} : moved->second});
        prefab_surface_child content;
        content.surface.id = own.id;
        if (const auto& paint = surface.row->paint_target_surface_id)
            content.surface.paint_target_surface_id = *paint;
        if (const auto& indoor = surface.row->indoor_span; indoor && indoor->parent_space && indoor->parent_space->id) {
            const auto& space = *indoor->parent_space;
            content.surface.indoor_span.emplace().parent_space = {
                *space.id, space.anchor ? space.anchor->view() : patch_key_view{own.id, 0, 0}};
        }
        const prefab_child child{{"Surface", own.id}, std::move(content), {{0, 0, 0}, 0, 1}, {}, "Surface"};
        walk(child);
        followed_.clear();
        const auto refused = scene_dependencies(child, {this, on_followed});
        rethrow();
        if (refused)
            reject(*refused);
        follow(followed_);
        add_links(own, own);
    }
    void add_prefabs(const prefab_set_records& set) {
        for (const auto& instance : set.instances) {
            has(check_kind::instance, instance.id);
            for (const auto& binding : instance.bindings.entries)
                kept_.insert(name({kind_of(binding.child.kind), binding.world_id}));
        }
        for (const auto& transfer : set.transfers) {
            const auto& child = transfer.binding.child;
            add_link(name(check_kind::transfer, {transfer.instance_id, child.kind, child.key}),
                     {check_kind::instance, transfer.instance_id});
        }
        for (const auto& attachment : set.attachments) {
            if (attachment.retired)
                continue;
            const auto own =
                name(check_kind::attachment, {attachment.placement_id, attachment.kind, attachment.resource_id});
            add_link(own, {check_kind::placement, attachment.placement_id});
            for (const auto& child : attachment.children) {
                add_link(own, {kind_of(child.local_child.kind), child.world_id});
                if (child.anchor)
                    add_link(own, {check_kind::surface, child.anchor->surface_id});
            }
        }
    }
    void add_layer(const foliage::layer& layer) {
        const auto support = [&](link_name own, const foliage::binding& binding) {
            add_link(own, {binding.kind == foliage::support_kind::space ? check_kind::record : check_kind::surface,
                           binding.id});
        };
        const auto owner = [&](link_name own, const foliage::owner_ref& ref) {
            add_link(own, {kind_of(foliage::child_names.at(static_cast<std::size_t>(ref.kind))), ref.id});
        };
        const auto whole = name({check_kind::plant_layer, layer.id});
        support(whole, layer.support);
        for (const auto& ordinal : layer.ordinals)
            add_link(whole, {check_kind::surface, ordinal.surface_id});
        for (const auto& mask : layer.masks) {
            const auto own = name(check_kind::plant_mask, {layer.id, mask.id});
            owner(own, mask.owner);
            support(own, mask.support);
        }
        for (const auto& row : layer.owners) {
            const auto own =
                name(check_kind::plant_owner,
                     {layer.id, foliage::child_names.at(static_cast<std::size_t>(row.owner.kind)), row.owner.id});
            owner(own, row.owner);
            support(own, row.support);
        }
    }

    // What the names add up to.

    /// Whether the floor of an anchor stands with the record beside it. A record of a building stands with the
    /// building, also when its patch lies far away.
    [[nodiscard]] bool leads(patch_key_view anchor, link_name home, link_name target) const {
        if (home == target) {
            const auto patch = patches_.find(target.id);
            return patch != patches_.end() && patch->second == anchor;
        }
        const auto floor = result_->homes.find(link_name{check_kind::surface, anchor.surface_id});
        return floor != result_->homes.end() && floor->second == home;
    }

    void resolve() {
        std::map<std::tuple<check_kind, check_kind, bool>, std::uint64_t> counts;
        auto& links = result_->links;
        for (std::size_t at = 0; at < links.size(); ++at) {
            auto& link = links[at];
            if (const auto found = result_->homes.find(link.target); found != result_->homes.end())
                link.home = found->second;
            if (link.row.kind == check_kind::transform) {
                if (link.home != link.target)
                    ++(link.home ? result_->resting.transforms_inside : result_->resting.transforms_without_owner);
                continue;
            }
            if (link.row.kind == check_kind::transfer && !link.home) {
                ++result_->resting.transfers_without_building;
                continue;
            }
            if (const auto& home = link.home) {
                const auto& anchor = anchors_[at];
                link.led = link.target.kind == check_kind::record && anchor && leads(*anchor, *home, link.target);
                continue;
            }
            // Format 9 leaves an object in the list of the roofs when it goes.
            if (link.row.kind == check_kind::roof && kept_.contains(link.target))
                continue;
            // Format 9 builds no scene around a light without its object, even in a building.
            const bool inside = (link.row.kind == check_kind::instance || link.row != link.holder) &&
                                !(link.holder.kind == check_kind::light && link.target.kind == check_kind::placement);
            ++counts[{link.holder.kind, link.target.kind, inside}];
            if (inside)
                continue;
            if (auto& missing = result_->missing; missing.first.size() < missing_names::shown)
                missing.first.push_back(
                    {link.row.kind, std::string(link.row.id), link.target.kind, std::string(link.target.id)});
            else
                ++missing.more;
        }
        for (const auto& [kinds, number] : counts)
            result_->missing.kinds.push_back({std::get<0>(kinds), std::get<1>(kinds), std::get<2>(kinds), number});
    }

    void add_cells(std::pmr::vector<shape_point>& points, patch_key_view patch, std::span<const std::int32_t> cells) {
        if (cells.empty())
            return;
        std::int64_t min_x = slot_cells_per_side, min_z = min_x, max_x = 0, max_z = 0;
        for (const auto cell : cells) {
            const std::int64_t x = cell % slot_cells_per_side, z = cell / slot_cells_per_side;
            min_x = std::min(min_x, x);
            min_z = std::min(min_z, z);
            max_x = std::max(max_x, x + 1);
            max_z = std::max(max_z, z + 1);
        }
        const auto floor = text(patch.surface_id);
        for (const auto x : {min_x, max_x})
            for (const auto z : {min_z, max_z})
                points.push_back(
                    {floor, {patch.slot_x * slot_cells_per_side + x, patch.slot_z * slot_cells_per_side + z, 1}});
    }

    void add_shape(link_name row, const topology_record& record, std::string_view id = {}) {
        std::pmr::vector<shape_point> points(&memory_);
        std::array<named_chain, 2> chains{};
        const auto named = [&](const record_ref& chain) { return named_chain{text(chain.id), key(chain.anchor)}; };
        const auto add = [&](const lattice_vertex& vertex) {
            points.push_back({text(vertex.surface_id), vertex.address});
        };
        if (const auto* chain = std::get_if<boundary_chain>(&record.value)) {
            for (const auto& point : chain->vertices)
                add(point.vertex);
        } else if (const auto* seam = std::get_if<surface_seam>(&record.value)) {
            for (const auto& edge : {seam->first, seam->second}) {
                add(edge.from);
                add(edge.to);
            }
        } else if (const auto* strip = std::get_if<wall_strip>(&record.value)) {
            chains = {named(strip->lower_chain), named(strip->upper_chain)};
        } else if (const auto* portal = std::get_if<cave_portal>(&record.value)) {
            for (const auto& vertex : portal->interval)
                add(vertex);
            chains = {named(portal->band_bottom), portal->band_top ? named(*portal->band_top) : named_chain{}};
        } else if (const auto* outline = std::get_if<space_footprint>(&record.value)) {
            add_cells(points, outline->lattice, outline->slot_cells);
        } else if (const auto* opening = std::get_if<horizontal_opening>(&record.value)) {
            add_cells(points, opening->patch, opening->slot_cells);
        } else if (const auto* prism = std::get_if<prism_domain>(&record.value); prism && id.empty()) {
            // The capture gives the room of a building its box, and the ground has nobody else for it.
            const auto moved = record_poses_.find(row.id);
            const auto domain = scene_domain(
                prism->footprint, moved == record_poses_.end() ? effective_transform{0, 0, 0, 0, 1} : moved->second);
            if (const auto* box = std::get_if<scene_box>(&domain))
                result_->boxes.push_back({row, *box});
            return;
        } else {
            return;
        }
        auto* const kept = std::pmr::polymorphic_allocator<shape_point>(&result_->texts).allocate(points.size() + 1);
        std::uninitialized_copy(points.begin(), points.end(), kept);
        shapes_.emplace(id.empty() ? row.id : text(id), shape{row, {kept, points.size()}, chains});
    }

    [[nodiscard]] std::optional<scene_box> box_of(std::span<const shape_point> points) const {
        std::optional<scene_box> box;
        for (const auto& point : points) {
            const auto floor = floors_.find(point.floor);
            if (floor == floors_.end())
                continue;
            const water_ring ring(&point.address, 1);
            const auto spot = scene_domain({floor->second.frame.lattice, {}, {&ring, 1}}, floor->second.pose);
            if (const auto* place = std::get_if<scene_box>(&spot))
                box = box ? scene_union(*box, *place) : *place;
        }
        return box;
    }
    [[nodiscard]] bool stands_at(const named_chain& chain) const {
        const auto patch = patches_.find(chain.id);
        return patch != patches_.end() && patch->second == chain.anchor;
    }
    void add_boxes(const scene_owners& contents) {
        for (const auto& [id, row] : lights_)
            if (const auto light = contents.rows.find({"Light", id}); light != contents.rows.end())
                result_->boxes.push_back({row, light->second.bounds});
        for (const auto& [id, shape] : shapes_) {
            // The box of an object covers its model, not the points of the records in it.
            if (shape.row.kind == check_kind::placement)
                continue;
            auto box = box_of(shape.points);
            for (const auto& chain : shape.chains)
                if (const auto found = shapes_.find(chain.id); found != shapes_.end() && stands_at(chain))
                    if (const auto other = box_of(found->second.points))
                        box = box ? scene_union(*box, *other) : *other;
            if (box)
                result_->boxes.push_back({shape.row, *box});
        }
        for (const auto& [key, row] : contents.rows)
            if (key.kind == "Patch")
                result_->boxes.push_back({name({check_kind::patch, key.id}), row.bounds});
    }

    folder_budget& budget_;
    conversion::conversion_memory& memory_;
    const open_map& source_;
    map_lease lease_;
    const map_root& root_;
    std::unique_ptr<map_links> result_;
    std::exception_ptr failure_{};
    bool seen_ = false;
    std::vector<found_name> names_;
    std::vector<std::pair<const topology_record*, found_name>> ground_;
    std::vector<scene_dependency_key> followed_;
    std::set<link_name, link_name_less> follows_;
    std::set<link_name, link_name_less> walked_;
    std::pmr::set<std::string_view, ordinal_less> texts_{&memory_};
    std::pmr::set<link_name, link_name_less> kept_{&memory_};
    std::pmr::map<std::string_view, patch_key_view, ordinal_less> patches_{&memory_};
    std::pmr::map<std::string_view, effective_transform, ordinal_less> floor_poses_{&memory_};
    std::pmr::map<std::string_view, effective_transform, ordinal_less> record_poses_{&memory_};
    std::pmr::map<std::string_view, floor, ordinal_less> floors_{&memory_};
    std::pmr::map<std::string_view, shape, ordinal_less> shapes_{&memory_};
    std::pmr::vector<std::pair<std::string_view, link_name>> lights_{&memory_};
    std::pmr::vector<std::optional<patch_key_view>> anchors_{&memory_};
};

link_reader::link_reader(folder_budget& budget, conversion::conversion_memory& memory, const open_map& source)
    : work_(std::make_unique<work>(budget, memory, source)) {}
link_reader::~link_reader() = default;

void link_reader::add_patch(const surface_patch& patch) { work_->add_patch(patch); }

std::unique_ptr<map_links> link_reader::finish(const std::shared_ptr<const verified_assets>& models) {
    return work_->finish(models);
}

} // namespace khaoz::worlddata::map
