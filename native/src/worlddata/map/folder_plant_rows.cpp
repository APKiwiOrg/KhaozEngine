#include "folder_plant_rows.hpp"

#include "answer_errors.hpp"
#include "filled.hpp"
#include "folder_plant_geometry.hpp"
#include "scene_capture_checks.hpp"
#include "scene_demand.hpp"
#include "surface_ranges.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <limits>
#include <set>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr effective_transform standing{0, 0, 0, 0, 1};

scene_box box_around(const foliage_bounds& bounds) noexcept {
    constexpr auto infinity = std::numeric_limits<double>::infinity();
    // A box of plants is a millimetre wider than the one that a scene has for the same thing.
    const auto wide = bounds.envelope();
    return {wide.min_x, -infinity, wide.min_z, wide.max_x, infinity, wide.max_z};
}

/// Counts a row and says whether it is the first time in this layer.
bool first_time(const foliage_query_progress* progress, std::size_t place) {
    if (progress == nullptr)
        return true;
    progress->visit(progress->state, 1);
    auto& marks = progress->emitted;
    if (place >= marks.size())
        marks.resize(place + 1);
    return std::exchange(marks[place], progress->epoch) != progress->epoch;
}

bool is_marked(const foliage_query_progress& progress, std::size_t place) noexcept {
    return place < progress.emitted.size() && progress.emitted[place] == progress.epoch;
}

const foliage::owner_support* support_of(const std::vector<foliage::owner_support>& owners,
                                         const foliage::owner_ref& owner) noexcept {
    const auto found = std::ranges::find(owners, owner, &foliage::owner_support::owner);
    return found != owners.end() ? &*found : nullptr;
}

scene_dependency_key ground_of(const foliage::binding& binding) noexcept {
    return {binding.kind == foliage::support_kind::surface ? "Surface" : "Record", binding.id};
}

} // namespace

void folder_plant_rows::charge(std::uint64_t bytes) {
    if (!budget_.charge(bytes))
        throw budget_exceeded{};
    charged_ += bytes;
}

void folder_plant_rows::charge_answer(std::uint64_t& charged, std::uint64_t bytes) {
    if (bytes <= charged)
        return;
    charge(bytes - charged);
    charged = bytes;
}

const foliage::layer& folder_plant_rows::numbered(const foliage::layer& layer) const {
    const auto* found = chunks_.layer(layer.id);
    if (found == nullptr)
        reject(refusal(refusal_reason::reference_missing).layer_id(layer.id));
    return *found;
}

const folder_plant_rows::plant_square* folder_plant_rows::known(square_place square) {
    const auto before = [](square_place a, square_place b) { return place_order(a, b) < 0; };
    const auto place_of = [](const std::unique_ptr<const plant_square>& row) { return row->place; };
    const auto at = std::ranges::lower_bound(squares_, square, before, place_of);
    if (at != squares_.end() && (*at)->place == square)
        return at->get();
    const auto* part = owners_.at(square);
    std::size_t placements = 0, owners = 0, seated = 0;
    if (part != nullptr) {
        placements = part->plants.placement_rows();
        owners = part->plants.max_layer_owner_rows() + part->lone_masks.size();
        part->plants.visit_seated([&](scene_dependency_key) { ++seated; });
    }
    // A query has one mark for each row, and its list grows beside the older half.
    charge(sizeof(plant_square) + 3 * sizeof(std::unique_ptr<plant_square>) +
           3 * (placements + owners) * sizeof(std::uint32_t) + seated * 96);
    auto row = std::make_unique<const plant_square>(plant_square{square, part, placements_, layer_owners_});
    const auto* kept = squares_.insert(at, std::move(row))->get();
    placements_ += placements;
    layer_owners_ += owners;
    if (part != nullptr)
        part->plants.visit_seated([&](scene_dependency_key owner) { seated_.try_emplace(owner, &part->plants); });
    return kept;
}

row_answer<std::vector<const folder_plant_rows::plant_square*>> folder_plant_rows::near(const foliage_bounds& bounds,
                                                                                        std::int32_t layer) {
    const auto range = plant_squares(bounds);
    const auto here =
        ground_.present({range.first, range.last}, thing_parts | square_part::plants | square_part::reach);
    if (const auto* unread = std::get_if<not_loaded>(&here))
        return *unread;
    not_loaded missing;
    const auto& inside = std::get<std::vector<square_place>>(here);
    growing_room room(budget_);
    room.charge(6 * inside.size() * sizeof(square_place));
    std::vector<square_place> wanted;
    for (const auto square : inside) {
        wanted.push_back(square);
        const auto rows = reading_.plants_of(square);
        if (!reading_.reach_read(square)) {
            missing.reach.push_back(square);
            continue;
        }
        room.charge(6 * rows.size() * sizeof(square_place));
        for (const auto& row : rows)
            if ((row.layer == 0 || row.layer == layer) && row.bounds.meets(bounds))
                (reading_.state(row.home) == square_state::not_loaded ? missing.squares : wanted).push_back(row.home);
    }
    if (missing.any())
        return missing;
    std::ranges::sort(wanted, [](square_place a, square_place b) { return place_order(a, b) < 0; });
    const auto twice = std::ranges::unique(wanted);
    wanted.erase(twice.begin(), twice.end());
    std::vector<const plant_square*> found;
    found.reserve(wanted.size());
    for (const auto square : wanted)
        if (const auto* row = known(square); row->part != nullptr)
            found.push_back(row);
    return found;
}

