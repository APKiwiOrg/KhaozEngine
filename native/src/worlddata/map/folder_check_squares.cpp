#include "folder_check_facts.hpp"
#include "folder_check_input.hpp"
#include "folder_check_links.hpp"
#include "folder_check_paint.hpp"
#include "folder_check_values.hpp"
#include "folder_convert_rows.hpp"
#include "folder_links.hpp"
#include "folder_name_pages.hpp"

#include "answer_errors.hpp"
#include "building_intent.hpp"
#include "foliage.hpp"
#include "ground_lattice.hpp"
#include "map_expansion_input.hpp"
#include "prefab_set.hpp"
#include "refusal_error.hpp"
#include "resource_pose.hpp"
#include "scene_capture_checks.hpp"
#include "water_block.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <limits>
#include <map>
#include <optional>
#include <set>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map::check {
namespace {

std::int32_t square_at(double metres) {
    constexpr double most = 1e9;
    return static_cast<std::int32_t>(std::floor(std::clamp(metres / square_metres, -most, most)));
}
square_place square_at(double x, double z) { return {square_at(x), square_at(z)}; }
std::int32_t region_at(std::int32_t square) {
    return static_cast<std::int32_t>(std::floor(static_cast<double>(square) / region_squares));
}

/// The square of the lower corner of some points.
class lower_corner {
  public:
    void add(const posed_point& point) {
        x_ = std::min(x_, point.x);
        z_ = std::min(z_, point.z);
    }
    [[nodiscard]] square_place square() const { return square_at(x_, z_); }

  private:
    double x_ = std::numeric_limits<double>::infinity();
    double z_ = x_;
};

/// The same for points that no transform moves, by their exact numbers.
class exact_corner {
  public:
    void add(const lattice_frame& frame, lattice_address address) {
        exact_xz point{};
        require(frame_world({frame, 0}, address, point));
        if (!corner_)
            corner_ = point;
        corner_ = {std::min(corner_->x, point.x), std::min(corner_->z, point.z)};
    }
    [[nodiscard]] square_place square() const {
        const auto whole = [](const exact_value& metres) {
            exact_value squares;
            require(metres.divide_by_positive(square_metres, squares));
            return static_cast<std::int32_t>(std::clamp<std::int64_t>(squares.floor(), -1'000'000, 1'000'000));
        };
        const auto corner = corner_.value_or(exact_xz{});
        return {whole(corner.x), whole(corner.z)};
    }

  private:
    std::optional<exact_xz> corner_;
};

/// Works out where each row of a map of format 9 stands in format 10, by the table of its text.
class old_squares {
  public:
    old_squares(fact_list& facts, const map_expansion_input& input, const map_links& links, const outline_moves& moves,
                const fp::FpScope& scope, conversion::conversion_memory& memory, folder_places& places)
        : facts_(facts), places_(places), input_(input), root_(*input.lease.picture().root), links_(links),
          moves_(moves), scope_(scope), stands_(&memory), kept_(&memory), left_(&memory), gone_(&memory),
          poses_(&memory), floors_(&memory), paint_(&memory), settings_floors_(&memory), first_patches_(&memory),
          storeys_(&memory) {
        if (const auto* transforms = root_.resource_transforms())
            for (const auto& row : transforms->rows())
                poses_.emplace(link_name{kind_of(row.kind), row.owner_id}, row.pose);
        for (const auto& floor : root_.surfaces())
            if (floor.id && floor.frame)
                floors_.emplace(*floor.id, &floor);
        for (const auto& row : links_.paints)
            paint_.insert(row.paint.id);
    }

    void read() {
        tiles();
        const auto* prefabs = root_.prefabs();
        if (prefabs != nullptr)
            buildings(prefabs->data());
        ground();
        water();
        const auto* intent = root_.building_intent();
        if (intent != nullptr)
            annotations(intent->data());
        for (const auto& marker : links_.markers)
            if (marker.row.kind == check_kind::instance)
                add_marker(marker);
        if (prefabs != nullptr)
            handed_over(prefabs->data());
        if (intent != nullptr)
            roofs(intent->data().roofs);
        transforms();
        areas();
        plants();
        names();
    }

