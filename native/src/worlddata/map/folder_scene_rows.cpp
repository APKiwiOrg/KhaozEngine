#include "folder_scene_rows.hpp"

#include "answer_errors.hpp"
#include "building_intent.hpp"
#include "filled.hpp"
#include "folder_refusal.hpp"
#include "patch_storage.hpp"
#include "refusal_error.hpp"
#include "root_surfaces.hpp"
#include "scene_capture_checks.hpp"
#include "scene_demand.hpp"
#include "surface_ranges.hpp"
#include "surface_scope.hpp"

#include "../tiles/byte_codec.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <ranges>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

constexpr effective_transform standing{0, 0, 0, 0, 1};

template <typename Value> row_answer<Value> settled(Value value, not_loaded missing) {
    if (missing.any())
        return missing;
    return value;
}

/// Whether the box of a row, in whole centimetres, touches a box. A scene widens the box of a thing by one step and one
/// rounding, which a row of something that nothing has moved does not.
bool reaches(const std::array<std::int64_t, 4>& row, const scene_box& box) noexcept {
    constexpr double margin = 2.0 / pose_quantum;
    const auto metres = [](std::int64_t value) { return static_cast<double>(value) / 100; };
    const auto& [min_x, min_z, max_x, max_z] = row;
    return metres(min_x) - margin <= box.max_x && metres(min_z) - margin <= box.max_z &&
           metres(max_x) + margin >= box.min_x && metres(max_z) + margin >= box.min_z;
}

/// Whether a thing of this kind can bring anything that one of these channels shows. An object and a building can bring
/// floors, lights and walls too. A record of the map is found with the patch that it touches.
bool shown(const reach_entry& thing, scene_channels channels) {
    const auto any_of = [&](auto... of) {
        return ((static_cast<unsigned>(channels) & static_cast<unsigned>(of)) | ...) != 0;
    };
    if (thing.patch)
        return any_of(scene_channels::terrain, scene_channels::rooms);
    switch (thing.kind) {
    case thing_kind::instance:
    case thing_kind::placement:
        return true;
    case thing_kind::light:
        return any_of(scene_channels::annotations);
    case thing_kind::water:
        return any_of(scene_channels::water);
    default:
        return false;
    }
}

/// Visits each record that the shape of another one is made of.
template <typename Visit> void each_shape_part(const topology_record& record, const Visit& visit) {
    if (const auto* strip = std::get_if<wall_strip>(&record.value)) {
        visit(strip->lower_chain);
        visit(strip->upper_chain);
    } else if (const auto* link = std::get_if<vertical_link>(&record.value)) {
        for (const auto& list : {link->geometry_owners, link->openings, link->portals})
            for (const auto& part : list)
                visit(part);
    }
}

/// Visits the floor of each point and each cell of a shape.
template <typename Visit> void each_shape_floor(const topology_record& record, const Visit& visit) {
    if (const auto* chain = std::get_if<boundary_chain>(&record.value)) {
        for (const auto& row : chain->vertices)
            visit(row.vertex.surface_id);
    } else if (const auto* seam = std::get_if<surface_seam>(&record.value)) {
        for (const auto* side : {&seam->first, &seam->second}) {
            visit(side->from.surface_id);
            visit(side->to.surface_id);
        }
    } else if (const auto* portal = std::get_if<cave_portal>(&record.value)) {
        for (const auto& vertex : portal->interval)
            visit(vertex.surface_id);
    } else if (const auto* footprint = std::get_if<space_footprint>(&record.value)) {
        visit(footprint->lattice.surface_id);
    } else if (const auto* opening = std::get_if<horizontal_opening>(&record.value)) {
        visit(opening->patch.surface_id);
    }
}

bool before(square_place a, square_place b) noexcept { return place_order(a, b) < 0; }

