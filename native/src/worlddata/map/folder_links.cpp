#include "folder_links.hpp"

#include "folder_paint_reach.hpp"

#include "answer_errors.hpp"
#include "building_intent.hpp"
#include "composed_source.hpp"
#include "effective_roofs.hpp"
#include "folder_link_texts.hpp"
#include "foliage.hpp"
#include "ground_lattice.hpp"
#include "int128.hpp"
#include "map_text.hpp"
#include "open_map.hpp"
#include "prefab_set.hpp"
#include "prefab_walk.hpp"
#include "refusal_error.hpp"
#include "scene_capture_checks.hpp"
#include "scene_foliage_metadata.hpp"
#include "scene_generation.hpp"
#include "surface_patch.hpp"
#include "water_block.hpp"

#include "../json/js_escape.hpp"
#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <exception>
#include <functional>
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

/// The points of a thing that lie on one floor. A thing with cells of its own is its own floor.
struct shape_part {
    link_name floor;
    std::size_t first;
    std::size_t count;
};

std::int64_t cell_at(std::int64_t slot, std::int64_t inside) {
    const auto cell = signed_product(slot, slot_cells_per_side) + int128{inside};
    if (!fits_int64(cell))
        throw not_exact(exact_status::overflow);
    return low_int64(cell);
}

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
    for (const auto part : parts) {
        if (!name.empty())
            name.push_back(' ');
        // A blank ends a part, so one that has a blank itself stands in quotes.
        if (part.empty() || part.find_first_of(" \"") != std::string_view::npos) {
            name.push_back('"');
            json::append_escaped(name, part);
            name.push_back('"');
        } else {
            name.append(part);
        }
    }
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
                poses_.emplace(link_name{kind_of(row.kind), row.owner_id}, row.pose);
        for (const auto& surface : lease_.picture().surfaces) {
            const bool paints = surface.row != nullptr &&
                                surface.ground.role == static_cast<std::uint8_t>(surface_role::paint_override);
            add_cells_of(name({check_kind::surface, surface.ground.id}), surface.ground.frame.lattice,
                         paints ? surface.row->paint_target_surface_id.value_or("") : std::string_view{});
        }
    }

    void add_patch(const surface_patch& patch) {
        const auto& data = patch.data();
        const link_name row{check_kind::patch, text(scene_patch_id(data.key))};
        result_->homes.emplace(row, row);
        const auto& cells = data.rectangle;
        const auto& slot = data.key;
        add_corners({check_kind::surface, text(slot.surface_id)},
                    {cell_at(slot.slot_x, cells.min_x), cell_at(slot.slot_z, cells.min_z),
                     cell_at(slot.slot_x, std::int64_t{cells.min_x} + cells.width),
                     cell_at(slot.slot_z, std::int64_t{cells.min_z} + cells.depth)});
        keep_shape(row, row);
        const auto refused = walk_ground_patch(
            patch, {this, [](void* context, const topology_record* record, const prefab_occurrence& name) noexcept {
                        return static_cast<work*>(context)->ground_name(record, name);
                    }});
        rethrow();
        if (refused)
            reject(*refused);
        // The names of one record beside each other, and those of the patch itself before them.
        sort_ground();
        auto next = std::span<const ground_row>(ground_);
        const auto take = [&](const topology_record* record) {
            names_.clear();
            for (; !next.empty() && next.front().record == record; next = next.subspan(1))
                names_.push_back(next.front().name);
        };
        take(nullptr);
        // The patch of an entry in the corners names itself first.
        follow({});
        const bool lies_on_it = floors_.contains(link_name{check_kind::surface, data.key.surface_id});
        add_links(row, row, lies_on_it ? data.key.surface_id : std::string_view());
        for (const auto& record : data.records) {
            const link_name thing{check_kind::record, text(record.id)};
            result_->homes.emplace(thing, thing);
            patches_.emplace(thing.id, key(data.key));
            take(&record);
            followed_.clear();
            scene_record_dependencies(record, {this, on_followed});
            rethrow();
            follow(followed_);
            add_links(thing, thing);
            add_shape(thing, thing, record);
        }
        ground_.clear();
    }

    std::unique_ptr<map_links> finish(const std::shared_ptr<const verified_assets>& models,
                                      const std::function<void()>& add_objects) {
        constexpr auto rows = std::numeric_limits<std::int32_t>::max();
        constexpr auto bytes = std::numeric_limits<std::int64_t>::max();
        // What the capture counts is less than what it takes.
        constexpr std::uint64_t real_bytes = 4;
        // What the observer keeps meanwhile has to fit beside the capture.
        reserved_ = budget_.left() / 4 * 3;
        scene_scan_limits limits{
            rows, rows,  rows,
            rows, bytes, static_cast<std::int64_t>(std::min<std::uint64_t>(reserved_ / real_bytes, bytes))};
        const scene_observer observer{
            this,
            [](void* context, const observed_thing& thing) noexcept {
                static_cast<work*>(context)->guarded(&work::add_thing, thing);
            },
            [](void* context, std::string_view instance, std::span<const prefab_reference> roofs) noexcept {
                static_cast<work*>(context)->guarded(&work::add_roofs, instance, roofs);
            },
            [](void* context, const observed_back& back) noexcept {
                static_cast<work*>(context)->guarded(&work::add_back, back);
            },
            [](void* context) noexcept { static_cast<work*>(context)->seen_ = true; }};
        // Without a list of models nobody can tell which of them are missing.
        if (models == nullptr)
            reject(refusal(refusal_reason::prefab_state_unreadable).field_path("models"));
        models_ = models.get();
        const auto of_patches = result_->links.size();
        const auto captured = scene_generation::capture(source_, models, limits, observer);
        reserved_ = 0;
        rethrow();
        const auto* failed = std::get_if<scene_capture_failure>(&captured);
        if (failed != nullptr && !seen_) {
            result_->refused = std::make_shared<const refusal>(refused(*failed));
            if (!add_objects)
                reject(*result_->refused);
            forget_things(of_patches);
            add_objects();
            add_annotations();
        }
        const auto of_walks = result_->links.size();
        add_rows();
        compare_texts(of_walks);
        resolve();
        if (failed != nullptr) {
            if (result_->missing.names.empty())
                reject(refused(*failed));
            return std::move(result_);
        }
        const auto& generation = *std::get<std::shared_ptr<const scene_generation>>(captured);
        const budget_room room(budget_, real_bytes * static_cast<std::uint64_t>(generation.work().retained_bytes));
        add_lights(generation.contents());
        find_settings_floors();
        add_areas();
        add_paint_areas();
        add_plants(generation.foliage_metadata());
        return std::move(result_);
    }

    void add_object(const linked_object& object) {
        const auto own = has(check_kind::placement, object.id);
        if (object.asset && models_->graph().find_asset(*object.asset) == nullptr)
            add_link(own, {check_kind::asset, *object.asset});
        if (object.floor)
            add_link(own, {check_kind::surface, *object.floor});
        if (object.room)
            add_link(own, {check_kind::record, *object.room});
    }

  private:
    /// A name in a patch, the record that holds it and its place in the walk.
    struct ground_row {
        const topology_record* record;
        std::size_t place;
        found_name name;
    };
    /// A stable sort would take a list that fails without a word.
    void sort_ground() {
        std::ranges::sort(ground_, [](const ground_row& a, const ground_row& b) {
            return a.record != b.record ? std::less<>{}(a.record, b.record) : a.place < b.place;
        });
    }
    struct pair_less {
        bool operator()(const std::pair<link_name, link_name>& a, const std::pair<link_name, link_name>& b) const {
            const auto order = link_order(a.first, b.first);
            return order != 0 ? order < 0 : link_order(a.second, b.second) < 0;
        }
    };
    struct floor {
        lattice_frame frame;
        std::optional<effective_transform> pose;
        std::string_view painted;
    };
    struct observed_paint {
        link_name owner;
        std::string_view target;
        std::optional<paint_search> search;
        bool turned;
    };
    /// Format 9 takes no chain that stands in another patch than its anchor says.
    struct named_chain {
        std::string_view id;
        patch_key_view anchor;
    };
    /// The points of a thing as format 9 widens them, and as they are.
    struct extent {
        std::optional<scene_box> wide;
        std::optional<exact_area> exact;
        bool moved = false;

        void add(const extent& other) {
            moved = moved || other.moved;
            if (other.wide)
                wide = wide ? scene_union(*wide, *other.wide) : *other.wide;
            if (other.exact && !exact)
                exact = other.exact;
            else if (other.exact)
                exact = {
                    {std::min(exact->lower.x, other.exact->lower.x), std::min(exact->lower.z, other.exact->lower.z)},
                    {std::max(exact->upper.x, other.exact->upper.x), std::max(exact->upper.z, other.exact->upper.z)}};
        }
    };
    struct shape {
        link_name row;
        std::span<const shape_part> parts;
        std::span<const lattice_address> points;
        std::array<named_chain, 2> chains;
        /// What a link names.
        std::span<const named_chain> linked;
        /// Format 9 asks for the ground that a link touches, and there a prism has no shape.
        bool prism = false;
        extent area;
    };

    /// Only what the map says. Room and memory are thrown.
    static refusal refused(const scene_capture_failure& failed) {
        if (failed.status == scene_status::out_of_memory)
            throw std::bad_alloc{};
        // Only the room for the capture has a limit here.
        if (failed.status == scene_status::capacity_exceeded)
            throw budget_exceeded{};
        return failed.detail ? *failed.detail : refusal(refusal_reason::prefab_state_unreadable);
    }

    template <typename... Values>
    void guarded(void (work::*add)(Values...), std::type_identity_t<Values>... values) noexcept {
        if (failure_)
            return;
        try {
            (this->*add)(values...);
            if (budget_.left() < reserved_)
                throw budget_exceeded{};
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
        ground_.push_back({record, ground_.size(), found(value)});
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
        keep_names(row, holder, own_floor);
    }
    void keep_names(link_name row, link_name holder, std::string_view own_floor = {}) {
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
            ++result_->taken;
            anchors_.push_back(found.anchor ? std::optional(key(*found.anchor)) : std::nullopt);
        }
    }
    void add_link(link_name row, link_name target) {
        result_->links.push_back({row, row, name(target), {}, false});
        ++result_->taken;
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
                add_shape(own, row, content);
        } else if (const auto* surface = std::get_if<prefab_surface_child>(&child.value)) {
            const auto& from = surface->surface.frame;
            floors_.emplace(
                own, floor{{from.cell_unit, from.height_unit,
                            from.row_direction == "NegativeZ" ? row_direction::negative_z : row_direction::positive_z},
                           thing.pose,
                           keep_painted(painted_floor_of(surface->surface))});
            if (const auto target = painted_floor_of(surface->surface); !target.empty()) {
                const fp::FpScope scope;
                paint_.push_back({row, text(target),
                                  thing.box ? std::optional(paint_search_of(scope, *surface, thing.pose, *thing.box))
                                            : std::nullopt,
                                  thing.pose.yaw_radians != 0});
            }
        }
        if (const auto* object = std::get_if<prefab_placement>(&child.value))
            use_model(*object);
        if (const auto* marker = std::get_if<prefab_marker>(&child.value)) {
            const fp::FpScope scope;
            const auto& [x, y, z] = marker->position;
            const auto& archetype = marker->archetype_id;
            result_->markers.push_back({row, own.id, text(marker->name), text(marker->role),
                                        archetype ? std::optional(text(*archetype)) : std::nullopt, marker->enabled,
                                        scene_value(place_point(scope, thing.pose, {x, y, z}))});
        }
        if (child.key.kind == "Light")
            lights_.emplace_back(own.id, row);
        else if (thing.box && row.kind != check_kind::water)
            result_->boxes.push_back({row, *thing.box});
        walk(child);
        follow(thing.followed);
        add_links(row, own);
    }
    void use_model(const prefab_placement& object) {
        if (object.asset_id && !object.asset_id->empty())
            result_->models.insert(name({check_kind::asset, *object.asset_id}));
    }
    void add_roofs(std::string_view instance, std::span<const prefab_reference> roofs) {
        const auto own = name({check_kind::instance, instance});
        for (const auto& roof : roofs)
            if (roof.scope == "World") {
                const auto target = name({kind_of(roof.kind), roof.id});
                add_link(own, target);
                // Format 9 has all roofs of a map at hand. A page has to say it, so that an object is known as a roof
                // without its building.
                result_->backs.push_back({own, target});
            }
    }
    void add_back(const observed_back& back) {
        const auto& [source, target] = back;
        result_->backs.push_back({name({kind_of(source.kind), source.id}), name({kind_of(target.kind), target.id})});
    }

    // The rows of the map when format 9 does not capture it, each by itself.

    void forget_things(std::size_t of_patches) {
        std::erase_if(result_->homes, [](const auto& home) {
            return home.second.kind != check_kind::patch && home.second.kind != check_kind::record;
        });
        result_->links.erase(result_->links.begin() + static_cast<std::ptrdiff_t>(of_patches), result_->links.end());
        anchors_.resize(of_patches);
        result_->taken = of_patches;
    }
    void add_alone(std::string_view kind, std::string_view id, prefab_child_value value) {
        const auto own = has(kind_of(kind), id);
        walk({{kind, id}, std::move(value), {{0, 0, 0}, 0, 1}, {}, kind});
        keep_names(own, own);
    }
    void add_annotations() {
        if (const auto* block = root_.building_intent()) {
            const auto& intent = block->data();
            for (const auto& row : intent.lights)
                add_alone("Light", row.id, row);
            for (const auto& row : intent.markers)
                add_alone("Marker", row.id, row);
            for (const auto& row : intent.roof_links)
                add_alone("RoofLink", row.id, row);
            for (const auto& row : intent.roof_groups)
                add_alone("RoofGroup", row.id, row);
        }
        if (const auto* water = root_.water())
            for (const auto& body : water->bodies())
                add_alone("WaterBody", body.id, prefab_water_child{water_block::retain_views({}, {&body, 1})});
        if (const auto* set = root_.prefabs())
            for (const auto& instance : set->data().instances) {
                const auto own = has(check_kind::instance, instance.id);
                if (instance.removed)
                    continue;
                if (models_->find_prefab(instance.resource_id) == nullptr)
                    add_link(own, {check_kind::prefab, instance.resource_id});
                for (const auto& change : instance.overrides)
                    if (const auto asset = asset_of(change))
                        need_model(own, *asset);
                for (const auto& binding : instance.bindings.entries)
                    if (!binding.removed)
                        result_->homes.emplace(name({kind_of(binding.child.kind), binding.world_id}), own);
            }
    }
    /// The model that a change of a building asks for, or the change that a removal keeps, as in format 9.
    static std::optional<std::string_view> asset_of(const prefab_override& change) {
        const auto of_child = [](const prefab_child& child) {
            const auto* object = std::get_if<prefab_placement>(&child.value);
            return object == nullptr ? std::nullopt : object->asset_id;
        };
        const auto* removed = std::get_if<prefab_remove_override>(&change.value);
        const auto& kept = removed != nullptr && removed->previous != nullptr ? *removed->previous : change;
        if (const auto* placed = std::get_if<prefab_placement_override>(&kept.value))
            return placed->asset_id;
        if (const auto* added = std::get_if<prefab_add_override>(&kept.value))
            return of_child(*added->value);
        if (const auto* other = std::get_if<prefab_replace_override>(&kept.value))
            return of_child(*other->value);
        return std::nullopt;
    }
    void need_model(link_name row, std::string_view asset) {
        if (!asset.empty() && models_->graph().find_asset(asset) == nullptr)
            add_link(row, {check_kind::asset, asset});
    }
    /// Whether a model of an object may bring a thing with this name.
    [[nodiscard]] bool may_be_brought(link_name target) const {
        for (auto at = target.id.find('/'); at != std::string_view::npos; at = target.id.find('/', at + 1))
            if (result_->homes.contains(link_name{check_kind::placement, target.id.substr(0, at)}))
                return true;
        return false;
    }

    // The rows of the map that no walk and no capture has.

    void add_rows() {
        for (const auto& surface : lease_.picture().surfaces)
            add_floor(surface);
        if (const auto* water = root_.water()) {
            for (const auto& medium : water->media())
                has(check_kind::medium, medium.key);
            for (const auto& body : water->bodies())
                add_domain(name({check_kind::water, body.id}), body.domain);
        }
        if (const auto* set = root_.prefabs())
            add_prefabs(set->data());
        if (const auto* block = root_.building_intent()) {
            for (const auto& storey : block->data().storeys) {
                const auto own = has(check_kind::storey, storey.id);
                if (storey.instance_id)
                    add_link(own, {check_kind::instance, *storey.instance_id});
            }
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
    /// Compares the names of these rows with those that their text has.
    void compare_texts(std::size_t from) {
        std::pmr::set<std::pair<link_name, link_name>, pair_less> listed(&memory_);
        for (const auto& link : std::span(result_->links).subspan(from))
            if (!from_models(link.target.kind))
                listed.insert({link.holder, link.target});
        const auto count = listed.size();
        const auto unknown = [&](link_name holder, link_name target, std::string_view where) {
            ++result_->followed.different;
            if (!result_->unknown)
                result_->unknown =
                    check_target{name_of(holder.kind),
                                 std::string_view(std::string(name_of(target.kind)).append(" only ").append(where))};
        };
        std::pmr::set<std::pair<link_name, link_name>, pair_less> found(&memory_);
        const fp::FpScope scope;
        visit_text_names(scope, root_, budget_, [&](link_name holder, link_name target) {
            if (holder == target || !found.insert({name(holder), name(target)}).second)
                return;
            if (listed.erase({holder, target}) == 0)
                unknown(holder, target, "in the text");
        });
        result_->followed.equal += count - listed.size();
        for (const auto& [holder, target] : listed)
            unknown(holder, target, "in the rows");
    }
    link_name has(check_kind kind, std::string_view id) {
        const auto own = name({kind, id});
        result_->homes.emplace(own, own);
        return own;
    }
    void add_floor(const map_surface& surface) {
        const auto own = has(check_kind::surface, surface.ground.id);
        prefab_surface_child content{};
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
            if (instance.removed || models_ == nullptr)
                continue;
            result_->models.insert(name({check_kind::prefab, instance.resource_id}));
            if (const auto* file = models_->find_prefab(instance.resource_id))
                for (const auto& child : file->children)
                    if (const auto* object = std::get_if<prefab_placement>(&child.value))
                        use_model(*object);
        }
        visit_gone_placements(std::span(set.instances), set.transfers,
                              [this](std::string_view id) { gone_.insert(name({check_kind::placement, id})); });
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
            if (models_->graph().find_resource(attachment.resource_id) == nullptr)
                add_link(own, {check_kind::resource, attachment.resource_id});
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
        for (const auto& model : layer.models)
            need_model(whole, model.asset_id);
        for (const auto& rule : layer.rules)
            need_model(whole, rule.asset_id);
        for (const auto& material : layer.materials)
            if (models_->graph().find_resource(material.resource_id) == nullptr)
                add_link(whole, {check_kind::material, material.resource_id});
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
            if (link.row.kind == check_kind::roof && gone_.contains(link.target)) {
                ++result_->resting.roofs_without_object;
                continue;
            }
            const bool of_assets = from_models(link.target.kind);
            // Format 9 builds no scene around a light without its object, even in a building.
            const bool inside = (link.row.kind == check_kind::instance || link.row != link.holder) &&
                                !(link.holder.kind == check_kind::light && link.target.kind == check_kind::placement) &&
                                !of_assets;
            auto& missing = result_->missing;
            if (result_->refused && !of_assets && may_be_brought(link.target)) {
                ++missing.undecided;
                continue;
            }
            ++counts[{link.holder.kind, link.target.kind, inside}];
            if (inside)
                continue;
            // The list grows in steps, so an older one may stand beside it.
            if (!budget_.charge(3 * sizeof(missing_name) + link.row.id.size() + link.target.id.size() + 2))
                throw budget_exceeded{};
            missing.names.push_back(
                {link.row.kind, std::string(link.row.id), link.target.kind, std::string(link.target.id)});
        }
        for (const auto& [kinds, number] : counts)
            result_->missing.kinds.push_back({std::get<0>(kinds), std::get<1>(kinds), std::get<2>(kinds), number});
    }

    std::string_view keep_painted(std::string_view id) { return id.empty() ? id : text(id); }

    void add_cells_of(link_name thing, const lattice_frame& frame, std::string_view painted = {}) {
        const auto moved = poses_.find(thing);
        floors_.emplace(thing, floor{frame, moved == poses_.end() ? std::nullopt : std::optional(moved->second),
                                     keep_painted(painted)});
    }
    void add_point(link_name floor, lattice_address address) {
        if (parts_.empty() || parts_.back().floor != floor)
            parts_.push_back({floor, points_.size(), 0});
        points_.push_back(address);
        ++parts_.back().count;
    }
    void add_corners(link_name floor, const lattice_rect& cells) {
        for (const auto x : {cells.min_x, cells.max_x})
            for (const auto z : {cells.min_z, cells.max_z})
                add_point(floor, {x, z, 1});
    }
    void add_cells(patch_key_view patch, std::span<const std::int32_t> cells) {
        if (cells.empty())
            return;
        lattice_rect box{slot_cells_per_side, slot_cells_per_side, 0, 0};
        for (const std::int64_t cell : cells) {
            const auto x = cell % slot_cells_per_side, z = cell / slot_cells_per_side;
            box = {std::min(box.min_x, x), std::min(box.min_z, z), std::max(box.max_x, x + 1),
                   std::max(box.max_z, z + 1)};
        }
        add_corners({check_kind::surface, text(patch.surface_id)},
                    {cell_at(patch.slot_x, box.min_x), cell_at(patch.slot_z, box.min_z),
                     cell_at(patch.slot_x, box.max_x), cell_at(patch.slot_z, box.max_z)});
    }
    void add_domain(link_name thing, const water_domain& domain) {
        add_cells_of(thing, domain.frame);
        for (const auto& rect : domain.rects)
            add_corners(thing, {rect.min_x, rect.min_z, rect.max_x, rect.max_z});
        for (const auto& ring : domain.rings)
            for (const auto& address : ring)
                add_point(thing, address);
        keep_shape(thing, thing, {}, true);
    }

    void add_shape(link_name thing, link_name row, const topology_record& record) {
        std::array<named_chain, 2> chains{};
        const auto named = [&](const record_ref& chain) { return named_chain{text(chain.id), key(chain.anchor)}; };
        const auto add = [&](const lattice_vertex& vertex) {
            add_point({check_kind::surface, text(vertex.surface_id)}, vertex.address);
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
            add_cells(outline->lattice, outline->slot_cells);
        } else if (const auto* opening = std::get_if<horizontal_opening>(&record.value)) {
            add_cells(opening->patch, opening->slot_cells);
        } else if (const auto* prism = std::get_if<prism_domain>(&record.value); prism && thing == row) {
            // The capture gives the room of a building its box, and the ground has nobody else for it.
            add_domain(thing, prism->footprint);
            return;
        } else if (const auto* link = std::get_if<vertical_link>(&record.value); link && thing == row) {
            for (const auto list : {link->openings, link->portals, link->geometry_owners})
                for (const auto& reference : list)
                    linked_.push_back(named(reference));
        } else {
            return;
        }
        keep_shape(thing, row, chains);
    }
    void keep_shape(link_name thing, link_name row, const std::array<named_chain, 2>& chains = {}, bool prism = false) {
        const auto kept = [&]<typename T>(std::pmr::vector<T>& values) {
            auto* const room = std::pmr::polymorphic_allocator<T>(&shape_memory_).allocate(values.size() + 1);
            std::uninitialized_copy(values.begin(), values.end(), room);
            const std::span<const T> all(room, values.size());
            values.clear();
            return all;
        };
        shapes_.emplace(thing, shape{row, kept(parts_), kept(points_), chains, kept(linked_), prism, {}});
    }

    /// The area of the points of a thing alone. Only what stands in the map by itself has an exact one.
    [[nodiscard]] extent area_of(link_name thing, const shape& shape) const {
        constexpr effective_transform still{0, 0, 0, 0, 1};
        extent area;
        for (const auto& part : shape.parts) {
            const auto floor = floors_.find(part.floor);
            if (floor == floors_.end())
                continue;
            const auto& [frame, pose, painted] = floor->second;
            const water_ring points = shape.points.subspan(part.first, part.count);
            extent next{
                scene_value(scene_domain({frame, {}, {&points, 1}}, pose.value_or(still))), {}, pose.has_value()};
            if (thing == shape.row && !pose)
                for (const auto& address : points) {
                    exact_xz point{};
                    require(frame_world({frame, 0}, address, point));
                    next.add({{}, exact_area{point, point}, false});
                }
            area.add(next);
        }
        return area;
    }
    void add_lights(const scene_owners& contents) {
        for (const auto& [id, row] : lights_) {
            const auto light = contents.rows.find({"Light", id});
            if (light == contents.rows.end())
                continue;
            if (const auto& area = light->second.bounds; area)
                result_->boxes.push_back({row, *area});
        }
    }
    void add_areas() {
        for (auto& [thing, shape] : shapes_)
            shape.area = area_of(thing, shape);
        const auto shape_of = [&](const named_chain& named) -> const shape* {
            const auto found = shapes_.find(link_name{check_kind::record, named.id});
            const auto patch = patches_.find(named.id);
            return found != shapes_.end() && patch != patches_.end() && patch->second == named.anchor ? &found->second
                                                                                                      : nullptr;
        };
        const auto add_all = [&](extent& area, const shape& one) {
            area.add(one.area);
            for (const auto& chain : one.chains)
                if (const auto* found = shape_of(chain); found != nullptr)
                    area.add(found->area);
        };
        for (const auto& [thing, shape] : shapes_) {
            extent area;
            add_all(area, shape);
            for (const auto& named : shape.linked)
                if (const auto* found = shape_of(named); found != nullptr && !found->prism)
                    add_all(area, *found);
            if (thing.kind == check_kind::patch && area.wide) {
                const auto floor_name = shape.parts.front().floor;
                const auto& floor = floors_.find(floor_name)->second;
                if (!floor.painted.empty() || !in_settings_.contains(floor_name)) {
                    add_searched(shape, *area.wide, floor);
                    continue;
                }
            }
            const bool alone = thing == shape.row;
            const bool borders = alone && thing.kind == check_kind::record && !shape.prism;
            if (alone && !area.moved && area.exact)
                result_->boxes.push_back({shape.row, *area.exact, borders});
            else if (area.wide)
                result_->boxes.push_back({shape.row, *area.wide, borders});
        }
    }

    double painted_cell(const fp::FpScope& scope, std::string_view name) const {
        const auto target = floors_.find({check_kind::surface, name});
        return target == floors_.end()
                   ? 0.0
                   : painted_cell_metres(scope, {name, target->second.frame.cell_unit_metres, target->second.pose});
    }

    /// The floor itself, or nothing when nobody has it.
    [[nodiscard]] const floor* floor_called(std::string_view id) const {
        const auto found = id.empty() ? floors_.end() : floors_.find({check_kind::surface, id});
        return found == floors_.end() ? nullptr : &found->second;
    }

    void add_searched(const shape& patch, scene_box box, const floor& origin) {
        const fp::FpScope scope;
        const auto* under = floor_called(origin.painted);
        const bool under_turned = under != nullptr && under->pose && under->pose->yaw_radians != 0;
        auto stands = origin.pose;
        if (!stands && under != nullptr && under->pose) {
            // The paint has no place of its own, so the floor under it takes it along.
            stands = under->pose;
            box = scene_value(scene_domain({origin.frame, {}, {&patch.points, 1}}, *stands));
        }
        auto distance = floor_search_distance(scope, origin.frame.cell_unit_metres, patch.points, stands);
        if (under != nullptr && origin.pose)
            distance.cells = search_margin::posed_paint_cells;
        result_->boxes.push_back({patch.row,
                                  widen_floor_search(scope, box, distance, painted_cell(scope, origin.painted)), true,
                                  (stands && stands->yaw_radians != 0) || under_turned});
    }

    /// A floor with a square takes its paint along, and that paint the paint on it. What is left stands in map.json.
    void find_settings_floors() {
        std::pmr::multimap<std::string_view, std::string_view, ordinal_less> paint_on(&memory_);
        std::pmr::set<std::string_view, ordinal_less> in_squares(&memory_);
        std::pmr::vector<std::string_view> next(&memory_);
        const auto place = [&](std::string_view floor) {
            if (in_squares.insert(floor).second)
                next.push_back(floor);
        };
        for (const auto& row : root_.surfaces()) {
            const auto own = name({check_kind::surface, row.id.value_or("")});
            const bool moved = poses_.contains(own);
            const auto* floor = floor_called(own.id);
            if (moved || row.indoor_span)
                place(own.id);
            if (moved || floor == nullptr || floor->painted.empty())
                continue;
            const auto painted = name({check_kind::surface, floor->painted});
            paint_on.emplace(painted.id, own.id);
            result_->paints.push_back({own, painted, row.indoor_span.has_value()});
            if (const auto home = result_->homes.find(painted); home != result_->homes.end() && home->second != painted)
                place(painted.id);
        }
        while (!next.empty()) {
            const auto floor = next.back();
            next.pop_back();
            for (auto [paint, end] = paint_on.equal_range(floor); paint != end; ++paint)
                place(paint->second);
        }
        for (const auto& row : root_.surfaces())
            if (const auto own = name({check_kind::surface, row.id.value_or("")}); !in_squares.contains(own.id))
                in_settings_.insert(own);
    }

    void add_paint_areas() {
        const fp::FpScope scope;
        const auto has_square = [&](link_name floor) {
            return result_->homes.contains(floor) && !in_settings_.contains(floor);
        };
        for (const auto& paint : paint_) {
            const link_name target{check_kind::surface, paint.target};
            if (const auto& search = paint.search) {
                const auto* under = floor_called(paint.target);
                result_->boxes.push_back(
                    {paint.owner,
                     widen_floor_search(scope, search->box, search->distance, painted_cell(scope, paint.target)), false,
                     paint.turned || (under != nullptr && under->pose && under->pose->yaw_radians != 0)});
            }
            if (has_square(target))
                result_->backs.push_back({paint.owner, target});
        }
        for (const auto& [source, floor] : floors_) {
            const link_name target{check_kind::surface, floor.painted};
            const auto owner = result_->homes.find(source);
            if (!floor.painted.empty() && owner != result_->homes.end() && owner->second == source &&
                !in_settings_.contains(source) && has_square(target))
                result_->backs.push_back({source, target});
        }
    }

    void add_plants(const scene_foliage_metadata& metadata) {
        const auto add = [&](std::int32_t layer, const std::vector<foliage_owner_bounds>& owners) {
            for (const auto& [owner, bounds] : owners) {
                const link_name of{kind_of(owner.kind), owner.id};
                // Each mask of a floor of the settings stands alone, and the capture has them together.
                if (!in_settings_.contains(of))
                    result_->plants.push_back({layer, name(of), bounds, {}});
            }
        };
        const auto* plants = root_.foliage();
        if (plants == nullptr)
            return;
        add(0, metadata.placement_bounds());
        const fp::FpScope scope;
        std::int32_t number = 0;
        for (const auto& layer : plants->layers) {
            add(++number, metadata.owner_bounds(layer.id));
            for (const auto& mask : layer.masks) {
                const link_name owner{kind_of(foliage::child_names.at(static_cast<std::size_t>(mask.owner.kind))),
                                      mask.owner.id};
                if (!in_settings_.contains(owner))
                    continue;
                const auto door =
                    mask.kind == foliage::clearance_kind::door ? std::optional(layer.door_clearance) : std::nullopt;
                const auto square = [](float metres) {
                    return static_cast<std::int32_t>(std::floor(double{metres} / square_metres));
                };
                result_->plants.push_back(
                    {number, name(owner), foliage_proxy(scope, {0, 0, 0, 0, 1}, mask.footprint, door),
                     linked_plants::own_mask{text(mask.id),
                                             {square(mask.footprint.min_x), square(mask.footprint.min_z)}}});
            }
        }
    }

    folder_budget& budget_;
    conversion::conversion_memory& memory_;
    const open_map& source_;
    map_lease lease_;
    const map_root& root_;
    std::unique_ptr<map_links> result_;
    std::exception_ptr failure_{};
    const verified_assets* models_ = nullptr;
    bool seen_ = false;
    /// The room of a running capture.
    std::uint64_t reserved_ = 0;
    std::pmr::vector<found_name> names_{&memory_};
    std::pmr::vector<ground_row> ground_{&memory_};
    std::pmr::vector<scene_dependency_key> followed_{&memory_};
    std::pmr::set<link_name, link_name_less> follows_{&memory_};
    std::pmr::set<link_name, link_name_less> walked_{&memory_};
    std::pmr::set<std::string_view, ordinal_less> texts_{&memory_};
    std::pmr::set<link_name, link_name_less> gone_{&memory_};
    std::pmr::set<link_name, link_name_less> in_settings_{&memory_};
    std::pmr::map<std::string_view, patch_key_view, ordinal_less> patches_{&memory_};
    std::pmr::map<link_name, effective_transform, link_name_less> poses_{&memory_};
    std::pmr::map<link_name, floor, link_name_less> floors_{&memory_};
    std::pmr::vector<observed_paint> paint_{&memory_};
    std::pmr::monotonic_buffer_resource shape_memory_{&memory_};
    std::pmr::map<link_name, shape, link_name_less> shapes_{&memory_};
    std::pmr::vector<shape_part> parts_{&memory_};
    std::pmr::vector<lattice_address> points_{&memory_};
    std::pmr::vector<named_chain> linked_{&memory_};
    std::pmr::vector<std::pair<std::string_view, link_name>> lights_{&memory_};
    std::pmr::vector<std::optional<patch_key_view>> anchors_{&memory_};
};

link_reader::link_reader(folder_budget& budget, conversion::conversion_memory& memory, const open_map& source)
    : work_(std::make_unique<work>(budget, memory, source)) {}
link_reader::~link_reader() = default;

void link_reader::add_patch(const surface_patch& patch) { work_->add_patch(patch); }
void link_reader::add_object(const linked_object& object) { work_->add_object(object); }

std::unique_ptr<map_links> link_reader::finish(const std::shared_ptr<const verified_assets>& models,
                                               const std::function<void()>& add_objects) {
    return work_->finish(models, add_objects);
}

} // namespace khaoz::worlddata::map