  private:
    using names_of_rows = std::pmr::map<link_name, square_place, link_name_less>;

    struct numbered {
        std::string_view id;
        check_kind kind;
        square_place square;
    };
    struct named_storey {
        patch_key_view patch;
        std::string_view prism;
    };

    static check_kind kind_of(std::string_view kind) { return scene_kind(kind).value_or(check_kind::settings); }

    static fact_values values_of(square_place square) { return fact_values{}.add(square.x).add(square.z); }

    void row(std::initializer_list<std::string_view> name, square_place square) {
        facts_.add(check_kind::square, name, values_of(square));
    }
    /// A row that names itself, and by which others find their squares.
    void own_row(link_name name, square_place square) {
        row({name.id, name_of(name.kind)}, square);
        stands_.emplace(name, square);
    }
    void in_settings(std::initializer_list<std::string_view> name) {
        facts_.add(check_kind::square, name, fact_values{}.add("map.json"));
    }

    /// Where a thing stands: by a row of its own, with the building or the object that brings it, or where a building
    /// keeps its name. A transfer only keeps a name free.
    [[nodiscard]] std::optional<square_place> home(link_name name) const {
        if (const auto own = stands_.find(name); own != stands_.end())
            return own->second;
        if (const auto brought = links_.homes.find(name); brought != links_.homes.end())
            if (const auto by = stands_.find(brought->second); by != stands_.end())
                return by->second;
        const auto left = left_.find(name);
        return left == left_.end() ? std::nullopt : std::optional(left->second);
    }
    [[nodiscard]] square_place home_or_origin(link_name name) const { return home(name).value_or(square_place{}); }

    [[nodiscard]] std::optional<effective_transform> pose(link_name name) const {
        const auto found = poses_.find(name);
        return found == poses_.end() ? std::nullopt : std::optional(found->second);
    }
    [[nodiscard]] posed_point placed(link_name name, const posed_point& point) const {
        return scene_value(place_point(scope_, pose(name), point));
    }

    void tiles() {
        each_tile(input_, [&](const map_tile_lists& lists) {
            const auto add = [&](const auto& rows, check_kind kind) {
                if (rows)
                    for (const auto& entity : *rows)
                        if (entity)
                            own_row({kind, lists.view(entity->id).value_or("")}, square_at(entity->x, entity->z));
            };
            add(lists.placements, check_kind::placement);
            add(lists.spawns, check_kind::spawn);
            add(lists.player_spawns, check_kind::player_spawn);
            if (lists.placements)
                for (const auto& object : *lists.placements)
                    if (object && object->numeric_id)
                        number(*object->numeric_id, {lists.view(object->id).value_or(""), check_kind::placement,
                                                     square_at(object->x, object->z)});
            const auto place = [&](const auto& rows, place_kind kind, const auto& archetype) {
                if (rows)
                    for (const auto& spawn : *rows)
                        if (spawn)
                            add_place(facts_, {kind,
                                               lists.view(spawn->id).value_or(""),
                                               {},
                                               {},
                                               archetype(*spawn),
                                               spawn->enabled,
                                               place_entry::point{spawn->x, std::nullopt, spawn->z},
                                               square_at(spawn->x, spawn->z)});
            };
            place(lists.spawns, place_kind::spawn,
                  [&](const map_tile_spawn& spawn) { return lists.view(spawn.archetype_id); });
            place(lists.player_spawns, place_kind::player_spawn,
                  [](const map_tile_player_spawn&) { return std::optional<std::string_view>(); });
        });
    }

    void buildings(const prefab_set_records& set) {
        for (const auto& instance : set.instances) {
            const auto square = square_at(instance.transform.position.x, instance.transform.position.z);
            own_row({check_kind::instance, instance.id}, square);
            for (const auto& binding : instance.bindings.entries) {
                const bool left = instance.removed || binding.removed;
                bound(binding, square, left);
                if (left)
                    left_.emplace(link_name{kind_of(binding.child.kind), binding.world_id}, square);
            }
        }
    }
    void bound(const prefab_binding& binding, square_place square, bool kept) {
        const auto kind = kind_of(binding.child.kind);
        if (kept)
            kept_.emplace(link_name{kind, binding.world_id}, square);
        if (binding.numeric_id)
            number(*binding.numeric_id, {binding.world_id, kind, square}, kept);
    }