/// Sorts places and leaves each of them once.
void each_once(std::vector<square_place>& places) {
    std::ranges::sort(places, before);
    const auto twice = std::ranges::unique(places);
    places.erase(twice.begin(), twice.end());
}

/// What a list takes at most while it grows to this length.
template <typename Row> constexpr std::uint64_t list_bytes(std::size_t rows) noexcept { return 3 * sizeof(Row) * rows; }

const folder_patch* find_in(const square_ground& ground, patch_key_view key) noexcept {
    const auto key_of = [](const std::unique_ptr<folder_patch>& row) { return row->key(); };
    const auto at = std::ranges::lower_bound(ground.patches, key, surface_detail::key_less{}, key_of);
    return at != ground.patches.end() && (*at)->key() == key ? at->get() : nullptr;
}

} // namespace

const standalone_transform* transform_in(const square_ground& ground, scene_dependency_key key) noexcept {
    const auto* block = dynamic_cast<const resource_transforms_block*>(ground.transforms.get());
    if (block == nullptr)
        return nullptr;
    for (const auto& row : block->rows())
        if (row.kind == key.kind && row.owner_id == key.id)
            return &row;
    return nullptr;
}

bool touches(const scene_box& left, const scene_box& right) noexcept {
    return left.min_x <= right.max_x && left.max_x >= right.min_x && left.min_z <= right.max_z &&
           left.max_z >= right.min_z;
}

void not_loaded::add(const not_loaded& other) {
    squares.insert(squares.end(), other.squares.begin(), other.squares.end());
    reach.insert(reach.end(), other.reach.begin(), other.reach.end());
    names.insert(names.end(), other.names.begin(), other.names.end());
    plants.insert(plants.end(), other.plants.begin(), other.plants.end());
}

square_window squares_touched(const scene_box& box) noexcept {
    // A scene widens the box of a thing by one of these and a rounding step, so a window can touch a thing that ends
    // just before it. Twice as much stands above every rounding.
    constexpr double margin = 2.0 / pose_quantum;
    const auto square = [](double at) { return static_cast<std::int32_t>(std::clamp(at, -32768.0, 32767.0)); };
    const auto low = [&](double metres) { return square(std::ceil((metres - margin) / square_metres) - 1); };
    const auto high = [&](double metres) { return square(std::floor((metres + margin) / square_metres)); };
    return {{low(box.min_x), low(box.min_z)}, {high(box.max_x), high(box.max_z)}};
}

square_window squares_under(const scene_box& patch, double scale) noexcept {
    // The row of a record reaches a centimetre over a border, which is more than the rounding of points adds up to on a
    // floor of this scale. So a patch that ends on a border needs no square behind it.
    constexpr double covered_scale = 600;
    const double wider = (scale > covered_scale ? 8 * (1 + scale) : -2) / pose_quantum;
    const auto square = [](double at) { return static_cast<std::int32_t>(std::clamp(at, -32768.0, 32767.0)); };
    const auto low = [&](double metres) { return square(std::floor((metres - wider) / square_metres)); };
    const auto high = [&](double metres) { return square(std::ceil((metres + wider) / square_metres) - 1); };
    const square_place first{low(patch.min_x), low(patch.min_z)};
    return {first, {std::max(first.x, high(patch.max_x)), std::max(first.z, high(patch.max_z))}};
}

void not_in_this_step(std::string_view question) {
    reject(refusal(reason::prefab_state_unreadable).operation("FolderScene").field_path(question));
}

folder_scene_rows::folder_scene_rows(const map_folder& map, const map_root& root, folder_reading& reading,
                                     folder_budget& budget)
    : map_(map), reading_(reading), budget_(budget), form_(map.settings().members()) {
    budget_scope charged(budget_);
    const auto bytes = root.surfaces().size() * sizeof(map_surface);
    if (!budget_.charge(bytes))
        throw budget_exceeded{};
    settings_floors_.reserve(root.surfaces().size());
    for (const auto& row : root.surfaces())
        settings_floors_.push_back(map_surface_of(row));
    std::ranges::sort(settings_floors_, ordinal_less{}, [](const map_surface& floor) { return floor.ground.id; });
    charged.keep(bytes);
    charged_ = bytes;
}