row_answer<foliage_floor_window> folder_plant_rows::floors_for(const fp::FpScope& scope, const foliage::layer& layer,
                                                               foliage::coord chunk) {
    const auto area = foliage_chunk_bounds(scope, layer, chunk);
    foliage_floor_search search(scope, layer);
    const auto add = [&](const foliage_floor& floor, const effective_transform* pose) {
        // The search keeps each floor in a tree, and the answer has all of them once more.
        charge_answer(floor_bytes_, (search.floors() + 1) * (2 * sizeof(foliage_floor) + 96));
        search.add(floor, pose);
    };
    do {
        const auto window = area.padded(search.padding());
        const auto box = box_around(window);
        const auto patches = ground_.touching(box, scene_channels::terrain);
        if (const auto* missing = std::get_if<not_loaded>(&patches))
            return *missing;
        for (const auto* patch : std::get<std::vector<const folder_patch*>>(patches)) {
            const auto key = patch->key();
            const auto named = ground_.surface(key.surface_id);
            const auto moved = ground_.pose({"Surface", key.surface_id});
            if (const auto* missing = std::get_if<not_loaded>(&named))
                return *missing;
            if (const auto* missing = std::get_if<not_loaded>(&moved))
                return *missing;
            const auto& surface = *std::get<const map_surface*>(named);
            if (surface.ground.role != static_cast<std::uint8_t>(surface_role::support_floor))
                continue;
            const auto* pose = std::get<const standalone_transform*>(moved);
            add({surface.ground.id, surface.ground.frame}, pose != nullptr ? &pose->pose : &standing);
        }
        const auto squares = ground_.reached(box, scene_channels::terrain);
        if (const auto* missing = std::get_if<not_loaded>(&squares))
            return *missing;
        for (const auto square : std::get<std::vector<square_place>>(squares))
            if (const auto* part = owners_.at(square))
                part->plants.visit_floors(window, add);
    } while (search.widen());
    return search.finish();
}

row_answer<std::vector<scene_dependency_key>> folder_plant_rows::owners_for(const fp::FpScope& scope,
                                                                            const foliage::layer& layer,
                                                                            membership_rect rectangle,
                                                                            const foliage_owner_queries* queries) {
    const auto bounds = foliage_envelope(scope, rectangle);
    const auto& here = numbered(layer);
    const auto squares = near(bounds, here.number);
    if (const auto* missing = std::get_if<not_loaded>(&squares))
        return *missing;
    const auto place = filled(chunks_.place_of(here.number));
    const auto* placements = queries != nullptr ? &queries->placements : nullptr;
    const auto* layer_owners = queries != nullptr ? &queries->layer_owners : nullptr;
    std::vector<scene_dependency_key> found;
    const auto add = [&](scene_dependency_key key) {
        charge_answer(owner_bytes_, 3 * (found.size() + 1) * sizeof(scene_dependency_key));
        found.push_back(key);
    };
    for (const auto* square : std::get<std::vector<const plant_square*>>(squares))
        square->part->plants.visit_placements(bounds, [&](std::size_t at, scene_dependency_key owner) {
            if (first_time(placements, square->first_placement + at))
                add(owner);
        });
    for (const auto* square : std::get<std::vector<const plant_square*>>(squares)) {
        const auto& plants = square->part->plants;
        plants.visit_owners(layer.id, bounds, [&](std::size_t at, scene_dependency_key owner) {
            if (!first_time(layer_owners, square->first_owner + at))
                return;
            add(owner);
            if (const auto* support = plants.support_of(layer.id, owner))
                std::ranges::for_each(support->dependencies, add);
        });
        const auto first_lone = square->first_owner + plants.max_layer_owner_rows();
        for (std::size_t at = 0; at < square->part->lone_masks.size(); ++at) {
            const auto& lone = square->part->lone_masks[at];
            if (lone.layer != place || !lone.bounds.meets(bounds) || !first_time(layer_owners, first_lone + at))
                continue;
            add(foliage_owner_key(lone.mask->owner));
            if (const auto* support = support_of(here.owners, lone.mask->owner);
                support && !support->support.id.empty())
                add(ground_of(support->support));
            if (!lone.mask->support.id.empty())
                add(ground_of(lone.mask->support));
        }
    }
    return found;
}