    /// The transfers and the attachments, after everything that they may belong to.
    void handed_over(const prefab_set_records& set) {
        for (const auto& transfer : set.transfers) {
            const auto square = home_or_origin({check_kind::instance, transfer.instance_id});
            const auto& child = transfer.binding.child;
            row({transfer.instance_id, name_of(check_kind::transfer), child.kind, child.key}, square);
            bound(transfer.binding, square, true);
            if (transfer.retired && child.kind == "Placement")
                gone_.emplace(transfer.binding.world_id, square);
        }
        for (const auto& attachment : set.attachments)
            row({attachment.placement_id, name_of(check_kind::attachment), attachment.kind, attachment.resource_id},
                home_or_origin({check_kind::placement, attachment.placement_id}));
    }

    void ground() {
        each_patch(input_, [&](const surface_patch& whole) {
            const auto& patch = whole.data();
            const auto [first, added] = first_patches_.try_emplace(patch.key.surface_id, patch.key);
            if (!added && key_compare(patch.key, first->second) < 0)
                first->second = patch.key;
        });
        // A floor that follows a patch of another floor needs the square of that one first.
        std::vector<std::pair<link_name, patch_key_view>> follow;
        for (const auto& [id, surface] : floors_) {
            if (paint_.contains(id))
                continue;
            if (const auto anchor = floor({check_kind::surface, id}, *surface))
                follow.emplace_back(link_name{check_kind::surface, id}, *anchor);
        }
        for (const auto& [name, anchor] : follow)
            own_row(name, patch_square(anchor));
        place_paint();
        // They keep the order that they have among themselves.
        std::string_view last;
        for (const auto& surface : root_.surfaces())
            if (surface.id && settings_floors_.contains(*surface.id))
                facts_.add(check_kind::square, {*surface.id, name_of(check_kind::surface)},
                           fact_values{}.add("map.json").add(std::exchange(last, *surface.id)));
        each_patch(input_, [&](const surface_patch& whole) {
            const auto& patch = whole.data();
            row({patch.key.surface_id, name_of(check_kind::patch), std::to_string(patch.key.slot_x),
                 std::to_string(patch.key.slot_z)},
                patch_square(patch.key));
            for (const auto& record : patch.records) {
                const auto moved = moves_.find(record.id);
                stands_.emplace(link_name{check_kind::record, record.id},
                                patch_square(moved == moves_.end() ? patch.key : moved->second.to.view()));
                if (const auto* prism = std::get_if<prism_domain>(&record.value); prism && prism->storey_id)
                    prism_of(*prism->storey_id, {patch.key, record.id});
            }
        });
    }
    /// The first prism in the order of the patches and then of the names says where its storey stands.
    void prism_of(std::string_view storey, const named_storey& prism) {
        const auto [first, added] = storeys_.try_emplace(storey, prism);
        if (added)
            return;
        const auto order = key_compare(prism.patch, first->second.patch);
        if (order < 0 || (order == 0 && ordinal_less{}(prism.prism, first->second.prism)))
            first->second = prism;
    }
    /// Gives the patch of the parent room when nothing else says where the floor stands.
    std::optional<patch_key_view> floor(link_name name, const root_surface& surface) {
        if (const auto moved = pose(name)) {
            own_row(name, square_at(moved->x, moved->z));
        } else if (!surface.indoor_span) {
            settings_floors_.insert(name.id);
        } else if (const auto first = first_patches_.find(name.id); first != first_patches_.end()) {
            own_row(name, slot_square(first->second));
        } else if (const auto& room = surface.indoor_span->parent_space; room && room->anchor) {
            return room->anchor->view();
        }
        return std::nullopt;
    }
    /// A room in paint leads to the slot of its patch, so no paint has a square before all of it has one.
    void place_paint() {
        const painted_ground ground{[&](link_name floor) { return home(floor); },
                                    [&](link_name paint) { return span_square(paint.id); }};
        const auto homes = spread_paint(links_.paints, ground, stands_.get_allocator().resource());
        for (std::size_t at = 0; at < homes.size(); ++at)
            if (const auto& name = links_.paints[at].paint; homes[at])
                own_row(name, *homes[at]);
            else
                settings_floors_.insert(name.id);
    }
    [[nodiscard]] square_place span_square(std::string_view floor) const {
        if (const auto first = first_patches_.find(floor); first != first_patches_.end())
            return slot_square(first->second);
        const auto found = floors_.find(floor);
        const auto* surface = found == floors_.end() ? nullptr : found->second;
        const bool anchored = surface != nullptr && surface->indoor_span && surface->indoor_span->parent_space &&
                              surface->indoor_span->parent_space->anchor;
        return anchored ? patch_square(surface->indoor_span->parent_space->anchor->view()) : square_place{};
    }
    /// The square of the lower corner of a slot, whatever window its patch has.
    [[nodiscard]] square_place slot_square(patch_key_view key) const {
        const auto found = floors_.find(key.surface_id);
        if (found == floors_.end())
            return {};
        const auto frame = found->second->frame.value_or(root_frame{});
        const lattice_frame lattice{{frame.cell_unit.numerator, frame.cell_unit.denominator},
                                    {frame.height_unit.numerator, frame.height_unit.denominator},
                                    static_cast<row_direction>(frame.row_direction)};
        exact_corner corner;
        for (const std::int64_t side : {0, 1})
            corner.add(lattice, {key.slot_x * slot_cells_per_side, (key.slot_z + side) * slot_cells_per_side, 1});
        return corner.square();
    }
    [[nodiscard]] square_place patch_square(patch_key_view key) const {
        const auto floor = stands_.find(link_name{check_kind::surface, key.surface_id});
        return floor == stands_.end() ? slot_square(key) : floor->second;
    }