void folder_scene_rows::list_room(std::uint64_t& longest, std::uint64_t bytes) {
    if (bytes <= longest)
        return;
    if (!budget_.charge(bytes - longest))
        throw budget_exceeded{};
    charged_ += bytes - longest;
    longest = bytes;
}

const folder_scene_rows::known_name* folder_scene_rows::known(std::string_view name) const noexcept {
    const auto at = std::ranges::lower_bound(names_, name, std::ranges::less{}, &known_name::name);
    return at != names_.end() && at->name == name ? &*at : nullptr;
}

row_answer<std::optional<square_place>> folder_scene_rows::home_named(thing_kind kind, std::string_view id) const {
    if (const auto home = reading_.led_to(kind, page_text(id)))
        return home;
    const auto* name = known(id);
    if (name == nullptr)
        return not_loaded{.names = {std::string(id)}};
    for (const auto& one : name->homes)
        if (!one.kept && one.kind == kind)
            return std::optional(one.square);
    return std::optional<square_place>();
}

bool folder_scene_rows::is_kept(thing_kind kind, std::string_view id) const noexcept {
    const auto* name = known(id);
    return name != nullptr &&
           std::ranges::any_of(name->homes, [&](const name_home& one) { return one.kind == kind; }) &&
           std::ranges::none_of(name->homes, [&](const name_home& one) { return one.kind == kind && !one.kept; });
}

row_answer<const square_ground*> folder_scene_rows::ground_named(thing_kind kind, std::string_view id) {
    const auto named = home_named(kind, id);
    if (const auto* missing = std::get_if<not_loaded>(&named))
        return *missing;
    const auto& home = std::get<std::optional<square_place>>(named);
    if (home && reading_.state(*home) == square_state::not_loaded)
        return not_loaded{.squares = {*home}};
    return home ? ground(*home) : nullptr;
}

std::vector<std::string_view> folder_scene_rows::names() const {
    std::vector<std::string_view> all;
    all.reserve(names_.size());
    for (const auto& known : names_)
        all.push_back(known.name);
    return all;
}

void folder_scene_rows::add_name(std::string name, std::vector<name_home> homes) {
    const auto at = std::ranges::lower_bound(names_, name, std::ranges::less{}, &known_name::name);
    if (at != names_.end() && at->name == name)
        return;
    const auto bytes = 3 * sizeof(known_name) + name.capacity() + homes.capacity() * sizeof(name_home);
    if (!budget_.charge(bytes))
        throw budget_exceeded{};
    charged_ += bytes;
    names_.insert(at, {std::move(name), std::move(homes)});
}