row_answer<std::optional<square_place>> folder_plant_rows::home_of(scene_dependency_key key) {
    if (key.kind == "Surface") {
        const auto floor = ground_.surface(key.id);
        if (const auto* missing = std::get_if<not_loaded>(&floor))
            return *missing;
        if (const auto* row = std::get<const map_surface*>(floor))
            return ground_.own_square(*row);
    } else if (key.kind == "Record") {
        const auto holder = ground_.record(key.id);
        if (const auto* missing = std::get_if<not_loaded>(&holder))
            return *missing;
        if (const auto* row = std::get<const folder_patch*>(holder))
            return std::optional(row->home);
    }
    return owners_.square_of(key);
}

row_answer<std::optional<space_scope>> folder_plant_rows::seat_for(const fp::FpScope& scope,
                                                                   const foliage::layer& layer,
                                                                   scene_dependency_key owner,
                                                                   space_query_limits limits) {
    // The ground of an owner can need a seat of its own, and it can stand in a square where nobody has looked.
    const auto home = home_of(owner);
    if (const auto* missing = std::get_if<not_loaded>(&home))
        return *missing;
    if (const auto& square = std::get<std::optional<square_place>>(home))
        static_cast<void>(known(*square));
    if (const auto seated = seated_.find(owner); seated != seated_.end())
        return seated->second->seat_for(scope, layer, owner, limits);
    // A floor of map.json stands where its lattice says.
    const auto& owners = numbered(layer).owners;
    const bool has_seat =
        owner.kind == "Surface" && std::ranges::any_of(owners, [&](const foliage::owner_support& row) {
            return row.owner.kind == foliage::child_kind::surface && row.owner.id == owner.id;
        });
    return has_seat ? std::optional(foliage_seat(scope, standing, limits)) : std::nullopt;
}

const foliage::layer& folder_plant_rows::described(const foliage::layer& layer, const foliage_owner_queries& queries) {
    const auto& here = numbered(layer);
    const auto place = filled(chunks_.place_of(here.number));
    growing_room room(budget_);
    std::vector<foliage::mask> masks;
    std::vector<foliage::owner_support> owners;
    const auto add = [&room]<typename Row>(std::vector<Row>& rows, const Row& row) {
        room.charge(3 * sizeof(Row));
        rows.push_back(row);
    };
    for (const auto& square : squares_) {
        if (square->part == nullptr)
            continue;
        const auto& plants = square->part->plants;
        std::set<scene_dependency_key, scene_key_less> named;
        const auto rows = plants.owners_of(layer.id);
        for (std::size_t at = 0; at < rows.size(); ++at)
            if (is_marked(queries.layer_owners, square->first_owner + at)) {
                room.charge(96);
                named.insert(rows[at]);
            }
        const auto& own = square->part->plant_rows->layers[place];
        for (const auto& mask : own.masks)
            if (named.contains(foliage_owner_key(mask.owner)))
                add(masks, mask);
        for (const auto& owner : own.owners)
            if (named.contains(foliage_owner_key(owner.owner)))
                add(owners, owner);
        const auto first_lone = square->first_owner + plants.max_layer_owner_rows();
        for (std::size_t at = 0; at < square->part->lone_masks.size(); ++at) {
            const auto& lone = square->part->lone_masks[at];
            if (lone.layer != place || !is_marked(queries.layer_owners, first_lone + at))
                continue;
            add(masks, *lone.mask);
            const auto* support = support_of(here.owners, lone.mask->owner);
            if (support != nullptr && support_of(owners, lone.mask->owner) == nullptr)
                add(owners, *support);
        }
    }
    std::ranges::sort(masks, ordinal_less{}, &foliage::mask::id);
    std::ranges::sort(owners, scene_key_less{},
                      [](const foliage::owner_support& row) { return foliage_owner_key(row.owner); });
    if (masks.empty() && owners.empty() && here.owners.empty())
        return here;
    const auto same = [&](const std::unique_ptr<const foliage::layer>& other) {
        return other->id == here.id &&
               std::ranges::equal(other->masks, masks, {}, &foliage::mask::id, &foliage::mask::id) &&
               std::ranges::equal(other->owners, owners, {}, &foliage::owner_support::owner,
                                  &foliage::owner_support::owner);
    };
    if (const auto known = std::ranges::find_if(described_, same); known != described_.end())
        return **known;
    charge(folder_plant_chunks::bytes_of(here) + 3 * sizeof(std::unique_ptr<foliage::layer>) +
           2 * (masks.size() * sizeof(foliage::mask) + owners.size() * sizeof(foliage::owner_support)));
    auto made = std::make_unique<foliage::layer>(here);
    made->masks = std::move(masks);
    made->owners = std::move(owners);
    return *described_.emplace_back(std::move(made));
}

} // namespace khaoz::worlddata::map