    void water() {
        const auto* water = root_.water();
        if (water == nullptr)
            return;
        for (const auto& medium : water->media())
            in_settings({medium.key, name_of(check_kind::medium)});
        for (const auto& body : water->bodies()) {
            const link_name name{check_kind::water, body.id};
            const bool moved = pose(name).has_value();
            lower_corner corner;
            exact_corner exact;
            const auto add = [&](lattice_address address) {
                if (!moved) {
                    exact.add(body.domain.frame, address);
                    return;
                }
                exact_xz point{};
                require(frame_world({body.domain.frame, 0}, address, point));
                corner.add(placed(name, {point.x.to_double(scope_), 0, point.z.to_double(scope_)}));
            };
            for (const auto& rect : body.domain.rects)
                for (const auto x : {rect.min_x, rect.max_x})
                    for (const auto z : {rect.min_z, rect.max_z})
                        add({x, z, 1});
            for (const auto& ring : body.domain.rings)
                for (const auto& address : ring)
                    add(address);
            own_row(name, moved ? corner.square() : exact.square());
        }
    }

    void annotations(const building_intent_records& intent) {
        for (const auto& marker : intent.markers) {
            const link_name name{check_kind::marker, marker.id};
            const auto at = placed(name, {marker.position.x, marker.position.y, marker.position.z});
            own_row(name, square_at(at.x, at.z));
            add_marker({name, marker.id, marker.name, marker.role, marker.archetype_id, marker.enabled, at});
        }
        for (const auto& storey : intent.storeys) {
            const auto prism = storeys_.find(storey.id);
            own_row({check_kind::storey, storey.id}, prism != storeys_.end() ? patch_square(prism->second.patch)
                                                     : storey.instance_id
                                                         ? home_or_origin({check_kind::instance, *storey.instance_id})
                                                         : square_place{});
        }
        for (const auto& group : intent.roof_groups) {
            const auto first = std::ranges::min_element(group.rooms, ordinal_less{}, &prefab_reference::id);
            own_row({check_kind::roof_group, group.id},
                    first == group.rooms.end() ? square_place{} : target_square(*first));
        }
        for (const auto& link : intent.roof_links)
            own_row({check_kind::roof_link, link.id}, target_square(link.roof));
        for (const auto& light : intent.lights) {
            const link_name name{check_kind::light, light.id};
            const auto at = placed(name, {light.position.x, light.position.y, light.position.z});
            own_row(name, light.owner ? target_square(*light.owner) : square_at(at.x, at.z));
        }
    }
    /// An object can leave the list of the roofs behind, and then the transfer that keeps its name says the square.
    void roofs(std::span<const prefab_reference> rows) {
        for (const auto& roof : rows) {
            const auto gone = gone_.find(roof.id);
            row({roof.id, name_of(check_kind::roof), roof.kind},
                home({kind_of(roof.kind), roof.id}).value_or(gone == gone_.end() ? square_place{} : gone->second));
        }
    }
    [[nodiscard]] square_place target_square(const prefab_reference& target) const {
        return home_or_origin({kind_of(target.kind), target.id});
    }
    void add_marker(const linked_marker& marker) {
        add_place(facts_, {place_kind::marker, marker.id, marker.name, marker.role, marker.archetype, marker.enabled,
                           place_entry::point{marker.at.x, marker.at.y, marker.at.z}, home_or_origin(marker.row)});
    }