std::unique_ptr<square_ground> folder_scene_rows::decoded(const loaded_square& square) {
    const auto take = [&](std::uint64_t bytes) {
        if (!budget_.charge(bytes))
            throw budget_exceeded{};
    };
    constexpr std::uint64_t own_bytes = sizeof(square_ground) + 3 * sizeof(std::unique_ptr<const square_ground>);
    take(own_bytes);
    auto ground = std::make_unique<square_ground>();
    ground->place = square.place;
    ground->bytes = own_bytes;
    if (square.things) {
        const auto floors = square.things->of(thing_list::surface);
        for (const auto text : floors) {
            // A floor that has moved stands in the lists of places too.
            const auto bytes = row_form::typed_bytes(text.size()) + floor_places::floor_bytes;
            take(bytes);
            ground->bytes += bytes;
            auto read = read_surfaces(json_value::document(std::string("[").append(text).append("]")));
            if (auto& floor = read.front().surface; floor)
                ground->floor_rows.push_back(std::make_unique<const root_surface>(std::move(*floor)));
        }
        ground->floors.reserve(floors.size());
        for (const auto& row : ground->floor_rows)
            ground->floors.push_back(map_surface_of(*row));
        const auto typed = [&](thing_list list) -> std::unique_ptr<const root_block> {
            const auto rows = square.things->of(list);
            if (rows.empty())
                return nullptr;
            std::uint64_t size = 0;
            for (const auto text : rows)
                size += text.size();
            const auto bytes = row_form::typed_bytes(size);
            take(bytes);
            ground->bytes += bytes;
            return form_.read(list, rows);
        };
        ground->transforms = typed(thing_list::transform);
        ground->storeys = typed(thing_list::storey);
    }
    if (square.ground) {
        const auto& rows = square.ground->patches;
        take(rows.size() * sizeof(std::unique_ptr<folder_patch>));
        ground->bytes += rows.size() * sizeof(std::unique_ptr<folder_patch>);
        ground->patches.reserve(rows.size());
        for (const auto text : rows) {
            const auto before = budget_.used();
            take(row_form::typed_bytes(text.size()));
            auto patch = row_form::read_patch(text);
            const auto digest = surface_patch_digest(patch);
            if (const auto* refused = std::get_if<refusal>(&digest))
                reject(*refused);
            const auto key = patch.data().key;
            auto row = std::make_unique<folder_patch>(square.place, std::move(patch), scene_patch_id(key));
            row->source_bytes = text.size();
            row->resource.digest = tiles::digest_hex(std::get<digest256>(digest));
            const auto kept = sizeof(folder_patch) + row->id.capacity() + 1 + row->resource.digest.capacity() + 1 +
                              patch_storage::retained_bytes(row->patch);
            ground->patches.push_back(std::move(row));
            budget_.release(budget_.used() - before);
            take(kept);
            ground->bytes += kept;
        }
    }
    return ground;
}

const square_ground* folder_scene_rows::ground(square_place square) {
    const auto place_of = [](const std::unique_ptr<const square_ground>& row) { return row->place; };
    const auto* loaded = reading_.take(square, patch_parts);
    if (loaded == nullptr)
        return nullptr;
    if (const auto at = std::ranges::lower_bound(grounds_, square, before, place_of);
        at != grounds_.end() && (*at)->place == square)
        return at->get();
    budget_scope charged(budget_);
    auto added = decoded(*loaded);
    place_patches(*added);
    const auto bytes = added->bytes;
    // A square that is known has all its floors in their places, so nothing can fail after it is in the list.
    places_.reserve(added->floors.size());
    const auto* kept =
        grounds_.insert(std::ranges::lower_bound(grounds_, square, before, place_of), std::move(added))->get();
    charged.keep(bytes);
    charged_ += bytes;
    for (const auto& floor : kept->floors)
        if (const auto* row = transform_in(*kept, {"Surface", floor.ground.id}))
            places_.add({floor.ground.id, row->pose});
    return kept;
}

void folder_scene_rows::place_patches(square_ground& ground) const {
    const auto name_of = [](const map_surface& floor) { return floor.ground.id; };
    for (auto& row : ground.patches) {
        const auto key = row->key();
        const auto own = std::ranges::find(ground.floors, key.surface_id, name_of);
        const auto shared = std::ranges::lower_bound(settings_floors_, key.surface_id, ordinal_less{}, name_of);
        const bool is_shared = shared != settings_floors_.end() && shared->ground.id == key.surface_id;
        if (own == ground.floors.end() && !is_shared)
            reject(refusal(reason::reference_missing).surface_id(key.surface_id));
        const auto& surface = own != ground.floors.end() ? *own : *shared;
        surface_slot_rect cells{};
        require(patch_cells(row->patch.data(), cells));
        const auto* moved = transform_in(ground, {"Surface", key.surface_id});
        const auto bounds = scene_value(scene_rectangle({cells.min_x, cells.min_z, cells.max_x, cells.max_z},
                                                        surface.ground.frame, moved ? moved->pose : standing));
        row->resource.key = {"Patch", row->id};
        row->resource.bounds = bounds;
    }
}

std::size_t folder_scene_rows::floor_count() const noexcept {
    auto count = settings_floors_.size();
    for (const auto& ground : grounds_)
        count += ground->floors.size();
    return count;
}

std::vector<ground_surface> folder_scene_rows::known_floors() const {
    std::vector<ground_surface> floors;
    floors.reserve(floor_count());
    for (const auto& floor : settings_floors_)
        floors.push_back(floor.ground);
    for (const auto& ground : grounds_)
        for (const auto& floor : ground->floors)
            floors.push_back(floor.ground);
    std::ranges::sort(floors, ordinal_less{}, &ground_surface::id);
    return floors;
}

std::optional<square_place> folder_scene_rows::own_square(const map_surface& surface) const noexcept {
    const auto shared = std::ranges::lower_bound(settings_floors_, surface.ground.id, ordinal_less{},
                                                 [](const map_surface& floor) { return floor.ground.id; });
    if (shared != settings_floors_.end() && &*shared == &surface)
        return std::nullopt;
    for (const auto& ground : grounds_)
        for (const auto& floor : ground->floors)
            if (&floor == &surface)
                return ground->place;
    return std::nullopt;
}

std::optional<square_place> folder_scene_rows::home_of(patch_key_view key, const map_surface& surface) const {
    if (const auto own = own_square(surface))
        return own;
    // A slot has as many cells on a side as a square has metres, so its corner is as many squares away as it has cell
    // units.
    const auto unit = surface.ground.frame.lattice.cell_unit_metres;
    const bool mirrored = surface.ground.frame.lattice.rows == row_direction::negative_z;
    const auto floor_of = [&](std::int64_t slot, bool negative) -> std::optional<std::int32_t> {
        exact_value squares;
        if (exact_value::rational_product(slot, unit.numerator, int128(unit.denominator), squares, negative) !=
            exact_status::ok)
            return std::nullopt;
        const auto at = squares.floor();
        if (at < -32768 || at > 32767)
            return std::nullopt;
        return static_cast<std::int32_t>(at);
    };
    if (mirrored && key.slot_z == std::numeric_limits<std::int64_t>::max())
        return std::nullopt;
    const auto x = floor_of(key.slot_x, false);
    const auto z = floor_of(key.slot_z + (mirrored ? 1 : 0), mirrored);
    return x && z ? std::optional(square_place{*x, *z}) : std::nullopt;
}

square_window folder_scene_rows::homes_of(const map_surface& surface, surface_slot_rect slots) const {
    if (const auto own = own_square(surface))
        return {*own, *own};
    const auto first = home_of({surface.ground.id, slots.min_x, slots.min_z}, surface);
    const auto last = home_of({surface.ground.id, slots.max_x - 1, slots.max_z - 1}, surface);
    if (first && last)
        return {{std::min(first->x, last->x), std::min(first->z, last->z)},
                {std::max(first->x, last->x), std::max(first->z, last->z)}};
    // Slots outside of the world have no square, and the rest of them lies in the squares that the ground touches.
    membership_rect world;
    require(world_of({slots.min_x * slot_cells_per_side, slots.min_z * slot_cells_per_side,
                      slots.max_x * slot_cells_per_side, slots.max_z * slot_cells_per_side},
                     surface.ground.frame, world));
    const fp::FpScope fp;
    return squares_touched({world.minimum.x.to_double(fp), 0, world.minimum.z.to_double(fp),
                            world.maximum.x.to_double(fp), 0, world.maximum.z.to_double(fp)});
}