    void transforms() {
        if (const auto* transforms = root_.resource_transforms())
            for (const auto& transform : transforms->rows())
                row({transform.owner_id, name_of(check_kind::transform), transform.kind},
                    home({kind_of(transform.kind), transform.owner_id})
                        .value_or(square_at(transform.pose.x, transform.pose.z)));
    }

    void areas() {
        std::size_t order = 0;
        visit_areas(scope_, root_, [&](std::string_view name, std::span<const area_corner> corners) {
            lower_corner corner;
            for (const auto& [x, z] : corners)
                corner.add({x, 0, z});
            row({name, name_of(check_kind::area), std::to_string(order++)}, corner.square());
            add_place(facts_, {place_kind::area, {}, name, {}, {}, true, {}, corner.square()});
        });
    }

    void plants() {
        const auto* foliage = root_.foliage();
        if (foliage == nullptr)
            return;
        std::int64_t number = 0;
        for (const auto& layer : foliage->layers) {
            // A conversion makes the raster of a layer start where it always did.
            in_settings({layer.id, name_of(check_kind::plant_layer)});
            add_layer(facts_, layer.id, {++number, 0, 0});
            const auto owned = [&](const foliage::owner_ref& ref) {
                const link_name name{kind_of(foliage::child_names.at(static_cast<std::size_t>(ref.kind))), ref.id};
                const bool of_settings = ref.scope == foliage::reference_scope::world &&
                                         name.kind == check_kind::surface && !stands_.contains(name) &&
                                         floors_.contains(ref.id);
                return of_settings ? std::nullopt : std::optional(home_or_origin(name));
            };
            for (const auto& owner : layer.owners) {
                const auto kind = foliage::child_names.at(static_cast<std::size_t>(owner.owner.kind));
                if (const auto square = owned(owner.owner))
                    row({owner.owner.id, name_of(check_kind::plant_owner), kind, layer.id}, *square);
                else
                    in_settings({owner.owner.id, name_of(check_kind::plant_owner), kind, layer.id});
            }
            for (const auto& mask : layer.masks)
                row({mask.id, name_of(check_kind::plant_mask), layer.id},
                    owned(mask.owner).value_or(square_at(mask.footprint.min_x, mask.footprint.min_z)));
            for (const auto& chunk : layer.chunks) {
                const auto edge = [&](float origin, std::int32_t index) {
                    return square_at(
                        static_cast<float>(origin + static_cast<double>(index) * (32.0 * layer.cell_size)));
                };
                const square_place square{edge(layer.origin_x, chunk.key.x), edge(layer.origin_z, chunk.key.z)};
                row({layer.id, name_of(check_kind::plant_chunk), std::to_string(chunk.key.x),
                     std::to_string(chunk.key.z)},
                    {region_at(square.x), region_at(square.z)});
                places_.add_chunk(layer.id, square);
            }
        }
    }

    void number(std::int64_t value, const numbered& row, bool kept = false) {
        if (kept)
            kept_numbers_.emplace_back(value, row);
        else if (numbers_.emplace(value, row.id).second)
            facts_.add(check_kind::number, {row.id, std::to_string(value)}, number_values(row, false));
    }
    static fact_values number_values(const numbered& row, bool kept) {
        return values_of(row.square).add(name_of(row.kind)).add(kept);
    }