row_answer<const map_surface*> folder_scene_rows::surface(std::string_view id) {
    const auto name_of = [](const map_surface& floor) { return floor.ground.id; };
    if (const auto at = std::ranges::lower_bound(settings_floors_, id, ordinal_less{}, name_of);
        at != settings_floors_.end() && at->ground.id == id)
        return &*at;
    for (const auto& ground : grounds_)
        if (const auto at = std::ranges::find(ground->floors, id, name_of); at != ground->floors.end())
            return &*at;
    const auto named = ground_named(thing_kind::surface, id);
    if (const auto* missing = std::get_if<not_loaded>(&named))
        return *missing;
    // The floor of a building has a home too, but no row of its own.
    if (const auto* here = std::get<const square_ground*>(named))
        if (const auto at = std::ranges::find(here->floors, id, name_of); at != here->floors.end())
            return &*at;
    return static_cast<const map_surface*>(nullptr);
}

row_answer<const folder_patch*> folder_scene_rows::patch(patch_key_view key) {
    const auto floor = surface(key.surface_id);
    if (const auto* missing = std::get_if<not_loaded>(&floor))
        return *missing;
    const auto* surface = std::get<const map_surface*>(floor);
    const auto home = surface != nullptr ? home_of(key, *surface) : std::nullopt;
    if (!home)
        return static_cast<const folder_patch*>(nullptr);
    if (reading_.state(*home) == square_state::not_loaded)
        return not_loaded{.squares = {*home}};
    const auto* here = ground(*home);
    return here != nullptr ? find_in(*here, key) : nullptr;
}

row_answer<const folder_patch*> folder_scene_rows::record(std::string_view id) {
    const auto find = [&](const square_ground& ground) -> const folder_patch* {
        for (const auto& row : ground.patches)
            if (std::ranges::any_of(row->patch.data().records, [&](const auto& record) { return record.id == id; }))
                return row.get();
        return nullptr;
    };
    for (const auto& ground : grounds_)
        if (const auto* row = find(*ground))
            return row;
    const auto named = ground_named(thing_kind::record, id);
    if (const auto* missing = std::get_if<not_loaded>(&named))
        return *missing;
    const auto* here = std::get<const square_ground*>(named);
    return here != nullptr ? find(*here) : nullptr;
}

row_answer<const prefab_storey*> folder_scene_rows::storey(std::string_view id) {
    const auto find = [&](const square_ground& ground) -> const prefab_storey* {
        const auto* block = dynamic_cast<const building_intent_block*>(ground.storeys.get());
        if (block == nullptr)
            return nullptr;
        const auto& rows = block->data().storeys;
        const auto at = std::ranges::find(rows, id, &prefab_storey::id);
        return at != rows.end() ? &*at : nullptr;
    };
    for (const auto& ground : grounds_)
        if (const auto* row = find(*ground))
            return row;
    const auto named = ground_named(thing_kind::storey, id);
    if (const auto* missing = std::get_if<not_loaded>(&named))
        return *missing;
    const auto* here = std::get<const square_ground*>(named);
    return here != nullptr ? find(*here) : nullptr;
}

row_answer<const standalone_transform*> folder_scene_rows::pose(scene_dependency_key key) {
    std::optional<square_place> home;
    if (key.kind == "Surface") {
        const auto floor = surface(key.id);
        if (const auto* missing = std::get_if<not_loaded>(&floor))
            return *missing;
        if (const auto* row = std::get<const map_surface*>(floor))
            home = own_square(*row);
    } else if (key.kind == "Record") {
        const auto holder = record(key.id);
        if (const auto* missing = std::get_if<not_loaded>(&holder))
            return *missing;
        if (const auto* row = std::get<const folder_patch*>(holder))
            home = row->home;
    } else {
        not_in_this_step("Pose");
    }
    const auto* here = home ? ground(*home) : nullptr;
    return here != nullptr ? transform_in(*here, key) : nullptr;
}