    /// The pages of ids and numbers. A name that is only kept can be kept in more than one square.
    void names() {
        std::uint64_t count = 0;
        const auto add = [&](link_name name, square_place square) {
            ++count;
            facts_.add(check_kind::id, {name.id, name_of(name.kind)}, values_of(square).add(false).add(true));
        };
        for (const auto& [name, square] : stands_)
            add(name, square);
        const auto child = [&](link_name name) {
            const auto brought = links_.homes.find(name);
            return brought != links_.homes.end() && brought->second != name &&
                   brought->second.kind == check_kind::instance;
        };
        for (const auto& [name, by] : links_.homes)
            if (child(name))
                add(name, home_or_origin(by));
        const link_name* last = nullptr;
        for (const auto& [name, square] : kept_) {
            if (stands_.contains(name) || child(name))
                continue;
            count += last == nullptr || *last != name ? 1 : 0;
            last = &name;
            facts_.add_choice(check_kind::id, {name.id, name_of(name.kind)}, values_of(square).add(true).add(true));
        }
        for (const auto& [value, row] : kept_numbers_)
            if (const auto living = numbers_.find(value); living == numbers_.end() || living->second != row.id)
                facts_.add_choice(check_kind::number, {row.id, std::to_string(value)}, number_values(row, true));
        std::int32_t buckets = 1;
        while (count > std::uint64_t{2048} * static_cast<std::uint64_t>(buckets))
            buckets *= 2;
        add_buckets(facts_, buckets);
    }

    fact_list& facts_;
    folder_places& places_;
    const map_expansion_input& input_;
    const map_root& root_;
    const map_links& links_;
    const outline_moves& moves_;
    const fp::FpScope& scope_;
    names_of_rows stands_;
    /// The names of removed children, removed buildings and transfers.
    std::pmr::multimap<link_name, square_place, link_name_less> kept_;
    /// The names of removed children and of the children of removed buildings alone.
    names_of_rows left_;
    /// The objects whose names a retired transfer keeps.
    std::pmr::map<std::string_view, square_place, ordinal_less> gone_;
    std::pmr::map<link_name, effective_transform, link_name_less> poses_;
    std::pmr::map<std::string_view, const root_surface*, ordinal_less> floors_;
    /// The floors of the map that paint and have no transform.
    std::pmr::set<std::string_view, ordinal_less> paint_;
    std::pmr::set<std::string_view, ordinal_less> settings_floors_;
    std::pmr::map<std::string_view, patch_key_view, ordinal_less> first_patches_;
    std::pmr::map<std::string_view, named_storey, ordinal_less> storeys_;
    std::map<std::int64_t, std::string_view> numbers_;
    std::vector<std::pair<std::int64_t, numbered>> kept_numbers_;
};

} // namespace

void add_place(fact_list& facts, const place_fact& place) {
    fact_values values;
    values.add(place.name).add(place.role).add(place.archetype).add(place.enabled).add(place.at.has_value());
    if (place.at)
        values.add(place.at->x).add(place.at->y).add(place.at->z);
    values.add(place.square.x).add(place.square.z);
    facts.add(check_kind::place,
              {place.kind == place_kind::area ? place.name : place.id,
               place_kind_names[static_cast<std::size_t>(place.kind)]},
              values);
}

void add_layer(fact_list& facts, std::string_view layer, const layer_fact& values) {
    facts.add(check_kind::plant_layer, {layer, "raster"},
              fact_values{}.add(values.number).add(values.first_x).add(values.first_z));
}

void add_buckets(fact_list& facts, std::int32_t buckets) {
    facts.add(check_kind::id, {"idBuckets"}, fact_values{}.add(buckets));
}

void add_old_squares(fact_list& facts, const map_expansion_input& input, const map_links& links,
                     const outline_moves& moves, const fp::FpScope& scope, conversion::conversion_memory& memory,
                     folder_places& places) {
    old_squares(facts, input, links, moves, scope, memory, places).read();
}

} // namespace khaoz::worlddata::map::check