row_answer<std::vector<const folder_patch*>> folder_scene_rows::patches_of(std::string_view id) {
    const auto floor = surface(id);
    if (const auto* missing = std::get_if<not_loaded>(&floor))
        return *missing;
    std::vector<const folder_patch*> found;
    const auto* row = std::get<const map_surface*>(floor);
    if (row == nullptr)
        return found;
    const auto home = own_square(*row);
    // A floor of map.json has patches in squares without number, and no reader of a window may ask for all of them.
    if (!home)
        not_in_this_step("PatchesOf");
    for (const auto& patch : ground(*home)->patches)
        if (patch->key().surface_id == id)
            found.push_back(patch.get());
    return found;
}

row_answer<std::vector<square_place>> folder_scene_rows::present(const square_window& window, square_parts parts) {
    reading_.look(window, parts);
    const auto inside = [&](square_place square) {
        return square.x >= window.first.x && square.x <= window.last.x && square.z >= window.first.z &&
               square.z <= window.last.z;
    };
    not_loaded missing;
    std::vector<square_place> found;
    std::size_t rows = 0;
    const auto low = region_of(window.first), high = region_of(window.last);
    const auto& regions = map_.start().regions;
    for (auto entry = std::ranges::lower_bound(regions, low, before, &region_entry::place);
         entry != regions.end() && entry->place.z <= high.z; ++entry) {
        const auto at = entry->place;
        if (!entry->region || at.x < low.x || at.x > high.x)
            continue;
        const auto* region = reading_.region(at);
        if (region != nullptr && region->damage)
            throw folder_refused(*region->damage);
        rows += region != nullptr ? region->page.squares.size() : 1;
        list_room(square_lists_, list_bytes<square_place>(rows));
        if (region == nullptr) {
            missing.reach.push_back({at.x * region_squares, at.z * region_squares});
            continue;
        }
        for (const auto& row : region->page.squares)
            if (inside(row.place))
                (reading_.state(row.place) == square_state::not_loaded ? missing.squares : found).push_back(row.place);
    }
    return settled(std::move(found), std::move(missing));
}

row_answer<std::vector<square_place>> folder_scene_rows::reached(const scene_box& box, scene_channels channels) {
    const auto here = present(squares_touched(box), patch_parts | thing_parts | square_part::reach);
    if (const auto* unread = std::get_if<not_loaded>(&here))
        return *unread;
    not_loaded missing;
    const auto& inside = std::get<std::vector<square_place>>(here);
    std::vector<square_place> wanted;
    std::size_t rows = 2 * inside.size();
    for (const auto square : inside) {
        const auto things = reading_.reaching(square);
        rows += things.size();
        list_room(square_lists_, list_bytes<square_place>(rows));
        wanted.push_back(square);
        if (!reading_.reach_read(square)) {
            missing.reach.push_back(square);
            continue;
        }
        for (const auto& thing : things)
            if (shown(thing, channels) && reaches(thing.box, box))
                (reading_.state(thing.owner) == square_state::not_loaded ? missing.squares : wanted)
                    .push_back(thing.owner);
    }
    each_once(wanted);
    return settled(std::move(wanted), std::move(missing));
}

row_answer<std::vector<const folder_patch*>> folder_scene_rows::touching(const scene_box& box,
                                                                         scene_channels channels) {
    std::vector<const folder_patch*> found;
    const auto grounds = static_cast<unsigned>(scene_channels::terrain) | static_cast<unsigned>(scene_channels::rooms);
    if ((static_cast<unsigned>(channels) & grounds) == 0)
        return found;
    const auto reached_squares = reached(box, channels);
    if (const auto* unread = std::get_if<not_loaded>(&reached_squares))
        return *unread;
    const auto& wanted = std::get<std::vector<square_place>>(reached_squares);
    std::size_t patches = 0;
    for (const auto square : wanted) {
        const auto* ground_here = ground(square);
        if (ground_here == nullptr)
            continue;
        patches += ground_here->patches.size();
        list_room(patch_lists_, list_bytes<const folder_patch*>(patches));
        for (const auto& patch : ground_here->patches)
            if (touches(box, filled(patch->resource.bounds)))
                found.push_back(patch.get());
    }
    return found;
}

row_answer<std::vector<const folder_patch*>> folder_scene_rows::around(std::span<const folder_patch* const> asked) {
    not_loaded missing;
    std::vector<square_place> squares;
    std::size_t rows = asked.size();
    const auto add_squares = [&](const square_window& window) {
        const auto here = present(window, patch_parts | square_part::reach);
        if (const auto* unread = std::get_if<not_loaded>(&here)) {
            rows += unread->places();
            list_room(square_lists_, list_bytes<square_place>(2 * rows));
            missing.add(*unread);
            return;
        }
        const auto& found = std::get<std::vector<square_place>>(here);
        rows += found.size();
        list_room(square_lists_, list_bytes<square_place>(2 * rows));
        squares.insert(squares.end(), found.begin(), found.end());
    };
    for (const auto* patch : asked)
        add_squares(squares_under(filled(patch->resource.bounds), places_.scale(places_.of(patch->key().surface_id))));
    each_once(squares);
    const auto whole = squares.size();
    for (std::size_t at = 0; at < whole; ++at) {
        const auto square = squares[at];
        const auto things = reading_.reaching(square);
        rows += things.size() + 1;
        list_room(square_lists_, list_bytes<square_place>(2 * rows));
        if (!reading_.reach_read(square)) {
            missing.reach.push_back(square);
            continue;
        }
        for (const auto& thing : things)
            if (thing.kind == thing_kind::record && !thing.patch)
                (reading_.state(thing.owner) == square_state::not_loaded ? missing.squares : squares)
                    .push_back(thing.owner);
    }
    if (missing.any())
        return missing;
    // A floor that is turned or moved can have patches beside its home.
    for (const auto* patch : asked)
        squares.push_back(patch->home);
    each_once(squares);

    std::vector<const folder_patch*> found;
    std::size_t patches = 0;
    std::uint64_t names = 0;
    const auto room = [&](std::size_t more) {
        patches += more;
        list_room(square_lists_, list_bytes<square_place>(2 * rows));
        list_room(patch_lists_, list_bytes<const folder_patch*>(patches) + names);
    };
    for (const auto square : squares)
        if (const auto* here = ground(square)) {
            room(here->patches.size());
            for (const auto& patch : here->patches)
                found.push_back(patch.get());
        }
    const auto wait_for = [&](const not_loaded& more) {
        rows += more.places();
        for (const auto& name : more.names)
            names += 3 * sizeof(std::string) + name.size();
        room(0);
        missing.add(more);
    };
    const auto complete = static_cast<std::ptrdiff_t>(found.size());
    for (std::size_t at = 0; at < found.size(); ++at)
        for (const auto& record : found[at]->patch.data().records)
            each_shape_part(record, [&](const record_ref& part) {
                const auto answer = patch(part.anchor);
                if (const auto* more = std::get_if<not_loaded>(&answer)) {
                    wait_for(*more);
                    return;
                }
                const auto* named = std::get<const folder_patch*>(answer);
                if (named == nullptr || std::ranges::binary_search(squares, named->home, before) ||
                    std::find(found.begin() + complete, found.end(), named) != found.end())
                    return;
                room(1);
                found.push_back(named);
            });
    // A point can stand on a floor whose home is none of these squares.
    std::string_view known_floor;
    for (const auto* patch : found)
        for (const auto& record : patch->patch.data().records)
            each_shape_floor(record, [&](std::string_view floor) {
                if (floor == known_floor)
                    return;
                known_floor = floor;
                const auto answer = surface(floor);
                if (const auto* more = std::get_if<not_loaded>(&answer))
                    wait_for(*more);
            });
    return settled(std::move(found), std::move(missing));
}

} // namespace khaoz::worlddata::map
